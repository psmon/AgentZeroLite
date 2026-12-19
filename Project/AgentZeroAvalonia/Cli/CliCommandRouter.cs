using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Agent.Common;
using Agent.Common.Agents;
using Agent.Common.Llm.Tools;
using Agent.Common.Mcp;
using Agent.Common.Module;
using Agent.Common.Platform;
using Agent.Common.Services;
using Agent.Common.Web;
using AgentZeroAvalonia.Layout;

namespace AgentZeroAvalonia.Cli;

/// <summary>
/// Dispatches one CLI request to the running GUI (M0034–M0039). Runs on the UI thread;
/// every request and reply is the WPF host's JSON shape, so <c>-cli help agentzero</c> and
/// the printers apply unchanged. Verbs: <c>status</c>, <c>close-win</c>, <c>terminal-list</c>,
/// <c>terminal-send/-key/-read</c> (by index or <c>alias</c>), <c>terminal-alias</c>,
/// <c>layout</c>, <c>bot-chat</c>, <c>bot-ask</c>, <c>web</c> (off the UI thread, <c>req</c> echoed),
/// <c>mcp</c> (Settings → MCP from a shell: list, import, refresh, allow/deny, call).
/// The hooks below are set by the app; the tests set fakes.
/// </summary>
internal sealed class CliCommandRouter
{
    private readonly IClassicDesktopStyleApplicationLifetime? _desktop;

    /// <summary>The live workspaces; set by the app once the view model exists.</summary>
    public Func<IReadOnlyList<ICliGroupInfo>>? Groups { get; set; }

    /// <summary>Run a window command by id (the hotkey table's ids) — <c>-cli layout &lt;verb&gt;</c>.</summary>
    public Action<string>? ExecuteWindowCommand { get; set; }

    /// <summary><c>layout workspace &lt;name|index&gt;</c>: show that workspace. Returns an error, or null.</summary>
    public Func<string, string?>? ActivateWorkspace { get; set; }

    /// <summary>
    /// <c>layout smart [plan] [main tab] | gather</c> on the active workspace: (sub, plan id, main tab title) → reply
    /// JSON. Runs on the UI thread like every verb.
    /// </summary>
    public Func<string, string, string, string>? SmartSplit { get; set; }

    /// <summary><c>terminal-rename</c>: (group, tab, new title) → the old title, or an error. Runs on the UI thread.</summary>
    public Func<int, int, string, Task<(string? Old, string? Error)>>? RenameTab { get; set; }

    /// <summary><c>terminal-move</c>: (group, tab, position in its pane) → the workspace's tab titles in their new order, or an error. UI thread.</summary>
    public Func<int, int, int, Task<(IReadOnlyList<string>? Order, string? Error)>>? MoveTab { get; set; }

    /// <summary>The active workspace's split layout as stored JSON (null while unsplit), plus its pane count.</summary>
    public Func<(string? Json, int Panes, string? Workspace)>? LayoutStatus { get; set; }

    /// <summary>Terminal tabs detached into their own windows (WPF's <c>floatingWindows</c>).</summary>
    public Func<int>? FloatingCount { get; set; }

    /// <summary><c>bot-chat</c>: (from, message) into the AgentBot pane and on to the bot actor.</summary>
    public Action<string, string>? BotChat { get; set; }

    /// <summary><c>bot-ask</c>: hand a request to the agent loop as if typed in AI mode (agent-facing smoke).</summary>
    public Action<string>? BotAsk { get; set; }

    /// <summary>Where the alias registry lives; null = the shared default file. Tests point it at a temp file.</summary>
    public string? AliasRegistryPath { get; set; }

    /// <summary>The web surface <c>web</c> drives; the headless one until a Browser page exists in this host.</summary>
    public IWebToolSurface? WebSurface { get; set; }

    /// <summary>Detected agent state per running terminal (the WPF host's <c>agent-state</c> reply).</summary>
    public Func<Task<string>>? AgentState { get; set; }

    /// <summary>The Plugins page's <c>plugin</c> verbs (see <see cref="PluginVerbs"/>); null in tests.</summary>
    public Func<JsonElement, Task<string>>? PluginCommand { get; set; }

    /// <summary>The code view's <c>code open|close|status</c> (verb, path) → reply; null in tests.</summary>
    public Func<string, string, Task<string>>? CodeCommand { get; set; }

    /// <summary>The sidebar's git worktrees: <c>worktree list|open</c> (verb, arg) → reply; null in tests.</summary>
    public Func<string, string, Task<string>>? WorktreeCommand { get; set; }

