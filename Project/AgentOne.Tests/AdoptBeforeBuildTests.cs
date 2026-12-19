using AgentOne.Agent;
using AgentOne.Llm;
using AgentOne.Tools;

namespace AgentOne.Tests;

/// <summary>
/// PDSA cycle 8 (2026-12-19), from what cycles 5-7 measured: eight 3D-game turns made zero web calls and drew 3D by
/// hand each time — the first web call on a workspace turn was refused. Now the workspace route lets research in, the
/// prompts say to adopt a well-known library, and the loop counts the research before the first write, notes a page
/// file written with none for a request that needs a library, and holds an answer whose page loads a library nothing
/// this turn read about.
/// </summary>
public class AdoptBeforeBuildTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agent-one-c8-" + Guid.NewGuid().ToString("N")[..8]);

    public AdoptBeforeBuildTests() => Directory.CreateDirectory(_root);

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
    public void TheWorkspaceRouteLetsResearchIn()
    {
        Assert.Contains(ToolCatalog.WebFamily, SmartRouter.FamiliesFor(Route.Files));
        Assert.DoesNotContain("Web tools are not available", SmartRouter.GuidanceFor(Route.Files));
        Assert.Contains("web_read", SmartRouter.GuidanceFor(Route.Files));
    }

    [Fact]
    public void ThePromptsSayAdoptAndNameNoLibrary()
    {
        var system = SystemPrompt.Build(_root);
        Assert.Contains("ADOPT BEFORE YOU BUILD", system);
        var design = ReasoningSubtask.DesignSystemPrompt("basic", "pwsh");
        Assert.Contains("ADOPT:", design);
        foreach (var name in new[] { "three.js", "Three.js", "Babylon", "PlayCanvas", "Chart.js", "Leaflet" })
        {
            Assert.DoesNotContain(name, system);
            Assert.DoesNotContain(name, design);
        }
    }

    [Theory]
    [InlineData("projects/x 폴더에 3D 테트리스를 만들어줘. 블록이 입체로 보이고", "3D rendering")]
    [InlineData("make a WebGL demo", "3D rendering")]
    [InlineData("매출 차트를 보여주는 대시보드", "charts")]
    [InlineData("물리 엔진으로 공이 튀는 게임", "physics")]
    [InlineData("테트리스 웹게임을 만들어줘", null)]
    [InlineData("fix the login bug", null)]
    public void TheAreaComesFromTheRequest(string request, string? area) =>
        Assert.Equal(area, LibraryAdoption.Area(request));

    [Fact]
    public void LoadedLibrariesAreFoundAndThePagesOwnFilesAreNot()
    {
        Write("g/index.html", """
            <script type="importmap">{ "imports": { "three": "https://cdn.jsdelivr.net/npm/three@0.170.0/build/three.module.js" } }</script>
            <script src="https://cdnjs.cloudflare.com/ajax/libs/gsap/3.12.2/gsap.min.js"></script>
            <script src="js/game.js"></script>
            <script src="./lib/howler.min.js"></script>
            <script src="./lib/mine.js"></script>
            <script type="module" src="./main.js"></script>
            """);
        Write("g/main.js", """
            import * as THREE from 'three';
            import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
            import { Board } from './board.js';
            import confetti from "https://unpkg.com/canvas-confetti@1.9.3/dist/confetti.module.mjs";
            """);
        Write("g/lib/mine.js", "export const x = 1;");

        var loaded = LibraryAdoption.Loaded(_root, ["g/index.html", "g/main.js", "g/lib/mine.js"]);

        Assert.Equal(["three", "gsap", "howler", "canvas-confetti"], loaded);
    }

    [Fact]
    public void ALibraryIsReadWhenAPageReadNamesIt()
    {
        Assert.Empty(LibraryAdoption.Unread(["three"], ["https://threejs.org/docs/#manual/en/introduction/Installation"]));
        Assert.Equal(["three"], LibraryAdoption.Unread(["three"], ["https://developer.mozilla.org/en-US/docs/Web/API/WebGL_API"]));
        Assert.Empty(LibraryAdoption.Unread(["babylonjs"], ["https://doc.babylonjs.com/setup/starterHTML"]));
    }

    // Cycles 5-7 in small: a 3D page written with no research gets the note on the write, and the research count is
    // recorded at the first write.
    [Fact]
    public async Task APageForA3DRequestWrittenWithNoResearchIsNoted()
    {
        var provider = new ScriptedChatProvider(
            """{"tool":"write_file","args":{"path":"g/index.html","content":"<canvas></canvas><script src=\"js/render3d.js\"></script>"}}""",
            """{"tool":"final","args":{"text":"Done."}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.EditFamily, new LocalFileToolbelt(_root))), maxSteps: 4)
            { Root = _root };

        var result = await loop.RunAsync("3D 테트리스를 만들어줘", CancellationToken.None);

        Assert.Contains(result.Steps, s => s.Tool == "research" && s.Detail.Contains("web_search tried 0, answered 0") && !s.Ok);
        Assert.Contains(result.Steps, s => s.Tool == "handmade");
        Assert.Contains("needs 3D rendering", provider.Calls[1].Last(m => m.Role == "user").Content);
    }

    [Fact]
    public async Task ResearchBeforeTheWriteIsCountedAndNothingIsNoted()
    {
        var provider = new ScriptedChatProvider(
            """{"tool":"web_search","args":{"query":"javascript 3d library"}}""",
            """{"tool":"web_read","args":{"url":"https://threejs.org/manual/#en/installation"}}""",
            """{"tool":"write_file","args":{"path":"g/index.html","content":"<script type=\"importmap\">{\"imports\":{\"three\":\"https://cdn.jsdelivr.net/npm/three@0.170.0/build/three.module.js\"}}</script>"}}""",
            """{"tool":"final","args":{"text":"Built on three 0.170.0 from a CDN."}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt(
            (ToolCatalog.EditFamily, new LocalFileToolbelt(_root)),
            (ToolCatalog.WebFamily, new FixedWeb())), maxSteps: 6) { Root = _root };

        var result = await loop.RunAsync("3D 테트리스를 만들어줘", CancellationToken.None);

        Assert.Contains(result.Steps, s => s.Tool == "research" && s.Detail.Contains("web_search tried 1, answered 1 · web_read tried 1, answered 1") && s.Ok);
        Assert.DoesNotContain(result.Steps, s => s.Tool is "handmade" or "unread-library");
        Assert.Equal("Built on three 0.170.0 from a CDN.", result.Text);
    }

    [Fact]
    public async Task APageLoadingALibraryNothingReadAboutIsSentBackOnce()
    {
        var provider = new ScriptedChatProvider(
            """{"tool":"write_file","args":{"path":"g/main.js","content":"import * as THREE from 'three';"}}""",
            """{"tool":"final","args":{"text":"Done."}}""",
            """{"tool":"final","args":{"text":"Done, really."}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.EditFamily, new LocalFileToolbelt(_root))), maxSteps: 6)
            { Root = _root };

        var result = await loop.RunAsync("make a game", CancellationToken.None);

        Assert.Single(result.Steps, s => s.Tool == "unread-library");
        Assert.Contains("loads three", provider.Calls[2].Last(m => m.Role == "user").Content);
        Assert.Equal("Done, really.", result.Text);
    }

    private sealed class FixedWeb : IToolbelt
    {
        public string Scope => "web";
        public Task<ToolResult> InvokeAsync(ToolCall call, CancellationToken ct) =>
            Task.FromResult(ToolResult.Success(call.Tool == "web_search"
                ? "1. three.js – JavaScript 3D Library https://threejs.org"
                : "Installation – three.js manual. Import maps let the browser resolve 'three'."));
    }
}

/// <summary>
/// Before PDSA cycle 9, from what cycle 8 measured: every search got the search service's bot check and was reported as
/// "no results parsed"; a page whose CDN module threw on load was looked at twice and the error never reached the model.
/// </summary>
public class RefusedSearchAndPageErrorTests
{
    private const string BotCheck = """
        <html><body><form id="challenge-form" action="/anomaly.js"><div class="anomaly-modal__modal">
        <div class="anomaly-modal__title">Unfortunately, bots use DuckDuckGo too.</div></div></form></body></html>
        """;

    [Fact]
    public void ABotCheckIsARefusalNotAnEmptyResult()
    {
        Assert.True(Tools.Web.WebFetcher.IsBotCheck(BotCheck));
        Assert.False(Tools.Web.WebFetcher.IsBotCheck("<html><body>the layout changed</body></html>"));
        var message = Tools.Web.WebFetcher.BotCheckMessage("three.js getting started");
        Assert.StartsWith("search REFUSED", message);
        Assert.Contains("browser_open https://duckduckgo.com/?q=three.js%20getting%20started", message);
    }

    [Fact]
    public void PageErrorsAreSaidAndACleanPageSaysNothing()
    {
        using var broken = System.Text.Json.JsonDocument.Parse("""
            {"checked":2,"failed":["https://cdn.skypack.dev/three@0.170.0 — [Package Error] \"three@v0.170.0\" could not be built."],
             "errs":["Uncaught TypeError: this.board.drawBoard is not a function"]}
            """);
        var text = Tools.Browser.BrowserToolbelt.PageErrorsText(broken.RootElement);
        Assert.Contains("[page errors]", text);
        Assert.Contains("- load: https://cdn.skypack.dev/three@0.170.0", text);
        Assert.Contains("- error: Uncaught TypeError", text);

        using var clean = System.Text.Json.JsonDocument.Parse("""{"checked":3,"failed":[],"errs":[]}""");
        Assert.Equal("", Tools.Browser.BrowserToolbelt.PageErrorsText(clean.RootElement));
    }
}
