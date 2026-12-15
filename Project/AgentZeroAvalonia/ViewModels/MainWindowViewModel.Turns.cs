using System.Text.Json.Nodes;
using Agent.Common;
using Agent.Common.Agents;
using Agent.Common.Platform;
using Agent.Common.Workspace.Turns;
using Avalonia.Threading;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>What the shell asks the view to open: the turn window of a workspace, narrowed to a tree and/or a tab.</summary>
public sealed record TurnWindowRequest(WorkspaceViewModel Workspace, string? TreeFolder, string? TabUid);

/// <summary>
/// Turn checkpoints (ADE-4) in the shell. Every detection pass hands the recorder what each started
/// terminal is doing — a tab going into Working/Blocked starts a turn, leaving it ends one — and the
/// sidebar's workspace / worktree / tab menus open ⏱ Turn history, one window per workspace.
/// Recording runs whether or not a window is open.
/// </summary>
public partial class MainWindowViewModel : ITurnHost
{
    private TurnRecorder? _turns;

    /// <summary>The turn recorder (created on first use, under the profile's data root).</summary>
    public TurnRecorder Turns => _turns ??= new TurnRecorder(new TurnSnapshotStore());

    /// <summary>Raised on the UI thread when a turn window should open (or come forward and re-filter).</summary>
    public event Action<TurnWindowRequest>? TurnWindowRequested;

    /// <summary>Feed the recorder from the detection pass that just ran (<see cref="RefreshActiveSessions"/>).</summary>
    private void ObserveTurns()
    {
        var seen = new List<TurnObservation>();
        for (int g = 0; g < Workspaces.Count; g++)
        {
            var ws = Workspaces[g];
            for (int t = 0; t < ws.Tabs.Count; t++)
            {
                var tab = ws.Tabs[t];
                if (!tab.IsTerminalStarted) continue;
                var s = _agentTracker.Lookup(g, t);
                seen.Add(new TurnObservation(tab.Uid, tab.Title, ws.DirectoryPath, tab.Tree?.Path ?? ws.DirectoryPath,
                    tab.TreeLabel.Length > 0 ? tab.TreeLabel : null, s?.Session?.Agent,
                    Working: s?.Activity == AgentActivity.Working, Blocked: s?.Activity == AgentActivity.Blocked));
            }
        }
        Turns.Observe(seen);
    }

    public void OpenTurnHistory(WorkspaceViewModel ws, string? treeFolder = null, string? tabUid = null)
        => TurnWindowRequested?.Invoke(new TurnWindowRequest(ws, treeFolder, tabUid));

    /// <summary>A worktree row's menu: the window of the workspace it is listed under, narrowed to that tree.</summary>
    private void OpenWorktreeTurns(WorktreeEntryViewModel entry)
    {
        var host = Workspaces.FirstOrDefault(w => w.Worktrees.Contains(entry)) ?? entry.Workspace;
        if (host is not null) OpenTurnHistory(host, entry.Path);
    }

    /// <summary>A tab's menu: its workspace's window, narrowed to that tab.</summary>
    public void OpenTabTurns(TerminalTabViewModel tab)
    {
        var ws = Workspaces.FirstOrDefault(w => w.Tabs.Contains(tab));
        if (ws is not null) OpenTurnHistory(ws, null, tab.Uid);
    }

    // ── ITurnHost ────────────────────────────────────────────────────────────

    public IReadOnlyList<string> TurnScope(string workspace)
    {
        var scope = new List<string> { workspace };
        var host = Workspaces.FirstOrDefault(w => TurnRecorder.SameFolder(w.DirectoryPath, workspace));
        if (host is not null)
            foreach (var tree in host.Worktrees)
                if (tree.Workspace is { } opened) scope.Add(opened.DirectoryPath);
        return scope;
    }

    private TerminalTabViewModel? TabByUid(string uid)
        => Workspaces.SelectMany(w => w.Tabs).FirstOrDefault(t => t.Uid == uid);

    public string? TabTitle(string tabUid) => TabByUid(tabUid)?.Title;

    public string? SendToTab(string tabUid, string text)
    {
        var tab = TabByUid(tabUid);
        if (tab is null) return "That tab is no longer open.";
        if (tab.Session is not { } session || !tab.IsTerminalStarted) return $"{tab.Title} has no running terminal.";
        _ = TerminalTextSender.SendAsync(session, text);
        AppLogger.Log($"[Turns] sent {text.Length} chars to {tab.Title}");
        return null;
    }

    public bool GoToTab(string tabUid)
    {
        var tab = TabByUid(tabUid);
        if (tab is null) return false;
        Page = AppPage.Terminals;
        SelectTab(tab);
        MainWindowRaiseRequested?.Invoke();
        return true;
    }

    /// <summary>The view brings the main window forward (a turn window's "go to tab").</summary>
    public event Action? MainWindowRaiseRequested;

    public async Task<string?> OpenInCodeAsync(string fullPath)
    {
        CodeVisible = true;
        BottomTab = BottomTab.Code;
        Code.ShowFilesCommand.Execute(null);
        return await Code.OpenAsync(fullPath);
    }

    // ── -cli turns ───────────────────────────────────────────────────────────

