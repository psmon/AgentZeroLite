using System.Text.Json;
using Agent.Common.Agents;
using Agent.Common.Chat;
using Agent.Common.Cluster;
using Agent.Common.Services;
using Xunit;

namespace ZeroCommon.Tests.Chat;

/// <summary>
/// The Discord gateway on a cluster server (2026-12-20): a connected client's tabs are listed beside this PC's
/// (<c>&lt;node&gt; ▸ &lt;workspace&gt;</c>, uid <c>&lt;nodeId&gt;~&lt;uid&gt;</c>) and driven over the cluster with
/// the client's own uid; a client from before the new commands is named, not silently failed.
/// </summary>
public class ClusterChatTerminalsTests : IDisposable
{
    private const string Owner = "100";
    private const string LobbyId = "200";
    private const string Node = "n1bbe0c387a5";
    private readonly FakeDriver _driver = new();
    private readonly LocalTabs _local = new();
    private readonly ClusterChatTerminals _terminals;
    // Real time: a watched turn starts at DateTime.UtcNow inside the gateway, and the passes are measured from it.
    private DateTime _now = DateTime.UtcNow;
    private readonly string _bindingsFile = Path.Combine(Path.GetTempPath(), "az-cct-" + Guid.NewGuid().ToString("N") + ".json");

    public ClusterChatTerminalsTests()
    {
        _terminals = new ClusterChatTerminals(_local, () => _driver, () => _now);
    }

    public void Dispose()
    {
        try { File.Delete(_bindingsFile); } catch { }
    }

    private static string R(string uid) => ClusterChatTerminals.RemoteUid(Node, uid);

    [Fact]
    public async Task Not_serving_lists_only_this_PC()
    {
        _driver.Serving = false;
        var all = await _terminals.WorkspacesAsync();
        Assert.Equal(["local-ws"], all.Select(w => w.Name).ToArray());
        Assert.Empty(_driver.Asked);
    }

    [Fact]
    public async Task A_clients_workspaces_carry_its_name_and_prefixed_uids()
    {
        var all = await _terminals.WorkspacesAsync();
        Assert.Equal(["local-ws", "rtx-note ▸ infra", "rtx-note ▸ hermes"], all.Select(w => w.Name).ToArray());
        var infra = all[1];
        Assert.Equal("rtx-note", infra.Node);
        Assert.Equal("infra", infra.ShortName);
        Assert.Equal([R("t-claude"), R("t-cmd")], infra.Tabs.Select(t => t.Uid).ToArray());
        Assert.All(infra.Tabs, t => Assert.Equal("rtx-note ▸ infra", t.Workspace));

        Assert.True(ClusterChatTerminals.TryRemote(R("t-claude"), out var node, out var uid));
        Assert.Equal((Node, "t-claude"), (node, uid));
        Assert.False(ClusterChatTerminals.TryRemote("0123abcd", out _, out _));
    }

    [Fact]
    public async Task A_clients_tab_is_driven_with_its_own_uid_and_a_local_one_stays_local()
    {
        await _terminals.WorkspacesAsync();
        _driver.Replies[ClusterCommandKinds.Screen] = new ClusterReply(0, true, null, JsonSerializer.Serialize("PS C:\\> _"));

        Assert.Equal("PS C:\\> _", await _terminals.ScreenAsync(R("t-cmd")));
        Assert.True(await _terminals.SendTextAsync(R("t-cmd"), "dir"));
        Assert.True(await _terminals.SendKeyAsync(R("t-cmd"), TerminalControl.Interrupt));
        Assert.True(await _terminals.ChooseAsync(R("t-claude"), 1));
        Assert.Equal(
            [("screen", "t-cmd", ""), ("send", "t-cmd", "dir"), ("key", "t-cmd", "Interrupt"), ("choose", "t-claude", "1")],
            _driver.Asked.Where(a => a.Kind != ClusterCommandKinds.Workspaces).Select(a => (a.Kind, a.Uid, a.Arg)).ToArray());

        _driver.Asked.Clear();
        Assert.True(await _terminals.SendTextAsync("l-1", "ls"));
        Assert.Equal([("l-1", "ls")], _local.Typed);
        Assert.Empty(_driver.Asked);
    }

