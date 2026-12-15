using System.Text.Json;
using System.Text.Json.Serialization;
using Agent.Common.Module;

namespace Agent.Common.Workspace.Turns;

/// <summary>One file put back from a turn.</summary>
public sealed record TurnRevert(string Path, DateTime AtUtc, bool Forced);

/// <summary>
/// One agent turn: a tab started working and stopped. The folder's files were snapshotted at both
/// ends (<see cref="TurnSnapshotStore"/>), so the turn's diff is start → end whatever else happened
/// in the folder meanwhile — which is why another tab working in the same folder at the same time is
/// flagged (<see cref="TurnRecorder.Overlapping"/>) rather than hidden.
/// </summary>
public sealed class TurnRecord
{
    public string Id { get; set; } = "";
    /// <summary>The workspace (folder) whose tab took the turn — what the turn window is opened for.</summary>
    public string Workspace { get; set; } = "";
    public string TabUid { get; set; } = "";
    public string TabTitle { get; set; } = "";
    public string? Agent { get; set; }
    /// <summary>The tree the agent worked in: the workspace folder, or a worktree it moved to.</summary>
    public string Folder { get; set; } = "";
    public string? TreeLabel { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public string? StartCommit { get; set; }
    public string? EndCommit { get; set; }
    public int Files { get; set; }
    public int Adds { get; set; }
    public int Dels { get; set; }
    public List<string> Paths { get; set; } = new();
    public List<TurnRevert> Reverts { get; set; } = new();

    [JsonIgnore] public bool IsRunning => EndUtc is null;
    [JsonIgnore] public TimeSpan Duration => (EndUtc ?? DateTime.UtcNow) - StartUtc;
    public string StartRef() => $"refs/agentzero/turns/{Id}/start";
    public string EndRef() => $"refs/agentzero/turns/{Id}/end";
}

/// <summary>What a detection pass saw of one started terminal.</summary>
/// <param name="Working">The agent is working — starts a turn, or continues one.</param>
/// <param name="Blocked">The agent waits for an approval — continues a running turn but never starts one: a prompt
/// left on the screen (measured: Claude's folder-trust question after Claude had exited) is not work.</param>
public sealed record TurnObservation(string TabUid, string TabTitle, string Workspace, string Folder,
    string? TreeLabel, string? Agent, bool Working, bool Blocked = false);

/// <summary>What reverting files of a turn did.</summary>
public sealed record TurnRevertOutcome(IReadOnlyList<string> Reverted, IReadOnlyList<string> Conflicts,
    IReadOnlyList<(string Path, string Error)> Failed)
{
    public bool Ok => Conflicts.Count == 0 && Failed.Count == 0;
}

/// <summary>
/// Turns out of the agent-state detection (ADE-4). Fed every pass (<see cref="Observe"/>, from the
/// UI thread; it returns at once and snapshots on the pool): a tab going into Working/Blocked
/// starts a turn and snapshots its tree, leaving them ends it and snapshots again. A turn that
/// changed no file is not kept — most turns are answers, and a list of them buries the ones that
/// wrote. A tab whose agent moves to another tree mid-turn closes the turn there and opens one in
/// the new tree.
///
/// Kept per workspace in <c>checkpoints/journal/&lt;key&gt;.json</c>, the newest
/// <see cref="KeepPerTab"/> per tab; the snapshots of a pruned turn are unpinned. Limits worth
/// knowing: the start snapshot is taken when the state is detected (up to one 1.5 s pass after the
/// agent started), and a turn is only as good as the detection that bounds it.
/// </summary>
public sealed class TurnRecorder
{
    public const int KeepPerTab = 50;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(10);

    private readonly TurnSnapshotStore _store;
    private readonly Func<DateTime> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Running> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TurnRecord>> _journals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Error, DateTime AtUtc)> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Task> _pending = new();
    private int _seq;
    private bool? _gitAvailable;

    private sealed class Running(TurnRecord record, Task<SnapshotResult> start)
    {
        public TurnRecord Record { get; } = record;
        public Task<SnapshotResult> Start { get; } = start;
    }