    /// <summary>Turn checkpoints: <c>turns list|show|open|revert</c> (verb, args) → reply; null in tests.</summary>
    public Func<string, IReadOnlyList<string>, Task<string>>? TurnsCommand { get; set; }

    /// <summary>Agent-needs-you notifications: <c>attention status|test</c> (verb) → reply; null in tests.</summary>
    public Func<string, Task<string>>? AttentionCommand { get; set; }

    /// <summary><c>window status | desktop &lt;name&gt; | list | press &lt;button&gt; | capture [file]</c> (verb, arg, title) — virtual desktop, buttons, pictures.</summary>
    public Func<string, string, string, Task<string>>? WindowCommand { get; set; }

    /// <summary><c>workspace-list</c>: every workspace with its tabs (uid, started, state) and the definitions a new tab can use.</summary>
    public Func<string>? WorkspaceList { get; set; }

    /// <summary><c>terminal-new</c>: (workspace name|index, definition id|name, resume) → reply. Opens and starts a tab.</summary>
    public Func<string, string, string, Task<string>>? TerminalNew { get; set; }

    /// <summary><c>terminal-start</c>: (group, tab, resume) → reply. Starts a tab that has not started, without showing it.</summary>
    public Func<int, int, string, Task<string>>? TerminalStart { get; set; }

    /// <summary><c>terminal-sessions</c>: (group, tab) → the conversations that tab's agent can reopen.</summary>
    public Func<int, int, Task<string>>? TerminalSessions { get; set; }

    /// <summary>The Discord page: <c>discord status|start|stop|open|lobby|screen</c> (verb, arg) → reply; null where it is compiled out (Mac App Store) and in tests.</summary>
    public Func<string, string, Task<string>>? DiscordCommand { get; set; }

    /// <summary>The Cluster page: <c>cluster …</c> (verb, node, uid, arg) → reply; null where it is compiled out (Mac App Store) and in tests.</summary>
    public Func<string, string, string, string, Task<string>>? ClusterCommand { get; set; }

    /// <summary>The Remote page: <c>remote status|start|stop|pin</c> (verb) → reply; null where it is compiled out (Store builds) and in tests.</summary>
    public Func<string, Task<string>>? RemoteCommand { get; set; }

    /// <summary>
    /// <c>capture …</c> — the Chat capture page (verb, arg, up, down, from, to, all). Null in builds
    /// without desktop control (the Store MSIX, non-Windows).
    /// </summary>
    public Func<string, string, bool, bool, string, string, bool, Task<string>>? CaptureCommand { get; set; }

    public CliCommandRouter(IClassicDesktopStyleApplicationLifetime? desktop) => _desktop = desktop;

    public Task<string> HandleAsync(string json, CancellationToken ct)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { return Task.FromResult(CliIpcProtocol.ErrorJson("bad request json: " + ex.Message)); }

