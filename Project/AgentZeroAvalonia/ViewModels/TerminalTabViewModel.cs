using Agent.Common.Agents;
using Agent.Common.Data.Entities;
using Agent.Common.Module;
using Agent.Common.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// One terminal tab (M0035). The WPF <c>ConsoleTabInfo</c> as a view model: it is the
/// <see cref="IConsoleTabInfo"/> the CLI catalog and the actor binding read, and it
/// carries no view type — the view keeps the control keyed by this object.
/// </summary>
public partial class TerminalTabViewModel : ObservableObject, IConsoleTabInfo, IAgentSessionMemory
{
    [ObservableProperty] private string _title;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isTerminalStarted;
    [ObservableProperty] private string _healthText = "";
    [ObservableProperty] private XtermTerminalSession? _session;

    /// <summary>
    /// Shown in its own window rather than its pane. The tab stays in the pane's layout (so
    /// docking returns it there, and the saved layout does not change); not persisted — a
    /// restart brings every tab back docked.
    /// </summary>
    [ObservableProperty] private bool _isFloating;

    // ── which working tree the tab's agent is in ─────────────────────────────

    /// <summary>
    /// The git worktree the agent in this tab moved to, when that is not the workspace's own
    /// tree (ZeroCommon <see cref="Agent.Common.Workspace.WorktreeAffiliation"/>); null at home.
    /// Live only — read from the agent's reported cwd on every detection pass, never stored.
    /// </summary>
    public Agent.Common.Workspace.GitWorktreeInfo? Tree { get; private set; }

    /// <summary>The away tree's label (its branch); "" while the tab is at home.</summary>
    [ObservableProperty] private string _treeLabel = "";

    /// <summary>The one tab the window is on — the active workspace's active tab. <see cref="IsActive"/> is per workspace.</summary>
    [ObservableProperty] private bool _isFocused;

    public bool IsAway => Tree is not null;

    /// <summary>The agent's cwd as last reported, to notice a move before the next worktree scan.</summary>
    internal string? AgentFolder { get; set; }

    /// <summary>Passes in a row without a reported cwd — a status file caught mid-write must not send the tab home.</summary>
    internal int TreeMisses { get; set; }

    /// <summary>Set the away tree; true when the tab changed trees.</summary>
    internal bool SetTree(Agent.Common.Workspace.GitWorktreeInfo? tree)
    {
        var same = tree is null ? Tree is null
            : Tree is not null && Agent.Common.Workspace.GitWorktreeScanner.SamePath(tree.Real, Tree.Real);
        Tree = tree;
        TreeLabel = tree?.Label ?? "";
        return !same;
    }

    public int CliDefinitionId { get; }

    /// <summary>The definition this tab launches; null when it was persisted with an id that no longer exists.</summary>
    public CliDefinition? Definition { get; }

    /// <summary>Set by the view once the PTY is spawned; the restart path relaunches it.</summary>
    public TerminalLaunchSpec? LaunchSpec { get; set; }

    /// <summary>The session id last handed to the actors, so a restart binds a fresh one (WPF <c>LastBoundSessionId</c>).</summary>
    public string? LastBoundSessionId { get; set; }

    /// <summary>
    /// The agent conversations this tab ran, newest first (<see cref="TabSessionMemory"/>) —
    /// persisted with the tab so its next start can offer "this tab's last session".
    /// </summary>
    public string? AgentSessions { get; set; }

    /// <summary>
    /// The agent conversation this tab has open right now, or null. Known from the moment a resume is
    /// chosen (before the agent's live status names it) so that a second tab starting seconds later
    /// is not offered the same conversation: two agents on one transcript write over each other.
    /// </summary>
    public string? OpenSessionId { get; private set; }

    /// <summary>Whether the agent's live status has named <see cref="OpenSessionId"/> — only then does its silence mean the agent left.</summary>
    private bool _openSessionConfirmed;

    public void SetOpenSession(string? id, bool confirmed)
    {
        OpenSessionId = id;
        _openSessionConfirmed = id is not null && confirmed;
    }

    /// <summary>One detection pass's word on the tab's conversation: a named one is the open one; none after a named one means the agent exited.</summary>
    public void ObserveLiveSession(string? id)
    {
        if (id is not null) SetOpenSession(id, confirmed: true);
        else if (_openSessionConfirmed) SetOpenSession(null, confirmed: false);
    }

    /// <summary>Record <paramref name="session"/> as this tab's newest; true when that changed what is stored.</summary>
    public bool RememberSession(AgentSessionRef session)
    {
        if (TabSessionMemory.Push(AgentSessions, session) is not { } next) return false;
        AgentSessions = next;
        return true;
    }

    /// <summary>Owner callbacks — the tab strip binds to the commands, the owner does the work.</summary>
    public Action<TerminalTabViewModel>? ActivateRequested { get; set; }
    public Action<TerminalTabViewModel>? CloseRequested { get; set; }

    public TerminalTabViewModel(string title, int cliDefinitionId, CliDefinition? definition)
    {
        _title = title;
        CliDefinitionId = cliDefinitionId;
        Definition = definition;
    }

    ITerminalSession? IConsoleTabInfo.Session => Session;

    [RelayCommand] private void Activate() => ActivateRequested?.Invoke(this);
    [RelayCommand] private void Close() => CloseRequested?.Invoke(this);
}
