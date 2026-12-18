using AgentOne.Agent;
using AgentOne.Llm;
using AgentOne.Tools;

namespace AgentOne.Tests;

/// <summary>
/// PDSA cycle 7 (2026-12-18), from what cycle 6 measured: given a verb that sees the screen, agent-one never called
/// it — its test runner passed 5/5 on values the page's code keeps while the blocks were drawn outside the board. So
/// the question is asked of the turn, not of a path: a page built and verified must have been seen
/// (<see cref="TestReport.UnseenNote"/>); a spec that judges by state is said so on a runner's run too; and after two
/// reasoning cut-offs in a row a change is not taken before an observation.
/// </summary>
public class SeenBeforeDoneTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agent-one-c7-" + Guid.NewGuid().ToString("N")[..8]);

    public SeenBeforeDoneTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private void Write(string rel, string content)
    {
        var full = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [Fact]
    public void APageAmongTheWritesIsNamedAndTestsOrAPlainScriptAreNot()
    {
        Write("game/index.html", "<div id=board></div>");
        Write("game/js/main.js", "start();");
        Write("game/tests/e2e/game.spec.js", "test('x', () => {});");
        Write("tool/cli.js", "console.log(1);");

        Assert.Contains("built a page (game/index.html", TestReport.UnseenNote(_root, ["game/index.html"], 0));
        // A script beside (below) a page is part of the page; the same script in a folder with no page is not.
        Assert.Contains("game/js/main.js", TestReport.UnseenNote(_root, ["game/js/main.js"], 0));
        Assert.Null(TestReport.UnseenNote(_root, ["tool/cli.js"], 0));
        Assert.Null(TestReport.UnseenNote(_root, ["game/tests/e2e/game.spec.js"], 0));
        Assert.StartsWith("[check] Still not looked at", TestReport.UnseenNote(_root, ["game/index.html"], 1));
    }

    // Cycle 6, turn E, in small: the page is written, the runner passes, the answer says done — nothing looked.
    [Fact]
    public async Task APageVerifiedByARunnerAloneIsSentBackTwiceThenMarked()
    {
        var provider = new ScriptedChatProvider(
            """{"tool":"write_file","args":{"path":"game/index.html","content":"<div id=\"board\"></div>"}}""",
            """{"tool":"run_command","args":{"command":"npx playwright test game/tests/game.spec.js --headed"}}""",
            """{"tool":"final","args":{"text":"All 5 tests passed. The game works."}}""",
            """{"tool":"final","args":{"text":"All 5 tests passed. The game works!"}}""",
            """{"tool":"final","args":{"text":"All 5 tests passed. Done."}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt(
            (ToolCatalog.EditFamily, new LocalFileToolbelt(_root)),
            (ToolCatalog.ExecFamily, new FixedShell(ToolResult.Success("5 passed (3.1s)")))), maxSteps: 8) { Root = _root };

        var result = await loop.RunAsync("make the game and test it", CancellationToken.None);

        Assert.Equal(2, result.Steps.Count(s => s.Tool == "unseen"));
        Assert.Contains("nothing has LOOKED at it", provider.Calls[3].Last(m => m.Role == "user").Content);
        Assert.Contains("Still not looked at", provider.Calls[4].Last(m => m.Role == "user").Content);
        Assert.Contains("⚠ the page was never looked at on screen this turn", result.Text);
    }

    [Fact]
    public async Task ATurnThatOnlyWroteAPageAndVerifiedNothingIsNotHeld()
    {
        var provider = new ScriptedChatProvider(
            """{"tool":"write_file","args":{"path":"site/index.html","content":"<h1>hi</h1>"}}""",
            """{"tool":"final","args":{"text":"Wrote site/index.html."}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.EditFamily, new LocalFileToolbelt(_root))), maxSteps: 4) { Root = _root };

        var result = await loop.RunAsync("write a page", CancellationToken.None);

        Assert.DoesNotContain(result.Steps, s => s.Tool == "unseen");
        Assert.Equal("Wrote site/index.html.", result.Text);
    }

    [Fact]
    public async Task APassingTestThatReadsPixelsCountsAsSeeing()
    {
        Write("game/tests/game.spec.js",
            "test('draws', async ({ page }) => { await page.goto('http://localhost:1/'); const shot = await page.screenshot(); expect(shot.length).toBeGreaterThan(0); });");
        var provider = new ScriptedChatProvider(
            """{"tool":"write_file","args":{"path":"game/index.html","content":"<div id=\"board\"></div>"}}""",
            """{"tool":"run_command","args":{"command":"npx playwright test game/tests/game.spec.js"}}""",
            """{"tool":"final","args":{"text":"The test compares a screenshot; it passed."}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt(
            (ToolCatalog.EditFamily, new LocalFileToolbelt(_root)),
            (ToolCatalog.ExecFamily, new FixedShell(ToolResult.Success("1 passed (1.0s)")))), maxSteps: 6) { Root = _root };

        var result = await loop.RunAsync("make the game and test it", CancellationToken.None);

        Assert.DoesNotContain(result.Steps, s => s.Tool == "unseen");
    }

    // Cycle 6's final spec: position and shape judged by window.__tetris, the score by text.
    [Fact]
    public void ASpecThatJudgesMovementByThePagesOwnValuesIsSaidSoEvenWhenItAlsoReadsText()
    {
        Write("game/index.html", "<div id=board></div>");
        Write("game/tests/game.spec.js", """
            const { test, expect } = require('@playwright/test');
            test('moves', async ({ page }) => {
                await page.goto('http://localhost:8080');
                const x0 = await page.evaluate(() => window.__tetris.getState().activePiece.x);
                await page.keyboard.press('ArrowRight');
                expect(await page.evaluate(() => window.__tetris.getState().activePiece.x)).toBeGreaterThan(x0);
                expect(parseInt(await page.locator('#score').innerText())).toBe(0);
            });
            """);

        var note = TestReport.ScreenBlindNote(Path.Combine(_root, "game/tests/game.spec.js"), _root);

        Assert.Contains("judges what happens on the page by values the page's code keeps", note);
        Assert.Contains("outside its board", note);
    }

    [Fact]
    public async Task AfterTwoCutOffsInARowAChangeIsNotTakenBeforeAnObservation()
    {
        Write("game/main.js", "let a = 1;\n");
        var provider = new StallingProvider(
            new ChatProviderStalledException("looped", degenerate: true, loop: "The first thought the model kept coming back to, at length."),
            new ChatProviderStalledException("looped", degenerate: true, loop: "The second thought the model kept coming back to, at length."),
            """{"tool":"edit_file","args":{"path":"game/main.js","old_text":"let a = 1;","new_text":"let a = 2;"}}""",
            """{"tool":"read_file","args":{"path":"game/main.js"}}""",
            """{"tool":"final","args":{"text":"read it"}}""");
        var files = new LocalFileToolbelt(_root);
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.EditFamily, files), (ToolCatalog.FilesFamily, files)), maxSteps: 6)
            { Root = _root, OnStall = (_, _, _) => Task.FromResult(true) };

        var result = await loop.RunAsync("fix it", CancellationToken.None);

        Assert.Contains("must be an OBSERVATION", provider.Calls[2][^1].Content);
        Assert.Single(result.Steps, s => s.Tool == "observe-first");
        Assert.Contains("[check] Not written. You were asked for an OBSERVATION first", provider.Calls[3][^1].Content);
        Assert.Equal("let a = 1;\n", File.ReadAllText(Path.Combine(_root, "game/main.js")));
    }

    private sealed class FixedShell(ToolResult result) : IToolbelt
    {
        public string Scope => "test";
        public Task<ToolResult> InvokeAsync(ToolCall call, CancellationToken ct) => Task.FromResult(result);
    }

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
