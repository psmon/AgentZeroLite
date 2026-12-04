using System.IO;
using System.Text;
using System.Text.Json;
using Agent.Common.Agents;
using Agent.Common.Platform;
using Agent.Common.Workspace;
using Xunit;

namespace ZeroCommon.Tests;

/// <summary>
/// Which folder a Claude session works in, from its transcript's top-level cwd, and which tree that
/// files the tab under (harness/knowledge/_shared/worktree-detection-signals.md: the status file's cwd
/// stays on the main tree when Claude enters a worktree by path or by `cd`).
/// </summary>
[Collection(AgentManifestCatalogCollection.Name)]
public sealed class ClaudeWorkFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aztest-claude-work-" + Guid.NewGuid().ToString("n"));
    private string Sessions => Path.Combine(_root, "sessions");
    private string Projects => Path.Combine(_root, "projects");

    public ClaudeWorkFolderTests()
    {
        Directory.CreateDirectory(Sessions);
        Directory.CreateDirectory(Projects);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static string Record(string? cwd, string type = "user", string? toolText = null)
    {
        var o = new Dictionary<string, object?> { ["type"] = type };
        // Tool output full of other paths sits in a nested object, before or after the top-level field.
        if (toolText is not null) o["message"] = new { content = new[] { new { type = "tool_result", content = toolText, cwd = @"C:\nested\not-this" } } };
        if (cwd is not null) o["cwd"] = cwd;
        o["sessionId"] = "s1";
        return JsonSerializer.Serialize(o);
    }

    private string Transcript(string slugOf, string sessionId, params string[] lines)
    {
        var dir = Path.Combine(Projects, ClaudeSessionLocator.Slug(slugOf));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, sessionId + ".jsonl");
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    // ── one line ─────────────────────────────────────────────────────────────

    [Fact]
    public void TopLevelCwd_IgnoresNestedFieldsAndBrokenLines()
    {
        Assert.Equal(@"C:\r\.claude\worktrees\ui", ClaudeTranscriptFolder.TopLevelCwd(
            Encoding.UTF8.GetBytes(Record(@"C:\r\.claude\worktrees\ui", toolText: "cd /c/code/elsewhere"))));
        Assert.Null(ClaudeTranscriptFolder.TopLevelCwd(Encoding.UTF8.GetBytes(Record(null, toolText: "x"))));   // only a nested cwd
        Assert.Null(ClaudeTranscriptFolder.TopLevelCwd("{\"type\":\"user\",\"cwd\":\"C:\\\\r"u8));               // cut mid-write
        Assert.Null(ClaudeTranscriptFolder.TopLevelCwd("[1,2]"u8));
    }

    // ── the transcript ───────────────────────────────────────────────────────

    [Fact]
    public void FolderOf_IsTheNewestRecordsCwd_AndFollowsAppends()
    {
        var path = Transcript(@"C:\r", "s1",
            Record(@"C:\r"), Record(null, "file-history-snapshot"), Record(@"C:\r\.claude\worktrees\ui"), Record(null, "summary"));
        var reader = new ClaudeTranscriptFolder(() => 0);

        Assert.Equal(@"C:\r\.claude\worktrees\ui", reader.FolderOf(_root, "s1", @"C:\r"));

        File.AppendAllText(path, Record(@"C:\r\.claude\worktrees\ui\src") + "\n" + "{\"type\":\"user\",\"cwd\":\"C:");   // a line still being written
        Assert.Equal(@"C:\r\.claude\worktrees\ui\src", reader.FolderOf(_root, "s1", @"C:\r"));

        File.AppendAllText(path, "\\\\r\"}\n");
        Assert.Equal(@"C:\r", reader.FolderOf(_root, "s1", @"C:\r"));
    }

    [Fact]
    public void FolderOf_FindsATranscriptOutsideTheStatusCwdsSlug()
    {
        // Named creation moves the transcript under the worktree's slug; the status file may still name main for a moment.
        Transcript(@"C:\r\.claude\worktrees\ui", "s2", Record(@"C:\r\.claude\worktrees\ui"));
        var reader = new ClaudeTranscriptFolder(() => 0);
        Assert.Equal(@"C:\r\.claude\worktrees\ui", reader.FolderOf(_root, "s2", @"C:\r"));
        Assert.Null(reader.FolderOf(_root, "missing", @"C:\r"));
    }

    [Fact]
    public void FolderOf_FirstReadTakesOnlyTheTail()
    {
        var filler = Record(@"C:\old", toolText: new string('x', 4096));
        var lines = Enumerable.Repeat(filler, ClaudeTranscriptFolder.FirstReadBytes / 4096 + 8).Append(Record(@"C:\new")).ToArray();
        Transcript(@"C:\r", "s3", lines);
        Assert.Equal(@"C:\new", new ClaudeTranscriptFolder(() => 0).FolderOf(_root, "s3", @"C:\r"));
    }

    // ── through the status source ────────────────────────────────────────────

    [Fact]
    public void StatusSource_ReportsTheTranscriptFolder_BesideTheStatusFilesCwd()
    {
        // Path entry, measured on 2.1.335: status cwd stays main, the transcript stays under main's slug, its records say the worktree.
        File.WriteAllText(Path.Combine(Sessions, "200.json"),
            "{\"pid\":200,\"sessionId\":\"s4\",\"cwd\":\"C:\\\\r\",\"status\":\"busy\",\"statusUpdatedAt\":1}");
        Transcript(@"C:\r", "s4", Record(@"C:\r"), Record(@"C:\r\.claude\worktrees\moa-ep7"));
        var src = new ClaudeLiveStatusSource(new[] { Sessions }, () => new ProcessTable(new[] { (1, 0), (100, 1), (200, 100) }),
            nowMs: () => 0, selfPid: 1) { TableTtlMs = 0 };
        src.BeginPass();

        var session = src.StatusOf("t1", 100, @"C:\r", false)!.Session!;
        Assert.Equal(@"C:\r", session.Cwd);
        Assert.Equal(@"C:\r\.claude\worktrees\moa-ep7", session.WorkFolder);
    }

    // ── which tree it files the tab under ────────────────────────────────────

    private static GitWorktreeSet Repo(string self)
    {
        var set = new GitWorktreeSet(@"C:\r", new[]
        {
            new GitWorktreeInfo(@"C:\r", "main", null, true),
            new GitWorktreeInfo(@"C:\r\.claude\worktrees\ui", "worktree-ui", null, false),
            new GitWorktreeInfo(@"C:\r-feature", "feature", null, false),                         // `git worktree add ../r-feature`
            new GitWorktreeInfo(@"C:\r\sub\.claude\worktrees\deep", "worktree-deep", null, false), // another folder's pool
        }.ToList());
        return set with { Self = set.Worktrees.First(t => t.Path == self) };
    }

    [Fact]
    public void ClaudeAwayTree_FollowsOnlyTheRepositorysPoolAndTheMainTree()
    {
        var fromMain = Repo(@"C:\r");
        Assert.Equal("worktree-ui", WorktreeAffiliation.ClaudeAwayTree(fromMain, @"C:\r\.claude\worktrees\ui\src")!.Label);
        Assert.Null(WorktreeAffiliation.ClaudeAwayTree(fromMain, @"C:\r\harness"));                    // a subfolder of home
        Assert.Null(WorktreeAffiliation.ClaudeAwayTree(fromMain, @"C:\r-feature"));                    // outside the pool: not followed
        Assert.Null(WorktreeAffiliation.ClaudeAwayTree(fromMain, @"C:\r\.claude\worktrees\unlisted")); // a folder git does not list
        Assert.Null(WorktreeAffiliation.ClaudeAwayTree(fromMain, @"C:\r\sub\.claude\worktrees\deep")); // not the repository's own pool
        Assert.Null(WorktreeAffiliation.ClaudeAwayTree(fromMain, null));                               // no transcript yet: home

        var fromTree = Repo(@"C:\r\.claude\worktrees\ui");
        Assert.Equal("main", WorktreeAffiliation.ClaudeAwayTree(fromTree, @"C:\r")!.Label);           // back on the main tree
        Assert.Null(WorktreeAffiliation.ClaudeAwayTree(fromTree, @"C:\r\.claude\worktrees\ui"));
    }
}
