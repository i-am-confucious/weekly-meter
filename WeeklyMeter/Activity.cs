#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WeeklyMeter;

internal sealed record LocalTurn(string Id, string Title, string Kind, string Model,
    string? ParentTitle, DateTimeOffset Started, DateTimeOffset Updated, string? LastItem,
    DateTimeOffset? Reported = null, string? TurnId = null, RecentTokens? Tokens = null);

internal sealed record CompletedTurn(string ThreadId, string Kind, string Model, TimeSpan Duration);

internal sealed record RecentTokens(long Input, long Cached, long Output)
{
    public long Fresh => Input - Cached + Output;
}

internal static class Activity
{
    // The desktop app owns both databases. Read a short-lived snapshot of metadata
    // only. A crashed turn can stay inProgress even after a newer turn has ended.
    private const string Summary = """
        SELECT max(coalesce(t.started_at,0)*1000, coalesce(s.updated_at_ms,0),
                coalesce((SELECT i.completed_at_ms FROM thread_items i
                          WHERE i.thread_id=t.thread_id AND i.turn_id=t.turn_id AND i.completed_at_ms IS NOT NULL
                          ORDER BY i.rollout_ordinal DESC LIMIT 1),0)) AS updated_ms
        """;
    private const string CurrentTurns = """
        FROM thread_turns t JOIN state.threads s ON s.id=t.thread_id
        WHERE t.status='inProgress' AND s.archived=0
          AND s.creator_account_id=?1
          AND NOT EXISTS (SELECT 1 FROM thread_turns newer WHERE newer.thread_id=t.thread_id
                          AND newer.rollout_ordinal>t.rollout_ordinal)
        """;

    // Match string.IsNullOrWhiteSpace for legacy agents without returning
    // nickname text to the compact meter or the historical estimator.
    private const string HasNickname = """
        length(trim(s.agent_nickname, char(9,10,11,12,13,32,133,160,5760,
            8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288))) > 0
        """;

    private const string TurnDetails = $"""
        t.started_at,
            (SELECT i.item_type FROM thread_items i WHERE i.thread_id=t.thread_id AND i.turn_id=t.turn_id
             ORDER BY i.rollout_ordinal DESC LIMIT 1), s.rollout_path, t.turn_id
        {CurrentTurns}
        ORDER BY updated_ms DESC, t.thread_id
        """;

    private const string PanelQuery = $"""
        {Summary}, s.thread_source, s.agent_nickname, t.thread_id, s.name, s.agent_path, s.model,
            (SELECT p.name FROM state.thread_spawn_edges e JOIN state.threads p ON p.id=e.parent_thread_id
             WHERE e.child_thread_id=t.thread_id AND p.creator_account_id=?1
             LIMIT 1),
        {TurnDetails}
        """;

    private const string SmartQuery = $"""
        {Summary}, s.thread_source, {HasNickname}, t.thread_id, NULL, NULL, s.model, NULL,
        {TurnDetails}
        """;

    // The fast count skips token sampling between Smart refreshes.
    private const string CountQuery = $"""
        {Summary}
        {CurrentTurns}
        """;

    // Use wall time, including tool waits, just as the live elapsed clock does.
    // Unix seconds can coincide for a short turn. Use the measured duration
    // in that case, or when only one endpoint was saved. Return no names.
    private const string CompletedQuery = $"""
        WITH history AS (
            SELECT t.thread_id, t.rollout_ordinal, s.thread_source, s.model,
                {HasNickname} AS named,
                coalesce(t.completed_at * 1000, t.started_at * 1000 + t.duration_ms) AS finished,
                CASE WHEN t.completed_at > t.started_at THEN (t.completed_at - t.started_at) * 1000
                     WHEN typeof(t.duration_ms) = 'integer' THEN t.duration_ms END AS elapsed
            FROM thread_turns t JOIN state.threads s ON s.id=t.thread_id
            WHERE s.creator_account_id=?1 AND t.status='completed' AND length(trim(t.thread_id))>0
              AND (t.started_at IS NULL OR (typeof(t.started_at)='integer' AND t.started_at>0))
              AND (t.completed_at IS NULL OR (typeof(t.completed_at)='integer' AND t.completed_at>0))
              AND (t.started_at IS NULL OR t.completed_at IS NULL OR t.completed_at>=t.started_at)
        )
        SELECT thread_id, thread_source, named, model, elapsed FROM history
        WHERE elapsed>0 AND elapsed<finished AND finished<(CAST(strftime('%s','now') AS INTEGER)+1)*1000
        ORDER BY finished DESC, rollout_ordinal DESC, thread_id
        LIMIT 3000
        """;