    [Fact]
    public async Task A_tab_is_looked_up_again_once_its_list_is_stale()
    {
        await _terminals.WorkspacesAsync();
        var lists = _driver.Asked.Count(a => a.Kind == ClusterCommandKinds.Workspaces);
        Assert.NotNull(await _terminals.FindAsync(R("t-cmd")));
        Assert.Equal(lists, _driver.Asked.Count(a => a.Kind == ClusterCommandKinds.Workspaces));   // fresh: no ask

        _now += ClusterChatTerminals.Fresh;
        _driver.Tabs["infra"] = [new ChatTab("t-cmd", "infra", "CMD", "CMD", true, "working")];
        var tab = await _terminals.FindAsync(R("t-cmd"));
        Assert.Equal("working", tab!.State);
        Assert.Null(await _terminals.FindAsync(R("t-claude")));   // closed on the client
    }

    [Fact]
    public async Task A_new_tab_in_a_clients_workspace_goes_to_that_client()
    {
        await _terminals.WorkspacesAsync();
        _driver.Replies[ClusterCommandKinds.Definitions] = new ClusterReply(0, true, null,
            JsonSerializer.Serialize(new List<ChatDefinition> { new(7, "PW5", null), new(9, "Claude", "Claude") }));
        _driver.Replies[ClusterCommandKinds.NewTab] = new ClusterReply(0, true, null, "{\"uid\":\"t-new\"}");

        var defs = await _terminals.DefinitionsAsync("rtx-note ▸ infra");
        Assert.Equal(["PW5", "Claude"], defs.Select(d => d.Name).ToArray());
        Assert.Equal(["Local CMD"], (await _terminals.DefinitionsAsync("local-ws")).Select(d => d.Name).ToArray());
        Assert.Empty(await _terminals.SessionsAsync("rtx-note ▸ infra", 9));

        var (uid, error) = await _terminals.NewTabAsync("rtx-note ▸ infra", 9, ResumeChoice.New);
        Assert.Null(error);
        Assert.Equal(R("t-new"), uid);
        var ask = _driver.Asked.Single(a => a.Kind == ClusterCommandKinds.NewTab);
        Assert.Equal(new NewTabArg("infra", 9), NewTabArg.Parse(ask.Arg));
    }

    [Fact]
    public async Task An_older_client_is_named_when_it_refuses_a_new_command()
    {
        await _terminals.WorkspacesAsync();
        _driver.Refuse.UnionWith(ClusterCommandKinds.Since2612);

        var error = await _terminals.StartAsync(R("t-claude"), ResumeChoice.New);
        Assert.Contains("update AgentZero on rtx-note", error);
        Assert.Contains("update AgentZero on rtx-note", await _terminals.RenameTabAsync(R("t-cmd"), "build"));
        Assert.Equal("refused", ClusterCommandKinds.Explain(ClusterCommandKinds.Screen, "refused", "rtx-note"));   // an old command: a real refusal

        Assert.Null(await _terminals.LastReplyAsync(R("t-claude")));
        var asked = _driver.Asked.Count(a => a.Kind == ClusterCommandKinds.Reply);
        Assert.Null(await _terminals.LastReplyAsync(R("t-claude")));
        Assert.Equal(asked, _driver.Asked.Count(a => a.Kind == ClusterCommandKinds.Reply));   // not asked again every pass
    }

