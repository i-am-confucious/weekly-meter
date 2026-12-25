using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WeeklyMeter;

// Accept server observations only. The clock alone never grants a new allowance.
internal sealed class ResetTracker(string directory)
{
    // Each account and window has its own baseline and pending alert.
    private sealed record State(long? Deadline, bool BelowFull, bool Pending, bool AlreadyRefilled);
    private readonly Dictionary<string, State> known = new();
    private readonly Dictionary<LimitWindow, DateTimeOffset> lastAt = new();
    private string? current;
    internal bool Pending => current != null && known.TryGetValue(current, out var value) && value.Pending;

    internal void Pause() => current = null;

    internal void Observe(Snapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Account))
        {
            Pause();
            return;
        }
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Account)))[..32];
        // Keep the original weekly filenames across upgrades.
        if (snapshot.Window == LimitWindow.FiveHour) key = "5h-" + key;
        if (snapshot.At < lastAt.GetValueOrDefault(snapshot.Window))
        {
            if (current != key) Pause();
            return;
        }
        lastAt[snapshot.Window] = snapshot.At;
        current = key;
        long now = snapshot.At.ToUnixTimeSeconds();
        if (snapshot.Reset <= now || !double.IsFinite(snapshot.Left) || snapshot.Left is < 0 or > 100) return;

        if (!known.TryGetValue(key, out var old)) old = Load(key);
        bool crossed = old?.Deadline is long due && now >= due;
        bool advanced = snapshot.Reset is long next && old?.Deadline is long prev && next > prev;
        bool full = snapshot.Left == 100;
        // An out-of-band refill can arrive before the date changes. Suppress
        // a duplicate when the date catches up, including across restarts.
        bool refill = old?.BelowFull == true && (full || (advanced && snapshot.Left >= 95));
        bool rollover = crossed && (advanced || full) && old?.AlreadyRefilled != true;
        bool pending = old?.Pending == true || rollover || refill;
        long? deadline = snapshot.Reset ?? old?.Deadline;
        bool dateUnchanged = old != null && deadline == old.Deadline;
        bool covered = dateUnchanged && (refill || rollover || old!.AlreadyRefilled);
        var state = new State(deadline, snapshot.Left < 95, pending, covered);
        if (old != state) Save(key, state);
        else known[key] = state;
    }

    internal bool TryDeliver(bool active, Func<bool> show)
    {
        if (!active || !Pending) return false;
        string key = current!;
        if (!show()) return false;
        Save(key, known[key] with { Pending = false });
        return true;
    }

    private string FileName(string key) => Path.Combine(directory, $"reset-{key}.json");
    private State? Load(string key)
    {
        try { return JsonSerializer.Deserialize<State>(File.ReadAllText(FileName(key))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Save(string key, State value)
    {
        known[key] = value;
        try
        {
            Directory.CreateDirectory(directory);
            string file = FileName(key);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(value));
            File.Move(file + ".tmp", file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { /* The pending marker still works in memory on a read-only profile. */ }
    }
}
