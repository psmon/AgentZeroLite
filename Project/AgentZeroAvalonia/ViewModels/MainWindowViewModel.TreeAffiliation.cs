using System.Collections.ObjectModel;
using Agent.Common;
using Agent.Common.Workspace;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// One working tree's terminals in the sidebar's SESSIONS chips: the repository's main tree,
/// then each worktree that has a terminal. A tab is filed under the tree its agent works in,
/// not under the workspace it was opened in.
/// </summary>
public sealed partial class SessionGroupViewModel : ObservableObject
{
    public SessionGroupViewModel(string key) => Key = key;

    /// <summary>The tree's resolved folder ("" for a workspace that is not a git working tree).</summary>
    public string Key { get; }

    [ObservableProperty] private string _label = "";

    /// <summary>Off while the workspace has a single group — the chips then look as they always did.</summary>
    [ObservableProperty] private bool _showLabel;

    /// <summary>The focused terminal is one of this group's.</summary>
    [ObservableProperty] private bool _isCurrent;

    public ObservableCollection<TerminalTabViewModel> Tabs { get; } = new();
}

/// <summary>
/// Which working tree each terminal belongs to, and the sidebar marks that follow from it.
///
/// <para>A tab lives in the workspace it was opened in — its pane, its CLI index and its stored
/// row do not move. What moves is the agent: Claude Code asked to work in a worktree switches
/// its session to <c>.claude/worktrees/&lt;name&gt;</c> and reports that folder as its cwd. Measured:
/// the sidebar then listed the new worktree under the workspace while the terminal still read as
/// the main tree's, and a click on the worktree opened a second, empty workspace on the folder
/// the agent was already working in. So the tab's tree is read from the agent's reported cwd
/// (the tracker's <see cref="Agent.Common.Agents.AgentSessionRef.Cwd"/> — Claude's status file;
/// a Codex thread's cwd is fixed when it starts) on every detection pass, and the "you are here"
/// mark, the worktree row's click and the SESSIONS chips go by that.</para>
///
/// <para>The rule is ZeroCommon's <see cref="WorktreeAffiliation"/>; nothing here is stored.</para>
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The last worktree scan, per workspace folder.</summary>
    private IReadOnlyDictionary<string, GitWorktreeSet?> _treeSets = new Dictionary<string, GitWorktreeSet?>();

    /// <summary>Passes (1.5 s each) a tab keeps its tree with no cwd reported — a status file read mid-write, a pid lookup that is throttled.</summary>
    private const int TreeMissLimit = 4;

    /// <summary>
    /// Passes a new tree must be reported in a row before the tab moves. Claude's transcript cwd follows a
    /// Bash <c>cd</c>, so a short visit to a worktree (or a subfolder walk) is not a move.
    /// </summary>
    private const int TreeSettlePasses = 2;

    /// <summary>The SESSIONS chips: the active workspace's repository, one group per tree that has a terminal.</summary>
    public ObservableCollection<SessionGroupViewModel> SessionGroups { get; } = new();

    [ObservableProperty] private string _sessionsHeader = "SESSIONS";

    /// <summary>A tab's agent moved to another tree (or came home) — the view redraws that tab's caption.</summary>
    public event Action<TerminalTabViewModel>? TabTreeChanged;

    private GitWorktreeSet? SetOf(WorkspaceViewModel ws) =>
        _treeSets.TryGetValue(ws.DirectoryPath, out var set) ? set : null;

    /// <summary>The workspace's own tree, resolved; null when its folder is not a working tree root (or not scanned yet).</summary>
    private string? OwnTree(WorkspaceViewModel ws) => SetOf(ws)?.Self?.Real;

    /// <summary>The tree a tab works in: where its agent went, else its workspace's own.</summary>
    private string? TreeOf(WorkspaceViewModel ws, TerminalTabViewModel tab) => tab.Tree?.Real ?? OwnTree(ws);

    /// <summary>The name of the working tree a tab works in — the worktree its agent moved to, else the workspace's own; null outside a repository.</summary>
    public string? TreeNameOf(WorkspaceViewModel ws, TerminalTabViewModel tab) => tab.Tree?.Label ?? SetOf(ws)?.Self?.Label;

    private IEnumerable<(WorkspaceViewModel Workspace, TerminalTabViewModel Tab)> TabsIn(string tree) =>
        from ws in Workspaces
        from tab in ws.Tabs
        where TreeOf(ws, tab) is { } real && GitWorktreeScanner.SamePath(real, tree)
        select (ws, tab);

    /// <summary>The terminals working in a tree, in workspace then tab order.</summary>
    internal List<TerminalTabViewModel> TerminalsIn(string tree) =>
        tree.Length == 0 ? new() : TabsIn(tree).Select(p => p.Tab).ToList();

    /// <summary>
    /// Re-read every started tab's tree from its agent's reported cwd. True when a tab changed
    /// trees. A cwd seen for the first time also asks for a worktree scan: the tree the agent
    /// just made is not in the 5 s scan yet, and until it is the cwd resolves to the tree around it.
    /// </summary>
    internal bool UpdateTabTrees()
    {
        var changed = false;
        var rescan = false;
        for (var g = 0; g < Workspaces.Count; g++)
        {
            var ws = Workspaces[g];
            for (var t = 0; t < ws.Tabs.Count; t++)
            {
                var tab = ws.Tabs[t];
                // The tracker's rows are indexed as of its last pass; a tab closed since then
                // shifts them, so the row has to be this tab's.
                var state = tab.IsTerminalStarted ? _agentTracker.Lookup(g, t) : null;
                var session = state is not null && state.Title == tab.Title ? state.Session : null;
                // Claude: the transcript's cwd only (§4 of worktree-detection-signals.md) — the status file's
                // cwd stays on the main tree after a path or `cd` entry, and two sources would disagree per
                // OS/version. Codex: its newest turn's cwd, as before.
                var isClaude = session?.Agent == "claude";
                var folder = isClaude ? session!.WorkFolder : session?.Cwd;

                if (folder is null && tab.IsAway && tab.IsTerminalStarted && ++tab.TreeMisses < TreeMissLimit) continue;
                tab.TreeMisses = 0;

                if (!string.Equals(folder, tab.AgentFolder, StringComparison.Ordinal))
                {
                    tab.AgentFolder = folder;
                    rescan |= folder is not null;
                }

                var candidate = isClaude
                    ? WorktreeAffiliation.ClaudeAwayTree(SetOf(ws), folder)
                    : WorktreeAffiliation.AwayTree(SetOf(ws), folder);
                // A closed tab or one with no agent goes home at once; a move reported by the agent waits a pass.
                if (session is not null && !tab.Settle(candidate, TreeSettlePasses)) continue;
                if (session is null) tab.ClearPendingTree();
                if (!tab.SetTree(candidate)) continue;
                changed = true;
                AppLogger.Log(tab.Tree is { } tree
                    ? $"[Worktrees] {ws.DisplayName}/{tab.Title} works in worktree '{tree.Label}' -> {tree.Path}"
                    : $"[Worktrees] {ws.DisplayName}/{tab.Title} is back in its workspace's tree");
                TabTreeChanged?.Invoke(tab);
            }
        }
        if (rescan) _ = RefreshWorktreesAsync();
        return changed;
    }

    /// <summary>
    /// Every mark that says where the focused terminal works: the row of its tree (a workspace
    /// row or a worktree's sub-row), the quieter mark on the repository row above a worktree, the
    /// terminals counted on each worktree row, and the SESSIONS chips. Cheap; run after a switch,
    /// after a scan, and when a tab changed trees.
    /// </summary>
    internal void RefreshTreeMarks()
    {
        var active = ActiveWorkspace;
        var focused = active?.ActiveTab;
        var activeTree = active is null ? null : focused is null ? OwnTree(active) : TreeOf(active, focused);

        foreach (var ws in Workspaces)
        {
            foreach (var tab in ws.Tabs) tab.IsFocused = ReferenceEquals(tab, focused);

            // A workspace that is not a working tree has no tree to compare: it is current when it is active.
            ws.IsCurrentTree = activeTree is null
                ? ReferenceEquals(ws, active)
                : OwnTree(ws) is { } own && GitWorktreeScanner.SamePath(own, activeTree);

            foreach (var entry in ws.Worktrees)
            {
                entry.IsCurrent = activeTree is not null && GitWorktreeScanner.SamePath(entry.Real, activeTree);
                entry.SetTerminals(entry.Real.Length == 0
                    ? Array.Empty<string>()
                    : TabsIn(entry.Real).Select(p => $"{p.Workspace.DisplayName}/{p.Tab.Title}").ToList());
            }
            ws.HoldsActiveWorktree = !ws.IsCurrentTree && ws.Worktrees.Any(e => e.IsCurrent);
        }
        SyncSessionGroups(active, activeTree);
    }

    /// <summary>
    /// A click on a workspace's row. On the row that is already active while its focused terminal
    /// works in a worktree, it goes to a terminal that is in the row's own tree — the row and its
    /// worktree sub-rows are then the same kind of choice: "show me a terminal working here".
    /// </summary>
    private void ActivateWorkspaceRow(WorkspaceViewModel ws)
    {
        if (Page == AppPage.RemoteTerminal) Page = AppPage.Terminals;   // a local workspace leaves the remote view
        if (ReferenceEquals(ActiveWorkspace, ws) && ws.ActiveTab is { IsAway: true }
            && ws.Tabs.FirstOrDefault(t => !t.IsAway) is { } home)
        {
            SelectTab(home);
            return;
        }
        ActiveWorkspace = ws;
    }

    /// <summary>The row that hosts a workspace's repository in the sidebar (itself, unless it is nested).</summary>
    private WorkspaceViewModel HostOf(WorkspaceViewModel ws) =>
        ws.IsNested
            ? Workspaces.FirstOrDefault(h => h.Worktrees.Any(e => ReferenceEquals(e.Workspace, ws))) ?? ws
            : ws;

    private void SyncSessionGroups(WorkspaceViewModel? active, string? activeTree)
    {
        var wanted = new List<(string Key, string Label, List<TerminalTabViewModel> Tabs)>();
        var header = "SESSIONS";
        if (active is not null)
        {
            var host = HostOf(active);
            header = $"SESSIONS · {host.DisplayName}";
            var members = new List<WorkspaceViewModel> { host };
            members.AddRange(host.Worktrees.Select(e => e.Workspace).OfType<WorkspaceViewModel>()
                .Where(w => Workspaces.Contains(w) && !members.Contains(w)));

            if (OwnTree(host) is not { } own)
            {
                wanted.Add(("", "", host.Tabs.ToList()));
            }
            else
            {
                wanted.Add((own, host.HasBranchLabel ? host.BranchLabel : host.DisplayName, new()));
                foreach (var entry in host.Worktrees.Where(e => e.Real.Length > 0))
                    wanted.Add((entry.Real, entry.Label, new()));
                foreach (var ws in members)
                    foreach (var tab in ws.Tabs)
                    {
                        var tree = TreeOf(ws, tab);
                        var at = tree is null ? -1 : wanted.FindIndex(w => GitWorktreeScanner.SamePath(w.Key, tree));
                        // A tree the scan has not listed yet: keep the tab with the main tree's until it has.
                        wanted[Math.Max(at, 0)].Tabs.Add(tab);
                    }
                wanted.RemoveAll(w => w.Tabs.Count == 0);
            }
        }
        SessionsHeader = header;

        // Labels show as soon as the tabs are in more than one tree — or all in a tree that is
        // not the workspace's own, where an unlabelled row would read as "the main tree".
        var labelled = wanted.Count > 1
                       || (wanted.Count == 1 && active is not null && wanted[0].Key.Length > 0
                           && OwnTree(HostOf(active)) is { } hostTree && !GitWorktreeScanner.SamePath(wanted[0].Key, hostTree));

        if (!SessionGroups.Select(g => g.Key).SequenceEqual(wanted.Select(w => w.Key)))
        {
            SessionGroups.Clear();
            foreach (var w in wanted) SessionGroups.Add(new SessionGroupViewModel(w.Key));
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            var group = SessionGroups[i];
            group.Label = wanted[i].Label;
            group.ShowLabel = labelled;
            group.IsCurrent = activeTree is not null && wanted[i].Key.Length > 0 && GitWorktreeScanner.SamePath(wanted[i].Key, activeTree);
            if (group.Tabs.SequenceEqual(wanted[i].Tabs)) continue;
            group.Tabs.Clear();
            foreach (var tab in wanted[i].Tabs) group.Tabs.Add(tab);
        }
    }
}