    [Fact]
    public async Task A_new_client_answers_start_sessions_and_reply()
    {
        await _terminals.WorkspacesAsync();
        var reply = new AgentReply("done: 3 files", _now, "k1");
        _driver.Replies[ClusterCommandKinds.Reply] = new ClusterReply(0, true, null, JsonSerializer.Serialize(reply));
        _driver.Replies[ClusterCommandKinds.Sessions] = new ClusterReply(0, true, null,
            JsonSerializer.Serialize(new List<ChatSession> { new("s1", "fix login", _now, null, true, null) }));

        Assert.Null(await _terminals.StartAsync(R("t-claude"), ResumeChoice.Session("s1")));
        Assert.Equal(("t-claude", "s1"), _driver.Asked.Where(a => a.Kind == ClusterCommandKinds.Start).Select(a => (a.Uid, a.Arg)).Single());
        Assert.Equal("fix login", (await _terminals.SessionsAsync(R("t-claude"))).Single().Headline);
        Assert.Equal(reply, await _terminals.LastReplyAsync(R("t-claude")));

        Assert.Null(await _terminals.RenameTabAsync(R("t-cmd"), "build"));
        Assert.Equal(("t-cmd", "build"), _driver.Asked.Where(a => a.Kind == ClusterCommandKinds.Rename).Select(a => (a.Uid, a.Arg)).Single());
    }

    [Fact]
    public async Task A_client_tab_that_turns_blocked_or_done_is_an_alert_after_the_first_look()
    {
        Assert.Empty(await _terminals.PollAlertsAsync());   // learns the states

        _driver.Tabs["infra"] =
        [
            new ChatTab("t-claude", "infra", "Claude", "Claude", true, "blocked", Resumable: true),
            new ChatTab("t-cmd", "infra", "CMD", "CMD", true, "idle"),
        ];
        var alert = Assert.Single(await _terminals.PollAlertsAsync());
        Assert.Equal((R("t-claude"), AttentionKind.Blocked, "rtx-note ▸ infra"), (alert.Uid, alert.Kind, alert.Workspace));
        Assert.Empty(await _terminals.PollAlertsAsync());   // still blocked: said once

        _driver.Tabs["infra"] = [new ChatTab("t-claude", "infra", "Claude", "Claude", true, "done", Resumable: true)];
        Assert.Equal(AttentionKind.Done, Assert.Single(await _terminals.PollAlertsAsync()).Kind);
    }

    // ── through the gateway ──

    [Fact]
    public async Task The_lobby_puts_a_clients_running_tabs_among_the_active_ones()
    {
        var card = await Gateway().LobbyAsync();
        Assert.Contains("🔗 rtx-note ▸ infra/Claude · Claude · done", card.Text);
        Assert.Contains("🔗 rtx-note ▸ hermes: hermes", card.Text);
        var active = card.Text[..card.Text.IndexOf("Not started", StringComparison.Ordinal)];
        Assert.Contains("local-ws/sh", active);
        Assert.Contains("rtx-note ▸ infra/Claude", active);
        Assert.Contains(card.Selects[0].Options, o => o.Value == R("t-claude") && o.Label == "🔗 rtx-note ▸ infra/Claude");

        var picker = ChatScreen.WorkspacePicker(await _terminals.WorkspacesAsync());
        Assert.Equal([ChatScreen.Ids.NewWorkspace, ChatScreen.Ids.NewWorkspace + ":1"], picker.Selects.Select(s => s.Id).ToArray());
        Assert.Equal("🔗 rtx-note — workspace…", picker.Selects[1].Placeholder);
        Assert.Equal(["infra", "hermes"], picker.Selects[1].Options.Select(o => o.Label).ToArray());
    }

