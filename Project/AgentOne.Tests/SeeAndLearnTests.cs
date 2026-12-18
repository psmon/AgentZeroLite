using AgentOne.Agent;
using AgentOne.Tools;
using AgentOne.Tools.Browser;
using AgentOne.Tools.Cli;

namespace AgentOne.Tests;

/// <summary>
/// PDSA cycle 6 (2026-12-18), from what cycle 5's 3D Tetris turn measured: agent-one opened its game in a real
/// window and could not see that every piece sat in a 25-pixel dot (browser_look, <see cref="ScreenFacts"/>); it ran
/// a surveyed tool from memory five times without reading how it is used here (<see cref="ToolUsage"/>); and it
/// reported "e2e test complete" after a runner that never passed (<see cref="TestReport.NeverPassed"/>).
/// </summary>
public class SeeAndLearnTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agent-one-c6-" + Guid.NewGuid().ToString("N")[..8]);

    public SeeAndLearnTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    // ---- pixels ----------------------------------------------------------------------------------------------

    private static PngImage Image(int width, int height, int background, params (PixelBox Box, int Rgb)[] drawn)
    {
        var rgba = new byte[width * height * 4];
        void Fill(PixelBox box, int rgb)
        {
            for (var y = box.Y; y < box.Bottom; y++)
                for (var x = box.X; x < box.Right; x++)
                {
                    var o = (y * width + x) * 4;
                    (rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]) = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
                }
        }
        Fill(new PixelBox(0, 0, width, height), background);
        foreach (var (box, rgb) in drawn) Fill(box, rgb);
        return new PngImage(width, height, rgba);
    }

    [Fact]
    public void APngSurvivesEncodeAndDecode()
    {
        var image = Image(40, 30, 0x102030, (new PixelBox(5, 6, 7, 8), 0xff8800));

        var back = PngImage.TryDecode(image.Encode(), out var why);

        Assert.NotNull(back);
        Assert.Equal("", why);
        Assert.Equal((40, 30), (back.Width, back.Height));
        Assert.Equal(image.Rgba, back.Rgba);
    }

    [Fact]
    public void WhatIsNotAPngIsRefusedWithAReason()
    {
        Assert.Null(PngImage.TryDecode("<html>not an image</html>"u8, out var why));
        Assert.Equal("not a PNG file", why);
    }

    // Cycle 5, turn B, as the screenshot showed it: an 800×600 canvas, everything drawn in a ~25 px spot mid-canvas.
    [Fact]
    public void TheMeasuredDotIsReportedAsASmallPartOfItsCanvas()
    {
        var canvas = new PixelBox(240, 60, 800, 600);
        var image = Image(1280, 720, 0x101018, (new PixelBox(628, 348, 25, 25), 0xff0000));

        var facts = ScreenFacts.Describe(image, null, [canvas]);

        Assert.Contains("screen: 1280×720 px", facts);
        Assert.Contains("(25×25 px)", facts);
        Assert.Contains("canvas: 800×600 px at x 240, y 60", facts);
        Assert.Contains("all inside a 25×25 px box at x 388, y 288 of the canvas — 3 % of its width, 4 % of its height", facts);
        Assert.Contains("#ff0000", facts);
        Assert.DoesNotContain("since the last look", facts);
    }

    [Fact]
    public void ABlankCanvasAndABlankPageAreSaidSo()
    {
        var blank = ScreenFacts.Describe(Image(400, 300, 0xffffff), null, [new PixelBox(50, 50, 200, 100)]);

        Assert.Contains("drawn: NOTHING", blank);
        Assert.Contains("NOTHING is drawn on it", blank);
    }

    [Fact]
    public void AMoveShowsAsWhereThePixelsChangedAndStillnessAsNothing()
    {
        var before = Image(400, 300, 0x000000, (new PixelBox(100, 100, 20, 20), 0x00ff00));
        var after = Image(400, 300, 0x000000, (new PixelBox(120, 100, 20, 20), 0x00ff00));

        var moved = ScreenFacts.Describe(after, before, []);
        var still = ScreenFacts.Describe(after, after, []);

        Assert.Contains("of the pixels changed, all inside x 100–140, y 100–120 (40×20 px)", moved);
        Assert.Contains("since the last look: NOTHING changed", still);
    }

    [Fact]
    public async Task BrowserLookMeasuresTheScreenshotAndTheCanvasOnThePage()
    {
        var driver = new FakeBrowserDriver { WorkingDirectory = _root };
        driver.Answer = (verb, _) =>
        {
            if (verb == "screenshot")
                File.WriteAllBytes(Path.Combine(_root, "look.png"), Image(640, 480, 0x202020, (new PixelBox(300, 200, 10, 10), 0x00ffff)).Encode());
            return verb == "eval"
                ? new CliRun(0, "\"{\\\"w\\\":640,\\\"h\\\":480,\\\"url\\\":\\\"http://localhost:8080/\\\",\\\"c\\\":[[20,40,600,400]]}\"", "", false)
                : new CliRun(0, "### Result\nok", "", false);
        };
        using var belt = new BrowserToolbelt(driver, "off");
        var look = new ToolCall { Tool = "browser_look" };

        var first = await belt.InvokeAsync(look, CancellationToken.None);
        var second = await belt.InvokeAsync(look, CancellationToken.None);

        Assert.True(first.Ok, first.Text);
        Assert.Contains("http://localhost:8080/", first.Text);
        Assert.Contains("canvas: 600×400 px at x 20, y 40", first.Text);
        Assert.Contains("all inside a 10×10 px box at x 280, y 160 of the canvas — 2 % of its width", first.Text);
        Assert.True(driver.Ran("screenshot --filename=look.png"));
        Assert.Contains("since the last look: NOTHING changed", second.Text);
    }

    [Fact]
    public void BrowserLookIsACatalogVerbAndALookNotAnAction()
    {
        var spec = ToolCatalog.Find("browser_look");

        Assert.NotNull(spec);
        Assert.Equal(ToolCatalog.BrowserFamily, spec.Family);
        Assert.Equal(RepeatRule.AfterChange, ToolCatalog.RepeatOf("browser_look"));
    }

    // ---- learning a tool before running it again -------------------------------------------------------------

    [Theory]
    [InlineData("npx playwright test tests/e2e.spec.js --headed", "npx playwright")]
    [InlineData("cd projects/tetris3d; npx playwright@1.50 test", "npx playwright")]
    [InlineData("python -m pytest -q", "python -m pytest")]
    [InlineData("& \"C:/tools/ffmpeg.exe\" -i a.mp4 b.gif", "ffmpeg")]
    [InlineData("playwright-cli open http://localhost:8080 --headed", "playwright-cli")]
    [InlineData("node tests/e2e.cjs", null)]
    [InlineData("npm test", null)]
    [InlineData("Get-ChildItem projects", null)]
    [InlineData("git status", null)]
    [InlineData("set NODE_PATH=C:/x && node a.js", null)]
    public void TheProgramOfACommand(string command, string? program) =>
        Assert.Equal(program, ToolUsage.Program(command));

    private static ToolCall Call(string tool, string key, string value) => new() { Tool = tool, Args = { [key] = value } };

    [Fact]
    public void AskingForHelpReadingItsFilesOrSearchingCountsAsLearning()
    {
        static HashSet<string> Words(ToolCall call) => ToolUsage.Learned(call).ToHashSet();

        Assert.True(ToolUsage.Knows("npx playwright", Words(Call("run_command", "command", "npx playwright test --help"))));
        Assert.True(ToolUsage.Knows("npx playwright", Words(Call("read_file", "path", "C:/Users/x/.claude/skills/playwright-e2e/SKILL.md"))));
        Assert.True(ToolUsage.Knows("npx playwright", Words(Call("web_search", "query", "playwright Cannot find module global install"))));
        // Running it, and reading the test it runs, teach nothing about the tool.
        Assert.False(ToolUsage.Knows("npx playwright", Words(Call("run_command", "command", "npx playwright test"))));
        Assert.False(ToolUsage.Knows("npx playwright", Words(Call("read_file", "path", "tests/e2e.spec.js"))));
    }

    [Fact]
    public void ALongTestWrittenBeforeAnyRunGetsANoteAndAShortOneOrAnAppFileDoesNot()
    {
        var body = string.Join('\n', Enumerable.Repeat("  await page.keyboard.press('ArrowLeft');", 40));

        Assert.Contains("41 lines of test", ToolUsage.UnprovenNote("projects/t/tests/e2e.spec.js", "x\n" + body));
        Assert.Null(ToolUsage.UnprovenNote("projects/t/tests/smoke.spec.js", "test('opens', async () => {});\n"));
        Assert.Null(ToolUsage.UnprovenNote("projects/t/js/game.js", body));
    }

    // Cycle 5, turn B: the same command, the same missing module, and nothing read about the runner.
    [Fact]
    public async Task ATwiceFailedToolNeverReadAboutIsSentToItsOwnHelp()
    {
        const string run = """{"tool":"run_command","args":{"command":"npx playwright test tests/e2e.spec.js --headed"}}""";
        const string rerun = """{"tool":"run_command","args":{"command":"npx playwright test tests/e2e.spec.js --headed --workers=1"}}""";
        var provider = new ScriptedChatProvider(run, rerun,
            """{"tool":"final","args":{"text":"The runner could not start; the e2e test did not run."}}""");
        var shell = new FailingShell("exit code 1\nError: Cannot find module '@playwright/test'");
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.ExecFamily, shell)), maxSteps: 6) { Root = _root };

        var result = await loop.RunAsync("run the e2e test", CancellationToken.None);

        Assert.DoesNotContain("running it from memory", provider.Calls[1].Last(m => m.Role == "user").Content);
        var back = provider.Calls[2].Last(m => m.Role == "user").Content;
        Assert.Contains("[check] `npx playwright` has now failed 2 times", back);
        Assert.Contains("its --help", back);
        Assert.Single(result.Steps, s => s.Tool == "unlearned");
        // The answer says the test did not run: nothing is sent back and nothing is appended.
        Assert.DoesNotContain(result.Steps, s => s.Tool == "never-passed");
        Assert.DoesNotContain("⚠", result.Text);
    }

    [Fact]
    public async Task AToolWhoseHelpWasReadIsNotSentBackToIt()
    {
        var provider = new ScriptedChatProvider(
            """{"tool":"run_command","args":{"command":"npx playwright test --help"}}""",
            """{"tool":"run_command","args":{"command":"npx playwright test a.spec.js"}}""",
            """{"tool":"run_command","args":{"command":"npx playwright test b.spec.js"}}""",
            """{"tool":"final","args":{"text":"The e2e test did not run."}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.ExecFamily, new FailingShell("exit code 1\nboom"))), maxSteps: 8) { Root = _root };

        var result = await loop.RunAsync("run the e2e test", CancellationToken.None);

        Assert.DoesNotContain(result.Steps, s => s.Tool == "unlearned");
    }

    // ---- a report after tests that never passed --------------------------------------------------------------

    [Theory]
    [InlineData("npx playwright test --headed", true)]
    [InlineData("node tests/e2e.cjs", true)]
    [InlineData("npm run e2e", true)]
    [InlineData("npx playwright test --help", false)]
    [InlineData("Get-Content tests/e2e.spec.js", false)]
    [InlineData("node server.js", false)]
    public void WhatCountsAsATestRun(string command, bool isTest) =>
        Assert.Equal(isTest, TestReport.IsTestCommand(command));

    [Fact]
    public void OnlyASilentAnswerAfterAllFailedRunsIsHeld()
    {
        const string cmd = "npx playwright test";

        Assert.NotNull(TestReport.NeverPassed("E2E 테스트 완료. 정상 동작합니다.", cmd, runs: 5, passed: 0));
        Assert.Null(TestReport.NeverPassed("E2E 테스트 완료.", cmd, runs: 5, passed: 1));
        Assert.Null(TestReport.NeverPassed("게임을 만들었습니다.", cmd, runs: 0, passed: 0));
        Assert.Null(TestReport.NeverPassed("자동 테스트는 실행되지 않았습니다 (모듈 없음).", cmd, runs: 5, passed: 0));
        Assert.Null(TestReport.NeverPassed("The automated test never ran successfully.", cmd, runs: 5, passed: 0));
    }

    [Fact]
    public async Task AnAnswerAfterTestsThatNeverPassedIsSentBackOnceThenMarked()
    {
        const string run = """{"tool":"run_command","args":{"command":"node tests/e2e.cjs"}}""";
        var provider = new ScriptedChatProvider(run,
            """{"tool":"final","args":{"text":"E2E 테스트 완료. 게임이 정상 동작합니다."}}""",
            """{"tool":"final","args":{"text":"E2E 테스트 완료. 게임이 정상 동작합니다!"}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.ExecFamily, new FailingShell("exit code 1\nboom"))), maxSteps: 6) { Root = _root };

        var result = await loop.RunAsync("테스트 실행해", CancellationToken.None);

        Assert.Single(result.Steps, s => s.Tool == "never-passed");
        Assert.Contains("Every test run of this turn FAILED — 1 run(s), 0 passed", provider.Calls[2].Last(m => m.Role == "user").Content);
        Assert.Contains("⚠ test runs this turn: 1, passed: 0", result.Text);
    }

    // ---- a canvas page opened and never looked at -------------------------------------------------------------

    [Fact]
    public void ACanvasPageAmongTheWritesIsNamedAndAPlainPageIsNot()
    {
        Directory.CreateDirectory(Path.Combine(_root, "app"));
        File.WriteAllText(Path.Combine(_root, "app/index.html"), "<h1>hello</h1>");
        File.WriteAllText(Path.Combine(_root, "app/render.js"), "const ctx = canvas.getContext('2d');");

        Assert.Null(TestReport.UnlookedNote(_root, ["app/index.html"]));
        Assert.Contains("app/render.js draws on a canvas", TestReport.UnlookedNote(_root, ["app/index.html", "app/render.js"]));
    }

    [Fact]
    public async Task ACanvasPageOpenedButNeverLookedAtHoldsTheAnswerOnce()
    {
        var provider = new ScriptedChatProvider(
            """{"tool":"write_file","args":{"path":"app/index.html","content":"<canvas id=\"c\"></canvas>"}}""",
            """{"tool":"browser_open","args":{"url":"http://localhost:8080/"}}""",
            """{"tool":"final","args":{"text":"The page works."}}""",
            """{"tool":"browser_look","args":{}}""",
            """{"tool":"final","args":{"text":"Looked: the canvas is blank."}}""");
        var driver = new FakeBrowserDriver { WorkingDirectory = _root };
        driver.Answer = (verb, _) =>
        {
            if (verb == "screenshot") File.WriteAllBytes(Path.Combine(_root, "look.png"), Image(64, 48, 0x000000).Encode());
            return verb == "eval"
                ? new CliRun(0, "\"{\\\"w\\\":64,\\\"h\\\":48,\\\"url\\\":\\\"http://localhost:8080/\\\",\\\"c\\\":[[0,0,64,48]]}\"", "", false)
                : new CliRun(0, "### Page\n- Page URL: http://localhost:8080/\n### Snapshot\n```yaml\n- generic [ref=e1]\n```", "", false);
        };
        using var browser = new BrowserToolbelt(driver, "off");
        var files = new LocalFileToolbelt(_root);
        var loop = new AgentLoop(provider, new CompositeToolbelt(
            (ToolCatalog.EditFamily, files), (ToolCatalog.BrowserFamily, browser)), maxSteps: 8) { Root = _root };

        var result = await loop.RunAsync("make the page and check it", CancellationToken.None);

        Assert.Single(result.Steps, s => s.Tool == "unlooked");
        Assert.Contains("never LOOKED at it: app/index.html draws on a canvas", provider.Calls[3].Last(m => m.Role == "user").Content);
        Assert.Contains("NOTHING is drawn on it", provider.Calls[4].Last(m => m.Role == "user").Content);
        Assert.Equal("Looked: the canvas is blank.", result.Text);
    }

    // ---- the same file under a slightly different name --------------------------------------------------------

    [Fact]
    public void AStylesheetUnderANearNameIsNotMissing()
    {
        File.WriteAllText(Path.Combine(_root, "styles.css"), "body{}");
        File.WriteAllText(Path.Combine(_root, "main.js"), "");

        Assert.True(WritePrecedent.HasNearName(_root, "style.css"));
        Assert.False(WritePrecedent.HasNearName(_root, "index.html"));
        Assert.False(WritePrecedent.HasNearName(_root, "game.js"));
    }

    // ---- gemma's single-quoted native call (cycle 6, turn A) --------------------------------------------------

    [Fact]
    public void ASingleQuotedNativeCallIsReadWithItsOwnQuotesKept()
    {
        const string raw = "<|tool_call>call:write_file{args:{content: 'body { font-family: 'Segoe UI', sans-serif; }\n.hidden { display: none; } ',path: 'projects/t/styles.css'}}<tool_call|>";

        Assert.True(ToolCall.TryParse(raw, out var call, out var error), error);
        Assert.Equal("write_file", call.Tool);
        Assert.Equal("projects/t/styles.css", call.Arg("path"));
        Assert.Equal("body { font-family: 'Segoe UI', sans-serif; }\n.hidden { display: none; } ", call.Arg("content"));
    }

    [Fact]
    public void ASingleQuotedValueOnOneLineHasItsEscapesDecoded()
    {
        const string raw = "<|tool_call>call:write_file{args:{content:'<!DOCTYPE html>\\n<html lang=\"en\">\\n</html>',path:'projects/t/index.html'}}<tool_call|>";

        Assert.True(ToolCall.TryParse(raw, out var call, out var error), error);
        Assert.Equal("projects/t/index.html", call.Arg("path"));
        Assert.Equal("<!DOCTYPE html>\n<html lang=\"en\">\n</html>", call.Arg("content"));
    }

    [Theory]
    [InlineData("""{"tool":"write_file","args":{"content":"x = 1"},"path":"src/a.js"}""")]
    [InlineData("""{"tool":"write_file","content":"x = 1","path":"src/a.js"}""")]
    [InlineData("<|tool_call>call:write_file{args:{content:<|\"|>x = 1<|\"|>},path:\"src/a.js\"}<tool_call|>")]
    public void AnArgumentWrittenBesideArgsIsStillThatArgument(string raw)
    {
        Assert.True(ToolCall.TryParse(raw, out var call, out var error), error);
        Assert.Equal("src/a.js", call.Arg("path"));
        Assert.Equal("x = 1", call.Arg("content"));
    }

    // ---- scenarios that check nothing, and a window reopened by every timeout (cycle 6, turn C) ----------------

    // Turn C's spec, as written: two scenarios press keys and end.
    private const string MeasuredSpec = """
        const { test, expect } = require('@playwright/test');
        test.describe('3D Tetris E2E Tests', () => {
            test.beforeEach(async ({ page }) => {
                await page.goto('http://localhost:8080');
                await expect(page.locator('#score')).toBeVisible();
            });
            test('should move piece left and right', async ({ page }) => {
                await page.keyboard.press('ArrowRight');
                // We can't easily check x/y in DOM without complex logic,
                await page.keyboard.press('ArrowLeft');
            });
            test('should rotate piece', async ({ page }) => {
                await page.keyboard.press('ArrowUp');
            });
            test('should hard drop and clear lines', async ({ page }) => {
                await page.keyboard.press(' ');
                const scoreText = await page.locator('#score').innerText();
                expect(parseInt(scoreText)).toBeGreaterThan(0);
            });
        });
        """;

    [Fact]
    public void TheMeasuredScenariosThatOnlyPressKeysAreFound()
    {
        var found = TestReport.Assertless(MeasuredSpec);

        Assert.Equal(["should move piece left and right", "should rotate piece"], found.Select(f => f.Title));
        Assert.Equal(7, found[0].Line);
    }

    [Fact]
    public void ARunOfThatSpecIsToldWhichScenariosCheckNothing()
    {
        Directory.CreateDirectory(Path.Combine(_root, "tests"));
        var spec = Path.Combine(_root, "tests", "tetris.spec.js");
        File.WriteAllText(spec, MeasuredSpec);

        Assert.Equal(spec, TestReport.SpecRun("$env:NODE_PATH=\"C:/x\"; npx playwright test tests/tetris.spec.js --headed", _root));
        var note = TestReport.AssertlessNote(spec, _root, TestReport.Assertless(MeasuredSpec));
        Assert.Contains("2 scenario(s) in tests/tetris.spec.js check NOTHING", note);
        Assert.Contains("line 12: \"should rotate piece\"", note);
        Assert.Null(TestReport.SpecRun("npx playwright test --headed", _root));
    }

    [Fact]
    public void TimeoutsInAVisibleWindowAreSaidToReopenItAndHeadlessOrOneTimeoutIsNot()
    {
        const string four = "Test timeout of 30000ms exceeded.\nx\nTest timeout of 30000ms exceeded.";

        Assert.Contains("2 timeouts in this run, in a VISIBLE browser window", TestReport.ReopenedWindowNote("npx playwright test a.spec.js --headed", four));
        Assert.Null(TestReport.ReopenedWindowNote("npx playwright test a.spec.js", four));
        Assert.Null(TestReport.ReopenedWindowNote("npx playwright test a.spec.js --headed", "Test timeout of 30000ms exceeded."));
    }

    private sealed class FailingShell(string output) : IToolbelt
    {
        public string Scope => "test";
        public Task<ToolResult> InvokeAsync(ToolCall call, CancellationToken ct) => Task.FromResult(ToolResult.Failure(output));
    }
}
