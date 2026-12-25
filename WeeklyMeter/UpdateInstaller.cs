using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace WeeklyMeter;

// Keep the original process alive until its replacement opens the widget.
// File names come from the running program, never from a release or argument.
internal static class UpdateInstaller
{
    internal static Version Installed { get; } = new(typeof(UpdateInstaller).Assembly.GetName().Version!.ToString(3));
    private static readonly string Exe = Environment.ProcessPath!;
    private static string Ready(Guid ticket) => $@"Local\WeeklyMeter.Ready.{ticket:N}";
    private static string Backup(Guid ticket) => $"{Exe}.{ticket:N}.previous";
    internal static string Stage() => $"{Exe}.{Guid.NewGuid():N}.download";

    internal static EventWaitHandle? Accept(string[] args, out Guid ticket)
    {
        ticket = default;
        if (args is ["--updated", string id] && Guid.TryParseExact(id, "N", out ticket)
            && File.Exists(Backup(ticket)) && EventWaitHandle.TryOpenExisting(Ready(ticket), out var ready))
            return ready;
        return null;
    }

    internal static async Task Cleanup(Guid ticket)
    {
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(500);
            try { File.Delete(Backup(ticket)); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void Install(string stage, Version version, string verifiedHash)
    {
        if (version <= Installed || !Path.GetExtension(Exe).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid upgrade.");
        var ticket = Guid.NewGuid();
        string backup = Backup(ticket);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Ready(ticket), out bool created);
        if (!created || File.Exists(backup)) throw new IOException("Update already running.");
        using (var input = File.OpenRead(stage))
        {
            Check(input, verifiedHash);
            if (FileVersionInfo.GetVersionInfo(stage).FileVersion != version.ToString(3) + ".0")
                throw new InvalidDataException("Unexpected update version.");
        }

        // Swap in one operation in the same directory, retaining the running
        // image until the new process signals it has opened the widget.
        try { File.Replace(stage, Exe, backup); }
        catch
        {
            if (!File.Exists(Exe) && File.Exists(backup)) File.Move(backup, Exe);
            throw;
        }
        try
        {
            using var installed = File.OpenRead(Exe);
            // The loader may still resolve version resources at this path to
            // the running image. Verify that these exact bytes passed staging.
            Check(installed, verifiedHash);
            var start = new ProcessStartInfo(Exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe)! };
            start.ArgumentList.Add("--updated");
            start.ArgumentList.Add(ticket.ToString("N"));
            using var child = Process.Start(start) ?? throw new IOException("Unable to start the update.");
            for (int i = 0; i < 120; i++)
            {
                if (ready.WaitOne(250)) return;
                if (child.HasExited) break;
            }
            throw new IOException("The new version did not start.");
        }
        catch
        {
            File.Move(Exe, stage);
            File.Move(backup, Exe);
            throw;
        }
    }

    private static void Check(FileStream file, string hash)
    {
        if (!Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected update file.");
    }
}