    [Fact]
    public async Task A_message_in_a_client_tabs_thread_is_typed_there_and_its_turn_ends_with_the_screen()
    {
        await _terminals.WorkspacesAsync();
        var bindings = new ChatBindingStore(_bindingsFile);
        bindings.Bind(new ChatBinding("th1", R("t-cmd"), "rtx-note ▸ infra/CMD", _now));
        var platform = new Platform();
        var core = new ChatGatewayCore(platform, _terminals, () => new ChatGatewaySettings
        {
            Enabled = true, BotToken = "t", GuildId = "1", LobbyChannelId = LobbyId, OwnerUserId = Owner,
        }, bindings, _ => Task.CompletedTask);
        _driver.Replies[ClusterCommandKinds.Screen] = new ClusterReply(0, true, null, JsonSerializer.Serialize("C:\\> dir\n a.txt\nC:\\>"));

        await core.OnMessageAsync(new ChatInbound(Owner, "th1", "dir", false, "m1"));
        Assert.Contains(_driver.Asked, a => a is { Kind: "send", Uid: "t-cmd", Arg: "dir" });
        Assert.Equal(1, core.WatchedTurns);

        // The window's pass has no client tabs in it: the gateway looks the tab up over the cluster, not "closed".
        _now += ClusterChatTerminals.Fresh;
        await core.OnPassAsync([], _now);
        Assert.Equal(1, core.WatchedTurns);
        await core.OnPassAsync([], _now + ChatGatewayCore.SettleFor + TimeSpan.FromSeconds(1));
        Assert.Equal(0, core.WatchedTurns);
        Assert.Contains(platform.Sent, s => s.Channel == "th1" && s.Message.Text.Contains("a.txt"));
        Assert.DoesNotContain(platform.Sent, s => s.Message.Text.Contains("closed"));
        core.Dispose();
    }

    [Fact]
    public async Task Choosing_a_clients_workspace_from_its_own_list_offers_that_clients_definitions()
    {
        var core = new ChatGatewayCore(new Platform(), _terminals, () => new ChatGatewaySettings
        {
            Enabled = true, BotToken = "t", GuildId = "1", LobbyChannelId = LobbyId, OwnerUserId = Owner,
        }, new ChatBindingStore(_bindingsFile), _ => Task.CompletedTask);
        await _terminals.WorkspacesAsync();
        _driver.Replies[ClusterCommandKinds.Definitions] = new ClusterReply(0, true, null,
            JsonSerializer.Serialize(new List<ChatDefinition> { new(7, "PW5", null) }));

        var reply = new Reply();
        await core.OnActionAsync(new ChatAction(ChatScreen.Ids.NewWorkspace + ":1", ["rtx-note ▸ infra"], Owner, LobbyId, reply));
        var picker = reply.Updates.Single();
        Assert.Contains("rtx-note ▸ infra", picker.Text);
        Assert.Equal(["PW5"], picker.Selects.Single().Options.Select(o => o.Label).ToArray());
        core.Dispose();
    }

    private ChatGatewayView Gateway() => new(_terminals);

    /// <summary>What ChatGatewayHost.LobbyAsync does, without the Avalonia host.</summary>
    private sealed class ChatGatewayView(IChatTerminals terminals)
    {
        public async Task<ChatOutMessage> LobbyAsync() => ChatScreen.Lobby(await terminals.WorkspacesAsync(), _ => false);
    }

    // ── fakes ──

    private sealed class FakeDriver : IClusterDriver
    {
        public bool Serving { get; set; } = true;
        public bool IsServing => Serving;
        public List<(string Node, string Kind, string Uid, string Arg)> Asked { get; } = [];
        public Dictionary<string, ClusterReply> Replies { get; } = [];
        public HashSet<string> Refuse { get; } = [];

        public Dictionary<string, List<ChatTab>> Tabs { get; } = new()
        {
            ["infra"] =
            [
                new("t-claude", "infra", "Claude", "Claude", true, "done", Resumable: true),
                new("t-cmd", "infra", "CMD", "CMD", true, "idle"),
            ],
            ["hermes"] = [new("t-hermes", "hermes", "hermes", "hermes", false, "not-started")],
        };

        public Task<IReadOnlyList<ClusterNodeView>> NodesAsync() => Task.FromResult<IReadOnlyList<ClusterNodeView>>(
        [
            new(Node, "rtx-note", "192.168.0.13", "windows", "1.34.0", "connected", "akka.tcp://x@192.168.0.13:25520", DateTime.UtcNow),
            new("gone00000000", "old-pc", "192.168.0.9", "windows", "1.30.0", "unreachable", "", DateTime.UtcNow),
        ]);