    private static string? Text(nint row, int col) => Marshal.PtrToStringUTF8(sqlite3_column_text(row, col));

    private static string Kind(string? source, bool named) => source switch
    {
        "guardian_review" => "Review",
        "subagent" => "Agent",
        "agent_created_thread" or "automation" => "Task",
        _ => named ? "Agent" : "Chat"
    };

    private static void ReadAccount(string home, string? accountId, string sql, Action<nint> onRow)
    {
        // A shared Windows profile can hold local sessions for multiple accounts.
        if (string.IsNullOrWhiteSpace(accountId)) return;
        var history = Path.GetFullPath(Path.Combine(home, "thread_history_1.sqlite"));
        var state = Path.GetFullPath(Path.Combine(home, "state_5.sqlite"));
        if (!File.Exists(history) || !File.Exists(state))
            throw new FileNotFoundException("Local Codex activity databases are unavailable.");

        const int readOnly = 1, uri = 0x40;
        int rc = sqlite3_open_v2(history, out var db, readOnly | uri, 0);
        try
        {
            Check(rc);
            Check(sqlite3_busy_timeout(db, 200));
            Run(db, "ATTACH DATABASE ?1 AS state", new Uri(state).AbsoluteUri + "?mode=ro", null);
            Run(db, sql, accountId, onRow);
        }
        finally { if (db != 0) sqlite3_close_v2(db); }
    }

    internal static IReadOnlyList<CompletedTurn> Completed(string home, string? accountId)
    {
        var result = new List<CompletedTurn>();
        try
        {
            ReadAccount(home, accountId, CompletedQuery, row =>
            {
                var kind = Kind(Text(row, 1), sqlite3_column_int64(row, 2) != 0);
                result.Add(new CompletedTurn(Text(row, 0)!, kind, Text(row, 3) ?? "",
                    TimeSpan.FromMilliseconds(sqlite3_column_int64(row, 4))));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return []; // History may be missing, locked, or on an older schema.
        }
        return result;
    }

    private static void ReadCurrent(string home, string? accountId, string sql,
        Action<nint, DateTimeOffset> onTurn)
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-10);
        ReadAccount(home, accountId, sql, row =>
        {
            var updated = DateTimeOffset.FromUnixTimeMilliseconds(sqlite3_column_int64(row, 0));
            if (updated >= cutoff) onTurn(row, updated);
        });
    }

    internal static int CountActive(string home, string? accountId)
    {
        int count = 0;
        ReadCurrent(home, accountId, CountQuery, (_, _) => count++);
        return count;
    }

