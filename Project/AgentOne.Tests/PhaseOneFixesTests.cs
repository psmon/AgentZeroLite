using AgentOne.Agent;
using AgentOne.Tools;

namespace AgentOne.Tests;

/// <summary>
/// Gemma 4's native tool-call syntax. Measured (2026-09-30): two write_file
/// calls came back in it, were taken for prose and shown as the answer, and
/// nothing was written. These are those replies, shortened.
/// </summary>
public class GemmaNativeCallTests
{
    private const string Measured =
        "<|tool_call>call:write_file{args:{content:<|\"|># Phase 1 Knowledge\n\n## Assumptions\n- \"quoted\" and {braces}, commas.\n<|\"|>,path:\"notes/phase-1.md\"}}<tool_call|>";

    [Fact]
    public void TheMeasuredReplyIsAWriteFileCall()
    {
        Assert.True(ToolCall.TryParse(Measured, out var call, out var error), error);

        Assert.Equal("write_file", call.Tool);
        Assert.Equal("notes/phase-1.md", call.Arg("path"));
        Assert.Equal("# Phase 1 Knowledge\n\n## Assumptions\n- \"quoted\" and {braces}, commas.\n", call.Arg("content"));
    }

    [Fact]
    public void APythonFileInTripleQuotesIsTakenWholeDocstringsAndAll()
    {
        // Measured (2026-11-16): `content:"""import sys…"""` — the first quote was read as an empty
        // string, the call was unreadable, and the turn reported a file saved that was never written.
        const string file = "import sys, os\n\"\"\"Docstring, with a \"quote\" and {braces}.\"\"\"\nprint(\"a\\n\", {'k': 1})\n";
        var reply = "<|tool_call>call:write_file{args:{content:\"\"\"" + file + "\"\"\",path:\"mv/mograph.py\"}}<tool_call|>";

        Assert.True(ToolCall.TryParse(reply, out var call, out var error), error);

        Assert.Equal("write_file", call.Tool);
        Assert.Equal("mv/mograph.py", call.Arg("path"));
        Assert.Equal(file, call.Arg("content"));
    }

    [Fact]
    public void TripleQuotesAsTheLastArgumentAndAfterALayoutLineBreak()
    {
        var reply = "<|tool_call>call:write_file{args:{path:\"a.py\",content:\"\"\"\nx = 1\n\"\"\"}}<tool_call|>";

        Assert.True(ToolCall.TryParse(reply, out var call, out var error), error);

        Assert.Equal("x = 1\n", call.Arg("content"));
    }

    [Theory]
    [InlineData("<|tool_call>call: list_files{}<tool_call|>", "list_files", "", "")]
    [InlineData("<|tool_call>call:read_file{path:\"src/a.cs\"}", "read_file", "path", "src/a.cs")]
    [InlineData("Let me look.\n<|tool_call>call:grep{args:{text:<|\"|>Foo.Bar<|\"|>}}<tool_call|>", "grep", "text", "Foo.Bar")]
    [InlineData("<|tool_call>call:final{args:{text:<|\"|>다 됐습니다<|\"|>}}<tool_call|>", "final", "text", "다 됐습니다")]
    public void TheShapesItComesInAllParse(string raw, string tool, string arg, string value)
    {
        Assert.True(ToolCall.TryParse(raw, out var call, out var error), error);
        Assert.Equal(tool, call.Tool);
        if (arg.Length > 0) Assert.Equal(value, call.Arg(arg));
    }

    // Measured (2026-12-20, PDSA cycle 9): an unfenced value holding code closed the arguments at its own `}`, and the
    // write went through with the 13 bytes before it — main.js of a working game became "import { Game".
    [Theory]
    [InlineData("<|tool_call>call:write_file{path:<|\"|>src/main.js<|\"|>,content:import { Game } from './game.js';\nnew Game();\n}<tool_call|>")]
    [InlineData("<|tool_call>call:write_file{path:\"t/a.js\",content:const { chromium } = require('playwright');}<tool_call|>")]
    [InlineData("<|tool_call>call:write_file{path:\"index.html\",content=<meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\"><title>T</title>}<tool_call|>")]
    public void ACallCutShortByABraceInsideAValueIsNotWritten(string raw)
    {
        Assert.False(ToolCall.TryParse(raw, out _, out var error));
        Assert.Contains("<|tool_call>", error);
        Assert.True(ToolCall.LooksLikeEnvelope(raw));
    }

