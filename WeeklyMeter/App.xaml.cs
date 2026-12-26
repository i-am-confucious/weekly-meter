using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WeeklyMeter;

public partial class App : Application
{
    private EventWaitHandle? show;
    private RegisteredWaitHandle? listener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        using var ready = UpdateInstaller.Accept(e.Args, out var ticket);
        show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\WeeklyMeter.Show.v1", out bool first);
        if (!first && ready == null)
        {
            show.Set();
            Shutdown();
            return;
        }
        var meter = new Meter { Upgraded = ready != null };
        MainWindow = meter;
        listener = ThreadPool.RegisterWaitForSingleObject(show,
            (_, _) => Dispatcher.InvokeAsync(meter.Reveal), null, -1, false);
        meter.Show();
        if (ready != null)
        {
            ready.Set();
            _ = UpdateInstaller.Cleanup(ticket);
        }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        show?.Dispose();
        base.OnExit(e);
    }
}

internal static class Desktop
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Key = "WeeklyMeter";
    private static string Command => "\"" + Environment.ProcessPath + "\"";
    internal static bool AutoStart
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunPath);
                return string.Equals(k?.GetValue(Key) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunPath);
            if (value) k.SetValue(Key, Command);
            else k.DeleteValue(Key, false);
        }
    }

    private static readonly string PositionFile =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WeeklyMeter", "position.txt");
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { internal int Size; internal Rect Area, Work; internal uint Flags; }
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Rect rect, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(nint handle, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint handle, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint handle, int index, int value);

    // A balloon can rise through a shared edge into the display directly above
    // the primary. Probe at the badge, so an offset screen or a gap can't send
    // the balloon into an invisible part of the virtual desktop.
    private static Rect BalloonCeiling(MonitorInfo source, int badgeX, int width)
    {
        const uint primary = 1;
        if ((source.Flags & primary) == 0) return source.Work;
        var top = source.Area.Top;
        var probe = new Rect { Left = badgeX, Right = badgeX + 1, Top = top - 1, Bottom = top };
        var monitor = MonitorFromRect(ref probe, 0);
        var above = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref above) || above.Area.Bottom != top)
            return source.Work;
        var shared = above.Work;
        shared.Left = Math.Max(shared.Left, source.Work.Left);
        shared.Right = Math.Min(shared.Right, source.Work.Right);
        return shared.Right - shared.Left >= width && badgeX >= shared.Left && badgeX < shared.Right
            ? shared : source.Work;
    }

    // Position click-through effects in physical pixels across mixed-DPI monitors.
    internal static void PlaceEffect(Window effect, Window meter, Point? anchor = null, bool dockTop = false)
    {
        var hwnd = new WindowInteropHelper(effect).Handle;
        const int exStyle = -20, transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
        SetWindowLongW(hwnd, exStyle, GetWindowLongW(hwnd, exStyle) | transparent | toolWindow | noActivate);
        if (!GetWindowRect(new WindowInteropHelper(meter).Handle, out var source) ||
            !GetWindowRect(hwnd, out var rect)) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromRect(ref source, 2), ref info)) return;
        var screen = info.Work;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        int x = (source.Left + source.Right - width) / 2;
        int y = source.Bottom + height * 3 / 4 <= screen.Bottom
            ? source.Bottom - height / 5 : source.Top - height * 4 / 5;
        if (anchor is Point center)
        {
            if (dockTop) screen = BalloonCeiling(info, (int)Math.Round(center.X), width);
            x = (int)Math.Round(center.X) - width / 2;
            y = (int)Math.Round(center.Y) - height / 2;
        }
        x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - width));
        y = dockTop ? screen.Top : Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - height));
        SetWindowPos(hwnd, new nint(-1), x, y, 0, 0, 0x11);
    }

    public static void Place(Window widget, bool restore)
    {
        var hwnd = new WindowInteropHelper(widget).Handle;
        if (!GetWindowRect(hwnd, out var r)) return;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        bool fallback = false;
        if (restore)
        {
            fallback = true;
            try
            {
                string[] coords = File.ReadAllLines(PositionFile);
                if (coords.Length == 2 && int.TryParse(coords[0], out var x) && int.TryParse(coords[1], out var y))
                {
                    r = new Rect { Left = x, Top = y, Right = x + w, Bottom = y + h };
                    fallback = false;
                }
            }
            catch { }
        }
        var monitor = fallback ? 0 : MonitorFromRect(ref r, 0);
        if (monitor == 0)
        {
            fallback = true;
            var origin = new Rect { Right = 1, Bottom = 1 };
            monitor = MonitorFromRect(ref origin, 1);
        }
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info)) return;
        var a = info.Work;
        int margin = Math.Max(10, w / 14);
        int left = fallback ? a.Right - w - margin : Math.Clamp(r.Left, a.Left, Math.Max(a.Left, a.Right - w));
        int top = fallback ? a.Top + (int)Math.Round(h * .91)
                           : Math.Clamp(r.Top, a.Top, Math.Max(a.Top, a.Bottom - h));
        SetWindowPos(hwnd, new nint(-1), left, top, 0, 0, 0x11);
        if (restore) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PositionFile)!);
            File.WriteAllLines(PositionFile, [left.ToString(), top.ToString()]);
        }
        catch { }
    }
}
