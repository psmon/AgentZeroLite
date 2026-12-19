using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Common;
using Agent.Common.Chat;
using Agent.Common.Cluster;
using Agent.Common.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>A client in the server's list: connected now, or known from before (it can be woken).</summary>
public sealed partial class ClusterNodeRow : ObservableObject
{
    public required string NodeId { get; init; }
    public required string Name { get; init; }
    public required string Host { get; init; }
    public required string Os { get; init; }

    /// <summary><c>connected</c>, <c>pending</c>, <c>unreachable</c>, <c>refused</c>, <c>known</c> (not in the cluster now).</summary>
    public required string State { get; init; }

    public DateTime SinceUtc { get; init; }

    public bool IsConnected => State == "connected";
    public bool CanWake => State == "known";
    public string Title => $"{Name}  ·  {Host}";

    public string StateLabel => State switch
    {
        "connected" => "● connected",
        "pending" => "… checking its key",
        "unreachable" => "◌ not answering",
        "refused" => "✕ wrong key",
        _ => $"○ offline — last seen {SinceUtc.ToLocalTime():MM-dd HH:mm}",
    };
}

/// <summary>A tab of a client, as the server lists it.</summary>
public sealed record ClusterTabRow(string Uid, string Workspace, string Title, string Definition, bool Started, string State)
{
    public string Label => $"{Workspace} / {Title}";
    public string StateLabel => Started ? State : "not started";
}

/// <summary>
/// The Cluster page (🔗): pick server or client, the key, the addresses; a server lists its clients and drives their
/// terminals (screen, typing, keys) and wakes the paused ones; a client finds servers on the LAN and joins one. The
/// node itself is ZeroCommon's <see cref="ClusterNode"/>; this is its settings, its list and its log.
/// </summary>
public partial class ClusterViewModel : ObservableObject
{
    private readonly ClusterNode _node;
    private ClusterSettings _settings;
    private DispatcherTimer? _poll;
    private bool _shown;

    // ── settings fields ──
    [ObservableProperty] private int _modeIndex;            // 0 off · 1 server · 2 client
    [ObservableProperty] private string _nodeName = "";
    [ObservableProperty] private string _bindChoice = "";
    [ObservableProperty] private string _clusterKey = "";
    [ObservableProperty] private string _serverHost = "";
    [ObservableProperty] private decimal _serverPort;
    [ObservableProperty] private decimal _discoveryPort;
    [ObservableProperty] private decimal _wakePort;
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _wakeKnownOnStart;
    [ObservableProperty] private bool _showKey;

    // ── state ──
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _detailText = "";
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _discovering;
    [ObservableProperty] private string _discoverText = "";

    // ── server: the clients and one tab ──
    [ObservableProperty] private ClusterNodeRow? _selectedNode;
    [ObservableProperty] private ClusterTabRow? _selectedTab;
    [ObservableProperty] private string _screenText = "";
    [ObservableProperty] private string _inputText = "";
    [ObservableProperty] private string _driveError = "";

    public ObservableCollection<string> BindChoices { get; } = new();
    public ObservableCollection<DiscoveredServer> Discovered { get; } = new();
    public ObservableCollection<ClusterNodeRow> Nodes { get; } = new();
    public ObservableCollection<ClusterTabRow> Tabs { get; } = new();
    public ObservableCollection<string> ActivityLines { get; } = new();

    /// <summary>Set by the view: the clipboard.</summary>
    public Func<string, Task>? CopyText { get; set; }

    /// <summary>The client's mini form (main window): on while admitted or reconnecting; the text for its strip.</summary>
    public event Action<bool, string>? MiniChanged;

    /// <summary>The last thing done to this window from the server — the mini strip shows it.</summary>
    public event Action<string>? DrivenBy;

