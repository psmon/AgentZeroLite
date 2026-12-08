using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Agent.Common;
using Agent.Common.Chat;
using AgentZeroAvalonia.Services.ChatGateway;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// The Discord page: set up the bot (token, server, lobby channel, owner), see whether it is connected, and
/// what it did. Save writes <c>chat-gateway-settings.json</c> (token sealed) and reconnects.
/// </summary>
public partial class ChatGatewayViewModel : ObservableObject
{
    private readonly ChatGatewayHost _host;

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _botToken = "";
    [ObservableProperty] private string _guildId = "";
    [ObservableProperty] private string _lobbyChannelId = "";
    [ObservableProperty] private string _ownerUserId = "";
    [ObservableProperty] private bool _onBlocked;
    [ObservableProperty] private bool _onDone;
    [ObservableProperty] private bool _onNotify;
    [ObservableProperty] private decimal _screenLines;

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private string _inviteUrl = "";
    [ObservableProperty] private string _missingText = "";

    public ObservableCollection<string> ActivityLines { get; } = new();

    /// <summary>Set by the view: clipboard and browser.</summary>
    public Func<string, Task>? CopyText { get; set; }
    public Action<string>? OpenUrl { get; set; }

    internal ChatGatewayViewModel(ChatGatewayHost host)
    {
        _host = host;
        LoadFields(host.Settings);
        _host.Changed += () => Dispatcher.UIThread.Post(Refresh);
        _host.Activity += line => Dispatcher.UIThread.Post(() =>
        {
            ActivityLines.Insert(0, $"{DateTime.Now:HH:mm:ss}  {line}");
            while (ActivityLines.Count > 50) ActivityLines.RemoveAt(ActivityLines.Count - 1);
        });
        Refresh();
    }

    public bool HasError => ErrorText.Length > 0;
    public bool HasInvite => InviteUrl.Length > 0;
    public bool HasMissing => MissingText.Length > 0;
    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnInviteUrlChanged(string value) => OnPropertyChanged(nameof(HasInvite));
    partial void OnMissingTextChanged(string value) => OnPropertyChanged(nameof(HasMissing));

    /// <summary>Start at launch when the person turned it on (App, after the window opened).</summary>
    public void AutoStart()
    {
        if (_host.Settings.Enabled) _ = _host.StartAsync();
    }

    public Task ShutdownAsync() => _host.StopAsync();

    [RelayCommand]
    private async Task Save()
    {
        var s = new ChatGatewaySettings
        {
            Enabled = Enabled,
            BotToken = BotToken.Trim(),
            GuildId = GuildId.Trim(),
            LobbyChannelId = LobbyChannelId.Trim(),
            OwnerUserId = OwnerUserId.Trim(),
            OnBlocked = OnBlocked,
            OnDone = OnDone,
            OnNotify = OnNotify,
            ScreenLines = (int)ScreenLines,
        };
        AppLogger.Log($"[Chat] settings saved | enabled={s.Enabled} complete={s.IsComplete}");
        await _host.SaveAndRestartAsync(s);
    }

    [RelayCommand] private Task Reconnect() => _host.StartAsync();

    [RelayCommand] private Task Stop() => _host.StopAsync();

    [RelayCommand]
    private async Task CopyInvite()
    {
        if (CopyText is { } copy && InviteUrl.Length > 0) await copy(InviteUrl);
    }

    [RelayCommand]
    private void OpenInvite()
    {
        if (InviteUrl.Length > 0) OpenUrl?.Invoke(InviteUrl);
    }

    [RelayCommand]
    private void OpenPortal() => OpenUrl?.Invoke("https://discord.com/developers/applications");

    /// <summary><c>-cli discord status|start|stop</c>.</summary>
    public async Task<string> CliCommandAsync(string verb)
    {
        switch (verb)
        {
            case "start": await _host.StartAsync(); break;
            case "stop": await _host.StopAsync(); break;
            case "" or "status": break;
            default: return Agent.Common.Platform.CliIpcProtocol.ErrorJson($"unknown verb '{verb}' — status, start or stop");
        }
        var s = _host.Settings;
        return new JsonObject
        {
            ["ok"] = true,
            ["enabled"] = s.Enabled,
            ["complete"] = s.IsComplete,
            ["missing"] = new JsonArray(s.Missing().Select(m => (JsonNode?)m).ToArray()),
            ["connection"] = _host.Connection.ToString().ToLowerInvariant(),
            ["error"] = _host.LastError,
            ["threads"] = _host.ThreadCount,
            ["invite"] = _host.ApplicationId is { } app ? DiscordChatPlatform.InviteUrl(app) : null,
        }.ToJsonString();
    }

    private void LoadFields(ChatGatewaySettings s)
    {
        Enabled = s.Enabled;
        BotToken = s.BotToken;
        GuildId = s.GuildId;
        LobbyChannelId = s.LobbyChannelId;
        OwnerUserId = s.OwnerUserId;
        OnBlocked = s.OnBlocked;
        OnDone = s.OnDone;
        OnNotify = s.OnNotify;
        ScreenLines = s.ResolveScreenLines();
    }

    private void Refresh()
    {
        var s = _host.Settings;
        var connection = _host.Connection;
        IsConnected = connection == ChatConnection.Connected;
        StatusText = !s.Enabled ? "Off"
            : !s.IsComplete ? "Off — settings incomplete"
            : connection switch
            {
                ChatConnection.Connected => $"Connected · {_host.ThreadCount} thread(s)",
                ChatConnection.Connecting => "Connecting…",
                ChatConnection.Failed => "Failed",
                _ => "Disconnected",
            };
        ErrorText = _host.LastError ?? "";
        MissingText = s.Enabled && !s.IsComplete ? "Missing: " + string.Join(", ", s.Missing()) : "";
        InviteUrl = _host.ApplicationId is { } app ? DiscordChatPlatform.InviteUrl(app) : "";
    }
}
