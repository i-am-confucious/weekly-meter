using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace WeeklyMeter;

// This window is never activated. Its lifetime is limited to the celebration.
internal sealed class Celebration : Window
{
    private readonly Burst artwork;
    private readonly Stopwatch elapsed = new();
    private readonly bool playMotion;
    private readonly DispatcherTimer end = new() { Interval = TimeSpan.FromSeconds(3.15) };
    private SoundPlayer? sound;
    private Stream? stream;

    internal Celebration(Window meter, bool preview, double? remaining, LimitWindow window, bool animate, int volume)
    {
        Owner = meter;
        Title = Burst.Heading(window) + (preview ? " preview" : "");
        Width = 476;
        Height = 292;
        Left = meter.Left;
        Top = meter.Top;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = ShowInTaskbar = Focusable = IsHitTestVisible = false;
        Topmost = true;
        artwork = new Burst(preview, remaining, animate, window);
        Content = artwork;
        SourceInitialized += (_, _) => Desktop.PlaceEffect(this, meter);
        Loaded += (_, _) =>
        {
            Desktop.PlaceEffect(this, meter);
            if (volume <= 0) return;
            try
            {
                using var source = typeof(Celebration).Assembly.GetManifestResourceStream("WeeklyMeter.Reset.wav");
                if (source == null) return;
                var bytes = new byte[source.Length];
                source.ReadExactly(bytes);
                // Embedded stereo PCM16 with a canonical WAV header.
                if (!bytes.AsSpan(36, 4).SequenceEqual("data"u8) || BitConverter.ToInt16(bytes, 34) != 16) return;
                BalloonPop.Scale(MemoryMarshal.Cast<byte, short>(bytes.AsSpan(44)), volume);
                stream = new MemoryStream(bytes);
                sound = new SoundPlayer(stream);
                sound.Load();
            }
            catch { sound?.Dispose(); sound = null; }
        };
        ContentRendered += Start;
        playMotion = animate;
        end.Tick += (_, _) => Close();
        Closed += (_, _) =>
        {
            ContentRendered -= Start;
            CompositionTarget.Rendering -= Draw;
            end.Stop();
            elapsed.Stop();
            sound?.Dispose();
            stream?.Dispose();
        };
    }

    private void Start(object? sender, EventArgs e)
    {
        ContentRendered -= Start;
        elapsed.Start();
        end.Start();
        if (playMotion) CompositionTarget.Rendering += Draw;
        try { sound?.Play(); }
        catch { /* A disconnected output device must not interrupt the display. */ }
    }

    private void Draw(object? sender, EventArgs e)
    {
        artwork.Seek(elapsed.Elapsed.TotalSeconds);
    }
}

// Draw only while visible. All timing is in seconds rather than frame counts.
internal sealed class Burst : FrameworkElement
{
    private readonly record struct Piece(double Delay, double X, double Y, double Vx, double Vy,
        double Drag, double Gravity, double Spin, double Phase, double Size, int Shape, Brush Color);
    private readonly Piece[] pieces;
    private readonly string heading, subtitle;
    private readonly bool animate;
    private double time;
    private static readonly Brush Mint = Ink(106, 237, 199), Gold = Ink(255, 211, 118),
        Panel = Ink(18, 28, 35), White = Ink(244, 250, 251), Inner = Ink(31, 59, 59);
    private static readonly Brush[] Palette = [Mint, Gold, Ink(249, 136, 138), Ink(164, 151, 255), Ink(114, 207, 255), White];
    private static readonly Geometry Star = Geometry.Parse("M0,-1 Q.11,-.12 .84,0 Q.11,.12 0,1 Q-.11,.12 -.84,0 Q-.11,-.12 0,-1 Z");

