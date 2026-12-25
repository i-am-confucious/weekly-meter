using System.Text;
using WeeklyMeter;

// Every run is independent. Keep all synthetic files under the ignored test bin/ directory.
string root = Path.Combine(AppContext.BaseDirectory, $"state-{Guid.NewGuid():N}");
const string a = "synthetic-first-account", b = "synthetic-second-account";
const int week = 7 * 24 * 60 * 60;
long deadline = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 120;
int checks = 0, failures = 0;
void Check(bool ok, string label)
{
    checks++;
    if (!ok) { failures++; Console.WriteLine($"Failed: {label}"); }
}
ResetTracker Start(string scenario) =>
    new(Directory.CreateDirectory(Path.Combine(root, scenario)).FullName);
Snapshot Sample(int seconds, double left, int resetOffset, string? account = a) =>
    new(DateTimeOffset.FromUnixTimeSeconds(deadline + seconds), left, deadline + resetOffset, account);

var ordinary = Start("ordinary");
ordinary.Observe(Sample(-100, 100, 0));
Check(!ordinary.Pending, "first observation at full quota");
ordinary.Observe(Sample(-90, 98, 0));
Check(!ordinary.Pending, "ordinary usage");
ordinary.Observe(Sample(-80, 99, 0));
Check(!ordinary.Pending, "one-point correction");
ordinary.Observe(Sample(-70, 100, 0));
Check(!ordinary.Pending, "small correction to full");
ordinary.Observe(Sample(-60, 20, 0));
ordinary.Observe(Sample(-50, 20, week));
Check(!ordinary.Pending, "schedule shift before the old deadline");
var shifted = Start("shifted");
shifted.Observe(Sample(-100, 98, 0));
shifted.Observe(Sample(-90, 99, week));
Check(!shifted.Pending, "a one-point correction with a new date is not a reset");

foreach (int next in new[] { 0, week })
{
    var early = Start($"early-{next}");
    early.Observe(Sample(-120, 94, 0));
    early.Observe(Sample(-100, 100, next));
    Check(early.Pending, $"early refill, deadline offset {next}");
    Check(early.TryDeliver(true, () => true), "early refill delivery");
    early.Observe(Sample(-90, 100, next));
    Check(!early.Pending, "repeated full reading");
    early = Start($"early-{next}");
    early.Observe(Sample(10, 99, week));
    Check(!early.Pending, "no duplicate when the new deadline appears later");
}

var expired = Start("expired");
expired.Observe(Sample(-100, 20, 0));
expired.Observe(Sample(2, 100, 0));
Check(!expired.Pending, "expired deadline cannot confirm a refill");
expired.Observe(Sample(3, 20, week));
Check(expired.Pending, "new deadline confirms reset even with equal quota");

var delivery = Start("restart");
delivery.Observe(Sample(-60, 40, 0));
Check(!delivery.Pending, "first observation at partial quota");
delivery = Start("restart");
delivery.Observe(Sample(10, 30, week));
Check(delivery.Pending, "reset across restart even with lower quota");
int calls = 0;
bool Show() { calls++; return true; }
Check(!delivery.TryDeliver(false, Show) && calls == 0 && delivery.Pending, "inactive desktop defers delivery");
delivery = Start("restart");
delivery.Observe(Sample(20, 29, week));
Check(delivery.Pending, "pending delivery survives restart and normal usage");
Check(!delivery.TryDeliver(true, () => { calls++; return false; }) && calls == 1 && delivery.Pending,
    "failed display remains pending");
Check(delivery.TryDeliver(true, Show) && calls == 2 && !delivery.Pending, "successful retry");
Check(!delivery.TryDeliver(true, Show) && calls == 2, "deduplicate delivery");
delivery = Start("restart");
delivery.Observe(Sample(30, 29, week));
Check(!delivery.Pending && !delivery.TryDeliver(true, Show) && calls == 2, "deduplicate across restarts");

var accounts = Start("accounts");
accounts.Observe(Sample(-60, 12, 0, a));
accounts.Observe(Sample(10, 100, week, b));
Check(!accounts.Pending, "account switch is not a reset");
accounts.Observe(Sample(20, 11, week, a));
Check(accounts.Pending, "returning account retains its own deadline");
accounts.Observe(Sample(25, 11, week, null));
Check(!accounts.Pending && !accounts.TryDeliver(true, Show) && calls == 2, "unknown account hides pending reset");
accounts.Observe(Sample(30, 99, week, b));
Check(!accounts.Pending && !accounts.TryDeliver(true, Show) && calls == 2, "pending reset belongs only to first account");
accounts.Observe(Sample(40, 10, week, a));
Check(accounts.Pending && accounts.TryDeliver(true, Show) && calls == 3, "return to pending account");

var anonymous = Start("anonymous");
anonymous.Observe(Sample(-60, 12, 0, null));
anonymous.Observe(Sample(10, 100, week, null));
Check(!anonymous.Pending, "no reset attributed to an unknown account");

string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
Check(files.Length > 0, "state written");
foreach (var account in new[] { a, b })
{
    bool RawId(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        return Path.GetRelativePath(root, path).Contains(account, StringComparison.OrdinalIgnoreCase)
            || data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(account)) >= 0
            || data.AsSpan().IndexOf(Encoding.Unicode.GetBytes(account)) >= 0;
    }
    Check(!files.Any(RawId), "no raw account ID in saved filenames or data");
}
Console.WriteLine($"{checks - failures}/{checks} reset checks passed");
return failures;

namespace WeeklyMeter
{
    internal static class RecentUsage
    {
        public static List<(DateTimeOffset At, double Left)> Read(string home, string account, long reset, DateTimeOffset since) => [];
    }
}
