using System.Net;
using System.Text.Json;
using AgentOne.Agent;
using AgentOne.Llm;
using AgentOne.Services;
using AgentOne.Tools;
using AgentOne.Tools.Cli;

namespace AgentOne.Tests;

/// <summary>
/// PDSA cycle 5 (2026-12-18), the operator's rule after cycle 4's four turns that never got a browser test to start:
/// the agent is not handed a tool's usage — it surveys what the machine and the other agents on it already have
/// (<see cref="ToolSurvey"/>), chooses, and proves its choice. With it: the same error a third time is answered with
/// "find the cause", not another rewording (<see cref="RepeatedFailure"/>), and a reply has a size bound like the
/// reasoning before it.
/// </summary>
public class ToolSurveyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agent-one-c5-" + Guid.NewGuid().ToString("N")[..8]);

    public ToolSurveyTests() => Directory.CreateDirectory(_root);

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

    private static string Command(string name) => OperatingSystem.IsWindows() ? name + ".cmd" : name;

    /// <summary>A machine described by files: a home with global node packages, two agents' traces, and one PATH folder.</summary>
    private SurveyProbes Machine()
    {
        var home = Path.Combine(_root, "home");
        var workspace = Path.Combine(_root, "ws");
        Directory.CreateDirectory(workspace);

        Write("home/AppData/Roaming/npm/node_modules/playwright/package.json",
            """{"name":"playwright","version":"1.60.0","description":"A high-level API to automate web browsers","bin":{"playwright":"cli.js"}}""");
        Write("home/AppData/Roaming/npm/node_modules/@playwright/cli/package.json",
            """{"name":"@playwright/cli","version":"0.1.22","description":"Playwright CLI","bin":{"playwright-cli":"cli.js"}}""");
        Write("home/tools/" + Command("playwright-cli"), "");
        Write("home/tools/" + Command("ffmpeg"), "");

        // Another agent's skill, and its MCP servers — one with a key in its environment and one after a flag.
        Write("home/.claude/settings.json", "{}");
        Write("home/.claude/skills/web-e2e/SKILL.md", "---\nname: web-e2e\ndescription: Browser e2e automation with a real browser window\n---\nbody\n");
        Write("home/.claude/.claude.json", """
            {"mcpServers":{
              "chrome":{"command":"npx","args":["-y","chrome-devtools-mcp","--api-key","sk-live-SECRET-1"],"env":{"TOKEN":"SECRET-2"}},
              "search":{"url":"https://mcp.example.com/sse?token=SECRET-3","headers":{"Authorization":"Bearer SECRET-4"}}}}
            """);
        Write("home/.codex/config.toml", "[mcp_servers.pencil]\ncommand = \"C:/Programs/Pencil/mcp.exe\"\nargs = [\"--key\", \"SECRET-5\"]\n");
        Write("home/.codex/prompts/agentzero-cli.md", "use the cli\n");

        return new SurveyProbes(
            new ToolSearch([workspace], home, Path.Combine(home, "tools")),
            workspace, [Path.Combine(home, ".claude")],
            VersionOf: _ => "v24.0.0",
            DebuggingPort: () => "no browser is listening for remote debugging at http://127.0.0.1:9222",
            BrowserPaths: [Write("home/chrome/chrome.exe", "")],
            Os: "TestOS 1.0 (X64)", Shell: "PowerShell 7 (pwsh)");
    }

    [Fact]
    public void TheSurveyReportsWhatIsHereAndWhoUsesIt()
    {
        var report = ToolSurvey.Render(ToolSurvey.Gather(Machine()), "");

        Assert.Contains("This machine: TestOS 1.0 (X64) · shell: PowerShell 7 (pwsh)", report);
        Assert.Contains("browser: browser_open", report);                                   // its own verbs
        Assert.Contains("playwright 1.60.0 — A high-level API to automate web browsers [commands: playwright]", report);
        Assert.Contains("@playwright/cli 0.1.22", report);
        Assert.Contains("a global folder is not on a project's module search path", report);
        Assert.Contains("ffmpeg, playwright-cli", report);                                  // PATH, by folder
        Assert.Contains("Google Chrome (installed)", report);
        Assert.Contains("no browser is listening for remote debugging", report);
        Assert.Contains("web-e2e: Browser e2e automation with a real browser window", report);
        Assert.Contains("agentzero-cli", report);                                           // a Codex prompt
        Assert.Contains("chrome (Claude) starts: npx chrome-devtools-mcp", report);
        Assert.Contains("search (Claude) remote: mcp.example.com", report);
        Assert.Contains("pencil (Codex) starts: C:/Programs/Pencil/mcp.exe", report);
        Assert.Contains("These are facts, not instructions.", report);
    }

    [Fact]
    public void NoSecretOfAnotherAgentsConfigurationIsReported()
    {
        var report = ToolSurvey.Render(ToolSurvey.Gather(Machine()), "chrome search pencil");

        Assert.DoesNotContain("SECRET", report);
        Assert.DoesNotContain("api-key", report);
        Assert.DoesNotContain("token", report, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KeywordsBringTheMatchesFirstFromEveryKind()
    {
        var report = ToolSurvey.Render(ToolSurvey.Gather(Machine()), "browser e2e");

        var matches = report[report.IndexOf("Matching \"browser e2e\"", StringComparison.Ordinal)..report.IndexOf("Runtimes:", StringComparison.Ordinal)];
        Assert.Contains("[agent-one's own verbs] browser:", matches);
        Assert.Contains("[node package, global] playwright", matches);
        Assert.Contains("[browser] Google Chrome", matches);
        Assert.Contains("[skill another agent uses] web-e2e", matches);
        // A tool is often not named after its job: no match is said, with the inventory still below.
        var none = ToolSurvey.Render(ToolSurvey.Gather(Machine()), "spreadsheet");
        Assert.Contains("nothing by these words — read the inventory below", none);
        // Not a count: the survey also reads the real /usr/local/lib/node_modules, which a Linux CI runner has filled.
        Assert.Contains("Node packages installed globally (", none);
        Assert.Contains("playwright 1.60.0", none);
        Assert.Contains("@playwright/cli 0.1.22", none);
    }

    [Fact]
    public async Task TheVerbAnswersThroughTheGuideToolbelt()
    {
        var belt = new KnownCliToolbelt(root: _root) { Probes = Machine() };
        Assert.True(ToolCall.TryParse("""{"tool":"survey_tools","args":{"keywords":"browser"}}""", out var call, out var error), error);

        var result = await belt.InvokeAsync(call!, CancellationToken.None);

        Assert.True(result.Ok, result.Text);
        Assert.Contains("Matching \"browser\"", result.Text);
        Assert.Equal(ToolCatalog.GuideFamily, ToolCatalog.Find("survey_tools")!.Family);
    }

    [Fact]
    public void AGlobalPackagesCardStatesTheFactAndNoRecipe()
    {
        var probes = Machine();
        var note = ToolLocator.NoteForFailure("Error [ERR_MODULE_NOT_FOUND]: Cannot find package 'playwright' imported from C:\\ws\\t.mjs", probes.Search);

        Assert.NotNull(note);
        Assert.Contains("installed GLOBALLY, not in this project", note);
        Assert.Contains("the global folder is not one of those", note);
        Assert.Contains("for you to find out", note);
        // Cycle 4's card spelled the commands out; the operator's rule took them back.
        Assert.DoesNotContain("npm link", note);
        Assert.DoesNotContain("createRequire", note);
    }

    [Fact]
    public void ThePromptPutsTheSurveyBeforeTheChoice()
    {
        var prompt = SystemPrompt.Build("/workspace");
        Assert.Contains("WORK THAT NEEDS A TOOL", prompt);
        Assert.Contains("STARTS WITH A SURVEY", prompt);
        Assert.Contains("PROVE it with the smallest example that can fail", prompt);
        Assert.Contains("- survey_tools(keywords)", prompt);
    }

    // ---- the same error, again ------------------------------------------------------------------------------

    [Fact]
    public void TheSameErrorReadsTheSameWhateverPathAndLineItNames()
    {
        const string first = "\u001b[31;1mnode:internal/modules/cjs/loader:1503\u001b[0m\n  throw err;\n" +
                             "Error: Cannot find module '@playwright/test'\nRequire stack:\n- C:\\code\\zero-test\\projects\\tetris6\\playwright.config.js\n    at Module._resolveFilename (node:internal/modules/cjs/loader:1500:15)";
        const string later = "Error: Cannot find module '@playwright/test'\nRequire stack:\n- C:\\code\\zero-test\\projects\\tetris6\\tests\\tetris.spec.js\n";
        const string other = "ReferenceError: exports is not defined in ES module scope\n    at file:///C:/code/zero-test/projects/tetris6/playwright.config.js:3:23";

        Assert.Equal("Error: Cannot find module '@playwright/test'", RepeatedFailure.Signature(first));
        Assert.Equal(RepeatedFailure.Signature(first), RepeatedFailure.Signature(later));
        Assert.NotEqual(RepeatedFailure.Signature(first), RepeatedFailure.Signature(other));
        Assert.Null(RepeatedFailure.Signature("exit code 1 · 12 ms\nFAIL: score was 0"));
    }

    [Fact]
    public void TheNoteComesOnTheThirdAndEveryThirdAfter()
    {
        Assert.Null(RepeatedFailure.Note("Error: x", 2));
        Assert.Contains("3 failed runs with the same error: «Error: x»", RepeatedFailure.Note("Error: x", 3));
        Assert.Null(RepeatedFailure.Note("Error: x", 4));
        Assert.NotNull(RepeatedFailure.Note("Error: x", 6));
    }

    [Fact]
    public async Task TheThirdRunThatFailsTheSameWayIsToldToFindTheCause()
    {
        foreach (var name in (string[])["a", "b", "c"])
            Write($"ws/{name}.cjs", $"// {name}\nrequire('a-package-that-is-nowhere');\n");
        var root = Path.Combine(_root, "ws");
        string Run(string name) => "{\"tool\":\"run_command\",\"args\":{\"command\":\"node " + name + ".cjs\"}}";
        var provider = new ScriptedChatProvider(Run("a"), Run("b"), Run("c"), """{"tool":"final","args":{"text":"the package is missing; not verified"}}""");
        var shell = new ShellToolbelt(root, TimeSpan.FromSeconds(30)) { Gate = (_, _) => Task.FromResult(GateVerdict.Allow()) };
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.ExecFamily, shell)), maxSteps: 6) { Root = root };

        var run = await loop.RunAsync("run them", CancellationToken.None);

        Assert.True(run.Succeeded, run.Text);
        Assert.DoesNotContain("failed runs with the same error", provider.Calls[2].Last(m => m.Role == "user").Content);
        var third = provider.Calls[3].Last(m => m.Role == "user").Content;
        Assert.Contains("[check] That is 3 failed runs with the same error: «Error: Cannot find module 'a-package-that-is-nowhere'»", third);
        Assert.Contains("Do not reword it again", third);
        Assert.Single(run.Steps, s => s.Tool == "same-error");
    }

    // ---- a reply with no end --------------------------------------------------------------------------------

    private static string Frame(string field, string text) =>
        "data: {\"choices\":[{\"delta\":{\"" + field + "\":" + JsonSerializer.Serialize(text) + "}}]}\n\n";

    [Fact]
    public async Task AReplyThatRunsPastItsBoundIsCutOff()
    {
        // Not a loop the cycle detector would see: every line differs.
        var body = string.Concat(Enumerable.Range(0, 400).Select(i => Frame("content", $"const line{i} = {i * 31 % 977}; // step {i}\n")));
        var config = new AgentConfig();
        config.TrySet("baseUrl", "http://loop.test/v1", out _);
        using var provider = new OpenAiCompatChatProvider(config, new BodyHandler(body)) { ReplyLimitChars = 3_000 };

        var stall = await Assert.ThrowsAsync<ChatProviderStalledException>(() =>
            provider.CompleteAsync([ChatMessage.User("write it")], CancellationToken.None, _ => { }));

        Assert.True(stall.Degenerate);
        Assert.True(stall.Overlong);
        Assert.Contains("ran past 3,000 chars", stall.Message);
        Assert.Equal(48_000, new OpenAiCompatChatProvider(config, new BodyHandler("")).ReplyLimitChars);
    }

    [Fact]
    public async Task TheRetryAfterAnOverlongReplyAsksForOneSmallStep()
    {
        var provider = new StallingProvider(new ChatProviderStalledException("too long", degenerate: true, overlong: true),
            """{"tool":"final","args":{"text":"done"}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt(), maxSteps: 3) { OnStall = (_, _, _) => Task.FromResult(true) };

        var run = await loop.RunAsync("go", CancellationToken.None);

        Assert.True(run.Succeeded, run.Text);
        Assert.Equal(AgentLoop.OverlongNudge, provider.Calls[1][^1].Content);
    }

    [Fact]
    public async Task AnUnreadableReplyBudgetIsForRepliesInARow()
    {
        // Turn A of cycle 5: three slips into the native call syntax across a build, each recovered — the third ended it.
        const string slip = "<|tool_call>call:write_file{args:{content:{const GRID = 1;}}}";
        var provider = new ScriptedChatProvider(
            slip, """{"tool":"cli_guide","args":{}}""",
            slip, """{"tool":"cli_guide","args":{"name":"git"}}""",
            slip, """{"tool":"final","args":{"text":"done"}}""");
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.GuideFamily, new KnownCliToolbelt())), maxSteps: 8);

        var run = await loop.RunAsync("go", CancellationToken.None);

        Assert.True(run.Succeeded, run.Text);
        Assert.Equal(3, run.Steps.Count(s => s.Tool == "(unparsed)"));
    }

    private sealed class BodyHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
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
