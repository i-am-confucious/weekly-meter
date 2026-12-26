using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace WeeklyMeter;

// Only this client talks to Codex. No account credentials, chat prompts, or model calls.
internal sealed class CodexClient
{
    internal static readonly string Home = Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } path
        ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    private static string Executable()
    {
        // MSIX paths contain a version number, so resolve again after an app update.
        const string packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        try
        {
            using var registry = Registry.CurrentUser.OpenSubKey(packages);
            if (registry != null)
            {
                foreach (string name in registry.GetSubKeyNames().Where(n =>
                    n.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) &&
                    n.EndsWith("__2p2nqsd0c76g0", StringComparison.OrdinalIgnoreCase)).OrderDescending())
                {
                    using var key = registry.OpenSubKey(name);
                    if (key?.GetValue("PackageRootFolder") is not string root) continue;
                    string exe = Path.Combine(root, "app", "resources", "codex.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
        var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"npm\node_modules\@openai\codex");
        foreach (var folder in new[] { Path.Combine(npm, @"node_modules\@openai\codex-win32-x64"), npm })
            foreach (string bin in new[] { "bin", "codex" })
            {
                var exe = Path.Combine(folder, @"vendor\x86_64-pc-windows-msvc", bin, "codex.exe");
                if (File.Exists(exe)) return exe;
            }
        throw new FileNotFoundException("Install the Codex desktop app.");
    }

    private readonly SemaphoreSlim refresh = new(0, 1);
    private readonly LimitHistory history = new();
    public event Action<LimitReading?, string?>? Changed;
    public void Refresh()
    {
        try { refresh.Release(); } catch (SemaphoreFullException) { }
    }

    public async Task Monitor(CancellationToken stop)
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var server = new Connection(Executable());
                await server.Initialize(stop);
                while (!stop.IsCancellationRequested)
                {
                    var result = await server.Read(stop);
                    var reading = history.Observe(result, DateTimeOffset.UtcNow, Home);
                    Changed?.Invoke(reading, null);
                    failures = 0;

                    // Service notifications can be partial. Re-read the account before displaying a change.
                    using var pending = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    Task timer = refresh.WaitAsync(reading.NextRefresh(DateTimeOffset.UtcNow), pending.Token);
                    Task notice = server.WaitForChange(reading, pending.Token);
                    Task ready = await Task.WhenAny(timer, notice);
                    pending.Cancel();
                    await ready;
                    if (ready == notice) await Task.Delay(2000, stop);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                string message = ex switch
                {
                    FileNotFoundException => "Codex client unavailable",
                    UnauthorizedAccessException => "Sign in to Codex",
                    _ => "Can’t refresh usage"
                };
                Changed?.Invoke(null, message);
                int delay = 10 << Math.Min(failures++, 4);
                await refresh.WaitAsync(TimeSpan.FromSeconds(delay), stop);
            }
        }
    }

    // A single hidden stdio process stays connected for updates. No listening socket.
    private sealed class Connection : IDisposable
    {
        private readonly Process process;
        private int serial;
        private readonly Channel<JsonElement> messages = Channel.CreateUnbounded<JsonElement>();

        public Connection(string exe)
        {
            var info = new ProcessStartInfo(exe, "app-server --stdio")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            process = Process.Start(info) ?? throw new IOException();
            process.BeginErrorReadLine(); // Drain without retaining diagnostics.
            _ = Pump();
        }

        private async Task Pump()
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync() is string line)
                {
                    using var json = JsonDocument.Parse(line);
                    var root = json.RootElement;
                    if (root.TryGetProperty("id", out _) || IsUpdate(root))
                        messages.Writer.TryWrite(root.Clone());
                }
            }
            catch { /* Reader below will reconnect on EOF. */ }
            finally { messages.Writer.TryComplete(); }
        }

        private static bool IsUpdate(JsonElement root) =>
            root.TryGetProperty("method", out var m) && m.GetString() is "account/rateLimits/updated" or "account/updated";

        public async Task WaitForChange(LimitReading current, CancellationToken token)
        {
            while (true)
            {
                var element = await messages.Reader.ReadAsync(token);
                if (!IsUpdate(element)) continue;
                if (element.GetProperty("method").GetString() == "account/updated") return;
                if (element.TryGetProperty("params", out var data) && current.HasChange(data, DateTimeOffset.UtcNow)) return;
            }
        }

        public async Task Initialize(CancellationToken token)
        {
            await Request(new { method = "initialize", id = ++serial,
                @params = new { clientInfo = new { name = "weekly_meter", title = "Weekly Meter", version = "1.4.0" } } }, token);
            await process.StandardInput.WriteLineAsync("""{"method":"initialized"}""");
        }
        public Task<JsonElement> Read(CancellationToken token) =>
            Request(new { method = "account/rateLimits/read", id = ++serial }, token);

        private async Task<JsonElement> Request(object data, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(data).AsMemory(), timeout.Token);
            while (true)
            {
                var reply = await messages.Reader.ReadAsync(timeout.Token);
                if (!reply.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
                    id.GetInt32() != serial || reply.TryGetProperty("method", out _)) continue;
                if (reply.TryGetProperty("result", out var result)) return result;
                if (reply.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var message))
                {
                    string text = message.GetString() ?? "";
                    if (text.Contains("auth", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("login", StringComparison.OrdinalIgnoreCase) || text.Contains("401"))
                        throw new UnauthorizedAccessException();
                }
                throw new IOException();
            }
        }

        public void Dispose()
        {
            try { process.StandardInput.Close(); } catch { }
            try { if (!process.WaitForExit(1200)) process.Kill(); } catch { }
            process.Dispose();
        }
    }
}
