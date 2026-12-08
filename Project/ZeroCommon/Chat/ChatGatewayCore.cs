using Agent.Common.Agents;

namespace Agent.Common.Chat;

/// <summary>
/// The gateway's rules, with no chat service and no window in it (both are behind interfaces, so the
/// rules are tested headlessly). One lobby channel lists the terminals; choosing one opens a thread
/// bound to that tab's uid; the thread gets the tab's screen and its alerts. Only the owner acts —
/// everyone else who can see the channel watches (decided 2026-12-08: who can see it is the server's
/// business). D1 reads only: typing into a terminal is D2 (<c>Docs/agent-hermes/01-discord-gateway-strategy.md</c>).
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

    public ChatGatewayCore(IChatPlatform platform, IChatTerminals terminals, Func<ChatGatewaySettings> settings,
        ChatBindingStore bindings)
    {
        _platform = platform;
        _terminals = terminals;
        _settings = settings;
        _bindings = bindings;
        _platform.CommandReceived += OnCommandAsync;
        _platform.ActionReceived += OnActionAsync;
    }

    public void Dispose()
    {
        _platform.CommandReceived -= OnCommandAsync;
        _platform.ActionReceived -= OnActionAsync;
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
            var uid = action.Id[ChatScreen.Ids.ScreenPrefix.Length..];
            await action.Reply.RespondAsync(SnapshotOf(uid), ephemeral: false);
            Note($"screen of {Short(uid)}");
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