    public TurnRecorder(TurnSnapshotStore store, Func<DateTime>? clock = null)
    {
        _store = store;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public TurnSnapshotStore Store => _store;

    /// <summary>Raised with the workspace whose turns changed (any thread).</summary>
    public event Action<string>? Changed;

    /// <summary>Why turns are not recorded at all (no git), or null.</summary>
    public string? DisabledReason => _gitAvailable == false ? "git is not installed — turn checkpoints need the git binary" : null;

    /// <summary>The last snapshot failure in a folder (too many files, timeout), while it is recent.</summary>
    public string? FailureFor(string folder)
    {
        lock (_gate)
            return _failures.TryGetValue(Norm(folder), out var f) && _clock() - f.AtUtc < FailureMemory ? f.Error : null;
    }

    /// <summary>One detection pass. Tabs missing from <paramref name="seen"/> are treated as stopped.</summary>
    public void Observe(IReadOnlyList<TurnObservation> seen)
    {
        if (_gitAvailable is null)
        {
            _gitAvailable = false;   // until the probe answers, no turn starts (a missing git costs one probe)
            Track(Task.Run(async () =>
            {
                _gitAvailable = await ShadowGit.AvailableAsync().ConfigureAwait(false);
                if (_gitAvailable == false) AppLogger.Log("[Turns] git is not available — turn checkpoints are off");
            }));
            return;
        }
        if (_gitAvailable == false) return;

        var now = _clock();
        var byUid = seen.GroupBy(o => o.TabUid).ToDictionary(g => g.Key, g => g.First());
        List<string> stopped;
        lock (_gate) stopped = _running.Keys.Where(uid => !byUid.TryGetValue(uid, out var o) || !(o.Working || o.Blocked)).ToList();
        foreach (var uid in stopped) End(uid, now);

        foreach (var o in byUid.Values.Where(o => o.Working || o.Blocked))
        {
            Running? current;
            lock (_gate) _running.TryGetValue(o.TabUid, out current);
            if (current is null && !o.Working) continue;   // blocked with no turn running: not a start
            if (current is not null && SameFolder(current.Record.Folder, o.Folder)) continue;
            if (current is not null) End(o.TabUid, now);   // the agent moved to another tree mid-turn
            Begin(o, now);
        }
    }

    private void Begin(TurnObservation o, DateTime now)
    {
        if (FailureFor(o.Folder) is not null) return;   // a folder refused recently (too many files) is not retried each turn
        var record = new TurnRecord
        {
            Id = $"{now:yyyyMMdd-HHmmss}-{Interlocked.Increment(ref _seq):D3}-{Short(o.TabUid)}",
            Workspace = o.Workspace, TabUid = o.TabUid, TabTitle = o.TabTitle, Agent = o.Agent,
            Folder = o.Folder, TreeLabel = o.TreeLabel, StartUtc = now,
        };
        var start = _store.SnapshotAsync(o.Folder, $"turn {record.Id} start · {o.TabTitle}");
        lock (_gate) _running[o.TabUid] = new Running(record, start);
        Track(start.ContinueWith(t => { if (t.IsCompletedSuccessfully) Note(o.Folder, t.Result); }, TaskScheduler.Default));
        AppLogger.Log($"[Turns] start {record.Id} ({o.TabTitle} in {o.Folder})");
        Changed?.Invoke(o.Workspace);
    }

    private void End(string uid, DateTime now)
    {
        Running? run;
        lock (_gate)
        {
            if (!_running.Remove(uid, out run)) return;
        }
        run.Record.EndUtc = now;
        Track(FinishAsync(run));
    }

    private async Task FinishAsync(Running run)
    {
        var r = run.Record;
        try
        {
            var start = await run.Start.ConfigureAwait(false);
            if (!start.Ok) { AppLogger.Log($"[Turns] {r.Id} dropped — start snapshot failed: {start.Error}"); return; }
            var end = await _store.SnapshotAsync(r.Folder, $"turn {r.Id} end · {r.TabTitle}").ConfigureAwait(false);
            Note(r.Folder, end);
            if (!end.Ok) { AppLogger.Log($"[Turns] {r.Id} dropped — end snapshot failed: {end.Error}"); return; }
            var changed = await _store.ChangedAsync(r.Folder, start.Commit!, end.Commit!).ConfigureAwait(false);
            if (changed is null || changed.Count == 0) return;   // an answer, not a change: not kept

            r.StartCommit = start.Commit;
            r.EndCommit = end.Commit;
            r.Files = changed.Count;
            r.Adds = changed.Sum(c => Math.Max(0, c.Adds));
            r.Dels = changed.Sum(c => Math.Max(0, c.Dels));
            r.Paths = changed.Select(c => c.Path).ToList();
            await _store.PinAsync(r.Folder, r.StartRef(), start.Commit!).ConfigureAwait(false);
            await _store.PinAsync(r.Folder, r.EndRef(), end.Commit!).ConfigureAwait(false);

            List<TurnRecord> pruned;
            lock (_gate)
            {
                var journal = JournalLocked(r.Workspace);
                journal.Add(r);
                pruned = journal.Where(t => t.TabUid == r.TabUid).OrderByDescending(t => t.StartUtc).Skip(KeepPerTab).ToList();
                foreach (var p in pruned) journal.Remove(p);
                SaveLocked(r.Workspace, journal);
            }
            foreach (var group in pruned.GroupBy(p => p.Folder, StringComparer.OrdinalIgnoreCase))
                await _store.UnpinAsync(group.Key, group.SelectMany(p => new[] { p.StartRef(), p.EndRef() }).ToList()).ConfigureAwait(false);
            AppLogger.Log($"[Turns] kept {r.Id}: {r.Files} file(s) +{r.Adds} −{r.Dels}");
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Turns] {r.Id} failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Changed?.Invoke(r.Workspace);
        }
    }

