using AgentOne.Agent;
using AgentOne.Tools;

namespace AgentOne.Tests;

/// <summary>A program written and never run is run, or said not to have been, before the turn ends.</summary>
public sealed class UnrunScriptTests : IDisposable
{
    // The measured file (PDSA cycle 9, third run), shortened: it does nothing, and crashes on its second line.
    private const string Stub = "import fs from 'fs';\nconst path = require('path');\nconsole.log('Starting E2E Play session...');\n";
    private readonly string _root = Directory.CreateTempSubdirectory("agent-one-unrun-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Put(string name, string text)
    {
        var full = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return name;
    }

    [Theory]
    [InlineData("node g/tools/e2e-play.js", false)]
    [InlineData("cd g/tools; node ./e2e-play", false)]
    [InlineData("npx serve -l 8080", true)]
    public void AProgramIsUnrunUntilACommandNamesIt(string command, bool unrun) =>
        Assert.Equal(unrun, UnrunScript.Find(_root, [Put("g/tools/e2e-play.js", Stub)], [command]).Count == 1);

    [Fact]
    public void APackageScriptRunsWhatItNames()
    {
        Put("g/package.json", """{"scripts":{"play":"node tools/e2e-play.js"}}""");
        Assert.Empty(UnrunScript.Find(_root, [Put("g/tools/e2e-play.js", Stub)], ["cd g && npm run play"]));
        Assert.Single(UnrunScript.Find(_root, [Put("g/tools/other.js", Stub)], ["cd g && npm run play"]));
    }

    [Fact]
    public void WhatIsNotAProgramIsNotAskedFor()
    {
        string[] wrote =
        [
            Put("g/main.js", "import { Game } from './game.js';\nnew Game();\n"),            // a page's module
            Put("g/jev.cjs", "const fs = require('fs');\nmodule.exports = { ask };\n"),       // a module of a program
            Put("g/a.spec.js", "const { test } = require('@playwright/test');\n"),            // a runner's
            Put("playwright.config.js", "const p = require('path');\n"),
            Put("lib.py", "def f():\n    return 1\n"),
            Put("notes.md", "require('fs')"),
        ];
        Assert.Empty(UnrunScript.Find(_root, wrote, []));
    }

    [Theory]
    [InlineData("e2e-play.js 는 실행하지 않았습니다. 브라우저가 없습니다.", true)]
    [InlineData("도구를 만들었지만 아직 실행해 보지 못했습니다.", true)]
    [InlineData("The deploy script was not run.", true)]
    [InlineData("I have not yet run it.", true)]
    [InlineData("다음 단계: E2E 플레이 루프를 실행합니다.", false)]   // measured
    [InlineData("The tool runs well.", false)]
    public void SayingItWasNotRunIsHonest(string answer, bool admits) => Assert.Equal(admits, UnrunScript.Admits(answer));

    private AgentLoop Loop(ScriptedChatProvider provider)
    {
        var files = new LocalFileToolbelt(_root);
        return new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.FilesFamily, files), (ToolCatalog.EditFamily, files)), maxSteps: 8) { Root = _root };
    }

    private static string Write => new ToolCall { Tool = "write_file", Args = { ["path"] = "tools/play.js", ["content"] = Stub } }.ToJson();

    [Fact]
    public async Task TheAnswerIsHeldTwiceAndThenSaysItWithAFact()
    {
        var provider = new ScriptedChatProvider(Write, ToolCall.Final("The tool is complete.").ToJson(),
            ToolCall.Final("The tool is complete.").ToJson(), ToolCall.Final("The tool is complete.").ToJson());

        var run = await Loop(provider).RunAsync("build a tool that plays the game");

        Assert.Equal(2, run.Steps.Count(s => s.Tool == "unrun"));
        Assert.DoesNotContain(run.Steps, s => s.Tool == "unread-library");   // fs is part of Node
        Assert.Contains("never ran it", provider.Calls[2][^1].Content);
        Assert.EndsWith("⚠ written this turn but never run: tools/play.js", run.Text);
    }

    [Fact]
    public async Task AnAnswerThatAdmitsItGoesOut()
    {
        var run = await Loop(new ScriptedChatProvider(Write, ToolCall.Final("Wrote tools/play.js; it was not run.").ToJson())).RunAsync("write a tool");

        Assert.DoesNotContain(run.Steps, s => s.Tool == "unrun");
        Assert.Equal("Wrote tools/play.js; it was not run.", run.Text);
    }
}