        public Task<ClusterReply> AskAsync(string nodeId, string kind, string uid = "", string arg = "", TimeSpan? timeout = null)
        {
            Assert.Equal(Node, nodeId);
            Asked.Add((nodeId, kind, uid, arg));
            if (Refuse.Contains(kind)) return Task.FromResult(new ClusterReply(0, false, "refused", null));
            if (kind == ClusterCommandKinds.Workspaces)
                return Task.FromResult(new ClusterReply(0, true, null, JsonSerializer.Serialize(
                    Tabs.Select(kv => new ChatWorkspace(kv.Key, @"C:\" + kv.Key, kv.Value)).ToList())));
            return Task.FromResult(Replies.TryGetValue(kind, out var r) ? r : new ClusterReply(0, true, null, null));
        }
    }

    private sealed class LocalTabs : IChatTerminals
    {
        public List<(string Uid, string Text)> Typed { get; } = [];
        private readonly ChatTab _tab = new("l-1", "local-ws", "sh", "PW7", true, "idle");
        public IReadOnlyList<ChatWorkspace> Workspaces() => [new ChatWorkspace("local-ws", @"C:\local", [_tab])];
        public ChatTab? Find(string uid) => uid == _tab.Uid ? _tab : null;
        public string? Screen(string uid) => uid == _tab.Uid ? "$ " : null;
        public bool SendText(string uid, string text)
        {
            if (uid != _tab.Uid) return false;
            Typed.Add((uid, text));
            return true;
        }
        public bool SendKey(string uid, TerminalControl key) => uid == _tab.Uid;
        public Task<bool> ChooseAsync(string uid, int optionIndex) => Task.FromResult(uid == _tab.Uid);
        public IReadOnlyList<ChatDefinition> Definitions() => [new(1, "Local CMD", null)];
        public Task<(string? Uid, string? Error)> NewTabAsync(string workspace, int definitionId, ResumeChoice resume)
            => Task.FromResult<(string?, string?)>((null, "not in this test"));
        public Task<string?> StartAsync(string uid, ResumeChoice resume) => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<ChatSession>> SessionsAsync(string uid) => Task.FromResult<IReadOnlyList<ChatSession>>([]);
        public Task<IReadOnlyList<ChatSession>> SessionsAsync(string workspace, int definitionId) => Task.FromResult<IReadOnlyList<ChatSession>>([]);
        public AgentReply? LastReply(string uid) => null;
    }

    private sealed class Reply : IChatReply
    {
        public List<ChatOutMessage> Updates { get; } = [];
        public Task DeferAsync(bool ephemeral) => Task.CompletedTask;
        public Task RespondAsync(ChatOutMessage message, bool ephemeral) => Task.CompletedTask;
        public Task UpdateAsync(ChatOutMessage message)
        {
            Updates.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class Platform : IChatPlatform
    {
        public List<(string Channel, ChatOutMessage Message)> Sent { get; } = [];
        public string Name => "fake";
        public ChatConnection Connection => ChatConnection.Connected;
        public string? LastError => null;
        public event Action<ChatConnection>? ConnectionChanged { add { } remove { } }
        public event Func<ChatCommand, Task>? CommandReceived { add { } remove { } }
        public event Func<ChatAction, Task>? ActionReceived { add { } remove { } }
        public event Func<ChatInbound, Task>? MessageReceived { add { } remove { } }
        public Task ConnectAsync(CancellationToken ct) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public string LinkTo(string channelId) => $"<#{channelId}>";
        public Task ReactAsync(string channelId, string messageId, string emoji, bool add) => Task.CompletedTask;
        public Task TypingAsync(string channelId) => Task.CompletedTask;
        public Task<bool> SendAsync(string channelId, ChatOutMessage message)
        {
            Sent.Add((channelId, message));
            return Task.FromResult(true);
        }
        public Task<string?> CreateThreadAsync(string parentChannelId, string name) => Task.FromResult<string?>("th-new");
    }
}
