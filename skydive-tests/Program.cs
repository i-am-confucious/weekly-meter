using WeeklyMeter;
using System.Diagnostics;

const string family = "OpenAI.Codex_2p2nqsd0c76g0";
const string image = @"C:\Program Files\WindowsApps\OpenAI.Codex_example\app\resources\skydive\Skydive.exe";
static void Check(bool pass, string detail)
{
    if (!pass) throw new Exception(detail);
}
Check(Skydive.IsSkydive(family, image), "installed path");
Check(Skydive.IsSkydive(family, image.ToUpperInvariant()), "case insensitive");
Check(!Skydive.IsSkydive("Other", image), "unrelated package");
Check(!Skydive.IsSkydive(family, @"c:\app\ChatGPT.exe"), "same package different app");
Check(!Skydive.IsSkydive(family, image + ".bak"), "same prefix");
Check(!SkydiveStatus.Stopped.Listening && SkydiveStatus.Stopped.Status == "Not running", "stopped");
Check(!SkydiveStatus.Unknown.Listening && SkydiveStatus.Unknown.Status == "Status unavailable", "missing");
Check(!new SkydiveStatus(false, true).Listening, "stale audio");
Check(new SkydiveStatus(true, false).Status == "Mic idle", "idle");
Check(new SkydiveStatus(true, null).Status == "Mic unknown", "mic unknown");
Check(new SkydiveStatus(true, true).Listening && new SkydiveStatus(true, true).Status == "Listening", "active");
Console.WriteLine("Skydive state and identity checks passed.");
if (args.Contains("--live"))
{
    using var proc = Process.GetCurrentProcess();
    var start = Stopwatch.StartNew();
    for (int i=0;i<6;i++)
    {
        var before = start.ElapsedMilliseconds;
        var status = await Task.Run(Skydive.Read);
        Console.WriteLine($"{status.Caption} / {status.Status} in {start.ElapsedMilliseconds-before}ms");
        await Task.Delay(300);
    }
    Console.WriteLine($"Current handles {proc.HandleCount}");
}
