using System.Text.Json;
using System.Text.Json.Serialization;
using AgentOne.Services;

namespace AgentOne.Agent;

/// <summary>
/// The model's move for one turn: either a tool to run, or "final" carrying the
/// answer. One envelope shape for both means the loop has exactly one thing to
/// parse, and a small model only has to learn one output format.
/// </summary>
public sealed class ToolCall
{
    public const string FinalTool = "final";

    [JsonPropertyName("tool")]
    public string Tool { get; set; } = "";

    [JsonPropertyName("args")]
    public Dictionary<string, string> Args { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsFinal => string.Equals(Tool, FinalTool, StringComparison.OrdinalIgnoreCase);

    public string Arg(string name, string fallback = "") =>
        Args.TryGetValue(name, out var v) ? v : fallback;

    public static ToolCall Final(string text) =>
        new() { Tool = FinalTool, Args = new(StringComparer.OrdinalIgnoreCase) { ["text"] = text } };

    public string ToJson() => JsonSerializer.Serialize(this, AgentOneWireJson.Default.ToolCall);

    /// <summary>Identity for the repeat guard: same tool with the same arguments.</summary>
    public string Signature()
    {
        var parts = Args.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(kv => $"{kv.Key}={kv.Value}");
        return Tool.ToLowerInvariant() + "(" + string.Join(",", parts) + ")";
    }

    /// <summary>
    /// Tolerant parse. Models fence their JSON, prepend "Sure!", or emit numbers
    /// where the schema says string — none of that is worth a failed run, so we
    /// scan for the first balanced object and coerce scalar args to text.
    /// </summary>
    public static bool TryParse(string raw, out ToolCall call, out string error)
    {
        call = new ToolCall();
        error = "";

        if (string.IsNullOrWhiteSpace(raw)) { error = "empty model reply"; return false; }

        // Gemma's native call syntax is a tool call, never an answer: convert it,
        // or fail loudly so the loop asks for the envelope instead of showing it.
        if (GemmaNativeCall.Contains(raw))
        {
            if (GemmaNativeCall.TryConvert(raw, out var converted) && TryParseJson(converted, call, out error)) return true;
            error = "the reply used the <|tool_call> syntax, which could not be read — use the JSON envelope";
            return false;
        }

        var json = ExtractFirstJsonObject(raw);
        if (json is null) { error = "no JSON object found in model reply"; return false; }

        if (TryParseJson(json, call, out error)) return true;

        // Small models write file contents with real newlines inside the JSON
        // string, and regexes with escapes JSON does not know (\.). Both are
        // one repair away from a perfectly good call — and a call that fails
        // to parse used to be taken for prose and shown as the answer.
        var repaired = Repair(json);
        if (repaired != json && TryParseJson(repaired, call, out _)) return true;

        return false;
    }

    /// <summary>True for text shaped like an envelope, whether or not it parses.</summary>
    public static bool LooksLikeEnvelope(string raw)
    {
        var text = raw.TrimStart();
        // A call in a code fence is still a call. Measured (2026-11-07): the
        // reply "```json\n{"tool":"find_files","args":{"pattern":"*그날*",path":"."}}\n```"
        // (one quote missing) was accepted as a 69-char answer and escalated.
        if (text.StartsWith("```", StringComparison.Ordinal) && text.IndexOf('\n') is var nl and > 0)
            text = text[(nl + 1)..].TrimStart();
        return GemmaNativeCall.Contains(text)
               || text.StartsWith('{') && text.Contains("\"tool\"", StringComparison.Ordinal);
    }

    /// <summary>
    /// Makes the two mistakes models make inside JSON strings legal again:
    /// raw control characters (newline, tab, CR) become escapes, and a
    /// backslash before a character JSON does not escape is doubled. Nothing
    /// outside strings is touched.
    /// </summary>
    internal static string Repair(string json)
    {
        var sb = new System.Text.StringBuilder(json.Length + 32);
        bool inString = false;

        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];

            if (!inString)
            {
                if (c == '"') inString = true;
                sb.Append(c);
                continue;
            }

            switch (c)
            {
                case '"':
                    // A quote that does not end the string is a quotation inside it. Measured
                    // (2026-11-18): lyrics notes with `"네온 서울"을 반복` in a write_file's content —
                    // "'0xEB' is invalid after a value", and the model spent 24 000 characters of
                    // reasoning blaming its em dashes. A real closing quote is followed by , } ] :
                    // or the end; anything else means the quote was meant as text.
                    if (EndsString(json, i + 1))
                    {
                        inString = false;
                        sb.Append(c);
                    }
                    else sb.Append("\\\"");
                    break;
                case '\\':
                    var next = i + 1 < json.Length ? json[i + 1] : '\0';
                    if (next is '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't' or 'u')
                    {
                        sb.Append(c).Append(next);
                        i++;
                    }
                    else
                    {
                        sb.Append("\\\\");          // \. → \\.  (a regex, a Windows path)
                    }
                    break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>Whether what follows a quote at <paramref name="from"/> is what follows the end of a JSON string.</summary>
    private static bool EndsString(string json, int from)
    {
        for (var j = from; j < json.Length; j++)
        {
            var n = json[j];
            if (n is ' ' or '\t' or '\r' or '\n') continue;
            return n is ',' or '}' or ']' or ':';
        }
        return true;
    }

    private static bool TryParseJson(string json, ToolCall call, out string error)
    {
        error = "";
        call.Tool = "";
        call.Args.Clear();

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "top-level JSON is not an object"; return false; }

            if (!root.TryGetProperty("tool", out var toolEl) || toolEl.ValueKind != JsonValueKind.String)
            {
                error = "missing string property 'tool'";
                return false;
            }

            call.Tool = toolEl.GetString() ?? "";
            if (call.Tool.Length == 0) { error = "'tool' is empty"; return false; }

            if (root.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in argsEl.EnumerateObject())
                    call.Args[prop.Name] = RestoreEscapes(prop.Name, ScalarToString(prop.Value));
            }

            // An argument written beside "args" instead of inside it ({"tool":…,"args":{"content":…},"path":…}, or no
            // "args" at all) is still that argument: dropping it turned a whole file into "write_file needs a 'path'".
            foreach (var prop in root.EnumerateObject())
                if (prop.Name is not ("tool" or "args") && prop.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Null)
                    && !call.Args.ContainsKey(prop.Name))
                    call.Args[prop.Name] = RestoreEscapes(prop.Name, ScalarToString(prop.Value));

            return true;
        }
        catch (JsonException ex)
        {
            error = "malformed JSON: " + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// A Windows path inside JSON is a trap for a small model: it writes
    /// ".\run.ps1" and the parser, correctly, turns \r into a carriage return —
    /// the command reaches PowerShell as ".<CR>un.ps1" and fails with a
    /// ParserError that the model then "fixes" in the wrong file (measured).
    /// A carriage return, backspace or form feed directly followed by a word
    /// character is never what anyone meant, in any argument, so the backslash
    /// is put back. A tab is the same in a path or a command (".\tools"), a
    /// bare newline the same in a path ("src\new") — but both are real in
    /// file content and in answer text, and a newline is real in a command
    /// that spans lines, so there they stay.
    /// </summary>
    internal static string RestoreEscapes(string argName, string value)
    {
        if (value.IndexOfAny(ControlEscapes) < 0) return value;

        var pathLike = PathLikeArgs.Contains(argName);
        var command = argName.Equals("command", StringComparison.OrdinalIgnoreCase);
        var sb = new System.Text.StringBuilder(value.Length + 4);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var nextIsWord = i + 1 < value.Length && (char.IsLetterOrDigit(value[i + 1]) || value[i + 1] == '_');
            var restore = nextIsWord && c switch
            {
                '\r' or '\b' or '\f' => true,
                '\t' => pathLike || command,
                '\n' => pathLike,
                _ => false
            };
            if (restore) sb.Append('\\').Append(c switch { '\r' => 'r', '\b' => 'b', '\f' => 'f', '\t' => 't', _ => 'n' });
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static readonly HashSet<string> PathLikeArgs = new(StringComparer.OrdinalIgnoreCase) { "path", "glob", "pattern", "cwd", "dir", "file" };

    private static readonly char[] ControlEscapes = ['\r', '\b', '\f', '\t', '\n'];

    private static string ScalarToString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => el.GetRawText()
    };

    /// <summary>Scans for the first balanced {...}, ignoring braces inside strings.</summary>
    internal static string? ExtractFirstJsonObject(string text)
    {
        int start = text.IndexOf('{');
        if (start < 0) return null;

        int depth = 0;
        bool inString = false, escaped = false;

        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];

            if (inString)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                // The same rule as Repair: a quote inside a string that is not followed by
                // what ends a string is quoted text, so braces after it are still text.
                else if (c == '"' && EndsString(text, i + 1)) inString = false;
                continue;
            }

            switch (c)
            {
                case '"': inString = true; break;
                case '{': depth++; break;
                case '}':
                    depth--;
                    if (depth == 0) return text[start..(i + 1)];
                    break;
            }
        }

        return null;
    }
}
