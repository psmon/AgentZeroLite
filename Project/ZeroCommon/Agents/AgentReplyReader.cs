using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Agent.Common.Agents;

/// <summary>The agent's answer at the end of a turn, as it wrote it. <see cref="Key"/> tells one answer from the next.</summary>
public sealed record AgentReply(string Text, DateTime AtUtc, string Key);

/// <summary>
/// Reads the last finished answer of an agent's conversation from the agent's own log — what a chat gateway posts as
/// the reply, instead of a picture of the terminal. Hermes can do that natively because it is the agent; a terminal
/// agent's words are in its log:
/// <list type="bullet">
/// <item><b>Claude</b> — the transcript (<c>&lt;config&gt;/projects/&lt;slug&gt;/&lt;session&gt;.jsonl</c>): the newest assistant
/// message whose <c>stop_reason</c> is <c>end_turn</c>, its text blocks joined (a message is written one content block a
/// line, under one <c>message.id</c>). Claude's docs warn the final message may reach the transcript after the turn ends
/// — so a caller that finds nothing new asks again on its next pass.</item>
/// <item><b>Codex</b> — the rollout (<c>$CODEX_HOME/sessions/**/rollout-…-&lt;thread&gt;.jsonl</c>): the newest
/// <c>task_complete</c> event's <c>last_agent_message</c>.</item>
/// </list>
/// Other agents (Hermes, shells) give null and the caller falls back to the screen. Reads the file's tail only.
/// </summary>
public static class AgentReplyReader
{
    /// <summary>How much of a log's end is read — a turn's answer is near the end.</summary>
    public const int TailBytes = 512 * 1024;

    private static readonly ConcurrentDictionary<string, string> RolloutPaths = new(StringComparer.OrdinalIgnoreCase);

    public static AgentReply? Last(AgentSessionRef? session)
    {
        if (session is null) return null;
        try
        {
            return session.Agent switch
            {
                "claude" => ClaudeTranscriptFolder.Find(session.ConfigDir, session.SessionId, session.Cwd) is { } path
                    ? LastClaude(ReadTail(path)) : null,
                "codex" => RolloutOf(session.ConfigDir, session.SessionId) is { } path
                    ? LastCodex(ReadTail(path)) : null,
                _ => null,
            };
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>The newest finished Claude answer in transcript <paramref name="lines"/>, or null.</summary>
    public static AgentReply? LastClaude(IReadOnlyList<string> lines)
    {
        // Find the newest end_turn line, then gather every text block of that message id (they precede it).
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (!line.Contains("\"end_turn\"", StringComparison.Ordinal) || !line.Contains("\"assistant\"", StringComparison.Ordinal)) continue;
            if (Parse(line) is not { } end) continue;
            using (end)
            {
                var root = end.RootElement;
                if (Str(root, "type") != "assistant" || !root.TryGetProperty("message", out var msg)) continue;
                if (Str(msg, "stop_reason") != "end_turn") continue;
                var id = Str(msg, "id") ?? Str(root, "uuid") ?? i.ToString();
                var at = Time(root);
                var parts = new List<string>();
                for (var j = i; j >= 0 && i - j < 400; j--)
                {
                    if (j != i && !lines[j].Contains(id, StringComparison.Ordinal)) continue;
                    using var doc = j == i ? null : Parse(lines[j]);
                    var r = j == i ? root : doc?.RootElement;
                    if (r is not { } el || Str(el, "type") != "assistant" || !el.TryGetProperty("message", out var m) || Str(m, "id") != Str(msg, "id")) continue;
                    if (m.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                    {
                        var texts = content.EnumerateArray()
                            .Where(c => Str(c, "type") == "text")
                            .Select(c => Str(c, "text") ?? "")
                            .Where(t => t.Length > 0)
                            .ToList();
                        if (texts.Count > 0) parts.Insert(0, string.Join("\n\n", texts));
                    }
                }
                var text = string.Join("\n\n", parts).Trim();
                return text.Length == 0 ? null : new AgentReply(text, at, "claude:" + id);
            }
        }
        return null;
    }

    /// <summary>The newest Codex <c>task_complete</c>'s message in rollout <paramref name="lines"/>, or null.</summary>
    public static AgentReply? LastCodex(IReadOnlyList<string> lines)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (!lines[i].Contains("\"task_complete\"", StringComparison.Ordinal)) continue;
            using var doc = Parse(lines[i]);
            if (doc is null) continue;
            var root = doc.RootElement;
            if (!root.TryGetProperty("payload", out var payload) || Str(payload, "type") != "task_complete") continue;
            var text = Str(payload, "last_agent_message")?.Trim();
            if (string.IsNullOrEmpty(text)) return null;
            var at = Time(root);
            return new AgentReply(text, at, "codex:" + at.Ticks);
        }
        return null;
    }

    /// <summary>The thread's rollout under <c>$CODEX_HOME/sessions</c> — found once, then remembered.</summary>
    private static string? RolloutOf(string codexHome, string threadId)
    {
        if (RolloutPaths.TryGetValue(threadId, out var known) && File.Exists(known)) return known;
        var sessions = Path.Combine(codexHome, "sessions");
        if (!Directory.Exists(sessions)) return null;
        var found = Directory.EnumerateFiles(sessions, $"rollout-*{threadId}.jsonl", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (found is not null) RolloutPaths[threadId] = found;
        return found;
    }

    /// <summary>The last <see cref="TailBytes"/> of a log as lines (the first, cut, line dropped). Shared read: the agent is writing it.</summary>
    public static List<string> ReadTail(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var start = Math.Max(0, fs.Length - TailBytes);
        fs.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[fs.Length - start];
        var read = 0;
        while (read < buffer.Length && fs.Read(buffer, read, buffer.Length - read) is var n and > 0) read += n;
        var lines = Encoding.UTF8.GetString(buffer, 0, read).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        if (start > 0 && lines.Count > 0) lines.RemoveAt(0);
        return lines;
    }

    private static JsonDocument? Parse(string line)
    {
        try { return JsonDocument.Parse(line); }
        catch (JsonException) { return null; } // a line still being written
    }

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTime Time(JsonElement root)
        => Str(root, "timestamp") is { } ts && DateTime.TryParse(ts, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
            ? t : DateTime.UtcNow;
}
