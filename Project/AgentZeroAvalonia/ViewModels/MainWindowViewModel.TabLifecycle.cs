using System.Text.Json.Nodes;
using Agent.Common;
using Agent.Common.Agents;
using Agent.Common.Data.Entities;
using Agent.Common.Platform;
using Agent.Common.Services;
using AgentZeroAvalonia.Services;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// Tabs driven from outside the window — the CLI verbs <c>workspace-list</c>, <c>terminal-new</c>,
/// <c>terminal-start</c> and <c>terminal-sessions</c>, and after them a chat gateway (Discord, see
/// <c>Docs/agent-hermes/01-discord-gateway-strategy.md</c>). The caller is not at the screen, so nothing
/// here waits on a dialog: a start says how to answer the resume question up front. Every method
/// runs on the UI thread (the CLI server's), except the session listing, which goes to the pool.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>
    /// How a remote caller answers the resume question: <c>new</c> (default), <c>ask</c> (show the dialog
    /// on screen), <c>last</c> (this tab's previous conversation, else new) or a session id.
    /// </summary>
    public static (string Mode, string? SessionId) ParseResume(string? arg)
    {
        var a = (arg ?? "").Trim();
        return a.ToLowerInvariant() switch
        {
            "" or "new" => ("new", null),
            "ask" => ("ask", null),
            "last" => ("last", null),
            _ => ("session", a),
        };
    }

    /// <summary>
    /// Every workspace with its tabs (uid, title, definition, started, agent state) and the CLI definitions a
    /// new tab can use — the chat gateway's lobby and <c>-cli workspace-list</c>.
    /// </summary>
    public string WorkspaceListJson()
    {
        var workspaces = new JsonArray();
        for (var g = 0; g < Workspaces.Count; g++)
        {
            var ws = Workspaces[g];
            var tabs = new JsonArray();
            for (var t = 0; t < ws.Tabs.Count; t++)
            {
                var tab = ws.Tabs[t];
                var state = _agentTracker.Lookup(g, t);
                tabs.Add(new JsonObject
                {
                    ["tab_index"] = t,
                    ["uid"] = tab.Uid,
                    ["title"] = tab.Title,
                    ["definition_id"] = tab.CliDefinitionId,
                    ["definition"] = tab.Definition?.Name ?? FindDefinition(tab.CliDefinitionId)?.Name ?? "",
                    ["started"] = tab.IsTerminalStarted,
                    ["active"] = ReferenceEquals(ws.ActiveTab, tab),
                    ["state"] = state?.Activity.ToString().ToLowerInvariant() ?? (tab.IsTerminalStarted ? "unknown" : "not-started"),
                    ["needs_attention"] = state?.NeedsAttention ?? false,
                    ["resumable"] = tab.Definition is { IsRemote: false } d && AgentResumeTarget.Of(d) is not null,
                });
            }
            workspaces.Add(new JsonObject
            {
                ["group_index"] = g,
                ["name"] = ws.DisplayName,
                ["directory"] = ws.DirectoryPath,
                ["active"] = ReferenceEquals(ws, ActiveWorkspace),
                ["tabs"] = tabs,
            });
        }

        var definitions = new JsonArray();
        foreach (var def in CliDefinitions)
            definitions.Add(new JsonObject
            {
                ["id"] = def.Id,
                ["name"] = def.Name,
                ["agent"] = AgentResumeTarget.Of(def)?.Tool.Name,
            });

        return new JsonObject { ["ok"] = true, ["workspaces"] = workspaces, ["definitions"] = definitions }.ToJsonString();
    }

    /// <summary>A workspace by its index or its name (case ignored).</summary>
    public WorkspaceViewModel? FindWorkspace(string nameOrIndex)
    {
        var key = (nameOrIndex ?? "").Trim();
        if (int.TryParse(key, out var i)) return i >= 0 && i < Workspaces.Count ? Workspaces[i] : null;
        return Workspaces.FirstOrDefault(w => string.Equals(w.DisplayName, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A CLI definition available on this OS by its id or its name (case ignored).</summary>
    public CliDefinition? FindDefinition(string idOrName)
    {
        var key = (idOrName ?? "").Trim();
        if (int.TryParse(key, out var id)) return FindDefinition(id);
        return CliDefinitions.FirstOrDefault(d => string.Equals(d.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <c>terminal-new &lt;workspace&gt; &lt;definition&gt; [--resume …]</c>: open a tab for that definition in that
    /// workspace — the person's current workspace does not change — and start it now.
    /// </summary>
    public async Task<string> NewTerminalFromCliAsync(string workspace, string definition, string? resume)
    {
        var ws = FindWorkspace(workspace);
        if (ws is null) return CliIpcProtocol.ErrorJson($"no workspace '{workspace}' — see workspace-list");
        var def = FindDefinition(definition);
        if (def is null) return CliIpcProtocol.ErrorJson($"no CLI definition '{definition}' on this OS — see workspace-list");

        var (mode, id) = ParseResume(resume);
        if (mode == "last") return CliIpcProtocol.ErrorJson("a new tab has no last session — use new, ask or a session id");
        var (tab, error) = OpenTab(ws, def, mode switch
        {
            "session" => ResumeChoice.Session(id!),
            "ask" => null,
            _ => ResumeChoice.New,
        });
        await Task.CompletedTask;
        return tab is null ? CliIpcProtocol.ErrorJson(error ?? StatusText) : TabReply(ws, tab, error, ("resume", mode));
    }

    /// <summary>
    /// Open a tab for <paramref name="def"/> in <paramref name="ws"/> and start it — <c>terminal-new</c> and the chat
    /// gateway's ➕. <paramref name="resume"/> null shows the resume dialog on screen. A session another tab has open
    /// is refused: one conversation, one tab.
    /// </summary>
    public (TerminalTabViewModel? Tab, string? Error) OpenTab(WorkspaceViewModel ws, CliDefinition def, ResumeChoice? resume)
    {
        if (resume?.SessionId is { } id && OpenIn(id, except: null) is { } open)
            return (null, $"session {id} is open in {open} — one conversation, one tab");
        var tab = NewTerminal(def, workspace: ws, resume: resume);
        if (tab is null) return (null, StatusText);

        // A tab of the workspace on screen has just started from the layout change; any other waits
        // until it is shown — unless it is started here.
        var error = StartTab(tab, resume: null);
        AppLogger.Log($"[TabLifecycle] new '{ws.DisplayName}/{tab.Title}' ({def.Name}) uid={tab.Uid} resume={(resume is null ? "ask" : resume.SessionId is null ? "new" : "session")}{(error is null ? "" : " — " + error)}");
        return (tab, error);
    }

    /// <summary>Start a not-started tab with <paramref name="choice"/>; a session open in another tab is refused. Error or null.</summary>
    public string? StartTabWith(TerminalTabViewModel tab, ResumeChoice? choice)
    {
        if (tab.IsTerminalStarted) return null;
        if (choice?.SessionId is { } id && OpenIn(id, except: tab) is { } open)
            return $"session {id} is open in {open} — one conversation, one tab";
        return StartTab(tab, choice);
    }

    /// <summary>
    /// The conversations <paramref name="def"/>'s agent can reopen in <paramref name="ws"/>'s folder (and its worktrees),
    /// with the one <paramref name="tabSessions"/> names as the tab's last; null when it is not an agent with sessions.
    /// </summary>
    public async Task<(IReadOnlyList<AgentSessionInfo> Sessions, AgentSessionInfo? TabLast)?> ListSessionsAsync(
        WorkspaceViewModel ws, CliDefinition def, string? tabSessions)
    {
        if (def.IsRemote || AgentResumeTarget.Of(def) is not { } target) return null;
        var spec = TerminalLaunchPlanner.Plan(def, ws.DirectoryPath, AppContext.BaseDirectory, out _);
        if (spec is null) return null;
        var folder = ws.DirectoryPath;
        return await Task.Run(() => TabResumeSessions.List(target, tabSessions, folder, spec.Env));
    }

    /// <summary>
    /// <c>terminal-start &lt;target&gt; [--resume …]</c>: start a tab that has not started yet (a restored tab that
    /// was never shown) without showing it. <c>last</c> looks the tab's previous conversation up first.
    /// </summary>
    public async Task<string> StartTerminalFromCliAsync(TerminalTabViewModel tab, string? resume)
    {
        var ws = Workspaces.FirstOrDefault(w => w.Tabs.Contains(tab));
        if (ws is null) return CliIpcProtocol.ErrorJson("the tab is not in any workspace");
        if (tab.IsTerminalStarted) return TabReply(ws, tab, null, ("already_started", "true"));

        var (mode, id) = ParseResume(resume);
        ResumeChoice? choice = mode switch
        {
            "session" => ResumeChoice.Session(id!),
            "ask" => null,
            _ => ResumeChoice.New,
        };
        if (mode == "last")
        {
            var last = await LastSessionAsync(ws, tab);
            choice = last is null ? ResumeChoice.New : ResumeChoice.Session(last);
            id = last;
        }

        var error = StartTabWith(tab, choice);
        AppLogger.Log($"[TabLifecycle] start '{ws.DisplayName}/{tab.Title}' uid={tab.Uid} resume={mode}{(id is null ? "" : " " + id)}{(error is null ? "" : " — " + error)}");
        return TabReply(ws, tab, error, ("resume", mode), ("session_id", id ?? ""));
    }

    /// <summary>
    /// <c>terminal-sessions &lt;target&gt;</c>: the conversations the tab's agent can reopen, newest first, with the
    /// tab's own last one and the ones another tab of this window has open marked.
    /// </summary>
    public async Task<string> TerminalSessionsJsonAsync(TerminalTabViewModel tab)
    {
        var ws = Workspaces.FirstOrDefault(w => w.Tabs.Contains(tab));
        if (ws is null) return CliIpcProtocol.ErrorJson("the tab is not in any workspace");
        var def = tab.Definition ?? FindDefinition(tab.CliDefinitionId);
        if (def is null || def.IsRemote || AgentResumeTarget.Of(def) is not { } target)
            return CliIpcProtocol.ErrorJson($"'{tab.Title}' is not an agent tab with sessions to resume");

        var spec = TerminalLaunchPlanner.Plan(def, ws.DirectoryPath, AppContext.BaseDirectory, out var planError);
        if (spec is null) return CliIpcProtocol.ErrorJson(planError ?? "cannot launch on this OS");
        var tabSessions = tab.AgentSessions;
        var openElsewhere = SessionsOpenElsewhere(tab);
        var (sessions, tabLast) = await Task.Run(() => TabResumeSessions.List(target, tabSessions, ws.DirectoryPath, spec.Env));

        var list = new JsonArray();
        foreach (var s in sessions)
            list.Add(new JsonObject
            {
                ["id"] = s.Id,
                ["headline"] = s.Headline,
                ["last_activity_utc"] = s.LastActivityUtc.ToString("O"),
                ["folder"] = s.Folder,
                ["tree"] = s.Tree,
                ["tab_last"] = tabLast?.Id == s.Id,
                ["open_in"] = openElsewhere.TryGetValue(s.Id, out var where) ? where : null,
            });
        return new JsonObject
        {
            ["ok"] = true,
            ["uid"] = tab.Uid,
            ["agent"] = target.DisplayName,
            ["sessions"] = list,
        }.ToJsonString();
    }

    /// <summary>The running tab (<c>workspace/title</c>) that has <paramref name="sessionId"/> open, other than <paramref name="except"/>.</summary>
    private string? OpenIn(string sessionId, TerminalTabViewModel? except)
    {
        foreach (var ws in Workspaces)
            foreach (var tab in ws.Tabs)
                if (!ReferenceEquals(tab, except) && tab.IsTerminalStarted
                    && string.Equals(tab.OpenSessionId, sessionId, StringComparison.OrdinalIgnoreCase))
                    return $"{ws.DisplayName}/{tab.Title}";
        return null;
    }

    private async Task<string?> LastSessionAsync(WorkspaceViewModel ws, TerminalTabViewModel tab)
    {
        var def = tab.Definition ?? FindDefinition(tab.CliDefinitionId);
        if (def is null) return null;
        return (await ListSessionsAsync(ws, def, tab.AgentSessions))?.TabLast?.Id;
    }

    private string TabReply(WorkspaceViewModel ws, TerminalTabViewModel tab, string? error,
        params (string Key, string Value)[] extra)
    {
        if (error is not null) return CliIpcProtocol.ErrorJson(error);
        var reply = new JsonObject
        {
            ["ok"] = true,
            ["group_index"] = Workspaces.IndexOf(ws),
            ["tab_index"] = ws.Tabs.IndexOf(tab),
            ["uid"] = tab.Uid,
            ["title"] = tab.Title,
            ["workspace"] = ws.DisplayName,
        };
        foreach (var (key, value) in extra) reply[key] = value;
        return reply.ToJsonString();
    }
}
