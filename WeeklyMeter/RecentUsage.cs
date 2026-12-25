#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WeeklyMeter;

internal static class RecentUsage
{
    private const int MiB = 1024 * 1024;

    // One startup pass. Use modification times because a turn can continue in
    // yesterday's file. Never decode a session or prompt into a managed string.
    internal static List<(DateTimeOffset At, double Left)> Read(
        string home, string accountId, long resetSeconds, DateTimeOffset since, LimitWindow window = LimitWindow.Weekly)
    {
        var points = new HashSet<(DateTimeOffset At, double Left)>();
        var directory = new DirectoryInfo(Path.Combine(home, "sessions"));
        if (!directory.Exists || string.IsNullOrWhiteSpace(accountId) || resetSeconds <= 0) return [];
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 3,
            IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
        };
        var files = directory.EnumerateFiles("rollout-*.jsonl", options)
            .Where(f => f.LastWriteTimeUtc >= since.UtcDateTime)
            .OrderByDescending(f => f.LastWriteTimeUtc);
        int budget = 54 * MiB;
        byte[] buffer = new byte[12 * MiB];
        try
        {
            foreach (var file in files)
            {
                if (budget <= 0) break;
                try
                {
                    using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
                    long length = stream.Length;
                    int head = 0;
                    bool? match = null;
                    // The first line can contain a large session preamble. Stop
                    // parsing as soon as the account and record type are known.
                    int maxHead = (int)Math.Min(length, Math.Min(budget, MiB));
                    while (match == null && head < maxHead)
                    {
                        int next = Math.Min(maxHead, Math.Max(4096, head * 2));
                        budget -= next - head;
                        stream.ReadExactly(buffer.AsSpan(head, next - head));
                        head = next;
                        match = MatchesAccount(buffer.AsSpan(0, head), accountId);
                    }
                    if (match != true) continue;

                    int count = (int)Math.Min(length, Math.Min(buffer.Length, budget + head));
                    if (count < length)
                    {
                        // Seek directly to the tail of very large rollouts.
                        count = Math.Min(count, budget);
                        stream.Position = length - count;
                        head = 0;
                    }
                    budget -= count - head;
                    stream.ReadExactly(buffer.AsSpan(head, count - head));
                    // Drop the header or a partial first record, and only use
                    // newline-terminated records while the writer is appending.
                    int start = 0;
                    while (start < count)
                    {
                        int size = buffer.AsSpan(start, count - start).IndexOf((byte)'\n');
                        if (size < 0) break;
                        if (start > 0 && buffer.AsSpan(start, size).IndexOf("\"token_count\""u8) >= 0 &&
                            TryPoint(buffer.AsMemory(start, size), resetSeconds, since, window, out var point))
                            points.Add(point);
                        start += size + 1;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                { /* A rotating or malformed session must not prevent reading the others. */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { Array.Clear(buffer); }
        return points.OrderBy(p => p.At).ToList();
    }

    private static bool? MatchesAccount(ReadOnlySpan<byte> bytes, string accountId)
    {
        int end = bytes.IndexOf((byte)'\n');
        var reader = new Utf8JsonReader(end < 0 ? bytes : bytes[..end], end >= 0, default);
        bool meta = false, payload = false, matched = false;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            if (reader.CurrentDepth == 1)
            {
                payload = reader.ValueTextEquals("payload"u8);
                if (!reader.ValueTextEquals("type"u8)) continue;
                if (!reader.Read()) break;
                if (reader.TokenType != JsonTokenType.String || !reader.ValueTextEquals("session_meta"u8)) return false;
                meta = true;
            }
            else if (payload && reader.CurrentDepth == 2 && reader.ValueTextEquals("creator_account_id"u8))
            {
                if (!reader.Read()) break;
                if (reader.TokenType != JsonTokenType.String || !reader.ValueTextEquals(accountId)) return false;
                matched = true;
            }
            if (meta && matched) return true;
        }
        return end < 0 ? null : false;
    }

    private static JsonElement Field(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static bool Is(JsonElement field, string value) =>
        field.ValueKind == JsonValueKind.String && field.ValueEquals(value);

    private static bool TryPoint(ReadOnlyMemory<byte> line, long resetSeconds, DateTimeOffset since, LimitWindow window,
        out (DateTimeOffset At, double Left) point)
    {
        point = default;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var payload = Field(root, "payload");
            var limits = Field(payload, "rate_limits");
            var stamp = Field(root, "timestamp");
            if (!Is(Field(root, "type"), "event_msg") || !Is(Field(payload, "type"), "token_count") ||
                !Is(Field(limits, "limit_id"), "codex") || stamp.ValueKind != JsonValueKind.String ||
                !stamp.TryGetDateTimeOffset(out var time) || time < since) return false;
            foreach (var slot in new[] { "primary", "secondary" })
            {
                var entry = Field(limits, slot);
                var minutes = Field(entry, "window_minutes");
                var reset = Field(entry, "resets_at");
                var used = Field(entry, "used_percent");
                if (minutes.ValueKind != JsonValueKind.Number || !minutes.TryGetInt32(out var m) || m != (int)window ||
                    reset.ValueKind != JsonValueKind.Number || !reset.TryGetInt64(out var r) || r != resetSeconds ||
                    used.ValueKind != JsonValueKind.Number || !used.TryGetDouble(out var u) || !(u is >= 0 and <= 100))
                    continue;
                point = (time, 100 - u);
                return true;
            }
        }
        catch (JsonException) { }
        return false;
    }
}
