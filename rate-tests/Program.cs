using WeeklyMeter;
using System.Text.Json;

var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
int count = 0, failures = 0;
void Check(string name, bool pass)
{
    count++;
    if (!pass) { failures++; Console.WriteLine("Failed: " + name); }
}
Snapshot? Parse(string json) => Snapshot.Parse(JsonDocument.Parse(json).RootElement, now);
var week = """{"windowDurationMins":10080,"usedPercent":78,"resetsAt":1800490000}""";
var other = """{"windowDurationMins":300,"usedPercent":91}""";
Snapshot? Primary(string slot) => Parse("{\"rateLimits\":{\"primary\":" + slot + "}}");
Check("weekly primary", Primary(week) is { Left:22, Reset:1800490000 });
Check("weekly secondary", Parse("{\"rateLimits\":{\"primary\":" + other + ",\"secondary\":" + week + "}}")?.Left == 22);
var multi = Parse("{\"accountId\":\"A\",\"rateLimits\":{\"primary\":" + other + "},\"rateLimitsByLimitId\":{\"codex\":{\"primary\":" + week + "}}}");
Check("prefer codex map",multi is { Account:"A", Left:22 });
Check("wrong map",Parse("{\"rateLimitsByLimitId\":{\"other\":{\"primary\":" + week + "}}}") == null);
Check("wrong legacy id",Parse("{\"rateLimits\":{\"limitId\":\"other\",\"primary\":" + week + "}}") == null);
Check("no weekly",Primary(other) == null);
Check("missing bucket",Parse("{}") == null);
Check("wrong root",Parse("null") == null);
Check("missing percentage",Primary("""{"windowDurationMins":10080}""") == null);
foreach (var bad in new[] {"null","[]","\"75\"","true","1e9999"})
    Check("invalid usage "+bad,Primary(week.Replace("78",bad)) == null);
Check("missing duration",Primary("""{"usedPercent":78}""") == null);
Check("bad duration",Primary(week.Replace("10080","null")) == null);
Check("below range",Primary(week.Replace("78","-15"))?.Left == 100);
Check("above range",Primary(week.Replace("78","144"))?.Left == 0);
Check("decimal",Primary(week.Replace("78","77.5"))?.Left == 22.5);
Check("bad reset",Primary(week.Replace("1800490000","-10")) is { Left:22, Reset:null });

Snapshot S(int minute, double left, string account="A", long reset=1800490000) => new(now.AddMinutes(minute),left,reset,account);
Pace Measure(params Snapshot[] samples)
{
    var history = new PaceHistory();
    Pace? result = null;
    foreach (var sample in samples) result = history.Observe(sample);
    return result!;
}
Check("first reading",Measure(S(0,22)).Remaining == null);
Check("empty now",Measure(S(0,0)).Remaining == TimeSpan.Zero);
Check("warmup",Measure(S(0,80),S(14,20)).Remaining == null);
Check("rapid",Measure(S(0,30),S(15,20)).Remaining == TimeSpan.FromMinutes(30));
Check("slow",Measure(S(0,23),S(120,22)).Remaining == TimeSpan.FromHours(44));
Check("flat",Measure(S(0,22),S(120,22)).Remaining == null);
Check("small",Measure(S(0,22.25),S(120,22)).Remaining == null);
Check("realistic",Measure(S(0,24),S(60,23),S(80,22)).Remaining == TimeSpan.FromMinutes(880));
Check("account change",Measure(S(0,40),S(80,22,"B")).Remaining == null);
Check("reset change",Measure(S(0,40),S(80,22,reset:1800500000)).Remaining == null);
Check("quota restored",Measure(S(0,40),S(40,30),S(50,35)).Remaining == null);
Check("backward clock",Measure(S(0,40),S(40,30),S(30,22)).Remaining == null);
Check("long gap",Measure(S(0,40),S(121,22)).Remaining == null);
Check("rolling cutoff",Measure(S(0,40),S(60,23),S(180,22)).Remaining == TimeSpan.FromHours(44));
Check("duration rollover",Pace.Duration(TimeSpan.FromMinutes(599)) == "10h");
Check("duration days",Pace.Duration(TimeSpan.FromHours(55)) == "2d 7h");
Console.WriteLine($"{count - failures}/{count} passed");
return failures;

namespace WeeklyMeter
{
    internal static class RecentUsage
    {
        public static List<(DateTimeOffset At, double Left)> Read(string home, string account, long reset, DateTimeOffset since) => new();
    }
}
