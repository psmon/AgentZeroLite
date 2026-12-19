using Agent.Common.Agents;

namespace Agent.Common.Chat;

/// <summary>
/// The gateway's rules, with no chat service and no window in it (both are behind interfaces, so the
/// rules are tested headlessly). One lobby channel lists the terminals; choosing one opens a thread
/// bound to that tab's uid; the thread gets the tab's screen and its alerts. Only the owner acts —
/// everyone else who can see the channel watches (decided 2026-12-08: who can see it is the server's
/// business). D1 reads; D2 types — the owner's message in a thread is the terminal's input, keys and approval
/// options are buttons under each snapshot (<c>Docs/agent-hermes/01-discord-gateway-strategy.md</c>).
///
/// Message bodies are never logged — ids, kinds and lengths only (Hermes' rule: logs get uploaded).
/// </summary>
public sealed class ChatGatewayCore : IDisposable
{
    private readonly IChatPlatform _platform;
    private readonly IChatTerminals _terminals;
    private readonly Func<ChatGatewaySettings> _settings;
    private readonly ChatBindingStore _bindings;
    private readonly SemaphoreSlim _threadGate = new(1, 1);
    private readonly Func<TimeSpan, Task> _delay;

    /// <summary>How long a terminal gets to draw what it was sent before the snapshot is taken.</summary>
    public static readonly TimeSpan AfterInput = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan AfterKey = TimeSpan.FromMilliseconds(600);
    public static readonly TimeSpan AfterChoice = TimeSpan.FromMilliseconds(1200);

    /// <param name="delay">Waits for the terminal to redraw; tests pass one that returns at once.</param>
    public ChatGatewayCore(IChatPlatform platform, IChatTerminals terminals, Func<ChatGatewaySettings> settings,
        ChatBindingStore bindings, Func<TimeSpan, Task>? delay = null)
    {
        _platform = platform;
        _terminals = terminals;
        _settings = settings;
        _bindings = bindings;
        _delay = delay ?? (t => Task.Delay(t));
        _platform.CommandReceived += OnCommandAsync;
        _platform.ActionReceived += OnActionAsync;
        _platform.MessageReceived += OnMessageAsync;
    }

    public void Dispose()
    {
        _platform.CommandReceived -= OnCommandAsync;
        _platform.ActionReceived -= OnActionAsync;
        _platform.MessageReceived -= OnMessageAsync;
    }

    // ── typing (D2): a message in a bound thread is input to its terminal ──

    /// <summary>
    /// The owner's message in a terminal's thread is typed into it, Enter included, and the screen after it
    /// comes back as a new message. Anyone else's message is left alone — watchers may talk in the thread.
    /// </summary>
    public async Task OnMessageAsync(ChatInbound message)
    {
        if (message.FromBot || message.Text.Trim().Length == 0) return;
        var binding = _bindings.ByThread(message.ChannelId);
        if (binding is null || !IsOwner(message.UserId)) return;

        var text = message.Text.TrimEnd('\r', '\n');
        var before = await _terminals.ScreenAsync(binding.Uid);
        if (!await _terminals.SendTextAsync(binding.Uid, text))
        {
            await _platform.SendAsync(binding.ThreadId, await SnapshotOfAsync(binding.Uid, "⌨ Not sent — the terminal is not running"));
            return;
        }
        Note($"input to {Short(binding.Uid)} | {text.Length} chars");
        // A chat, not a terminal: 👀 says it arrived, "typing…" while the agent works, and the answer comes back as a
        // message when the turn ends (OnPassAsync). The 🔄 button stays for when that is not detected.
        _turns[binding.Uid] = new Turn(binding.ThreadId, message.MessageId, DateTime.UtcNow, before, (await _terminals.LastReplyAsync(binding.Uid))?.Key);
        if (message.MessageId is { } id) await _platform.ReactAsync(binding.ThreadId, id, Ack, add: true);
        await _platform.TypingAsync(binding.ThreadId);
    }

    // ── a watched turn: from the owner's message to the answer ──

    public const string Ack = "👀";
    public const string Finished = "✅";

    /// <summary>How long a watched turn may run before the gateway gives up following it (the terminal keeps going).</summary>
    public static readonly TimeSpan TurnLimit = TimeSpan.FromMinutes(30);