    [Fact]
    public void ABareValueThatEndsWithTheCallStillParses()
    {
        Assert.True(ToolCall.TryParse("<|tool_call>call:read_file{path:src/a.js}<tool_call|>", out var call, out var error), error);
        Assert.Equal("src/a.js", call.Arg("path"));
    }

    // Shapes measured on 2026-12-26 (PDSA cycle 9 again): the calls were whole, only their quotes did not match.
    private const string Js = "const { a } = require('b');\nconsole.log(`x ${a}`, { name: 'n', path: 'p' });\nrun(\"y\");\n";

    [Theory]
    [InlineData("{path:\"t/a.cjs\",content:<|\"|>", "`}")]
    [InlineData("{path:\"t/a.cjs\",content:`", "`}")]
    [InlineData("{path:\"t/a.cjs\",content:\"", "\"}")]
    [InlineData("{path:\"t/a.cjs\",content:\"", "`}")]
    [InlineData("{path:<|\"|>t/a.cjs<|\"|>,content:<|\"|>", "`}")]
    [InlineData("{content:<|\"|>", "`,path:<|\"|>t/a.cjs<|\"|>}")]
    [InlineData("{args:{content:<|\"|>", "`, path:<|\"|>t/a.cjs<|\"|>}}")]
    [InlineData("{args:{content:<|\"|>", "`, path: `t/a.cjs`}}")]
    public void AWholeCallWithQuotesThatDoNotMatchIsRead(string before, string after)
    {
        foreach (var tail in new[] { "", "<|tool_call>call:run_command{command:<|\"|>node t/a.cjs<|\"|>}<tool_call|>" })
        {
            var raw = "<|tool_call>call:write_file" + before + Js + after + "<tool_call|>" + tail;
            Assert.True(ToolCall.TryParse(raw, out var call, out var error), error);
            Assert.Equal("write_file", call.Tool);
            Assert.Equal("t/a.cjs", call.Arg("path"));
            Assert.Equal(Js, call.Arg("content"));
        }
    }

    [Fact]
    public void AWellFormedCallWithAnotherBehindItIsRead()
    {
        const string raw = "<|tool_call>call:write_file{path:<|\"|>a.txt<|\"|>,content:<|\"|>one\ntwo<|\"|>}<tool_call|>"
                           + "<|tool_call>call:run_command{command:<|\"|>type a.txt<|\"|>}<tool_call|>";
        Assert.True(ToolCall.TryParse(raw, out var call, out var error), error);
        Assert.Equal("write_file", call.Tool);
        Assert.Equal("one\ntwo", call.Arg("content"));
    }

    [Fact]
    public void ASearchClosedWithAnotherQuoteIsRead()
    {
        Assert.True(ToolCall.TryParse("<|tool_call>call:web_search{query:<|\"|>global playwright import\"}<tool_call|>", out var call, out var error), error);
        Assert.Equal("global playwright import", call.Arg("query"));
    }

    [Fact]
    public void BackticksEscapedForTheBackticksAroundThemAreDecoded()
    {
        Assert.True(ToolCall.TryParse("<|tool_call>call:write_file{path:\"a.js\",content:`\nlog(\\`v \\${v}\\`);\n`}<tool_call|>", out var call, out var error), error);
        Assert.Equal("\nlog(`v ${v}`);\n", call.Arg("content"));
    }

    [Theory]
    // Never closed: the last quote belongs to the file, and taking it for the end would drop "} from it.
    [InlineData("<|tool_call>call:write_file{path:\"a.json\",content:<|\"|>{\n\"a\":\"b\"}<tool_call|>")]
    [InlineData("<|tool_call>call:write_file{path:\"a.json\",content:<|\"|>{\n\"a\":\"b\"}}<tool_call|>")]
    [InlineData("<|tool_call>call:write_file{path:\"a.js\",content:<|\"|>f(`x`)}<tool_call|>")]
    // Cut off before the call ended.
    [InlineData("<|tool_call>call:write_file{path:\"a.js\",content:`const a = 'b'; if (a) { f('c')}")]
    // Not quoted at all, closed by accident.
    [InlineData("<|tool_call>call:write_file{path:\"a.mjs\",content: most import { chromium } from 'playwright';\n\"}<tool_call|>")]
    // Two readings: which old_text is the argument?
    [InlineData("<|tool_call>call:edit_file{path:\"a.js\",new_text:`f({ x: 'a', old_text: 'b' })\n`,old_text:`z\n`, }<tool_call|>")]
    public void ACallThatMayBeCutIsStillRefused(string raw)
    {
        Assert.False(ToolCall.TryParse(raw, out _, out var error));
        Assert.Contains("<|tool_call>", error);
    }

