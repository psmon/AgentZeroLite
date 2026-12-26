using AgentOne.Agent;
using AgentOne.Tools;

namespace AgentOne.Tests;

/// <summary>A module written with a name its neighbours do not share is said so with the write.</summary>
public sealed class ModuleLinksTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("agent-one-links-").FullName;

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

    [Fact]
    public void ARewriteThatDropsAnExportStillImportedIsReported()   // measured, PDSA cycle 9 again
    {
        Put("src/game.js", "import { Board } from './board.js';\nimport { WebMCP } from './webmcp.js';\nexport class Game {}\n");
        Put("src/board.js", "export class Board {}\n");
        var note = ModuleLinks.Note(_root, Put("src/webmcp.js", "export function setupWebMCP(game) {}\n"))!;

        Assert.StartsWith("[note]", note);
        Assert.Contains("src/game.js imports WebMCP from src/webmcp.js, which exports setupWebMCP", note);
        Assert.DoesNotContain("Board", note);
    }

    [Fact]
    public void AnImportOfANameTheTargetDoesNotExportIsReported()
    {
        Put("lib/a.mjs", "const x = 1;\nexport { x as y };\n");
        var note = ModuleLinks.Note(_root, Put("tools/run.mjs", "import def, {\n  x,\n  y as z,\n} from '../lib/a.mjs';\n"))!;

        Assert.Contains("tools/run.mjs imports x, default from lib/a.mjs, which exports y", note);
    }

    [Theory]
    [InlineData("import { a } from './t.js';", "export const a = 1, b = 2;")]
    [InlineData("import { b } from './t.js';", "export const a = 1, b = 2;")]
    [InlineData("import { a } from './t.js';", "export async function a() {}")]
    [InlineData("import { a } from './t.js';", "export function* a() {}")]
    [InlineData("import T from './t.js';", "export default class {}")]
    [InlineData("import T from './t.js';", "const T = 1;\nexport {T as default};")]
    [InlineData("import * as t from './t.js';", "export const z = 1;")]
    [InlineData("import './t.js';", "console.log(1);")]
    [InlineData("import { ns } from './t.js';", "export * as ns from './u.js';")]
    // Not certain, so not mentioned.
    [InlineData("import { a } from './t.js';", "export * from './u.js';")]
    [InlineData("import { a } from './t.js';", "export const { a, b } = make();")]
    [InlineData("import { a } from './t.js';", "export const z = 1,\n  a = 2;")]
    [InlineData("import { a } from './t.js';", "module.exports = { a: 1 };")]
    // Not this file's business.
    [InlineData("import { a } from './later.js';", "export const z = 1;")]
    [InlineData("import { a } from 'https://unpkg.com/x.js';", "export const z = 1;")]
    [InlineData("// import { a } from './t.js';", "export const z = 1;")]
    [InlineData("const s = \"import { a } from './t.js'\";", "export const z = 1;")]
    public void WhatConnectsOrCannotBeToldIsLeftAlone(string importer, string target)
    {
        Put("t.js", target + "\n");
        Assert.Null(ModuleLinks.Note(_root, Put("m.js", importer + "\n")));
        Assert.Null(ModuleLinks.Note(_root, "t.js"));
    }

    [Fact]
    public async Task TheLoopSaysItWithTheWrite()
    {
        Put("game.js", "import { WebMCP } from './webmcp.js';\n");
        var files = new LocalFileToolbelt(_root);
        var belt = new CompositeToolbelt((ToolCatalog.FilesFamily, files), (ToolCatalog.EditFamily, files));
        var provider = new ScriptedChatProvider(
            """{"tool":"write_file","args":{"path":"webmcp.js","content":"export function setup() {}\n"}}""",
            ToolCall.Final("wrote webmcp.js").ToJson());

        await new AgentLoop(provider, belt, maxSteps: 4) { Root = _root }.RunAsync("rewrite webmcp.js");

        Assert.Contains("game.js imports WebMCP from webmcp.js", provider.Calls[1][^1].Content);
    }
}
