namespace WeeklyMeter;

internal sealed record TaskEstimate(TimeSpan Remaining, TimeSpan Low, TimeSpan High, int Samples,
    double TokensPerMinute)
{
    public double FutureTokens => TokensPerMinute * Remaining.TotalMinutes;
}

internal sealed record SmartEstimate(TimeSpan Remaining, double BaselinePerHour, int Jobs);

internal static class Forecast
{
    private const int Minimum = 8;

    // A minute-long turn is not comparable to a job that has already run an hour.
    // Estimate the residual life among turns which reached the current age.
    internal static TaskEstimate? ForTask(LocalTurn turn, IReadOnlyList<CompletedTurn> history,
        DateTimeOffset now)
    {
        var age = now - turn.Started;
        if (age.TotalSeconds < 10 || turn.Tokens is not { Fresh: > 0 } || history.Count < Minimum)
            return null;
        var peers = history.Where(h => h.Kind == turn.Kind && h.Duration > age).ToArray();
        if (peers.Length < Minimum) return null;
        var sameThread = peers.Where(h => h.ThreadId == turn.Id).ToArray();
        var sameModel = peers.Where(h => h.Model == turn.Model && h.Model.Length > 0).ToArray();
        var selected = sameThread.Length >= Minimum ? sameThread :
            sameModel.Length >= Minimum ? sameModel : peers;
        var times = selected.Select(h => (h.Duration - age).TotalSeconds).Order().ToArray();
        TimeSpan Quantile(double fraction)
        {
            double index = (times.Length - 1) * fraction;
            int left = (int)index;
            int right = (int)Math.Ceiling(index);
            return TimeSpan.FromSeconds(times[left] + (times[right] - times[left]) * (index - left));
        }
        return new(Quantile(.5), Quantile(.25), Quantile(.75), times.Length, TokenRate(turn, now));
    }

    internal static double TokenRate(LocalTurn turn, DateTimeOffset now) =>
        (turn.Tokens?.Fresh ?? 0) / Math.Clamp((now - turn.Started).TotalMinutes, 1.0 / 6, 1);

    // Each job can remove only its share of the ABOVE-average pace. Keep the
    // ordinary account rate and all unmodelled work running in the projection.
    // As with Continuous, report time at this pace even if a reset comes first.
    internal static SmartEstimate? ForQuota(Snapshot usage, Pace pace, IReadOnlyList<TaskEstimate> jobs,
        DateTimeOffset now, double unmodelledTokensPerMinute = 0)
    {
        if (usage.Left is <= 0 or >= 100 || !double.IsFinite(usage.Left) ||
            string.IsNullOrWhiteSpace(usage.Account) || usage.ResetsAt <= now ||
            now - usage.At > TimeSpan.FromSeconds(65) || pace.Source == PaceSource.WindowAverage ||
            pace.Points <= 0 || pace.Remaining == null || pace.Span <= TimeSpan.Zero ||
            !double.IsFinite(pace.PerHour) || PaceHistory.WindowRate(usage) is not double baseline ||
            baseline <= 0 || pace.PerHour <= baseline ||
            unmodelledTokensPerMinute < 0 || !double.IsFinite(unmodelledTokensPerMinute)) return null;

        var stops = jobs.Where(j => j.Remaining > TimeSpan.Zero && j.TokensPerMinute > 0 &&
            double.IsFinite(j.TokensPerMinute)).OrderBy(j => j.Remaining).ToArray();
        double tokens = stops.Sum(j => j.TokensPerMinute) + unmodelledTokensPerMinute;
        if (stops.Length == 0 || !double.IsFinite(tokens)) return null;
        double rate = pace.PerHour, left = usage.Left, elapsed = 0;
        SmartEstimate Finish() => new(TimeSpan.FromHours(Math.Min(24000, elapsed + left / rate)),
            baseline, stops.Length);
        foreach (var job in stops)
        {
            double next = job.Remaining.TotalHours;
            double used = rate * (next - elapsed);
            if (used >= left) return Finish();
            left -= used;
            elapsed = next;
            rate = Math.Max(baseline, rate - (pace.PerHour - baseline) * (job.TokensPerMinute / tokens));
        }
        return Finish();
    }
}
