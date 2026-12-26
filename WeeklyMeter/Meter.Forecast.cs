using System.Windows.Input;

namespace WeeklyMeter;

public partial class Meter
{
    private bool hoverTime;
    private IReadOnlyList<CompletedTurn> durations = [];
    private DateTimeOffset refreshHistoryAt, sampledAt;
    private readonly Dictionary<(string, string?), TaskEstimate> predictions = new();
    private double unmodelledRate;
    private bool incompleteSample;
    private Snapshot? quietAfter;

    private void HoverTime(object sender, MouseEventArgs e)
    {
        if (Flyout.IsOpen || pressed != null) return;
        hoverTime = true;
        Paint();
    }

    private void LeaveTime(object sender, MouseEventArgs e)
    {
        hoverTime = false;
        Paint();
    }

    private void ClearWork()
    {
        quietAfter = null;
        predictions.Clear();
        sampledAt = default;
        unmodelledRate = 0;
        incompleteSample = false;
    }

    internal void SetWork(IReadOnlyList<LocalTurn> active, IReadOnlyList<CompletedTurn> history, DateTimeOffset now)
    {
        // Do not revive a finished burst just because the trailing rate still
        // contains it. Only carry the baseline across a confirmed end to work.
        var idle = quietAfter;
        if (active.Count == 0 && last != null && pace != null && problem == null &&
            predictions.Count > 0 && unmodelledRate == 0 && SmartTime(last, pace, now) != null)
            idle = last;
        ClearWork();
        if (active.Count == 0) quietAfter = idle;
        sampledAt = now;
        foreach (var turn in active)
        {
            if (turn.Tokens == null) { incompleteSample = true; continue; }
            var estimate = Forecast.ForTask(turn, history, now);
            if (estimate != null) predictions[(turn.Id, turn.TurnId)] = estimate;
            else unmodelledRate += Forecast.TokenRate(turn, now);
        }
        Paint();
    }

    private SmartEstimate? SmartTime(Snapshot usage, Pace current, DateTimeOffset now)
    {
        if (quietAfter is { } previous)
        {
            if (usage.Account != previous.Account || usage.Window != previous.Window ||
                usage.Reset != previous.Reset || usage.Left != previous.Left ||
                now < previous.At || now - previous.At > Pace.Target)
                quietAfter = null;
            else if (PaceHistory.WindowRate(usage) is double baseline && baseline > 0 && current.PerHour > baseline)
                return new(TimeSpan.FromHours(Math.Min(24000, usage.Left / baseline)), baseline, 0);
        }
        if (incompleteSample || predictions.Count == 0 || sampledAt > now ||
            now - sampledAt > TimeSpan.FromSeconds(35)) return null;
        // A task sample from the preceding window may not explain a new rise.
        if (usage.ResetsAt is { } reset && sampledAt < reset.AddMinutes(-(int)usage.Window)) return null;
        return Forecast.ForQuota(usage, current, predictions.Values.ToArray(), now, unmodelledRate);
    }

    private string TimeExplanation(TimeSpan continuous, SmartEstimate? smart, Snapshot usage, Pace current)
    {
        string heading = $"Continuous   ≈{Pace.Duration(continuous)} at the current pace";
        if (smart == null)
        {
            string why = incompleteSample ? "Some tasks have incomplete token readings."
                : current.Source == PaceSource.WindowAverage ? "Waiting for a recent change in usage."
                : predictions.Count == 0 ? "No active tasks with enough timing and token data."
                : PaceHistory.WindowRate(usage) is double typical && current.PerHour <= typical
                    ? "Usage is already at or below the window average."
                    : "Waiting for current task and allowance readings.";
            return $"{heading}\nSmart uses Continuous for now.\n{why}";
        }
        string rate = smart.BaselinePerHour < .01 ? "<0.01" : $"{smart.BaselinePerHour:0.##}";
        if (smart.Jobs == 0)
            return $"{heading}\nSmart   ≈{Pace.Duration(smart.Remaining)} at the {WindowName} average" +
                $"\nRecent tasks finished. Using {rate}%/h while idle.";
        string count = smart.Jobs == 1 ? "1 task estimate" : $"{smart.Jobs} task estimates";
        string renewal = usage.ResetsAt <= usage.At + smart.Remaining ? "\nYour allowance resets before the Smart estimate." : "";
        return $"{heading}\nSmart   ≈{Pace.Duration(smart.Remaining)} based on {count}" +
            $"\nKeeps the {WindowName} average of {rate}%/h and any work without an ETA." + renewal;
    }

    private static string TaskLine(TaskEstimate task)
    {
        string low = Pace.Duration(task.Low), high = Pace.Duration(task.High);
        string range = low == high ? (low == "<1m" ? low : "≈" + low) :
            low == "<1m" ? $"<1m to {high}" : low.EndsWith('m') && high.EndsWith('m') &&
            !low.Contains('h') && !high.Contains('h') ? $"{low[..^1]}–{high}" : $"{low}–{high}";
        return $"{range} left  ·  ≈{CountText((decimal)task.FutureTokens)} more tokens";
    }

    private static string TaskExplanation(TaskEstimate task) =>
        $"Typical time left   ≈{Pace.Duration(task.Remaining)}\n" +
        $"Middle half of {task.Samples:N0} similar turns   {Pace.Duration(task.Low)} to {Pace.Duration(task.High)}\n" +
        $"≈{CountText((decimal)task.FutureTokens)} more new tokens at {CountText((decimal)task.TokensPerMinute)}/min.\n" +
        "The task can finish earlier or run longer.";
}
