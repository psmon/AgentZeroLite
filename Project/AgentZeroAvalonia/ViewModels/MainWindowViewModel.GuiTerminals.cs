using Agent.Common.Agents;
using Agent.Common.Chat;
using Agent.Common.Services;
using Avalonia.Threading;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// The window's tabs as <see cref="IChatTerminals"/> — what a remote driver sees and may do. Shared by the Discord
/// gateway (<c>MainWindowViewModel.ChatGateway.cs</c>) and AgentZero Cluster's client (<c>MainWindowViewModel.Cluster.cs</c>),
/// so it is compiled in every edition, whichever of the two the edition keeps.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The window's tabs for the gateway; every read hops to the UI thread.</summary>
    internal sealed class GuiChatTerminals(MainWindowViewModel vm) : IChatTerminals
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

        public async Task<string?> CloseTabAsync(string uid)
            => await Dispatcher.UIThread.InvokeAsync<string?>(() =>
            {
                if (vm.FindTab(uid) is not { } found) return "that terminal is already closed";
                vm.CloseTab(found.Workspace, found.Tab);   // the tab's ✕: its renderer and terminal end with it
                return null;
            });

        public async Task<string?> RenameTabAsync(string uid, string title)
            => await Dispatcher.UIThread.InvokeAsync<string?>(() =>
            {
                if (vm.FindTab(uid) is not { } found) return "that terminal is closed";
                var name = title.Trim();
                if (name.Length == 0) return "a tab needs a name";
                if (name == found.Tab.Title) return null;
                // RenameTab only reports a clash on the status line; a remote caller needs it as the answer.
                if (found.Workspace.Tabs.Any(t => !ReferenceEquals(t, found.Tab) && t.Title == name))
                    return $"a tab named '{name}' already exists in '{found.Workspace.DisplayName}'";
                vm.RenameTab(found.Workspace, found.Tab, name);
                return null;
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
