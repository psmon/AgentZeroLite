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
            // This window's tabs, and — while it serves an AgentZero Cluster — every connected client's (2026-12-20).
            // The cluster page is built after this one, so the node is looked up on each use.
            _chatHost = new ChatGatewayHost(new ClusterChatTerminals(new GuiChatTerminals(this), () => ChatClusterDriver()));
            ChatGateway = new ChatGatewayViewModel(_chatHost);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("[Chat] page init failed", ex);
        }
    }

    /// <summary>The cluster node the gateway drives clients through — null in an edition without the Cluster page.</summary>
    private Agent.Common.Cluster.IClusterDriver? ChatClusterDriver()
    {
#if AGENT_CLUSTER
        return Cluster?.Node;
#else
        return null;
#endif
    }

    /// <summary><c>-cli discord status|start|stop|open</c>.</summary>
    public Task<string> DiscordCommandAsync(string verb, string arg = "")
    {
        if (ChatGateway is null) return Task.FromResult(CliIpcError("the Discord page failed to start — see the app log"));
        if (verb == "open")
        {
            Page = AppPage.ChatGateway;
            verb = "status";
        }
        return ChatGateway.CliCommandAsync(verb, arg);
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

        // Turns typed from Discord end with the agent's answer: hand the pass over (every tab, with its state).
        if (!host.HasWatchedTurns) return;
        var pass = new List<ChatTabState>();
        for (var g = 0; g < Workspaces.Count; g++)
            for (var t = 0; t < Workspaces[g].Tabs.Count; t++)
            {
                var st = states.FirstOrDefault(x => x.Group == g && x.Tab == t);
                var tab = Workspaces[g].Tabs[t];
                pass.Add(new ChatTabState(tab.Uid,
                    st?.Activity.ToString().ToLowerInvariant() ?? (tab.IsTerminalStarted ? "running" : "not-started"),
                    HasAgent: st?.Session is { Agent: "claude" or "codex" }));
            }
        _ = Task.Run(() => host.PassAsync(pass));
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
}
