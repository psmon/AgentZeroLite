using AgentOne.Agent;
using AgentOne.Tools;

namespace AgentOne.Tests;

/// <summary>
/// PDSA cycle 2 (2026-12-16): read_file by line range and edit_file (str_replace). Measured in cycle 1: with
/// write_file the only way to change a file, a one-line fix meant re-emitting the whole file, and a turn spent
/// 29 minutes on a 102,000-character rewrite with duplicate blocks.
/// </summary>
public class PartialEditTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agent-one-edit-" + Guid.NewGuid().ToString("N")[..8]);

    public PartialEditTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private ToolResult Run(string tool, params (string Key, string Value)[] args) =>
        new LocalFileToolbelt(_root).InvokeAsync(TestCalls.Make(tool, args), CancellationToken.None).GetAwaiter().GetResult();

    private string Write(string name, string content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Numbered(int count) => string.Concat(Enumerable.Range(1, count).Select(i => $"line {i}\n"));

    [Fact]
    public void ARangeReturnsThoseLinesAndWhereTheRestStarts()
    {
        Write("big.txt", Numbered(50));

        var result = Run("read_file", ("path", "big.txt"), ("offset", "10"), ("limit", "3"));

        Assert.True(result.Ok, result.Text);
        Assert.Equal("[big.txt lines 10-12 of 50]\nline 10\nline 11\nline 12\n[more from line 13: offset \"13\"]", result.Text);
    }

    [Fact]
    public void TheLastWindowSaysEndOfFile()
    {
        Write("big.txt", Numbered(5));

        var result = Run("read_file", ("path", "big.txt"), ("offset", "4"));

        Assert.True(result.Ok, result.Text);
        Assert.EndsWith("line 5\n[end of file]", result.Text);
        Assert.StartsWith("[big.txt lines 4-5 of 5]", result.Text);
    }

    [Theory]
    [InlineData("0", "")]
    [InlineData("x", "")]
    [InlineData("", "-2")]
    [InlineData("99", "")]
    public void ABadRangeIsRefusedAndSaysWhy(string offset, string limit)
    {
        Write("big.txt", Numbered(5));
        var args = new List<(string, string)> { ("path", "big.txt") };
        if (offset.Length > 0) args.Add(("offset", offset));
        if (limit.Length > 0) args.Add(("limit", limit));

        var result = Run("read_file", args.ToArray());

        Assert.False(result.Ok);
        Assert.StartsWith("read_file:", result.Text);
    }

    [Fact]
    public void AWholeReadWithoutARangeIsUnchanged()
    {
        Write("a.txt", "one\ntwo\n");

        Assert.Equal("one\ntwo\n", Run("read_file", ("path", "a.txt")).Text);
    }

    [Fact]
    public void ATruncatedWholeReadPointsAtTheRange()
    {
        Write("huge.txt", string.Concat(Enumerable.Range(1, 9000).Select(i => $"row {i:D5} ..........\n")));

        var result = Run("read_file", ("path", "huge.txt"));

        Assert.Contains("truncated", result.Text);
        Assert.Contains("offset", result.Text);
    }

    [Fact]
    public void AnEditReplacesTheOnePlaceAndSaysWhere()
    {
        var path = Write("server.js", "const a = 1;\nconst port = 3000;\nlisten(port);\n");

        var result = Run("edit_file", ("path", "server.js"), ("old_text", "const port = 3000;"), ("new_text", "const port = process.env.PORT || 3000;"));

        Assert.True(result.Ok, result.Text);
        Assert.Contains("edited server.js at line 2", result.Text);
        Assert.Equal("const a = 1;\nconst port = process.env.PORT || 3000;\nlisten(port);\n", File.ReadAllText(path));
    }

    [Fact]
    public void AnAmbiguousOldTextChangesNothing()
    {
        var path = Write("a.js", "x();\nx();\n");

        var result = Run("edit_file", ("path", "a.js"), ("old_text", "x();"), ("new_text", "y();"));

        Assert.False(result.Ok);
        Assert.Contains("occurs 2 times", result.Text);
        Assert.Equal("x();\nx();\n", File.ReadAllText(path));
    }

    [Fact]
    public void AMissPointsAtTheLineWhereItsFirstLineIs()
    {
        var path = Write("a.js", "function f() {\n    return 1;\n}\n");

        // Indentation wrong: the first line matches, the second does not.
        var result = Run("edit_file", ("path", "a.js"), ("old_text", "function f() {\n  return 1;"), ("new_text", "function f() {\n    return 2;"));

        Assert.False(result.Ok);
        Assert.Contains("not found", result.Text);
        Assert.Contains("first line is at line 1", result.Text);
        Assert.Contains("\"offset\"", result.Text);
        Assert.Equal("function f() {\n    return 1;\n}\n", File.ReadAllText(path));
    }

    [Fact]
    public void AMissShowsTheFirstLineThatDiffersBesideTheFilesLine()
    {
        // Measured in PDSA cycle 3: lines 2-3 of the model's old_text lost a trailing comment and a `let`.
        Write("main.js", "// header\n\nlet game = new TetrisGame();\nwindow.game = game; // Expose for testing\nlet lastTickTime = 0;\n");

        var result = Run("edit_file", ("path", "main.js"),
            ("old_text", "let game = new TetrisGame();\nwindow.game = game;\nlastTickTime = 0;"), ("new_text", "x"));

        Assert.False(result.Ok);
        Assert.Contains("first line that differs is old_text line 2", result.Text);
        Assert.Contains("file line 4: window.game = game; // Expose for testing", result.Text);
        Assert.Contains("your line:    window.game = game;", result.Text);
    }

    [Fact]
    public void AMissThatIsOnlyIndentationSaysSo()
    {
        Write("a.js", "function f() {\n    return 1;\n}\n");

        var result = Run("edit_file", ("path", "a.js"), ("old_text", "function f() {\n  return 1;"), ("new_text", "y"));

        Assert.Contains("old_text line 2 (only the indentation differs)", result.Text);
    }

    [Fact]
    public void AMissRunningPastTheEndSaysSo()
    {
        Write("a.js", "one\ntwo\n");

        var result = Run("edit_file", ("path", "a.js"), ("old_text", "two\nthree\nfour"), ("new_text", "y"));

        Assert.Contains("runs past the end of the file", result.Text);
    }

    [Fact]
    public void ACrlfFileTakesAnLfOldTextAndKeepsItsLineEnds()
    {
        var path = Write("w.txt", "a\r\nb\r\nc\r\n");

        var result = Run("edit_file", ("path", "w.txt"), ("old_text", "a\nb"), ("new_text", "a\nB\nb2"));

        Assert.True(result.Ok, result.Text);
        Assert.Equal("a\r\nB\r\nb2\r\nc\r\n", File.ReadAllText(path));
    }

    [Fact]
    public void AnEditNeedsAnExistingFileAndAnOldTextAndStaysInTheRoot()
    {
        Write("a.txt", "x");

        Assert.Contains("create it with write_file", Run("edit_file", ("path", "nope.txt"), ("old_text", "x"), ("new_text", "y")).Text);
        Assert.Contains("needs 'old_text'", Run("edit_file", ("path", "a.txt"), ("old_text", ""), ("new_text", "y")).Text);
        Assert.Contains("nothing would change", Run("edit_file", ("path", "a.txt"), ("old_text", "x"), ("new_text", "x")).Text);

        var escape = Run("edit_file", ("path", "../a.txt"), ("old_text", "x"), ("new_text", "y"));
        Assert.False(escape.Ok);
        Assert.Contains("escapes", escape.Text);
    }

    [Fact]
    public void AnEmptyNewTextDeletesTheText()
    {
        var path = Write("a.txt", "keep\ndrop me\nkeep\n");

        var result = Run("edit_file", ("path", "a.txt"), ("old_text", "drop me\n"), ("new_text", ""));

        Assert.True(result.Ok, result.Text);
        Assert.Equal("keep\nkeep\n", File.ReadAllText(path));
    }

    [Fact]
    public void ThePromptSendsChangesToEditFile()
    {
        var prompt = SystemPrompt.Build("/workspace");

        Assert.Contains("edit_file(path, old_text, new_text)", prompt);
        Assert.Contains("read_file(path, offset, limit)", prompt);
        Assert.Contains("CHANGING A FILE THAT EXISTS: use edit_file", prompt);
    }
}

