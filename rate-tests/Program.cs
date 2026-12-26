using WeeklyMeter;
using System.Text.Json;

var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
int count = 0, failures = 0;
void Check(string name, bool pass)
{
    count++;
    if (!pass) { failures++; Console.WriteLine("Failed: " + name); }
}
Snapshot? Parse(string json, LimitWindow window = LimitWindow.Weekly)
{
    using var document = JsonDocument.Parse(json);
    return Snapshot.Parse(document.RootElement, now, window);
}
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

const LimitWindow five = LimitWindow.FiveHour;
var fiveHour = """{"windowDurationMins":300,"usedPercent":25,"resetsAt":1800014400}""";
var both = "{\"rateLimits\":{\"primary\":" + fiveHour + ",\"secondary\":" + week + "}}";
Check("five-hour primary",Parse(both,five) is { Left:75, Reset:1800014400, Window:five });
Check("weekly still default",Parse(both) is { Left:22, Reset:1800490000, Window:LimitWindow.Weekly });
Check("five-hour only",Parse("{\"rateLimits\":{\"primary\":" + other + "}}",five) is { Left:9, Reset:null, Window:five });
Check("weekly only",Parse("{\"rateLimits\":{\"primary\":" + week + "}}",five)==null);
Check("five-hour secondary with account",Parse("{\"accountId\":\"A\",\"rateLimitsByLimitId\":{\"codex\":{\"primary\":" + week +
    ",\"secondary\":" + fiveHour + "}}}",five) is { Left:75, Account:"A", Window:five });
Check("five-hour wrong limit",Parse("{\"rateLimits\":{\"limitId\":\"other\",\"primary\":" + fiveHour + "}}",five)==null);
Check("five-hour duration is exact",Parse(both.Replace("300","301"),five)==null);
Check("five-hour missing percentage",Parse(both.Replace("\"usedPercent\":25","\"usedPercent\":null"),five)==null);

Snapshot S(int minute, double left, string account="A", long reset=1800490000) => new(now.AddMinutes(minute),left,reset,account);
Pace Measure(params Snapshot[] samples)
{
    var history = new PaceHistory();
    Pace? result = null;
    foreach (var sample in samples) result = history.Observe(sample);
    return result!;
}
var first = Measure(S(0,75,reset:now.AddDays(6).ToUnixTimeSeconds()));
Check("first reading based on one day",first.Source == PaceSource.WindowAverage && first.Early &&
    first.Remaining == TimeSpan.FromHours(72) && Math.Abs(first.PerHour-25.0/24) < 1e-8);
Check("no invented depletion at full quota", Measure(S(0,100)).Remaining == null);
Check("no known reset date", Measure(S(0,22) with {Reset=null}).Remaining == null);
Check("expired deadline", Measure(S(0,22,reset:now.ToUnixTimeSeconds())).Remaining == null);
Check("future start", Measure(S(0,22,reset:now.AddDays(8).ToUnixTimeSeconds())).Remaining == null);
Check("no elapsed time", Measure(S(0,22,reset:now.AddDays(7).ToUnixTimeSeconds())).Remaining == null);
Check("empty now",Measure(S(0,0)).Remaining == TimeSpan.Zero);
var firstDrop = Measure(S(0,6),S(0,5) with {At=now.AddSeconds(30)});
Check("first half minute", firstDrop.Source==PaceSource.Blended && firstDrop.Early &&
    firstDrop.Remaining>TimeSpan.FromMinutes(2.5) && firstDrop.Remaining<Measure(S(0,5)).Remaining);
Check("immediate change without reset time", Measure(S(0,30) with {Reset=null},S(1,29) with {Reset=null}).Remaining == TimeSpan.FromMinutes(29));
Check("same timestamp still finite",Measure(S(0,20),S(0,19)).Source == PaceSource.WindowAverage);
Check("warmup",Measure(S(0,80),S(14,20)).Remaining > TimeSpan.Zero);
Check("15 min still provisional",Measure(S(0,30),S(15,20)).Early);
var before = Measure(S(0,30),S(20,20) with {At=now.AddMinutes(20).AddSeconds(-1)});
var after = Measure(S(0,30),S(20,20));
Check("threshold",before.Early && !after.Early && after.Source==PaceSource.Recent &&
    after.Remaining==TimeSpan.FromMinutes(40));