    /// <summary>A screen that has not changed for this long counts as settled (a shell's command finished).</summary>
    public static readonly TimeSpan SettleFor = TimeSpan.FromSeconds(3);

    /// <summary>An agent that went quiet with no answer in its log yet is shown as its screen after this long.</summary>
    public static readonly TimeSpan AnswerGrace = TimeSpan.FromSeconds(8);

    private sealed class Turn(string threadId, string? messageId, DateTime sinceUtc, string? screenBefore, string? replyBefore)
    {
        public string ThreadId { get; } = threadId;
        public string? MessageId { get; } = messageId;
        public DateTime SinceUtc { get; } = sinceUtc;
        public string? ReplyBefore { get; } = replyBefore;
        public string? LastScreen { get; set; } = screenBefore;
        public DateTime ScreenSinceUtc { get; set; } = sinceUtc;
        public bool SawWorking { get; set; }
        public DateTime? QuietSinceUtc { get; set; }
        public DateTime TypingAtUtc { get; set; } = sinceUtc;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Turn> _turns = new(StringComparer.OrdinalIgnoreCase);
    private int _inPass;

    /// <summary>Turns being followed (for the page and tests).</summary>
    public int WatchedTurns => _turns.Count;

    /// <summary>
    /// One detection pass (every ~1.5 s): each watched turn either keeps "typing…" up, or ends — with the agent's own
    /// answer from its log, or (a shell, or an agent whose answer cannot be read) with the screen once it settles.
    /// </summary>
    public async Task OnPassAsync(IReadOnlyList<ChatTabState> states, DateTime? nowUtc = null)
    {
        if (_turns.IsEmpty || Interlocked.Exchange(ref _inPass, 1) == 1) return;
        try
        {
            var now = nowUtc ?? DateTime.UtcNow;
            foreach (var (uid, turn) in _turns.ToList())
            {
                var state = states.FirstOrDefault(s => string.Equals(s.Uid, uid, StringComparison.OrdinalIgnoreCase));
                // Not in the window's pass: a cluster client's tab, whose state comes from its own tracker. An agent there
                // (a resumable definition) keeps its own log, which the client reads for its answer.
                if (state is null && await _terminals.FindAsync(uid) is { } elsewhere)
                    state = new ChatTabState(uid, elsewhere.State, HasAgent: elsewhere.Resumable);
                if (state is null || now - turn.SinceUtc > TurnLimit)
                {
                    await EndTurnAsync(uid, turn, state is null ? "this terminal is closed" : "stopped following — 🔄 shows it now", null);
                    continue;
                }

                if (state.State == "working") turn.SawWorking = true;

                // The agent's answer, as soon as its log has one newer than the message.
                if (state.HasAgent && state.State is not ("working" or "blocked")
                    && await _terminals.LastReplyAsync(uid) is { } reply && reply.Key != turn.ReplyBefore && reply.AtUtc >= turn.SinceUtc.AddSeconds(-2))
                {
                    await EndTurnAsync(uid, turn, null, reply.Text);
                    continue;
                }

                if (state.State is "working")
                {
                    turn.QuietSinceUtc = null;
                    if (now - turn.TypingAtUtc >= TimeSpan.FromSeconds(8))
                    {
                        turn.TypingAtUtc = now;
                        await _platform.TypingAsync(turn.ThreadId);
                    }
                    continue;
                }
                if (state.State is "blocked") continue; // the approval card comes through the alert path

                // Not working: an agent gets a grace for its answer to reach the log; a shell is done once its screen settles.
                turn.QuietSinceUtc ??= now;
                var screen = await _terminals.ScreenAsync(uid);
                if (screen != turn.LastScreen)
                {
                    turn.LastScreen = screen;
                    turn.ScreenSinceUtc = now;
                }
                var settled = now - turn.ScreenSinceUtc >= SettleFor && now - turn.SinceUtc >= SettleFor;
                var gaveUp = state.HasAgent && now - turn.QuietSinceUtc.Value >= AnswerGrace && (turn.SawWorking || now - turn.SinceUtc >= AnswerGrace);
                if ((!state.HasAgent && settled) || gaveUp) await EndTurnAsync(uid, turn, null, null);
            }
        }
        finally
        {
            Volatile.Write(ref _inPass, 0);
        }
    }

