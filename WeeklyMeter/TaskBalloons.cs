using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace WeeklyMeter;

public partial class Meter
{
    private BalloonLayer? balloonLayer;
    private bool MotionEnabled => preferences.Animations && SystemParameters.ClientAreaAnimation;

    internal void PlayMerge()
    {
        if (preferences.MergeSound && MotionEnabled) BalloonPop.PlayMerge(preferences.Volume);
    }

    internal void PlaySplit()
    {
        if (preferences.SplitSound && MotionEnabled) BalloonPop.PlaySplit(preferences.Volume);
    }

    internal void PlayRub(double speed)
    {
        if (preferences.RubSound && preferences.Balloons && MotionEnabled) BalloonPop.PlayRub(preferences.Volume, speed);
    }

    internal void PlayBalloonPops(int hits)
    {
        if (preferences.PopSound && preferences.Balloons && MotionEnabled) BalloonPop.Play(hits, preferences.Volume);
    }

    private void MotionSettingsChanged()
    {
        if (!MotionEnabled) badgeEffect?.Close();
        if (!MotionEnabled || !preferences.Balloons) ClearBalloons();
        if (!MotionEnabled || !preferences.ResetSound) celebration?.Close();
    }

    private void ClearBalloons() => balloonLayer?.Close();

    internal void ReleaseBalloon(Vector offset)
    {
        if (!MotionEnabled || !preferences.Balloons || !IsVisible || exit.IsCancellationRequested) return;
        try
        {
            if (balloonLayer == null)
            {
                var layer = new BalloonLayer(this);
                balloonLayer = layer;
                layer.Closed += (_, _) => balloonLayer = null;
                layer.Show();
            }
            balloonLayer?.Release(offset);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ClearBalloons();
        }
    }
}

// A single click-through strip for the whole row. Grow it down to the badge
// during flight, then shrink it and stop drawing while the balloons rest.
internal sealed class BalloonLayer : Window
{
    private const double RestHeight = 36;
    private readonly Meter meter;
    private readonly BalloonRow row = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly DispatcherTimer cursor = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private bool rendering, draggingWind;
    private Point? previous;
    private Point Badge => meter.PointToScreen(new Point(meter.ActualWidth - 11, 10));

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint { internal int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint position);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    internal BalloonLayer(Meter meter)
    {
        this.meter = meter;
        Owner = meter;
        Width = BalloonRow.WidthNeeded;
        Height = RestHeight;
        Left = meter.Left;
        Top = meter.Top;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = ShowActivated = Focusable = IsHitTestVisible = false;
        Topmost = true;
        Content = row;
        row.Popped += meter.PlayBalloonPops;
        row.Rubbed += meter.PlayRub;
        SourceInitialized += (_, _) => Reposition();
        cursor.Tick += CheckPointer;
        Closed += (_, _) =>
        {
            cursor.Stop();
            row.Popped -= meter.PlayBalloonPops;
            row.Rubbed -= meter.PlayRub;
            CompositionTarget.Rendering -= DrawFrame;
            clock.Stop();
        };
    }

    internal void Reposition()
    {
        previous = null;
        row.SetWind(null);
        Desktop.PlaceEffect(this, meter, Badge, dockTop: true);
    }

    internal void Release(Vector offset)
    {
        Reposition();
        Point badge = PointFromScreen(Badge);
        Height = Math.Max(Height, Math.Ceiling(badge.Y + 12));
        row.Add(badge + offset, clock.Elapsed.TotalSeconds);
        cursor.Start();
        StartRendering();
    }

    private void StartRendering()
    {
        if (rendering) return;
        rendering = true;
        CompositionTarget.Rendering += DrawFrame;
    }

    private void DrawFrame(object? sender, EventArgs e)
    {
        bool moving = row.Advance(clock.Elapsed.TotalSeconds);
        double needed = row.NeedsRoom ? 128 : RestHeight;
        if (!row.HasFlight || Height < needed) Height = needed;
        if (moving) return;
        CompositionTarget.Rendering -= DrawFrame;
        rendering = false;
        if (row.Empty) Close();
    }

