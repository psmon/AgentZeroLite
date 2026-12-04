using System.Text.Json;

namespace Agent.Common.Agents;

/// <summary>
/// The folder a Claude Code session is working in, read from its transcript
/// (<c>&lt;config&gt;/projects/&lt;slug&gt;/&lt;sessionId&gt;.jsonl</c>): the newest record's top-level <c>cwd</c>.
///
/// <para>Why not the status file's <c>cwd</c>: measured on 2.1.335 (harness/knowledge/_shared/
/// worktree-detection-signals.md), that value follows a worktree only when Claude creates it by name
/// (<c>EnterWorktree {"name":…}</c>). Entering an existing worktree by path, or moving there with a Bash
/// <c>cd</c> and no EnterWorktree at all, left it on the main tree for good — the sidebar showed those
/// terminals at home while they committed in the worktree. The transcript's records carry the folder the
/// Bash tool stands in (what <c>pwd</c> prints) from the first record after the move, in all three ways.
/// The status file is still read for state and the session id; its <c>cwd</c> only locates the transcript.</para>
///
/// <para>Two traps: only the record's <b>top-level</b> <c>cwd</c> counts — a line also carries tool output
/// full of other paths (<c>/c/code/…</c> from Git Bash); and where the transcript lives depends on how the
/// session entered the tree (moved to the worktree's slug, or left in the main tree's), so the slug of the
/// status file's <c>cwd</c> is tried first and every <c>projects/*</c> folder after it.</para>
///
/// <para>Called on the tracker's pass (1.5 s): the file is followed incrementally — the first read takes the
/// last <see cref="FirstReadBytes"/>, later ones only what was appended, nothing when its length is unchanged.</para>
/// </summary>
public sealed class ClaudeTranscriptFolder
{
    /// <summary>How much of an existing transcript the first read takes. Transcripts run to megabytes; nearly every record has a cwd.</summary>
    public const int FirstReadBytes = 256 * 1024;

    private readonly Func<long> _now;
    private readonly Dictionary<string, Tail> _tails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _missedAt = new(StringComparer.OrdinalIgnoreCase);
    private long _pass;

    /// <summary>How long a transcript not found yet is left alone before the folders are searched again.</summary>
    public long RetryMs { get; init; } = 3_000;

    public ClaudeTranscriptFolder(Func<long>? nowMs = null) => _now = nowMs ?? (() => Environment.TickCount64);

    /// <summary>Start of a tracker pass; sessions nobody asked about for a while are dropped.</summary>
    public void BeginPass()
    {
        _pass++;
        foreach (var key in _tails.Where(p => _pass - p.Value.AskedOn > 20).Select(p => p.Key).ToList())
            _tails.Remove(key);
    }

    /// <summary>The session's working folder, or null when its transcript is not found or names none yet.</summary>
    public string? FolderOf(string configDir, string sessionId, string statusCwd)
    {
        if (string.IsNullOrEmpty(configDir) || string.IsNullOrEmpty(sessionId)) return null;
        var key = configDir + "|" + sessionId;

        if (!_tails.TryGetValue(key, out var tail) || !File.Exists(tail.Path))
        {
            _tails.Remove(key);
            if (_missedAt.TryGetValue(key, out var at) && _now() - at < RetryMs) return null;
            if (Find(configDir, sessionId, statusCwd) is not { } path)
            {
                _missedAt[key] = _now();
                return null;
            }
            _missedAt.Remove(key);
            _tails[key] = tail = new Tail(path);
        }
        tail.AskedOn = _pass;
        return tail.CatchUp();
    }

    /// <summary>The transcript's path: under the status cwd's slug, else whichever <c>projects/*</c> folder holds it.</summary>
    internal static string? Find(string configDir, string sessionId, string statusCwd)
    {
        var projects = Path.Combine(configDir, "projects");
        var file = sessionId + ".jsonl";
        if (!string.IsNullOrEmpty(statusCwd))
        {
            var direct = Path.Combine(projects, ClaudeSessionLocator.Slug(statusCwd), file);
            if (File.Exists(direct)) return direct;
        }
        try
        {
            if (!Directory.Exists(projects)) return null;
            foreach (var dir in Directory.EnumerateDirectories(projects))
            {
                var candidate = Path.Combine(dir, file);
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>The top-level <c>cwd</c> of one transcript line, or null (no such field, not a JSON object, a line cut short).</summary>
    internal static string? TopLevelCwd(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line, new JsonReaderOptions { AllowTrailingCommas = true });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) return null;
                if (reader.TokenType != JsonTokenType.PropertyName) return null;
                var isCwd = reader.ValueTextEquals("cwd"u8);
                if (!reader.Read()) return null;
                if (isCwd)
                    return reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: > 0 } cwd ? cwd : null;
                reader.Skip();   // a nested object or array — tool input/output — is never looked into
            }
        }
        catch (JsonException) { }
        return null;
    }

    private sealed class Tail(string path)
    {
        public string Path { get; } = path;
        public long AskedOn { get; set; }
        private long _offset = -1;
        private byte[] _partial = Array.Empty<byte>();
        private string? _cwd;

        public string? CatchUp()
        {
            byte[] chunk;
            var dropFirstLine = false;
            try
            {
                using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var length = fs.Length;
                if (_offset > length) { _offset = -1; _partial = Array.Empty<byte>(); _cwd = null; }   // rewritten: start over
                if (_offset < 0)
                {
                    _offset = Math.Max(0, length - FirstReadBytes);
                    dropFirstLine = _offset > 0;   // began mid-line
                }
                if (length == _offset) return _cwd;
                fs.Seek(_offset, SeekOrigin.Begin);
                chunk = new byte[length - _offset];
                var read = fs.ReadAtLeast(chunk, chunk.Length, throwOnEndOfStream: false);
                _offset += read;
                if (read < chunk.Length) Array.Resize(ref chunk, read);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return _cwd; }

            var data = _partial.Length == 0 ? chunk : [.. _partial, .. chunk];
            var lastNl = Array.LastIndexOf(data, (byte)'\n');
            if (lastNl < 0) { _partial = data; return _cwd; }   // no whole line yet
            _partial = data[(lastNl + 1)..];

            ReadOnlySpan<byte> span = data.AsSpan(0, lastNl);
            if (dropFirstLine)
            {
                var first = span.IndexOf((byte)'\n');
                span = first < 0 ? ReadOnlySpan<byte>.Empty : span[(first + 1)..];
            }
            // Newest first: the last line with a cwd is the answer, earlier ones need no parse.
            while (!span.IsEmpty)
            {
                var nl = span.LastIndexOf((byte)'\n');
                var line = nl < 0 ? span : span[(nl + 1)..];
                if (line.Length > 0 && line[^1] == (byte)'\r') line = line[..^1];
                if (line.IndexOf("\"cwd\""u8) >= 0 && TopLevelCwd(line) is { } cwd) { _cwd = cwd; break; }
                span = nl < 0 ? ReadOnlySpan<byte>.Empty : span[..nl];
            }
            return _cwd;
        }
    }
}