Check("smooth transition",(before.Remaining!.Value-after.Remaining!.Value).Duration()<TimeSpan.FromSeconds(3));
Check("slow",Measure(S(0,23),S(120,22)).Remaining == TimeSpan.FromHours(44));
Check("flat",Measure(S(0,22),S(120,22)) is {Source:PaceSource.WindowAverage, Remaining:not null});
Check("small",Measure(S(0,22.25),S(120,22)).Remaining == TimeSpan.FromHours(176));
Check("recent burst takes priority",Measure(S(0,30),S(100,29),S(120,25)).Remaining == TimeSpan.FromMinutes(125));
Check("slow rate retained after quiet period",Measure(S(0,12),S(100,11),S(120,11)).Remaining == TimeSpan.FromHours(22));
Check("sparse samples",Measure(S(0,24),S(80,22)).Remaining == TimeSpan.FromMinutes(880));
Check("recent 20 min",Measure(S(0,24),S(60,23),S(80,22)).Remaining == TimeSpan.FromMinutes(440));
Check("account change",Measure(S(0,40),S(80,22,"B"))==Measure(S(80,22,"B")));
Check("reset change",Measure(S(0,40),S(80,22,reset:1800500000))==Measure(S(80,22,reset:1800500000)));
Check("quota restored",Measure(S(0,40),S(40,30),S(50,35))==Measure(S(50,35)));
Check("backward clock",Measure(S(0,40),S(40,30),S(30,22))==Measure(S(30,22)));
Check("long gap",Measure(S(0,40),S(121,22))==Measure(S(121,22)));
Check("rolling cutoff",Measure(S(0,40),S(60,23),S(180,22)).Remaining == TimeSpan.FromHours(44));
Check("duration minute precision",Pace.Duration(TimeSpan.FromMinutes(599)) == "9h 59m");
Check("duration rollover",Pace.Duration(TimeSpan.FromMinutes(599.6)) == "10h");
Check("duration days",Pace.Duration(TimeSpan.FromHours(55)) == "2d 7h");
var initial = Parse(both,five)!;
var early = Measure(initial);
Check("five-hour first reading after one hour",early is { Source:PaceSource.WindowAverage, Early:true, PerHour:25 }
    && early.Remaining==TimeSpan.FromHours(3));
Check("five-hour start unknown",Measure(initial with { Reset=null }).Remaining==null);
Check("five-hour start still ahead",Measure(initial with { Reset=now.AddHours(6).ToUnixTimeSeconds() }).Remaining==null);
Check("five-hour full",Measure(initial with { Left=100 }).Remaining==null);
Check("five-hour empty",Measure(initial with { Left=0 }).Remaining==TimeSpan.Zero);
Check("five-hour blend",Measure(initial,initial with { At=now.AddMinutes(5),Left=70 }) is { Source:PaceSource.Blended, Early:true });
var later = initial with { At=now.AddMinutes(20), Left=60 };
Check("five-hour recent",Measure(initial,later) is { Source:PaceSource.Recent, Early:false, PerHour:45 });
Check("weekly sample cannot seed five-hour rate",Measure(initial with { Window=LimitWindow.Weekly },later)==Measure(later));
var weeklyLater = later with { Window=LimitWindow.Weekly };
Check("five-hour sample cannot seed weekly rate",Measure(initial,weeklyLater)==Measure(weeklyLater));
var nextPeriod = later with { Reset=later.At.AddHours(5).ToUnixTimeSeconds() };
Check("five-hour reset clears history",Measure(initial,nextPeriod).Remaining==null);

