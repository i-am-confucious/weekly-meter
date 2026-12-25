using System.Text.Json;

namespace WeeklyMeter;

internal sealed record Snapshot(DateTimeOffset At, double Left, long? Reset, string? Account)
{
    public DateTimeOffset? ResetsAt => Reset is long sec ? DateTimeOffset.FromUnixTimeSeconds(sec) : null;

    public static Snapshot? Parse(JsonElement result, DateTimeOffset at)
    {
        static JsonElement Field(JsonElement node, string key) =>
            node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;
        var bucket = Field(Field(result, "rateLimitsByLimitId"), "codex");
        if (bucket.ValueKind != JsonValueKind.Object) bucket = Field(result, "rateLimits");
        var id = Field(bucket, "limitId");
        if (id.ValueKind == JsonValueKind.String && id.GetString() != "codex") return null;
        foreach (string slot in new[] { "primary", "secondary" })
        {
            var window = Field(bucket, slot);
            var duration = Field(window, "windowDurationMins");
            var used = Field(window, "usedPercent");
            if (duration.ValueKind != JsonValueKind.Number || duration.GetDouble() != 7 * 24 * 60 ||
                used.ValueKind != JsonValueKind.Number || !double.IsFinite(used.GetDouble())) continue;
            var reset = Field(window, "resetsAt");
            long? seconds = reset.ValueKind == JsonValueKind.Number && reset.TryGetInt64(out var unix)
                && unix is > 0 and < 253402300799 ? unix : null;
            var account = Field(result, "accountId");
            return new(at, Math.Clamp(100 - used.GetDouble(), 0, 100), seconds,
                account.ValueKind == JsonValueKind.String ? account.GetString() : null);
        }
        return null;
    }
}

internal enum PaceSource { Recent, Blended, WeekAverage }

internal sealed record Pace(TimeSpan Span, double Points, TimeSpan? Remaining,
    PaceSource Source = PaceSource.Recent, double? EstimatedRate = null)
{
    internal static readonly TimeSpan Target = TimeSpan.FromMinutes(20);
    public bool Early => Span < Target && Remaining > TimeSpan.Zero;
    public double PerHour => EstimatedRate ?? (Span > TimeSpan.Zero ? Points / Span.TotalHours : 0);
    public static string Duration(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "<1m";
        if (t.TotalHours < 24)
        {
            int m = (int)Math.Round(t.TotalMinutes, MidpointRounding.AwayFromZero);
            if (m < 60) return $"{m}m";
            return m % 60 == 0 ? $"{m / 60}h" : $"{m / 60}h {m % 60}m";
        }
        int h = (int)Math.Round(t.TotalHours);
        return h < 48 ? $"{h}h" : h % 24 == 0 ? $"{h / 24}d" : $"{h / 24}d {h % 24}h";
    }
}

// All readings are for the whole account, including those reported in a local turn.
// Never sum percentages from different threads. Never carry a rate over a reset.
internal sealed class PaceHistory
{
    private static readonly TimeSpan Lookback = TimeSpan.FromHours(2);
    private readonly List<(DateTimeOffset At, double Left)> samples = new();
    private Snapshot? last;

    private static double? WeeklyRate(Snapshot now)
    {
        if (now.Left >= 100 || now.ResetsAt is not DateTimeOffset end || end <= now.At) return null;
        var elapsed = TimeSpan.FromDays(7) - (end - now.At);
        return elapsed > TimeSpan.Zero ? (100 - now.Left) / elapsed.TotalHours : null;
    }

    public Pace Observe(Snapshot now, string? home = null)
    {
        if (last == null || last.Account != now.Account || last.Reset != now.Reset ||
            last.At > now.At || now.At - last.At > Lookback || now.Left > last.Left)
        {
            samples.Clear();
            if (home != null && now.Account is { Length: > 0 } account && now.Reset is long reset && now.Left <= (last?.Left ?? 100))
            {
                try
                {
                    var seed = RecentUsage.Read(home, account, reset, now.At - Lookback);
                    samples.AddRange(seed.Where(s => s.At < now.At && s.Left >= now.Left && s.Left <= 100).OrderBy(s => s.At));
                }
                catch { /* A live series works without local history. */ }
            }
        }
        last = now;
        samples.RemoveAll(s => s.At < now.At - Lookback);
        samples.Add((now.At, now.Left));
        // Follow the most recent 20 minutes when they show usage. Keep the
        // longer window for slow usage that doesn't move every 20 minutes.
        var first = samples[0];
        int boundary = samples.FindLastIndex(s => s.At <= now.At - Pace.Target);
        if (boundary >= 0 && samples[boundary].Left > now.Left) first = samples[boundary];
        var span = now.At - first.At;
        var drop = first.Left - now.Left;
        if (now.Left <= 0) return new Pace(span, drop, TimeSpan.Zero);

        double? weekly = WeeklyRate(now);
        double hourly;
        var source = PaceSource.Recent;
        if (span <= TimeSpan.Zero || drop <= 0)
        {
            if (weekly == null) return new Pace(span, drop, null);
            hourly = weekly.Value;
            source = PaceSource.WeekAverage;
        }
        else if (weekly.HasValue && span < Pace.Target)
        {
            // Whole-point reporting makes the first drop noisy. Give the week
            // average up to five minutes of weight, fading to zero by minute 20.
            double priorHours = (5.0 / 60) * (1 - span / Pace.Target);
            hourly = (drop + priorHours * weekly.Value) / (span.TotalHours + priorHours);
            source = PaceSource.Blended;
        }
        else hourly = drop / span.TotalHours;

        var remaining = TimeSpan.FromHours(Math.Min(24000, now.Left / hourly));
        return new Pace(span, drop, remaining, source, hourly);
    }
}
