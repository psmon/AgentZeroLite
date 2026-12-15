using System.Diagnostics;
using System.Text;
using Agent.Common.Workspace.Turns;

namespace ZeroCommon.Tests;

/// <summary>
/// Turn checkpoints (ADE-4) against a real git binary: the shadow repository, the snapshots, the
/// restores, and the recorder that turns detection passes into turns. Skipped where git is missing.
/// </summary>
[Trait("Category", "TurnCheckpoints")]
public sealed class TurnCheckpointTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "az-turns-" + Guid.NewGuid().ToString("n")[..8]);
    private readonly string _folder;
    private readonly TurnSnapshotStore _store;
    private DateTime _now = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    public TurnCheckpointTests()
    {
        _folder = Path.Combine(_root, "work");
        Directory.CreateDirectory(_folder);
        _store = new TurnSnapshotStore(Path.Combine(_root, "store"));
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories)) f.Attributes = FileAttributes.Normal;
            Directory.Delete(_root, recursive: true);
        }
        catch { }
    }

    private static bool HasGit()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("git", "--version") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            p!.WaitForExit(10_000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private void Write(string rel, string text) => WriteBytes(rel, Encoding.UTF8.GetBytes(text));

    private void WriteBytes(string rel, byte[] bytes)
    {
        var full = Path.Combine(_folder, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    private string Read(string rel) => File.ReadAllText(Path.Combine(_folder, rel));
    private bool Exists(string rel) => File.Exists(Path.Combine(_folder, rel));

    private static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.Environment["GIT_AUTHOR_NAME"] = psi.Environment["GIT_COMMITTER_NAME"] = "t";
        psi.Environment["GIT_AUTHOR_EMAIL"] = psi.Environment["GIT_COMMITTER_EMAIL"] = "t@t";
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output;
    }

    // ── store ────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Snapshots_of_a_plain_folder_diff_edits_creations_and_deletions()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("a.txt", "one\ntwo\n");
        Write("gone.txt", "bye\n");
        var a = await _store.SnapshotAsync(_folder, "a");
        Assert.True(a.Ok, a.Error);

        Write("a.txt", "one\nTWO\n");
        File.Delete(Path.Combine(_folder, "gone.txt"));
        Write("sub/new.txt", "hello\n");
        var b = await _store.SnapshotAsync(_folder, "b");
        Assert.True(b.Ok, b.Error);

        var changed = await _store.ChangedAsync(_folder, a.Commit!, b.Commit!);
        Assert.NotNull(changed);
        Assert.Equal(new[] { "a.txt", "gone.txt", "sub/new.txt" }, changed!.Select(c => c.Path).OrderBy(p => p).ToArray());

        var diff = await _store.DiffAsync(_folder, a.Commit!, b.Commit!);
        Assert.True(diff.Ok, diff.Error);
        Assert.Contains(diff.Files, f => f.IsNew && f.NewPath == "sub/new.txt");
        Assert.Contains(diff.Files, f => f.IsDeleted && f.OldPath == "gone.txt");
    }

    [SkippableFact]
    public async Task An_unchanged_folder_snapshots_to_the_same_tree()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("a.txt", "x\n");
        var a = await _store.SnapshotAsync(_folder, "a");
        var b = await _store.SnapshotAsync(_folder, "b");
        Assert.Empty((await _store.ChangedAsync(_folder, a.Commit!, b.Commit!))!);
    }

    [SkippableFact]
    public async Task Restore_puts_back_the_exact_bytes_and_removes_what_the_turn_created()
    {
        Skip.IfNot(HasGit(), "git not installed");
        var crlf = Encoding.UTF8.GetBytes("line1\r\nline2\r\n");
        WriteBytes("crlf.txt", crlf);
        Write("deleted.txt", "keep me\n");
        var before = await _store.SnapshotAsync(_folder, "before");

        Write("crlf.txt", "changed\n");
        File.Delete(Path.Combine(_folder, "deleted.txt"));
        Write("created.txt", "new\n");

        Assert.True((await _store.RestoreAsync(_folder, before.Commit!, "crlf.txt", null, force: true)).Ok);
        Assert.Equal(crlf, File.ReadAllBytes(Path.Combine(_folder, "crlf.txt")));
        Assert.True((await _store.RestoreAsync(_folder, before.Commit!, "deleted.txt", null, force: true)).Ok);
        Assert.Equal("keep me\n", Read("deleted.txt"));
        var del = await _store.RestoreAsync(_folder, before.Commit!, "created.txt", null, force: true);
        Assert.True(del.Ok && del.Deleted);
        Assert.False(Exists("created.txt"));
    }

    [SkippableFact]
    public async Task Restore_refuses_a_file_that_changed_after_the_expected_snapshot()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("a.txt", "v1\n");
        var start = await _store.SnapshotAsync(_folder, "s");
        Write("a.txt", "v2\n");
        var end = await _store.SnapshotAsync(_folder, "e");
        Write("a.txt", "v3 — the person's own edit\n");

        var r = await _store.RestoreAsync(_folder, start.Commit!, "a.txt", end.Commit, force: false);
        Assert.True(r.Conflict);
        Assert.Equal("v3 — the person's own edit\n", Read("a.txt"));
        Assert.True((await _store.RestoreAsync(_folder, start.Commit!, "a.txt", end.Commit, force: true)).Ok);
        Assert.Equal("v1\n", Read("a.txt"));
    }

    [SkippableFact]
    public async Task Dependency_folders_and_large_files_are_left_out()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("src/app.js", "x\n");
        Write("node_modules/lib/index.js", "dep\n");
        WriteBytes("big.bin", new byte[TurnSnapshotStore.MaxFileBytes + 1]);
        var a = await _store.SnapshotAsync(_folder, "a");
        Assert.True(a.Ok, a.Error);
        Assert.Equal(1, a.Files);
        Assert.Equal(1, a.Skipped);
    }

    [SkippableFact]
    public async Task The_persons_repository_is_never_touched()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Git(_folder, "init", "-q");
        Write("tracked.txt", "v1\n");
        Write(".gitignore", "ignored.txt\n");
        Git(_folder, "add", "-A");
        Git(_folder, "commit", "-q", "-m", "init");
        Write("tracked.txt", "v2 — uncommitted\n");
        Write("untracked.txt", "u\n");
        Write("ignored.txt", "i\n");
        var statusBefore = Git(_folder, "status", "--porcelain");
        var headBefore = Git(_folder, "rev-parse", "HEAD");
        var refsBefore = Git(_folder, "for-each-ref");

        var a = await _store.SnapshotAsync(_folder, "a");
        Assert.True(a.Ok, a.Error);
        Write("tracked.txt", "v3\n");
        var b = await _store.SnapshotAsync(_folder, "b");
        await _store.PinAsync(_folder, "refs/agentzero/turns/t/start", a.Commit!);
        await _store.RestoreAsync(_folder, a.Commit!, "tracked.txt", b.Commit, force: false);

        Assert.Equal(statusBefore, Git(_folder, "status", "--porcelain"));
        Assert.Equal(headBefore, Git(_folder, "rev-parse", "HEAD"));
        Assert.Equal(refsBefore, Git(_folder, "for-each-ref"));
        Assert.Equal("v2 — uncommitted\n", Read("tracked.txt"));
        // The folder's own .gitignore is honoured.
        var changed = await _store.ChangedAsync(_folder, a.Commit!, b.Commit!);
        Assert.Equal(new[] { "tracked.txt" }, changed!.Select(c => c.Path).ToArray());
        Assert.DoesNotContain("ignored.txt", (await _store.DiffAsync(_folder, "4b825dc642cb6eb9a060e54bf8d69288fbee4904", a.Commit!)).Files.Select(f => f.NewPath));
    }

    // ── recorder ─────────────────────────────────────────────────────────────

    private async Task<TurnRecorder> Recorder()
    {
        var rec = new TurnRecorder(_store, () => _now);
        rec.Observe([]);            // the first pass probes git
        await rec.FlushAsync();
        return rec;
    }

    private TurnObservation Obs(string uid, bool working, string? folder = null)
        => new(uid, $"tab-{uid}", _folder, folder ?? _folder, null, "claude", working);

    private async Task Pass(TurnRecorder rec, params TurnObservation[] seen)
    {
        _now = _now.AddSeconds(2);
        rec.Observe(seen);
        await rec.FlushAsync();
    }

    [SkippableFact]
    public async Task A_turn_that_wrote_is_kept_and_one_that_only_answered_is_not()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("a.txt", "v1\n");
        var rec = await Recorder();

        await Pass(rec, Obs("t1", true));
        Assert.Single(rec.For(_folder), t => t.IsRunning);
        await Pass(rec, Obs("t1", false));            // answered, wrote nothing
        Assert.Empty(rec.For(_folder));

        await Pass(rec, Obs("t1", true));
        Write("a.txt", "v2\nmore\n");
        await Pass(rec, Obs("t1", false));
        var turn = Assert.Single(rec.For(_folder));
        Assert.False(turn.IsRunning);
        Assert.Equal(1, turn.Files);
        Assert.Equal(new[] { "a.txt" }, turn.Paths);
        Assert.True(turn.Adds >= 2);

        var diff = await rec.DiffAsync(turn);
        Assert.True(diff.Ok, diff.Error);
        Assert.Single(diff.Files);

        // The journal survives a restart.
        var again = new TurnRecorder(_store, () => _now);
        Assert.Equal(turn.Id, Assert.Single(again.For(_folder)).Id);
    }

    [SkippableFact]
    public async Task Blocked_continues_a_turn_but_never_starts_one()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("a.txt", "v1\n");
        var rec = await Recorder();
        // A prompt left on the screen (Claude's trust question after it exited) reads as Blocked: no turn.
        await Pass(rec, Obs("t1", false) with { Blocked = true });
        Assert.Empty(rec.For(_folder));

        await Pass(rec, Obs("t1", true));
        Write("a.txt", "v2\n");
        await Pass(rec, Obs("t1", false) with { Blocked = true });   // an approval mid-turn
        Assert.True(Assert.Single(rec.For(_folder)).IsRunning);
        await Pass(rec, Obs("t1", false));
        Assert.False(Assert.Single(rec.For(_folder)).IsRunning);
    }

    [SkippableFact]
    public async Task A_running_turn_diffs_against_the_folder_as_it_is_now()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("a.txt", "v1\n");
        var rec = await Recorder();
        await Pass(rec, Obs("t1", true));
        Write("b.txt", "new\n");
        var running = Assert.Single(rec.For(_folder));
        var diff = await rec.DiffAsync(running);
        Assert.True(diff.Ok, diff.Error);
        Assert.Contains(diff.Files, f => f.NewPath == "b.txt" && f.IsNew);
    }

    [SkippableFact]
    public async Task Two_tabs_in_one_tree_at_the_same_time_are_flagged_as_overlapping()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("a.txt", "v1\n");
        var rec = await Recorder();
        await Pass(rec, Obs("t1", true), Obs("t2", false));
        await Pass(rec, Obs("t1", true), Obs("t2", true));
        Write("a.txt", "v2\n");
        Write("b.txt", "b\n");
        await Pass(rec, Obs("t1", false), Obs("t2", false));

        var all = rec.For(_folder);
        Assert.Equal(2, all.Count);
        var t1 = all.Single(t => t.TabUid == "t1");
        Assert.Equal("t2", Assert.Single(rec.Overlapping(t1, all)).TabUid);
    }

    [SkippableFact]
    public async Task Reverting_a_turn_asks_first_when_a_file_changed_after_it()
    {
        Skip.IfNot(HasGit(), "git not installed");
        Write("a.txt", "v1\n");
        Write("b.txt", "b1\n");
        var rec = await Recorder();
        await Pass(rec, Obs("t1", true));
        Write("a.txt", "v2\n");
        Write("b.txt", "b2\n");
        Write("c.txt", "created\n");
        await Pass(rec, Obs("t1", false));
        var turn = Assert.Single(rec.For(_folder));

        Write("b.txt", "b3 — edited after the turn\n");
        var asked = await rec.RevertAsync(turn, null, force: false);
        Assert.Equal(new[] { "b.txt" }, asked.Conflicts);
        Assert.Empty(asked.Reverted);
        Assert.Equal("v2\n", Read("a.txt"));          // nothing written while one file conflicts

        var forced = await rec.RevertAsync(turn, null, force: true);
        Assert.True(forced.Ok);
        Assert.Equal("v1\n", Read("a.txt"));
        Assert.Equal("b1\n", Read("b.txt"));
        Assert.False(Exists("c.txt"));
        Assert.Equal(3, turn.Reverts.Count);
    }

    [SkippableFact]
    public async Task An_agent_that_moves_to_another_tree_closes_the_turn_and_opens_one_there()
    {
        Skip.IfNot(HasGit(), "git not installed");
        var other = Path.Combine(_root, "worktree");
        Directory.CreateDirectory(other);
        Write("a.txt", "v1\n");
        var rec = await Recorder();
        await Pass(rec, Obs("t1", true));
        Write("a.txt", "v2\n");
        await Pass(rec, Obs("t1", true, other));
        File.WriteAllText(Path.Combine(other, "w.txt"), "w\n");
        await Pass(rec, Obs("t1", false, other));

        var all = rec.For(_folder);
        Assert.Equal(2, all.Count);
        Assert.Contains(all, t => t.Folder == _folder && t.Paths.SequenceEqual(new[] { "a.txt" }));
        Assert.Contains(all, t => t.Folder == other && t.Paths.SequenceEqual(new[] { "w.txt" }));
    }
}
