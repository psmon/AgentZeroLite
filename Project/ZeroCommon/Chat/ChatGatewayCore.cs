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
        if (!_terminals.SendText(binding.Uid, text))
        {
            await _platform.SendAsync(binding.ThreadId, SnapshotOf(binding.Uid, "⌨ Not sent — the terminal is not running"));
            return;
        }
        Note($"input to {Short(binding.Uid)} | {text.Length} chars");
        await _delay(AfterInput);
        await _platform.SendAsync(binding.ThreadId, SnapshotOf(binding.Uid, "⌨"));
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
                await command.Reply.RespondAsync(LobbyCard(), ephemeral: false);
                Note("lobby listed");
                break;
            case "screen" when binding is not null:
                await command.Reply.RespondAsync(SnapshotOf(binding.Uid), ephemeral: false);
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
            await action.Reply.RespondAsync(LobbyCard(), ephemeral: false);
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
            await action.Reply.UpdateAsync(SnapshotOf(uid));
            Note($"screen of {Short(uid)}");
            return;
        }
        if (action.Id.StartsWith(ChatScreen.Ids.KeyPrefix, StringComparison.Ordinal))
        {
            await PressKeyAsync(action);
            return;
        }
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
        var tab = _terminals.Find(uid);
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
            var snapshot = SnapshotOf(uid);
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
        if (!_terminals.SendKey(uid, key.Key))
        {
            await action.Reply.UpdateAsync(SnapshotOf(uid, "⌨ Not sent — the terminal is not running"));
            return;
        }
        Note($"key {name} to {Short(uid)}");
        await _delay(AfterKey);
        await action.Reply.UpdateAsync(SnapshotOf(uid, $"⌨ {key.Label}"));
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
        var now = ChatScreen.Approval(_terminals.Screen(uid));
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
            await action.Reply.UpdateAsync(SnapshotOf(uid, "⌨ Not sent — the terminal is not running"));
            return;
        }
        var label = index < now.Value.Options.Count ? $"{now.Value.Options[index].Number}. {now.Value.Options[index].Text}" : $"#{index + 1}";
        Note($"approval option {index + 1} to {Short(uid)}");
        await _delay(AfterChoice);
        await action.Reply.UpdateAsync(SnapshotOf(uid, $"✔ {Clip(label, 80)}"));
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
            var message = SnapshotOf(alert.Uid, lead) with { MentionOwner = ping };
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

    private ChatOutMessage LobbyCard()
        => ChatScreen.Lobby(_terminals.Workspaces(), uid => _bindings.ByUid(uid) is not null);

    private ChatOutMessage SnapshotOf(string uid, string? lead = null)
    {
        var tab = _terminals.Find(uid);
        if (tab is null) return new ChatOutMessage($"{lead}{(lead is null ? "" : " · ")}This terminal is closed.");
        return ChatScreen.Snapshot(tab, tab.Started ? _terminals.Screen(uid) : null, S.ResolveScreenLines(), lead);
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