    private static Brush Ink(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    internal static string Heading(LimitWindow window) =>
        window == LimitWindow.FiveHour ? "5-hour reset" : "Weekly reset";

    internal Burst(bool preview, double? remaining, bool animate, LimitWindow window = LimitWindow.Weekly)
    {
        this.animate = animate;
        heading = Heading(window);
        subtitle = preview ? "Preview" : remaining is double pct ? $"{pct:0.#}% left" : "Allowance renewed";
        var rng = new Random(821);
        double Pick(double low, double high) => low + rng.NextDouble() * (high - low);
        pieces = new Piece[animate ? 76 : 0];
        for (int i = 0; i < pieces.Length; i++)
        {
            int side = i % 2 == 0 ? -1 : 1;
            double speed = Pick(78, 272);
            double tilt = Pick(-.28, 1.52);
            pieces[i] = new Piece((i < 42 ? 0 : .19) + Pick(0,.09), side * Pick(36, 91), Pick(-8, 13),
                side * Math.Sin(tilt) * speed, -Math.Cos(tilt) * speed, Pick(1.0, 1.65),
                Pick(190, 275), Pick(-410, 410), Pick(0, 6.28), Pick(2.8, 5.4),
                i % 6, Palette[rng.Next(Palette.Length)]);
        }
    }

    internal void Seek(double seconds)
    {
        time = seconds;
        InvalidateVisual();
    }

    private static double Clamp(double value) => Math.Clamp(value, 0, 1);
    private static double Smooth(double v) { v = Clamp(v); return v * v * (3 - 2 * v); }
    private static void Spark(DrawingContext dc, double x, double y, double radius, Brush fill)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        dc.PushTransform(new ScaleTransform(radius, radius));
        dc.DrawGeometry(fill, null, Star);
        dc.Pop(); dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double t = time, exit = Smooth((t - 2.53) / .55);
        double appear = Smooth((t + .025) / .16);
        var origin = new Point(RenderSize.Width / 2, RenderSize.Height / 2);
        dc.PushTransform(new TranslateTransform(origin.X, origin.Y));
        dc.PushOpacity(animate ? appear * (1 - exit) : 1);
        if (animate)
        {
            foreach (var p in pieces) DrawPiece(dc, p, t - p.Delay);
            foreach (double delay in new[] { 0.0, .21 })
            {
                double v = Clamp((t - delay) / .76);
                if (v <= 0 || v >= 1) continue;
                dc.PushOpacity(.46 * (1 - v) * (1 - v));
                double r = 16 + 82 * (1 - Math.Pow(1 - v, 2));
                dc.DrawEllipse(null, new Pen(delay > 0 ? Gold : Mint, 2), new Point(-66, 0), r, r);
                dc.Pop();
            }
            double scale = 1 - .24 * Math.Exp(-8 * t) * Math.Cos(t * 16) - .04 * exit;
            dc.PushTransform(new ScaleTransform(scale, scale));
        }

        var box = new Rect(-107, -35, 214, 70);
        for (int j = 8; j >= 1; j--)
        {
            dc.PushOpacity(.055);
            dc.DrawRoundedRectangle(Brushes.Black, null, new Rect(-107-j, -32-j, 214+2*j, 70+2*j), 21+j, 21+j);
            dc.Pop();
        }
        dc.DrawRoundedRectangle(Panel, new Pen(Ink(76, 133, 120), 1.2), box, 20, 20);
        dc.DrawRoundedRectangle(null, new Pen(Ink(36, 61, 63), 1), new Rect(-104, -32, 208, 64), 17, 17);

        var center = new Point(-68, 0);
        dc.DrawEllipse(Inner, null, center, 21, 21);
        var pen = new Pen(Mint, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        double fraction = animate ? Smooth((t + .04) / .46) : 1;
        if (fraction >= 1) dc.DrawEllipse(null, pen, center, 20, 20);
        else
        {
            double a = fraction * 2 * Math.PI;
            var ring = new StreamGeometry();
            using (var line = ring.Open())
            {
                line.BeginFigure(new Point(-68, -20), false, false);
                line.ArcTo(new Point(-68 + 20 * Math.Sin(a), -20 * Math.Cos(a)),
                    new Size(20, 20), 0, fraction > .5, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, pen, ring);
        }
        double check = animate ? Smooth((t - .18) / .26) : 1;
        if (check > 0)
        {
            Point a = new(-76, 0), b = new(-70.5, 5.4), c = new(-60, -6);
            dc.DrawLine(pen, a, a + Clamp(check * 3) * (b - a));
            if (check > 1.0 / 3) dc.DrawLine(pen, b, b + Clamp((check * 3 - 1) / 2) * (c - b));
        }
        double pulse = animate ? 1 + .2 * Math.Sin(t * 7) : 1;
        Spark(dc, -50, -16, 7 * pulse, Gold);
        Spark(dc, -85, 17, 4 / pulse, White);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        void Label(string text, double y, double size, Brush color) =>
            dc.DrawText(new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, color, dpi), new Point(-33, y));
        Label(heading, -23, 18, White);
        Label(subtitle, 2, 14, Mint);

        if (animate) dc.Pop();
        dc.Pop(); dc.Pop();
    }

    private static void DrawPiece(DrawingContext dc, Piece p, double t)
    {
        if (t < 0 || t > 2.55) return;
        double travel = (1 - Math.Exp(-p.Drag * t)) / p.Drag;
        double x = p.X + p.Vx * travel + 9 * Math.Sin(t * 6 + p.Phase) * t;
        double y = p.Y + p.Vy * travel + p.Gravity * (t - travel) / p.Drag;
        double opacity = (1 - Smooth((t - 1.24) / 1.08)) *
            Clamp((232 - Math.Abs(x)) / 31) * Clamp((141 - Math.Abs(y)) / 38);
        if (opacity <= 0) return;
        dc.PushOpacity(opacity);
        dc.PushTransform(new TranslateTransform(x,y));
        dc.PushTransform(new RotateTransform(p.Phase * 57 + p.Spin * t));
        double s = p.Size;
        if (p.Shape == 0) Spark(dc, 0, 0, 1.4 * s, p.Color);
        else if (p.Shape == 1) dc.DrawEllipse(p.Color, null, new Point(), .65*s, .65*s);
        else
        {
            double w = s * (.17 + Math.Abs(Math.Cos(9*t + p.Phase)));
            dc.DrawRoundedRectangle(p.Color, null, new Rect(-w/2, -s, w, 2*s), .85, .85);
        }
        dc.Pop(); dc.Pop(); dc.Pop();
    }
}