    private void CheckPointer(object? sender, EventArgs e)
    {
        // No mouse hooks or capture. Only retain the preceding position so
        // a fast sweep between samples still intersects each balloon.
        if (!GetCursorPos(out var p)) { previous = null; row.SetWind(null); return; }
        var point = new Point(p.X, p.Y);
        // Read only the current modifier and button state. Reset the sweep
        // origin so letting go never pops every balloon along the drag.
        const int control = 0x11, leftButton = 0x01;
        bool aiming = GetAsyncKeyState(control) < 0;
        if (aiming || draggingWind)
        {
            previous = null;
            draggingWind = GetAsyncKeyState(leftButton) < 0;
            row.SetWind(aiming && draggingWind ? PointFromScreen(point) : null);
            if (row.Blowing) StartRendering();
            return;
        }
        row.SetWind(null);
        var last = previous;
        previous = point;
        if (last == null || last == point) return;
        if (row.Sweep(PointFromScreen(last.Value), PointFromScreen(point), clock.Elapsed.TotalSeconds))
            StartRendering();
    }
}

internal sealed class BalloonRow : FrameworkElement
{
    private const int Capacity = 24;
    private const double Pitch = 18, BurstTime = .26;
    internal const double WidthNeeded = Capacity * Pitch + 30;
    private sealed record Balloon(Point Start, Point End, double At, double Duration, int Slot, int Stack)
    {
        internal double Burst = double.PositiveInfinity;
        internal double Land => At + Duration;
        internal bool Landed;
        internal Vector Shift, Velocity;
        internal Point Position => End + Shift;
    }
    private readonly List<Balloon> items = [];
    private double now;
    private Point? wind;
    private double lastRub = double.NegativeInfinity;
    internal bool Empty => items.Count == 0;
    internal event Action<int>? Popped;
    internal event Action<double>? Rubbed;
    internal bool Blowing => wind.HasValue;
    internal bool NeedsRoom => Blowing || items.Any(b => b.Shift.Y > 4);
    internal bool HasFlight => items.Any(b => now < b.Land);
    private static readonly Pen StringPen = new(new SolidColorBrush(Color.FromArgb(192, 254, 180, 189)), .9);
    private static readonly Brush Knot = new SolidColorBrush(Color.FromRgb(191, 38, 66));

    private static Point SlotCenter(int slot) => new(24 + slot * Pitch, 10.5 + Math.Sin(2.3 * slot));

    internal void SetWind(Point? pointer)
    {
        wind = pointer is Point p && p.X >= -160 && p.X <= WidthNeeded + 160 && p.Y >= -10 && p.Y <= 220
            ? p : null;
    }

    internal void Add(Point start, double seconds)
    {
        // Fill the nearest gap. A busy desktop gets stacks in one bounded row
        // instead of more rows covering tabs and window controls.
        var occupied = items.Where(b => double.IsInfinity(b.Burst)).GroupBy(b => b.Slot)
            .ToDictionary(group => group.Key, group => group.Last());
        int slot = Enumerable.Range(0, Capacity)
            .OrderBy(i => occupied.TryGetValue(i, out var existing) ? existing.Stack : 0)
            .ThenBy(i => start.Y < 29 && SlotCenter(i).X > start.X - 210 && SlotCenter(i).X < start.X + 34)
            .ThenBy(i => Math.Abs(SlotCenter(i).X - start.X)).First();
        int stack = 1;
        if (occupied.TryGetValue(slot, out var below)) stack = below.Stack + 1;
        Point end = SlotCenter(slot);
        double duration = Math.Clamp(.68 + (end - start).Length / 460, .78, 4.6);
        items.Add(new Balloon(start, end, seconds, duration, slot, stack));
        Advance(seconds);
    }

