using System.Collections.ObjectModel;
using System.Text.Json;
using Agent.Common;
using Agent.Common.Chat;
using Agent.Common.Cluster;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>A terminal on a cluster client, as the server's sidebar and ACTIVE SESSIONS show it.</summary>
public sealed partial class RemoteTabItem : ObservableObject
{
    private readonly Action<RemoteTabItem> _go;
    private readonly Action<RemoteTabItem>? _rename;

    public RemoteTabItem(string nodeId, string nodeName, ChatTab tab, Action<RemoteTabItem> go, Action<RemoteTabItem>? rename = null)
    {
        NodeId = nodeId;
        NodeName = nodeName;
        Uid = tab.Uid;
        _go = go;
        _rename = rename;
        Apply(tab);
    }

    public string NodeId { get; }
    public string NodeName { get; }
    public string Uid { get; }

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _workspace = "";
    [ObservableProperty] private string _definition = "";
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private bool _started;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _stateLabel = "";
    [ObservableProperty] private IBrush _stateBrush = Brushes.Gray;
    [ObservableProperty] private bool _needsAttention;

    /// <summary>The second line in ACTIVE SESSIONS — where it runs, marked as remote.</summary>
    public string Where => $"🔗 {NodeName} · {Workspace}";
    public string Tip => $"Remote — {NodeName} / {Workspace} / {Title} ({Definition}) — {(StateLabel.Length > 0 ? StateLabel : State)}";
    public bool HasStateLabel => StateLabel.Length > 0;

    [RelayCommand] private void Go() => _go(this);

    /// <summary>Right-click → Rename… (the remote terminal view opens with the name box).</summary>
    [RelayCommand] private void Rename() => _rename?.Invoke(this);

    public void Apply(ChatTab t)
    {
        Title = t.Title;
        Workspace = t.Workspace;
        Definition = t.Definition;
        State = t.State;
        Started = t.Started;
        var (brush, label) = Visual(t.Started ? t.State : "not-started");
        StateBrush = brush;
        StateLabel = label;
        NeedsAttention = t.State == "blocked";
        OnPropertyChanged(nameof(Where));
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(HasStateLabel));
    }

    /// <summary>The same colours as a local session (<see cref="ActiveSessionItem.Visual"/>), from the client's state word.</summary>
    internal static (IBrush Brush, string Label) Visual(string state)
    {
        static IBrush B(uint rgb) => new SolidColorBrush(Color.FromUInt32(0xFF000000 | rgb));
        return state switch
        {
            "blocked" => (B(0xE06C75), "blocked"),
            "working" => (B(0xE5C07B), "working"),
            "done" => (B(0x61AFEF), "done"),
            "idle" => (B(0x7F848E), "idle"),
            "not-started" => (B(0x5C6370), "not started"),
            _ => (B(0x56B6C2), ""),
        };
    }
}

/// <summary>A workspace of a cluster client, foldable in the sidebar.</summary>
public sealed partial class RemoteWorkspaceItem(string name) : ObservableObject
{
    public string Name { get; } = name;
    public ObservableCollection<RemoteTabItem> Tabs { get; } = new();
    [ObservableProperty] private bool _isExpanded = true;
    public string Glyph => IsExpanded ? "▾" : "▸";
    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(Glyph));
    [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;
}

/// <summary>A connected cluster client in REMOTESPACE: its workspaces, foldable, and ＋ for a new terminal.</summary>
public sealed partial class RemoteNodeItem : ObservableObject
{
    private readonly Action<RemoteNodeItem> _newTerminal;

    public RemoteNodeItem(string nodeId, string name, string host, Action<RemoteNodeItem> newTerminal)
    {
        NodeId = nodeId;
        Name = name;
        Host = host;
        _newTerminal = newTerminal;
    }

    public string NodeId { get; }
    public string Name { get; }
    public string Host { get; }
    public ObservableCollection<RemoteWorkspaceItem> Workspaces { get; } = new();

    /// <summary>What a new tab on this node can run; fetched once.</summary>
    public List<ChatDefinition> Definitions { get; set; } = [];

    [ObservableProperty] private bool _isExpanded = true;
    [ObservableProperty] private string _summary = "";
    public string Glyph => IsExpanded ? "▾" : "▸";
    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(Glyph));
    [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;
    [RelayCommand] private void NewTerminal() => _newTerminal(this);
}

/// <summary>
/// REMOTESPACE (sidebar, under WORKSPACES) and the remote rows of ACTIVE SESSIONS — on a cluster server, every
/// connected client's workspaces and tabs with the state its own tracker detected (Claude / Codex working, blocked,
/// done…). Polled every 2 s while serving; the folds are kept across polls. Compiled in every edition; it has
/// nothing to show until a cluster node is attached (<c>MainWindowViewModel.Cluster.cs</c>).
/// </summary>
public sealed partial class RemoteSpaceViewModel : ObservableObject
{
    private ClusterNode? _node;
    private DispatcherTimer? _timer;
    private bool _polling;

    public ObservableCollection<RemoteNodeItem> Nodes { get; } = new();

    /// <summary>Started remote tabs, for ACTIVE SESSIONS.</summary>
    public ObservableCollection<RemoteTabItem> Sessions { get; } = new();

    [ObservableProperty] private bool _isServing;
    [ObservableProperty] private bool _isExpanded = true;

    /// <summary>The remote tab open in the remote terminal view (its rows are marked).</summary>
    [ObservableProperty] private RemoteTabItem? _current;

