using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WeeklyMeter;

internal sealed record SkydiveStatus(bool? Running, bool? Microphone, DateTimeOffset? Started = null)
{
    public static readonly SkydiveStatus Unknown = new(null, null);
    public static readonly SkydiveStatus Stopped = new(false, null);
    public bool Listening => Running == true && Microphone == true;
    public string Status => Running switch
    {
        null => "Status unavailable",
        false => "Not running",
        _ => Microphone switch { true => "Listening", false => "Mic idle", null => "Mic unknown" }
    };
    public string Caption => Running switch
    {
        true when Started is DateTimeOffset time && time.LocalDateTime.Date == DateTime.Today =>
            $"Running since {time.ToLocalTime():t}",
        true when Started is DateTimeOffset time => $"Running since {time.ToLocalTime():MMM d}",
        true => "Running",
        _ => "Desktop app"
    };
    public string Explanation => Running switch
    {
        false => "No Skydive process detected in this Windows session.",
        null => "Windows couldn’t verify the Skydive process.",
        _ => Microphone switch
        {
            true => "Windows reports an active microphone stream for Skydive.\nThis can include silence or a muted microphone.",
            false => "Skydive is running. No active microphone stream was detected.",
            null => "Skydive is running. Windows couldn’t confirm microphone activity."
        }
    };
}

// The package hosts other audio features. Only attribute a stream to the
// Skydive executable in the current desktop session, never to the whole package.
internal static class Skydive
{
    private const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    internal static bool IsSkydive(string package, string image) =>
        package.Equals(Family, StringComparison.OrdinalIgnoreCase) &&
        image.EndsWith(@"\skydive\Skydive.exe", StringComparison.OrdinalIgnoreCase);

    internal static SkydiveStatus Read()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            var pids = new HashSet<int>();
            DateTimeOffset? start = null;
            bool uncertain = false;
            foreach (var p in Process.GetProcessesByName("Skydive"))
            {
                using (p)
                {
                    try
                    {
                        if (p.SessionId != current.SessionId) continue;
                        using var handle = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, p.Id);
                        if (handle.IsInvalid) { uncertain = true; continue; }
                        var family = new StringBuilder(256);
                        int size = family.Capacity;
                        int result = GetPackageFamilyName(handle, ref size, family);
                        if (result == 15700) continue; // APPMODEL_ERROR_NO_PACKAGE
                        if (result != 0) { uncertain = true; continue; }
                        var image = new StringBuilder(1024);
                        size = image.Capacity;
                        if (!QueryFullProcessImageNameW(handle, 0, image, ref size)) { uncertain = true; continue; }
                        if (!IsSkydive(family.ToString(), image.ToString())) continue;
                        pids.Add(p.Id);
                        if (GetProcessTimes(handle, out long created, out _, out _, out _))
                        {
                            var at = DateTimeOffset.FromFileTime(created);
                            if (start == null || at < start) start = at;
                        }
                    }
                    catch { uncertain = true; }
                }
            }
            if (pids.Count == 0) return uncertain ? SkydiveStatus.Unknown : SkydiveStatus.Stopped;
            bool? mic;
            try { mic = MicrophoneSessions.ActiveFor(pids); }
            catch { mic = null; }
            return new(true, uncertain && mic != true ? null : mic, start);
        }
        catch { return SkydiveStatus.Unknown; }
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle handle, ref int length, StringBuilder family);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, int flags, StringBuilder image, ref int length);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle handle, out long start, out long end, out long kernel, out long user);
}
