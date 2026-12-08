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

    /// <summary>Whether any turn typed from Discord is waiting for its answer — the pass only builds its list then.</summary>
    public bool HasWatchedTurns => _core is { WatchedTurns: > 0 };

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task StopCoreAsync()
    {
        _core?.Dispose();
        _core = null;
        if (_platform is { } platform)
        {
            _platform = null;
            await platform.DisposeAsync();
        }
    }
}
