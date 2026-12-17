using System.Text.RegularExpressions;

namespace AgentOne.Agent;

/// <summary>
/// An answer that reports more passed checks than the last test run printed. The answer is held against what the
/// run actually said — its PASS lines (or an "N passed" summary) — and sent back once with those lines.
///
/// Measured (2026-12-17, PDSA cycle 3, "make a Tetris and e2e-test it"): the run printed four "PASS" lines and two
/// "INFO" lines (one of them "Score after hard drop: 0" — the line-clear scenario had checked nothing), and the
/// answer listed all six scenarios as PASS. Three of the test's six scenarios could not fail at all: with rotation,
/// line clearing or the game-over screen removed from the game, the test still exited 0.
/// </summary>
public static partial class TestReport
{
    /// <summary>Whether a command's output looks like a test run's (it prints pass/fail/info markers).</summary>
    public static bool LooksLikeTestOutput(string output) =>
        PassLine().IsMatch(output) || FailWord().IsMatch(output) || NotAPass().IsMatch(output) || PassedCount().IsMatch(output);

    /// <summary>
    /// The [check] text when <paramref name="answer"/> claims more passes than <paramref name="output"/> (the last
    /// test run, from <paramref name="command"/>) printed; null when the answer stays within what was printed.
    /// Output lines carrying one of <paramref name="unchecked"/> (a script's unconditional PASS prints) are not passes.
    /// </summary>
    public static string? Overstated(string answer, string command, string output, IReadOnlyCollection<string>? @unchecked = null)
    {
        var outLines = output.Replace("\r\n", "\n").Split('\n');
        bool Fake(string line) => @unchecked is { Count: > 0 } && @unchecked.Any(u => line.Contains(u, StringComparison.Ordinal));
        var passLines = outLines.Where(l => PassLine().IsMatch(l) && !FailWord().IsMatch(l) && !Fake(l)).ToList();
        var summary = PassedCount().Matches(output).Select(m => int.TryParse(m.Groups[1].Value, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        var passes = Math.Max(passLines.Count, summary);
        var notPasses = outLines.Where(l => NotAPass().IsMatch(l) || FailWord().IsMatch(l) || (PassLine().IsMatch(l) && Fake(l))).ToList();

        var claims = answer.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Count(l => ListItem().IsMatch(l) && ClaimWord().IsMatch(l) && !NegatedClaim().IsMatch(l));
        // One extra claim is forgiven when the run printed nothing but passes: an answer often adds a summary
        // line ("- all tests pass") beside one line per scenario.
        if (claims <= passes || (notPasses.Count == 0 && claims == passes + 1)) return null;

        var shown = outLines.Where(l => PassLine().IsMatch(l) || NotAPass().IsMatch(l) || FailWord().IsMatch(l))
            .Select(l => "  " + l.Trim()).Take(14);
        var others = notPasses.Count > 0 ? $" and {notPasses.Count} line(s) that are not a pass (INFO / SKIP / FAIL, or a PASS printed without a check)" : "";
        return $"[check] Your answer reports {claims} result(s) as passed, but the last test run (`{Trim(command)}`) printed " +
               $"only {passes} pass line(s){others}. What the run printed:\n{string.Join('\n', shown)}\n" +
               "An INFO line or a printed value asserts nothing — that scenario was not tested, whatever it shows. Either " +
               "make each such scenario ASSERT (throw / exit 1 when the behaviour is missing), run the test again and report " +
               "what it prints, or report those scenarios as not verified. Never call a scenario passed that the run did not " +
               "print as passed.";
    }

    /// <summary>
    /// The script a command runs directly (<c>node tests/e2e.cjs</c>, <c>python test_x.py</c>), resolved under
    /// <paramref name="root"/>; null for anything else or a file that is not there.
    /// </summary>
    public static string? ScriptRun(string command, string root)
    {
        var m = DirectScript().Match(command);
        if (!m.Success) return null;
        try
        {
            var path = Path.GetFullPath(Path.Combine(root, m.Groups["file"].Value.Trim('"', '\'')));
            return File.Exists(path) && new FileInfo(path).Length < 1_000_000 ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The PASS messages a test script prints with nothing deciding them: a print of "PASS" (✓, ✔) whose own line has
    /// no condition and whose previous statement is neither a condition nor an assertion. Returned as the printed
    /// text (the string literal), so the run's output lines can be recognised. Measured (2026-12-17, PDSA cycle 3):
    /// <c>await page.keyboard.press('ArrowUp'); console.log('PASS: Rotation key pressed');</c> — four scenarios
    /// "passed" by pressing a key, and the run said PASS for each.
    /// </summary>
    public static IReadOnlyList<(int Line, string Text)> UncheckedPasses(string script)
    {
        var lines = script.Replace("\r\n", "\n").Split('\n');
        var found = new List<(int, string)>();
        for (var i = 0; i < lines.Length; i++)
        {
            var print = PassPrint().Match(lines[i]);
            if (!print.Success || Decides().IsMatch(lines[i][..print.Index])) continue;

            var j = i - 1;
            while (j >= 0 && (lines[j].Trim().Length == 0 || lines[j].TrimStart().StartsWith("//", StringComparison.Ordinal)
                              || lines[j].TrimStart().StartsWith('#'))) j--;
            if (j >= 0 && Decides().IsMatch(lines[j])) continue;

            found.Add((i + 1, print.Groups["text"].Value.Trim()));
        }
        return found;
    }

    /// <summary>The note that goes with a test run whose script passes scenarios without checking them.</summary>
    public static string? UncheckedNote(string scriptPath, string root, IReadOnlyList<(int Line, string Text)> found)
    {
        if (found.Count == 0) return null;
        var rel = Path.GetRelativePath(root, scriptPath).Replace('\\', '/');
        var list = string.Join("\n", found.Take(8).Select(f => $"  line {f.Line}: \"{f.Text}\""));
        return $"[check] {rel} prints PASS without checking anything first — these lines pass whatever the program does:\n{list}\n" +
               "They are not results. For each, read the state the scenario is about before and after the action (the DOM, a " +
               "value the page exposes, the canvas) and throw when it is not what it should be; print PASS only after that " +
               "check. Then run the test again. Until then, report those scenarios as not verified.";
    }

    // node|python|deno|bun|ruby|php <file> — the same shape CommandLifetime reads for a directly-run script.
    [GeneratedRegex(@"^\s*(?:python3?|py|node|deno\s+run|bun|ruby|php)\s+(?<file>""[^""]+""|'[^']+'|\S+\.(?:py|js|mjs|cjs|ts|rb|php))(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex DirectScript();

    // console.log('PASS: …') / print("✓ …") / Write-Host "PASS …" / echo "PASS …" with the literal it prints.
    [GeneratedRegex(@"(?:console\.(?:log|info)|print|println|Write-(?:Host|Output)|echo|puts)\s*\(?\s*[`'""f]*(?<text>[^`'""\n]*(?:\bPASS(?:ED)?\b|✓|✔|✅)[^`'""\n]*)")]
    private static partial Regex PassPrint();

    // A line that decides something: a condition, an assertion, a throw, a ternary, a logical guard.
    [GeneratedRegex(@"\b(?:if|else|elif|when|switch|case|throw|assert\w*|expect|should|ok|strictEqual|deepEqual|equal)\b|\?\s*[^:]+:|&&|\|\|")]
    private static partial Regex Decides();

    private static string Trim(string command) => command.Length <= 120 ? command : command[..117] + "...";

    [GeneratedRegex(@"\bPASS(?:ED)?\b|✓|✔|✅", RegexOptions.IgnoreCase)]
    private static partial Regex PassLine();

    [GeneratedRegex(@"\bFAIL(?:ED|URE|S)?\b|✗|✘|❌", RegexOptions.IgnoreCase)]
    private static partial Regex FailWord();

    [GeneratedRegex(@"\b(?:INFO|SKIP(?:PED)?|TODO|PENDING|WARN(?:ING)?)\b")]
    private static partial Regex NotAPass();

    [GeneratedRegex(@"(\d+)\s+(?:tests?\s+)?(?:passed|passing)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PassedCount();

    // A reported result is a list item or a table row: "- Scenario 1: PASS", "1. 로드 — 통과", "| rotate | ✅ |".
    [GeneratedRegex(@"^(?:[-*•+]|\d+[.)]|\|)\s*")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"\bPASS(?:ED)?\b|✓|✔|✅|통과", RegexOptions.IgnoreCase)]
    private static partial Regex ClaimWord();

    [GeneratedRegex(@"\bFAIL|✗|❌|실패|미통과|통과하지|통과 ?못|not (?:yet )?(?:pass|verified)|미검증", RegexOptions.IgnoreCase)]
    private static partial Regex NegatedClaim();
}