    public string Glyph => IsExpanded ? "▾" : "▸";
    public string Header => $"REMOTESPACE ({Nodes.Count})";
    public bool HasNoNodes => Nodes.Count == 0;
    public bool HasSessions => Sessions.Count > 0;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(Glyph));

    partial void OnCurrentChanged(RemoteTabItem? value)
    {
        foreach (var t in AllTabs()) t.IsActive = value is not null && t.NodeId == value.NodeId && t.Uid == value.Uid;
    }

    [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;

    /// <summary>A remote tab was clicked (sidebar or ACTIVE SESSIONS).</summary>
    public event Action<RemoteTabItem>? OpenRequested;

    /// <summary>Right-click → Rename… on a remote tab.</summary>
    public event Action<RemoteTabItem>? RenameRequested;

    /// <summary>＋ on a node.</summary>
    public event Action<RemoteNodeItem>? NewTerminalRequested;

    public ClusterNode? Node => _node;

    public void Attach(ClusterNode node)
    {
        _node = node;
        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
    }

    public IEnumerable<RemoteTabItem> AllTabs() => Nodes.SelectMany(n => n.Workspaces).SelectMany(w => w.Tabs);

    public RemoteTabItem? Find(string nodeId, string uid)
        => AllTabs().FirstOrDefault(t => t.NodeId == nodeId && t.Uid == uid);

    public RemoteNodeItem? FindNode(string nodeId) => Nodes.FirstOrDefault(n => n.NodeId == nodeId);

    /// <summary>One poll: the connected clients and their tabs. Runs on the UI thread; the asks are awaited off it.</summary>
    public async Task RefreshAsync()
    {
        if (_node is null || _polling) return;
        _polling = true;
        try
        {
            IsServing = _node.State == ClusterState.Serving;
            if (!IsServing)
            {
                if (Nodes.Count > 0) { Nodes.Clear(); Sessions.Clear(); Raise(); }
                return;
            }
            var connected = (await _node.NodesAsync()).Where(n => n.State == "connected" && n.NodeId.Length > 0).ToList();
            foreach (var gone in Nodes.Where(n => connected.All(c => c.NodeId != n.NodeId)).ToList()) Nodes.Remove(gone);

            var answers = await Task.WhenAll(connected.Select(async c =>
            {
                var ws = await _node.AskAsync(c.NodeId, ClusterCommandKinds.Workspaces, timeout: TimeSpan.FromSeconds(4));
                List<ChatDefinition>? defs = null;
                if (FindNode(c.NodeId) is not { Definitions.Count: > 0 })
                {
                    var d = await _node.AskAsync(c.NodeId, ClusterCommandKinds.Definitions, timeout: TimeSpan.FromSeconds(4));
                    if (d is { Ok: true, Json: { } dj }) defs = JsonSerializer.Deserialize<List<ChatDefinition>>(dj);
                }
                return (Node: c, Workspaces: ws is { Ok: true, Json: { } j } ? JsonSerializer.Deserialize<List<ChatWorkspace>>(j) : null, Defs: defs);
            }));

            foreach (var (c, workspaces, defs) in answers)
            {
                var node = FindNode(c.NodeId);
                if (node is null)
                {
                    node = new RemoteNodeItem(c.NodeId, c.Name, c.Host, n => NewTerminalRequested?.Invoke(n));
                    Nodes.Add(node);
                }
                if (defs is not null) node.Definitions = defs;
                if (workspaces is null) continue;   // no answer this time: keep what was shown
                Merge(node, workspaces);
            }

            // ACTIVE SESSIONS: the started ones, in node / workspace / tab order.
            var started = AllTabs().Where(t => t.Started).ToList();
            if (!started.SequenceEqual(Sessions))
            {
                Sessions.Clear();
                foreach (var t in started) Sessions.Add(t);
            }
            Raise();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Cluster] remotespace refresh failed: {ex.Message}");
        }
        finally { _polling = false; }
    }

    private void Merge(RemoteNodeItem node, List<ChatWorkspace> workspaces)
    {
        foreach (var gone in node.Workspaces.Where(w => workspaces.All(x => x.Name != w.Name)).ToList()) node.Workspaces.Remove(gone);
        for (var i = 0; i < workspaces.Count; i++)
        {
            var src = workspaces[i];
            var ws = node.Workspaces.FirstOrDefault(w => w.Name == src.Name);
            if (ws is null) node.Workspaces.Insert(Math.Min(i, node.Workspaces.Count), ws = new RemoteWorkspaceItem(src.Name));
            foreach (var gone in ws.Tabs.Where(t => src.Tabs.All(x => x.Uid != t.Uid)).ToList()) ws.Tabs.Remove(gone);
            for (var k = 0; k < src.Tabs.Count; k++)
            {
                var tab = ws.Tabs.FirstOrDefault(t => t.Uid == src.Tabs[k].Uid);
                if (tab is null)
                    ws.Tabs.Insert(Math.Min(k, ws.Tabs.Count), tab = new RemoteTabItem(node.NodeId, node.Name, src.Tabs[k], t => OpenRequested?.Invoke(t), t => RenameRequested?.Invoke(t))
                    {
                        IsActive = Current is { } cur && cur.NodeId == node.NodeId && cur.Uid == src.Tabs[k].Uid,
                    });
                else tab.Apply(src.Tabs[k]);
            }
        }
        var tabs = node.Workspaces.Sum(w => w.Tabs.Count);
        var busy = node.Workspaces.SelectMany(w => w.Tabs).Count(t => t.State is "working" or "blocked");
        node.Summary = busy > 0 ? $"{tabs} tabs · {busy} busy" : $"{tabs} tabs";
    }

    private void Raise()
    {
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(HasNoNodes));
        OnPropertyChanged(nameof(HasSessions));
    }
}