    internal static IReadOnlyList<LocalTurn> Read(string home, string? accountId, bool includeNames = true)
    {
        var result = new List<LocalTurn>();
        var files = new List<string?>();
        ReadCurrent(home, accountId, includeNames ? PanelQuery : SmartQuery, (row, updated) =>
        {
            var nickname = includeNames ? Clean(Text(row, 2)) : null;
            var kind = Kind(Text(row, 1), includeNames ? nickname != null : sqlite3_column_int64(row, 2) != 0);
            var id = Text(row, 3)!;
            string title = "";
            if (includeNames)
            {
                var path = Text(row, 5)?.TrimEnd('/').Split('/')[^1];
                var label = string.Equals(path, "root", StringComparison.OrdinalIgnoreCase)
                    ? null : Clean(path?.Replace('_', ' ').Replace('-', ' '));
                title = Clean(Text(row, 4)) ?? label ?? nickname ?? $"{kind} {id[Math.Max(0, id.Length-6)..]}";
            }
            var start = sqlite3_column_int64(row, 8);
            files.Add(Text(row, 10));
            result.Add(new LocalTurn(id, title, kind, Text(row, 6) ?? "", includeNames ? Clean(Text(row, 7)) : null,
                start > 0 ? DateTimeOffset.FromUnixTimeSeconds(start) : updated, updated, Text(row, 9), TurnId: Text(row, 11)));
        });
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < result.Count; i++)
            result[i] = WithUsage(home, files[i], result[i], now);
        return result;
    }

    // Read only a bounded tail when sampling tokens. Never retain session
    // content or assume a partial minute is representative of a full minute.
    internal static LocalTurn WithUsage(string home, string? path, LocalTurn turn, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(path)) return turn;
        try
        {
            if (path.StartsWith(@"\\?\")) path = path[4..];
            path = Path.GetFullPath(path, Path.GetFullPath(home));
            var root = Path.GetFullPath(Path.Combine(home, "sessions")) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                !path.EndsWith("-" + turn.Id + ".jsonl", StringComparison.OrdinalIgnoreCase)) return turn;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = file.Length;
            if (length == 0) return turn;
            // Most minutes fit in 512 KiB. Expand once for tool-heavy turns
            // when the beginning of the minute was cut off by a large result.
            for (int limit = 512 * 1024; ; limit = 4 * 1024 * 1024)
            {
                int count = (int)Math.Min(length, limit);
                var buffer = ArrayPool<byte>.Shared.Rent(count);
                try
                {
                    file.Position = length - count;
                    file.ReadExactly(buffer.AsSpan(0, count));
                    var sample = Measure(buffer.AsMemory(0, count), count == length, turn, now, out bool covered);
                    if (covered || limit == 4 * 1024 * 1024) return sample;
                }
                finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
            }
        }
        catch { return turn; } // A rotating rollout must not hide an open turn.
    }

    private static LocalTurn Measure(ReadOnlyMemory<byte> tail, bool fullFile, LocalTurn turn, DateTimeOffset now, out bool covered)
    {
        var cutoff = now.AddSeconds(-60);
        if (turn.Started > cutoff) cutoff = turn.Started;
        covered = fullFile;
        bool known = false, incomplete = false;
        bool? matching = null;
        DateTimeOffset? reported = null;
        long input = 0, cached = 0, output = 0;
        var totals = new HashSet<long>();
        var untallied = new HashSet<(DateTimeOffset At, long Input, long Output)>();
        // Discard the cut first record and a final record still being written.
        int start = fullFile ? 0 : tail.Span.IndexOf((byte)'\n') + 1;
        while (start < tail.Length)
        {
            int size = tail.Span[start..].IndexOf((byte)'\n');
            if (size < 0) break;
            var line = tail.Slice(start, size);
            start += size + 1;
            if (size == 0) continue;
            try
            {
                var kind = Header(line.Span, turn.TurnId, out var at, out var matches);
                if (at == default || at > now) continue;
                if (at <= cutoff) covered = true;
                if (kind is Record.Start or Record.Context && matches.HasValue)
                {
                    if (matches == true && matching != true)
                    {
                        // A marker distinguishes adjacent turns that began in
                        // the same second according to the SQLite timestamps.
                        reported = null;
                        input = cached = output = 0;
                        incomplete = false;
                        known = true;
                    }
                    if (matches == true && kind == Record.Start) covered = true;
                    matching = matches;
                    continue;
                }
                if (kind != Record.Usage) continue;
                using var doc = JsonDocument.Parse(line);
                var data = doc.RootElement.GetProperty("payload");
                if (!data.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object ||
                    !info.TryGetProperty("last_token_usage", out var usage) || usage.ValueKind != JsonValueKind.Object) continue;
                bool hasOutput = Number(usage, "output_tokens", out long produced);
                bool measured = Number(usage, "input_tokens", out long consumed);
                if (measured && hasOutput && produced == 0 && consumed == 0) continue;
                // Repeated quota notifications can echo the last model call.
                // Seed deduplication even before the minute and turn boundary.
                bool distinct = info.TryGetProperty("total_token_usage", out var sum) && Count(sum, out long total)
                    ? totals.Add(total) : untallied.Add((at, consumed, produced));
                if (matching == false || at < turn.Started ||
                    (turn.TurnId != null && data.TryGetProperty("turn_id", out var key) &&
                     key.ValueKind == JsonValueKind.String && !key.ValueEquals(turn.TurnId))) continue;
                known = true;
                if (!distinct) continue;
                if (produced > 0 && (reported == null || at > reported)) reported = at;
                if (at < cutoff) continue;
                if (!measured || !hasOutput || !Number(usage, "cached_input_tokens", out long reused) || reused > consumed)
                {
                    incomplete = true;
                    continue;
                }
                checked
                {
                    input += consumed;
                    cached += reused;
                    output += produced;
                    _ = input - cached + output;
                }
            }
            catch (JsonException) { /* Ignore isolated damaged records. */ }
        }
        return turn with { Reported = reported,
            Tokens = covered && known && !incomplete ? new RecentTokens(input, cached, output) : null };
    }

    private static bool Number(JsonElement element, string name, out long number)
    {
        number = 0;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number) && number >= 0;
    }

    private static bool Count(JsonElement usage, out long total)
    {
        if (Number(usage, "total_tokens", out total)) return true;
        if (!Number(usage, "input_tokens", out var input) || !Number(usage, "output_tokens", out var output)) return false;
        total = checked(input + output);
        return true;
    }

    private enum Record { Other, Start, Context, Usage }

    // Only inspect the envelope and the start of its payload. Stop before
    // decoding any prompts, messages, tool output or context instructions.
    private static Record Header(ReadOnlySpan<byte> line, string? turnId, out DateTimeOffset at, out bool? matches)
    {
        at = default;
        matches = null;
        var reader = new Utf8JsonReader(line);
        bool context = false, message = false, marker = false;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            if (reader.CurrentDepth == 1)
            {
                if (reader.ValueTextEquals("timestamp"u8))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.String || !reader.TryGetDateTimeOffset(out at))
                        return Record.Other;
                }
                else if (reader.ValueTextEquals("type"u8))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.String) return Record.Other;
                    context = reader.ValueTextEquals("turn_context"u8);
                    message = reader.ValueTextEquals("event_msg"u8);
                    if (!context && !message) return Record.Other;
                }
                else if (!reader.ValueTextEquals("payload"u8))
                {
                    // Additional envelope fields such as ordinal precede type.
                    if (!reader.Read()) return Record.Other;
                    reader.Skip();
                }
            }
            else if (reader.CurrentDepth == 2)
            {
                if (message && reader.ValueTextEquals("type"u8))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.String) return Record.Other;
                    if (reader.ValueTextEquals("token_count"u8)) return Record.Usage;
                    marker = reader.ValueTextEquals("task_started"u8);
                    if (!marker) return Record.Other;
                    if (matches.HasValue) return Record.Start;
                }
                else if ((context || message) && reader.ValueTextEquals("turn_id"u8))
                {
                    if (turnId != null && reader.Read() && reader.TokenType == JsonTokenType.String)
                        matches = reader.ValueTextEquals(turnId);
                    if (context) return Record.Context;
                    if (marker) return Record.Start;
                }
                else if (marker)
                {
                    // Newer clients put turn_attribution before turn_id.
                    if (!reader.Read()) return Record.Other;
                    reader.Skip();
                }
                else return Record.Other;
            }
        }
        return Record.Other;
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