    /// <summary>The answer (or the screen) into the thread, ✅ on the message, and the turn forgotten.</summary>
    private async Task EndTurnAsync(string uid, Turn turn, string? note, string? answer)
    {
        _turns.TryRemove(uid, out _);
        var tab = await _terminals.FindAsync(uid);
        if (answer is not null && tab is not null)
        {
            foreach (var message in ChatScreen.Reply(tab, answer)) await _platform.SendAsync(turn.ThreadId, message);
            Note($"answer from {Short(uid)} | {answer.Length} chars");
        }
        else
        {
            await _platform.SendAsync(turn.ThreadId, await SnapshotOfAsync(uid, note is null ? "⌨" : "⌨ " + note));
            Note($"screen of {Short(uid)} after input{(note is null ? "" : " — " + note)}");
        }
        if (turn.MessageId is { } id)
        {
            await _platform.ReactAsync(turn.ThreadId, id, Ack, add: false);
            await _platform.ReactAsync(turn.ThreadId, id, Finished, add: true);
        }
    }

    /// <summary>A line for the page and the log about what the gateway did (no message bodies).</summary>
    public event Action<string>? Activity;

    private ChatGatewaySettings S => _settings();

    private bool IsOwner(string userId) => userId.Trim() == S.OwnerUserId.Trim();

    private bool IsLobby(string channelId) => channelId == S.LobbyChannelId.Trim();

    // ── commands: /az ws, /az screen ──

    public async Task OnCommandAsync(ChatCommand command)
    {
        if (!IsOwner(command.UserId))
        {
            await command.Reply.RespondAsync(new ChatOutMessage(OwnerOnly), ephemeral: true);
            Note($"refused {command.Name} from a non-owner");
            return;
        }
        var binding = _bindings.ByThread(command.ChannelId);
        if (!IsLobby(command.ChannelId) && binding is null)
        {
            await command.Reply.RespondAsync(new ChatOutMessage(
                $"This works in the lobby {_platform.LinkTo(S.LobbyChannelId)} and the terminal threads under it."), ephemeral: true);
            return;
        }

        switch (command.Name)
        {
            case "ws":
                await command.Reply.RespondAsync(await LobbyCardAsync(), ephemeral: false);
                Note("lobby listed");
                break;
            case "screen" when binding is not null:
                await command.Reply.RespondAsync(await SnapshotOfAsync(binding.Uid), ephemeral: false);
                Note($"screen of {Short(binding.Uid)}");
                break;
            case "screen":
                await command.Reply.RespondAsync(new ChatOutMessage("Use /az screen inside a terminal's thread — pick one with /az ws."), ephemeral: true);
                break;
            default:
                await command.Reply.RespondAsync(new ChatOutMessage($"Unknown command '{command.Name}'."), ephemeral: true);
                break;
        }
    }

    // ── buttons and lists ──

    public async Task OnActionAsync(ChatAction action)
    {
        if (!IsOwner(action.UserId))
        {
            await action.Reply.RespondAsync(new ChatOutMessage(OwnerOnly), ephemeral: true);
            Note($"refused an action from a non-owner");
            return;
        }

        if (action.Id == ChatScreen.Ids.Lobby)
        {
            await action.Reply.RespondAsync(await LobbyCardAsync(), ephemeral: false);
            return;
        }
        if (action.Id.StartsWith(ChatScreen.Ids.Pick, StringComparison.Ordinal) && action.Values.Count > 0)
        {
            await OpenThreadAsync(action.Values[0], action.Reply);
            return;
        }
        if (action.Id.StartsWith(ChatScreen.Ids.OpenPrefix, StringComparison.Ordinal))
        {
            await OpenThreadAsync(action.Id[ChatScreen.Ids.OpenPrefix.Length..], action.Reply);
            return;
        }
        if (action.Id.StartsWith(ChatScreen.Ids.ScreenPrefix, StringComparison.Ordinal))
        {
            // The refresh button updates its own snapshot rather than adding one per press.
            var uid = action.Id[ChatScreen.Ids.ScreenPrefix.Length..];
            await action.Reply.DeferAsync(ephemeral: false);
            await action.Reply.UpdateAsync(await SnapshotOfAsync(uid));
            Note($"screen of {Short(uid)}");
            return;
        }
        if (action.Id.StartsWith(ChatScreen.Ids.ShowPrefix, StringComparison.Ordinal))
        {
            // Under an answer: a new snapshot message, so the answer above stays as it was.
            var uid = action.Id[ChatScreen.Ids.ShowPrefix.Length..];
            await action.Reply.RespondAsync(await SnapshotOfAsync(uid), ephemeral: false);
            Note($"screen of {Short(uid)}");
            return;
        }
        if (action.Id.StartsWith(ChatScreen.Ids.KeyPrefix, StringComparison.Ordinal))
        {
            await PressKeyAsync(action);
            return;
        }
        if (await StartFlowAsync(action)) return;
        if (action.Id.StartsWith(ChatScreen.Ids.ApprovePrefix, StringComparison.Ordinal))
        {
            await ChooseAsync(action);
            return;
        }
        await action.Reply.RespondAsync(new ChatOutMessage("That button is from an older version."), ephemeral: true);
    }

