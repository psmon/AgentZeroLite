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

        public AgentReply? LastReply(string uid)
        {
            // The session is the tracker's (UI thread); the file is read here, off it.
            var session = OnUi(() =>
            {
                for (var g = 0; g < vm.Workspaces.Count; g++)
                {
                    var t = vm.Workspaces[g].Tabs.ToList().FindIndex(x => string.Equals(x.Uid, uid, StringComparison.OrdinalIgnoreCase));
                    if (t >= 0) return vm._agentTracker.Lookup(g, t)?.Session;
                }
                return null;
            });
            return AgentReplyReader.Last(session);
        }

        // ── D3 ──

        public IReadOnlyList<ChatDefinition> Definitions() => OnUi(() =>
            vm.CliDefinitions.Select(d => new ChatDefinition(d.Id, d.Name,
                d.IsRemote ? null : AgentResumeTarget.Of(d)?.Tool.Name)).ToList());

        public async Task<(string? Uid, string? Error)> NewTabAsync(string workspace, int definitionId, ResumeChoice resume)
            => await Dispatcher.UIThread.InvokeAsync<(string?, string?)>(() =>
            {
                if (vm.FindWorkspace(workspace) is not { } ws) return (null, $"no workspace '{workspace}'");
                if (vm.FindDefinition(definitionId) is not { } def) return (null, "that agent or shell is not available on this PC");
                var (tab, error) = vm.OpenTab(ws, def, resume);
                return (tab?.Uid, error);
            });

        public async Task<string?> StartAsync(string uid, ResumeChoice resume)
            => await Dispatcher.UIThread.InvokeAsync(() =>
                vm.FindTab(uid) is { } found ? vm.StartTabWith(found.Tab, resume) : "that terminal is closed");

        public async Task<IReadOnlyList<ChatSession>> SessionsAsync(string uid)
        {
            var target = OnUi(() => vm.FindTab(uid) is { } f
                ? (f.Workspace, Def: f.Tab.Definition ?? vm.FindDefinition(f.Tab.CliDefinitionId), f.Tab)
                : default);
            if (target.Workspace is null || target.Def is null) return [];
            return await ListAsync(target.Workspace, target.Def, target.Tab);
        }

        public async Task<IReadOnlyList<ChatSession>> SessionsAsync(string workspace, int definitionId)
        {
            var (ws, def) = OnUi(() => (vm.FindWorkspace(workspace), vm.FindDefinition(definitionId)));
            if (ws is null || def is null) return [];
            return await ListAsync(ws, def, tab: null);
        }

        private async Task<IReadOnlyList<ChatSession>> ListAsync(WorkspaceViewModel ws, Agent.Common.Data.Entities.CliDefinition def,
            TerminalTabViewModel? tab)
        {
            var listed = await Dispatcher.UIThread.InvokeAsync(() => vm.ListSessionsAsync(ws, def, tab?.AgentSessions));
            if (listed is not { } l) return [];
            var open = OnUi(() => vm.Workspaces.SelectMany(w => w.Tabs.Select(t => (w, t)))
                .Where(x => !ReferenceEquals(x.t, tab) && x.t.IsTerminalStarted && x.t.OpenSessionId is not null)
                .GroupBy(x => x.t.OpenSessionId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => $"{g.First().w.DisplayName}/{g.First().t.Title}", StringComparer.OrdinalIgnoreCase));
            return l.Sessions.Select(s => new ChatSession(s.Id, s.Headline, s.LastActivityUtc, s.Tree,
                l.TabLast?.Id == s.Id, open.TryGetValue(s.Id, out var where) ? where : null)).ToList();
        }

        private ChatTab Describe(WorkspaceViewModel ws, int g, TerminalTabViewModel tab, int t)
        {
            var state = vm._agentTracker.Lookup(g, t);
            var def = tab.Definition ?? vm.FindDefinition(tab.CliDefinitionId);
            return new ChatTab(tab.Uid, ws.DisplayName, tab.Title, def?.Name ?? "",
                tab.IsTerminalStarted,
                state?.Activity.ToString().ToLowerInvariant() ?? (tab.IsTerminalStarted ? "running" : "not-started"),
                Resumable: def is { IsRemote: false } && AgentResumeTarget.Of(def) is not null);
        }

        private static T OnUi<T>(Func<T> read)
            => Dispatcher.UIThread.CheckAccess() ? read() : Dispatcher.UIThread.Invoke(read);
    }
}
