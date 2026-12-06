using System.Text.RegularExpressions;

namespace Agent.Common.Capture;

/// <summary>Tidying what a capture collected, before anyone reads it.</summary>
public static partial class CapturedText
{
    /// <summary>
    /// Drop object-replacement characters (U+FFFC — an emoji or image in a chat bubble) and
    /// lines that are only one or two symbols (icons UI Automation names "·" or "✓"), keep
    /// blank lines between messages, trim the trailing blanks. The WPF Scrap page's cleaner.
    /// </summary>
    public static string Clean(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return raw;
        var kept = new List<string>();
        foreach (var rawLine in raw.Replace("￼", "").Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) { kept.Add(""); continue; }
            if (OnlySymbols().IsMatch(line)) continue;
            kept.Add(line);
        }
        while (kept.Count > 0 && string.IsNullOrWhiteSpace(kept[^1])) kept.RemoveAt(kept.Count - 1);
        return string.Join(Environment.NewLine, kept);
    }

    [GeneratedRegex(@"^[\s\p{S}\p{P}\p{Co}￼]{0,2}$")]
    private static partial Regex OnlySymbols();

    /// <summary>
    /// The last <paramref name="maxChars"/> characters, cut at a line start, with a note of how
    /// much came before — what a model is handed, since a chat's newest lines are at its end.
    /// </summary>
    public static (string Text, bool Truncated) Tail(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars) return (text ?? "", false);
        var start = text.Length - maxChars;
        var nl = text.IndexOf('\n', start);
        if (nl >= 0 && nl < text.Length - 1) start = nl + 1;
        return (text[start..], true);
    }
}
