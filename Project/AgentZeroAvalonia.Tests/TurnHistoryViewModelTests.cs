using System.Diagnostics;
using Agent.Common.Workspace.Turns;
using AgentZeroAvalonia.ViewModels;
using Xunit;

namespace AgentZeroAvalonia.Tests;

/// <summary>⏱ Turn history over a real recorder (shadow git in a temp folder) and a fake shell.</summary>
public class TurnHistoryViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"turnvm-{Guid.NewGuid():N}");
    private readonly string _ws;
    private DateTime _now = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    public TurnHistoryViewModelTests()
    {
        _ws = Path.Combine(_root, "ws");
        Directory.CreateDirectory(_ws);
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories)) f.Attributes = FileAttributes.Normal;
            Directory.Delete(_root, true);
        }
        catch { }
    }

    private sealed class Host(string ws) : ITurnHost
    {
        public List<(string Uid, string Text)> Sent { get; } = new();
        public IReadOnlyList<string> TurnScope(string workspace) => [ws];
        public string? TabTitle(string tabUid) => $"tab-{tabUid}";
        public string? SendToTab(string tabUid, string text) { Sent.Add((tabUid, text)); return null; }
        public bool GoToTab(string tabUid) => true;
        public Task<string?> OpenInCodeAsync(string fullPath) => Task.FromResult<string?>(null);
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

    private void Write(string rel, string text) => File.WriteAllText(Path.Combine(_ws, rel), text);

    private async Task Turn(TurnRecorder rec, string uid, Action work)
    {
        _now = _now.AddSeconds(5);
        rec.Observe([new TurnObservation(uid, $"tab-{uid}", _ws, _ws, null, "claude", true)]);
        await rec.FlushAsync();
        work();
        _now = _now.AddSeconds(30);
        rec.Observe([new TurnObservation(uid, $"tab-{uid}", _ws, _ws, null, "claude", false)]);
        await rec.FlushAsync();
    }

    private async Task<(TurnRecorder Rec, TurnHistoryViewModel Vm, Host Host)> Setup()
    {
        var rec = new TurnRecorder(new TurnSnapshotStore(Path.Combine(_root, "store")), () => _now);
        rec.Observe([]);
        await rec.FlushAsync();
        var host = new Host(_ws);
        return (rec, new TurnHistoryViewModel(rec, host, _ws, "ws", liveTimer: false), host);
    }

    [Fact]
    public async Task Turns_are_listed_newest_first_and_the_tab_filter_narrows_them()
    {
        if (!HasGit()) return;
        Write("a.txt", "1\n");
        var (rec, vm, _) = await Setup();
        await Turn(rec, "c1", () => Write("a.txt", "2\n"));
        await Turn(rec, "x2", () => Write("b.txt", "b\n"));

        vm.Reload();
        Assert.Equal(["x2", "c1"], vm.Turns.Select(t => t.Turn.TabUid));
        Assert.Equal(["All tabs", "tab-x2", "tab-c1"], vm.TabFilters.Select(f => f.Label));
        Assert.Equal(2, vm.TreeFilters.Count);           // "All trees" + main
        Assert.Equal("main", vm.Turns[0].Tree);

        vm.Filter(null, "c1");
        Assert.Equal("c1", Assert.Single(vm.Turns).Turn.TabUid);
        Assert.True(vm.TabFilters.Single(f => f.Key == "c1").IsSelected);

        await vm.LoadDiffAsync();
        Assert.Equal("1 file · +1 −1", vm.Summary);
        Assert.True(vm.Rows[0].HasChangeActions);         // a finished turn's files can be put back
    }

    [Fact]
    public async Task A_revert_that_meets_a_later_edit_asks_before_writing()
    {
        if (!HasGit()) return;
        Write("a.txt", "1\n");
        var (rec, vm, _) = await Setup();
        await Turn(rec, "c1", () => Write("a.txt", "2\n"));
        vm.Reload();
        Write("a.txt", "3 — later\n");

        await vm.RevertAsync(null, force: false);
        Assert.True(vm.HasConflict);
        Assert.Equal("3 — later\n", File.ReadAllText(Path.Combine(_ws, "a.txt")));

        await vm.RevertAnywayCommand.ExecuteAsync(null);
        Assert.False(vm.HasConflict);
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(_ws, "a.txt")));
        Assert.Contains("Put 1 file(s) back", vm.Status);
    }

    [Fact]
    public async Task Notes_go_to_the_tab_that_made_the_turn()
    {
        if (!HasGit()) return;
        Write("a.txt", "1\n");
        var (rec, vm, host) = await Setup();
        await Turn(rec, "c1", () => Write("a.txt", "2\n"));
        vm.Reload();
        await vm.LoadDiffAsync();

        var line = vm.Rows.First(r => r.IsAdd);
        vm.StartNoteCommand.Execute(line);
        line.Draft = "use a constant";
        vm.SaveNoteCommand.Execute(line);
        Assert.Equal("➤ Send 1 to tab-c1", vm.SendLabel);
        vm.SendNotesCommand.Execute(null);

        var (uid, text) = Assert.Single(host.Sent);
        Assert.Equal("c1", uid);
        Assert.Contains("use a constant", text);
        Assert.Equal(0, vm.NoteCount);
    }

    [Fact]
    public async Task With_no_turn_the_window_says_what_records_one()
    {
        if (!HasGit()) return;
        var (_, vm, _) = await Setup();
        vm.Reload();
        Assert.True(vm.HasNoTurns);
        Assert.Contains("No turn has changed a file", vm.EmptyText);
    }
}