    /// <summary>
    /// The tab's thread — reused when it is still there, opened when not — and a snapshot posted in it.
    /// A thread deleted by hand is noticed by the failed post and replaced.
    /// </summary>
    private async Task OpenThreadAsync(string uid, IChatReply reply)
    {
        await reply.DeferAsync(ephemeral: true);
        var tab = await _terminals.FindAsync(uid);
        if (tab is null)
        {
            await reply.RespondAsync(new ChatOutMessage("That terminal is closed. /az ws lists what is open."), ephemeral: true);
            return;
        }

        string? threadId;
        await _threadGate.WaitAsync();
        try
        {
            threadId = _bindings.ByUid(uid)?.ThreadId;
            var snapshot = await SnapshotOfAsync(uid);
            if (threadId is not null && !await _platform.SendAsync(threadId, snapshot))
            {
                Note($"thread {threadId} for {Short(uid)} is gone — opening a new one");
                _bindings.RemoveThread(threadId);
                threadId = null;
            }
            if (threadId is null)
            {
                var name = ThreadName(tab);
                threadId = await _platform.CreateThreadAsync(S.LobbyChannelId.Trim(), name);
                if (threadId is null)
                {
                    await reply.RespondAsync(new ChatOutMessage(
                        "Could not open a thread — the bot needs Create Public Threads and Send Messages in Threads in the lobby."), ephemeral: true);
                    return;
                }
                _bindings.Bind(new ChatBinding(threadId, uid, name, DateTime.UtcNow));
                await _platform.SendAsync(threadId, snapshot);
                Note($"thread {threadId} opened for {Short(uid)}");
            }
        }
        finally
        {
            _threadGate.Release();
        }
        await reply.RespondAsync(new ChatOutMessage($"🧵 {_platform.LinkTo(threadId)}"), ephemeral: true);
    }

    /// <summary><c>az:key:&lt;name&gt;:&lt;uid&gt;</c> — one key, then the snapshot it sits on is redrawn.</summary>
    private async Task PressKeyAsync(ChatAction action)
    {
        var rest = action.Id[ChatScreen.Ids.KeyPrefix.Length..];
        var colon = rest.IndexOf(':');
        var name = colon > 0 ? rest[..colon] : "";
        var uid = colon > 0 ? rest[(colon + 1)..] : "";
        var key = ChatScreen.Keys.FirstOrDefault(k => k.Name == name);
        if (key.Label is null)
        {
            await action.Reply.RespondAsync(new ChatOutMessage("Unknown key."), ephemeral: true);
            return;
        }
        await action.Reply.DeferAsync(ephemeral: false);
        if (!await _terminals.SendKeyAsync(uid, key.Key))
        {
            await action.Reply.UpdateAsync(await SnapshotOfAsync(uid, "⌨ Not sent — the terminal is not running"));
            return;
        }
        Note($"key {name} to {Short(uid)}");
        await _delay(AfterKey);
        await action.Reply.UpdateAsync(await SnapshotOfAsync(uid, $"⌨ {key.Label}"));
    }

