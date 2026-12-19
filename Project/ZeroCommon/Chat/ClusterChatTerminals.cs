using System.Collections.Concurrent;
using System.Text.Json;
using Agent.Common.Agents;
using Agent.Common.Cluster;
using Agent.Common.Services;

namespace Agent.Common.Chat;

/// <summary>
/// This PC's tabs and, while it serves an AgentZero Cluster, every connected client's tabs — one
/// <see cref="IChatTerminals"/> for the Discord gateway, so the lobby lists them all and a thread drives a client's tab
/// the way it drives a local one (2026-12-20). A client's tab gets the uid <c>&lt;nodeId&gt;~&lt;uid&gt;</c> and its
/// workspace the name <c>&lt;node&gt; ▸ &lt;workspace&gt;</c>; everything about it goes over the cluster as the
/// commands the server's terminal view already sends (<see cref="ClusterCommandKinds"/>).
///
/// Only the asynchronous members reach a client — the synchronous ones answer a client's tab from what was last
/// fetched (<see cref="Find"/>, <see cref="Workspaces"/>) or not at all, since they may be called on a UI thread.
/// A client from before 2026-12-20 refuses start / sessions / reply: starting one of its tabs says which node to
/// update, and a turn typed into it ends with its screen instead of its agent's answer.
/// </summary>
public sealed class ClusterChatTerminals : IChatTerminals
{
    /// <summary>Between the node's name and the workspace's in a client's workspace name.</summary>
    public const string NodeSeparator = " ▸ ";

    /// <summary>Between the node id and the tab's own uid in a client's tab uid.</summary>
    public const char IdSeparator = '~';

    /// <summary>A client's list older than this is fetched again before a tab of it is looked up.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ActTimeout = TimeSpan.FromSeconds(10);

    private readonly IChatTerminals _local;
    private readonly Func<IClusterDriver?> _driver;
    private readonly Func<DateTime> _now;

    private sealed record NodeLists(ClusterNodeView View, string Label, IReadOnlyList<ChatWorkspace> Workspaces, DateTime AtUtc);

    private readonly ConcurrentDictionary<string, NodeLists> _nodes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<ChatDefinition>> _definitions = new(StringComparer.Ordinal);

    /// <summary>"nodeId|version" of clients that refused a <see cref="ClusterCommandKinds.Since2612"/> command.</summary>
    private readonly ConcurrentDictionary<string, bool> _outdated = new(StringComparer.Ordinal);

    /// <summary>Last state seen per client tab, for <see cref="PollAlertsAsync"/>.</summary>
    private readonly ConcurrentDictionary<string, string> _lastState = new(StringComparer.Ordinal);
    private bool _primed;

    /// <param name="local">This PC's tabs.</param>
    /// <param name="driver">The cluster node, asked each time (it is built after the gateway and may be off).</param>
    public ClusterChatTerminals(IChatTerminals local, Func<IClusterDriver?> driver, Func<DateTime>? now = null)
    {
        _local = local;
        _driver = driver;
        _now = now ?? (() => DateTime.UtcNow);
    }

    // ── ids ──

    public static string RemoteUid(string nodeId, string uid) => nodeId + IdSeparator + uid;

    /// <summary>A client's tab uid split into its node and its own uid.</summary>
    public static bool TryRemote(string uid, out string nodeId, out string tabUid)
    {
        var i = uid.IndexOf(IdSeparator);
        if (i <= 0 || i == uid.Length - 1)
        {
            nodeId = tabUid = "";
            return false;
        }
        nodeId = uid[..i];
        tabUid = uid[(i + 1)..];
        return true;
    }

    private IClusterDriver? Serving => _driver() is { IsServing: true } d ? d : null;

    // ── the lists ──

    public IReadOnlyList<ChatWorkspace> Workspaces()
        => Serving is null ? _local.Workspaces() : [.. _local.Workspaces(), .. _nodes.Values.OrderBy(n => n.Label).SelectMany(n => n.Workspaces)];

    public async Task<IReadOnlyList<ChatWorkspace>> WorkspacesAsync()
    {
        var local = await _local.WorkspacesAsync().ConfigureAwait(false);
        if (Serving is null)
        {
            _nodes.Clear();
            return local;
        }
        var remote = await RefreshAllAsync().ConfigureAwait(false);
        return [.. local, .. remote];
    }

