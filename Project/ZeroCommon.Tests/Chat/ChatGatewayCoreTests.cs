using Agent.Common.Agents;
using Agent.Common.Chat;
using Xunit;

namespace ZeroCommon.Tests.Chat;

/// <summary>
/// The gateway's rules against a fake chat service and fake terminals: only the owner acts, a thread
/// is bound to a tab's uid and reused, a deleted thread is replaced, alerts reach the thread or the lobby.
/// </summary>
public class ChatGatewayCoreTests : IDisposable
{
    private const string Owner = "100";
    private const string Lobby = "200";
    private readonly string _bindingsFile = Path.Combine(Path.GetTempPath(), "az-chat-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly FakePlatform _platform = new();
    private readonly FakeTerminals _terminals = new();
    private readonly ChatBindingStore _bindings;
    private readonly ChatGatewayCore _core;
    private readonly ChatGatewaySettings _settings = new()
    {
        Enabled = true, BotToken = "t", GuildId = "1", LobbyChannelId = Lobby, OwnerUserId = Owner,
    };

    public ChatGatewayCoreTests()
    {
        _bindings = new ChatBindingStore(_bindingsFile);
        _core = new ChatGatewayCore(_platform, _terminals, () => _settings, _bindings, _ => Task.CompletedTask);
    }

    public void Dispose()
    {
        _core.Dispose();
        try { File.Delete(_bindingsFile); } catch { }
    }

    [Fact]
    public async Task A_non_owner_only_watches()
    {
        var reply = new FakeReply();
        await _core.OnCommandAsync(new ChatCommand("ws", "999", Lobby, reply));
        var (msg, ephemeral) = Assert.Single(reply.Responses);
        Assert.True(ephemeral);
        Assert.Equal(ChatGatewayCore.OwnerOnly, msg.Text);

        var action = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Pick + ":0", ["uid-a"], "999", Lobby, action));
        Assert.Equal(ChatGatewayCore.OwnerOnly, action.Responses.Single().Message.Text);
        Assert.Empty(_platform.Threads);
    }

    [Fact]
    public async Task The_lobby_lists_terminals_with_a_picker_blocked_first()
    {
        var reply = new FakeReply();
        await _core.OnCommandAsync(new ChatCommand("ws", Owner, Lobby, reply));
        var card = reply.Responses.Single().Message;
        Assert.Contains("**infra**", card.Text);
        Assert.Contains("claude", card.Text);
        var options = card.Selects.Single().Options;
        Assert.Equal("uid-b", options[0].Value); // blocked bubbles up
        Assert.Equal(3, options.Count);
    }

    [Fact]
    public async Task Commands_work_only_in_the_lobby_and_bound_threads()
    {
        var reply = new FakeReply();
        await _core.OnCommandAsync(new ChatCommand("ws", Owner, "elsewhere", reply));
        Assert.True(reply.Responses.Single().Ephemeral);
        Assert.Contains("lobby", reply.Responses.Single().Message.Text);
    }

    [Fact]
    public async Task Picking_a_terminal_opens_one_thread_and_reuses_it()
    {
        var first = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Pick + ":0", ["uid-a"], Owner, Lobby, first));
        var thread = Assert.Single(_platform.Threads);
        Assert.Equal("infra/CMD", thread.Name);
        Assert.Equal(Lobby, thread.Parent);
        Assert.Contains("C:\\infra>dir", _platform.Sent.Single(s => s.Channel == thread.Id).Message.Text);
        Assert.Contains("🧵", first.Responses.Last().Message.Text);
        Assert.Equal(thread.Id, _bindings.ByUid("uid-a")!.ThreadId);

        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Pick + ":0", ["uid-a"], Owner, Lobby, new FakeReply()));
        Assert.Single(_platform.Threads);
        Assert.Equal(2, _platform.Sent.Count(s => s.Channel == thread.Id));
    }

    [Fact]
    public async Task A_deleted_thread_is_replaced()
    {
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Pick + ":0", ["uid-a"], Owner, Lobby, new FakeReply()));
        var old = _platform.Threads.Single().Id;
        _platform.Gone.Add(old);

        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Pick + ":0", ["uid-a"], Owner, Lobby, new FakeReply()));
        Assert.Equal(2, _platform.Threads.Count);
        Assert.NotEqual(old, _bindings.ByUid("uid-a")!.ThreadId);
    }

    [Fact]
    public async Task Screen_in_a_thread_shows_that_terminal()
    {
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Pick + ":0", ["uid-b"], Owner, Lobby, new FakeReply()));
        var thread = _platform.Threads.Single().Id;
        var reply = new FakeReply();
        await _core.OnCommandAsync(new ChatCommand("screen", Owner, thread, reply));
        Assert.Contains("Do you want to proceed?", reply.Responses.Single().Message.Text);
        Assert.False(reply.Responses.Single().Ephemeral); // watchers see the screen too
    }

    [Fact]
    public async Task An_alert_goes_to_the_thread_with_a_ping_or_to_the_lobby_with_an_open_button()
    {
        await _core.OnAlertAsync(new ChatAlert("uid-b", "infra", "claude", AttentionKind.Blocked, null));
        var lobby = _platform.Sent.Single();
        Assert.Equal(Lobby, lobby.Channel);
        Assert.True(lobby.Message.MentionOwner);
        Assert.Equal(ChatScreen.Ids.Open("uid-b"), lobby.Message.Buttons.Single().Id);

        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Open("uid-b"), [], Owner, Lobby, new FakeReply()));
        var thread = _platform.Threads.Single().Id;
        await _core.OnAlertAsync(new ChatAlert("uid-b", "infra", "claude", AttentionKind.Done, null));
        var done = _platform.Sent.Last();
        Assert.Equal(thread, done.Channel);
        Assert.StartsWith("✅ Finished", done.Message.Text);
        Assert.True(done.Message.MentionOwner);
    }

    [Fact]
    public async Task Alerts_the_person_turned_off_are_not_sent()
    {
        _settings.OnDone = false;
        await _core.OnAlertAsync(new ChatAlert("uid-a", "infra", "CMD", AttentionKind.Done, null));
        Assert.Empty(_platform.Sent);
    }

    [Fact]
    public async Task A_closed_terminal_is_said_to_be_closed()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Pick + ":0", ["gone"], Owner, Lobby, reply));
        Assert.Contains("closed", reply.Responses.Last().Message.Text);
        Assert.Empty(_platform.Threads);
    }

    [Fact]
    public void Bindings_survive_a_restart()
    {
        _bindings.Bind(new ChatBinding("t1", "uid-a", "infra/CMD", DateTime.UtcNow));
        var reopened = new ChatBindingStore(_bindingsFile);
        Assert.Equal("t1", reopened.ByUid("UID-A")!.ThreadId);
        _bindings.Bind(new ChatBinding("t2", "uid-a", "infra/CMD", DateTime.UtcNow)); // one thread per tab
        Assert.Single(new ChatBindingStore(_bindingsFile).All);
    }

    // ── D2: typing, keys, approvals ──

    private async Task<string> BindAsync(string uid)
    {
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Pick + ":0", [uid], Owner, Lobby, new FakeReply()));
        return _bindings.ByUid(uid)!.ThreadId;
    }

    [Fact]
    public async Task The_owners_message_in_a_thread_is_typed_into_its_terminal()
    {
        var thread = await BindAsync("uid-a");
        await _core.OnMessageAsync(new ChatInbound(Owner, thread, "dir\n", FromBot: false));
        Assert.Equal(("uid-a", "dir"), _terminals.Typed.Single());
        Assert.StartsWith("⌨", _platform.Sent.Last().Message.Text);
        Assert.Equal(thread, _platform.Sent.Last().Channel);
    }

    [Fact]
    public async Task Watchers_bots_and_the_lobby_do_not_type()
    {
        var thread = await BindAsync("uid-a");
        await _core.OnMessageAsync(new ChatInbound("999", thread, "rm -rf /", FromBot: false));
        await _core.OnMessageAsync(new ChatInbound(Owner, thread, "echo hi", FromBot: true));
        await _core.OnMessageAsync(new ChatInbound(Owner, Lobby, "dir", FromBot: false));
        await _core.OnMessageAsync(new ChatInbound(Owner, "unbound", "dir", FromBot: false));
        Assert.Empty(_terminals.Typed);
    }

    [Fact]
    public async Task A_key_button_presses_the_key_and_redraws_its_own_snapshot()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Key("ctrlc", "uid-a"), [], Owner, "th1", reply));
        Assert.Equal(("uid-a", Agent.Common.Services.TerminalControl.Interrupt), _terminals.Keys.Single());
        Assert.StartsWith("⌨ Ctrl+C", reply.Updates.Single().Text);
        Assert.Empty(reply.Responses);
    }

    [Fact]
    public async Task A_watcher_cannot_press_keys()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Key("enter", "uid-a"), [], "999", "th1", reply));
        Assert.Empty(_terminals.Keys);
        Assert.Equal(ChatGatewayCore.OwnerOnly, reply.Responses.Single().Message.Text);
    }

    [Fact]
    public async Task An_approval_button_answers_the_menu_it_was_drawn_for()
    {
        var stamp = ChatScreen.Approval(_terminals.Screen("uid-b"))!.Value.Stamp;
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Approve("uid-b", 1, stamp), [], Owner, "th1", reply));
        Assert.Equal(("uid-b", 1), _terminals.Choices.Single());
        Assert.StartsWith("✔ 2. No", reply.Updates.Single().Text);
    }

    [Fact]
    public async Task A_press_after_the_menu_changed_sends_nothing()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Approve("uid-b", 0, "deadbeef"), [], Owner, "th1", reply));
        Assert.Empty(_terminals.Choices);
        Assert.True(reply.Responses.Single().Ephemeral);
        Assert.Contains("no longer on the screen", reply.Responses.Single().Message.Text);

        // …and a menu-shaped stamp on a screen with no menu at all
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Approve("uid-a", 0, "deadbeef"), [], Owner, "th1", new FakeReply()));
        Assert.Empty(_terminals.Choices);
    }

    [Fact]
    public async Task Refresh_updates_the_snapshot_in_place()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Screen("uid-a"), [], Owner, "th1", reply));
        Assert.Contains("C:\\infra>dir", reply.Updates.Single().Text);
        Assert.Empty(reply.Responses);
    }

    // ── fakes ──

    private sealed class FakeTerminals : IChatTerminals
    {
        public List<(string Uid, string Text)> Typed { get; } = [];
        public List<(string Uid, Agent.Common.Services.TerminalControl Key)> Keys { get; } = [];
        public List<(string Uid, int Index)> Choices { get; } = [];

        public bool SendText(string uid, string text)
        {
            if (Find(uid) is not { Started: true }) return false;
            Typed.Add((uid, text));
            return true;
        }

        public bool SendKey(string uid, Agent.Common.Services.TerminalControl key)
        {
            if (Find(uid) is not { Started: true }) return false;
            Keys.Add((uid, key));
            return true;
        }

        public Task<bool> ChooseAsync(string uid, int optionIndex)
        {
            Choices.Add((uid, optionIndex));
            return Task.FromResult(true);
        }

        private readonly List<ChatWorkspace> _ws =
        [
            new("infra", @"C:\infra",
            [
                new ChatTab("uid-a", "infra", "CMD", "CMD", true, "idle"),
                new ChatTab("uid-b", "infra", "claude", "Claude", true, "blocked"),
            ]),
            new("docs", @"C:\docs", [new ChatTab("uid-c", "docs", "zsh", "PW7", false, "not-started")]),
        ];

        public IReadOnlyList<ChatWorkspace> Workspaces() => _ws;
        public ChatTab? Find(string uid) => _ws.SelectMany(w => w.Tabs).FirstOrDefault(t => t.Uid == uid);
        public string? Screen(string uid) => uid switch
        {
            "uid-a" => "C:\\infra>dir\n file.txt\nC:\\infra>",
            "uid-b" => "Bash(rm -rf build)\n\x1b[1mDo you want to proceed?\x1b[0m\n❯ 1. Yes\n  2. No",
            _ => null,
        };
    }

    private sealed class FakeReply : IChatReply
    {
        public List<(ChatOutMessage Message, bool Ephemeral)> Responses { get; } = [];
        public List<ChatOutMessage> Updates { get; } = [];
        public Task DeferAsync(bool ephemeral) => Task.CompletedTask;
        public Task UpdateAsync(ChatOutMessage message)
        {
            Updates.Add(message);
            return Task.CompletedTask;
        }
        public Task RespondAsync(ChatOutMessage message, bool ephemeral)
        {
            Responses.Add((message, ephemeral));
            return Task.CompletedTask;
        }
    }

    private sealed class FakePlatform : IChatPlatform
    {
        public List<(string Id, string Parent, string Name)> Threads { get; } = [];
        public List<(string Channel, ChatOutMessage Message)> Sent { get; } = [];
        public HashSet<string> Gone { get; } = [];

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

        public Task<bool> SendAsync(string channelId, ChatOutMessage message)
        {
            if (Gone.Contains(channelId)) return Task.FromResult(false);
            Sent.Add((channelId, message));
            return Task.FromResult(true);
        }

        public Task<string?> CreateThreadAsync(string parentChannelId, string name)
        {
            var id = "th" + (Threads.Count + 1);
            Threads.Add((id, parentChannelId, name));
            return Task.FromResult<string?>(id);
        }
    }
}