    internal bool Advance(double seconds)
    {
        double elapsed = Math.Max(0, seconds - now);
        now = seconds;
        items.RemoveAll(b => now >= b.Burst + BurstTime);
        // Fold a newly landed balloon into any previous occupant of its slot.
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var b = items[i];
            if (b.Stack <= 1 || now < b.Land) continue;
            for (int j = i - 1; j >= 0; j--)
                if (items[j].Slot == b.Slot && double.IsInfinity(items[j].Burst)) { items.RemoveAt(j); i--; }
        }
        foreach (var b in items)
        {
            if (b.Landed || now < b.Land) continue;
            b.Landed = true;
            if (now - b.Land > .25) continue;
            // Let the incoming balloon tip into the closest neighbor. The
            // contact itself transfers the nudge and triggers the sound.
            var neighbor = items.Where(a => a != b && a.Landed && double.IsInfinity(a.Burst))
                .MinBy(a => (a.Position - b.End).LengthSquared);
            if (neighbor != null && (neighbor.Position - b.End).Length < 23)
                b.Velocity = new(98 * Math.Sign(neighbor.Position.X - b.End.X), 27);
        }
        // A long break can mean a sleeping PC or simply a still row. Don't
        // integrate the entire pause or play old collisions on wake.
        if (elapsed > 3)
            foreach (var b in items) b.Shift = b.Velocity = default;
        double remaining = Math.Min(.08, elapsed);
        while (remaining > 0)
        {
            double step = Math.Min(1.0 / 120, remaining);
            Move(step);
            remaining -= step;
        }
        InvalidateVisual();
        return !Empty && (Blowing || items.Any(b => !b.Landed || !double.IsInfinity(b.Burst) ||
            b.Shift != default || b.Velocity != default));
    }

    private void Move(double dt)
    {
        foreach (var b in items)
        {
            if (!b.Landed || !double.IsInfinity(b.Burst)) continue;
            Vector force = -36 * b.Shift - 7 * b.Velocity;
            if (wind is Point pointer)
            {
                // Fan out along the ceiling, curling down around the pointer.
                Vector away = b.Position - pointer;
                double strength = Math.Pow(Math.Max(0, 1 - away.Length / 215), 2);
                double eddy = Math.Sin(7 * now + b.Slot * 1.7);
                force.X += strength * (4900 * Math.Tanh(away.X / 27) + 850 * eddy);
                force.Y += strength * (1850 + 950 * Math.Tanh(away.Y / 32) - 750 * eddy);
            }
            b.Velocity += force * dt;
            b.Shift += b.Velocity * dt;
            if (b.Position.X < 9 || b.Position.X > WidthNeeded - 9)
            {
                b.Shift.X = Math.Clamp(b.Position.X, 9, WidthNeeded - 9) - b.End.X;
                b.Velocity.X *= -.35;
            }
            if (b.Position.Y < 8.5 || b.Position.Y > 102)
            {
                b.Shift.Y = Math.Clamp(b.Position.Y, 8.5, 102) - b.End.Y;
                b.Velocity.Y *= -.28;
            }
            if (!Blowing && b.Shift.LengthSquared < .01 && b.Velocity.LengthSquared < .25)
                b.Shift = b.Velocity = default;
        }

        const double diameter = 14.5;
        for (int i = 0; i < items.Count; i++)
        {
            var a = items[i];
            if (!a.Landed || !double.IsInfinity(a.Burst)) continue;
            for (int j = 0; j < i; j++)
            {
                var b = items[j];
                if (!b.Landed || !double.IsInfinity(b.Burst)) continue;
                Vector normal = b.Position - a.Position;
                if (normal.LengthSquared >= diameter * diameter) continue;
                double distance = normal.Length;
                normal = distance > .001 ? normal / distance : new Vector(Math.Sign(b.Slot - a.Slot), 0);
                double closing = Vector.Multiply(a.Velocity - b.Velocity, normal);
                // Soft compression keeps the balloons from locking in place
                // when they pass each other on the way back to their slots.
                Vector impulse = normal * (.79 * Math.Max(0, closing) + 1150 * (diameter - distance) * dt);
                a.Velocity -= impulse;
                b.Velocity += impulse;
                if (closing > 23 && now - lastRub >= .38)
                {
                    lastRub = now;
                    Rubbed?.Invoke(closing);
                }
            }
        }
    }

    internal bool Sweep(Point from, Point to, double seconds)
    {
        if (Blowing) return false;
        Vector travel = to - from;
        if (travel.LengthSquared == 0) return false;
        List<(Balloon Item, double Along)>? hits = null;
        foreach (var b in items)
        {
            if (seconds < b.Land || !double.IsInfinity(b.Burst)) continue;
            double u = Math.Clamp(Vector.Multiply(b.Position - from, travel) / travel.LengthSquared, 0, 1);
            if ((b.Position - (from + u * travel)).LengthSquared > 12 * 12) continue;
            (hits ??= []).Add((b, u));
        }
        if (hits == null) return false;
        hits.Sort((a, b) => a.Along.CompareTo(b.Along));
        double spacing = BalloonPop.Spacing(hits.Count);
        for (int i = 0; i < hits.Count; i++) hits[i].Item.Burst = seconds + spacing * i;
        Popped?.Invoke(hits.Count);
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var b in items)
        {
            if (now >= b.Burst)
            {
                BubbleField.Pop(dc, b.Position, (now - b.Burst) / BurstTime, b.Slot);
                continue;
            }
            double u = Math.Clamp((now - b.At) / b.Duration, 0, 1);
            // Start at the speed of the separating droplet, then drift to a stop.
            double lift = Math.Min(1, 32 * b.Duration / Math.Max(1, b.Start.Y - b.End.Y));
            double travel = BadgeMotion.Smooth(u) + lift * u * (1 - u) * (1 - u);
            double gust = Math.Sin(u * Math.PI) * Math.Sin(u * 7 + b.Slot * 1.9);
            double x = b.Start.X + (b.End.X - b.Start.X) * BadgeMotion.Smooth(u) + 8 * gust;
            double y = b.Start.Y + (b.End.Y - b.Start.Y) * travel;
            x += b.Shift.X;
            y += b.Shift.Y;
            gust += Math.Clamp(b.Velocity.X / 110, -1.8, 1.8);
            double form = BadgeMotion.Smooth(u * 5);
            dc.PushTransform(new TranslateTransform(Math.Clamp(x, 8, WidthNeeded - 8), y));
            dc.PushTransform(new RotateTransform(9 * gust + 3 * Math.Sin(b.Slot)));
            if (b.Stack > 1 && u >= 1)
                dc.DrawEllipse(BubbleField.Skin, BubbleField.Edge, new Point(3.5, 2.7), 5.6, 6.5);
            if (form > 0)
            {
                dc.PushOpacity(form);
                var thread = new StreamGeometry();
                using (var g = thread.Open())
                {
                    g.BeginFigure(new Point(0, 8), false, false);
                    g.BezierTo(new Point(3, 11), new Point(-3, 13), new Point(1 - 4 * gust, 16), true, false);
                }
                dc.DrawGeometry(null, StringPen, thread);
                dc.DrawEllipse(Knot, null, new Point(0, 8.2), 1.45, 1.05);
                dc.Pop();
            }
            dc.DrawEllipse(BubbleField.Skin, BubbleField.Edge, new Point(), 5.45 + 1.2 * form, 5.45 + 2.15 * form);
            dc.DrawEllipse(Brushes.MistyRose, null, new Point(-2.4, -3.2), 1.42, 1.14);
            dc.DrawEllipse(Brushes.MistyRose, null, new Point(-3.8, -.9), .55, .58);
            dc.Pop();
            dc.Pop();
        }
    }
}