    internal ClusterViewModel(IChatTerminals terminals)
    {
        _settings = ClusterSettingsStore.Load();
        _node = new ClusterNode(terminals, n => ClusterKnownNodesStore.Upsert(n), () => ClusterKnownNodesStore.Load());
        _node.Changed += () => Dispatcher.UIThread.Post(OnNodeChanged);
        _node.Activity += a => Dispatcher.UIThread.Post(() => OnActivity(a));
        LoadFields(_settings);
        RefreshBindChoices();
        RefreshStatus();
    }

    public bool IsServerMode => ModeIndex == 1;
    public bool IsClientMode => ModeIndex == 2;
    public bool IsServing => _node.State == ClusterState.Serving;
    public bool HasError => ErrorText.Length > 0;
    public bool HasDriveError => DriveError.Length > 0;
    public bool HasSelectedTab => SelectedTab is not null;
    public bool HasNodes => Nodes.Count > 0;
    public bool HasDiscovered => Discovered.Count > 0;
    public string StartLabel => IsServerMode ? "▶ Start server" : IsClientMode ? "▶ Join" : "▶ Start";
    public ClusterNode Node => _node;

    partial void OnModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsServerMode));
        OnPropertyChanged(nameof(IsClientMode));
        OnPropertyChanged(nameof(StartLabel));
    }

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnDriveErrorChanged(string value) => OnPropertyChanged(nameof(HasDriveError));

    partial void OnSelectedNodeChanged(ClusterNodeRow? value)
    {
        Tabs.Clear();
        SelectedTab = null;
        if (value is { IsConnected: true }) _ = LoadTabsAsync(value.NodeId);
    }

    partial void OnSelectedTabChanged(ClusterTabRow? value)
    {
        OnPropertyChanged(nameof(HasSelectedTab));
        ScreenText = "";
        DriveError = "";
        if (value is not null) _ = RefreshScreenAsync();
    }

    partial void OnSelectedDiscoveredChanged(DiscoveredServer? value)
    {
        if (value is not null) ServerHost = value.Endpoint;
    }

    [ObservableProperty] private DiscoveredServer? _selectedDiscovered;

    /// <summary>Start the saved mode when the app opens (App, after the window is up).</summary>
    public void AutoStartIfAsked()
    {
        if (_settings.AutoStart && _settings.Mode != ClusterMode.Off) _ = StartModeAsync(_settings);
    }

    public Task ShutdownAsync() => _node.StopAsync();

    /// <summary>The page is on screen: refresh the list (and the open screen) every 2 s; off screen, nothing polls.</summary>
    public void PageShown(bool visible)
    {
        _shown = visible;
        if (!visible)
        {
            _poll?.Stop();
            return;
        }
        RefreshBindChoices();
        if (_poll is null)
        {
            _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _poll.Tick += async (_, _) =>
            {
                if (!_shown) return;
                await RefreshNodesAsync();
                if (SelectedTab is not null) await RefreshScreenAsync();
            };
        }
        _poll.Start();
        _ = RefreshNodesAsync();
    }

    // ── settings ──

    private ClusterSettings FromFields()
    {
        var s = _settings.Clone();
        s.Mode = ModeIndex switch { 1 => ClusterMode.Server, 2 => ClusterMode.Client, _ => ClusterMode.Off };
        s.NodeName = NodeName.Trim();
        s.BindAddress = BindChoice.StartsWith("Auto", StringComparison.Ordinal) ? "" : BindChoice.Split(' ')[0].Trim();
        s.ClusterKey = ClusterKey.Trim();
        s.ServerHost = ServerHost.Trim();
        s.ServerPort = (int)ServerPort;
        s.DiscoveryPort = (int)DiscoveryPort;
        s.WakePort = (int)WakePort;
        s.AutoStart = AutoStart;
        s.WakeKnownOnStart = WakeKnownOnStart;
        return s;
    }

    private void LoadFields(ClusterSettings s)
    {
        ModeIndex = s.Mode switch { ClusterMode.Server => 1, ClusterMode.Client => 2, _ => 0 };
        NodeName = s.NodeName;
        ClusterKey = s.ClusterKey;
        ServerHost = s.ServerHost;
        ServerPort = s.ServerPort;
        DiscoveryPort = s.DiscoveryPort;
        WakePort = s.WakePort;
        AutoStart = s.AutoStart;
        WakeKnownOnStart = s.WakeKnownOnStart;
        BindChoice = s.BindAddress.Length == 0 ? AutoBindLabel : s.BindAddress;
    }

    private const string AutoBindLabel = "Auto (picked per mode)";

    private void RefreshBindChoices()
    {
        var keep = BindChoice;
        BindChoices.Clear();
        BindChoices.Add(AutoBindLabel);
        foreach (var i in LanAddress.Interfaces()) BindChoices.Add($"{i.Address}  ({i.Name})");
        BindChoices.Add("127.0.0.1  (this PC only)");
        BindChoice = BindChoices.FirstOrDefault(c => c.Split(' ')[0] == keep.Split(' ')[0]) ?? keep;
    }

    private void Save(ClusterSettings s)
    {
        _settings = s;
        try { ClusterSettingsStore.Save(s); }
        catch (Exception ex) { ErrorText = $"could not save: {ex.Message}"; }
    }

    /// <summary>
    /// What Save did — measured: a person pressed Save on a client and waited for it to connect. Save only stores;
    /// Join / Start server connects.
    /// </summary>
    [ObservableProperty] private string _savedText = "";

    public bool HasSavedText => SavedText.Length > 0;
    partial void OnSavedTextChanged(string value) => OnPropertyChanged(nameof(HasSavedText));

    [RelayCommand]
    private void SaveSettings()
    {
        Save(FromFields());
        ErrorText = "";
        SavedText = _settings.Mode switch
        {
            ClusterMode.Client => "Saved. Nothing connects until ▶ Join.",
            ClusterMode.Server => "Saved. Nothing listens until ▶ Start server.",
            _ => "Saved.",
        };
        AppLogger.Log($"[Cluster] settings saved | mode={_settings.Mode} auto={_settings.AutoStart}");
    }

    [RelayCommand]
    private void NewKey()
    {
        ClusterKey = ClusterSettings.NewKey();
        ShowKey = true;
    }

    [RelayCommand]
    private async Task CopyKey()
    {
        if (CopyText is { } copy && ClusterKey.Length > 0) await copy(ClusterKey.Trim());
    }

    // ── start / stop ──

    [RelayCommand]
    private async Task Start()
    {
        var s = FromFields();
        if (s.Mode == ClusterMode.Server && ClusterSettings.NormalizeKey(s.ClusterKey).Length < 8)
        {
            s.ClusterKey = ClusterSettings.NewKey();   // a server always has a key; the person copies it to the clients
            ClusterKey = s.ClusterKey;
            ShowKey = true;
        }
        Save(s);
        await StartModeAsync(s);
    }

    private async Task StartModeAsync(ClusterSettings s)
    {
        ErrorText = "";
        SavedText = "";
        switch (s.Mode)
        {
            case ClusterMode.Server: await _node.StartServerAsync(s); break;
            case ClusterMode.Client: await _node.JoinAsync(s); break;
            default: await _node.StopAsync(); break;
        }
        OnNodeChanged();
    }

    [RelayCommand]
    private async Task Stop()
    {
        await _node.StopAsync();
        OnNodeChanged();
    }

    // ── discovery (client) ──

    [RelayCommand]
    private async Task Discover()
    {
        if (Discovering) return;
        Discovering = true;
        DiscoverText = "Looking for servers on this network…";
        try
        {
            var found = await LanBeacon.DiscoverAsync((int)DiscoveryPort, TimeSpan.FromSeconds(2));
            Discovered.Clear();
            foreach (var s in found) Discovered.Add(s);
            DiscoverText = found.Count == 0
                ? "No server answered. Is one started on this network (and its discovery port allowed by the firewall)? You can type its address instead."
                : $"{found.Count} server(s) found — pick one.";
            OnPropertyChanged(nameof(HasDiscovered));
            if (found.Count == 1) SelectedDiscovered = found[0];
        }
        catch (Exception ex) { DiscoverText = $"Discovery failed: {ex.Message}"; }
        finally { Discovering = false; }
    }

    // ── server: clients ──

    [RelayCommand]
    private Task RefreshNodes() => RefreshNodesAsync();

    private async Task RefreshNodesAsync()
    {
        if (!IsServing && _node.Mode != ClusterMode.Server)
        {
            if (Nodes.Count > 0) Nodes.Clear();
            OnPropertyChanged(nameof(HasNodes));
            return;
        }
        var live = await _node.NodesAsync();
        var rows = live.Where(n => n.NodeId.Length > 0 || n.State is "pending" or "refused").Select(n => new ClusterNodeRow
        {
            NodeId = n.NodeId.Length > 0 ? n.NodeId : n.Address, Name = n.Name, Host = n.Host, Os = n.Os, State = n.State, SinceUtc = n.SinceUtc,
        }).ToList();
        foreach (var k in ClusterKnownNodesStore.Load())
            if (rows.All(r => r.NodeId != k.NodeId))
                rows.Add(new ClusterNodeRow { NodeId = k.NodeId, Name = k.Name, Host = k.Host, Os = k.Os, State = "known", SinceUtc = k.LastSeenUtc });

        var selected = SelectedNode?.NodeId;
        var keepTab = SelectedTab?.Uid;
        var same = rows.Count == Nodes.Count && rows.Zip(Nodes).All(p => p.First.NodeId == p.Second.NodeId && p.First.State == p.Second.State);
        if (!same)
        {
            Nodes.Clear();   // the list may clear the selection: the node and tab picked are kept above
            foreach (var r in rows) Nodes.Add(r);
            _keepTabUid = keepTab;
            SelectedNode = rows.FirstOrDefault(r => r.NodeId == selected);
        }
        OnPropertyChanged(nameof(HasNodes));
    }

    /// <summary>The tab to pick again when a node's tabs are reloaded after the list changed.</summary>
    private string? _keepTabUid;

    private async Task LoadTabsAsync(string nodeId)
    {
        var reply = await _node.AskAsync(nodeId, ClusterCommandKinds.Workspaces);
        if (!reply.Ok || reply.Json is null)
        {
            DriveError = reply.Error ?? "no answer";
            return;
        }
        var keep = _keepTabUid ?? SelectedTab?.Uid;
        _keepTabUid = null;
        Tabs.Clear();
        foreach (var ws in JsonSerializer.Deserialize<List<ChatWorkspace>>(reply.Json) ?? [])
            foreach (var t in ws.Tabs)
                Tabs.Add(new ClusterTabRow(t.Uid, ws.Name, t.Title, t.Definition, t.Started, t.State));
        SelectedTab = Tabs.FirstOrDefault(t => t.Uid == keep) ?? Tabs.FirstOrDefault(t => t.Started);
    }

    [RelayCommand]
    private Task ReloadTabs() => SelectedNode is { IsConnected: true } n ? LoadTabsAsync(n.NodeId) : Task.CompletedTask;

    [RelayCommand]
    private async Task RefreshScreen() => await RefreshScreenAsync();

    private async Task RefreshScreenAsync()
    {
        if (SelectedNode is not { IsConnected: true } node || SelectedTab is not { } tab) return;
        var reply = await _node.AskAsync(node.NodeId, ClusterCommandKinds.Screen, tab.Uid);
        if (SelectedTab?.Uid != tab.Uid) return;
        if (reply.Ok && reply.Json is not null)
        {
            ScreenText = JsonSerializer.Deserialize<string>(reply.Json) ?? "";
            DriveError = "";
        }
        else DriveError = reply.Error ?? "no answer";
    }

    [RelayCommand]
    private async Task SendInput()
    {
        if (SelectedNode is not { IsConnected: true } node || SelectedTab is not { } tab || InputText.Length == 0) return;
        var reply = await _node.AskAsync(node.NodeId, ClusterCommandKinds.Send, tab.Uid, InputText);
        if (reply.Ok) InputText = "";
        DriveError = reply.Ok ? "" : reply.Error ?? "no answer";
        await Task.Delay(400);
        await RefreshScreenAsync();
    }

    [RelayCommand]
    private async Task SendKey(string key)
    {
        if (SelectedNode is not { IsConnected: true } node || SelectedTab is not { } tab) return;
        var reply = await _node.AskAsync(node.NodeId, ClusterCommandKinds.Key, tab.Uid, key);
        DriveError = reply.Ok ? "" : reply.Error ?? "no answer";
        await Task.Delay(250);
        await RefreshScreenAsync();
    }

    [RelayCommand]
    private async Task Wake(ClusterNodeRow? row)
    {
        if (row is null) return;
        var sent = await _node.WakeAsync(row.NodeId);
        if (sent == 0) ErrorText = "the wake call could not be sent (is this AgentZero serving?)";
    }

    [RelayCommand]
    private async Task WakeAll() => await _node.WakeAsync("*");

    [RelayCommand]
    private async Task Release(ClusterNodeRow? row)
    {
        if (row is not { IsConnected: true }) return;
        var reply = await _node.AskAsync(row.NodeId, ClusterCommandKinds.Release);
        if (!reply.Ok) ErrorText = reply.Error ?? "no answer";
    }

    [RelayCommand]
    private async Task Forget(ClusterNodeRow? row)
    {
        if (row is not { State: "known" }) return;
        ClusterKnownNodesStore.Remove(row.NodeId);
        await RefreshNodesAsync();
    }

    // ── state ──

    private void OnNodeChanged()
    {
        // A wake call may have moved the server; keep where it is now.
        if (_node.Mode == ClusterMode.Client && _node.CurrentServerHost != _settings.ServerHost && _node.CurrentServerHost.Length > 0)
        {
            var s = _settings.Clone();
            s.ServerHost = _node.CurrentServerHost;
            Save(s);
            ServerHost = s.ServerHost;
        }
        RefreshStatus();
        if (_shown) _ = RefreshNodesAsync();
    }

    private void RefreshStatus()
    {
        IsRunning = _node.State is not (ClusterState.Off or ClusterState.Failed);
        ErrorText = _node.State == ClusterState.Failed ? _node.LastError ?? "failed" : ErrorText;
        StatusText = _node.State switch
        {
            ClusterState.Off => "Off",
            ClusterState.Serving => $"Serving on {_node.BoundAddress}" + (_node.DiscoveryOpen ? "" : " (discovery port busy)"),
            ClusterState.Joining => $"Joining {_node.ServerEndpoint}… (until {_node.RetryUntilUtc?.ToLocalTime():HH:mm})",
            ClusterState.Connected => $"Connected to {_node.ServerName} ({_node.ServerEndpoint}) — this window is driven from there",
            ClusterState.Reconnecting => $"Connection lost — retrying {_node.ServerEndpoint} until {_node.RetryUntilUtc?.ToLocalTime():HH:mm}",
            ClusterState.Paused => _node.WakeListening
                ? "Retries paused — waiting for the server to wake this PC (or press Join)"
                : "Retries paused — press Join to try again",
            ClusterState.Failed => "Stopped",
            _ => _node.State.ToString(),
        };
        DetailText = _node.State switch
        {
            ClusterState.Serving => $"Clients join {_node.BoundAddress} with the key below. Node id {_settings.NodeId}.",
            ClusterState.Connected or ClusterState.Joining or ClusterState.Reconnecting => $"This node: {_node.BoundAddress} · id {_settings.NodeId}",
            _ => "",
        };
        if (_node.State is ClusterState.Serving or ClusterState.Connected) ErrorText = _node.LastError ?? "";
        OnPropertyChanged(nameof(IsServing));

        var mini = _node.Mode == ClusterMode.Client && _node.State is ClusterState.Connected or ClusterState.Reconnecting;
        var miniText = _node.State == ClusterState.Reconnecting
            ? $"🔗 Lost {_node.ServerName ?? "the server"} — retrying until {_node.RetryUntilUtc?.ToLocalTime():HH:mm}"
            : $"🔗 Driven by {_node.ServerName} ({_node.ServerEndpoint})";
        MiniChanged?.Invoke(mini, miniText);
    }

    private void OnActivity(ClusterActivity a)
    {
        ActivityLines.Insert(0, $"{DateTime.Now:HH:mm:ss}  {a.Text}");
        while (ActivityLines.Count > 80) ActivityLines.RemoveAt(ActivityLines.Count - 1);
        if (a.Kind == "command") DrivenBy?.Invoke(a.Text);
    }

    /// <summary>The client's "Leave" in the mini strip.</summary>
    [RelayCommand]
    private Task Leave() => Stop();

    // ── CLI ──

    /// <summary><c>-cli cluster …</c> — see <c>CliMain.Cluster</c> for the verbs.</summary>
    public async Task<string> CliCommandAsync(string verb, string node, string uid, string arg)
    {
        switch (verb)
        {
            case "" or "status": break;
            case "start":
                if (arg is "server" or "client") ModeIndex = arg == "server" ? 1 : 2;
                if (ModeIndex == 0) return CliIpcProtocol.ErrorJson("no mode chosen — 'cluster start server' or 'cluster start client' (or pick one on the page)");
                await Start();
                break;
            case "join":
                if (arg.Length > 0) ServerHost = arg;
                ModeIndex = 2;
                await Start();
                break;
            case "stop": await Stop(); break;
            case "discover":
            {
                var found = await LanBeacon.DiscoverAsync((int)DiscoveryPort, TimeSpan.FromSeconds(2));
                return new JsonObject
                {
                    ["ok"] = true,
                    ["servers"] = new JsonArray(found.Select(s => (JsonNode?)new JsonObject
                    {
                        ["name"] = s.Name, ["node"] = s.NodeId, ["host"] = s.Host, ["port"] = s.Port, ["endpoint"] = s.Endpoint,
                    }).ToArray()),
                }.ToJsonString();
            }
            case "nodes":
            {
                await RefreshNodesAsync();
                return new JsonObject
                {
                    ["ok"] = true,
                    ["nodes"] = new JsonArray(Nodes.Select(n => (JsonNode?)new JsonObject
                    {
                        ["node"] = n.NodeId, ["name"] = n.Name, ["host"] = n.Host, ["os"] = n.Os, ["state"] = n.State,
                    }).ToArray()),
                }.ToJsonString();
            }
            case "new":
            {
                // cluster new <node> <workspace> <definition id | name>
                if (Nodes.Count == 0) await RefreshNodesAsync();   // the list fills when the page is shown; the CLI may come first
                var id = ResolveNode(node);
                if (id is null) return CliIpcProtocol.ErrorJson($"no node '{node}' — see 'cluster nodes'");
                var defId = int.TryParse(arg, out var n) ? n : (int?)null;
                if (defId is null)
                {
                    var defs = await _node.AskAsync(id, ClusterCommandKinds.Definitions);
                    var list = defs is { Ok: true, Json: { } dj } ? JsonSerializer.Deserialize<List<ChatDefinition>>(dj) ?? [] : [];
                    defId = list.FirstOrDefault(d => d.Name.Equals(arg, StringComparison.OrdinalIgnoreCase))?.Id;
                    if (defId is null)
                        return CliIpcProtocol.ErrorJson($"no definition '{arg}' on that PC — {string.Join(", ", list.Select(d => $"{d.Id}={d.Name}"))}");
                }
                var reply = await _node.AskAsync(id, ClusterCommandKinds.NewTab, arg: new NewTabArg(uid, defId.Value).ToJson(),
                    timeout: TimeSpan.FromSeconds(20));
                var o = new JsonObject { ["ok"] = reply.Ok, ["node"] = id };
                if (reply.Error is not null) o["error"] = reply.Error;
                if (reply.Json is not null) o["result"] = JsonNode.Parse(reply.Json);
                return o.ToJsonString();
            }
            case "tabs" or "screen" or "send" or "key" or "choose" or "ping" or "release" or "defs" or "close" or "rename":
            {
                if (Nodes.Count == 0) await RefreshNodesAsync();   // the list fills when the page is shown; the CLI may come first
                var id = ResolveNode(node);
                if (id is null) return CliIpcProtocol.ErrorJson($"no node '{node}' — see 'cluster nodes'");
                var kind = verb switch { "tabs" => ClusterCommandKinds.Workspaces, "defs" => ClusterCommandKinds.Definitions, _ => verb };
                var reply = await _node.AskAsync(id, kind, uid, arg);
                var o = new JsonObject { ["ok"] = reply.Ok, ["node"] = id };
                if (reply.Error is not null)
                    o["error"] = ClusterCommandKinds.Explain(kind, reply.Error, Nodes.FirstOrDefault(n => n.NodeId == id)?.Name ?? node);
                if (reply.Json is not null) o["result"] = JsonNode.Parse(reply.Json);
                return o.ToJsonString();
            }
            case "wake":
            {
                var id = node == "*" ? "*" : ResolveNode(node);
                if (id is null) return CliIpcProtocol.ErrorJson($"no node '{node}' — see 'cluster nodes'");
                var sent = await _node.WakeAsync(id);
                return new JsonObject { ["ok"] = sent > 0, ["datagrams"] = sent }.ToJsonString();
            }
            default:
                return CliIpcProtocol.ErrorJson($"unknown verb '{verb}' — cluster help");
        }
        return StatusJson();
    }

    private string? ResolveNode(string text)
    {
        if (text.Length == 0) return Nodes.Count(n => n.IsConnected) == 1 ? Nodes.First(n => n.IsConnected).NodeId : null;
        return Nodes.FirstOrDefault(n => n.NodeId.Equals(text, StringComparison.OrdinalIgnoreCase))?.NodeId
               ?? Nodes.FirstOrDefault(n => n.Name.Equals(text, StringComparison.OrdinalIgnoreCase))?.NodeId
               ?? ClusterKnownNodesStore.Load().FirstOrDefault(n => n.NodeId == text || n.Name.Equals(text, StringComparison.OrdinalIgnoreCase))?.NodeId;
    }

    private string StatusJson() => new JsonObject
    {
        ["ok"] = true,
        ["mode"] = _node.Mode.ToString().ToLowerInvariant(),
        ["configuredMode"] = _settings.Mode.ToString().ToLowerInvariant(),
        ["state"] = _node.State.ToString().ToLowerInvariant(),
        ["address"] = _node.BoundAddress,
        ["server"] = _node.ServerEndpoint,
        ["serverName"] = _node.ServerName,
        ["retryUntil"] = _node.RetryUntilUtc?.ToString("O"),
        ["wakeListening"] = _node.WakeListening,
        ["discoveryOpen"] = _node.DiscoveryOpen,
        ["nodeId"] = _settings.NodeId,
        ["hasKey"] = ClusterSettings.NormalizeKey(_settings.ClusterKey).Length >= 8,
        ["error"] = _node.LastError,
    }.ToJsonString();
}