    /// <summary>
    /// <c>turns list [workspace] | show &lt;id&gt; | open [workspace] [--tab uid] [--tree path] | revert &lt;id&gt; [path…] [--force]</c>.
    /// </summary>
    public async Task<string> TurnsCommandAsync(string verb, IReadOnlyList<string> args)
    {
        string? Flag(string name)
        {
            for (int i = 0; i < args.Count - 1; i++) if (args[i] == name) return args[i + 1];
            return null;
        }
        var positional = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] is "--tab" or "--tree") { i++; continue; }
            if (args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            positional.Add(args[i]);
        }

        WorkspaceViewModel? Ws(string? key) => string.IsNullOrWhiteSpace(key) ? ActiveWorkspace : FindWorkspace(key);
        TurnRecord? FindTurn(string id, out WorkspaceViewModel? owner)
        {
            foreach (var w in Workspaces)
                foreach (var scope in TurnScope(w.DirectoryPath))
                    if (Turns.Find(scope, id) is { } t) { owner = w; return t; }
            owner = null;
            return null;
        }

        switch (verb)
        {
            case "" or "list":
            {
                var ws = Ws(positional.FirstOrDefault());
                if (ws is null) return CliIpcProtocol.ErrorJson("no such workspace");
                var all = TurnScope(ws.DirectoryPath).SelectMany(Turns.For).OrderByDescending(t => t.StartUtc).ToList();
                var arr = new JsonArray();
                foreach (var t in all) arr.Add(TurnJson(t, Turns.Overlapping(t, all).Count));
                return new JsonObject
                {
                    ["ok"] = true, ["workspace"] = ws.DisplayName, ["folder"] = ws.DirectoryPath,
                    ["disabled"] = Turns.DisabledReason, ["notRecorded"] = Turns.FailureFor(ws.DirectoryPath),
                    ["store"] = Turns.Store.Root, ["turns"] = arr,
                }.ToJsonString();
            }
            case "show":
            {
                if (positional.FirstOrDefault() is not { } id || FindTurn(id, out _) is not { } turn)
                    return CliIpcProtocol.ErrorJson("usage: turns show <id> (ids from turns list)");
                var diff = await Turns.DiffAsync(turn);
                if (!diff.Ok) return CliIpcProtocol.ErrorJson(diff.Error ?? "diff failed");
                var files = new JsonArray();
                foreach (var f in diff.Files)
                    files.Add(new JsonObject
                    {
                        ["path"] = f.NewPath is "/dev/null" or "" ? f.OldPath : f.NewPath,
                        ["new"] = f.IsNew, ["deleted"] = f.IsDeleted, ["binary"] = f.IsBinary,
                        ["adds"] = f.Hunks.Sum(h => h.Lines.Count(l => l.Kind == Agent.Common.Module.GitDiffReader.LineKind.Add)),
                        ["dels"] = f.Hunks.Sum(h => h.Lines.Count(l => l.Kind == Agent.Common.Module.GitDiffReader.LineKind.Delete)),
                    });
                var json = TurnJson(turn, 0);
                json["ok"] = true;
                json["diff"] = files;
                return json.ToJsonString();
            }
            case "open":
            {
                var ws = Ws(positional.FirstOrDefault());
                if (ws is null) return CliIpcProtocol.ErrorJson("no such workspace");
                OpenTurnHistory(ws, Flag("--tree"), Flag("--tab"));
                return new JsonObject { ["ok"] = true, ["workspace"] = ws.DisplayName, ["opened"] = true }.ToJsonString();
            }
            case "revert":
            {
                if (positional.FirstOrDefault() is not { } id || FindTurn(id, out _) is not { } turn)
                    return CliIpcProtocol.ErrorJson("usage: turns revert <id> [path…] [--force]");
                var paths = positional.Count > 1 ? positional.Skip(1).ToList() : null;
                var outcome = await Turns.RevertAsync(turn, paths, args.Contains("--force"));
                return new JsonObject
                {
                    ["ok"] = outcome.Ok, ["id"] = turn.Id,
                    ["reverted"] = new JsonArray(outcome.Reverted.Select(p => (JsonNode)p).ToArray()),
                    ["conflicts"] = new JsonArray(outcome.Conflicts.Select(p => (JsonNode)p).ToArray()),
                    ["failed"] = new JsonArray(outcome.Failed.Select(f => (JsonNode)new JsonObject { ["path"] = f.Path, ["error"] = f.Error }).ToArray()),
                    ["hint"] = outcome.Conflicts.Count > 0 ? "these files changed after the turn; nothing was written — add --force to overwrite" : null,
                }.ToJsonString();
            }
            default:
                return CliIpcProtocol.ErrorJson($"unknown turns verb '{verb}' (list | show | open | revert)");
        }
    }

    private static JsonObject TurnJson(TurnRecord t, int overlaps) => new()
    {
        ["id"] = t.Id, ["tab"] = t.TabTitle, ["tabUid"] = t.TabUid, ["agent"] = t.Agent,
        ["folder"] = t.Folder, ["tree"] = t.TreeLabel, ["running"] = t.IsRunning,
        ["start"] = t.StartUtc.ToString("o"), ["end"] = t.EndUtc?.ToString("o"),
        ["seconds"] = (int)t.Duration.TotalSeconds, ["files"] = t.Files, ["adds"] = t.Adds, ["dels"] = t.Dels,
        ["paths"] = new JsonArray(t.Paths.Select(p => (JsonNode)p).ToArray()),
        ["overlaps"] = overlaps,
        ["reverted"] = new JsonArray(t.Reverts.Select(r => r.Path).Distinct().Select(p => (JsonNode)p).ToArray()),
    };
}
