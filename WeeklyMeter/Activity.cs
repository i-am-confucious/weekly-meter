#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WeeklyMeter;

internal sealed record LocalTurn(string Id, string Title, string Kind, string Model,
    string? ParentTitle, DateTimeOffset Started, DateTimeOffset Updated, string? LastItem,
    DateTimeOffset? Reported = null);

internal static class Activity
{
    // The desktop app owns both databases. Read a short-lived snapshot of metadata
    // only. A crashed turn can stay inProgress even after a newer turn has ended.
    private const string Query = """
        SELECT t.thread_id, s.name, s.agent_path, s.agent_nickname, s.thread_source, s.model,
            (SELECT p.name FROM state.thread_spawn_edges e JOIN state.threads p ON p.id=e.parent_thread_id
             WHERE e.child_thread_id=t.thread_id AND p.creator_account_id=?1
             LIMIT 1),
            t.started_at,
            max(coalesce(t.started_at,0)*1000, coalesce(s.updated_at_ms,0),
                coalesce((SELECT i.completed_at_ms FROM thread_items i
                          WHERE i.thread_id=t.thread_id AND i.turn_id=t.turn_id AND i.completed_at_ms IS NOT NULL
                          ORDER BY i.rollout_ordinal DESC LIMIT 1),0)) AS updated_ms,
            (SELECT i.item_type FROM thread_items i WHERE i.thread_id=t.thread_id AND i.turn_id=t.turn_id
             ORDER BY i.rollout_ordinal DESC LIMIT 1), s.rollout_path
        FROM thread_turns t JOIN state.threads s ON s.id=t.thread_id
        WHERE t.status='inProgress' AND s.archived=0
          AND s.creator_account_id=?1
          AND NOT EXISTS (SELECT 1 FROM thread_turns newer WHERE newer.thread_id=t.thread_id
                          AND newer.rollout_ordinal>t.rollout_ordinal)
        ORDER BY updated_ms DESC, t.thread_id
        """;

