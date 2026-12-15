using System.Text.Json.Nodes;
using Agent.Common;
using Agent.Common.Platform;
using Agent.Common.Workspace;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// One git working tree listed under the workspace row that hosts its repository. Clicking
/// it goes to the terminals working in that tree — a tab whose agent moved there (it stays in
/// the workspace it was opened in) or a tab of the workspace the tree is open as — and only
/// when there is none opens the folder as a workspace of its own.
/// </summary>
public sealed partial class WorktreeEntryViewModel : ObservableObject
{
    private readonly Action<WorktreeEntryViewModel> _go;
    private readonly Action<WorktreeEntryViewModel> _openAsWorkspace;
    private readonly Action<WorkspaceViewModel> _close;
    private readonly Action<string> _openFolder;
    private readonly Action<string> _copyText;

    public WorktreeEntryViewModel(GitWorktreeInfo tree, WorkspaceViewModel? workspace,
        Action<WorktreeEntryViewModel> go, Action<WorktreeEntryViewModel> openAsWorkspace, Action<WorkspaceViewModel> close,
        Action<string> openFolder, Action<string> copyText, string hostPath)
    {
        Path = tree.Path;
        _go = go;
        _openAsWorkspace = openAsWorkspace;
        _close = close;
        _openFolder = openFolder;
        _copyText = copyText;
        // A worktree's relative form is from the repository row it is listed under
        // (.claude/worktrees/x, or ../x for one beside it).
        AbsolutePathText = PathCopyText.Absolute(tree.Path);
        RelativePathText = PathCopyText.Relative(hostPath, tree.Path);
        Update(tree, workspace);
    }

    public string Path { get; }

    public string? AbsolutePathText { get; }
    public string? RelativePathText { get; }
    public bool HasRelativePath => RelativePathText is not null;
    public string CopyAbsoluteHeader => $"Copy absolute path   {AbsolutePathText}";
    public string CopyRelativeHeader => $"Copy relative path   {RelativePathText}";

    [ObservableProperty] private string _label = "";
    [ObservableProperty] private bool _isMain;
    [ObservableProperty] private string _tip = "";

    /// <summary>The workspace name this tree opens as (ZeroCommon <see cref="GitWorktreeInfo.SuggestedWorkspaceName"/>).</summary>
    public string SuggestedName { get; private set; } = "";

    /// <summary>The workspace this tree is open as, or null while it is only detected.</summary>
    [ObservableProperty] private WorkspaceViewModel? _workspace;

    public bool IsOpened => Workspace is not null;
    public bool CanOpenAsWorkspace => !IsOpened;
    public double LabelOpacity => IsOpened || HasTerminals ? 1.0 : 0.6;

    /// <summary>The tree's folder with links resolved — what a terminal's tree is compared with.</summary>
    public string Real { get; private set; } = "";

    /// <summary>The focused terminal works in this tree: the row carries the "you are here" mark.</summary>
    [ObservableProperty] private bool _isCurrent;

    /// <summary>Terminals working in this tree, wherever their tab lives ("" when none).</summary>
    [ObservableProperty] private string _terminalBadge = "";

    public bool HasTerminals => TerminalBadge.Length > 0;

    partial void OnTerminalBadgeChanged(string value)
    {
        OnPropertyChanged(nameof(HasTerminals));
        OnPropertyChanged(nameof(LabelOpacity));
    }

    partial void OnWorkspaceChanged(WorkspaceViewModel? value)
    {
        OnPropertyChanged(nameof(IsOpened));
        OnPropertyChanged(nameof(CanOpenAsWorkspace));
        OnPropertyChanged(nameof(LabelOpacity));
    }

    private string _about = "";
    private IReadOnlyList<string> _terminals = Array.Empty<string>();

    internal void Update(GitWorktreeInfo tree, WorkspaceViewModel? workspace)
    {
        Label = tree.IsMain ? $"{tree.Label} (main tree)" : tree.Label;
        IsMain = tree.IsMain;
        Real = tree.Real;
        SuggestedName = tree.SuggestedWorkspaceName;
        Workspace = workspace;
        var origin = tree.Origin switch
        {
            WorktreeOrigin.Claude => "Claude Code worktree\n",
            // Codex prunes its pool (the newest 15 are kept), so the folder may go away on its own.
            WorktreeOrigin.Codex => "Codex-managed worktree (detached HEAD; Codex prunes old ones)\n",
            _ => "",
        };
        _about = $"{origin}{tree.Path}";
        RefreshTip();
    }

