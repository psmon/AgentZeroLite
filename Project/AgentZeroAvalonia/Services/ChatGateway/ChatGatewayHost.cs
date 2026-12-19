using Agent.Common;
using Agent.Common.Chat;

namespace AgentZeroAvalonia.Services.ChatGateway;

/// <summary>
/// The running gateway: settings, the Discord platform and the rules (<see cref="ChatGatewayCore"/>), started
/// at launch when the person turned it on, restarted when they save. Nothing connects while it is off or
/// incomplete — that is what the Store certification note says.
/// </summary>
internal sealed class ChatGatewayHost : IAsyncDisposable
{
    private readonly IChatTerminals _terminals;
    private readonly ChatBindingStore _bindings = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DiscordChatPlatform? _platform;
    private ChatGatewayCore? _core;

    public ChatGatewayHost(IChatTerminals terminals)
    {
        _terminals = terminals;
        Settings = ChatGatewaySettingsStore.Load();
    }

    /// <summary>The saved settings (the token in plaintext, in memory only).</summary>
    public ChatGatewaySettings Settings { get; private set; }

    public ChatConnection Connection => _platform?.Connection ?? ChatConnection.Disconnected;
    public string? LastError => _platform?.LastError;
    public ulong? ApplicationId => _platform?.ApplicationId;
    public int ThreadCount => _bindings.All.Count;

    /// <summary>Connection changes and the rules' activity lines — for the page. Any thread.</summary>
    public event Action? Changed;
    public event Action<string>? Activity;

    public bool IsLive => _core is not null && Connection == ChatConnection.Connected;

    public async Task StartAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopCoreAsync();
            var s = Settings;
            if (!s.Enabled || !s.IsComplete)
            {
                AppLogger.Log($"[Chat] not started — {(s.Enabled ? "missing " + string.Join(", ", s.Missing()) : "turned off")}");
                Changed?.Invoke();
                return;
            }
            _platform = new DiscordChatPlatform(s);
            _platform.ConnectionChanged += _ => Changed?.Invoke();
            _core = new ChatGatewayCore(_platform, _terminals, () => Settings, _bindings);
            _core.Activity += line => Activity?.Invoke(line);
            AppLogger.Log($"[Chat] starting discord | guild={s.GuildId} lobby={s.LobbyChannelId} threads={_bindings.All.Count}");
            await _platform.ConnectAsync(CancellationToken.None);
            if (_terminals is ClusterChatTerminals cluster) StartRemoteAlerts(cluster);
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try { await StopCoreAsync(); }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>Save <paramref name="settings"/> and reconnect with them (or stay off).</summary>
    public async Task SaveAndRestartAsync(ChatGatewaySettings settings)
    {
        ChatGatewaySettingsStore.Save(settings);
        Settings = settings.Clone();
        await StartAsync();
    }

    /// <summary>A terminal wants its person — only while connected; nothing is queued for later.</summary>
    public Task AlertAsync(ChatAlert alert) => IsLive && _core is { } core ? core.OnAlertAsync(alert) : Task.CompletedTask;

    /// <summary>One detection pass, for the turns typed from Discord (their answers).</summary>
    public Task PassAsync(IReadOnlyList<ChatTabState> states) => IsLive && _core is { } core ? core.OnPassAsync(states) : Task.CompletedTask;

    /// <summary>The lobby card <c>/az ws</c> posts — connected or not (<c>-cli discord lobby</c>).</summary>
    public async Task<ChatOutMessage> LobbyAsync()
        => ChatScreen.Lobby(await _terminals.WorkspacesAsync(), uid => _bindings.ByUid(uid) is not null);

    /// <summary>The snapshot a tab's thread gets (<c>-cli discord screen &lt;uid&gt;</c>).</summary>
    public async Task<ChatOutMessage> SnapshotAsync(string uid)
    {
        var tab = await _terminals.FindAsync(uid);
        if (tab is null) return new ChatOutMessage("This terminal is closed.");
        return ChatScreen.Snapshot(tab, tab.Started ? await _terminals.ScreenAsync(uid) : null, Settings.ResolveScreenLines());
    }

    /// <summary>What a thread's message types (<c>-cli discord send</c>) — the turn is not followed.</summary>
    public Task<bool> SendTextAsync(string uid, string text) => _terminals.SendTextAsync(uid, text);

    /// <summary>What a key button presses (<c>-cli discord key</c>).</summary>
    public Task<bool> SendKeyAsync(string uid, Agent.Common.Services.TerminalControl key) => _terminals.SendKeyAsync(uid, key);

    /// <summary>Whether any turn typed from Discord is waiting for its answer — the pass only builds its list then.</summary>
    public bool HasWatchedTurns => _core is { WatchedTurns: > 0 };

    public async ValueTask DisposeAsync() => await StopAsync();

    /// <summary>How often a cluster client's tabs are looked at for alerts (a local tab's come from the window's 1.5 s pass).</summary>
    public static readonly TimeSpan RemoteAlertEvery = TimeSpan.FromSeconds(3);

    private CancellationTokenSource? _remoteAlerts;

    /// <summary>
    /// A cluster client's tab that turns blocked or done is announced like a local one — only while connected and
    /// serving (<see cref="ClusterChatTerminals.PollAlertsAsync"/> asks nothing while the cluster is off).
    /// </summary>
    private void StartRemoteAlerts(ClusterChatTerminals cluster)
    {
        var cts = _remoteAlerts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(RemoteAlertEvery);
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    if (!IsLive || _core is not { } core) continue;
                    try
                    {
                        foreach (var alert in await cluster.PollAlertsAsync()) await core.OnAlertAsync(alert);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        AppLogger.Log($"[Chat] cluster alert pass failed: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private async Task StopCoreAsync()
    {
        _remoteAlerts?.Cancel();
        _remoteAlerts = null;
        _core?.Dispose();
        _core = null;
        if (_platform is { } platform)
        {
            _platform = null;
            await platform.DisposeAsync();
        }
    }
}