JsonElement Limits(int? longUsed, int? shortUsed, int longSeconds=7200, int shortSeconds=3600, string account="A")
{
    object? Slot(int? amount, int minutes, int seconds) => amount == null ? null : new {
        windowDurationMins=minutes, usedPercent=amount, resetsAt=now.AddSeconds(seconds).ToUnixTimeSeconds()
    };
    return JsonSerializer.SerializeToElement(new {
        accountId=account,
        rateLimits=new { primary=Slot(shortUsed,300,shortSeconds), secondary=Slot(longUsed,10080,longSeconds) }
    });
}
var readings = new LimitHistory();
var start = readings.Observe(Limits(60,10),now);
Check("both available",start is { Weekly.Left:40, FiveHour.Left:90, WeeklyPace:not null, FiveHourPace:not null });
Check("default polling",start.NextRefresh(now)==TimeSpan.FromSeconds(30));
Check("suppress full echo",!start.HasChange(Limits(60,10),now));
Check("suppress partial five-hour echo",!start.HasChange(Limits(null,10),now));
Check("suppress partial weekly echo",!start.HasChange(Limits(60,null),now));
Check("unrelated notification",!start.HasChange(Limits(null,null),now));
Check("five-hour usage changed",start.HasChange(Limits(null,11),now));
Check("weekly usage changed",start.HasChange(Limits(61,null),now));
Check("five-hour deadline changed",start.HasChange(Limits(null,10,shortSeconds:1800),now));
Check("weekly deadline changed",start.HasChange(Limits(60,null,longSeconds:7800),now));
Check("other account",start.HasChange(Limits(60,10,account:"B"),now));
var measured = readings.Observe(Limits(62,30),now.AddMinutes(20));
Check("separate recent pace",measured is { WeeklyPace.PerHour:6, FiveHourPace.PerHour:60 });
var next = readings.Observe(Limits(63,0,shortSeconds:18000),now.AddMinutes(30));
Check("renewing one preserves the other",next is { WeeklyPace.Points:3, FiveHourPace.Remaining:null } && next.FiveHourPace.Span==TimeSpan.Zero);
var poll = new LimitHistory();
var empty = poll.Observe(Limits(null,null),now);
Check("valid empty reading",empty==new LimitReading(null,null,null,null) && empty.NextRefresh(now)==TimeSpan.FromSeconds(90));
Check("new five-hour allowance",empty.HasChange(Limits(null,60),now));
Check("five-hour only",poll.Observe(Limits(null,10),now) is { Weekly:null, WeeklyPace:null, FiveHour.Left:90, FiveHourPace:not null });
Check("weekly only",poll.Observe(Limits(60,null),now) is { Weekly.Left:40, WeeklyPace:not null, FiveHour:null, FiveHourPace:null });
var dueSoon = poll.Observe(Limits(60,10,15,7),now);
Check("short window resets first",dueSoon.NextRefresh(now)==TimeSpan.FromSeconds(8));
Check("passed deadline during processing",dueSoon.NextRefresh(now.AddSeconds(10))==TimeSpan.FromSeconds(1));
Check("weekly resets first",poll.Observe(Limits(60,10,4,15),now).NextRefresh(now)==TimeSpan.FromSeconds(5));
var stale = poll.Observe(Limits(60,10,12,0),now);
Check("expired five-hour retained",stale is { WeeklyPace:not null, FiveHour.Left:90, FiveHourPace:null });
Check("expired cannot mask upcoming deadline",stale.NextRefresh(now)==TimeSpan.FromSeconds(13));
Check("expired weekly retained",poll.Observe(Limits(60,10,-1),now) is { Weekly.Left:40, WeeklyPace:null, FiveHourPace:not null });
Check("no retry loop",poll.Observe(Limits(60,10,-1,-1),now).NextRefresh(now)==TimeSpan.FromSeconds(30));

// Condition on the current turn still running. Unsorted completed durations
// leave 15, 30, ..., 120 seconds after the first 30 seconds of the live turn.
var turn = new LocalTurn("live", "", "Chat", "model", null, now.AddSeconds(-30), now, null,
    Reported:now.AddSeconds(-2), Tokens:new RecentTokens(1000,800,100));
var history = new[] { 135, 60, 75, 150, 45, 105, 90, 120 }
    .Select((s,i) => new CompletedTurn($"history-{i}", "Chat", "model", TimeSpan.FromSeconds(s))).ToArray();
CompletedTurn[] extras = [
    new("short", "Chat", "model", TimeSpan.FromSeconds(15)),
    new("finished", "Chat", "model", TimeSpan.FromSeconds(30)),
    new("agent", "Agent", "model", TimeSpan.FromMinutes(9))
];
var task = Forecast.ForTask(turn,[..history,..extras],now);
Check("smart median residual",task is { Samples:8 } && task.Remaining==TimeSpan.FromSeconds(67.5)
    && task.Low < task.Remaining && task.High > task.Remaining);
Check("smart partial minute excludes cache",task is { TokensPerMinute:600, FutureTokens:675 });
Check("smart seven eligible turns insufficient",Forecast.ForTask(turn,[..history[..7],..extras],now)==null);
Check("smart ten seconds minimum",Forecast.ForTask(turn with { Started=now.AddSeconds(-10) },history,now)!=null);
Check("smart too new",Forecast.ForTask(turn with { Started=now.AddSeconds(-9) },history,now)==null);
Check("smart missing tokens",Forecast.ForTask(turn with { Tokens=null },history,now)==null);
Check("smart cache only",Forecast.ForTask(turn with { Tokens=new RecentTokens(1000,1000,0) },history,now)==null);
var longer = history.Select(h => h with { Duration=TimeSpan.FromMinutes(3) }).ToArray();
var longTurn = turn with { Started=now.AddMinutes(-2) };
Check("smart use last minute only",Forecast.ForTask(longTurn,longer,now) is { TokensPerMinute:300, FutureTokens:300 });
Check("smart quiet last minute",Forecast.ForTask(longTurn with { Reported=now.AddSeconds(-90),
    Tokens=new RecentTokens(0,0,0) },longer,now)==null);