    /// <summary>The workspace's turns, newest first, the running ones included.</summary>
    public IReadOnlyList<TurnRecord> For(string workspace)
    {
        lock (_gate)
        {
            var kept = JournalLocked(workspace).ToList();
            kept.AddRange(_running.Values.Select(r => r.Record).Where(r => SameFolder(r.Workspace, workspace)));
            return kept.OrderByDescending(t => t.StartUtc).ToList();
        }
    }

    /// <summary>Every workspace with a journal on disk or a running turn (for the CLI).</summary>
    public TurnRecord? Find(string workspace, string id) => For(workspace).FirstOrDefault(t => t.Id == id);

    /// <summary>Turns of other tabs in the same tree whose time overlaps <paramref name="turn"/>.</summary>
    public IReadOnlyList<TurnRecord> Overlapping(TurnRecord turn, IReadOnlyList<TurnRecord> all)
    {
        var end = turn.EndUtc ?? _clock();
        return all.Where(o => o.TabUid != turn.TabUid && SameFolder(o.Folder, turn.Folder)
                              && o.StartUtc < end && (o.EndUtc ?? _clock()) > turn.StartUtc).ToList();
    }

    /// <summary>
    /// The turn's diff: start → end, or start → now for a running turn (an extra, unpinned snapshot).
    /// </summary>
    public async Task<GitDiffResult> DiffAsync(TurnRecord turn, CancellationToken ct = default)
    {
        string? from = turn.StartCommit, to = turn.EndCommit;
        if (turn.IsRunning)
        {
            Running? run;
            lock (_gate) _running.TryGetValue(turn.TabUid, out run);
            if (run is null || !ReferenceEquals(run.Record, turn)) return GitDiffResult.Fail("the turn has just ended — refresh");
            var start = await run.Start.ConfigureAwait(false);
            if (!start.Ok) return GitDiffResult.Fail(start.Error ?? "no start snapshot");
            var now = await _store.SnapshotAsync(turn.Folder, $"turn {turn.Id} live", ct).ConfigureAwait(false);
            if (!now.Ok) return GitDiffResult.Fail(now.Error ?? "snapshot failed");
            (from, to) = (start.Commit, now.Commit);
        }
        if (from is null || to is null) return GitDiffResult.Fail("the turn has no snapshots");
        return await _store.DiffAsync(turn.Folder, from, to, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Put files back as they were before the turn (all of its files when <paramref name="paths"/> is
    /// null). Unless <paramref name="force"/>, nothing is written when any of them changed after the
    /// turn — those come back as <see cref="TurnRevertOutcome.Conflicts"/> for the person to confirm.
    /// </summary>
    public async Task<TurnRevertOutcome> RevertAsync(TurnRecord turn, IReadOnlyList<string>? paths, bool force)
    {
        if (turn.IsRunning || turn.StartCommit is null)
            return new TurnRevertOutcome([], [], [("*", "the turn is still running")]);
        var targets = (paths ?? turn.Paths).Where(p => turn.Paths.Contains(p, StringComparer.Ordinal)).ToList();
        if (!force)
        {
            // Check every file first, so a conflict on the third file does not leave two reverted.
            var conflicts = new List<string>();
            foreach (var p in targets)
                if (await _store.ChangedSinceAsync(turn.Folder, turn.EndCommit!, p).ConfigureAwait(false))
                    conflicts.Add(p);
            if (conflicts.Count > 0) return new TurnRevertOutcome([], conflicts, []);
        }

        var done = new List<string>();
        var failed = new List<(string, string)>();
        foreach (var p in targets)
        {
            var r = await _store.RestoreAsync(turn.Folder, turn.StartCommit, p, null, force: true).ConfigureAwait(false);
            if (r.Ok) done.Add(p); else failed.Add((p, r.Error ?? "failed"));
        }
        if (done.Count > 0)
        {
            var at = _clock();
            lock (_gate)
            {
                foreach (var p in done) turn.Reverts.Add(new TurnRevert(p, at, force));
                SaveLocked(turn.Workspace, JournalLocked(turn.Workspace));
            }
            AppLogger.Log($"[Turns] reverted {done.Count} file(s) of {turn.Id}{(force ? " (forced)" : "")}");
            Changed?.Invoke(turn.Workspace);
        }
        return new TurnRevertOutcome(done, [], failed);
    }

    /// <summary>Wait for the snapshots started so far (tests, shutdown).</summary>
    public async Task FlushAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_gate)
            {
                _pending.RemoveAll(t => t.IsCompleted);
                pending = _pending.ToArray();
            }
            if (pending.Length == 0) return;
            try { await Task.WhenAll(pending).ConfigureAwait(false); } catch { }
        }
    }