    /// <summary>
    /// <c>az:ap:&lt;index&gt;:&lt;stamp&gt;:&lt;uid&gt;</c> — answer the approval menu, but only if the screen still shows the
    /// menu the button was drawn for: a press that arrives after the prompt went away, or after another prompt
    /// took its place, must not send arrows and Enter into whatever is there now.
    /// </summary>
    private async Task ChooseAsync(ChatAction action)
    {
        var parts = action.Id[ChatScreen.Ids.ApprovePrefix.Length..].Split(':', 3);
        if (parts.Length != 3 || !int.TryParse(parts[0], out var index))
        {
            await action.Reply.RespondAsync(new ChatOutMessage("That button is from an older version."), ephemeral: true);
            return;
        }
        var (stamp, uid) = (parts[1], parts[2]);
        var now = ChatScreen.Approval(await _terminals.ScreenAsync(uid));
        if (now is null || now.Value.Stamp != stamp)
        {
            await action.Reply.RespondAsync(new ChatOutMessage(
                "That question is no longer on the screen — nothing was sent. 🔄 shows what is there now."), ephemeral: true);
            Note($"stale approval press for {Short(uid)} ignored");
            return;
        }
        await action.Reply.DeferAsync(ephemeral: false);
        if (!await _terminals.ChooseAsync(uid, index))
        {
            await action.Reply.UpdateAsync(await SnapshotOfAsync(uid, "⌨ Not sent — the terminal is not running"));
            return;
        }
        var label = index < now.Value.Options.Count ? $"{now.Value.Options[index].Number}. {now.Value.Options[index].Text}" : $"#{index + 1}";
        Note($"approval option {index + 1} to {Short(uid)}");
        await _delay(AfterChoice);
        await action.Reply.UpdateAsync(await SnapshotOfAsync(uid, $"✔ {Clip(label, 80)}"));
    }

    // ── D3: terminals that do not run yet ──

    /// <summary>A pending "new terminal" choice: the workspace, then the definition. Kept for the pickers' short life.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Workspace, int? Definition)> _pending = new();

    /// <summary>How long a terminal gets to start (an agent CLI draws its first screen) before its snapshot.</summary>
    public static readonly TimeSpan AfterStart = TimeSpan.FromSeconds(3);