    /// <summary>The terminals working in this tree, as "workspace/tab" — set on every affiliation pass.</summary>
    internal void SetTerminals(IReadOnlyList<string> names)
    {
        if (_terminals.SequenceEqual(names)) return;
        _terminals = names;
        TerminalBadge = names.Count == 0 ? "" : names.Count.ToString();
        RefreshTip();
    }

    private void RefreshTip()
    {
        if (_terminals.Count > 0)
            Tip = $"{_about}\n{_terminals.Count} terminal(s) working here: {string.Join(", ", _terminals)}\nClick to go there (again for the next one)";
        else if (Workspace is { } ws)
            Tip = $"{_about}\nOpen as workspace '{ws.DisplayName}' — no terminal yet";
        else
            Tip = $"{_about}\nNo terminal works here yet — click to open this worktree as a workspace";
    }

    [RelayCommand] private void Go() => _go(this);
    [RelayCommand] private void OpenAsWorkspace() => _openAsWorkspace(this);
    [RelayCommand] private void Close() { if (Workspace is { } ws) _close(ws); }
    [RelayCommand] private void OpenFolder() => _openFolder(Path);

    /// <summary>⏱ Turn history of this worktree — set by the shell.</summary>
    public Action<WorktreeEntryViewModel>? OpenTurnsRequested { get; set; }
    [RelayCommand] private void OpenTurns() => OpenTurnsRequested?.Invoke(this);
    [RelayCommand] private void CopyAbsolutePath() { if (AbsolutePathText is { } t) _copyText(t); }
    [RelayCommand] private void CopyRelativePath() { if (RelativePathText is { } t) _copyText(t); }
}

/// <summary>
/// Git worktrees in the sidebar: a workspace whose folder is a repository's working tree lists
/// that repository's other trees under it, and a workspace that is one of those trees is drawn
/// there instead of at the top level. An agent working "in a worktree" (Claude's
/// <c>.claude/worktrees/…</c>, <c>git worktree add ../x</c>) moves to a new folder; this is how
/// that folder shows up next to the one it came from without anyone adding it by hand.
///
/// <para>Detection is <see cref="GitWorktreeScanner"/> (git's own files, no <c>git</c> process)
/// on a 5 s timer, off the UI thread and behind <see cref="PathAvailability.DirectoryExistsFast"/>
/// — a workspace on a disconnected share must not stall the sidebar. Only the display is
/// nested: <see cref="Workspaces"/> keeps its flat order, which is what the CLI's group
/// indexes and the stored rows refer to.</para>
/// </summary>
public partial class MainWindowViewModel
{
    private DispatcherTimer? _worktreeTimer;
    private bool _worktreeRescan;

    /// <summary>Start the worktree detection (App, once the window exists).</summary>
    public void StartWorktreeMonitor()
    {
        if (_worktreeTimer is not null) return;
        Workspaces.CollectionChanged += (_, _) => _ = RefreshWorktreesAsync();
        // A tab picked, added or closed moves the "you are here" mark and the SESSIONS chips.
        ActiveTerminalChanged += RefreshTreeMarks;
        _worktreeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _worktreeTimer.Tick += (_, _) => _ = RefreshWorktreesAsync();
        _worktreeTimer.Start();
        _ = RefreshWorktreesAsync();
    }

    public void StopWorktreeMonitor()
    {
        _worktreeTimer?.Stop();
        _worktreeTimer = null;
    }

    /// <summary>
    /// Scan every workspace folder on the pool, then apply on the UI thread. A request during a
    /// scan asks for one more pass and gets the running task — so a caller that awaits (the CLI's
    /// <c>worktree open</c>) sees the state after its own change, not the pass already under way.
    /// </summary>
    public Task RefreshWorktreesAsync()
    {
        if (_worktreeScan is { IsCompleted: false } running)
        {
            _worktreeRescan = true;
            return running;
        }
        return _worktreeScan = ScanWorktreesAsync();
    }

    private Task? _worktreeScan;

