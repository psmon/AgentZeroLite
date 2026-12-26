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
    public static bool TryConvert(string text, out string envelopeJson)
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
            var after = i;
            SkipSpace(text, ref after);
            if (after < text.Length && string.CompareOrdinal(text, after, CloseMarker, 0, CloseMarker.Length) != 0) return false;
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

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("tool", name);
            writer.WritePropertyName("args");
            WriteValue(writer, args);
            writer.WriteEndObject();
        }
        envelopeJson = Encoding.UTF8.GetString(buffer.ToArray());
        return true;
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
