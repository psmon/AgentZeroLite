using Agent.Common;
using Agent.Common.Agents;
using Agent.Common.Chat;
using Agent.Common.Services;
using AgentZeroAvalonia.Services.ChatGateway;
using Avalonia.Threading;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// The Discord page's wiring — compiled only when <c>IncludeChatGateway</c> is true (every edition but the Mac
/// App Store's). The gateway sees the terminals through <see cref="GuiChatTerminals"/> (marshalled to the UI
/// thread, like the Remote page's), and gets its own alerts: the popup's notifier stays quiet while the window
/// is in front, but a person reading Discord is away from it.
/// </summary>
public partial class MainWindowViewModel
{
    private ChatGatewayHost? _chatHost;
    private readonly AttentionNotifier _chatAttention = new();

    /// <summary>The Discord page; null only if it could not be built.</summary>
    public ChatGatewayViewModel? ChatGateway { get; private set; }

    partial void InitChatGateway()
    {
        try
        {
            _chatHost = new ChatGatewayHost(new GuiChatTerminals(this));
            ChatGateway = new ChatGatewayViewModel(_chatHost);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("[Chat] page init failed", ex);
        }
    }

    /// <summary><c>-cli discord status|start|stop|open</c>.</summary>
    public Task<string> DiscordCommandAsync(string verb)
    {
        if (ChatGateway is null) return Task.FromResult(CliIpcError("the Discord page failed to start — see the app log"));
        if (verb == "open")
        {
            Page = AppPage.ChatGateway;
            verb = "status";
        }
        return ChatGateway.CliCommandAsync(verb);
    }

    private static string CliIpcError(string message) => Agent.Common.Platform.CliIpcProtocol.ErrorJson(message);

    /// <summary>One detection pass (UI thread): alerts for the gateway, under its own switches.</summary>
    partial void ChatObserve(IReadOnlyList<TerminalAgentState> states)
    {
        if (_chatHost is not { IsLive: true } host) return;
        var s = host.Settings;
        var rules = new AttentionSettings { OnBlocked = s.OnBlocked, OnDone = s.OnDone, OnNotify = s.OnNotify, OnlyWhenInactive = false };
        foreach (var alert in _chatAttention.Observe(states, rules, appActive: false, DateTime.UtcNow))
            if (ChatAlertFor(alert.Group, alert.Tab, alert.Kind, null) is { } chat)
                _ = Task.Run(() => host.AlertAsync(chat));
    }

    /// <summary>A program in a tab asked for a notification (OSC 9 / 777 / 99).</summary>
    partial void ChatNotify(TerminalTabViewModel tab, TerminalNotification note)
    {
        if (_chatHost is not { IsLive: true } host || !host.Settings.OnNotify) return;
        for (var g = 0; g < Workspaces.Count; g++)
        {
            var t = Workspaces[g].Tabs.IndexOf(tab);
            if (t < 0) continue;
            var rules = new AttentionSettings { OnlyWhenInactive = false };
            if (_chatAttention.ObserveNotification(g, t, tab.Title, note, rules, appActive: false, DateTime.UtcNow) is null) return;
            if (ChatAlertFor(g, t, AttentionKind.Notify, note.Text) is { } chat) _ = Task.Run(() => host.AlertAsync(chat));
            return;
        }
    }

    private ChatAlert? ChatAlertFor(int g, int t, AttentionKind kind, string? message)
    {
        if (g < 0 || g >= Workspaces.Count || t < 0 || t >= Workspaces[g].Tabs.Count) return null;
        var ws = Workspaces[g];
        var tab = ws.Tabs[t];
        return new ChatAlert(tab.Uid, ws.DisplayName, tab.Title, kind, message);
    }

    /// <summary>The window's tabs for the gateway; every read hops to the UI thread.</summary>
    private sealed class GuiChatTerminals(MainWindowViewModel vm) : IChatTerminals
    {
        public IReadOnlyList<ChatWorkspace> Workspaces() => OnUi(() =>
            vm.Workspaces.Select((ws, g) => new ChatWorkspace(ws.DisplayName, ws.DirectoryPath,
                ws.Tabs.Select((tab, t) => Describe(ws, g, tab, t)).ToList())).ToList());

        public ChatTab? Find(string uid) => OnUi(() =>
        {
            for (var g = 0; g < vm.Workspaces.Count; g++)
            {
                var ws = vm.Workspaces[g];
                for (var t = 0; t < ws.Tabs.Count; t++)
                    if (string.Equals(ws.Tabs[t].Uid, uid, StringComparison.OrdinalIgnoreCase))
                        return Describe(ws, g, ws.Tabs[t], t);
            }
            return null;
        });

        public string? Screen(string uid) => OnUi(() =>
            vm.FindTab(uid) is { Tab.Session: { } session } ? session.GetConsoleText() : null);

        // Input goes through the session the way -cli terminal-send / terminal-key and the bot's approval
        // buttons send it: WriteAndSubmit waits for the program to take the text in before Enter.
        public bool SendText(string uid, string text) => OnUi(() =>
        {
            if (vm.FindTab(uid) is not { Tab.Session: { } session }) return false;
            session.WriteAndSubmit(text);
            return true;
        });

        public bool SendKey(string uid, TerminalControl key) => OnUi(() =>
        {
            if (vm.FindTab(uid) is not { Tab.Session: { } session }) return false;
            session.SendControl(key);
            return true;
        });

        public async Task<bool> ChooseAsync(string uid, int optionIndex)
        {
            var session = OnUi(() => vm.FindTab(uid) is { Tab.Session: { } s } ? s : null);
            if (session is null) return false;
            await Dispatcher.UIThread.InvokeAsync(() =>
                ApprovalAutoResponder.SendAsync(session, optionIndex, (t, ct) => Task.Delay(t, ct)));
            return true;
        }

        private ChatTab Describe(WorkspaceViewModel ws, int g, TerminalTabViewModel tab, int t)
        {
            var state = vm._agentTracker.Lookup(g, t);
            return new ChatTab(tab.Uid, ws.DisplayName, tab.Title,
                tab.Definition?.Name ?? vm.FindDefinition(tab.CliDefinitionId)?.Name ?? "",
                tab.IsTerminalStarted,
                state?.Activity.ToString().ToLowerInvariant() ?? (tab.IsTerminalStarted ? "running" : "not-started"));
        }

        private static T OnUi<T>(Func<T> read)
            => Dispatcher.UIThread.CheckAccess() ? read() : Dispatcher.UIThread.Invoke(read);
    }
}