    private async Task<bool> StartFlowAsync(ChatAction action)
    {
        var id = action.Id;
        var value = action.Values.Count > 0 ? action.Values[0] : "";

        // ➕ New terminal (lobby) → which workspace
        if (id == ChatScreen.Ids.New)
        {
            await action.Reply.RespondAsync(ChatScreen.WorkspacePicker(await _terminals.WorkspacesAsync()), ephemeral: true);
            return true;
        }
        // workspace chosen → which definition
        // (one list per machine when a cluster's clients are in it: az:nw, az:nw:1, …)
        if (id == ChatScreen.Ids.NewWorkspace || id.StartsWith(ChatScreen.Ids.NewWorkspace + ":", StringComparison.Ordinal))
        {
            var token = Remember(value, null);
            // A cluster client's definitions are a round trip away the first time.
            await action.Reply.DeferAsync(ephemeral: true);
            await action.Reply.UpdateAsync(ChatScreen.DefinitionPicker(token, value, await _terminals.DefinitionsAsync(value)));
            return true;
        }
        // definition chosen → an agent asks new-or-resume; a shell starts now
        if (id.StartsWith(ChatScreen.Ids.NewDefinitionPrefix, StringComparison.Ordinal))
        {
            if (!_pending.TryGetValue(id[ChatScreen.Ids.NewDefinitionPrefix.Length..], out var ws) || !int.TryParse(value, out var defId))
            {
                await action.Reply.UpdateAsync(new ChatOutMessage("That choice expired — press ➕ New terminal again."));
                return true;
            }
            var def = (await _terminals.DefinitionsAsync(ws.Workspace)).FirstOrDefault(d => d.Id == defId);
            if (def?.Agent is not null)
            {
                await action.Reply.DeferAsync(ephemeral: true);
                var sessions = await _terminals.SessionsAsync(ws.Workspace, defId);
                if (sessions.Count > 0)
                {
                    var token = Remember(ws.Workspace, defId);
                    await action.Reply.UpdateAsync(ChatScreen.SessionPicker(ChatScreen.Ids.NewSession(token), $"{ws.Workspace} · {def.Name}", sessions));
                    return true;
                }
            }
            await NewTabAsync(action.Reply, ws.Workspace, defId, ResumeChoice.New);
            return true;
        }
        // conversation chosen for the new tab
        if (id.StartsWith(ChatScreen.Ids.NewSessionPrefix, StringComparison.Ordinal))
        {
            if (!_pending.TryGetValue(id[ChatScreen.Ids.NewSessionPrefix.Length..], out var pick) || pick.Definition is not { } defId)
            {
                await action.Reply.UpdateAsync(new ChatOutMessage("That choice expired — press ➕ New terminal again."));
                return true;
            }
            await NewTabAsync(action.Reply, pick.Workspace, defId, value is "new" or "" ? ResumeChoice.New : ResumeChoice.Session(value));
            return true;
        }
        // a not-started tab's thread: ▶ Start new / ⟲ Last session
        if (id.StartsWith(ChatScreen.Ids.StartPrefix, StringComparison.Ordinal))
        {
            var rest = id[ChatScreen.Ids.StartPrefix.Length..];
            var colon = rest.IndexOf(':');
            if (colon < 0) return false;
            var (mode, uid) = (rest[..colon], rest[(colon + 1)..]);
            await action.Reply.DeferAsync(ephemeral: false);
            var choice = ResumeChoice.New;
            var lead = "▶ Started";
            if (mode == "last")
            {
                var last = (await _terminals.SessionsAsync(uid)).FirstOrDefault(s => s.TabLast && s.OpenIn is null);
                choice = last is null ? ResumeChoice.New : ResumeChoice.Session(last.Id);
                lead = last is null ? "▶ Started new — this tab has no last conversation" : $"⟲ Reopened: {Clip(last.Headline, 80)}";
            }
            await StartTabAsync(uid, choice, lead, action.Reply.UpdateAsync);
            return true;
        }
        // Resume… → the tab's conversations
        if (id.StartsWith(ChatScreen.Ids.ResumeListPrefix, StringComparison.Ordinal))
        {
            var uid = id[ChatScreen.Ids.ResumeListPrefix.Length..];
            var tab = await _terminals.FindAsync(uid);
            await action.Reply.DeferAsync(ephemeral: true);
            var sessions = await _terminals.SessionsAsync(uid);
            await action.Reply.RespondAsync(ChatScreen.SessionPicker(ChatScreen.Ids.ResumePick(uid),
                tab is null ? "terminal" : $"{tab.Workspace}/{tab.Title}", sessions), ephemeral: true);
            return true;
        }
        if (id.StartsWith(ChatScreen.Ids.ResumePickPrefix, StringComparison.Ordinal))
        {
            var uid = id[ChatScreen.Ids.ResumePickPrefix.Length..];
            await action.Reply.DeferAsync(ephemeral: true);
            var choice = value is "new" or "" ? ResumeChoice.New : ResumeChoice.Session(value);
            // The picker is a private note; the snapshot goes to the thread, where the terminal lives.
            await StartTabAsync(uid, choice, value is "new" or "" ? "▶ Started new" : "⟲ Reopened a conversation",
                async snapshot =>
                {
                    await action.Reply.UpdateAsync(new ChatOutMessage(snapshot.Text.StartsWith("⚠") ? snapshot.Text : "✔ Starting — see the thread."));
                    if (_bindings.ByUid(uid) is { } binding) await _platform.SendAsync(binding.ThreadId, snapshot);
                });
            return true;
        }
        return false;
    }

    /// <summary>Open a tab, start it, bind a thread to it, and point the person there.</summary>
    private async Task NewTabAsync(IChatReply reply, string workspace, int definitionId, ResumeChoice resume)
    {
        await reply.DeferAsync(ephemeral: true);
        var (uid, error) = await _terminals.NewTabAsync(workspace, definitionId, resume);
        if (uid is null)
        {
            await reply.UpdateAsync(new ChatOutMessage("⚠ " + (error ?? "could not open the terminal")));
            return;
        }
        Note($"new tab {Short(uid)} in a workspace, resume={(resume.SessionId is null ? "new" : "session")}");
        await _delay(AfterStart);
        var tab = await _terminals.FindAsync(uid);
        string? threadId = null;
        if (tab is not null)
        {
            var name = ThreadName(tab);
            threadId = await _platform.CreateThreadAsync(S.LobbyChannelId.Trim(), name);
            if (threadId is not null)
            {
                _bindings.Bind(new ChatBinding(threadId, uid, name, DateTime.UtcNow));
                await _platform.SendAsync(threadId, await SnapshotOfAsync(uid, "▶ Started"));
            }
        }
        await reply.UpdateAsync(new ChatOutMessage(threadId is null
            ? "▶ Started — but no thread could be opened (Create Public Threads in the lobby?)."
            : $"▶ Started · 🧵 {_platform.LinkTo(threadId)}"));
    }

