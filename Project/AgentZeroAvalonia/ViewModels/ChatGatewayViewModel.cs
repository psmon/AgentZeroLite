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
    public async Task<string> CliCommandAsync(string verb, string arg = "")
    {
        switch (verb)
        {
            case "start": await _host.StartAsync(); break;
            case "stop": await _host.StopAsync(); break;
            case "" or "status": break;
            // What the gateway would post — checked without Discord (E2E): the /az ws card, a tab's snapshot.
            case "lobby": return Card(await Task.Run(_host.LobbyAsync));
            case "screen":
                if (arg.Trim().Length == 0) return Agent.Common.Platform.CliIpcProtocol.ErrorJson("which tab? discord screen <uid> (from discord lobby)");
                return Card(await Task.Run(() => _host.SnapshotAsync(arg.Trim())));
            // The input a thread's message or a key button gives, through the same terminals (a client's tab included).
            case "send" or "key":
            {
                var space = arg.IndexOf(' ');
                if (space <= 0 || arg[(space + 1)..].Trim().Length == 0)
                    return Agent.Common.Platform.CliIpcProtocol.ErrorJson($"discord {verb} <uid> <{(verb == "send" ? "text" : "key")}>");
                var (uid, rest) = (arg[..space], arg[(space + 1)..].Trim());
                bool sent;
                if (verb == "send") sent = await Task.Run(() => _host.SendTextAsync(uid, rest));
                else if (Enum.TryParse<Agent.Common.Services.TerminalControl>(rest, ignoreCase: true, out var key) && Enum.IsDefined(key))
                    sent = await Task.Run(() => _host.SendKeyAsync(uid, key));
                else return Agent.Common.Platform.CliIpcProtocol.ErrorJson($"unknown key '{rest}'");
                return sent ? new JsonObject { ["ok"] = true }.ToJsonString()
                    : Agent.Common.Platform.CliIpcProtocol.ErrorJson("not sent — the terminal is not running or is gone");
            }
            default: return Agent.Common.Platform.CliIpcProtocol.ErrorJson($"unknown verb '{verb}' — status, start, stop, lobby, screen, send or key");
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

    /// <summary>A message as the gateway would post it: its text, lists and buttons.</summary>
    private static string Card(ChatOutMessage m) => new JsonObject
    {
        ["ok"] = true,
        ["text"] = m.Text,
        ["selects"] = new JsonArray(m.Selects.Select(s => (JsonNode?)new JsonObject
        {
            ["id"] = s.Id,
            ["placeholder"] = s.Placeholder,
            ["options"] = new JsonArray(s.Options.Select(o => (JsonNode?)new JsonObject
                { ["value"] = o.Value, ["label"] = o.Label, ["description"] = o.Description }).ToArray()),
        }).ToArray()),
        ["buttons"] = new JsonArray(m.Buttons.Select(b => (JsonNode?)new JsonObject { ["id"] = b.Id, ["label"] = b.Label }).ToArray()),
        ["file"] = m.File?.Name,
    }.ToJsonString();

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