    internal static IReadOnlyList<LocalTurn> Read(string home, string? accountId)
    {
        // A shared Windows profile can hold local sessions for multiple accounts.
        if (string.IsNullOrWhiteSpace(accountId)) return [];
        var history = Path.GetFullPath(Path.Combine(home, "thread_history_1.sqlite"));
        var state = Path.GetFullPath(Path.Combine(home, "state_5.sqlite"));
        if (!File.Exists(history) || !File.Exists(state))
            throw new FileNotFoundException("Local Codex activity databases are unavailable.");

        var result = new List<LocalTurn>();
        var files = new List<string?>();
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-10);
        const int readOnly = 1, uri = 0x40;
        int rc = sqlite3_open_v2(history, out var db, readOnly | uri, 0);
        try
        {
            Check(rc);
            Check(sqlite3_busy_timeout(db, 200));
            Run(db, "ATTACH DATABASE ?1 AS state", new Uri(state).AbsoluteUri + "?mode=ro", null);
            Run(db, Query, accountId, row =>
            {
                string? Text(int col) => Marshal.PtrToStringUTF8(sqlite3_column_text(row, col));
                var updated = DateTimeOffset.FromUnixTimeMilliseconds(sqlite3_column_int64(row, 8));
                if (updated < cutoff) return;
                var id = Text(0)!;
                var path = Text(2)?.TrimEnd('/').Split('/')[^1];
                var nickname = Clean(Text(3));
                string kind = Text(4) switch
                {
                    "guardian_review" => "Review",
                    "subagent" => "Agent",
                    "agent_created_thread" or "automation" => "Task",
                    _ => nickname is null ? "Chat" : "Agent"
                };
                var label = string.Equals(path, "root", StringComparison.OrdinalIgnoreCase)
                    ? null : Clean(path?.Replace('_', ' ').Replace('-', ' '));
                var title = Clean(Text(1)) ?? label ?? nickname ?? $"{kind} {id[Math.Max(0, id.Length-6)..]}";
                var start = sqlite3_column_int64(row, 7);
                files.Add(Text(10));
                result.Add(new LocalTurn(id, title, kind, Text(5) ?? "", Clean(Text(6)),
                    start > 0 ? DateTimeOffset.FromUnixTimeSeconds(start) : updated, updated, Text(9)));
            });
        }
        finally { if (db != 0) sqlite3_close_v2(db); }
        for (int i = 0; i < result.Count; i++)
            result[i] = result[i] with { Reported = ReportTime(home, files[i], result[i]) };
        return result;
    }

    // A tool can run without a model response. Check for a recent token report
    // for this open turn. An absent report is unknown, not proof of inactivity.
    private static DateTimeOffset? ReportTime(string home, string? path, LocalTurn turn)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            if (path.StartsWith(@"\\?\")) path = path[4..];
            path = Path.GetFullPath(path, Path.GetFullPath(home));
            var root = Path.GetFullPath(Path.Combine(home, "sessions")) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                !path.EndsWith("-" + turn.Id + ".jsonl", StringComparison.OrdinalIgnoreCase)) return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[(int)Math.Min(file.Length, 80 * 1024)];
            file.Seek(-bytes.Length, SeekOrigin.End);
            file.ReadExactly(bytes);
            int end = bytes.AsSpan().LastIndexOf((byte)'\n');
            while (end > 0)
            {
                int start = bytes.AsSpan(0, end).LastIndexOf((byte)'\n') + 1;
                var line = bytes.AsMemory(start, end - start);
                end = start - 1;
                if (line.Span[..Math.Min(line.Length, 180)].IndexOf("\"token_count\""u8) < 0) continue;
                using var doc = JsonDocument.Parse(line);
                var rootJson = doc.RootElement;
                if (rootJson.GetProperty("type").GetString() != "event_msg") continue;
                var data = rootJson.GetProperty("payload");
                if (data.GetProperty("type").GetString() != "token_count" ||
                    !data.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object ||
                    !info.TryGetProperty("last_token_usage", out var usage) || usage.ValueKind != JsonValueKind.Object ||
                    !usage.TryGetProperty("output_tokens", out var n) || n.GetInt64() <= 0) continue;
                var at = rootJson.GetProperty("timestamp").GetDateTimeOffset();
                return at >= turn.Started && at <= DateTimeOffset.UtcNow.AddSeconds(2) ? at : null;
            }
        }
        catch { /* A missing/partial local event should not hide a running turn. */ }
        return null;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null
        : text.Trim().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');

    private static void Run(nint db, string sql, string? value, Action<nint>? onRow)
    {
        Check(sqlite3_prepare_v2(db, sql, -1, out var statement, 0));
        try
        {
            // An unbound parameter is SQL NULL. SQLITE_TRANSIENT copies a bound string.
            if (value != null) Check(sqlite3_bind_text(statement, 1, value, -1, -1));
            const int row = 100, done = 101;
            int status;
            while ((status = sqlite3_step(statement)) == row) onRow?.Invoke(statement);
            if (status != done) Check(status);
        }
        finally { sqlite3_finalize(statement); }
    }

    private static void Check(int status)
    {
        if (status != 0) throw new IOException($"Local Codex activity unavailable (SQLite {status}).");
    }

    private const string Lib = "winsqlite3.dll";
    private const UnmanagedType Utf8 = UnmanagedType.LPUTF8Str;
    [DllImport(Lib)] private static extern int sqlite3_open_v2([MarshalAs(Utf8)] string path, out nint db, int flags, nint vfs);
    [DllImport(Lib)] private static extern int sqlite3_close_v2(nint db);
    [DllImport(Lib)] private static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport(Lib)] private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(Utf8)] string sql, int n, out nint statement, nint tail);
    [DllImport(Lib)] private static extern int sqlite3_bind_text(nint statement, int col, [MarshalAs(Utf8)] string value, int n, nint destructor);
    [DllImport(Lib)] private static extern int sqlite3_step(nint statement);
    [DllImport(Lib)] private static extern nint sqlite3_column_text(nint statement, int col);
    [DllImport(Lib)] private static extern long sqlite3_column_int64(nint statement, int col);
    [DllImport(Lib)] private static extern int sqlite3_finalize(nint statement);
}
