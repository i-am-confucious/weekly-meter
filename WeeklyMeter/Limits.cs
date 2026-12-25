using System.Text.Json;

namespace WeeklyMeter;

// Both windows come from the same account read. A missing window and an
// expired window awaiting renewal are distinct states in the overlay.
internal sealed record LimitReading(Snapshot? Weekly, Pace? WeeklyPace, Snapshot? FiveHour, Pace? FiveHourPace)
{
    internal TimeSpan NextRefresh(DateTimeOffset now)
    {
        double seconds = Weekly == null && FiveHour == null ? 90 : 30;
        foreach (var sample in new[] { Weekly, FiveHour })
        {
            // Poll just after the first upcoming deadline. If the service is
            // still returning an expired window, keep the usual polling rate.
            if (sample?.ResetsAt is DateTimeOffset reset && reset > sample.At)
                seconds = Math.Clamp((reset - now).TotalSeconds + 1, 1, seconds);
        }
        return TimeSpan.FromSeconds(seconds);
    }

    internal bool HasChange(JsonElement notification, DateTimeOffset at)
    {
        // Notifications can be partial or simply echo the last read. Only a
        // reported change warrants another authoritative account read.
        static bool Changed(Snapshot? current, Snapshot? next) =>
            next != null && (current == null || next.Left != current.Left ||
                (next.Reset.HasValue && next.Reset != current.Reset) ||
                (next.Account != null && current.Account != null && next.Account != current.Account));

        return Changed(Weekly, Snapshot.Parse(notification, at, LimitWindow.Weekly)) ||
               Changed(FiveHour, Snapshot.Parse(notification, at, LimitWindow.FiveHour));
    }
}

internal sealed class LimitHistory
{
    private readonly PaceHistory weeklyHistory = new();
    private readonly PaceHistory fiveHourHistory = new();

    internal LimitReading Observe(JsonElement result, DateTimeOffset at, string? home = null)
    {
        Pace? Measure(Snapshot? sample, PaceHistory history) =>
            sample == null || sample.ResetsAt <= at ? null : history.Observe(sample, home);

        var weekly = Snapshot.Parse(result, at, LimitWindow.Weekly);
        var fiveHour = Snapshot.Parse(result, at, LimitWindow.FiveHour);
        return new(weekly, Measure(weekly, weeklyHistory), fiveHour, Measure(fiveHour, fiveHourHistory));
    }
}
