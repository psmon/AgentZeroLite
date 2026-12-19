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
    public async Task The_lobby_lists_running_terminals_first_blocked_on_top()
    {
        var reply = new FakeReply();
        await _core.OnCommandAsync(new ChatCommand("ws", Owner, Lobby, reply));
        var card = reply.Responses.Single().Message;
        // Running ones across workspaces first (blocked on top), then the not-started ones one line per workspace.
        Assert.Contains("**▶ Active (2)**", card.Text);
        Assert.Contains("**○ Not started (2)**", card.Text);
        Assert.True(card.Text.IndexOf("infra/claude", StringComparison.Ordinal) < card.Text.IndexOf("infra/CMD", StringComparison.Ordinal));
        Assert.True(card.Text.IndexOf("infra/CMD", StringComparison.Ordinal) < card.Text.IndexOf("Not started", StringComparison.Ordinal));
        Assert.Contains("docs: zsh, claude", card.Text);
        var options = card.Selects.Single().Options;
        Assert.Equal(["uid-b", "uid-a", "uid-c", "uid-d"], options.Select(o => o.Value).ToArray());
        Assert.Contains(card.Buttons, b => b.Id == ChatScreen.Ids.New);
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
        var sent = _platform.Sent.Count;
        await _core.OnMessageAsync(new ChatInbound(Owner, thread, "dir\n", FromBot: false, MessageId: "m1"));
        Assert.Equal(("uid-a", "dir"), _terminals.Typed.Single());
        // A chat: 👀 on the message and "typing…", no snapshot yet — the turn is followed instead.
        Assert.Equal(sent, _platform.Sent.Count);
        Assert.Contains((thread, "m1", ChatGatewayCore.Ack, true), _platform.Reactions);
        Assert.Contains(thread, _platform.Typing);
        Assert.Equal(1, _core.WatchedTurns);
    }

    // ── a watched turn: the answer comes back as a message ──

    private static readonly DateTime T0 = DateTime.UtcNow;

    [Fact]
    public async Task An_agent_turn_ends_with_its_own_answer_and_a_check_mark()
    {
        var thread = await BindAsync("uid-b");
        _terminals.Reply = new Agent.Common.Agents.AgentReply("old answer", T0.AddMinutes(-5), "k-old");
        await _core.OnMessageAsync(new ChatInbound(Owner, thread, "fix the login", FromBot: false, MessageId: "m1"));
        var sent = _platform.Sent.Count;

        await _core.OnPassAsync([new ChatTabState("uid-b", "working", HasAgent: true)]);
        Assert.Equal(sent, _platform.Sent.Count);

        _terminals.Reply = new Agent.Common.Agents.AgentReply("Fixed **login.cs**; tests pass.", DateTime.UtcNow, "k-new");
        await _core.OnPassAsync([new ChatTabState("uid-b", "done", HasAgent: true)]);
        var answer = _platform.Sent.Last();
        Assert.Equal(thread, answer.Channel);
        Assert.StartsWith("💬 **infra/claude**", answer.Message.Text);
        Assert.Contains("Fixed **login.cs**; tests pass.", answer.Message.Text);
        Assert.Equal(ChatScreen.Ids.Show("uid-b"), answer.Message.Buttons.Single().Id);
        Assert.Contains((thread, "m1", ChatGatewayCore.Ack, false), _platform.Reactions);
        Assert.Contains((thread, "m1", ChatGatewayCore.Finished, true), _platform.Reactions);
        Assert.Equal(0, _core.WatchedTurns);
    }

    [Fact]
    public async Task The_previous_answer_is_never_posted_as_the_new_one()
    {
        var thread = await BindAsync("uid-b");
        _terminals.Reply = new Agent.Common.Agents.AgentReply("old answer", DateTime.UtcNow, "k-old");
        await _core.OnMessageAsync(new ChatInbound(Owner, thread, "hi", FromBot: false));
        await _core.OnPassAsync([new ChatTabState("uid-b", "done", HasAgent: true)]);
        Assert.DoesNotContain(_platform.Sent, s => s.Message.Text.Contains("old answer"));

        // …and when no new answer shows up, the screen comes after the grace.
        await _core.OnPassAsync([new ChatTabState("uid-b", "done", HasAgent: true)], DateTime.UtcNow + ChatGatewayCore.AnswerGrace + TimeSpan.FromSeconds(1));
        Assert.StartsWith("⌨", _platform.Sent.Last().Message.Text);
        Assert.Equal(0, _core.WatchedTurns);
    }

    [Fact]
    public async Task A_shell_turn_ends_when_its_screen_settles()
    {
        var thread = await BindAsync("uid-a");
        await _core.OnMessageAsync(new ChatInbound(Owner, thread, "dir", FromBot: false));
        var sent = _platform.Sent.Count;
        await _core.OnPassAsync([new ChatTabState("uid-a", "idle", HasAgent: false)], DateTime.UtcNow + TimeSpan.FromSeconds(1));
        Assert.Equal(sent, _platform.Sent.Count); // not settled yet
        await _core.OnPassAsync([new ChatTabState("uid-a", "idle", HasAgent: false)], DateTime.UtcNow + ChatGatewayCore.SettleFor + TimeSpan.FromSeconds(1));
        Assert.Contains("C:\\infra>dir", _platform.Sent.Last().Message.Text);
        Assert.Equal(0, _core.WatchedTurns);
    }

    [Fact]
    public async Task A_finished_alert_for_a_followed_turn_is_left_to_the_answer()
    {
        var thread = await BindAsync("uid-b");
        await _core.OnMessageAsync(new ChatInbound(Owner, thread, "go", FromBot: false));
        var sent = _platform.Sent.Count;
        await _core.OnAlertAsync(new ChatAlert("uid-b", "infra", "claude", AttentionKind.Done, null));
        Assert.Equal(sent, _platform.Sent.Count);
        await _core.OnAlertAsync(new ChatAlert("uid-b", "infra", "claude", AttentionKind.Blocked, null));
        Assert.Equal(sent + 1, _platform.Sent.Count); // an approval still comes through
    }

    [Fact]
    public async Task Show_under_an_answer_posts_a_new_snapshot()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Show("uid-a"), [], Owner, "th1", reply));
        Assert.Contains("C:\\infra>dir", reply.Responses.Single().Message.Text);
        Assert.False(reply.Responses.Single().Ephemeral);
        Assert.Empty(reply.Updates);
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

    // ── D3: terminals that do not run yet ──

    [Fact]
    public void A_not_started_agent_tab_offers_new_last_and_resume()
    {
        var agent = ChatScreen.Snapshot(_terminals.Find("uid-d")!, null, 40);
        Assert.Contains(agent.Buttons, b => b.Id == ChatScreen.Ids.Start("new", "uid-d"));
        Assert.Contains(agent.Buttons, b => b.Id == ChatScreen.Ids.Start("last", "uid-d"));
        Assert.Contains(agent.Buttons, b => b.Id == ChatScreen.Ids.ResumeList("uid-d"));

        var shell = ChatScreen.Snapshot(_terminals.Find("uid-c")!, null, 40);
        Assert.Contains(shell.Buttons, b => b.Id == ChatScreen.Ids.Start("new", "uid-c"));
        Assert.DoesNotContain(shell.Buttons, b => b.Id.StartsWith(ChatScreen.Ids.ResumeListPrefix));
    }

    [Fact]
    public async Task New_terminal_shell_flow_opens_starts_and_binds_a_thread()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.New, [], Owner, Lobby, reply));
        var wsPicker = reply.Responses.Single();
        Assert.True(wsPicker.Ephemeral);
        Assert.Contains(wsPicker.Message.Selects.Single().Options, o => o.Value == "docs");

        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.NewWorkspace, ["docs"], Owner, Lobby, reply));
        var defSelect = reply.Updates.Last().Selects.Single();
        Assert.StartsWith(ChatScreen.Ids.NewDefinitionPrefix, defSelect.Id);

        await _core.OnActionAsync(new ChatAction(defSelect.Id, ["1"], Owner, Lobby, reply));
        var (ws, def, resume) = _terminals.Opened.Single();
        Assert.Equal(("docs", 1), (ws, def));
        Assert.Null(resume.SessionId);
        var thread = _platform.Threads.Single();
        Assert.Equal("docs/CMD", thread.Name);
        Assert.Equal(thread.Id, _bindings.ByUid("uid-new1")!.ThreadId);
        Assert.Contains("🧵", reply.Updates.Last().Text);
    }

    [Fact]
    public async Task New_agent_terminal_asks_new_or_a_session_that_no_tab_has_open()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.NewWorkspace, ["docs"], Owner, Lobby, reply));
        await _core.OnActionAsync(new ChatAction(reply.Updates.Last().Selects.Single().Id, ["4"], Owner, Lobby, reply));
        var picker = reply.Updates.Last().Selects.Single();
        Assert.StartsWith(ChatScreen.Ids.NewSessionPrefix, picker.Id);
        Assert.Equal(["new", "s-last", "s-old"], picker.Options.Select(o => o.Value).ToArray());
        Assert.StartsWith("★", picker.Options[1].Label);

        await _core.OnActionAsync(new ChatAction(picker.Id, ["s-old"], Owner, Lobby, reply));
        Assert.Equal("s-old", _terminals.Opened.Single().Resume.SessionId);
    }

    [Fact]
    public async Task Last_session_reopens_the_tabs_own_conversation()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Start("last", "uid-d"), [], Owner, "th", reply));
        Assert.Equal("s-last", _terminals.Started.Single().Resume.SessionId);
        Assert.StartsWith("⟲ Reopened: fix the login bug", reply.Updates.Single().Text);
    }

    [Fact]
    public async Task Last_session_without_one_starts_new_and_says_so()
    {
        _terminals.SessionList = [];
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Start("last", "uid-d"), [], Owner, "th", reply));
        Assert.Null(_terminals.Started.Single().Resume.SessionId);
        Assert.Contains("no last conversation", reply.Updates.Single().Text);
    }

    [Fact]
    public async Task Resume_pick_starts_the_tab_and_posts_its_screen_to_the_thread()
    {
        var thread = await BindAsync("uid-d");
        var list = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.ResumeList("uid-d"), [], Owner, thread, list));
        var picker = list.Responses.Single();
        Assert.True(picker.Ephemeral);

        var pick = new FakeReply();
        await _core.OnActionAsync(new ChatAction(picker.Message.Selects.Single().Id, ["s-last"], Owner, thread, pick));
        Assert.Equal(("uid-d", "s-last"), (_terminals.Started.Single().Uid, _terminals.Started.Single().Resume.SessionId));
        Assert.StartsWith("⟲ Reopened", _platform.Sent.Last().Message.Text);
        Assert.Equal(thread, _platform.Sent.Last().Channel);
    }

    [Fact]
    public async Task A_watcher_cannot_start_terminals()
    {
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.Start("new", "uid-d"), [], "999", "th", new FakeReply()));
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.New, [], "999", Lobby, new FakeReply()));
        Assert.Empty(_terminals.Started);
        Assert.Empty(_terminals.Opened);
    }

    [Fact]
    public async Task An_expired_choice_says_so()
    {
        var reply = new FakeReply();
        await _core.OnActionAsync(new ChatAction(ChatScreen.Ids.NewDefinition("nope"), ["1"], Owner, Lobby, reply));
        Assert.Contains("expired", reply.Updates.Single().Text);
        Assert.Empty(_terminals.Opened);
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

        private readonly List<ChatTab> _tabs =
        [
            new("uid-a", "infra", "CMD", "CMD", true, "idle"),
            new("uid-b", "infra", "claude", "Claude", true, "blocked", Resumable: true),
            new("uid-c", "docs", "zsh", "PW7", false, "not-started"),
            new("uid-d", "docs", "claude", "Claude", false, "not-started", Resumable: true),
        ];

        public IReadOnlyList<ChatWorkspace> Workspaces() =>
            _tabs.GroupBy(t => t.Workspace).Select(g => new ChatWorkspace(g.Key, @"C:\" + g.Key, g.ToList())).ToList();

        public ChatTab? Find(string uid) => _tabs.FirstOrDefault(t => t.Uid == uid);

        // ── D3 ──
        public List<(string Workspace, int Definition, ResumeChoice Resume)> Opened { get; } = [];
        public List<(string Uid, ResumeChoice Resume)> Started { get; } = [];

        public IReadOnlyList<ChatSession> SessionList { get; set; } =
        [
            new("s-open", "already open elsewhere", DateTime.UtcNow, null, false, "infra/claude"),
            new("s-last", "fix the login bug", DateTime.UtcNow.AddHours(-1), null, true, null),
            new("s-old", "write the README", DateTime.UtcNow.AddDays(-2), "feature-x", false, null),
        ];

        public IReadOnlyList<ChatDefinition> Definitions() => [new(1, "CMD", null), new(4, "Claude", "Claude")];

        public Task<(string? Uid, string? Error)> NewTabAsync(string workspace, int definitionId, ResumeChoice resume)
        {
            Opened.Add((workspace, definitionId, resume));
            var uid = "uid-new" + Opened.Count;
            _tabs.Add(new ChatTab(uid, workspace, definitionId == 4 ? "Claude" : "CMD", definitionId == 4 ? "Claude" : "CMD", true, "running"));
            return Task.FromResult<(string?, string?)>((uid, null));
        }

        public Task<string?> StartAsync(string uid, ResumeChoice resume)
        {
            var i = _tabs.FindIndex(t => t.Uid == uid);
            if (i < 0) return Task.FromResult<string?>("that terminal is closed");
            Started.Add((uid, resume));
            _tabs[i] = _tabs[i] with { Started = true, State = "running" };
            return Task.FromResult<string?>(null);
        }

        public Task<IReadOnlyList<ChatSession>> SessionsAsync(string uid) => Task.FromResult(SessionList);
        public Task<IReadOnlyList<ChatSession>> SessionsAsync(string workspace, int definitionId) => Task.FromResult(SessionList);

        public Agent.Common.Agents.AgentReply? Reply { get; set; }
        public Agent.Common.Agents.AgentReply? LastReply(string uid) => Reply;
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

        public List<(string Channel, string Message, string Emoji, bool Add)> Reactions { get; } = [];
        public List<string> Typing { get; } = [];

        public Task ReactAsync(string channelId, string messageId, string emoji, bool add)
        {
            Reactions.Add((channelId, messageId, emoji, add));
            return Task.CompletedTask;
        }

        public Task TypingAsync(string channelId)
        {
            Typing.Add(channelId);
            return Task.CompletedTask;
        }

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