    [Fact]
    public void AnUnreadableNativeCallIsAFailureNeverAnAnswer()
    {
        const string broken = "<|tool_call>call:write_file{args:{content:<|\"|># never closed";

        Assert.False(ToolCall.TryParse(broken, out _, out var error));
        Assert.Contains("<|tool_call>", error);
        Assert.True(ToolCall.LooksLikeEnvelope(broken));
    }

    [Fact]
    public async Task TheLoopWritesTheFileANativeCallAsksFor()
    {
        var root = Path.Combine(Path.GetTempPath(), "agent-one-gemma-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            var provider = new ScriptedChatProvider(Measured, """{"tool":"final","args":{"text":"notes/phase-1.md 를 썼습니다."}}""");
            var loop = new AgentLoop(provider, new LocalFileToolbelt(root), maxSteps: 4) { Root = root };

            var run = await loop.RunAsync("write the phase 1 notes");

            Assert.True(run.Succeeded);
            Assert.Contains(run.Steps, s => s.Tool == "write_file" && s.Ok);
            Assert.StartsWith("# Phase 1 Knowledge", File.ReadAllText(Path.Combine(root, "notes", "phase-1.md")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }
}

/// <summary>Writing git configuration is always put to a person; reading it is not.</summary>
public class GitConfigRiskTests
{
    [Theory]
    [InlineData("git config user.email \"phase1@local\" && git config user.name \"Phase 1\"")]   // measured
    [InlineData("git -C ../phase-1 config user.email \"phase1@local\"")]                         // measured
    [InlineData("git config --global user.name me")]
    [InlineData("git config --local --unset user.name")]
    [InlineData("git config core.hooksPath .hooks")]
    public void WritesAreDangerous(string command) =>
        Assert.True(CommandRisk.Inspect(command).Dangerous, command);

    [Theory]
    [InlineData("git config user.name")]
    [InlineData("git config --get user.email")]
    [InlineData("git config --list")]
    [InlineData("git config --global --list")]
    [InlineData("git config user.name && git status")]
    [InlineData("git status")]
    public void ReadsAreNot(string command) =>
        Assert.False(CommandRisk.Inspect(command).Dangerous, command);
}

/// <summary>The shell is found, not assumed, and every prompt names the same one.</summary>
public class ShellInfoTests
{
    [Fact]
    public void TheShellIsDetectedWithItsVersionAndIsTheOneThatRuns()
    {
        var shell = ShellInfo.Current;

        Assert.Equal(shell.Describe, ShellToolbelt.ShellName);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(shell.Dialect, new[] { ShellDialect.Pwsh, ShellDialect.WindowsPowerShell });
            Assert.Matches(@"^\d+\.\d+", shell.Version);   // asked, not assumed
        }
    }

    [Fact]
    public void WindowsPowerShellIsToldThatAndAndDoesNotExist()
    {
        var ps5 = new ShellInfo("powershell", ShellDialect.WindowsPowerShell, "5.1.26100.1");

        Assert.Equal("Windows PowerShell 5.1.26100.1 (powershell)", ps5.Describe);
        Assert.Contains("&& and || do NOT exist", ps5.Hints);
        Assert.Contains("no -p", new ShellInfo("pwsh", ShellDialect.Pwsh, "7.5.3").Hints);
    }

    [Fact]
    public void TheSystemPromptNamesTheShellAndTheRootLimit()
    {
        var prompt = SystemPrompt.Build("C:/ws");

        Assert.Contains($"run_command runs in {ShellInfo.Current.Describe}", prompt);
        Assert.Contains(ShellInfo.Current.Hints, prompt);
        Assert.Contains("write_file can only write inside the workspace root", prompt);
    }

    [Fact]
    public void TheDesignPromptKeepsFilesUnderTheRootAndCommandsInTheShell()
    {
        var prompt = ReasoningSubtask.DesignSystemPrompt("small", "PowerShell 7.5.3 (pwsh)", "mkdir takes one path");

        Assert.Contains("write_file can only write inside the project root", prompt);
        Assert.Contains("never ../", prompt);
        Assert.Contains("Write every command for that shell. mkdir takes one path", prompt);
    }
}