    /// <summary>Every connected client's workspaces, fetched now (in node-name order). A client that did not answer keeps its last list.</summary>
    private async Task<IReadOnlyList<ChatWorkspace>> RefreshAllAsync()
    {
        if (Serving is not { } driver) return [];
        var connected = (await driver.NodesAsync().ConfigureAwait(false))
            .Where(n => n.State == "connected" && n.NodeId.Length > 0).ToList();
        foreach (var gone in _nodes.Keys.Where(id => connected.All(c => c.NodeId != id)).ToList()) _nodes.TryRemove(gone, out _);
        var labels = Labels(connected);
        await Task.WhenAll(connected.Select(c => RefreshNodeAsync(driver, c, labels[c.NodeId]))).ConfigureAwait(false);
        return _nodes.Values.OrderBy(n => n.Label, StringComparer.OrdinalIgnoreCase).SelectMany(n => n.Workspaces).ToList();
    }

    /// <summary>A node's name as people know it; the host is added only when two clients share a name.</summary>
    private static Dictionary<string, string> Labels(IReadOnlyList<ClusterNodeView> nodes)
    {
        var counts = nodes.GroupBy(n => Name(n), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return nodes.ToDictionary(n => n.NodeId, n => counts[Name(n)] > 1 ? $"{Name(n)}@{n.Host}" : Name(n));

        static string Name(ClusterNodeView n) => n.Name.Trim().Length > 0 ? n.Name.Trim() : n.Host;
    }

    private async Task RefreshNodeAsync(IClusterDriver driver, ClusterNodeView view, string label)
    {
        var reply = await driver.AskAsync(view.NodeId, ClusterCommandKinds.Workspaces, timeout: ListTimeout).ConfigureAwait(false);
        if (reply is not { Ok: true, Json: { } json }) return;   // no answer this time: keep the last list
        List<ChatWorkspace>? theirs;
        try { theirs = JsonSerializer.Deserialize<List<ChatWorkspace>>(json); }
        catch (JsonException) { return; }
        if (theirs is null) return;
        var mine = theirs.Select(w =>
        {
            var name = label + NodeSeparator + w.Name;
            return new ChatWorkspace(name, w.Directory,
                w.Tabs.Select(t => t with { Uid = RemoteUid(view.NodeId, t.Uid), Workspace = name }).ToList()) { Node = label };
        }).ToList();
        _nodes[view.NodeId] = new NodeLists(view, label, mine, _now());
    }

    private async Task<NodeLists?> NodeFreshAsync(string nodeId)
    {
        if (Serving is not { } driver) return null;
        if (_nodes.TryGetValue(nodeId, out var known) && _now() - known.AtUtc < Fresh) return known;
        var view = known?.View ?? (await driver.NodesAsync().ConfigureAwait(false)).FirstOrDefault(n => n.NodeId == nodeId && n.State == "connected");
        if (view is null) return null;
        await RefreshNodeAsync(driver, view, known?.Label ?? Labels([view])[nodeId]).ConfigureAwait(false);
        return _nodes.TryGetValue(nodeId, out var now) ? now : null;
    }

    public ChatTab? Find(string uid)
    {
        if (!TryRemote(uid, out var nodeId, out _)) return _local.Find(uid);
        return Serving is not null && _nodes.TryGetValue(nodeId, out var n) ? TabIn(n, uid) : null;
    }

    public async Task<ChatTab?> FindAsync(string uid)
    {
        if (!TryRemote(uid, out var nodeId, out _)) return await _local.FindAsync(uid).ConfigureAwait(false);
        return await NodeFreshAsync(nodeId).ConfigureAwait(false) is { } n ? TabIn(n, uid) : null;
    }

    private static ChatTab? TabIn(NodeLists node, string uid)
        => node.Workspaces.SelectMany(w => w.Tabs).FirstOrDefault(t => string.Equals(t.Uid, uid, StringComparison.OrdinalIgnoreCase));

    // ── a tab's screen and input ──

    public string? Screen(string uid) => TryRemote(uid, out _, out _) ? null : _local.Screen(uid);

    public async Task<string?> ScreenAsync(string uid)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.ScreenAsync(uid).ConfigureAwait(false);
        var reply = await AskAsync(nodeId, ClusterCommandKinds.Screen, tabUid).ConfigureAwait(false);
        return reply is { Ok: true, Json: { } json } ? Parse<string>(json) : null;
    }

