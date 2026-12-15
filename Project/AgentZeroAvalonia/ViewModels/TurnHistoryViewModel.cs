using System.Collections.ObjectModel;
using Agent.Common;
using Agent.Common.Module;
using Agent.Common.Workspace;
using Agent.Common.Workspace.Turns;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>What the turn window needs from the shell: the tabs it names and the actions that reach them.</summary>
public interface ITurnHost
{
    /// <summary>The workspace folders whose turns belong in this window: the workspace and the worktrees opened as workspaces.</summary>
    IReadOnlyList<string> TurnScope(string workspace);

    /// <summary>The tab's current title, or null when it is gone.</summary>
    string? TabTitle(string tabUid);

    /// <summary>Type a line into the tab's terminal; returns an error, or null.</summary>
    string? SendToTab(string tabUid, string text);

    /// <summary>Bring the main window to that tab; false when it no longer exists.</summary>
    bool GoToTab(string tabUid);

    /// <summary>Open a file in the code view; returns an error, or null.</summary>
    Task<string?> OpenInCodeAsync(string fullPath);
}

/// <summary>A row of the filter panel: "all", a tab, or a tree.</summary>
public sealed partial class TurnFilterItem(string? key, string label, int count, string? tip = null) : ObservableObject
{
    public string? Key { get; } = key;
    public string Label { get; } = label;
    public int Count { get; } = count;
    public string CountText => Count.ToString();
    public string Tip { get; } = tip ?? label;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>One turn in the middle list.</summary>
public sealed partial class TurnItemViewModel : ObservableObject
{
    public TurnItemViewModel(TurnRecord turn, string workspace, IReadOnlyList<TurnRecord> overlaps)
    {
        Turn = turn;
        var start = turn.StartUtc.ToLocalTime();
        Time = start.Date == DateTime.Today ? start.ToString("HH:mm:ss") : start.ToString("MM-dd HH:mm");
        Tree = TurnHistoryViewModel.TreeName(turn, workspace);
        Overlaps = overlaps;
        Refresh();
    }

    public TurnRecord Turn { get; }
    public string Time { get; }
    public string Tree { get; }
    public IReadOnlyList<TurnRecord> Overlaps { get; private set; }
    public bool HasOverlap => Overlaps.Count > 0;
    public bool IsRunning => Turn.IsRunning;
    public string TabTitle => Turn.TabTitle;
    public string FilesText => Turn.IsRunning ? "" : $"{Turn.Files} file{(Turn.Files == 1 ? "" : "s")}";
    public string StatText => Turn.IsRunning ? "" : $"+{Turn.Adds} −{Turn.Dels}";
    public bool HasReverts => Turn.Reverts.Count > 0;
    public string RevertText => HasReverts ? $"↶ {Turn.Reverts.Select(r => r.Path).Distinct().Count()}" : "";
    public string OverlapTip => HasOverlap
        ? "Another tab worked in the same tree at the same time — this diff may include its changes:\n"
          + string.Join("\n", Overlaps.Select(o => $"{o.TabTitle}  {o.StartUtc.ToLocalTime():HH:mm:ss}–{(o.EndUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "running")}"))
        : "";

    [ObservableProperty] private string _durationText = "";

    public void Refresh()
    {
        DurationText = Turn.IsRunning ? $"running {Format(Turn.Duration)}" : Format(Turn.Duration);
        OnPropertyChanged(nameof(HasReverts));
        OnPropertyChanged(nameof(RevertText));
    }

    internal static string Format(TimeSpan d)
        => d.TotalHours >= 1 ? $"{(int)d.TotalHours}h{d.Minutes:D2}m" : d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes}m{d.Seconds:D2}s" : $"{Math.Max(0, d.Seconds)}s";
}

/// <summary>
/// ⏱ Turn history (ADE-4): one window per workspace, opened from the workspace's (or a worktree's,
/// or a tab's) context menu. Left: the tabs and trees that took turns, as filters; middle: the turns,
/// newest first, the running one live; right: the selected turn's diff — the DIFF tab's rows, notes
/// sent to the tab that made the turn, and ↶ to put files back as they were before it.
///
/// Recording does not depend on this window (<see cref="TurnRecorder"/> runs from the detection
/// pass); the window only reads it.
/// </summary>
public sealed partial class TurnHistoryViewModel : ObservableObject, IDisposable
{
    private readonly TurnRecorder _recorder;
    private readonly ITurnHost _host;
    private readonly DispatcherTimer? _timer;
    private int _generation;
    private DateTime _lastLiveDiff;

