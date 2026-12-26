using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using static WeeklyMeter.BadgeMotion;

namespace WeeklyMeter;

// The badge itself stays in the meter. Only the moving droplets need room
// outside its bounds. This owned window never activates or accepts input.
internal sealed class BadgeEffect : Window
{
    private readonly Stopwatch clock = new();
    private readonly DispatcherTimer cutoff = new();
    private readonly Meter meter;
    private readonly BadgeMotion motion;
    private readonly BubbleField field;
    private int launched, displayed, sounded;

    internal BadgeEffect(Meter meter, BadgeMotion motion, bool keepBalloons)
    {
        this.meter = meter;
        this.motion = motion;
        displayed = motion.CountAt(0);
        Owner = meter;
        Width = 176;
        Height = 160;
        Left = meter.Left;
        Top = meter.Top;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = ShowActivated = Focusable = IsHitTestVisible = false;
        Topmost = true;
        Content = field = new BubbleField(motion) { KeepBalloons = keepBalloons };
        // The center of the badge's right cap stays put, even at 9 → 10.
        Point anchor = meter.PointToScreen(new Point(meter.ActualWidth - 11, 10));
        SourceInitialized += (_, _) => Desktop.PlaceEffect(this, meter, anchor);
        Loaded += (_, _) =>
        {
            Desktop.PlaceEffect(this, meter, anchor);
            field.Anchor = PointFromScreen(anchor);
            clock.Start();
            CompositionTarget.Rendering += Tick;
            cutoff.Start();
        };
        // Release resources even if Windows suspends rendering.
        cutoff.Interval = TimeSpan.FromSeconds(motion.Duration + .25);
        cutoff.Tick += (_, _) => Close();
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= Tick;
            cutoff.Stop();
            clock.Stop();
        };
    }

    internal void FinishDepartures(double t = double.MaxValue)
    {
        if (motion.Rising || !field.KeepBalloons) return;
        while (launched < motion.Drops && t >= motion.Contact(launched))
        {
            meter.ReleaseBalloon(field.LaunchOffset(launched++));
        }
    }

    private void Tick(object? sender, EventArgs e)
    {
        double t = clock.Elapsed.TotalSeconds;
        if (!SystemParameters.ClientAreaAnimation) { Close(); return; }
        FinishDepartures(t);
        if (t >= motion.Duration) { Close(); return; }
        if (!motion.Rising && sounded < motion.Drops && t >= motion.SplitCue(sounded))
        {
            while (sounded < motion.Drops && t >= motion.SplitCue(sounded)) sounded++;
            if (t < motion.Contact(sounded - 1)) meter.PlaySplit();
        }
        int count = motion.CountAt(t);
        meter.PaintBadge(count, motion.ScaleAt(t));
        // Play once on the frame the number changes. A skipped frame should
        // not replay several sounds or fire on a cancelled transition.
        if (count > displayed) meter.PlayMerge();
        displayed = count;
        field.BadgeWidth = meter.ActiveBadge.ActualWidth;
        field.Seek(t);
    }
}

internal sealed class BubbleField(BadgeMotion motion) : FrameworkElement
{
    internal Point Anchor { get; set; }
    internal bool KeepBalloons { get; init; }
    internal double BadgeWidth { get; set; } = 18;
    private const double Reach = 27;
    internal Vector LaunchOffset(int index)
    {
        // Fan simultaneous droplets out. Even at a screen edge there must
        // be room for the whole droplet to peel off before it starts floating.
        double offset = (index % 3) switch { 1 => -.22, 2 => .19, _ => 0 };
        if (Anchor.Y < 48)
        {
            double rise = Math.Min(Math.Max(0, Anchor.Y - 8), Reach * Math.Sin(.57 + offset));
            return new(-Math.Sqrt(Reach * Reach - rise * rise), -rise);
        }
        double x = Math.Min(Math.Max(0, ActualWidth - Anchor.X - 7), Reach * Math.Sin(.54 + offset));
        return new(x, -Math.Sqrt(Reach * Reach - x * x));
    }
    private double time;
    private static readonly Brush Red = BrushFor(217, 48, 70), Bright = BrushFor(255, 103, 119),
        Glint = BrushFor(255, 230, 230);
    internal static readonly Pen Edge = new(new SolidColorBrush(Color.FromArgb(142, 53, 14, 27)), .85);
    internal static readonly Brush Skin = new RadialGradientBrush
    {
        GradientOrigin = new Point(.32, .23), Center = new Point(.45, .4), RadiusX = .66, RadiusY = .66,
        GradientStops = [new(Color.FromRgb(255, 122, 132), 0), new(Color.FromRgb(231, 53, 74), .52),
                         new(Color.FromRgb(186, 30, 61), .85), new(Color.FromRgb(251, 90, 109), 1)]
    };

