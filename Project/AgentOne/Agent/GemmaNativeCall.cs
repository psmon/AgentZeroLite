using System.Text;
using System.Text.Json;
using AgentOne.Tools;

namespace AgentOne.Agent;

/// <summary>
/// Gemma 4's own tool-call syntax, turned into the JSON envelope. Asked for one
/// JSON object, gemma-4 sometimes answers in the format it was trained on:
/// <code>&lt;|tool_call&gt;call:write_file{args:{content:&lt;|"|&gt;# Title…&lt;|"|&gt;,path:"a/b.md"}}&lt;tool_call|&gt;</code>
/// — bare keys, strings either JSON-quoted or fenced in <c>&lt;|"|&gt;</c> with
/// real newlines inside, the arguments sometimes under an <c>args</c> key and
/// sometimes not. Measured (2026-09-30): two such write_file calls were taken
/// for prose and shown to the user as the answer, nothing was written, and the
/// claim check called the turn a false report.
///
/// ZeroCommon has a converter for the same marker (<c>GemmaNativeToolCall</c>),
/// but it accepts JSON arguments only, and agent-one references nothing in the
/// solution — so this is the small part it needs, written again.
/// </summary>
public static class GemmaNativeCall
{
    public const string OpenMarker = "<|tool_call>";
    private const string CloseMarker = "<tool_call|>";
    private const string StringFence = "<|\"|>";
    private const string CallPrefix = "call:";

    /// <summary>True when the text carries the native marker, parsed or not.</summary>
    public static bool Contains(string text) => text.Contains(OpenMarker, StringComparison.Ordinal);

    /// <summary>The first native call in <paramref name="text"/> as <c>{"tool":…,"args":{…}}</c>; false when there is none or it does not parse.</summary>
    public static bool TryConvert(string text, out string envelopeJson) =>
        TryConvertStrict(text, out envelopeJson) || TryConvertMixedQuotes(text, out envelopeJson);

