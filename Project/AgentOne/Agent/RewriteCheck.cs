namespace AgentOne.Agent;

/// <summary>
/// A <c>write_file</c> to a file that exists, whose new content keeps most of the old lines, is a change to
/// PART of the file sent the expensive way. It is held once, and the held result carries the exact
/// <c>edit_file</c> call that makes the same change — the differing block between the common head and tail —
/// so the next step is one short call instead of the whole file again.
///
/// Measured (2026-12-17, PDSA cycle 3, "make a Tetris and e2e-test it"): with edit_file in the catalog and the
/// prompt saying "use edit_file for a file that exists", the everyday model rewrote its 4,100-character test file
/// six times in a row, each rewrite differing in its first one or two lines (the import of playwright); the turn
/// made 17 write_file calls and no edit_file.
/// </summary>
public static class RewriteCheck
{
    /// <summary>Files shorter than this are cheap to rewrite whole; they are left alone.</summary>
    public const int MinLines = 12;

    /// <summary>The share of the old lines that must survive unchanged (common head + tail) for "a part".</summary>
    public const double KeptShare = 0.6;

    /// <summary>A differing block longer than this is named by line numbers, not spelled out as a call.</summary>
    public const int MaxHunkLines = 40;

    /// <summary>
    /// The held result's text when <paramref name="content"/> would rewrite <paramref name="path"/> (relative to
    /// <paramref name="root"/>) keeping most of it; null when it is a new file, a small one, or a real rewrite.
    /// </summary>
    public static string? Check(string root, string path, string content)
    {
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, path));
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
            if (new FileInfo(full).Length > 512 * 1024) return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        string oldText;
        try { oldText = File.ReadAllText(full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        var oldLines = Lines(oldText);
        var newLines = Lines(content);
        if (oldLines.Count < MinLines) return null;

        var head = 0;
        while (head < oldLines.Count && head < newLines.Count && Same(oldLines[head], newLines[head])) head++;
        var tail = 0;
        while (tail < oldLines.Count - head && tail < newLines.Count - head
               && Same(oldLines[oldLines.Count - 1 - tail], newLines[newLines.Count - 1 - tail])) tail++;

        if (head == oldLines.Count && head == newLines.Count)
            return $"not written: {path} already holds exactly this content — nothing to write. Carry on with the next step.";

        var kept = head + tail;
        if (kept < KeptShare * oldLines.Count) return null;   // most of it changes: a rewrite is the right tool

        var from = head;                          // first differing line (0-based) in both
        var oldTo = oldLines.Count - tail;        // exclusive
        var newTo = newLines.Count - tail;

        // A pure insertion or deletion has an empty side: anchor it on a neighbouring unchanged line.
        if (from == oldTo || from == newTo)
        {
            if (from > 0) from--;
            else { oldTo = Math.Min(oldLines.Count, oldTo + 1); newTo = Math.Min(newLines.Count, newTo + 1); }
        }

        // old_text must occur once in the file: widen it upwards by unchanged lines until it does.
        while (from > 0 && Occurrences(oldText.Replace("\r\n", "\n"), string.Join('\n', oldLines.Skip(from).Take(oldTo - from))) > 1)
            from--;

        var intro = $"not written: {path} already exists and {kept} of its {oldLines.Count} lines would stay exactly the same. " +
                    "That is a change to PART of the file — make it with edit_file, not by rewriting the whole file";
        var insist = "(If you really mean to replace the whole file, send the same write_file again and it will be written.)";

        if (oldTo - from > MaxHunkLines || newTo - from > MaxHunkLines)
            return $"{intro}: lines {from + 1}–{oldTo} differ. read_file {path} with offset/limit for those lines and send " +
                   $"one edit_file per block that changes. {insist}";

        var edit = new ToolCall
        {
            Tool = "edit_file",
            Args = new(StringComparer.OrdinalIgnoreCase)
            {
                ["path"] = path,
                ["old_text"] = string.Join('\n', oldLines.Skip(from).Take(oldTo - from)),
                ["new_text"] = string.Join('\n', newLines.Skip(from).Take(newTo - from)),
            },
        };
        return $"{intro}. This is that change (lines {from + 1}–{oldTo}) — send it as your next call:\n{edit.ToJson()}\n{insist}";
    }

    private static List<string> Lines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);   // a final newline is not a line
        return lines;
    }

    private static bool Same(string a, string b) => a.TrimEnd() == b.TrimEnd();

    private static int Occurrences(string haystack, string needle)
    {
        if (needle.Length == 0) return 0;
        var n = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = haystack.IndexOf(needle, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }
}