var sameThread = longer.Select(h => h with { ThreadId=turn.Id, Model="other" }).ToArray();
Check("smart same thread first",Forecast.ForTask(turn,[..history,..sameThread],now)?.Remaining==TimeSpan.FromSeconds(150));
Check("smart matching model second",Forecast.ForTask(turn,[..history,..sameThread[..7]],now)?.Remaining==TimeSpan.FromSeconds(67.5));
Check("smart same kind fallback",Forecast.ForTask(turn,[..history[..4],..sameThread[..4]],now)?.Samples==8);

// An 80% balance after two hours gives a 10-point hourly baseline. A 30-point
// hourly pace for 30 minutes spends 10 extra points, leaving 7h at baseline.
var usage = new Snapshot(now,80,now.AddHours(3).ToUnixTimeSeconds(),"A",five);
Pace Recent(Snapshot current, double spent) =>
    Measure(current with { At=now.AddMinutes(-20), Left=current.Left+spent },current);
TaskEstimate Job(int minutes, int rate) => new(TimeSpan.FromMinutes(minutes),TimeSpan.FromMinutes(minutes/2.0),
    TimeSpan.FromMinutes(minutes*2),8,rate);
var recent = Recent(usage,10);
var one = Job(30,100);
var smart = Forecast.ForQuota(usage,recent,[one],now);
Check("smart baseline resumes beyond reset",smart is { BaselinePerHour:10 } && smart.Remaining==TimeSpan.FromHours(7));
var weeklyUsage = usage with { Window=LimitWindow.Weekly, Reset=now.AddHours(166).ToUnixTimeSeconds() };
Check("smart weekly duration",Forecast.ForQuota(weeklyUsage,recent,[one],now)?.Remaining==TimeSpan.FromHours(7));
var heavy = Job(15,300);
var light = Job(45,100);
// Excess shares of 15 and 5 points/h cost 15*0.25 + 5*0.75 = 7.5 points.
Check("smart independent end times",Forecast.ForQuota(usage,recent,[light,heavy],now)?.Remaining==TimeSpan.FromHours(7.25));
Check("smart order independent",Forecast.ForQuota(usage,recent,[heavy,light],now)?.Remaining==TimeSpan.FromHours(7.25));
// Equal unmodelled traffic keeps half the excess running after the 30m job.
Check("smart preserve unmodelled rate",Forecast.ForQuota(usage,recent,[one],now,100)?.Remaining==TimeSpan.FromMinutes(225));
var low = usage with { Left=10, Reset=now.AddHours(2).ToUnixTimeSeconds() };
Check("smart depleted during task",Forecast.ForQuota(low,Recent(low,20),[one],now)?.Remaining==TimeSpan.FromMinutes(10));
// Baseline 20, pace 60. After 15 minutes 5 points remain at 30 points/h.
var between = usage with { Left=20, Reset=now.AddHours(1).ToUnixTimeSeconds() };
var partial = Forecast.ForQuota(between,Recent(between,20),[heavy,light],now);
Check("smart depleted between tasks",partial!=null &&
    Math.Abs((partial.Remaining-TimeSpan.FromMinutes(25)).Ticks)<=1);
Check("smart no active estimates",Forecast.ForQuota(usage,recent,[],now)==null);
Check("smart no account",Forecast.ForQuota(usage with { Account=null },recent,[one],now)==null);
Check("smart missing reset",Forecast.ForQuota(usage with { Reset=null },recent,[one],now)==null);
Check("smart expired reset",Forecast.ForQuota(usage with { Reset=now.ToUnixTimeSeconds() },recent,[one],now)==null);
Check("smart stale reading",Forecast.ForQuota(usage,recent,[one],now.AddSeconds(66))==null);
Check("smart no recent drop",Forecast.ForQuota(usage,Measure(usage),[one],now)==null);
Check("smart equal baseline",Forecast.ForQuota(usage,recent with { EstimatedRate=10 },[one],now)==null);
Check("smart below baseline",Forecast.ForQuota(usage,Recent(usage,2),[one],now)==null);
Console.WriteLine($"{count - failures}/{count} passed");
return failures;