/// <summary>An edit counts as writing a file wherever the loop asks "did this turn write?".</summary>
public class EditCountsAsAWriteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agent-one-editloop-" + Guid.NewGuid().ToString("N")[..8]);

    public EditCountsAsAWriteTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task AFinalNamingAnEditedFileIsNotSentBackAsUnwritten()
    {
        File.WriteAllText(Path.Combine(_root, "app.js"), "let port = 3000;\n");
        var provider = new ScriptedChatProvider(
            """{"tool":"edit_file","args":{"path":"app.js","old_text":"let port = 3000;","new_text":"let port = 8080;"}}""",
            """{"tool":"final","args":{"text":"Changed the port in app.js to 8080."}}""");
        var files = new LocalFileToolbelt(_root);
        var belt = new CompositeToolbelt((ToolCatalog.FilesFamily, files), (ToolCatalog.EditFamily, files));
        var loop = new AgentLoop(provider, belt, maxSteps: 6) { Root = _root };

        var run = await loop.RunAsync("change the port to 8080", CancellationToken.None);

        Assert.True(run.Succeeded, run.Text);
        Assert.DoesNotContain(run.Steps, s => s.Tool is "unwritten" or "missing");
        Assert.Contains(run.Steps, s => s.Tool == "edit_file" && s.Ok);
        Assert.Equal("let port = 8080;\n", File.ReadAllText(Path.Combine(_root, "app.js")));
    }

    [Fact]
    public async Task AReadAfterACommandIsANewLookNotARepeat()
    {
        // Measured (2026-12-16, PDSA cycle 2): read the e2e log, run the e2e test (which rewrites the log),
        // read the log again — "repeated call" twice, and the turn ended on the repeat guard.
        File.WriteAllText(Path.Combine(_root, "e2e.log"), "old error\n");
        const string read = """{"tool":"read_file","args":{"path":"e2e.log"}}""";
        var command = OperatingSystem.IsWindows()
            ? """{"tool":"run_command","args":{"command":"Set-Content -Path e2e.log -Value 'new error'"}}"""
            : """{"tool":"run_command","args":{"command":"echo 'new error' > e2e.log"}}""";
        var provider = new ScriptedChatProvider(read, command, read, """{"tool":"final","args":{"text":"the log says: new error"}}""");
        var files = new LocalFileToolbelt(_root);
        var shell = new ShellToolbelt(_root, TimeSpan.FromSeconds(30)) { Gate = (_, _) => Task.FromResult(GateVerdict.Allow()) };
        var belt = new CompositeToolbelt((ToolCatalog.FilesFamily, files), (ToolCatalog.EditFamily, files), (ToolCatalog.ExecFamily, shell));
        var loop = new AgentLoop(provider, belt, maxSteps: 6) { Root = _root };

        var run = await loop.RunAsync("run the test and read its log", CancellationToken.None);

        Assert.True(run.Succeeded, run.Text);
        Assert.Equal(2, run.Steps.Count(s => s.Tool == "read_file" && s.Ok));
        Assert.Contains("new error", provider.Calls[3].Last(m => m.Role == "user").Content);
    }

    [Fact]
    public async Task TheSameReadWithNothingInBetweenIsStillARepeat()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "x\n");
        const string read = """{"tool":"read_file","args":{"path":"a.txt"}}""";
        var provider = new ScriptedChatProvider(read, read, """{"tool":"final","args":{"text":"x"}}""");
        var files = new LocalFileToolbelt(_root);
        var loop = new AgentLoop(provider, new CompositeToolbelt((ToolCatalog.FilesFamily, files)), maxSteps: 6) { Root = _root };

        await loop.RunAsync("read it", CancellationToken.None);

        Assert.Contains("You already made that exact call", provider.Calls[2].Last(m => m.Role == "user").Content);
    }

    [Fact]
    public void AnEditIsAFileWrite()
    {
        Assert.True(ToolCatalog.IsFileWrite("edit_file"));
        Assert.True(ToolCatalog.IsFileWrite("write_file"));
        Assert.False(ToolCatalog.IsFileWrite("read_file"));
    }
}
