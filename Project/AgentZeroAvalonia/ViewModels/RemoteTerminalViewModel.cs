using System.Collections.ObjectModel;
using System.Text.Json;
using Agent.Common.Chat;
using Agent.Common.Cluster;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// The main area's view of one REMOTE terminal (a cluster client's tab), in place of the local terminals: its screen
/// (read every second while shown), a line to type, the keys an agent needs, approval choices, ✕ close — and the
/// ＋ form that opens a new terminal on a client (a workspace of that client, one of its CLI definitions). The screen
/// is the client's rendered text, not a live xterm stream: it is read, not mirrored.
/// </summary>
public sealed partial class RemoteTerminalViewModel : ObservableObject
{
    private readonly RemoteSpaceViewModel _space;
    private DispatcherTimer? _timer;
    private bool _reading;

    public RemoteTerminalViewModel(RemoteSpaceViewModel space) => _space = space;

    private ClusterNode? Node => _space.Node;

    [ObservableProperty] private RemoteTabItem? _tab;
    [ObservableProperty] private string _screenText = "";
    [ObservableProperty] private string _inputText = "";
    [ObservableProperty] private string _error = "";

    // ── the ＋ form ──
    [ObservableProperty] private bool _isNewMode;
    [ObservableProperty] private RemoteNodeItem? _newNode;
    [ObservableProperty] private string? _newWorkspace;
    [ObservableProperty] private ChatDefinition? _newDefinition;
    [ObservableProperty] private bool _busy;
    public ObservableCollection<string> NewWorkspaces { get; } = new();
    public ObservableCollection<ChatDefinition> NewDefinitions { get; } = new();

    // ── rename (right-click → Rename… or ✎ in the banner) ──
    [ObservableProperty] private bool _isRenameMode;
    [ObservableProperty] private string _renameText = "";

    public bool HasTab => Tab is not null && !IsNewMode;
    public bool HasError => Error.Length > 0;
    public bool IsEmpty => Tab is null && !IsNewMode;
    public string Header => Tab is { } t ? $"{t.Workspace} / {t.Title}" : "";
    public string NodeLabel => Tab?.NodeName ?? NewNode?.Name ?? "";
    public string StateLabel => Tab is { } t ? (t.StateLabel.Length > 0 ? t.StateLabel : t.State) : "";

    partial void OnTabChanged(RemoteTabItem? value) => RaiseShape();
    partial void OnIsNewModeChanged(bool value) => RaiseShape();
    partial void OnNewNodeChanged(RemoteNodeItem? value) => RaiseShape();
    partial void OnErrorChanged(string value) => OnPropertyChanged(nameof(HasError));

