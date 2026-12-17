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

        var claims = PassClaims(answer);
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

    /// <summary>How many results <paramref name="answer"/> lists as passed (list items / table rows with PASS, ✓, 통과).</summary>
    public static int PassClaims(string answer) =>
        answer.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Count(l => ListItem().IsMatch(l) && ClaimWord().IsMatch(l) && !NegatedClaim().IsMatch(l));

    /// <summary>
    /// The [check] text for an answer that reports a test as passing when the test failed earlier in the turn and has
    /// passed only once since; null otherwise. <paramref name="outcomes"/> are that test's runs this turn, oldest first
    /// (true = exited 0). Measured (2026-12-17, PDSA cycle 3): the reported "6/6 PASS" was the first pass after a run
    /// of failures, and the same test, unchanged, passed 2 times in 6 on the unchanged game — it read the score from
    /// the page before the next frame had drawn it.
    /// </summary>
    public static string? Unconfirmed(string answer, string command, IReadOnlyList<bool> outcomes)
    {
        if (outcomes.Count < 2 || !outcomes[^1] || outcomes[^2] || PassClaims(answer) == 0) return null;
        var failed = outcomes.Count(o => !o);
        return $"[check] `{Trim(command)}` passed on its last run, but it failed {failed} time(s) before that this turn and has " +
               "passed only once since. A browser test that reads the page right after a key press, or after a fixed delay, " +
               "passes or fails by timing. Run it again exactly as it is — no changes — and report what both runs print. If " +
               "the second run fails, wait for the state you check (waitForFunction / a retrying expect) instead of a fixed " +
               "delay, and say the test was unstable.";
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

    /// <summary>
    /// The note for a browser test that never looks at the screen, or null. Measured (2026-12-17, PDSA cycle 3): every
    /// scenario of the Tetris e2e asserted — and the falling piece was invisible (drawn black on the black board) and
    /// the game-over overlay had no message, because each check read <c>window.game</c>'s state and the canvas was
    /// never read. A pixel referee caught both. Two shapes: the app draws on a canvas and the test reads no pixels; or
    /// the test reads the page code's own values and neither text nor pixels from the page.
    /// </summary>
    public static string? ScreenBlindNote(string scriptPath, string root)
    {
        string script;
        try { script = File.ReadAllText(scriptPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (!DrivesBrowser().IsMatch(script) || !OpensPage().IsMatch(script) || ReadsPixels().IsMatch(script)) return null;

        var rel = Path.GetRelativePath(root, scriptPath).Replace('\\', '/');
        if (AppDrawsOnCanvas(scriptPath, root) is { } app)
            return $"[check] {rel} drives the page in a browser, but the page draws on a <canvas> ({app}) and the test never " +
                   "reads it — no getImageData, no screenshot it compares. Whatever it asserts about the program's state, a " +
                   "piece drawn in the background colour, or not drawn at all, passes. For each scenario about what the " +
                   "player sees, read the screen: canvas pixels before and after the action (page.evaluate(() => " +
                   "document.querySelector('canvas').getContext('2d').getImageData(…).data)), and the text of the element " +
                   "that shows a message. Then run the test again. Until then, report those scenarios as checked in the " +
                   "program's state only, not on screen.";
        if (ReadsState().IsMatch(script) && !ReadsText().IsMatch(script))
            return $"[check] {rel} checks only values the page's code keeps (window.…), never what the page shows: no text " +
                   "read from the page, no pixels. A value that changes while nothing on screen does passes. For each " +
                   "scenario, read what the user would see — an element's text (textContent / toHaveText), whether it is " +
                   "visible, or pixels — then run the test again. Until then, report those scenarios as checked in the " +
                   "program's state only, not on screen.";
        return null;
    }

    /// <summary>
    /// Assertions that hold whatever the program does: <c>after &gt;= initial</c> (true when nothing moved),
    /// <c>assert.ok(true)</c>. Measured (2026-12-17, PDSA cycle 3): <c>assert.ok(afterSoftDropY &gt;= initialY)</c>
    /// "tested" soft drop and passed with soft drop removed from the game.
    /// </summary>
    public static IReadOnlyList<(int Line, string Code, string Why)> Unfailable(string script)
    {
        var lines = script.Replace("\r\n", "\n").Split('\n');
        var found = new List<(int, string, string)>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!Asserts().IsMatch(line)) continue;
            var code = line.Trim();
            if (code.Length > 140) code = code[..137] + "...";
            if (AlwaysTrue().IsMatch(line))
                found.Add((i + 1, code, "asserts a constant"));
            else if (OrEqual().Match(line) is { Success: true } m && (BeforeName().IsMatch(m.Groups["a"].Value) || BeforeName().IsMatch(m.Groups["b"].Value)))
                found.Add((i + 1, code, "also holds when the value did not change — the action may have done nothing"));
            else if (OrEqualMatcher().Match(line) is { Success: true } e && (BeforeName().IsMatch(e.Groups["a"].Value) || BeforeName().IsMatch(e.Groups["b"].Value)))
                found.Add((i + 1, code, "also holds when the value did not change — the action may have done nothing"));
        }
        return found;
    }

    /// <summary>The note that goes with a test run whose script has assertions that cannot fail.</summary>
    public static string? UnfailableNote(string scriptPath, string root, IReadOnlyList<(int Line, string Code, string Why)> found)
    {
        if (found.Count == 0) return null;
        var rel = Path.GetRelativePath(root, scriptPath).Replace('\\', '/');
        var list = string.Join("\n", found.Take(8).Select(f => $"  line {f.Line}: {f.Code}  — {f.Why}"));
        return $"[check] {rel} has assertions that cannot fail:\n{list}\n" +
               "Compare strictly (> / <, or the exact value the action must produce) so the scenario fails when the " +
               "behaviour is missing, then run the test again.";
    }

    /// <summary>
    /// The page a browser test drives draws on a canvas: the nearest folder at or above the script (up to the root)
    /// that holds an .html file, read with the scripts under it. Returns that folder, root-relative; null otherwise.
    /// </summary>
    internal static string? AppDrawsOnCanvas(string scriptPath, string root)
    {
        try
        {
            var full = Path.GetFullPath(root).TrimEnd('\\', '/');
            for (var dir = Path.GetDirectoryName(Path.GetFullPath(scriptPath)); dir is not null; dir = Path.GetDirectoryName(dir))
            {
                if (!dir.StartsWith(full, StringComparison.OrdinalIgnoreCase)) return null;
                var pages = Directory.GetFiles(dir, "*.html");
                if (pages.Length > 0)
                {
                    foreach (var file in pages.Concat(AppScripts(dir).Take(200)))
                    {
                        if (new FileInfo(file).Length > 1_000_000) continue;
                        if (DrawsOnCanvas().IsMatch(File.ReadAllText(file)))
                        {
                            var rel = Path.GetRelativePath(full, dir).Replace('\\', '/');
                            return rel == "." ? "the workspace root" : rel + "/";
                        }
                    }
                    return null;
                }
                if (string.Equals(dir.TrimEnd('\\', '/'), full, StringComparison.OrdinalIgnoreCase)) return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    [GeneratedRegex(@"\b(?:chromium|firefox|webkit|puppeteer|playwright|selenium|webdriver)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DrivesBrowser();

    [GeneratedRegex(@"\.(?:goto|navigate)\s*\(|\.get\s*\(\s*[`'""](?:https?|file):")]
    private static partial Regex OpensPage();

    // Pixels: read off a canvas, or a screenshot that something compares (assigned or passed on — a screenshot saved to
    // a path on failure is an artifact, not a check).
    [GeneratedRegex(@"getImageData|toDataURL|\.toBlob\s*\(|readPixels|toHaveScreenshot|toMatchSnapshot|toMatchImageSnapshot|pixelmatch|PNG\.sync\.read|(?:=|\()\s*(?:await\s+)?[\w.]+\.screenshot\s*\(")]
    private static partial Regex ReadsPixels();

    [GeneratedRegex(@"textContent|innerText|inner_text|text_content|toHaveText|toContainText|getByText|get_by_text|allTextContents|all_text_contents|innerHTML|inner_html")]
    private static partial Regex ReadsText();

    // The page code's own values: window.game, window.app … — not the DOM API reached through window.
    [GeneratedRegex(@"\bwindow\.(?!getComputedStyle|location|document|innerWidth|innerHeight|scroll|addEventListener|removeEventListener|setTimeout|setInterval|requestAnimationFrame|matchMedia|devicePixelRatio|navigator|alert|confirm|open|close|onerror|console)[A-Za-z_$][\w$]*")]
    private static partial Regex ReadsState();

    [GeneratedRegex(@"<canvas\b|getContext\s*\(\s*['""](?:2d|webgl2?|bitmaprenderer)['""]", RegexOptions.IgnoreCase)]
    private static partial Regex DrawsOnCanvas();

    /// <summary>The app's own scripts under <paramref name="dir"/>: not its tests, dependencies or build output.</summary>
    private static IEnumerable<string> AppScripts(string dir)
    {
        var pending = new Stack<(string Dir, int Depth)>([(dir, 0)]);
        while (pending.Count > 0)
        {
            var (current, depth) = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(current))
                if (Path.GetExtension(file).ToLowerInvariant() is ".js" or ".mjs" or ".ts")
                    yield return file;
            if (depth >= 4) continue;
            foreach (var sub in Directory.EnumerateDirectories(current))
                if (!SkippedFolders.Contains(Path.GetFileName(sub)) && !Path.GetFileName(sub).StartsWith('.'))
                    pending.Push((sub, depth + 1));
        }
    }

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "test", "tests", "e2e", "spec", "specs", "__tests__", "artifacts", "dist", "build", "coverage" };

    [GeneratedRegex(@"\b(?:assert(?:\.ok)?|expect|assertTrue|assert_true)\s*\(\s*(?:true|1|!0|!!1)\s*[,)]|\bassert\s+True\b")]
    private static partial Regex AlwaysTrue();

    [GeneratedRegex(@"(?<a>[A-Za-z_$][\w$.]*)\s*(?:>=|<=)\s*(?<b>[A-Za-z_$][\w$.]*)")]
    private static partial Regex OrEqual();

    [GeneratedRegex(@"expect\s*\(\s*(?<a>[A-Za-z_$][\w$.]*)\s*\)\s*\.\s*(?:toBeGreaterThanOrEqual|toBeLessThanOrEqual)\s*\(\s*(?<b>[A-Za-z_$][\w$.]*)")]
    private static partial Regex OrEqualMatcher();

    // A value taken before the action: initialY, beforeScore, prevX, startCount, oldLen, scoreBefore, y0, x_before …
    // Case-sensitive on purpose: "threshold" ends in "old" and is no earlier value.
    [GeneratedRegex(@"(?:^|\.)(?:[Ii]nitial|[Bb]efore|[Pp]rev(?:ious)?|[Ss]tart|[Oo]ld|[Oo]rig(?:inal)?)(?:[A-Z_\d]\w*)?$|[a-z\d](?:Before|Initial|Prev|Start|Old|Orig)(?:[A-Z_\d]\w*)?$|^[A-Za-z]+0$|_(?:before|initial|prev|start|old)$")]
    private static partial Regex BeforeName();

    // A line that asserts: an assertion call, an expectation, or a condition that throws.
    [GeneratedRegex(@"\b(?:assert\w*|expect|ok|should|throw|raise)\b")]
    private static partial Regex Asserts();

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