    public bool SendText(string uid, string text) => !TryRemote(uid, out _, out _) && _local.SendText(uid, text);

    public async Task<bool> SendTextAsync(string uid, string text)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.SendTextAsync(uid, text).ConfigureAwait(false);
        return (await AskAsync(nodeId, ClusterCommandKinds.Send, tabUid, text).ConfigureAwait(false)).Ok;
    }

    public bool SendKey(string uid, TerminalControl key) => !TryRemote(uid, out _, out _) && _local.SendKey(uid, key);

    public async Task<bool> SendKeyAsync(string uid, TerminalControl key)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.SendKeyAsync(uid, key).ConfigureAwait(false);
        return (await AskAsync(nodeId, ClusterCommandKinds.Key, tabUid, key.ToString()).ConfigureAwait(false)).Ok;
    }

    public async Task<bool> ChooseAsync(string uid, int optionIndex)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.ChooseAsync(uid, optionIndex).ConfigureAwait(false);
        // The client walks the menu with arrows and waits for each to land — longer than a key.
        return (await AskAsync(nodeId, ClusterCommandKinds.Choose, tabUid, optionIndex.ToString(), TimeSpan.FromSeconds(20)).ConfigureAwait(false)).Ok;
    }

    public AgentReply? LastReply(string uid) => TryRemote(uid, out _, out _) ? null : _local.LastReply(uid);

    public async Task<AgentReply?> LastReplyAsync(string uid)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.LastReplyAsync(uid).ConfigureAwait(false);
        if (IsOutdated(nodeId)) return null;   // asked every pass of a watched turn — do not ask a client that refuses it
        var reply = await AskAsync(nodeId, ClusterCommandKinds.Reply, tabUid).ConfigureAwait(false);
        return reply is { Ok: true, Json: { } json } ? Parse<AgentReply>(json) : null;
    }

    // ── new tabs, starting, closing ──

    public IReadOnlyList<ChatDefinition> Definitions() => _local.Definitions();

    public async Task<IReadOnlyList<ChatDefinition>> DefinitionsAsync(string workspace)
    {
        if (RemoteWorkspace(workspace) is not { } at) return await _local.DefinitionsAsync(workspace).ConfigureAwait(false);
        if (_definitions.TryGetValue(at.NodeId, out var known)) return known;
        var reply = await AskAsync(at.NodeId, ClusterCommandKinds.Definitions).ConfigureAwait(false);
        var defs = reply is { Ok: true, Json: { } json } ? Parse<List<ChatDefinition>>(json) : null;
        if (defs is null) return [];
        _definitions[at.NodeId] = defs;
        return defs;
    }

    public async Task<(string? Uid, string? Error)> NewTabAsync(string workspace, int definitionId, ResumeChoice resume)
    {
        if (RemoteWorkspace(workspace) is not { } at) return await _local.NewTabAsync(workspace, definitionId, resume).ConfigureAwait(false);
        // A client opens a new tab with a new conversation (newtab carries no session); SessionsAsync(workspace, …)
        // is empty for a client's workspace, so the gateway never offers one here.
        var reply = await AskAsync(at.NodeId, ClusterCommandKinds.NewTab, "", new NewTabArg(at.Workspace, definitionId).ToJson(),
            TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        if (!reply.Ok) return (null, reply.Error ?? "the tab could not be opened");
        string? uid = null;
        try { uid = reply.Json is { } j ? JsonDocument.Parse(j).RootElement.GetProperty("uid").GetString() : null; }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        if (uid is null) return (null, "the node did not say which tab it opened");
        _nodes.TryRemove(at.NodeId, out _);   // the next lookup fetches its list with the new tab in it
        return (RemoteUid(at.NodeId, uid), null);
    }

    public async Task<string?> StartAsync(string uid, ResumeChoice resume)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.StartAsync(uid, resume).ConfigureAwait(false);
        var reply = await AskAsync(nodeId, ClusterCommandKinds.Start, tabUid, resume.SessionId ?? "", TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        if (reply.Ok) _nodes.TryRemove(nodeId, out _);
        return reply.Ok ? null : reply.Error ?? "the tab could not be started";
    }

    public async Task<string?> CloseTabAsync(string uid)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.CloseTabAsync(uid).ConfigureAwait(false);
        var reply = await AskAsync(nodeId, ClusterCommandKinds.Close, tabUid).ConfigureAwait(false);
        if (reply.Ok) _nodes.TryRemove(nodeId, out _);
        return reply.Ok ? null : reply.Error ?? "the tab could not be closed";
    }

    public async Task<string?> RenameTabAsync(string uid, string title)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.RenameTabAsync(uid, title).ConfigureAwait(false);
        var reply = await AskAsync(nodeId, ClusterCommandKinds.Rename, tabUid, title).ConfigureAwait(false);
        if (reply.Ok) _nodes.TryRemove(nodeId, out _);
        return reply.Ok ? null : reply.Error ?? "the tab could not be renamed";
    }

    public async Task<IReadOnlyList<ChatSession>> SessionsAsync(string uid)
    {
        if (!TryRemote(uid, out var nodeId, out var tabUid)) return await _local.SessionsAsync(uid).ConfigureAwait(false);
        var reply = await AskAsync(nodeId, ClusterCommandKinds.Sessions, tabUid).ConfigureAwait(false);
        return reply is { Ok: true, Json: { } json } ? Parse<List<ChatSession>>(json) ?? [] : [];
    }

    public Task<IReadOnlyList<ChatSession>> SessionsAsync(string workspace, int definitionId)
        => RemoteWorkspace(workspace) is null ? _local.SessionsAsync(workspace, definitionId) : Task.FromResult<IReadOnlyList<ChatSession>>([]);

    // ── alerts ──

    /// <summary>
    /// One look at every client's tabs: a tab that turned <c>blocked</c> or <c>done</c> since the last look is an alert
    /// for the gateway (a local tab's come from the window's own tracker). The first look only learns the states.
    /// </summary>
    public async Task<IReadOnlyList<ChatAlert>> PollAlertsAsync()
    {
        if (Serving is null)
        {
            _lastState.Clear();
            _primed = false;
            return [];
        }
        var tabs = (await RefreshAllAsync().ConfigureAwait(false)).SelectMany(w => w.Tabs).ToList();
        var alerts = new List<ChatAlert>();
        foreach (var t in tabs)
        {
            var before = _lastState.TryGetValue(t.Uid, out var b) ? b : null;
            _lastState[t.Uid] = t.State;
            if (!_primed || before == t.State) continue;
            var kind = t.State switch { "blocked" => AttentionKind.Blocked, "done" => AttentionKind.Done, _ => (AttentionKind?)null };
            if (kind is { } k) alerts.Add(new ChatAlert(t.Uid, t.Workspace, t.Title, k, null));
        }
        foreach (var gone in _lastState.Keys.Where(k => tabs.All(t => t.Uid != k)).ToList()) _lastState.TryRemove(gone, out _);
        _primed = true;
        return alerts;
    }

    // ── helpers ──

    /// <summary>A client's workspace by its gateway name: the node and the workspace's own name.</summary>
    private (string NodeId, string Workspace)? RemoteWorkspace(string name)
    {
        foreach (var (id, n) in _nodes)
            if (n.Workspaces.FirstOrDefault(w => w.Name == name) is { } w) return (id, w.ShortName);
        return null;
    }

    private async Task<ClusterReply> AskAsync(string nodeId, string kind, string uid = "", string arg = "", TimeSpan? timeout = null)
    {
        if (Serving is not { } driver) return new ClusterReply(0, false, "this AgentZero is not serving its cluster any more", null);
        var reply = await driver.AskAsync(nodeId, kind, uid, arg, timeout ?? ActTimeout).ConfigureAwait(false);
        if (!reply.Ok && reply.Error == "refused" && ClusterCommandKinds.Since2612.Contains(kind))
        {
            var label = _nodes.TryGetValue(nodeId, out var n) ? n.Label : nodeId;
            if (n is not null) _outdated[n.View.NodeId + "|" + n.View.Version] = true;
            return reply with { Error = ClusterCommandKinds.Explain(kind, reply.Error, label) };
        }
        return reply;
    }

    private bool IsOutdated(string nodeId)
        => _nodes.TryGetValue(nodeId, out var n) && _outdated.ContainsKey(n.View.NodeId + "|" + n.View.Version);

    private static T? Parse<T>(string json)
    {
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return default; }
    }
}