        using (doc)
        {
            var root = doc.RootElement;
            var command = Str(root, "command");
            try
            {
                switch (command)
                {
                    case "status":
                        return Task.FromResult(StatusJson());

                    case "close-win":
                        if (_desktop is null) return Task.FromResult(CliIpcProtocol.ErrorJson("no window to close"));
                        Dispatcher.UIThread.Post(() => _desktop.Shutdown(), DispatcherPriority.Background);
                        return Task.FromResult("{\"ok\":true}");

                    case "terminal-list":
                        return Task.FromResult(TerminalCatalogJson.BuildTerminalListJson(CurrentGroups(), null));

                    case "terminal-send":
                        return Task.FromResult(TerminalSend(root));

                    case "terminal-key":
                        return Task.FromResult(TerminalKey(root));

                    case "terminal-read":
                        return Task.FromResult(TerminalRead(root));

                    case "terminal-alias":
                        return Task.FromResult(TerminalAlias(root));

                    case "terminal-rename":
                        return TerminalRenameAsync(root);

                    case "terminal-move":
                        return TerminalMoveAsync(root);

                    case "layout":
                        return Task.FromResult(Layout(root));

                    case "workspace-list":
                        return Task.FromResult(WorkspaceList is null
                            ? CliIpcProtocol.ErrorJson("workspace-list is not available in this host")
                            : WorkspaceList());

                    case "terminal-new":
                        return TerminalNew is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("terminal-new is not available in this host"))
                            : TerminalNew(Str(root, "workspace"), Str(root, "definition"), Str(root, "resume"));

                    case "terminal-start":
                    {
                        if (TerminalStart is null) return Task.FromResult(CliIpcProtocol.ErrorJson("terminal-start is not available in this host"));
                        if (!TryTarget(root, out var sg, out var st, out var err)) return Task.FromResult(CliIpcProtocol.ErrorJson(err!));
                        return TerminalStart(sg, st, Str(root, "resume"));
                    }

                    case "terminal-sessions":
                    {
                        if (TerminalSessions is null) return Task.FromResult(CliIpcProtocol.ErrorJson("terminal-sessions is not available in this host"));
                        if (!TryTarget(root, out var sg, out var st, out var err)) return Task.FromResult(CliIpcProtocol.ErrorJson(err!));
                        return TerminalSessions(sg, st);
                    }

                    case "bot-ask":
                    {
                        var text = Str(root, "text");
                        if (BotAsk is null) return Task.FromResult(CliIpcProtocol.ErrorJson("AgentBot is not available in this host"));
                        if (text.Trim().Length == 0) return Task.FromResult(CliIpcProtocol.ErrorJson("text is empty"));
                        BotAsk(text);
                        AppLogger.Log($"[IPC] bot-ask len={text.Length}");
                        return Task.FromResult($"{{\"ok\":true,\"length\":{text.Length}}}");
                    }

                    case "bot-chat":
                    {
                        var message = Str(root, "message");
                        var from = root.TryGetProperty("from", out var fp) ? fp.GetString() ?? "CLI" : "CLI";
                        if (BotChat is null) return Task.FromResult(CliIpcProtocol.ErrorJson("AgentBot is not available in this host"));
                        BotChat(from, message);
                        AppLogger.Log($"[IPC] bot-chat from={from}, len={message.Length}");
                        return Task.FromResult($"{{\"ok\":true,\"from\":\"{CliIpcProtocol.Escape(from)}\",\"message_length\":{message.Length}}}");
                    }

                    case "web":
                        return WebAsync(root.Clone());

                    case "mcp":
                        return McpAsync(root.Clone());

                    case "agent-state":
                        return AgentState is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("agent-state is not available in this host"))
                            : AgentState();

                    case "plugin":
                        return PluginCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("the Plugins page is not available in this host"))
                            : PluginCommand(root.Clone());

