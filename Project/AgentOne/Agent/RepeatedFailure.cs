using System.Text.RegularExpressions;

namespace AgentOne.Agent;

/// <summary>
/// The same error, again, after another change. Measured (2026-12-18, PDSA cycle 4, turn C): `npx playwright test`
/// failed 17 runs in a row on two alternating errors ("Cannot find module '@playwright/test'", "exports / require is
/// not defined in ES module scope") while the model changed an import line and a config file's extension between
/// runs. Nothing it changed was the cause, and nothing made it stop and look for the cause.
/// </summary>
public static partial class RepeatedFailure
{
    /// <summary>How many failures with one error before the note goes out, and again every this many after.</summary>
    public const int Every = 3;

    /// <summary>
    /// What a failed command's output says went wrong, with what varies between runs removed (paths, numbers, colour
    /// codes), so the same error after a different edit reads the same. Null when the output names no error.
    /// </summary>
    public static string? Signature(string output)
    {
        foreach (var raw in Ansi().Replace(output, "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 12 || !ErrorLine().IsMatch(line) || StackFrame().IsMatch(line)) continue;
            line = Paths().Replace(line, "<path>");
            line = Numbers().Replace(line, "#");
            return line.Length <= 160 ? line : line[..160];
        }
        return null;
    }

    /// <summary>The note for the <paramref name="count"/>th failure with the same error; null except every <see cref="Every"/>th.</summary>
    public static string? Note(string signature, int count)
    {
        if (count < Every || count % Every != 0) return null;
        return $"[check] That is {count} failed runs with the same error: «{signature}». The file and the command were changed " +
               "between them and the error did not move, so what was changed is not the cause. Do not reword it again. The " +
               "cause is in the environment — what is installed, where, and how it is meant to be loaded. Find it before the " +
               "next edit: survey_tools for what this machine has, the tool's own --help or docs, web_search with the exact " +
               "error text. Then make the one change that follows from what you found — or choose a different tool that is " +
               "already here.";
    }

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex Ansi();

    // A line that names an error. Not "node:internal/…:1503" (where it was thrown) and not a bare "throw err;".
    [GeneratedRegex(@"\b\w*(?:Error|Exception)\b[:\s\[]|Cannot find |is not recognized|command not found|No module named|is not defined|ENOENT|EACCES")]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"^\s*at\s+\S|^\s*File "".*"", line \d+|^\s*throw\b")]
    private static partial Regex StackFrame();

    [GeneratedRegex(@"(?:file:///)?(?:[A-Za-z]:[\\/]|/)[^\s'"":,)]*[\\/][^\s'"":,)]*")]
    private static partial Regex Paths();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Numbers();
}