    public TurnHistoryViewModel(TurnRecorder recorder, ITurnHost host, string workspace, string workspaceName, bool liveTimer = true)
    {
        _recorder = recorder;
        _host = host;
        Workspace = workspace;
        WorkspaceName = workspaceName;
        _recorder.Changed += OnRecorderChanged;
        if (liveTimer)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        }
    }

    public string Workspace { get; }
    public string WorkspaceName { get; }
    public string Title => $"⏱ Turns — {WorkspaceName}";

    public ObservableCollection<TurnFilterItem> TabFilters { get; } = new();
    public ObservableCollection<TurnFilterItem> TreeFilters { get; } = new();
    public ObservableCollection<TurnItemViewModel> Turns { get; } = new();
    public ObservableCollection<DiffRowViewModel> Rows { get; } = new();

    private string? _tabKey;
    private string? _treeKey;

    [ObservableProperty] private TurnItemViewModel? _selectedTurn;
    [ObservableProperty] private string _summary = "Select a turn.";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _statusLine = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private int _noteCount;
    [ObservableProperty] private string _emptyText = "";

    /// <summary>Files a revert stopped at because they changed after the turn; non-empty shows the confirm bar.</summary>
    [ObservableProperty] private string _conflictText = "";
    private IReadOnlyList<string>? _conflictPaths;

    public bool HasConflict => ConflictText.Length > 0;
    public bool HasStatus => Status.Length > 0;
    public bool HasSelection => SelectedTurn is not null;
    public bool HasNotes => NoteCount > 0;
    public bool HasNoTurns => Turns.Count == 0;
    public bool CanRevertTurn => SelectedTurn is { IsRunning: false };
    public bool HasOverlapBanner => SelectedTurn?.HasOverlap == true;
    public string OverlapBanner => SelectedTurn?.OverlapTip ?? "";
    public string SendLabel => $"➤ Send {NoteCount} to {SelectedTurn?.TabTitle ?? "tab"}";

    partial void OnConflictTextChanged(string value) => OnPropertyChanged(nameof(HasConflict));
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnNoteCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(SendLabel));
    }

    partial void OnSelectedTurnChanged(TurnItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanRevertTurn));
        OnPropertyChanged(nameof(HasOverlapBanner));
        OnPropertyChanged(nameof(OverlapBanner));
        OnPropertyChanged(nameof(SendLabel));
        ConflictText = "";
        Status = "";
        foreach (var r in Rows) r.Notes.Clear();
        NoteCount = 0;
        _ = LoadDiffAsync();
    }

    /// <summary>Narrow the window to a tree and/or a tab (null = all) — what reopening from another menu does.</summary>
    public void Filter(string? treeFolder, string? tabUid)
    {
        _treeKey = treeFolder is null ? null : Norm(treeFolder);
        _tabKey = tabUid;
        Reload();
    }

    [RelayCommand]
    private void SelectTab(TurnFilterItem? item)
    {
        _tabKey = item?.Key;
        Reload();
    }

    [RelayCommand]
    private void SelectTree(TurnFilterItem? item)
    {
        _treeKey = item?.Key;
        Reload();
    }

    [RelayCommand] private void Refresh() { Reload(); _ = LoadDiffAsync(); }

    private void OnRecorderChanged(string workspace)
        => Dispatcher.UIThread.Post(() => { if (_host.TurnScope(Workspace).Any(w => TurnRecorder.SameFolder(w, workspace))) Reload(); });

    /// <summary>All turns in scope, newest first.</summary>
    public IReadOnlyList<TurnRecord> AllTurns()
        => _host.TurnScope(Workspace).SelectMany(_recorder.For)
            .GroupBy(t => t.Id).Select(g => g.First())
            .OrderByDescending(t => t.StartUtc).ToList();

    /// <summary>Rebuild filters and the turn list, keeping the selection.</summary>
    public void Reload()
    {
        var all = AllTurns();

        TabFilters.Clear();
        TabFilters.Add(new TurnFilterItem(null, "All tabs", all.Count) { IsSelected = _tabKey is null });
        foreach (var g in all.GroupBy(t => t.TabUid))
        {
            var title = _host.TabTitle(g.Key) ?? g.First().TabTitle;
            TabFilters.Add(new TurnFilterItem(g.Key, title, g.Count(), $"{title}{(g.Any(t => t.IsRunning) ? " — working now" : "")}")
                { IsSelected = _tabKey == g.Key });
        }
        TreeFilters.Clear();
        TreeFilters.Add(new TurnFilterItem(null, "All trees", all.Count) { IsSelected = _treeKey is null });
        foreach (var g in all.GroupBy(t => Norm(t.Folder), StringComparer.OrdinalIgnoreCase))
            TreeFilters.Add(new TurnFilterItem(g.Key, "⎇ " + TreeName(g.First(), Workspace), g.Count(), g.Key)
                { IsSelected = _treeKey is not null && string.Equals(_treeKey, g.Key, StringComparison.OrdinalIgnoreCase) });

        var shown = all.Where(t => (_tabKey is null || t.TabUid == _tabKey)
                                && (_treeKey is null || string.Equals(Norm(t.Folder), _treeKey, StringComparison.OrdinalIgnoreCase))).ToList();
        var selectedId = SelectedTurn?.Turn.Id;
        var sameList = Turns.Count == shown.Count && Turns.Select(t => t.Turn).SequenceEqual(shown);
        if (!sameList)
        {
            Turns.Clear();
            foreach (var t in shown) Turns.Add(new TurnItemViewModel(t, Workspace, _recorder.Overlapping(t, all)));
            var keep = Turns.FirstOrDefault(t => t.Turn.Id == selectedId);
            var target = keep ?? Turns.FirstOrDefault();
            if (!ReferenceEquals(target, SelectedTurn)) SelectedTurn = target;
        }
        else foreach (var t in Turns) t.Refresh();

        OnPropertyChanged(nameof(HasNoTurns));
        EmptyText = _recorder.DisabledReason
            ?? (all.Count == 0
                ? "No turn has changed a file in this workspace yet. A turn is recorded when an agent tab (Claude, Codex, Hermes) works and writes files."
                : "No turn matches the filter.");
        UpdateStatusLine(all);
    }

    private void UpdateStatusLine(IReadOnlyList<TurnRecord> all)
    {
        var failure = _host.TurnScope(Workspace).Select(_recorder.FailureFor).FirstOrDefault(f => f is not null);
        var size = _recorder.Store.SizeOnDisk();
        StatusLine = _recorder.DisabledReason
            ?? $"{all.Count(t => !t.IsRunning)} turn(s) · snapshots {WorkspaceFiles.FormatSize(size)} in {_recorder.Store.Root} · newest {TurnRecorder.KeepPerTab} per tab kept"
               + (failure is null ? "" : $" · not recorded: {failure}");
    }

    private void Tick()
    {
        foreach (var t in Turns) t.Refresh();
        if (SelectedTurn is { IsRunning: true } && DateTime.UtcNow - _lastLiveDiff > TimeSpan.FromSeconds(6) && !IsLoading && NoteCount == 0)
            _ = LoadDiffAsync();
    }

    /// <summary>Read the selected turn's diff (start → end, or start → now while it runs).</summary>
    public async Task LoadDiffAsync()
    {
        var generation = ++_generation;
        var item = SelectedTurn;
        if (item is null)
        {
            DiffReviewViewModel.FillRows(Rows, [], NewNote);
            Summary = Turns.Count == 0 ? "" : "Select a turn.";
            return;
        }
        IsLoading = true;
        _lastLiveDiff = DateTime.UtcNow;
        try
        {
            var result = await _recorder.DiffAsync(item.Turn);
            if (generation != _generation) return;
            var reverted = item.Turn.Reverts.Select(r => r.Path).ToHashSet(StringComparer.Ordinal);
            var files = result.Files.Select(f => (File: f, Key: (string?)(item.IsRunning ? null : PathOf(f)))).ToList();
            var (adds, dels) = DiffReviewViewModel.FillRows(Rows, files, NewNote);
            NoteCount = Rows.Sum(r => r.Notes.Count);
            Summary = !result.Ok ? $"Could not read the turn — {result.Error}"
                : files.Count == 0 ? (item.IsRunning ? "Running — no file changed yet." : "No changes.")
                : $"{(item.IsRunning ? "So far: " : "")}{files.Count} file{(files.Count == 1 ? "" : "s")} · +{adds} −{dels}"
                  + (reverted.Count > 0 ? $" · {reverted.Count} reverted" : "");
        }
        catch (Exception ex)
        {
            if (generation == _generation) Summary = ex.Message;
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    private static string PathOf(GitDiffReader.DiffFile f) => f.NewPath is "/dev/null" or "" ? f.OldPath : f.NewPath;

    // ── revert ──────────────────────────────────────────────────────────────

    [RelayCommand] private Task RevertFile(DiffRowViewModel? row)
        => row?.ChangePath is { } path ? RevertAsync([path], force: false) : Task.CompletedTask;

    [RelayCommand] private Task RevertTurn() => RevertAsync(null, force: false);

    [RelayCommand]
    private Task RevertAnyway()
    {
        var paths = _conflictPaths;
        ConflictText = "";
        _conflictPaths = null;
        return paths is null ? Task.CompletedTask : RevertAsync(_conflictAll ? null : paths, force: true);
    }

    [RelayCommand]
    private void CancelRevert()
    {
        ConflictText = "";
        _conflictPaths = null;
        Status = "Nothing was reverted.";
    }

    private bool _conflictAll;

    public async Task RevertAsync(IReadOnlyList<string>? paths, bool force)
    {
        if (SelectedTurn is not { IsRunning: false } item) return;
        var outcome = await _recorder.RevertAsync(item.Turn, paths, force);
        if (outcome.Conflicts.Count > 0)
        {
            _conflictPaths = paths ?? item.Turn.Paths;
            _conflictAll = paths is null;
            ConflictText = $"{outcome.Conflicts.Count} file(s) changed after this turn — reverting overwrites those later changes: "
                           + string.Join(", ", outcome.Conflicts.Take(5)) + (outcome.Conflicts.Count > 5 ? ", …" : "");
            Status = "";
            return;
        }
        Status = outcome.Failed.Count == 0
            ? $"Put {outcome.Reverted.Count} file(s) back as they were before {item.TabTitle}'s turn at {item.Time}."
            : $"Reverted {outcome.Reverted.Count}; failed: {string.Join(", ", outcome.Failed.Select(f => $"{f.Path} ({f.Error})"))}";
        item.Refresh();
        await LoadDiffAsync();
    }

    // ── notes → the tab that made the turn ──────────────────────────────────

    [RelayCommand]
    private void StartNote(DiffRowViewModel? row)
    {
        if (row is not { IsLine: true }) return;
        foreach (var r in Rows.Where(r => r.IsEditing && !ReferenceEquals(r, row))) r.IsEditing = false;
        row.Draft = "";
        row.IsEditing = true;
    }

    [RelayCommand]
    private void SaveNote(DiffRowViewModel? row)
    {
        if (row is null) return;
        var text = row.Draft.Trim();
        row.IsEditing = false;
        if (text.Length == 0) return;
        var (line, side) = row.Anchor;
        row.Notes.Add(NewNote(row, new DiffReviewNote(row.FilePath, line, side, text, row.Text)));
        row.Draft = "";
        NoteCount = Rows.Sum(r => r.Notes.Count);
    }

    [RelayCommand]
    private void CancelNote(DiffRowViewModel? row)
    {
        if (row is null) return;
        row.IsEditing = false;
        row.Draft = "";
    }

    [RelayCommand]
    private void RemoveNote(DiffNoteViewModel? note)
    {
        if (note is null) return;
        note.Remove(note);
        NoteCount = Rows.Sum(r => r.Notes.Count);
    }

    [RelayCommand]
    private void ClearNotes()
    {
        foreach (var r in Rows) r.Notes.Clear();
        NoteCount = 0;
    }

    [RelayCommand]
    private void SendNotes()
    {
        if (SelectedTurn is not { } item) return;
        var notes = Rows.SelectMany(r => r.Notes.Select(n => n.Note)).ToList();
        if (notes.Count == 0) return;
        var error = _host.SendToTab(item.Turn.TabUid, DiffReviewPrompt.BuildSingleLine(notes));
        if (error is not null) { Status = error; return; }
        Status = $"Sent {notes.Count} note(s) to {item.TabTitle}.";
        AppLogger.Log($"[Turns] {Status}");
        ClearNotes();
    }

    [RelayCommand]
    private void GoToTab()
    {
        if (SelectedTurn is not { } item) return;
        if (!_host.GoToTab(item.Turn.TabUid)) Status = $"{item.TabTitle} is no longer open.";
    }

    [RelayCommand]
    private async Task OpenInCode(DiffRowViewModel? row)
    {
        if (SelectedTurn is not { } item || row is null) return;
        var full = Path.Combine(item.Turn.Folder, row.FilePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full)) { Status = $"{row.FilePath} does not exist now."; return; }
        var error = await _host.OpenInCodeAsync(full);
        if (error is not null) Status = error;
    }

    private DiffNoteViewModel NewNote(DiffRowViewModel row, DiffReviewNote note) => new(note, n => row.Notes.Remove(n));

    internal static string TreeName(TurnRecord t, string workspace)
    {
        if (!string.IsNullOrEmpty(t.TreeLabel)) return t.TreeLabel!;
        if (TurnRecorder.SameFolder(t.Folder, t.Workspace) && TurnRecorder.SameFolder(t.Workspace, workspace)) return "main";
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(t.Folder));
    }

    private static string Norm(string folder)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
        catch { return folder; }
    }

    public void Dispose()
    {
        _timer?.Stop();
        _recorder.Changed -= OnRecorderChanged;
    }
}
