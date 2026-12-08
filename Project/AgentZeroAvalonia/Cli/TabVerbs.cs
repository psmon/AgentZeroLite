using System.Text.Json;
using Agent.Common.Platform;

namespace AgentZeroAvalonia.Cli;

/// <summary>
/// Tabs from outside the window: <c>workspace-list</c>, <c>terminal-new</c>, <c>terminal-start</c>,
/// <c>terminal-sessions</c>. What a chat gateway needs to open, wake and resume terminals, scriptable
/// first so it is tested without one. Nothing here shows a dialog unless <c>--resume ask</c> says so.
/// </summary>
internal static class TabVerbs
{
    public static int WorkspaceList(CliClient client)
    {
        var reply = client.Send("{\"command\":\"workspace-list\"}");
        if (reply is null) return client.NoWait ? 0 : 1;
        var root = CliClient.Parse(reply);
        if (!CliClient.Ok(root)) return Fail(root);

        if (root.TryGetProperty("workspaces", out var wss))
            foreach (var ws in wss.EnumerateArray())
            {
                Console.WriteLine($"[{ws.GetProperty("group_index").GetInt32()}] {ws.GetProperty("name").GetString()}"
                                  + $"  {ws.GetProperty("directory").GetString()}"
                                  + (ws.GetProperty("active").GetBoolean() ? "  (on screen)" : ""));
                foreach (var tab in ws.GetProperty("tabs").EnumerateArray())
                    Console.WriteLine($"    {tab.GetProperty("tab_index").GetInt32()} {(tab.GetProperty("started").GetBoolean() ? "▶" : "○")}"
                                      + $" {tab.GetProperty("title").GetString(),-16} {tab.GetProperty("definition").GetString(),-10}"
                                      + $" {tab.GetProperty("state").GetString(),-12} uid={tab.GetProperty("uid").GetString()}");
            }
        if (root.TryGetProperty("definitions", out var defs))
        {
            Console.WriteLine();
            Console.WriteLine("Definitions: " + string.Join(", ",
                defs.EnumerateArray().Select(d => $"{d.GetProperty("id").GetInt32()}={d.GetProperty("name").GetString()}")));
        }
        Console.WriteLine();
        Console.WriteLine("--- JSON ---");
        Console.WriteLine(reply);
        return 0;
    }

    public static int TerminalNew(CliClient client, string[] args)
    {
        var (positional, resume) = SplitResume(args);
        if (positional.Count < 2)
        {
            Console.Error.WriteLine("Usage: terminal-new <workspace name|index> <definition id|name> [--resume new|ask|<session-id>]");
            Console.Error.WriteLine("  Opens a tab in that workspace and starts it. Default --resume new: no question on screen.");
            return 1;
        }
        var request = "{\"command\":\"terminal-new\""
                      + $",\"workspace\":\"{CliIpcProtocol.Escape(positional[0])}\""
                      + $",\"definition\":\"{CliIpcProtocol.Escape(string.Join(' ', positional.Skip(1)))}\""
                      + $",\"resume\":\"{CliIpcProtocol.Escape(resume)}\"}}";
        return Print(client, request);
    }

    public static int TerminalStart(CliClient client, string[] args)
    {
        var (positional, resume) = SplitResume(args);
        const string usage = "terminal-start <target> [--resume new|ask|last|<session-id>]";
        if (!TerminalVerbs.TryParseTarget(positional.ToArray(), usage, out var target, out _)) return 1;
        return Print(client, "{\"command\":\"terminal-start\"" + target + $",\"resume\":\"{CliIpcProtocol.Escape(resume)}\"}}");
    }

    public static int TerminalSessions(CliClient client, string[] args)
    {
        if (!TerminalVerbs.TryParseTarget(args, "terminal-sessions <target>", out var target, out _)) return 1;
        var reply = client.Send("{\"command\":\"terminal-sessions\"" + target + "}");
        if (reply is null) return client.NoWait ? 0 : 1;
        var root = CliClient.Parse(reply);
        if (!CliClient.Ok(root)) return Fail(root);
        if (root.TryGetProperty("sessions", out var sessions))
            foreach (var s in sessions.EnumerateArray())
            {
                var mark = s.TryGetProperty("tab_last", out var tl) && tl.GetBoolean() ? "*" : " ";
                var open = s.TryGetProperty("open_in", out var oi) && oi.ValueKind == JsonValueKind.String ? $"  OPEN IN {oi.GetString()}" : "";
                var tree = s.TryGetProperty("tree", out var tr) && tr.ValueKind == JsonValueKind.String ? $"  ⎇ {tr.GetString()}" : "";
                Console.WriteLine($"{mark} {s.GetProperty("id").GetString()}  {s.GetProperty("last_activity_utc").GetString()}  {s.GetProperty("headline").GetString()}{tree}{open}");
            }
        Console.WriteLine();
        Console.WriteLine("--- JSON ---");
        Console.WriteLine(reply);
        return 0;
    }

    /// <summary>Lifts <c>--resume &lt;value&gt;</c> out of the arguments; the rest keep their order.</summary>
    private static (List<string> Positional, string Resume) SplitResume(string[] args)
    {
        var positional = new List<string>();
        var resume = "";
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--resume", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                resume = args[++i];
            else
                positional.Add(args[i]);
        }
        return (positional, resume);
    }

    private static int Print(CliClient client, string request)
    {
        var reply = client.Send(request);
        if (reply is null) return client.NoWait ? 0 : 1;
        var root = CliClient.Parse(reply);
        if (!CliClient.Ok(root)) return Fail(root);
        Console.WriteLine(reply);
        return 0;
    }

    private static int Fail(JsonElement root)
    {
        Console.Error.WriteLine($"Error: {CliClient.Str(root, "error", "unknown")}");
        return 1;
    }
}
