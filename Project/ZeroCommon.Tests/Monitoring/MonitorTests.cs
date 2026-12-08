using System.Text.Json;
using Agent.Common.Agents;
using Agent.Common.Browser;
using Agent.Common.Monitoring;

namespace ZeroCommon.Tests.Monitoring;

/// <summary>
/// Agent Stage's monitor page: <c>monitor.jobs</c> reads music-harness' progress-file convention,
/// <c>monitor.system</c> samples only while a plugin asks and stops when its bridge goes.
/// </summary>
[Collection(ZeroCommon.Tests.Browser.WorkspaceSessionsFeedCollection.Name)]
public sealed class MonitorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "az-monitor-" + Guid.NewGuid().ToString("N"));

    public MonitorTests()
    {
        Directory.CreateDirectory(_root);
        WorkspaceSessionsFeed.Reset();
    }

    public void Dispose()
    {
        WorkspaceSessionsFeed.Reset();
        try { Directory.Delete(_root, true); } catch { }
    }

    private string Write(string folder, string id, string json, DateTime? written = null)
    {
        var dir = Path.Combine(folder, ".local", "progress");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, id + ".json");
        File.WriteAllText(file, json);
        if (written is { } w) File.SetLastWriteTimeUtc(file, w);
        return file;
    }

    [Fact]
    public void A_job_with_a_total_has_a_bar_and_one_without_is_waiting()
    {
        Write(_root, "backup-F", """{"title":"Backup F","state":"running","phase":"copy: songs","done":4.9,"total":18,"unit":"GB","startedAt":"2026-12-09T10:00:00+09:00"}""");
        Write(_root, "tripo-1", """{"title":"Tripo model","state":"running"}""");

        var jobs = ProgressJobs.Read([new ProgressRoot("music", _root)], DateTimeOffset.Parse("2026-12-09T10:10:00+09:00"));

        var backup = jobs.Single(j => j.Id == "backup-F");
        Assert.Equal(("Backup F", "running", "copy: songs", 4.9, 18.0, "GB"), (backup.Title, backup.State, backup.Phase, backup.Done, backup.Total, backup.Unit));
        Assert.Equal(600_000, backup.ElapsedMs);
        Assert.Equal("music", backup.Workspace);
        Assert.Null(jobs.Single(j => j.Id == "tripo-1").Total);
    }

    [Fact]
    public void An_ended_job_leaves_after_thirty_minutes_and_a_broken_file_is_skipped()
    {
        var now = DateTimeOffset.UtcNow;
        Write(_root, "old", """{"title":"old","state":"done"}""", now.UtcDateTime.AddMinutes(-31));
        Write(_root, "fresh", """{"title":"fresh","state":"failed"}""", now.UtcDateTime.AddMinutes(-5));
        Write(_root, "stale-running", """{"title":"still going","state":"running"}""", now.UtcDateTime.AddHours(-2));
        Write(_root, "half", """{"title":"ha""");

        var jobs = ProgressJobs.Read([new ProgressRoot("w", _root)], now);

        Assert.Equal(["stale-running", "fresh"], jobs.Select(j => j.Id));   // running first
        Assert.True(jobs[0].AgeMs >= 7_000_000);
    }

    [Fact]
    public void A_zero_total_is_no_total_and_an_unknown_state_is_running()
    {
        Write(_root, "x", """{"title":"x","state":"queued","done":3,"total":0}""");
        var job = ProgressJobs.Read([new ProgressRoot("w", _root)], DateTimeOffset.Now).Single();
        Assert.Equal("running", job.State);
        Assert.Null(job.Total);
    }

    [Fact]
    public void Roots_take_the_workspace_its_claude_worktrees_and_tab_worktrees_once_each()
    {
        var tree = Path.Combine(_root, ".claude", "worktrees", "moa-ep12");
        Directory.CreateDirectory(tree);
        var outside = Path.Combine(_root + "-codex-tree");
        Directory.CreateDirectory(outside);
        try
        {
            var roots = ProgressJobs.RootsOf([("music", _root), ("music", _root + Path.DirectorySeparatorChar)],
                                             [("music", tree), ("music", outside), ("gone", Path.Combine(_root, "nope"))]);
            Assert.Equal(3, roots.Count);
            Assert.Contains(roots, r => r.Folder.EndsWith("moa-ep12", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(roots, r => r.Folder.EndsWith("-codex-tree", StringComparison.OrdinalIgnoreCase));
        }
        finally { Directory.Delete(outside, true); }
    }

    [Fact]
    public async Task The_bridge_lists_jobs_of_published_workspaces()
    {
        Write(_root, "render", """{"title":"Render","state":"running","done":10,"total":40,"unit":"frames"}""");
        WorkspaceSessionsFeed.Publish([new WorkspaceView(0, "music", _root, true, [])]);

        var r = await Call("monitor.jobs");

        Assert.True(r.GetProperty("supported").GetBoolean());
        var job = r.GetProperty("jobs")[0];
        Assert.Equal("Render", job.GetProperty("title").GetString());
        Assert.Equal(40, job.GetProperty("total").GetDouble());
        Assert.Equal("music", job.GetProperty("workspace").GetString());
    }

    [Fact]
    public void Gpu_is_the_busiest_engine_type_summed_over_processes()
    {
        var gpu = SystemMonitor.BusiestEngine([
            ("pid_100_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 30),
            ("pid_200_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 25),
            ("pid_200_luid_0x0_0x1_phys_0_eng_4_engtype_Compute_0", 40),
            ("pid_300_luid_0x0_0x1_phys_0_eng_1_engtype_Copy", 5)]);
        Assert.Equal(55, gpu);
        Assert.Null(SystemMonitor.BusiestEngine([]));
        Assert.Equal(100, SystemMonitor.BusiestEngine([("a_engtype_3D", 80), ("b_engtype_3D", 70)]));
    }

    [Fact]
    public async Task System_sampling_runs_while_asked_and_stops_when_the_asker_goes()
    {
        if (!OperatingSystem.IsWindows()) return;
        SystemMonitor.Close();
        var host = new NoHost();
        var d = new ZeroBridgeDispatcher(new ZeroBrowserCore(), host, (_, _) => { });

        var r = JsonDocument.Parse(await d.HandleRequestAsync("""{"id":1,"op":"monitor.system","args":{}}""")).RootElement.GetProperty("result");

        Assert.True(r.GetProperty("supported").GetBoolean());
        Assert.True(r.GetProperty("memTotalGb").GetDouble() > 0, r.GetRawText());
        Assert.Contains(r.GetProperty("drives").EnumerateArray(), x => x.GetProperty("name").GetString() == Path.GetPathRoot(Environment.SystemDirectory)![..2].ToUpperInvariant());
        Assert.True(SystemMonitor.IsOpen);

        SystemMonitor.Release(host);
        Assert.False(SystemMonitor.IsOpen);
    }

    private async Task<JsonElement> Call(string op)
    {
        var d = new ZeroBridgeDispatcher(new ZeroBrowserCore(), new NoHost(), (_, _) => { });
        return JsonDocument.Parse(await d.HandleRequestAsync("{\"id\":1,\"op\":\"" + op + "\",\"args\":{}}")).RootElement.GetProperty("result").Clone();
    }

    private sealed class NoHost : IZeroBridgeHost
    {
        public Task<object?>? TryDispatchHostOp(string op, JsonElement? args) => null;
        public Task<string?> PickFolderAsync(string title, string? initialFolder) => Task.FromResult<string?>(null);
        public Task<byte[]?> CaptureFramePngAsync() => Task.FromResult<byte[]?>(null);
        public void UseMp3Folder(string? folder) { }
    }
}