    private async Task ScanWorktreesAsync()
    {
        try
        {
            do
            {
                _worktreeRescan = false;
                var paths = Workspaces.Select(w => w.DirectoryPath).Distinct(PathComparer).ToList();
                var sets = await Task.Run(() =>
                {
                    var found = new Dictionary<string, GitWorktreeSet?>(PathComparer);
                    foreach (var p in paths)
                        found[p] = PathAvailability.DirectoryExistsFast(p) ? GitWorktreeScanner.Scan(p) : null;
                    return found;
                });
                ApplyWorktrees(sets);
            } while (_worktreeRescan);
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Worktrees] refresh failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Nest and list from scan results — the rule is ZeroCommon's <see cref="WorktreeNesting"/>; this only projects it.</summary>
    internal void ApplyWorktrees(IReadOnlyDictionary<string, GitWorktreeSet?> sets)
    {
        _treeSets = sets;
        var workspaces = Workspaces.ToList();
        var rows = WorktreeNesting.Plan(workspaces.Select(w => w.DirectoryPath).ToList(),
            p => sets.TryGetValue(p, out var s) ? s : null);
        for (var i = 0; i < workspaces.Count; i++)
        {
            var ws = workspaces[i];
            ws.BranchLabel = rows[i].Branch;
            ws.IsNested = rows[i].IsNested;
            SyncEntries(ws, rows[i].Children, sets);
        }
        // A tree that appeared in this scan may be where a terminal's agent already is.
        UpdateTabTrees();
        RefreshTreeMarks();
    }

    private void SyncEntries(WorkspaceViewModel host, IReadOnlyList<GitWorktreeInfo> trees,
        IReadOnlyDictionary<string, GitWorktreeSet?> sets)
    {
        // A tree is open when a workspace's own tree resolves to the same folder (git's recorded
        // path and the workspace's typed path can differ by a link); the typed path is the fallback.
        WorkspaceViewModel? Opened(GitWorktreeInfo tree) =>
            Workspaces.FirstOrDefault(w =>
                sets.TryGetValue(w.DirectoryPath, out var s) && s?.Self is { } self
                    ? GitWorktreeScanner.SamePath(self.Real, tree.Real)
                    : GitWorktreeScanner.SameFolder(w.DirectoryPath, tree.Path));

        var same = host.Worktrees.Count == trees.Count
                   && host.Worktrees.Select(e => e.Path).SequenceEqual(trees.Select(t => t.Path), PathComparer);
        if (same)
        {
            for (var i = 0; i < trees.Count; i++) host.Worktrees[i].Update(trees[i], Opened(trees[i]));
            return;
        }

        var before = host.Worktrees.Count;
        host.Worktrees.Clear();
        foreach (var t in trees)
            host.Worktrees.Add(new WorktreeEntryViewModel(t, Opened(t), GoToWorktree, OpenWorktree, RemoveWorkspace, OpenFolder, CopyText, host.DirectoryPath)
                { OpenTurnsRequested = OpenWorktreeTurns });
        host.RaiseWorktreesChanged();
        if (trees.Count != before)
            AppLogger.Log($"[Worktrees] '{host.DisplayName}': {trees.Count} other worktree(s) — {string.Join(", ", trees.Select(t => t.Label))}");
    }

    /// <summary>
    /// A click on a worktree's row: go to a terminal working in that tree — a second click goes
    /// to the next one — and only when no terminal works there open it as a workspace. Opening a
    /// new, empty workspace for a tree the person's agent was already working in is what this replaced.
    /// </summary>
    public void GoToWorktree(WorktreeEntryViewModel entry)
    {
        var here = TerminalsIn(entry.Real);
        if (here.Count == 0)
        {
            OpenWorktree(entry);
            return;
        }
        Page = AppPage.Terminals;
        var at = here.IndexOf(ActiveWorkspace?.ActiveTab!);
        SelectTab(here[(at + 1) % here.Count]);
    }

    /// <summary>Switch to a worktree's own workspace: the one it is open as, else open it as one (nested under its repository's row).</summary>
    public void OpenWorktree(WorktreeEntryViewModel entry)
    {
        Page = AppPage.Terminals;
        if (entry.Workspace is { } ws && Workspaces.Contains(ws))
        {
            ActiveWorkspace = ws;
            return;
        }
        if (!PathAvailability.DirectoryExistsFast(entry.Path))
        {
            StatusText = $"Worktree folder is not reachable: {entry.Path}";
            return;
        }
        var opened = AddWorkspace(entry.Path, entry.SuggestedName);
        entry.Workspace = opened;
        AppLogger.Log($"[Worktrees] opened worktree '{entry.Label}' as workspace '{opened.DisplayName}' -> {entry.Path}");
        _ = RefreshWorktreesAsync();
    }

    /// <summary>The Avalonia-only <c>worktree list|open</c> CLI verb.</summary>
    public async Task<string> WorktreeCommandAsync(string verb, string arg)
    {
        await RefreshWorktreesAsync();
        switch (verb)
        {
            case "list" or "":
                return WorktreeListJson();
            case "open":
            {
                var entries = Workspaces.SelectMany(w => w.Worktrees).ToList();
                var entry = entries.FirstOrDefault(e => GitWorktreeScanner.SameFolder(e.Path, SafeFull(arg)))
                            ?? entries.FirstOrDefault(e => string.Equals(e.Label, arg, StringComparison.OrdinalIgnoreCase))
                            ?? entries.FirstOrDefault(e => e.Label.StartsWith(arg + " ", StringComparison.OrdinalIgnoreCase));
                if (arg.Length == 0 || entry is null)
                    return CliIpcProtocol.ErrorJson($"no detected worktree '{arg}' — see 'worktree list'");
                OpenWorktree(entry);
                await RefreshWorktreesAsync();
                var ws = ActiveWorkspace;
                var o = new JsonObject
                {
                    ["ok"] = true,
                    ["workspace"] = ws?.DisplayName,
                    ["path"] = ws?.DirectoryPath,
                    ["group_index"] = ws is null ? -1 : Workspaces.IndexOf(ws),
                    ["nested"] = ws?.IsNested ?? false,
                };
                return o.ToJsonString();
            }
            case "close":
            {
                // Closes the workspace a worktree is open as (its terminals end); the folder stays.
                var entry = Workspaces.SelectMany(w => w.Worktrees).FirstOrDefault(e => e.Workspace is not null
                    && (GitWorktreeScanner.SameFolder(e.Path, SafeFull(arg))
                        || string.Equals(e.Label, arg, StringComparison.OrdinalIgnoreCase)));
                if (arg.Length == 0 || entry?.Workspace is not { } ws)
                    return CliIpcProtocol.ErrorJson($"no open worktree workspace '{arg}' — see 'worktree list'");
                var name = ws.DisplayName;
                RemoveWorkspace(ws);
                await RefreshWorktreesAsync();
                return new JsonObject { ["ok"] = true, ["closed"] = name, ["path"] = entry.Path }.ToJsonString();
            }
            default:
                return CliIpcProtocol.ErrorJson($"unknown worktree verb '{verb}'. Use: list, open <path|branch>, close <path|branch>");
        }
    }

    private static string SafeFull(string path)
    {
        try { return path.Length == 0 ? "" : GitWorktreeScanner.Normalize(path); }
        catch { return path; }
    }

    private string WorktreeListJson()
    {
        var rows = new JsonArray();
        for (var g = 0; g < Workspaces.Count; g++)
        {
            var ws = Workspaces[g];
            var host = ws.IsNested
                ? Workspaces.FirstOrDefault(h => h.Worktrees.Any(e => ReferenceEquals(e.Workspace, ws)))
                : null;
            var trees = new JsonArray();
            foreach (var e in ws.Worktrees)
                trees.Add(new JsonObject
                {
                    ["path"] = e.Path,
                    ["label"] = e.Label,
                    ["main"] = e.IsMain,
                    ["workspace"] = e.Workspace?.DisplayName,
                    ["current"] = e.IsCurrent,
                    ["terminals"] = TerminalNames(e.Real),
                });
            rows.Add(new JsonObject
            {
                ["group_index"] = g,
                ["workspace"] = ws.DisplayName,
                ["path"] = ws.DirectoryPath,
                ["branch"] = ws.BranchLabel.Length == 0 ? null : ws.BranchLabel,
                ["nested_under"] = host?.DisplayName,
                ["active"] = ReferenceEquals(ws, ActiveWorkspace),
                // Where the focused terminal works, and which terminals work in this row's own tree
                // — a tab whose agent moved to a worktree is listed under that worktree instead.
                ["current"] = ws.IsCurrentTree,
                ["terminals"] = OwnTree(ws) is { } own
                    ? TerminalNames(own)
                    : new JsonArray(ws.Tabs.Select(t => (JsonNode?)JsonValue.Create($"{ws.DisplayName}/{t.Title}")).ToArray()),
                ["worktrees"] = trees,
            });
        }
        return new JsonObject { ["ok"] = true, ["workspaces"] = rows }.ToJsonString();
    }

    private JsonArray TerminalNames(string tree) =>
        tree.Length == 0
            ? new JsonArray()
            : new JsonArray(TabsIn(tree).Select(p => (JsonNode?)JsonValue.Create($"{p.Workspace.DisplayName}/{p.Tab.Title}")).ToArray());
}