                    case "code":
                        return CodeCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("the code view is not available in this host"))
                            : CodeCommand(Str(root, "verb").ToLowerInvariant(), Str(root, "path"));

                    case "worktree":
                        return WorktreeCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("worktrees are not available in this host"))
                            : WorktreeCommand(Str(root, "verb").ToLowerInvariant(), Str(root, "arg"));

                    case "turns":
                    {
                        if (TurnsCommand is null) return Task.FromResult(CliIpcProtocol.ErrorJson("turn checkpoints are not available in this host"));
                        var args = root.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array
                            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList()
                            : new List<string>();
                        return TurnsCommand(Str(root, "verb").ToLowerInvariant(), args);
                    }

                    case "attention":
                        return AttentionCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("notifications are not available in this host"))
                            : AttentionCommand(Str(root, "verb").ToLowerInvariant());

                    case "window":
                        return WindowCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("window control is not available in this host"))
                            : WindowCommand(Str(root, "verb").ToLowerInvariant(), Str(root, "arg"), Str(root, "title"));

                    case "remote":
                    case "remote-pin":   // the WPF host's verb
                        return RemoteCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("remote control is not part of this edition (the Store builds leave it out — use the download from GitHub Releases)"))
                            : RemoteCommand(command == "remote-pin" ? "pin" : Str(root, "verb").ToLowerInvariant());

                    case "discord":
                        return DiscordCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("the Discord remote is not part of this edition"))
                            : DiscordCommand(Str(root, "verb").ToLowerInvariant(), Str(root, "arg"));

                    case "cluster":
                        return ClusterCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("AgentZero Cluster is not part of this edition (the Mac App Store build leaves it out)"))
                            : ClusterCommand(Str(root, "verb").ToLowerInvariant(), Str(root, "node"), Str(root, "uid"), Str(root, "arg"));

                    case "capture":
                        return CaptureCommand is null
                            ? Task.FromResult(CliIpcProtocol.ErrorJson("chat capture is not part of this edition (Windows download builds only — use the download from GitHub Releases)"))
                            : CaptureCommand(Str(root, "verb").ToLowerInvariant(), Str(root, "arg"), Bool(root, "up"), Bool(root, "down"),
                                Str(root, "from"), Str(root, "to"), Bool(root, "all"));

                    default:
                        return Task.FromResult(CliIpcProtocol.ErrorJson($"unknown command '{command}' (not ported to the Avalonia host yet)"));
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log($"[IPC] {command} failed: {ex.GetType().Name}: {ex.Message}");
                return Task.FromResult(CliIpcProtocol.ErrorJson($"{command} failed: {ex.Message}"));
            }
        }
    }

    private static bool Bool(JsonElement r, string name)
        => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string Str(JsonElement r, string name)
        => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement r, string name, int fallback)
        => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : fallback;

    private IReadOnlyList<ICliGroupInfo> CurrentGroups() => Groups?.Invoke() ?? Array.Empty<ICliGroupInfo>();

    private TerminalAliasRegistry LoadAliases() => TerminalAliasRegistry.Load(AliasRegistryPath);

    private string StatusJson()
    {
        var groups = CurrentGroups();
        var terminals = groups.Sum(g => g.TabsView.Count);
        return "{\"ok\":true,\"running\":true,\"host\":\"avalonia\"" +
               $",\"version\":\"{CliIpcProtocol.Escape(AppVersionProvider.GetDisplayVersion())}\"" +
               $",\"os\":\"{CliIpcProtocol.Escape(Environment.OSVersion.ToString())}\"" +
               $",\"groups\":{groups.Count},\"terminals\":{terminals}}}";
    }

    // ── target resolution: {group_index, tab_index}, {alias} (WPF TryResolveCliTarget) or {uid} ──

    private bool TryTarget(JsonElement root, out int g, out int t, out string? error)
    {
        g = t = -1;
        error = null;
        if (root.TryGetProperty("uid", out var up) && up.ValueKind == JsonValueKind.String)
        {
            // The tab's own id (ITerminalTabIdentity): unlike an index it does not move when a tab
            // before it closes, unlike a title it is not renamed — what something kept outside the
            // app (a chat thread) points at.
            var uid = up.GetString() ?? "";
            var groups = CurrentGroups();
            for (var gi = 0; gi < groups.Count; gi++)
                for (var ti = 0; ti < groups[gi].TabsView.Count; ti++)
                    if (groups[gi].TabsView[ti] is ITerminalTabIdentity id
                        && string.Equals(id.Uid, uid, StringComparison.OrdinalIgnoreCase))
                    {
                        g = gi;
                        t = ti;
                        return true;
                    }
            error = $"No terminal has uid '{uid}'. Use workspace-list to see them.";
            return false;
        }
        if (root.TryGetProperty("alias", out var ap) && ap.ValueKind == JsonValueKind.String)
        {
            var alias = ap.GetString() ?? "";
            var target = LoadAliases().Resolve(alias);
            if (target is null)
            {
                error = $"Alias '{alias}' is not defined. Assign it with: terminal-alias set <group> <tab> {alias}";
                return false;
            }
            var groups = CurrentGroups();
            for (var gi = 0; gi < groups.Count; gi++)
                for (var ti = 0; ti < groups[gi].TabsView.Count; ti++)
                    if (groups[gi].DisplayName == target.GroupName && groups[gi].TabsView[ti].Title == target.Title)
                    {
                        g = gi;
                        t = ti;
                        return true;
                    }
            error = $"Alias '{alias}' → \"{target.GroupName}/{target.Title}\" matches no live terminal.";
            return false;
        }
        if (root.TryGetProperty("group_index", out var gp) && gp.TryGetInt32(out g)
            && root.TryGetProperty("tab_index", out var tp) && tp.TryGetInt32(out t))
            return true;
        error = "Expected group_index and tab_index (or alias, or uid). Use terminal-list to see available terminals.";
        return false;
    }

    private bool TryResolve(JsonElement root, out int g, out int t, out ITerminalSession? session, out string? errorJson)
    {
        session = null;
        if (!TryTarget(root, out g, out t, out var err))
        {
            errorJson = CliIpcProtocol.ErrorJson(err!);
            return false;
        }
        return TerminalCatalogJson.TryResolveSession(CurrentGroups(), g, t, out _, out _, out session, out errorJson,
            $"Invalid group_index {g}. Use terminal-list to see available groups.",
            $"Invalid tab_index {t} in group {g}. Use terminal-list to see available tabs.",
            $"Terminal [{g}:{t}] is not started. Activate the tab in AgentZero first.");
    }

    // ── terminal verbs (WPF MainWindow.HandleTerminalSend/Key/Read, same replies) ──

    private string TerminalSend(JsonElement root)
    {
        if (!TryResolve(root, out var g, out var t, out var session, out var errorJson)) return errorJson!;
        var text = Str(root, "text");
        if (!session!.IsRunning)
        {
            AppLogger.Log($"[IPC] terminal-send REJECTED [{g}:{t}] | label=\"{session.SessionId}\" running=false");
            return CliIpcProtocol.ErrorJson($"Terminal [{g}:{t}] session is not running (PTY dead). id={session.InternalId}");
        }
        session.WriteAndSubmit(text);
        var preview = text.Length <= 30 ? text : text[..30] + "…";
        AppLogger.Log($"[IPC] terminal-send [{g}:{t}] | label=\"{session.SessionId}\" len={text.Length} preview=\"{preview}\"");
        return $"{{\"ok\":true,\"group_index\":{g},\"tab_index\":{t},\"sent_length\":{text.Length}}}";
    }

    private string TerminalKey(JsonElement root)
    {
        if (!TryResolve(root, out var g, out var t, out var session, out var errorJson)) return errorJson!;
        var key = Str(root, "key").ToLowerInvariant();
        var seq = KeySequence(key);
        if (seq.Length == 0)
            return CliIpcProtocol.ErrorJson($"Unknown key: {key}. Use terminal-key --help.");
        session!.NoteInputAttempt("cli");
        session.Write(seq.AsSpan());
        AppLogger.Log($"[IPC] terminal-key [{g}:{t}] | label=\"{session.SessionId}\" key={key} bytes={seq.Length}");
        return $"{{\"ok\":true,\"group_index\":{g},\"tab_index\":{t},\"key\":\"{CliIpcProtocol.Escape(key)}\"}}";
    }

    /// <summary>The WPF host's key alias table (HandleTerminalKey), verbatim.</summary>
    internal static string KeySequence(string key) => key switch
    {
        "cr" or "enter" => "\r",
        "lf" => "\n",
        "crlf" => "\r\n",
        "esc" => "\x1B",
        "tab" => "\t",
        "shifttab" or "backtab" => "\x1b[Z",
        "backspace" => "\x08",
        "del" => "\x7F",
        "ctrlc" => "\x03",
        "ctrld" => "\x04",
        "up" => "\x1B[A",
        "down" => "\x1B[B",
        "right" => "\x1B[C",
        "left" => "\x1B[D",
        _ when key.StartsWith("hex:", StringComparison.Ordinal) => ParseHexKey(key[4..]),
        _ => "",
    };

    private static string ParseHexKey(string hex)
    {
        hex = hex.Replace(" ", "").Replace("-", "");
        if (hex.Length == 0 || hex.Length % 2 != 0) return "";
        var chars = new char[hex.Length / 2];
        for (var i = 0; i < chars.Length; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out var b)) return "";
            chars[i] = (char)b;
        }
        return new string(chars);
    }

    private string TerminalRead(JsonElement root)
    {
        if (!TryResolve(root, out var g, out var t, out var session, out var errorJson)) return errorJson!;
        var lastN = Int(root, "last", 0);
        string text;
        if (lastN > 0)
        {
            var total = session!.OutputLength;
            var start = Math.Max(0, total - lastN);
            var len = total - start;
            text = len > 0 ? session.ReadOutput(start, len) : "";
        }
        else
        {
            text = session!.GetConsoleText();
        }
        text = ApprovalParser.StripAnsiCodes(text);
        AppLogger.Log($"[IPC] terminal-read [{g}:{t}] | label=\"{session.SessionId}\" last_n={lastN} returned={text.Length}");
        return $"{{\"ok\":true,\"group_index\":{g},\"tab_index\":{t},\"length\":{text.Length},\"text\":\"{CliIpcProtocol.Escape(text)}\"}}";
    }

    // ── terminal-rename ──

    private async Task<string> TerminalRenameAsync(JsonElement root)
    {
        if (RenameTab is null) return CliIpcProtocol.ErrorJson("tab renaming is not wired");
        if (!TryTarget(root, out var g, out var t, out var err)) return CliIpcProtocol.ErrorJson(err!);
        var name = Str(root, "name").Trim();
        if (name.Length == 0) return CliIpcProtocol.ErrorJson("name is empty");
        var (old, error) = await RenameTab(g, t, name);
        if (error is not null) return CliIpcProtocol.ErrorJson(error);
        AppLogger.Log($"[IPC] terminal-rename [{g}:{t}] '{old}' -> '{name}'");
        return $"{{\"ok\":true,\"group_index\":{g},\"tab_index\":{t},\"old\":\"{CliIpcProtocol.Escape(old ?? "")}\",\"title\":\"{CliIpcProtocol.Escape(name)}\"}}";
    }

    // ── terminal-move (the drag along a tab strip, for scripts and tests) ──

    private async Task<string> TerminalMoveAsync(JsonElement root)
    {
        if (MoveTab is null) return CliIpcProtocol.ErrorJson("tab moving is not wired");
        if (!TryTarget(root, out var g, out var t, out var err)) return CliIpcProtocol.ErrorJson(err!);
        var to = Int(root, "to", -1);
        if (to < 0) return CliIpcProtocol.ErrorJson("position must be 0 or more");
        var (order, error) = await MoveTab(g, t, to);
        if (error is not null) return CliIpcProtocol.ErrorJson(error);
        AppLogger.Log($"[IPC] terminal-move [{g}:{t}] -> {to}");
        var titles = string.Join(",", (order ?? []).Select(x => $"\"{CliIpcProtocol.Escape(x)}\""));
        return $"{{\"ok\":true,\"group_index\":{g},\"position\":{to},\"tabs\":[{titles}]}}";
    }

    // ── terminal-alias (WPF HandleTerminalAlias, same replies) ──

    private string TerminalAlias(JsonElement root)
    {
        var sub = Str(root, "sub").ToLowerInvariant();
        var groups = CurrentGroups();
        var reg = LoadAliases();
        switch (sub)
        {
            case "set":
            {
                var g = Int(root, "group_index", -1);
                var t = Int(root, "tab_index", -1);
                var name = Str(root, "name");
                if (g < 0 || g >= groups.Count || t < 0 || t >= groups[g].TabsView.Count)
                    return CliIpcProtocol.ErrorJson($"Invalid [{g}:{t}]. Use terminal-list.");
                var groupName = groups[g].DisplayName;
                var title = groups[g].TabsView[t].Title;
                if (!reg.Set(name, groupName, title))
                    return CliIpcProtocol.ErrorJson($"Invalid alias '{name}' (letters/digits/-/_, 1–64 chars).");
                reg.Save(AliasRegistryPath);
                return $"{{\"ok\":true,\"alias\":\"{CliIpcProtocol.Escape(name)}\",\"group\":\"{CliIpcProtocol.Escape(groupName)}\",\"title\":\"{CliIpcProtocol.Escape(title)}\"}}";
            }
            case "rm":
            {
                var name = Str(root, "name");
                var removed = reg.Remove(name);
                if (removed) reg.Save(AliasRegistryPath);
                return removed
                    ? $"{{\"ok\":true,\"alias\":\"{CliIpcProtocol.Escape(name)}\"}}"
                    : $"{{\"ok\":false,\"alias\":\"{CliIpcProtocol.Escape(name)}\",\"error\":\"alias not found\"}}";
            }
            default:
            {
                var sb = new StringBuilder("{\"ok\":true,\"aliases\":[");
                var first = true;
                foreach (var kv in reg.Entries)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    int rg = -1, rt = -1;
                    for (var gi = 0; gi < groups.Count && rg < 0; gi++)
                        for (var ti = 0; ti < groups[gi].TabsView.Count; ti++)
                            if (groups[gi].DisplayName == kv.Value.GroupName && groups[gi].TabsView[ti].Title == kv.Value.Title)
                            {
                                rg = gi;
                                rt = ti;
                                break;
                            }
                    sb.Append('{')
                      .Append($"\"alias\":\"{CliIpcProtocol.Escape(kv.Key)}\"")
                      .Append($",\"group\":\"{CliIpcProtocol.Escape(kv.Value.GroupName)}\"")
                      .Append($",\"title\":\"{CliIpcProtocol.Escape(kv.Value.Title)}\"")
                      .Append($",\"group_index\":{rg},\"tab_index\":{rt}")
                      .Append($",\"live\":{(rg >= 0 ? "true" : "false")}")
                      .Append('}');
                }
                return sb.Append("]}").ToString();
            }
        }
    }

    // ── layout (WPF -cli layout <verb>) ──

    private string Layout(JsonElement root)
    {
        var sub = Str(root, "sub").ToLowerInvariant();
        if (sub is "smart" or "gather")
        {
            if (SmartSplit is null) return CliIpcProtocol.ErrorJson("smart split is not wired");
            var words = Str(root, "name").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            return SmartSplit(sub, words.Length > 0 ? words[0] : "", words.Length > 1 ? words[1] : "");
        }
        if (sub == "workspace")
        {
            if (ActivateWorkspace is null) return CliIpcProtocol.ErrorJson("workspace switching is not wired");
            if (ActivateWorkspace(Str(root, "name")) is { } error) return CliIpcProtocol.ErrorJson(error);
            var (j, p, w) = LayoutStatus?.Invoke() ?? (null, 0, null);
            return "{\"ok\":true,\"sub\":\"workspace\",\"workspace\":" + (w is null ? "null" : "\"" + CliIpcProtocol.Escape(w) + "\"")
                   + ",\"panes\":" + p + ",\"layout\":" + (j ?? "null") + "}";
        }
        var id = sub switch
        {
            "split-right" => WindowCommandIds.SplitRight,
            "split-down" => WindowCommandIds.SplitDown,
            "close-tab" => WindowCommandIds.CloseTab,
            "add" or "new-tab" => WindowCommandIds.TerminalAdd,
            "float" or "detach" => WindowCommandIds.Float,
            "dock" => WindowCommandIds.Dock,
            "close-pane" => HotkeyTable.ClosePane,
            "next-tab" => HotkeyTable.NextTab,
            "prev-tab" => HotkeyTable.PrevTab,
            "move-tab" => HotkeyTable.MoveTabNextPane,
            "focus-left" => HotkeyTable.FocusLeft,
            "focus-right" => HotkeyTable.FocusRight,
            "focus-up" => HotkeyTable.FocusUp,
            "focus-down" => HotkeyTable.FocusDown,
            "bot-toggle" => HotkeyTable.BotToggle,
            "bot-embed" => HotkeyTable.BotEmbedToggle,
            "status" or "" => null,
            _ => sub.Contains('.') ? sub : "?",
        };
        if (id == "?")
            return CliIpcProtocol.ErrorJson($"Unknown layout verb '{sub}'. Use: status, workspace <name|index>, smart [plan] [main tab], gather, split-right, split-down, float, dock, close-tab, close-pane, add, next-tab, prev-tab, move-tab, focus-left|right|up|down, bot-toggle, bot-embed");
        if (id is not null)
        {
            if (ExecuteWindowCommand is null) return CliIpcProtocol.ErrorJson("layout commands are not wired");
            ExecuteWindowCommand(id);
        }
        var (json, panes, ws) = LayoutStatus?.Invoke() ?? (null, 0, null);
        var wsJson = ws is null ? "null" : "\"" + CliIpcProtocol.Escape(ws) + "\"";
        return "{\"ok\":true,\"sub\":\"" + CliIpcProtocol.Escape(sub.Length == 0 ? "status" : sub) + "\""
               + ",\"workspace\":" + wsJson
               + ",\"panes\":" + panes
               + ",\"floatingWindows\":" + (FloatingCount?.Invoke() ?? 0)
               + ",\"layout\":" + (json ?? "null") + "}";
    }

    // ── web (WPF HandleWebCommand: runs off the UI thread, echoes req) ──

    private async Task<string> WebAsync(JsonElement root)
    {
        var verb = Str(root, "verb");
        var req = Str(root, "req");
        var url = Str(root, "url");
        var query = Str(root, "query");
        var mode = Str(root, "mode");
        var find = Str(root, "find");
        var tab = Int(root, "tab", 0);
        var max = Int(root, "max", 5);
        var maxChars = Int(root, "max_chars", 0);
        var surface = WebSurface;
        string json;
        if (surface is null)
        {
            json = ToolJson.Fail("the web surface is not available in this host");
        }
        else
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                json = await Task.Run(async () => verb switch
                {
                    "open" => await surface.OpenAsync(url, tab, cts.Token),
                    "search" => await surface.SearchAsync(query, Math.Clamp(max, 1, 10), cts.Token),
                    "read" => await surface.ReadAsync(tab, string.IsNullOrEmpty(mode) ? "summary" : mode,
                                  string.IsNullOrEmpty(find) ? null : find, maxChars, cts.Token),
                    "tabs" => await surface.ListTabsAsync(cts.Token),
                    _ => ToolJson.Fail($"unknown web verb '{verb}'"),
                });
            }
            catch (Exception ex)
            {
                AppLogger.Log($"[IPC] web {verb} failed: {ex.GetType().Name}: {ex.Message}");
                json = ToolJson.Fail(ex.Message);
            }
        }
        json = WithReq(json, req);
        AppLogger.Log($"[IPC] web {verb} -> {json.Length} chars");
        return json;
    }

    private static string WithReq(string json, string req)
    {
        if (string.IsNullOrEmpty(req)) return json;
        try
        {
            var node = JsonNode.Parse(json)!.AsObject();
            node["req"] = req;
            return node.ToJsonString(ToolJson.Options);
        }
        catch
        {
            return json;
        }
    }

    // ── mcp: the Settings → MCP page from a shell (this host only) ──────────────

    private static async Task<string> McpAsync(JsonElement root)
    {
        var verb = Str(root, "verb");
        var name = Str(root, "name");
        var opts = ToolJson.Options;
        switch (verb)
        {
            case "list":
            {
                var settings = McpSettingsStore.Load();
                var servers = new JsonArray();
                foreach (var s in settings.Servers)
                    servers.Add(new JsonObject
                    {
                        ["name"] = s.Name,
                        ["enabled"] = s.Enabled,
                        ["transport"] = s.Transport,
                        ["target"] = s.Transport == McpTransportKind.Stdio ? $"{s.Command} {string.Join(' ', s.Args)}".TrimEnd() : s.Url,
                        ["tools_loaded_at"] = s.ToolsLoadedAt?.ToString("o"),
                        ["tools"] = new JsonArray(s.Tools.Select(t => (JsonNode)new JsonObject
                        {
                            ["name"] = McpToolNames.Qualify(s.Name, t.Name),
                            ["allowed"] = s.IsToolAllowed(t.Name),
                            ["args"] = DynamicToolCatalog.DescribeArgs(t.InputSchema),
                        }).ToArray()),
                    });
                return new JsonObject
                {
                    ["ok"] = true,
                    ["servers"] = servers,
                    ["agent_tools"] = McpHub.EnabledToolSpecs(settings).Count,
                }.ToJsonString(opts);
            }

            case "import":
            {
                List<McpServerConfig> found;
                try { found = McpSettingsStore.ParseServersJson(Str(root, "json")); }
                catch (JsonException ex) { return CliIpcProtocol.ErrorJson("not an mcpServers JSON block: " + ex.Message); }
                if (found.Count == 0) return CliIpcProtocol.ErrorJson("no servers in that JSON");
                var settings = McpSettingsStore.Load();
                var report = new JsonArray();
                foreach (var cfg in found)
                {
                    settings.Servers.RemoveAll(s => string.Equals(s.Name, cfg.Name, StringComparison.OrdinalIgnoreCase));
                    settings.Servers.Add(cfg);
                    report.Add(await LoadInto(cfg));
                }
                McpSettingsStore.Save(settings);
                await McpHub.Shared.ResetAsync();
                return new JsonObject { ["ok"] = true, ["imported"] = report }.ToJsonString(opts);
            }

            case "refresh":
            {
                var settings = McpSettingsStore.Load();
                var cfg = settings.Find(name);
                if (cfg is null) return CliIpcProtocol.ErrorJson($"no MCP server named '{name}'");
                var r = await LoadInto(cfg);
                McpSettingsStore.Save(settings);
                await McpHub.Shared.ResetAsync();
                return new JsonObject { ["ok"] = r["error"] is null, ["server"] = r }.ToJsonString(opts);
            }

            case "allow":
            case "deny":
            {
                if (!McpToolNames.TrySplit(name, out var server, out var tool)) return CliIpcProtocol.ErrorJson("expected <server>.<tool>");
                var settings = McpSettingsStore.Load();
                var cfg = settings.Find(server);
                if (cfg is null) return CliIpcProtocol.ErrorJson($"no MCP server named '{server}'");
                if (cfg.Tools.All(t => t.Name != tool)) return CliIpcProtocol.ErrorJson($"'{server}' has no loaded tool '{tool}' (mcp refresh {server})");
                cfg.DisabledTools.RemoveAll(t => t == tool);
                if (verb == "deny") cfg.DisabledTools.Add(tool);
                McpSettingsStore.Save(settings);
                return new JsonObject { ["ok"] = true, ["tool"] = name, ["allowed"] = verb == "allow" }.ToJsonString(opts);
            }

            case "call":
            {
                JsonObject args;
                try { args = JsonNode.Parse(Str(root, "args") is { Length: > 0 } a ? a : "{}") as JsonObject ?? new JsonObject(); }
                catch (JsonException ex) { return CliIpcProtocol.ErrorJson("args is not a JSON object: " + ex.Message); }
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(110));
                return await McpHub.Shared.CallAsync(name, args, cts.Token);
            }

            default:
                return CliIpcProtocol.ErrorJson($"unknown mcp verb '{verb}' (list | import | refresh | allow | deny | call)");
        }

        static async Task<JsonObject> LoadInto(McpServerConfig cfg)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var (tools, label) = await McpHub.LoadToolsAsync(cfg, cts.Token);
                cfg.Tools = tools.ToList();
                cfg.ToolsLoadedAt = DateTime.UtcNow;
                return new JsonObject { ["name"] = cfg.Name, ["server"] = label, ["tools"] = tools.Count };
            }
            catch (Exception ex)
            {
                return new JsonObject { ["name"] = cfg.Name, ["error"] = ex.Message };
            }
        }
    }
}