    private static Brush BrushFor(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    internal void Seek(double seconds)
    {
        time = seconds;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new TranslateTransform(Anchor.X, Anchor.Y));
        bool hasParent = motion.CountAt(time) > 0;
        double radius = 8 * motion.ScaleAt(time);
        // Do not paint over the live number, including the wider two-digit pill.
        if (hasParent)
        {
            var clip = new GeometryGroup { FillRule = FillRule.EvenOdd };
            clip.Children.Add(new RectangleGeometry(new Rect(-Anchor.X, -Anchor.Y, ActualWidth, ActualHeight)));
            double extra = Math.Max(0, BadgeWidth - 18);
            clip.Children.Add(new RectangleGeometry(new Rect(1 - radius - extra, 1 - radius, 2 * radius - 2 + extra, 2 * radius - 2),
                radius - 1, radius - 1));
            dc.PushClip(clip);
        }
        for (int i = 0; i < motion.Drops; i++)
        {
            double t = motion.LocalTime(i, time);
            if (t < 0) break;
            if (motion.Rising) Arrive(dc, t, i, hasParent, radius);
            else Depart(dc, t, i, hasParent, radius);
        }
        if (hasParent) dc.Pop();
        dc.Pop();
    }

    private void Arrive(DrawingContext dc, double t, int i, bool parent, double radius)
    {
        if (t >= MergeAt)
        {
            // A brief ripple travels out from the contact, leaving the number clear.
            double p = (t - MergeAt) / .31;
            if (p < 1)
            {
                double r = 9 + 6 * (1 - Math.Pow(1 - p, 2));
                dc.PushOpacity(.5 * (1 - p) * (1 - p));
                dc.DrawEllipse(null, new Pen(Bright, 1.45 - p), new Point(), r, r);
                dc.Pop();
            }
            return;
        }
        // Slow near contact, then let surface tension draw the lobe in.
        const double approach = .36;
        double u = Math.Min(1, t / approach);
        double v = Math.Max(0, (t - approach) / (MergeAt - approach));
        double pull = v * (.48 + .52 * v);
        double sway = Math.Sin(u * 4.8 + i * 2.4);
        double x = Math.Min(ActualWidth - Anchor.X - 7, 14.5 + 3.3 * sway);
        double y = 22.5 + (Math.Min(58, ActualHeight - Anchor.Y - 5) - 22.5) * (1 - u) * (1 - .5 * u);
        double k = 1 - pull * (parent ? .91 : 1);
        double size = (5.45 + .32 * Math.Sin(i * 2)) * Smooth(t / .13);
        size += (parent ? -1.1 : 2.55) * Smooth((v - .55) / .45);
        DrawDrop(dc, new Point(x * k, y * k), size, parent, radius);
    }

    private void Depart(DrawingContext dc, double t, int i, bool parent, double radius)
    {
        if (t >= SplitAt + FloatTime + PopTime || (KeepBalloons && t >= SplitAt)) return;
        // Near a top edge, curl left above the meter instead of popping off-screen.
        bool lowCeiling = Anchor.Y < 48;
        double u = Math.Clamp((t - SplitAt) / FloatTime, 0, 1);
        double drift = u * (1.6 - .6 * u);
        double lift = Math.Max(11, Math.Min(56, Anchor.Y - 15));
        double a = Math.Min(1, t / SplitAt);
        double stretch = .14 + .86 * a * (1.24 - .24 * a);
        double sway = Math.Sin(u * 5 + i * 1.9) * Smooth(u * 5);
        var offset = LaunchOffset(i);
        double x = offset.X + (lowCeiling ? -41 * drift : 3 * sway + 3 * u);
        double y = offset.Y - (lift + offset.Y) * drift;
        if (lowCeiling) y += 1.5 * sway;
        else x = Math.Min(ActualWidth - Anchor.X - 7 - 7 * u, x);
        var center = new Point(x * stretch, y * stretch);
        if (u >= 1) { Pop(dc, center, (t - SplitAt - FloatTime) / PopTime, i); return; }
        double r = 5.45 * Smooth(t / .205) + 1.3 * Smooth((u - .85) / .15);
        DrawDrop(dc, center, r, parent, radius);
    }

