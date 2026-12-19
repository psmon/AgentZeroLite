using System.Diagnostics;
using System.Text.Json;
using Agent.Common;
using Agent.Common.Module;
using Agent.Common.Agents;
using Agent.Common.Platform;

namespace AgentZeroAvalonia.Cli;

/// <summary>
/// <c>AgentZeroLite -cli &lt;verb&gt;</c> on the Avalonia host (M0034 skeleton; the full
/// verb set lands in M0039). Global options and the usage text follow the WPF
/// <c>CliHandler</c> so scripts written for one host run against the other.
/// </summary>
internal static class CliMain
{
    public static int Run(string[] args)
    {
        if (OperatingSystem.IsWindows()) WindowsConsole.Attach();
        try
        {
            return RunCore(args);
        }
        finally
        {
            if (OperatingSystem.IsWindows()) WindowsConsole.Detach();
        }
    }

    private static int RunCore(string[] args)
    {
        var cliArgs = args.SkipWhile(a => !a.Equals("-cli", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
        var client = new CliClient();

        for (var i = cliArgs.Count - 1; i >= 0; i--)
        {
            if (cliArgs[i].Equals("--no-wait", StringComparison.OrdinalIgnoreCase))
            {
                client.NoWait = true;
                cliArgs.RemoveAt(i);
            }
            else if (cliArgs[i].Equals("--timeout", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Count)
            {
                if (int.TryParse(cliArgs[i + 1], out var t)) client.TimeoutMs = t;
                cliArgs.RemoveAt(i + 1);
                cliArgs.RemoveAt(i);
            }
        }

        if (cliArgs.Count == 0)
        {
            PrintUsage();
            return 0;
        }

        var command = cliArgs[0].ToLowerInvariant();
        var rest = cliArgs.Skip(1).ToArray();
        return command switch
        {
            "help" or "--help" or "-h" or "/?" => Help(rest),
            "version" or "--version" or "-v" => PrintVersion(),
            "status" => Status(client),
            "open-win" => OpenWin(),
            "close-win" => Simple(client, "{\"command\":\"close-win\"}", "Close signal sent to AgentZero Lite."),
            "selftest" => SelfTest.Run(rest),
            "terminal-list" => TerminalVerbs.List(client),
            "terminal-send" => TerminalVerbs.Send(client, rest),
            "terminal-key" => TerminalVerbs.Key(client, rest),
            "terminal-read" => TerminalVerbs.Read(client, rest),
            "layout" => TerminalVerbs.Layout(client, rest),
            "bot-chat" => TerminalVerbs.BotChat(client, rest),
            "bot-ask" => TerminalVerbs.BotAsk(client, rest),
            "terminal-wait" => MoreVerbs.TerminalWait(client, rest),
            "terminal-alias" => MoreVerbs.TerminalAlias(client, rest),
            "terminal-rename" => MoreVerbs.TerminalRename(client, rest),
            "terminal-move" => MoreVerbs.TerminalMove(client, rest),
            "workspace-list" => TabVerbs.WorkspaceList(client),
            "terminal-new" => TabVerbs.TerminalNew(client, rest),
            "terminal-start" => TabVerbs.TerminalStart(client, rest),
            "terminal-sessions" => TabVerbs.TerminalSessions(client, rest),
            "web" => MoreVerbs.Web(client, rest),
            "mcp" => MoreVerbs.Mcp(client, rest),
            "plugin" => PluginVerbs.Run(client, rest),
            "code" => Code(client, rest),
            "worktree" => Worktree(client, rest),
            "turns" => Turns(client, rest),
            "agent-state" => AgentState(client),
            "attention" => Attention(client, rest),
            "window" => Window(client, rest),
            "remote" => Remote(client, rest),
            "remote-pin" => Remote(client, ["pin"]),
            "discord" => Discord(client, rest),
            "cluster" => Cluster(client, rest),
            "capture" => Capture(client, rest),
            "cost" => Cost(rest),
            "webview2" => WebView2(rest),
            "decide" => DecideVerbs.Run(rest),
            _ => Unknown(command),
        };
    }

    // ── verbs ────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>webview2 status|install</c> — runs here, not in the GUI: the case it exists for is a
    /// machine where the GUI's terminals cannot render. JSON on stdout, exit 0 when installed.
    /// </summary>
    private static int WebView2(string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is not ("status" or "install"))
        {
            Console.Error.WriteLine("Usage: webview2 status | install");
            return 2;
        }
        var status = Agent.Common.Platform.WebView2Runtime.Probe();
        if (verb == "install" && !status.Installed && OperatingSystem.IsWindows())
            status = Agent.Common.Platform.WebView2Runtime.InstallAsync(line => Console.Error.WriteLine(line))
                .GetAwaiter().GetResult();
        Console.WriteLine(new System.Text.Json.Nodes.JsonObject
        {
            ["ok"] = true,
            ["installed"] = status.Installed,
            ["version"] = status.Version,
            ["scope"] = status.Scope,
            ["packaged"] = OperatingSystem.IsWindows() && Agent.Common.Services.DesktopAppBreakaway.IsPackagedProcess(),
        }.ToJsonString());
        return status.Installed ? 0 : 1;
    }

    private static int Status(CliClient client)
    {
        var reply = client.Send("{\"command\":\"status\"}");
        if (reply is null) return 1;
        var root = CliClient.Parse(reply);
        Console.WriteLine("AgentZero Lite (Avalonia) is running.");
        Console.WriteLine($"  host    : {CliClient.Str(root, "host")}");
        Console.WriteLine($"  version : {CliClient.Str(root, "version")}");
        Console.WriteLine($"  os      : {CliClient.Str(root, "os")}");
        if (root.TryGetProperty("groups", out var groups)) Console.WriteLine($"  groups  : {groups}");
        if (root.TryGetProperty("terminals", out var terms)) Console.WriteLine($"  terminals: {terms}");
        return CliClient.Ok(root) ? 0 : 1;
    }

    /// <summary>The WPF host's output for the same reply: a rollup line, then one line per terminal.</summary>
    private static int AgentState(CliClient client)
    {
        var reply = client.Send("{\"command\":\"agent-state\"}");
        if (reply is null) return client.NoWait ? 0 : 1;
        var root = CliClient.Parse(reply);
        if (!CliClient.Ok(root))
        {
            Console.Error.WriteLine($"Error: {CliClient.Str(root, "error", "unknown")}");
            return 1;
        }
        int attention = root.TryGetProperty("attention", out var ap) ? ap.GetInt32() : 0;
        Console.WriteLine($"Agents needing attention: {attention}");
        if (root.TryGetProperty("tabs", out var tabs) && tabs.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var t in tabs.EnumerateArray())
            {
                var g = t.GetProperty("group").GetInt32();
                var tb = t.GetProperty("tab").GetInt32();
                var title = t.GetProperty("title").GetString() ?? "";
                var state = t.GetProperty("state").GetString() ?? "";
                var seen = t.TryGetProperty("seen", out var sp) && sp.GetBoolean();
                var flag = state == "blocked" || (state == "done" && !seen) ? " ←" : "";
                Console.WriteLine($"  [{g}:{tb}] {state,-8} {(seen ? " " : "*")} {title}{flag}");
            }
        }
        return 0;
    }

    private static int Simple(CliClient client, string request, string okLine)
    {
        var reply = client.Send(request);
        if (reply is null) return 1;
        var root = CliClient.Parse(reply);
        if (CliClient.Ok(root))
        {
            Console.WriteLine(okLine);
            return 0;
        }
        Console.Error.WriteLine($"Error: {CliClient.Str(root, "error", "unknown")}");
        return 1;
    }

    private static int OpenWin()
    {
        var self = Environment.ProcessPath;
        if (string.IsNullOrEmpty(self))
        {
            Console.Error.WriteLine("Error: cannot resolve the executable path.");
            return 1;
        }
        Process.Start(new ProcessStartInfo(self) { UseShellExecute = false });
        Console.WriteLine("Launched AgentZero Lite GUI.");
        return 0;
    }

    private static int Help(string[] args)
    {
        if (args.Length > 0 && !args[0].StartsWith("--"))
        {
            var guide = AgentSkillGuides.Get(args[0]);
            if (guide is not null)
            {
                Console.WriteLine(guide);
                return 0;
            }
            Console.Error.WriteLine($"Unknown help topic: {args[0]}");
            Console.WriteLine("Topics: " + string.Join(", ", AgentSkillGuides.Topics));
            return 1;
        }
        PrintUsage();
        return 0;
    }

    private static int PrintVersion()
    {
        Console.WriteLine($"AgentZero Lite (Avalonia) {AppVersionProvider.GetDisplayVersion()}");
        Console.WriteLine($"  exe : {Environment.ProcessPath}");
        Console.WriteLine($"  os  : {Environment.OSVersion} ({System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier})");
        return 0;
    }

    /// <summary><c>code open [path] | close | status</c> — the code view in the bottom panel.</summary>
    private static int Code(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli code open [path] | close | status");
            Console.WriteLine("  open [path]   Show the code view (bottom panel, CODE tab); open a file of the active workspace");
            Console.WriteLine("                (relative to the workspace, or absolute inside it)");
            Console.WriteLine("  view preview|plain   Markdown: rendered with mermaid diagrams (default), or its source");
            Console.WriteLine("  tab files|gitlog     The files, or the GIT LOG tab beside CODE (recent commits, read with git)");
            Console.WriteLine("  close         Close the code view");
            Console.WriteLine("  status        Root, open file, kind, visible/docked");
            return 0;
        }
        var payload = new System.Text.Json.Nodes.JsonObject
        {
            ["command"] = "code",
            ["verb"] = verb,
            ["path"] = args.Length > 1 ? string.Join(" ", args.Skip(1)) : "",
        };
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    private static int Worktree(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli worktree list | open <path|branch> | close <path|branch>");
            Console.WriteLine("  list               Workspaces with their git branch, which row each is nested under,");
            Console.WriteLine("                     and the repository's other worktrees detected under the host row;");
            Console.WriteLine("                     per tree: 'current' (the focused terminal works there) and 'terminals'");
            Console.WriteLine("                     (a tab whose agent moved to a worktree is listed under that worktree)");
            Console.WriteLine("  open <path|branch> Switch to a detected worktree (opens it as a workspace the first time)");
            Console.WriteLine("  close <path|branch> Close the workspace a worktree is open as (the folder stays)");
            return 0;
        }
        var payload = new System.Text.Json.Nodes.JsonObject
        {
            ["command"] = "worktree",
            ["verb"] = verb,
            ["arg"] = args.Length > 1 ? string.Join(" ", args.Skip(1)) : "",
        };
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    /// <summary><c>turns list|show|open|revert</c> — agent turns recorded as folder snapshots (ADE-4).</summary>
    private static int Turns(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli turns list [workspace] | show <id> | open [workspace] [--tab <uid>] [--tree <path>]");
            Console.WriteLine("                                | revert <id> [path ...] [--force]");
            Console.WriteLine("  list [workspace]   Turns that changed files (newest first): tab, tree, time, files, overlaps");
            Console.WriteLine("  show <id>          One turn with its changed files (start -> end, or -> now while running)");
            Console.WriteLine("  open [workspace]   Open the Turn history window (narrowed to a tab / tree if given)");
            Console.WriteLine("  revert <id> [path] Put the turn's files (or the named ones) back as they were before it;");
            Console.WriteLine("                     refuses, writing nothing, when a file changed after the turn — --force overwrites");
            Console.WriteLine("Snapshots live in a shadow git repository under the data root; the folder's own repository is never touched.");
            return 0;
        }
        var payload = new System.Text.Json.Nodes.JsonObject
        {
            ["command"] = "turns",
            ["verb"] = verb,
            ["args"] = new System.Text.Json.Nodes.JsonArray(args.Skip(1).Select(a => (System.Text.Json.Nodes.JsonNode)a).ToArray()),
        };
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    private static int Attention(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli attention status | test");
            Console.WriteLine("  status   The notification settings in effect (Settings -> Notifications)");
            Console.WriteLine("  test     Fire a sample \"needs you\" alert: corner popup + taskbar flash / Dock bounce");
            return 0;
        }
        var payload = new System.Text.Json.Nodes.JsonObject { ["command"] = "attention", ["verb"] = verb };
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    /// <summary>
    /// <c>window status | desktop &lt;name|number&gt; | list | press &lt;button&gt; | capture [file.png]</c> — the
    /// single-monitor test loop, run like a headless browser: the GUI on another Windows virtual desktop
    /// (it moves itself; only the owning process may), its buttons pressed in-process and its windows
    /// captured while hidden, so the person's screen, keyboard and mouse never change hands.
    /// </summary>
    private static int Window(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli window <verb> [--title <part of a window title>]");
            Console.WriteLine("  status            The main window's virtual desktop, whether it is on screen, and the desktops");
            Console.WriteLine("  desktop <name>    Move the GUI to that virtual desktop (Task View name or 1-based number); every");
            Console.WriteLine("                    window it opens later goes there too, and none is activated while it is hidden");
            Console.WriteLine("  list              Open windows (dialogs too) and the buttons in each");
            Console.WriteLine("  press <button>    Press a button by its text, in-process - no input, no focus change");
            Console.WriteLine("                    (newest window first, or the one --title names)");
            Console.WriteLine("  capture [file]    PNG of the main window (or --title's), also while hidden (default: %TEMP%)");
            Console.WriteLine("Launch straight onto a desktop: AgentZeroLite.exe --desktop <name>  (or AGENTZERO_DESKTOP=<name>)");
            return 0;
        }
        var rest = args.Skip(1).ToList();
        var title = "";
        var at = rest.FindIndex(a => a.Equals("--title", StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && at + 1 < rest.Count)
        {
            title = rest[at + 1];
            rest.RemoveRange(at, 2);
        }
        var arg = string.Join(' ', rest);
        // The GUI resolves paths against its own folder; a relative file means this shell's.
        if (verb == "capture" && arg.Trim().Trim('"').Length > 0) arg = Path.GetFullPath(arg.Trim().Trim('"'));
        var payload = new System.Text.Json.Nodes.JsonObject { ["command"] = "window", ["verb"] = verb, ["arg"] = arg, ["title"] = title };
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    private static int Remote(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli remote status | start | stop | pin | open");
            Console.WriteLine("  status   Whether the Remote server runs, its addresses and how many browsers are paired");
            Console.WriteLine("  start    Start it on the saved settings (Remote page -> Settings)");
            Console.WriteLine("  stop     Stop it and drop every browser connection");
            Console.WriteLine("  pin      Issue a one-time pairing code (starts the server first if it is off)");
            Console.WriteLine("  open     Show the Remote page in the GUI");
            Console.WriteLine("Download builds only — the Microsoft Store and Mac App Store builds leave Remote out.");
            return 0;
        }
        var payload = new System.Text.Json.Nodes.JsonObject { ["command"] = "remote", ["verb"] = verb };
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    /// <summary><c>discord status|start|stop|open</c> — the Discord page (the terminals from a Discord channel).</summary>
    private static int Discord(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli discord status | start | stop | open | lobby | screen <uid> | send <uid> <text> | key <uid> <key>");
            Console.WriteLine("  status        Whether the bot is connected, what is missing, how many threads are bound, the invite link");
            Console.WriteLine("  start         Connect on the saved settings (Discord page)");
            Console.WriteLine("  stop          Disconnect from Discord (the settings stay as saved)");
            Console.WriteLine("  open          Show the Discord page in the GUI");
            Console.WriteLine("  lobby         The card /az ws posts (text, lists, buttons) - with a cluster server's clients in it");
            Console.WriteLine("  screen <uid>  The snapshot a tab's thread gets; a client's tab is <node>~<uid> (from lobby)");
            Console.WriteLine("  send <uid> <text>   Type a line and Enter, as a message in the tab's thread does");
            Console.WriteLine("  key <uid> <key>     Press a key (Escape, Interrupt, Enter, UpArrow, DownArrow, Tab, BackTab)");
            Console.WriteLine("The token, server, lobby channel and owner are set on the Discord page (the token is never a CLI argument).");
            return 0;
        }
        var payload = new System.Text.Json.Nodes.JsonObject { ["command"] = "discord", ["verb"] = verb, ["arg"] = string.Join(' ', args.Skip(1)) };
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    /// <summary><c>cluster …</c> — AgentZero Cluster: server / client on the internal network.</summary>
    private static int Cluster(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli cluster <verb> ...");
            Console.WriteLine("  status                         Mode, state (serving / joining / connected / reconnecting / paused), addresses");
            Console.WriteLine("  start [server|client]          Start the saved mode (or switch to that mode first)");
            Console.WriteLine("  join [host[:port]]             Become a client of that server (the key is set on the Cluster page)");
            Console.WriteLine("  stop                           Stop serving / stop joining (a stopped client is not woken)");
            Console.WriteLine("  discover                       Servers that answer on this network (UDP broadcast)");
            Console.WriteLine("  nodes                          Server: its clients - connected, and known ones that can be woken");
            Console.WriteLine("  tabs <node>                    Server: a client's workspaces and tabs (uid, state)");
            Console.WriteLine("  screen <node> <uid>            Server: what that terminal shows");
            Console.WriteLine("  send <node> <uid> <text...>    Server: type into that terminal, then Enter");
            Console.WriteLine("  key <node> <uid> <key>         Server: press Enter|Escape|Interrupt|Tab|BackTab|UpArrow|DownArrow|...");
            Console.WriteLine("  choose <node> <uid> <n>        Server: answer an approval menu with option n (0-based)");
            Console.WriteLine("  ping <node>                    Server: round trip");
            Console.WriteLine("  wake <node|*>                  Server: wake a client whose retries paused (signed UDP call)");
            Console.WriteLine("  release <node>                 Server: let a client go (it leaves, it does not retry)");
            Console.WriteLine("  defs <node>                    Server: what a new tab on that client can run (id, name)");
            Console.WriteLine("  new <node> <workspace> <def>   Server: open a terminal there and start it (def = id or name: CMD, PW7, Claude…)");
            Console.WriteLine("  close <node> <uid>             Server: close that terminal (it ends there)");
            Console.WriteLine("  rename <node> <uid> <name...>  Server: rename that terminal there (the client must be from 2026-12-20 or later)");
            Console.WriteLine("  open                           Show the Cluster page");
            Console.WriteLine("<node> is a node id or name. Internal networks only; the cluster key is never a CLI argument.");
            return 0;
        }
        string At(int i) => args.Length > i ? args[i] : "";
        var payload = new System.Text.Json.Nodes.JsonObject { ["command"] = "cluster", ["verb"] = verb };
        switch (verb)
        {
            case "start": payload["arg"] = At(1).ToLowerInvariant(); break;
            case "join": payload["arg"] = At(1); break;
            case "tabs" or "ping" or "release" or "wake" or "defs": payload["node"] = At(1); break;
            case "close": payload["node"] = At(1); payload["uid"] = At(2); break;
            case "new": payload["node"] = At(1); payload["uid"] = At(2); payload["arg"] = string.Join(' ', args.Skip(3)); break;
            case "screen": payload["node"] = At(1); payload["uid"] = At(2); break;
            case "send": payload["node"] = At(1); payload["uid"] = At(2); payload["arg"] = string.Join(' ', args.Skip(3)); break;
            case "rename": payload["node"] = At(1); payload["uid"] = At(2); payload["arg"] = string.Join(' ', args.Skip(3)); break;
            case "key" or "choose": payload["node"] = At(1); payload["uid"] = At(2); payload["arg"] = At(3); break;
        }
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    /// <summary><c>capture …</c> — drive the Chat capture page (Windows download builds).</summary>
    private static int Capture(CliClient client, string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is "help" or "--help" or "-h")
        {
            Console.WriteLine("Usage: AgentZeroLite -cli capture status | windows [--all] | select <hwnd> | start [--up|--down] [--from yyyy-mm-dd] [--to yyyy-mm-dd] | stop | text | open");
            Console.WriteLine("  windows  The open Teams, Slack and KakaoTalk windows (--all: every titled window)");
            Console.WriteLine("  select   Pick the window to capture by HWND (decimal or 0x...)");
            Console.WriteLine("  start    Capture it: scrolls and copies in that window, so leave the mouse and keyboard alone");
            Console.WriteLine("           --up: chat order (newest at the bottom), --down: document order; --from/--to: date range");
            Console.WriteLine("  stop     Stop a running capture (what was read so far is kept)");
            Console.WriteLine("  text     The captured text and the file it was saved to");
            Console.WriteLine("  open     Show the Chat capture page");
            Console.WriteLine("Windows download builds only — the Microsoft Store build leaves it out.");
            return 0;
        }
        string Opt(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : "";
        }
        var payload = new System.Text.Json.Nodes.JsonObject
        {
            ["command"] = "capture",
            ["verb"] = verb,
            ["arg"] = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : "",
            ["up"] = args.Contains("--up"),
            ["down"] = args.Contains("--down"),
            ["all"] = args.Contains("--all"),
            ["from"] = Opt("--from"),
            ["to"] = Opt("--to"),
        };
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    /// <summary>
    /// Month-to-date agent spend, by model and project, priced with Settings → Budget. Reads the
    /// shared database in this process, like the WPF host's <c>cost</c> — no GUI needed.
    /// </summary>
    private static int Cost(string[] args)
    {
        if (args.Any(a => a is "help" or "--help" or "-h"))
        {
            Console.WriteLine("Usage: AgentZeroLite -cli cost [--all] [--json]");
            Console.WriteLine("  Estimated spend of the agents in your terminals this month (and all time), by model and");
            Console.WriteLine("  project folder, against the monthly cap. Prices: Settings -> Budget (budget-settings.json).");
            return 0;
        }
        try
        {
            try { Agent.Common.Data.AppDbContext.InitializeDatabase(); } catch { /* the GUI may hold it; reading still works */ }
            var settings = Agent.Common.Telemetry.BudgetSettingsStore.Load();
            var r = Agent.Common.Telemetry.CostReport.Load(settings, DateTime.UtcNow);
            if (args.Contains("--json"))
            {
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true,
                    since = r.SinceUtc,
                    month = new { spentUsd = r.Month.SpentUsd, capUsd = r.Month.CapUsd, hasCap = r.Month.HasCap, overBudget = r.Month.OverBudget, nearingCap = r.Month.NearingCap(), turns = r.MonthTurns },
                    byModel = r.MonthByModel.Select(l => new { model = l.Key, usd = l.Usd, turns = l.Turns, tokens = l.Tokens }),
                    byProject = r.MonthByProject.Select(l => new { project = l.Key, usd = l.Usd, turns = l.Turns, tokens = l.Tokens }),
                    allTime = new { usd = r.AllTimeUsd, turns = r.AllTimeTurns },
                    unpriced = r.UnpricedModels,
                }));
                return 0;
            }
            if (r.AllTimeTurns == 0)
            {
                Console.WriteLine("No token usage recorded yet.");
                return 0;
            }
            var m = r.Month;
            Console.WriteLine(m.HasCap
                ? $"This month: ${m.SpentUsd:F2} of ${m.CapUsd:F2} ({m.FractionUsed * 100:F0}%){(m.OverBudget ? "  OVER BUDGET" : m.NearingCap() ? "  nearing cap" : "")}  ({r.MonthTurns:N0} turns)"
                : $"This month: ${m.SpentUsd:F2}  (no cap)  ({r.MonthTurns:N0} turns)");
            Console.WriteLine("By model:");
            foreach (var l in r.MonthByModel) Console.WriteLine($"  {l.Key,-32} ${l.Usd,10:F2}   ({l.Turns:N0} turns)");
            var top = args.Contains("--all") ? int.MaxValue : 12;
            Console.WriteLine("By project:");
            foreach (var l in r.MonthByProject.Take(top)) Console.WriteLine($"  {l.Key,-32} ${l.Usd,10:F2}   ({l.Turns:N0} turns)");
            if (r.MonthByProject.Count > top)
                Console.WriteLine($"  … {r.MonthByProject.Count - top} more (${r.MonthByProject.Skip(top).Sum(l => l.Usd):F2}) — --all lists them");
            Console.WriteLine($"All time: ${r.AllTimeUsd:F2}  ({r.AllTimeTurns:N0} turns)");
            if (r.UnpricedModels.Count > 0)
                Console.WriteLine($"No price for: {string.Join(", ", r.UnpricedModels)} (counted as $0 — add one in Settings -> Budget)");
            Console.WriteLine("(estimate — prices are editable defaults, not a live feed)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Unknown or not-yet-ported command: {command}");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine($"AgentZero Lite CLI (Avalonia host) {AppVersionProvider.GetDisplayVersion()}");
        Console.WriteLine();
        Console.WriteLine("Usage: AgentZeroLite -cli <command> [--no-wait] [--timeout N]");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  status                 Show app state");
        Console.WriteLine("  version                Print the version of this exe");
        Console.WriteLine("  open-win / close-win   Launch / close the GUI");
        Console.WriteLine("  help [agentzero]       This text, or the agent-facing guide");
        Console.WriteLine("  selftest pty|ipc|secrets   CI self-checks (no GUI needed)");
        Console.WriteLine("  terminal-list          List workspaces and terminal tabs");
        Console.WriteLine("  terminal-send <g> <t> <text...>   Type text + Enter into a terminal");
        Console.WriteLine("  terminal-key <g> <t> <key>        Send a key (cr, esc, tab, ctrlc, up, ...)");
        Console.WriteLine("  terminal-read <g> <t> [--last N]  Read the screen text (or the last N chars)");
        Console.WriteLine("  terminal-wait <g> <t> [--until working|blocked|idle|done] [--agent <name>] [--timeout-ms N] [--idle-ms N]");
        Console.WriteLine("  terminal-alias list | set <g> <t> <name> | rm <name>   Name a terminal; then use --alias <name> as the target");
        Console.WriteLine("  terminal-rename <g> <t> <name>    Rename a tab — its title is the peer name AgentBot and --from use");
        Console.WriteLine("  terminal-move <g> <t> <position>  Move a tab along its pane's tab strip (0 = first) — the drag, scripted");
        Console.WriteLine("  workspace-list                    Workspaces, their tabs (uid, started, agent state) and the CLI definitions");
        Console.WriteLine("  terminal-new <ws> <definition> [--resume new|ask|<id>]   Open a tab in a workspace and start it");
        Console.WriteLine("  terminal-start <g> <t> [--resume new|ask|last|<id>]      Start a tab that has not started (no dialog unless ask)");
        Console.WriteLine("  terminal-sessions <g> <t>         The conversations that tab's agent can resume (* = the tab's last)");
        Console.WriteLine("  (every <g> <t> target also takes --alias <name> or --uid <id>)");
        Console.WriteLine("  web open|search|read|tabs ...        Web surface (headless in this host); 'web help' for options");
        Console.WriteLine("  mcp list|import|refresh|allow|deny|call ...   MCP servers for AI mode; 'mcp help' for options");
        Console.WriteLine("  plugin list|open|call|capture ...    The Plugins page (WebDev plugins); 'plugin help' for options");
        Console.WriteLine("  agent-state                          Detected agent state per terminal + attention rollup");
        Console.WriteLine("  attention status | test              \"An agent needs you\" notifications (popup + taskbar / Dock)");
        Console.WriteLine("  window status | desktop <name> | list | press <button> | capture [file]   Test on another virtual desktop");
        Console.WriteLine("  remote status|start|stop|pin|open    Remote: the terminals from a browser (download builds only)");
        Console.WriteLine("  discord status|start|stop|open       Discord: the terminals from a Discord channel (not in the Mac App Store build)");
        Console.WriteLine("  cluster status|start|join|stop|discover|nodes|tabs|screen|send|key|new|close|wake|release|open   AgentZero Cluster on the LAN; 'cluster help'");
        Console.WriteLine("  cost [--all] [--json]                Agent spend this month by model / project vs the cap (no GUI needed)");
        Console.WriteLine("  webview2 status | install            The WebView2 runtime terminals need on Windows (no GUI needed)");
        Console.WriteLine("  decide status|import-key|set|test|ask|bench|download   Decision AI (Jev / on-device) — no GUI needed");
        Console.WriteLine("  code open [path] | close | status    The code view (bottom panel): the active workspace's files");
        Console.WriteLine("  worktree list | open | close <path|branch>   Git worktrees detected under each workspace (sidebar nesting)");
        Console.WriteLine("  turns list | show <id> | open | revert <id>  Agent turns as folder snapshots: diff and put files back");
        Console.WriteLine("  layout [status|split-right|split-down|close-tab|close-pane|add|next-tab|prev-tab|move-tab|focus-<dir>]");
        Console.WriteLine("  layout smart [plan] [main tab] | gather   Recommended split for the tab count (list without a plan) / all tabs into one pane");
        Console.WriteLine("  bot-chat <message> [--from <name>]   Deliver a message to AgentBot (DONE(...) is the peer envelope)");
        Console.WriteLine("  bot-ask <text...>                    Ask AgentBot in AI mode (starts an agent-loop turn)");
        Console.WriteLine();
        Console.WriteLine("The GUI answers over a named pipe (AgentZeroLite.cli); it must be running.");
    }
}