    private void Track(Task t)
    {
        lock (_gate)
        {
            _pending.RemoveAll(p => p.IsCompleted);
            _pending.Add(t);
        }
    }

    private void Note(string folder, SnapshotResult r)
    {
        lock (_gate)
        {
            if (r.Ok) _failures.Remove(Norm(folder));
            else _failures[Norm(folder)] = (r.Error ?? "snapshot failed", _clock());
        }
    }

    // ── journal ──────────────────────────────────────────────────────────────

    private string JournalPath(string workspace) => Path.Combine(_store.Root, "journal", TurnSnapshotStore.Key(workspace) + ".json");

    private List<TurnRecord> JournalLocked(string workspace)
    {
        var key = Norm(workspace);
        if (_journals.TryGetValue(key, out var list)) return list;
        list = new List<TurnRecord>();
        try
        {
            var path = JournalPath(workspace);
            if (File.Exists(path))
                list = JsonSerializer.Deserialize<List<TurnRecord>>(File.ReadAllText(path), Json) ?? new();
        }
        catch (Exception ex) { AppLogger.Log($"[Turns] journal unreadable for {workspace}: {ex.Message}"); }
        _journals[key] = list;
        return list;
    }

    private void SaveLocked(string workspace, List<TurnRecord> journal)
    {
        try
        {
            var path = JournalPath(workspace);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(journal.OrderBy(t => t.StartUtc).ToList(), Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) { AppLogger.Log($"[Turns] journal save failed for {workspace}: {ex.Message}"); }
    }

    private static string Short(string uid) => uid.Length <= 6 ? uid : uid[..6];

    private static string Norm(string folder)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
        catch { return folder; }
    }

    public static bool SameFolder(string a, string b)
        => string.Equals(Norm(a), Norm(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
