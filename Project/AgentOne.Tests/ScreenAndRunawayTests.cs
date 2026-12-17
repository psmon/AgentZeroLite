using System.Net;
using System.Text;
using System.Text.Json;
using AgentOne.Agent;
using AgentOne.Services;
using AgentOne.Llm;
using AgentOne.Tools;

namespace AgentOne.Tests;

/// <summary>
/// PDSA cycle 4 (2026-12-17), from what cycle 3's Tetris turn measured: a reasoning circling one sentence is cut off
/// early and retried with that sentence (it ran to the 24,000-char cap five times, 36 % of a 134-minute turn); a
/// browser test that never looks at the screen is told so and its passes are sent back once (it passed with the
/// falling piece invisible); an assertion that cannot fail is pointed out (<c>after &gt;= initial</c>); and a test that
/// passes once after failing is run again before it is reported (it passed 2 times in 6 on unchanged code).
/// </summary>
public class ScreenAndRunawayTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agent-one-c4-" + Guid.NewGuid().ToString("N")[..8]);

    public ScreenAndRunawayTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Write(string rel, string content)
    {
        var full = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    // ---- a reasoning that goes round one sentence ------------------------------------------------------------

    // Cycle 3, turn C, the cut-off at 07:51 (its last thoughts, as logged): the same doubt, a word changed per round.
    private static string MeasuredDoubtRound(int i) =>
        "Wait, I see the error in my `edit_file` attempt: `old_text`: `let game = new TetrisGame();` The file has: " +
        "`let game = new TetrisGame();`. It should match! " + (i % 2 == 0 ? "Maybe there's a- " : "Maybe the whitespace differs. ") +
        $"Let me think about line {i * 7 % 11} again.\n";

    // …and at 08:33: the decision taken, re-taken, never acted on.
    private const string MeasuredDecisionRound =
        "Wait, I should also check if the `gameLoop` in `main.js` needs to be changed. If I change it to: ```javascript " +
        "function gameLoop(timestamp) { draw(); if (game.gameOver) return; // ... tick logic } ``` Then when " +
        "`game.gameOver` is true, it will draw and then stop. Let's do this. ";

    [Fact]
    public void TheMeasuredDoubtLoopIsFound()
    {
        var text = new StringBuilder("The test fails with window.game undefined, so main.js must expose it.\n");
        for (var i = 0; i < 4; i++) text.Append(MeasuredDoubtRound(i));

        var loop = OpenAiCompatChatProvider.RepeatedSentence(text);

        Assert.NotNull(loop);
        Assert.StartsWith("Wait, I see the error in my `edit_file` attempt", loop);
    }

    [Fact]
    public void TheMeasuredDecisionLoopIsFound()
    {
        var text = new StringBuilder(string.Concat(Enumerable.Repeat(MeasuredDecisionRound, 4)));
        Assert.StartsWith("Wait, I should also check if the `gameLoop`", OpenAiCompatChatProvider.RepeatedSentence(text));
    }

    [Fact]
    public void ReasoningThatRestatesAPointOnceOrTwiceIsNotALoop()
    {
        var plan = new StringBuilder();
        for (var i = 0; i < 60; i++)
            plan.Append($"Step {i}: the piece at column {i % 10} must land on row {19 - i % 20} before the next one spawns. ");
        // A sentence said three times is emphasis, not yet a loop; short ones ("Let me check.") never count.
        for (var i = 0; i < 3; i++) plan.Append("The test must read the canvas pixels, not only window.game. ");
        for (var i = 0; i < 10; i++) plan.Append("Let me check. ");

        Assert.Null(OpenAiCompatChatProvider.RepeatedSentence(plan));
    }

    [Fact]
    public async Task AStreamCirclingOneSentenceIsCutOffLongBeforeTheCap()
    {
        var body = string.Concat(Enumerable.Range(0, 200).Select(i => Frame("reasoning_content", MeasuredDoubtRound(i))));
        using var provider = Provider(body);

        var stall = await Assert.ThrowsAsync<ChatProviderStalledException>(() =>
            provider.CompleteAsync([ChatMessage.User("fix it")], CancellationToken.None, _ => { }));

        Assert.True(stall.Degenerate);
        Assert.Contains("kept coming back to one sentence", stall.Message);
        Assert.StartsWith("Wait, I see the error in my `edit_file` attempt", stall.Loop);
        // Cut at the first check (every 2,000 chars), not at 24,000.
        var chars = int.Parse(System.Text.RegularExpressions.Regex.Match(stall.Message, @"\(([\d,]+) chars\)").Groups[1].Value.Replace(",", ""));
        Assert.InRange(chars, 2_000, 4_000);
    }

    [Fact]
    public void TheRetryHandsTheSentenceBack()
    {
        var nudge = AgentLoop.RunawayNudgeText("Let's rewrite main.js with window.game = new TetrisGame();");
        Assert.Contains("It kept coming back to: «Let's rewrite main.js", nudge);
        Assert.Contains("take it now as one tool call", nudge);
        Assert.DoesNotContain("kept coming back", AgentLoop.RunawayNudgeText(null));
    }

    [Fact]
    public async Task ARunawayAfterARunawayReplacesTheNudgeInsteadOfStackingIt()
    {
        var provider = new StallingProvider(
            new ChatProviderStalledException("looped", degenerate: true, loop: "First sentence the model kept repeating, at length."),
            new ChatProviderStalledException("looped", degenerate: true, loop: "Second sentence the model kept repeating, at length."),
            """{"tool":"final","args":{"text":"done"}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt(), maxSteps: 4) { OnStall = (_, _, _) => Task.FromResult(true) };

        var run = await loop.RunAsync("go", CancellationToken.None);

        Assert.True(run.Succeeded, run.Text);
        var last = provider.Calls[2];
        Assert.Single(last, m => m.Content.StartsWith("[check] Your last reply was all reasoning", StringComparison.Ordinal));
        Assert.Contains("Second sentence", last[^1].Content);
    }

    // ---- a browser test that never looks at the screen --------------------------------------------------------

    // Cycle 3, turn C's tests/tetris.e2e.mjs, abridged: every check reads window.game; the score's text is read, the
    // canvas never is, and the one screenshot is a failure artifact.
    private const string MeasuredE2e = """
        import pkg from 'playwright';
        const { chromium } = pkg;
        import assert from 'node:assert';
        const browser = await chromium.launch({ headless: true });
        const page = await browser.newPage();
        try {
            await page.goto('http://localhost:3001/', { waitUntil: 'networkidle' });
            const scoreText = await page.$eval('#score', el => el.textContent);
            assert.strictEqual(Number(scoreText), 0, 'Expected score 0');
            const initialX = await page.evaluate(() => window.game.currentPiece.x);
            await page.keyboard.press('ArrowLeft');
            const leftX = await page.evaluate(() => window.game.currentPiece.x);
            assert.notStrictEqual(leftX, initialX, 'Movement should change X');
            const initialY = await page.evaluate(() => window.game.currentPiece.y);
            await page.keyboard.press('ArrowDown');
            const afterSoftDropY = await page.evaluate(() => window.game.currentPiece.y);
            assert.ok(afterSoftDropY >= initialY, 'Soft drop failed to move down');
            console.log('  PASS: Soft Drop');
        } catch (err) {
            console.error(`TEST FAILED: ${err.message}`);
            await page.screenshot({ path: 'artifacts/failure.png' });
            process.exitCode = 1;
        } finally {
            await browser.close();
        }
        """;

    [Fact]
    public void TheMeasuredTestIsBlindToTheCanvas()
    {
        Write("projects/tetris/index.html", "<html><body><canvas id=\"board\" width=\"300\" height=\"600\"></canvas><div id=\"score\">0</div></body></html>");
        Write("projects/tetris/src/main.js", "const ctx = document.getElementById('board').getContext('2d');\n");
        var script = Write("projects/tetris/tests/tetris.e2e.mjs", MeasuredE2e);

        var note = TestReport.ScreenBlindNote(script, _root);

        Assert.NotNull(note);
        Assert.StartsWith("[check] projects/tetris/tests/tetris.e2e.mjs drives the page in a browser", note);
        Assert.Contains("draws on a <canvas> (projects/tetris/)", note);
    }

    [Fact]
    public void ATestThatReadsTheCanvasOrADomPageThatItReadsIsNotBlind()
    {
        Write("game/index.html", "<canvas></canvas><script src=\"game.js\"></script>");
        Write("game/game.js", "const ctx = canvas.getContext(\"2d\");");
        var pixels = Write("game/tests/e2e.mjs", MeasuredE2e.Replace("assert.ok(afterSoftDropY >= initialY",
            "const px = await page.evaluate(() => document.querySelector('canvas').getContext('2d').getImageData(0, 0, 300, 600).data);\n assert.ok(afterSoftDropY > initialY"));
        Assert.Null(TestReport.ScreenBlindNote(pixels, _root));

        // A page with no canvas whose text the test reads is looked at.
        Write("chat/index.html", "<div id=\"log\"></div>");
        var dom = Write("chat/tests/e2e.mjs", "import { chromium } from 'playwright';\nawait page.goto(url);\nconst t = await page.$eval('#log', e => e.textContent);\n");
        Assert.Null(TestReport.ScreenBlindNote(dom, _root));
    }

    [Fact]
    public void ADomTestThatReadsOnlyTheProgramsValuesIsBlind()
    {
        Write("todo/index.html", "<ul id=\"items\"></ul>");
        var script = Write("todo/tests/e2e.mjs",
            "import { chromium } from 'playwright';\nawait page.goto(url);\nawait page.click('#add');\n" +
            "const n = await page.evaluate(() => window.app.items.length);\nif (n !== 1) throw new Error('not added');\n");

        var note = TestReport.ScreenBlindNote(script, _root);

        Assert.NotNull(note);
        Assert.Contains("checks only values the page's code keeps (window.…)", note);
        // window.getComputedStyle is the DOM, not the program's state.
        File.WriteAllText(script, "import { chromium } from 'playwright';\nawait page.goto(url);\n" +
            "const shown = await page.evaluate(() => window.getComputedStyle(document.getElementById('items')).display);\n");
        Assert.Null(TestReport.ScreenBlindNote(script, _root));
    }

    [Fact]
    public void AScriptThatIsNotABrowserTestIsLeftAlone()
    {
        Write("index.html", "<canvas></canvas>");
        var unit = Write("tests/unit.mjs", "import assert from 'node:assert';\nassert.strictEqual(rotate([[1]]).length, 1);\n");
        Assert.Null(TestReport.ScreenBlindNote(unit, _root));
    }

    [Fact]
    public async Task PassesFromABlindTestAreSentBackOnce()
    {
        Write("index.html", "<canvas id=\"board\"></canvas>");
        Write("tests/e2e.cjs",
            "// playwright: await page.goto(url); const y = await page.evaluate(() => window.game.y);\n" +
            "if (1 !== 1) throw new Error('x');\nconsole.log('PASS: drop');\n");
        const string run = """{"tool":"run_command","args":{"command":"node tests/e2e.cjs"}}""";
        var provider = new ScriptedChatProvider(run,
            """{"tool":"final","args":{"text":"- drop: PASS"}}""",
            """{"tool":"final","args":{"text":"- drop: PASS (checked in the game's state only, not on screen)"}}""");
        var shell = new ShellToolbelt(_root, TimeSpan.FromSeconds(30)) { Gate = (_, _) => Task.FromResult(GateVerdict.Allow()) };
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.ExecFamily, shell)), maxSteps: 6) { Root = _root };

        var result = await loop.RunAsync("run the e2e test", CancellationToken.None);

        Assert.True(result.Succeeded, result.Text);
        Assert.Contains("draws on a <canvas>", provider.Calls[1].Last(m => m.Role == "user").Content);
        Assert.Single(result.Steps, s => s.Tool == "screen-blind");
        Assert.Contains("[check] Your answer reports results as passed, but they come from a test that never looked at the screen",
            provider.Calls[2].Last(m => m.Role == "user").Content);
        Assert.Contains("state only", result.Text);
    }

    // ---- assertions that cannot fail ------------------------------------------------------------------------

    [Fact]
    public void TheMeasuredSoftDropAssertionCannotFail()
    {
        var found = TestReport.Unfailable(MeasuredE2e);

        var soft = Assert.Single(found);
        Assert.Contains("afterSoftDropY >= initialY", soft.Code);
        Assert.Contains("did not change", soft.Why);
    }

    [Fact]
    public void ConstantsAreFoundAndStrictOrUnrelatedComparisonsAreNot()
    {
        const string script = """
            assert.ok(true, 'loaded');
            expect(true).toBe(true);
            assert.ok(after > before);
            assert.ok(score >= threshold);
            for (let r = 0; r <= rowsBefore; r++) {}
            expect(linesAfter).toBeGreaterThanOrEqual(linesBefore);
            if (y >= startY) console.log('moved?');
            """;
        var found = TestReport.Unfailable(script);

        Assert.Equal([1, 2, 6], found.Select(f => f.Line));
    }

    [Fact]
    public async Task ARunOfATestWithAnUnfailableAssertionIsToldSo()
    {
        Write("t.cjs", "const assert = require('node:assert');\nconst before = 1, after = 1;\nassert.ok(after >= before);\nconsole.log('PASS: moved');\n");
        var provider = new ScriptedChatProvider("""{"tool":"run_command","args":{"command":"node t.cjs"}}""",
            """{"tool":"final","args":{"text":"- moved: PASS"}}""");
        var shell = new ShellToolbelt(_root, TimeSpan.FromSeconds(30)) { Gate = (_, _) => Task.FromResult(GateVerdict.Allow()) };
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.ExecFamily, shell)), maxSteps: 4) { Root = _root };

        await loop.RunAsync("run the test", CancellationToken.None);

        var afterRun = provider.Calls[1].Last(m => m.Role == "user").Content;
        Assert.Contains("[check] t.cjs has assertions that cannot fail", afterRun);
        Assert.Contains("line 3: assert.ok(after >= before);", afterRun);
    }

    // ---- a first pass after failures ------------------------------------------------------------------------

    [Fact]
    public void AFirstPassAfterFailuresIsUnconfirmed()
    {
        Assert.NotNull(TestReport.Unconfirmed("- all: PASS", "node e2e.mjs", [false, false, true]));
        // Passed twice in a row, never failed, or not reported as a pass: nothing to confirm.
        Assert.Null(TestReport.Unconfirmed("- all: PASS", "node e2e.mjs", [false, true, true]));
        Assert.Null(TestReport.Unconfirmed("- all: PASS", "node e2e.mjs", [true]));
        Assert.Null(TestReport.Unconfirmed("- all: not verified (the test failed)", "node e2e.mjs", [false, true]));
    }

    [Fact]
    public async Task TheLoopAsksForTheRerunOnceAndTheRerunSatisfiesIt()
    {
        // Fails until the model "fixes" t.txt; then passes.
        Write("flaky.cjs", "const fs = require('fs');\n" +
                           "if (fs.readFileSync('t.txt', 'utf8') !== 'x') { console.log('FAIL: score 0'); process.exit(1); }\nconsole.log('PASS: score');\n");
        Write("t.txt", "y");
        const string run = """{"tool":"run_command","args":{"command":"node flaky.cjs"}}""";
        var provider = new ScriptedChatProvider(run,
            """{"tool":"write_file","args":{"path":"t.txt","content":"x"}}""",
            run,
            """{"tool":"final","args":{"text":"- score: PASS"}}""",
            run,
            """{"tool":"final","args":{"text":"- score: PASS (two runs in a row)"}}""");
        var shell = new ShellToolbelt(_root, TimeSpan.FromSeconds(30)) { Gate = (_, _) => Task.FromResult(GateVerdict.Allow()) };
        var files = new LocalFileToolbelt(_root);
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.ExecFamily, shell), (ToolCatalog.EditFamily, files)), maxSteps: 8) { Root = _root };

        var result = await loop.RunAsync("run the test", CancellationToken.None);

        Assert.True(result.Succeeded, result.Text);
        Assert.Single(result.Steps, s => s.Tool == "unconfirmed");
        Assert.Contains("passed on its last run, but it failed 1 time(s) before that", provider.Calls[4].Last(m => m.Role == "user").Content);
        // The rerun asked for ran — it was not turned away as a repeat — and its result reached the model.
        Assert.DoesNotContain(result.Steps, s => s.Detail == "repeated call");
        Assert.Contains("PASS: score", provider.Calls[5].Last(m => m.Role == "user").Content);
        Assert.Contains("two runs in a row", result.Text);
    }

    // ---- a write sent again whose result is already on disk (turn A of cycle 4) ----------------------------------

    [Fact]
    public void AWriteOrAnEditAlreadyOnDiskIsKnown()
    {
        Write("a.js", "const a = 1;\r\nconst b = 2;\r\n");
        ToolCall Call(string json) => ToolCall.TryParse(json, out var c, out _) ? c! : throw new InvalidOperationException(json);

        Assert.True(AgentLoop.AlreadyOnDisk(_root, Call("""{"tool":"write_file","args":{"path":"a.js","content":"const a = 1;\nconst b = 2;"}}""")));
        Assert.False(AgentLoop.AlreadyOnDisk(_root, Call("""{"tool":"write_file","args":{"path":"a.js","content":"const a = 3;"}}""")));
        Assert.True(AgentLoop.AlreadyOnDisk(_root, Call("""{"tool":"edit_file","args":{"path":"a.js","old_text":"const b = 9;","new_text":"const b = 2;"}}""")));
        Assert.False(AgentLoop.AlreadyOnDisk(_root, Call("""{"tool":"edit_file","args":{"path":"a.js","old_text":"const a = 1;","new_text":"const b = 2;"}}""")));
        Assert.False(AgentLoop.AlreadyOnDisk(_root, Call("""{"tool":"write_file","args":{"path":"missing.js","content":""}}""")));
    }

    [Fact]
    public async Task AFixSentTwiceIsANoOpAndTheFailedRunIsNamedAsTheNextStep()
    {
        Write("t.cjs", "const v = require('./v.json').ok;\nif (v !== true) { console.log('FAIL: not ok'); process.exit(1); }\nconsole.log('PASS: ok');\n");
        Write("v.json", "{\"ok\": false}");
        const string run = """{"tool":"run_command","args":{"command":"node t.cjs"}}""";
        const string fix = """{"tool":"edit_file","args":{"path":"v.json","old_text":"false","new_text":"true"}}""";
        var provider = new ScriptedChatProvider(run, fix, fix, run, """{"tool":"final","args":{"text":"- ok: PASS"}}""");
        var shell = new ShellToolbelt(_root, TimeSpan.FromSeconds(30)) { Gate = (_, _) => Task.FromResult(GateVerdict.Allow()) };
        var files = new LocalFileToolbelt(_root);
        // Not a build: one repeat nudge only — the no-op must not spend it.
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.ExecFamily, shell), (ToolCatalog.EditFamily, files)), maxSteps: 8) { Root = _root };

        var result = await loop.RunAsync("make the test pass", CancellationToken.None);

        Assert.True(result.Succeeded, result.Text);
        Assert.Contains("[note] `node t.cjs` failed before this change and has not run since", provider.Calls[2].Last(m => m.Role == "user").Content);
        Assert.Single(result.Steps, s => s.Detail == "already on disk");
        Assert.DoesNotContain(result.Steps, s => s.Detail == "repeated call");
        var noOp = provider.Calls[3].Last(m => m.Role == "user").Content;
        Assert.Contains("v.json is already on disk exactly as this call would leave it", noOp);
        Assert.Contains("`node t.cjs` failed before your change and has not run since: run it again now", noOp);
        Assert.Contains("PASS: ok", provider.Calls[4].Last(m => m.Role == "user").Content);
    }

    [Fact]
    public async Task ResendingTheSameWriteForeverStillEnds()
    {
        Write("a.txt", "x");
        const string same = """{"tool":"write_file","args":{"path":"a.txt","content":"y"}}""";
        var provider = new ScriptedChatProvider(Enumerable.Repeat(same, 12).ToArray());
        var files = new LocalFileToolbelt(_root);
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.EditFamily, files)), maxSteps: 12) { Root = _root };

        var result = await loop.RunAsync("write it", CancellationToken.None);

        Assert.Equal(StopReason.Repeat, result.Reason);
        Assert.Equal(3, result.Steps.Count(s => s.Detail == "already on disk"));
    }

    // ---- a global node package from an ES module (turn B of cycle 4) ----------------------------------------------

    [Fact]
    public void AGlobalPackageIsLoadedFromTheGlobalFolderInBothModuleKinds()
    {
        var home = Path.Combine(_root, "home");
        Write("home/AppData/Roaming/npm/node_modules/playwright/package.json", "{\"name\":\"playwright\"}");
        var workspace = Path.Combine(_root, "ws");
        Directory.CreateDirectory(workspace);
        var search = new Tools.Cli.ToolSearch([workspace], home, "");

        // Measured: ERR_MODULE_NOT_FOUND from an .mjs test's `import { chromium } from 'playwright'`.
        var note = Tools.Cli.ToolLocator.NoteForFailure(
            "Error [ERR_MODULE_NOT_FOUND]: Cannot find package 'playwright' imported from C:\\code\\zero-test\\projects\\tetris5\\tests\\tetris.e2e.mjs", search);

        Assert.NotNull(note);
        Assert.Contains("node does not resolve it by name", note);
        // A project links the global copy in (what the `npx playwright test` runner needs) — after a package.json exists.
        Assert.Contains("npm init -y", note);
        Assert.Contains("npm link playwright", note);
        Assert.True(note!.IndexOf("npm init -y", StringComparison.Ordinal) < note.IndexOf("npm link playwright", StringComparison.Ordinal));
        Assert.Empty(Tools.Cli.ToolLocator.InstallTargets("cd projects/tetris6; npm init -y; npm link playwright @playwright/test"));
        Assert.Contains("const require = createRequire(import.meta.url);", note);
        Assert.Contains("require.resolve('playwright', { paths: [execSync('npm root -g').toString().trim()] })", note);
        Assert.Contains("in CommonJS (.cjs / require):", note);
        // No machine's path goes into the script.
        Assert.DoesNotContain("require('" + home.Replace('\\', '/'), note);
    }

    [Fact]
    public void AWorkspacePackageIsLoadedByName()
    {
        Write("ws2/node_modules/playwright/package.json", "{\"name\":\"playwright\"}");
        var search = new Tools.Cli.ToolSearch([Path.Combine(_root, "ws2")], Path.Combine(_root, "nohome"), "");

        var hit = Assert.Single(Tools.Cli.ToolLocator.Find("playwright", search), h => h.Kind == "node");
        Assert.StartsWith("import / require('playwright') by name", hit.Run);
    }

    [Fact]
    public void ThePromptSaysAUiTestLooksAtTheScreen()
    {
        var prompt = SystemPrompt.Build("/workspace");
        Assert.Contains("A UI TEST LOOKS AT THE SCREEN", prompt);
        Assert.Contains("run\n  again unchanged before it is reported", prompt.Replace("\r\n", "\n"));
    }

    // ---- helpers --------------------------------------------------------------------------------------------

    private static string Frame(string field, string text) =>
        "data: {\"choices\":[{\"delta\":{\"" + field + "\":" + JsonSerializer.Serialize(text) + "}}]}\n\n";

    private static OpenAiCompatChatProvider Provider(string body)
    {
        var config = new AgentConfig();
        config.TrySet("baseUrl", "http://loop.test/v1", out _);
        return new OpenAiCompatChatProvider(config, new BodyHandler(body));
    }

    private sealed class BodyHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    /// <summary>Throws the given stalls in order, then answers with the replies; records every call's messages.</summary>
    private sealed class StallingProvider(params object[] script) : IChatProvider
    {
        private int _next;
        public List<List<ChatMessage>> Calls { get; } = [];
        public string Name => "stalling";

        public Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct, Action<string>? onDelta = null)
        {
            Calls.Add([.. messages]);
            return script[_next++] switch
            {
                Exception ex => Task.FromException<string>(ex),
                string reply => Task.FromResult(reply),
                _ => throw new InvalidOperationException(),
            };
        }
    }
}