    private void RaiseShape()
    {
        OnPropertyChanged(nameof(HasTab));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(NodeLabel));
        OnPropertyChanged(nameof(StateLabel));
    }

    /// <summary>Show this remote tab with its name box open.</summary>
    public void ShowRename(RemoteTabItem tab)
    {
        Show(tab);
        StartRename();
    }

    /// <summary>✎ — the name box, filled with the current name.</summary>
    [RelayCommand]
    private void StartRename()
    {
        if (Tab is not { } t) return;
        RenameText = t.Title;
        IsRenameMode = true;
    }

    [RelayCommand]
    private void CancelRename()
    {
        IsRenameMode = false;
        Error = "";
    }

    /// <summary>
    /// Rename the tab on its PC. The client checks the name (empty, taken in that workspace); a client from before
    /// 2026-12-20 does not know the command and is named as the one to update.
    /// </summary>
    [RelayCommand]
    private async Task CommitRename()
    {
        if (Tab is not { } tab || Node is not { } node) return;
        var name = RenameText.Trim();
        if (name.Length == 0) { Error = "a tab needs a name"; return; }
        if (name == tab.Title) { IsRenameMode = false; return; }
        Busy = true;
        try
        {
            var reply = await node.AskAsync(tab.NodeId, ClusterCommandKinds.Rename, tab.Uid, name);
            if (!reply.Ok)
            {
                Error = ClusterCommandKinds.Explain(ClusterCommandKinds.Rename, reply.Error, tab.NodeName);
                return;
            }
            Error = "";
            IsRenameMode = false;
            await _space.RefreshAsync();   // the sidebar and the banner read the new name from the client's list
            OnPropertyChanged(nameof(Header));
        }
        finally { Busy = false; }
    }

    /// <summary>Show this remote tab.</summary>
    public void Show(RemoteTabItem tab)
    {
        IsNewMode = false;
        IsRenameMode = false;
        Error = "";
        if (!ReferenceEquals(Tab, tab)) ScreenText = "";
        Tab = tab;
        _space.Current = tab;
        _ = ReadAsync();
    }

    /// <summary>Open the ＋ form for a node.</summary>
    public void ShowNew(RemoteNodeItem node)
    {
        NewNode = node;
        IsRenameMode = false;
        IsNewMode = true;
        Error = "";
        NewWorkspaces.Clear();
        foreach (var w in node.Workspaces) NewWorkspaces.Add(w.Name);
        NewWorkspace = Tab is { } t && t.NodeId == node.NodeId ? t.Workspace : NewWorkspaces.FirstOrDefault();
        NewDefinitions.Clear();
        foreach (var d in node.Definitions) NewDefinitions.Add(d);
        NewDefinition = NewDefinitions.FirstOrDefault();
        if (NewWorkspaces.Count == 0) Error = $"{node.Name} has no workspace — add one on that PC first";
        else if (NewDefinitions.Count == 0) Error = $"{node.Name} has not said what it can run yet — try again in a moment";
    }

    /// <summary>Shown: read the screen every second; hidden: nothing polls.</summary>
    public void PageShown(bool visible)
    {
        if (!visible) { _timer?.Stop(); return; }
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += async (_, _) => await ReadAsync();
        }
        _timer.Start();
        OnPropertyChanged(nameof(StateLabel));
        _ = ReadAsync();
    }

    private async Task ReadAsync()
    {
        if (_reading || IsNewMode || Tab is not { } tab || Node is not { } node) return;
        _reading = true;
        try
        {
            OnPropertyChanged(nameof(StateLabel));
            OnPropertyChanged(nameof(Header));
            if (!tab.Started) { ScreenText = "(this terminal has not started on that PC)"; return; }
            var reply = await node.AskAsync(tab.NodeId, ClusterCommandKinds.Screen, tab.Uid, timeout: TimeSpan.FromSeconds(4));
            if (!ReferenceEquals(Tab, tab)) return;
            if (reply is { Ok: true, Json: { } j })
            {
                var text = JsonSerializer.Deserialize<string>(j) ?? "";
                if (text != ScreenText) ScreenText = text;
                if (Error.Length > 0 && Error.StartsWith("read:", StringComparison.Ordinal)) Error = "";
            }
            else Error = "read: " + (reply.Error ?? "no answer");
        }
        finally { _reading = false; }
    }

    private async Task<ClusterReply?> AskAsync(string kind, string arg = "")
    {
        if (Tab is not { } tab || Node is not { } node) return null;
        var reply = await node.AskAsync(tab.NodeId, kind, tab.Uid, arg);
        Error = reply.Ok ? "" : reply.Error ?? "no answer";
        return reply;
    }

    [RelayCommand]
    private async Task Send()
    {
        if (InputText.Length == 0) return;
        var reply = await AskAsync(ClusterCommandKinds.Send, InputText);
        if (reply is { Ok: true }) InputText = "";
        await Task.Delay(300);
        await ReadAsync();
    }

    [RelayCommand]
    private async Task Key(string key)
    {
        await AskAsync(ClusterCommandKinds.Key, key);
        await Task.Delay(200);
        await ReadAsync();
    }

    [RelayCommand]
    private async Task Choose(string option)
    {
        await AskAsync(ClusterCommandKinds.Choose, option);
        await Task.Delay(300);
        await ReadAsync();
    }

    [RelayCommand] private Task Refresh() => ReadAsync();

    /// <summary>✕ — close this terminal on the client.</summary>
    [RelayCommand]
    private async Task CloseTab()
    {
        if (Tab is not { } tab) return;
        var reply = await AskAsync(ClusterCommandKinds.Close);
        if (reply is not { Ok: true }) return;
        Tab = null;
        _space.Current = null;
        ScreenText = "";
        await _space.RefreshAsync();
        // Stay on that node: the ＋ form is the natural next step.
        if (_space.FindNode(tab.NodeId) is { } node) ShowNew(node);
    }

    /// <summary>＋ for the node of the tab shown.</summary>
    [RelayCommand]
    private void NewOnThisNode()
    {
        if (Tab is { } t && _space.FindNode(t.NodeId) is { } node) ShowNew(node);
    }

    [RelayCommand]
    private void CancelNew()
    {
        IsNewMode = false;
        Error = "";
    }

    /// <summary>Open the chosen definition in the chosen workspace on the node, then show it.</summary>
    [RelayCommand]
    private async Task OpenNew()
    {
        if (NewNode is not { } node || Node is not { } cluster || NewWorkspace is not { } ws || NewDefinition is not { } def) return;
        Busy = true;
        try
        {
            var reply = await cluster.AskAsync(node.NodeId, ClusterCommandKinds.NewTab, arg: new NewTabArg(ws, def.Id).ToJson(),
                timeout: TimeSpan.FromSeconds(20));
            if (reply is not { Ok: true, Json: { } j })
            {
                Error = reply.Error ?? "the tab could not be opened";
                return;
            }
            var uid = JsonDocument.Parse(j).RootElement.GetProperty("uid").GetString() ?? "";
            await _space.RefreshAsync();
            if (_space.Find(node.NodeId, uid) is { } tab) Show(tab);
            else Error = "opened — it shows up in REMOTESPACE in a moment";
        }
        finally { Busy = false; }
    }
}