    /// <summary>Start a not-started tab and show its first screen through <paramref name="show"/>.</summary>
    private async Task StartTabAsync(string uid, ResumeChoice choice, string lead, Func<ChatOutMessage, Task> show)
    {
        var error = await _terminals.StartAsync(uid, choice);
        if (error is not null)
        {
            await show(await SnapshotOfAsync(uid, "⚠ " + error));
            return;
        }
        Note($"start {Short(uid)} resume={(choice.SessionId is null ? "new" : "session")}");
        await _delay(AfterStart);
        await show(await SnapshotOfAsync(uid, lead));
    }

    private string Remember(string workspace, int? definition)
    {
        if (_pending.Count > 200) _pending.Clear();
        var token = Guid.NewGuid().ToString("N")[..10];
        _pending[token] = (workspace, definition);
        return token;
    }

    // ── alerts ──

    /// <summary>
    /// A terminal wants its person: into its thread with a snapshot (pinging the owner for an approval or a
    /// finished turn), or — no thread yet — one line in the lobby with a button that opens one.
    /// </summary>
    public async Task OnAlertAsync(ChatAlert alert)
    {
        var s = S;
        var wanted = alert.Kind switch
        {
            AttentionKind.Blocked => s.OnBlocked,
            AttentionKind.Done => s.OnDone,
            AttentionKind.Notify => s.OnNotify,
            _ => false,
        };
        if (!wanted) return;
        // A turn the gateway is following ends with the agent's answer (OnPassAsync) — a "finished" snapshot too would say it twice.
        if (alert.Kind == AttentionKind.Done && _turns.ContainsKey(alert.Uid)) return;

        var lead = alert.Kind switch
        {
            AttentionKind.Blocked => "⚠ Waiting for you",
            AttentionKind.Done => "✅ Finished",
            _ => "🔔 " + Clip(alert.Message ?? "Notification", 200),
        };
        var ping = alert.Kind is AttentionKind.Blocked or AttentionKind.Done;

        var binding = _bindings.ByUid(alert.Uid);
        if (binding is not null)
        {
            var message = (await SnapshotOfAsync(alert.Uid, lead)) with { MentionOwner = ping };
            if (await _platform.SendAsync(binding.ThreadId, message))
            {
                Note($"{alert.Kind} → thread of {Short(alert.Uid)}");
                return;
            }
            _bindings.RemoveThread(binding.ThreadId);
        }

        await _platform.SendAsync(S.LobbyChannelId.Trim(), new ChatOutMessage($"{lead} — **{alert.Workspace}/{alert.Title}**")
        {
            Buttons = [new ChatButton(ChatScreen.Ids.Open(alert.Uid), "🧵 Open", ChatButtonStyle.Primary)],
            MentionOwner = ping,
        });
        Note($"{alert.Kind} → lobby for {Short(alert.Uid)}");
    }

    // ── pieces ──

    public const string OwnerOnly = "Only the owner can operate the terminals here — you can watch.";

    private async Task<ChatOutMessage> LobbyCardAsync()
        => ChatScreen.Lobby(await _terminals.WorkspacesAsync(), uid => _bindings.ByUid(uid) is not null);

    private async Task<ChatOutMessage> SnapshotOfAsync(string uid, string? lead = null)
    {
        var tab = await _terminals.FindAsync(uid);
        if (tab is null) return new ChatOutMessage($"{lead}{(lead is null ? "" : " · ")}This terminal is closed.");
        return ChatScreen.Snapshot(tab, tab.Started ? await _terminals.ScreenAsync(uid) : null, S.ResolveScreenLines(), lead);
    }

    /// <summary>"workspace/title" within Discord's 100 characters for a thread name.</summary>
    public static string ThreadName(ChatTab tab) => Clip($"{tab.Workspace}/{tab.Title}", 100);

    private static string Short(string uid) => uid.Length > 8 ? uid[..8] : uid;

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private void Note(string line)
    {
        AppLogger.Log("[Chat] " + line);
        Activity?.Invoke(line);
    }
}