    private static void DrawDrop(DrawingContext dc, Point c, double r, bool parent, double radius)
    {
        if (r < .08) return;
        double distance = ((Vector)c).Length;
        double free = parent ? Smooth((distance - 11) / (Reach - 11)) : 1;
        // Elongate along the pull, keeping the projected area of the bead constant.
        double length = 1 + .23 * Math.Sin(Math.PI * free);
        double rx = r * length, ry = r / length;
        dc.PushTransform(new RotateTransform(Math.Atan2(c.Y, c.X) * 180 / Math.PI));
        if (free < 1) Bridge(dc, distance, radius, rx, ry, free);
        Point tip = new(distance, 0);
        dc.DrawEllipse(Red, null, tip, rx, ry);
        dc.PushOpacity(.15 + .85 * free);
        dc.DrawEllipse(Skin, free >= .98 ? Edge : null, tip, rx, ry);
        dc.Pop();
        dc.Pop();
        dc.PushOpacity(.2 + .8 * free);
        dc.DrawEllipse(Glint, null, new Point(c.X - .32 * r, c.Y - .4 * r), .225 * r, .175 * r);
        dc.DrawEllipse(Glint, null, new Point(c.X - .53 * r, c.Y - .07 * r), .085 * r, .085 * r);
        dc.Pop();
    }

    // Draw in the local axis of the pull. Each side meets the other half
    // with a horizontal tangent at the narrowest part of the liquid.
    private static void Bridge(DrawingContext dc, double d, double radius, double rx, double ry, double free)
    {
        if (d < radius || ry < 1) return;
        double pinch = Smooth((Reach - d) / 2.5);
        double w = .81 * radius * pinch, v = .9 * ry * pinch;
        double x = Math.Sqrt(radius * radius - w * w) - .55;
        double end = d - rx * Math.Sqrt(1 - .81 * pinch * pinch) + .4;
        if (end <= x) return;
        double mid = (x + end) * .5, neck = Math.Min(w, v) * (.14 + .84 * (1 - free));
        double handle = (end - x) * .19;
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(new Point(x, -w), true, true);
            g.BezierTo(new(x + handle, -w), new(mid - 1.4 * handle, -neck), new(mid, -neck), true, false);
            g.BezierTo(new(mid + 1.4 * handle, -neck), new(end - handle, -v), new(end, -v), true, false);
            g.LineTo(new Point(end, v), true, false);
            g.BezierTo(new(end - handle, v), new(mid + 1.4 * handle, neck), new(mid, neck), true, false);
            g.BezierTo(new(mid - 1.4 * handle, neck), new(x + handle, w), new(x, w), true, false);
        }
        dc.DrawGeometry(Red, null, path);
    }

    internal static void Pop(DrawingContext dc, Point c, double t, int seed)
    {
        double spread = 1 - Math.Pow(1 - t, 3);
        dc.PushOpacity(1 - Smooth(t));
        if (t < .6)
        {
            double r = 5 + spread * 6;
            dc.PushOpacity(1 - t / .6);
            dc.DrawEllipse(null, new Pen(Bright, 2 * (1 - t / .6)), c, r, r);
            dc.Pop();
        }
        for (int i = 0; i < 7; i++)
        {
            double angle = i * Math.Tau / 7 + .35 + seed;
            double d = 5 + (7 + (i % 3) * 1.7) * spread;
            var p = c + new Vector(d * Math.Cos(angle), d * Math.Sin(angle) + t * t * 3);
            double s = (1.45 - .22 * (i % 3)) * (1 - t);
            dc.DrawEllipse(i % 3 == 0 ? Glint : Bright, null, p, s, s);
        }
        dc.Pop();
    }
}