    private static bool TryConvertStrict(string text, out string envelopeJson)
    {
        envelopeJson = "";
        var at = text.IndexOf(OpenMarker, StringComparison.Ordinal);
        if (at < 0) return false;

        var i = at + OpenMarker.Length;
        SkipSpace(text, ref i);
        if (string.CompareOrdinal(text, i, CallPrefix, 0, CallPrefix.Length) == 0) i += CallPrefix.Length;
        SkipSpace(text, ref i);

        var nameStart = i;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '-' or '.')) i++;
        var name = text[nameStart..i];
        if (name.Length == 0) return false;
        SkipSpace(text, ref i);

        Dictionary<string, object?> args = [];
        if (i < text.Length && text[i] == '{')
        {
            if (ReadObject(text, ref i) is not { } obj) return false;
            // The call must END where its arguments close: only space and the close marker may follow. Measured
            // (2026-12-20, PDSA cycle 9): `content:import { Game } from './game.js'; …` — an unfenced value — closed
            // the arguments at the `}` inside the code; the rest was dropped, and main.js (1,288 bytes) was rewritten
            // as the 13 bytes "import { Game". Four files of a working game were cut the same way. A call that does
            // not end there is not read at all: the model is asked for the JSON envelope instead.
            // What follows the close marker is another call, not this one's rest. Measured (2026-12-26, cycle 9 again):
            // a whole write_file with a run_command behind it was refused, because the marker was skipped as space.
            var after = i;
            while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
            if (after < text.Length && !At(text, after, CloseMarker)) return false;
            // {args:{…}} and {…} both occur; the first is the envelope's own shape.
            if (obj.TryGetValue("args", out var inner) && inner is Dictionary<string, object?> nested)
            {
                // …and an argument written beside args (call:write_file{args:{content:…},path:…}) belongs inside it.
                foreach (var (key, value) in obj)
                    if (key != "args" && value is not Dictionary<string, object?>) nested.TryAdd(key, value);
                args = nested;
            }
            else args = obj;
        }

        // A file write whose arguments include a name the tool does not take was split, not written that way: an
        // unfenced value cut at a comma and its rest read as more arguments. Measured (2026-12-20, PDSA cycle 9):
        // `content=<meta … content="width=device-width, initial-scale=1.0">…` became an argument "initial-scale", and
        // index.html was rewritten as its first 120 bytes. A partial file is worse than no write.
        if (ToolCatalog.IsFileWrite(name) && ToolCatalog.Find(name) is { } spec
            && args.Keys.Any(k => !spec.Args.Contains(k, StringComparer.OrdinalIgnoreCase)))
            return false;

        envelopeJson = Envelope(name, args);
        return true;
    }

    private static string Envelope(string name, Dictionary<string, object?> args)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("tool", name);
            writer.WritePropertyName("args");
            WriteValue(writer, args);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // ------------------------------------------------------------- mixed quotes

    private static readonly string[] QuoteMarks = [StringFence, "`", "\"", "'"];

    private static bool At(string s, int i, string mark) => string.CompareOrdinal(s, i, mark, 0, mark.Length) == 0;

    private static string? MarkAt(string s, int i) => Array.Find(QuoteMarks, m => At(s, i, m));

    /// <summary>
    /// A complete call whose quotes do not match. Measured (2026-12-26, PDSA cycle 9 again): writing JavaScript, gemma
    /// opened a value with <c>&lt;|"|&gt;</c> and closed it with a backtick, or used backticks for both, or left the
    /// quotes inside a <c>"</c> string bare. Twenty-odd whole calls were refused, each one sent again as JSON at
    /// 60–110 s, about half an hour of a 104-minute turn.
    ///
    /// A partial file is still worse than no write, so a value here must start with a quote mark and end at one that is
    /// followed by the tool's next argument or by the call's own end — braces counted, close marker present — and the
    /// closing mark must not be the partner of one inside the value. When more than one reading fits, or none does, the
    /// call is refused as before.
    /// </summary>
    private static bool TryConvertMixedQuotes(string text, out string envelopeJson)
    {
        envelopeJson = "";
        var at = text.IndexOf(OpenMarker, StringComparison.Ordinal);
        if (at < 0) return false;
        var end = text.IndexOf(CloseMarker, at, StringComparison.Ordinal);
        if (end < 0) return false;
        var s = text[(at + OpenMarker.Length)..end].Trim();

        if (s.StartsWith(CallPrefix, StringComparison.Ordinal)) s = s[CallPrefix.Length..].TrimStart();
        var brace = s.IndexOf('{');
        if (brace <= 0 || ToolCatalog.Find(s[..brace].Trim()) is not { } spec) return false;

        var i = brace + 1;
        var depth = 1;
        var inner = i;
        if (ReadName(s, ref inner) == "args")
        {
            while (inner < s.Length && char.IsWhiteSpace(s[inner])) inner++;
            if (inner < s.Length && s[inner] == '{') { i = inner + 1; depth = 2; }
        }

        List<Dictionary<string, object?>> readings = [];
        // A write with an argument missing is a reading that swallowed it, not another way to read the call.
        string[] needed = !ToolCatalog.IsFileWrite(spec.Name) ? []
            : [.. spec.Args.Where(a => a is "path" or "content" or "old_text" or "new_text")];
        ReadArguments(s, i, depth, spec.Args, needed, [], readings);
        if (readings.Count != 1) return false;
        envelopeJson = Envelope(spec.Name, readings[0]);
        return true;
    }

    /// <summary>Every way the rest of the arguments can be read, up to two: one is an answer, two are a guess.</summary>
    private static void ReadArguments(string s, int i, int depth, string[] names, string[] needed,
        Dictionary<string, object?> soFar, List<Dictionary<string, object?>> readings)
    {
        if (ReadName(s, ref i) is not { } key || !names.Contains(key) || soFar.ContainsKey(key)) return;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        if (i >= s.Length) return;

        if (MarkAt(s, i) is not { } open)
        {
            // Unquoted: a number or a word, never text that could hold a separator of its own.
            var start = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '-' or '.' or '/')) i++;
            if (i > start) Continue(i, s[start..i]);
            return;
        }

        var from = i + open.Length;
        for (var j = from; j < s.Length && readings.Count < 2; j++)
        {
            if (MarkAt(s, j) is not { } close) continue;
            if (ValueBetween(key, s[from..j], open, close) is { } value) Continue(j + close.Length, value);
            j += close.Length - 1;
        }

        void Continue(int next, string value)
        {
            while (next < s.Length && char.IsWhiteSpace(s[next])) next++;
            if (next >= s.Length) return;
            var read = new Dictionary<string, object?>(soFar) { [key] = value };
            if (s[next] == ',') ReadArguments(s, next + 1, depth, names, needed, read, readings);
            else if (needed.All(read.ContainsKey) && string.Concat(s[next..].Where(c => !char.IsWhiteSpace(c))) == new string('}', depth)) readings.Add(read);
        }
    }

    /// <summary>The value two quote marks hold, or null when the second cannot be the end of what the first began.</summary>
    private static string? ValueBetween(string key, string body, string open, string close)
    {
        if (body.Contains(StringFence, StringComparison.Ordinal)) return null;
        if (key == "path" && (body.Length == 0 || body.AsSpan().IndexOfAny("\r\n`\"'") >= 0)) return null;
        // An odd mark inside is this one's partner: `{"a":"b"}` left unclosed would lose its last characters.
        if (close != StringFence && Unescaped(body, close[0]) % 2 != 0) return null;
        if (open == StringFence) return body;
        if (!body.Contains('\n')) return Unescape(body);

        // Real line breaks: text as it is, unless the marks inside were escaped for the quotes around it.
        var escaped = "\\" + open;
        if (!body.Contains(escaped, StringComparison.Ordinal)) return body;
        if (open != "`" || Unescaped(body, '`') > 0) return null;
        return body.Replace(escaped, open, StringComparison.Ordinal).Replace("\\${", "${", StringComparison.Ordinal);
    }

    private static int Unescaped(string body, char mark)
    {
        var count = 0;
        for (var k = 0; k < body.Length; k++)
        {
            if (body[k] == '\\') k++;
            else if (body[k] == mark) count++;
        }
        return count;
    }

    /// <summary>An argument's name and the <c>:</c>, <c>=</c> or <c>:=</c> behind it; null when that is not what is there.</summary>
    private static string? ReadName(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        var quoted = i < s.Length && s[i] == '"';
        if (quoted) i++;
        var start = i;
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '-')) i++;
        var name = s[start..i];
        if (quoted && (i >= s.Length || s[i++] != '"')) return null;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        if (name.Length == 0 || i >= s.Length || s[i] is not (':' or '=')) return null;
        i++;
        if (i < s.Length && s[i] == '=') i++;
        return name;
    }

    // ------------------------------------------------------------- reader

    private static Dictionary<string, object?>? ReadObject(string s, ref int i)
    {
        if (i >= s.Length || s[i] != '{') return null;
        i++;
        var obj = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        while (true)
        {
            SkipSpace(s, ref i);
            if (i >= s.Length) return null;
            if (s[i] == '}') { i++; return obj; }

            var key = ReadKey(s, ref i);
            if (key is null) return null;
            SkipSpace(s, ref i);
            // `key:value`, and the variants gemma also writes: `key=value`, `key:=value`.
            // Measured (2026-11-06): `command:="Get-Content AGENTS.md"` was read as a
            // bare word, quotes and `=` included, and PowerShell was handed
            // `="Get-Content AGENTS.md"` three times in a row.
            if (i >= s.Length || s[i] is not (':' or '=')) return null;
            i++;
            if (i < s.Length && s[i] == '=') i++;
            SkipSpace(s, ref i);

            if (!TryReadValue(s, ref i, out var value)) return null;
            obj[key] = value;

            SkipSpace(s, ref i);
            if (i < s.Length && s[i] == ',') i++;
        }
    }

    private static string? ReadKey(string s, ref int i)
    {
        if (s[i] == '"') return ReadJsonString(s, ref i);
        if (string.CompareOrdinal(s, i, StringFence, 0, StringFence.Length) == 0) return ReadFenced(s, ref i);

        var start = i;
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '-')) i++;
        return i > start ? s[start..i] : null;
    }

    private static bool TryReadValue(string s, ref int i, out object? value)
    {
        value = null;
        if (i >= s.Length) return false;

        if (string.CompareOrdinal(s, i, StringFence, 0, StringFence.Length) == 0)
            return (value = ReadFenced(s, ref i)) is not null;
        if (string.CompareOrdinal(s, i, TripleQuote, 0, TripleQuote.Length) == 0)
            return (value = ReadTripleQuoted(s, ref i)) is not null;
        if (s[i] == '"')
            return (value = ReadJsonString(s, ref i)) is not null;
        if (s[i] == '\'' && ReadSingleQuoted(s, ref i) is { } single)
        {
            value = single;
            return true;
        }
        if (s[i] == '{')
            return (value = ReadObject(s, ref i)) is not null;

        // Opened with a quote and never closed is not a bare word: read as one, `content:`const a = … would be written
        // up to the first comma or brace of the code (found 2026-12-26 by the test of a call cut off mid-file).
        if (s[i] is '`' or '\'') return false;

        // A number, true/false/null, or a bare word: up to the next separator.
        var start = i;
        while (i < s.Length && s[i] is not (',' or '}')) i++;
        var bare = s[start..i].Trim();
        value = bare == "null" ? null : bare;
        return bare.Length > 0;
    }

    /// <summary><c>&lt;|"|&gt;…&lt;|"|&gt;</c>: taken verbatim, newlines and quotes included.</summary>
    private static string? ReadFenced(string s, ref int i)
    {
        var start = i + StringFence.Length;
        var end = s.IndexOf(StringFence, start, StringComparison.Ordinal);
        if (end < 0) return null;
        i = end + StringFence.Length;
        return s[start..end];
    }

    private const string TripleQuote = "\"\"\"";

    /// <summary>
    /// A Python-style triple-quoted string, taken verbatim. Measured (2026-11-16): asked to rewrite a
    /// Python file, gemma sent <c>call:write_file{args:{content:"""import sys…""",path:"…"}}</c>; the
    /// reader took the first quote for an empty JSON string, the call was unreadable, and the turn
    /// ended reporting a file "modified and saved" that had not been written. The closing quotes are
    /// the ones followed by the next argument or the end of the object — a docstring inside the file
    /// is three quotes too.
    /// </summary>
    private static string? ReadTripleQuoted(string s, ref int i)
    {
        var start = i + TripleQuote.Length;
        for (var end = s.IndexOf(TripleQuote, start, StringComparison.Ordinal); end >= 0;
             end = s.IndexOf(TripleQuote, end + 1, StringComparison.Ordinal))
        {
            var after = end + TripleQuote.Length;
            // """" closes one character later: the content ended with a quote of its own.
            while (after < s.Length && s[after] == '"') { after++; end++; }
            var next = after;
            while (next < s.Length && char.IsWhiteSpace(s[next])) next++;
            if (next < s.Length && s[next] is not (',' or '}') &&
                string.CompareOrdinal(s, next, CloseMarker, 0, CloseMarker.Length) != 0) continue;

            i = after;
            var text = s[start..end];
            // The line break straight after the opening quotes is layout, not content.
            return text.StartsWith("\r\n", StringComparison.Ordinal) ? text[2..] : text.StartsWith('\n') ? text[1..] : text;
        }
        return null;
    }

    /// <summary>
    /// A single-quoted string. Measured (2026-12-18, PDSA cycle 6, turn A): gemma sent
    /// <c>call:write_file{args:{content: 'body {…}',path: 'projects/x/styles.css'}}</c> three times in a row and the
    /// turn ended unparsed; the call before it had been read as two bare words, quotes included, and wrote a file
    /// named <c>'projects/x/index.html'</c> whose text began and ended with a quote. The closing quote is the one
    /// followed by the next argument or the end of the object — CSS and JavaScript are full of quotes of their own.
    /// A value written on one line with <c>\n</c> escapes is decoded; one with real line breaks is taken as it is.
    /// Null (position unchanged) when no such closing quote exists.
    /// </summary>
    private static string? ReadSingleQuoted(string s, ref int i)
    {
        var start = i + 1;
        for (var end = s.IndexOf('\'', start); end >= 0; end = s.IndexOf('\'', end + 1))
        {
            if (end > start && s[end - 1] == '\\') continue;
            var next = end + 1;
            while (next < s.Length && char.IsWhiteSpace(s[next])) next++;
            if (next < s.Length && s[next] is not (',' or '}') &&
                string.CompareOrdinal(s, next, CloseMarker, 0, CloseMarker.Length) != 0) continue;
            // A comma or brace right after a quote also occurs inside code ('a', 'b'): the real end is followed by
            // the next key or by the end of the object.
            if (next < s.Length && s[next] == ',' && !NextIsKey(s, next + 1)) continue;

            var text = s[start..end];
            i = end + 1;
            return text.Contains('\n') ? text : Unescape(text);
        }
        return null;
    }

    private static bool NextIsKey(string s, int at)
    {
        while (at < s.Length && char.IsWhiteSpace(s[at])) at++;
        var start = at;
        while (at < s.Length && (char.IsLetterOrDigit(s[at]) || s[at] is '_' or '-')) at++;
        if (at == start) return false;
        while (at < s.Length && s[at] == ' ') at++;
        return at < s.Length && s[at] is ':' or '=';
    }

    private static string Unescape(string text)
    {
        if (!text.Contains('\\')) return text;
        var sb = new StringBuilder(text.Length);
        for (var k = 0; k < text.Length; k++)
        {
            if (text[k] != '\\' || k + 1 >= text.Length) { sb.Append(text[k]); continue; }
            var c = text[++k];
            sb.Append(c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '\'' => '\'', '"' => '"', '\\' => '\\', _ => c });
            if (c is not ('n' or 't' or 'r' or '\'' or '"' or '\\')) sb.Insert(sb.Length - 1, '\\');
        }
        return sb.ToString();
    }

    /// <summary>A JSON string literal starting at <paramref name="i"/>, decoded; raw control characters tolerated.</summary>
    private static string? ReadJsonString(string s, ref int i)
    {
        var start = i;
        i++;
        var escape = false;
        for (; i < s.Length; i++)
        {
            if (escape) { escape = false; continue; }
            if (s[i] == '\\') { escape = true; continue; }
            if (s[i] != '"') continue;

            var literal = ToolCall.Repair(s[start..(i + 1)]);
            i++;
            try { using var doc = JsonDocument.Parse(literal); return doc.RootElement.GetString(); }
            catch (JsonException) { return null; }
        }
        return null;
    }

    private static void SkipSpace(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        // The closing marker is not part of any value.
        if (string.CompareOrdinal(s, i, CloseMarker, 0, CloseMarker.Length) == 0) i += CloseMarker.Length;
    }

    // ------------------------------------------------------------- writer

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case Dictionary<string, object?> obj:
                writer.WriteStartObject();
                foreach (var (key, inner) in obj)
                {
                    writer.WritePropertyName(key);
                    WriteValue(writer, inner);
                }
                writer.WriteEndObject();
                break;
            default:
                writer.WriteStringValue(value.ToString());
                break;
        }
    }
}
