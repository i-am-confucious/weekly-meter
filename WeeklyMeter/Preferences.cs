using System.IO;
using System.Text.Json;

namespace WeeklyMeter;

internal sealed record Preferences(bool FiveHours = false, bool AutoUpdate = true, string? LastReadVersion = null)
{
    // Earlier versions had no read marker. A fresh installation has no previous profile.
    internal bool HasNews(Version installed, bool returning) =>
        Version.TryParse(LastReadVersion, out var read) ? read < installed : returning;

    internal static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WeeklyMeter");
    private static readonly string FileName = Path.Combine(DirectoryPath, "settings.json");
    internal static Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal bool Save()
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
            File.Move(FileName + ".tmp", FileName, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
