using System.Security.Cryptography;
using System.Text;
using Agent.Common.Services;

namespace Agent.Common.Chat;

/// <summary>
/// What the gateway posts, as text: a terminal's screen and the lobby's list. A chat client has no
/// terminal emulator, so a screen goes out already rendered — the emulator's picture, tidied
/// (<see cref="TerminalScreenText.Tidy"/>) — never the raw stream, whose redraws would arrive as
/// every frame at once. Discord's limit is 2000 characters a message; a screen that does not fit
/// shows its bottom in the message and travels whole as a file (Hermes' rule for long replies).
/// </summary>
public static class ChatScreen
{
    /// <summary>The longest message the gateway writes — under Discord's 2000, with room for a mention.</summary>
    public const int MessageLimit = 1900;

    /// <summary>Most choices one list may hold (Discord's select menu).</summary>
    public const int SelectLimit = 25;

    /// <summary>Lists under one lobby card — Discord allows five rows, one is the buttons'.</summary>
    public const int SelectsPerCard = 4;

    public static string StateMark(string state) => state switch
    {
        "blocked" => "⚠",
        "working" => "⏳",
        "done" => "✅",
        "idle" => "💤",
        "not-started" => "○",
        _ => "▶",
    };

    /// <summary>A snapshot of <paramref name="tab"/>'s screen: a header line and the last <paramref name="lines"/> lines.</summary>
    public static ChatOutMessage Snapshot(ChatTab tab, string? screen, int lines, string? lead = null)
    {
        var header = $"{lead}{(lead is null ? "" : " · ")}{StateMark(tab.State)} **{Escape(tab.Workspace)}/{Escape(tab.Title)}** · {tab.Definition} · {tab.State}";
        if (!tab.Started)
            return new ChatOutMessage(header + "\n○ Not started yet.") { Buttons = [new(Ids.Screen(tab.Uid), "🔄 Screen")] };
        var buttons = Controls(tab.Uid, screen);

        var all = Lines(screen);
        if (all.Count == 0)
            return new ChatOutMessage(header + "\n(the screen is empty)") { Buttons = buttons };

        var shown = all.Skip(Math.Max(0, all.Count - lines)).ToList();
        var budget = MessageLimit - header.Length - 10;
        var body = Fence(shown);
        ChatFile? file = null;
        if (body.Length > budget)
        {
            // Keep the bottom — where a prompt, a question or the last result is — and send the rest as a file.
            while (shown.Count > 1 && Fence(shown).Length > budget) shown.RemoveAt(0);
            body = Fence(shown);
            if (body.Length > budget) body = Fence([shown[^1][..Math.Min(shown[^1].Length, budget - 20)]]);
            file = new ChatFile("screen.txt", string.Join('\n', all));
        }
        return new ChatOutMessage(header + "\n" + body) { Buttons = buttons, File = file };
    }

    /// <summary>
    /// The lobby card: every workspace with its tabs, and the lists to pick a terminal from (blocked
    /// and finished ones first, since that is why someone opens the lobby).
    /// </summary>
    public static ChatOutMessage Lobby(IReadOnlyList<ChatWorkspace> workspaces, Func<string, bool> hasThread)
    {
        var sb = new StringBuilder("**AgentZero terminals**\n");
        var tabs = new List<ChatTab>();
        foreach (var ws in workspaces)
        {
            if (ws.Tabs.Count == 0) continue;
            sb.Append($"\n**{Escape(ws.Name)}**\n");
            foreach (var t in ws.Tabs)
            {
                sb.Append($"{StateMark(t.State)} {Escape(t.Title)} · {t.Definition} · {t.State}{(hasThread(t.Uid) ? " 🧵" : "")}\n");
                tabs.Add(t);
            }
        }
        if (tabs.Count == 0) sb.Append("\nNo terminals are open.");
        var text = sb.ToString();
        if (text.Length > MessageLimit) text = text[..(MessageLimit - 2)] + "\n…";

        var ordered = tabs.OrderBy(t => Urgency(t.State)).ToList();
        var selects = new List<ChatSelect>();
        for (var i = 0; i < ordered.Count && selects.Count < SelectsPerCard; i += SelectLimit)
        {
            var page = ordered.Skip(i).Take(SelectLimit).ToList();
            selects.Add(new ChatSelect(Ids.Pick + ":" + selects.Count,
                selects.Count == 0 ? "Open a terminal in a thread…" : "More terminals…",
                page.Select(t => new ChatSelectOption(t.Uid, Clip($"{t.Workspace}/{t.Title}", 100),
                    Clip($"{StateMark(t.State)} {t.Definition} · {t.State}", 100))).ToList()));
        }
        return new ChatOutMessage(text)
        {
            Selects = selects,
            Buttons = [new ChatButton(Ids.Lobby, "🔄 Refresh")],
        };
    }

    /// <summary>The keys a snapshot offers, in button order: name (the id's), label, key.</summary>
    public static readonly IReadOnlyList<(string Name, string Label, TerminalControl Key)> Keys =
    [
        ("esc", "Esc", TerminalControl.Escape),
        ("ctrlc", "Ctrl+C", TerminalControl.Interrupt),
        ("enter", "Enter", TerminalControl.Enter),
        ("up", "↑", TerminalControl.UpArrow),
        ("down", "↓", TerminalControl.DownArrow),
        ("tab", "Tab", TerminalControl.Tab),
        ("shifttab", "⇧Tab", TerminalControl.BackTab),
    ];

    /// <summary>
    /// The buttons under a running terminal's snapshot: the approval menu's options when the screen shows one
    /// (row 0), then the keys and a refresh. An option's id carries a stamp of the prompt, so a press that
    /// arrives after the prompt has gone does nothing (Hermes: a late click must not report "approved").
    /// </summary>
    public static List<ChatButton> Controls(string uid, string? screen)
    {
        var buttons = new List<ChatButton>();
        var row = 0;
        if (Approval(screen) is { } approval)
        {
            for (var i = 0; i < approval.Options.Count && i < 5; i++)
            {
                var option = approval.Options[i];
                var no = option.Text.TrimStart().StartsWith("No", StringComparison.OrdinalIgnoreCase);
                buttons.Add(new ChatButton(Ids.Approve(uid, i, approval.Stamp), Clip($"{option.Number}. {option.Text}", 80),
                    no ? ChatButtonStyle.Danger : i == 0 ? ChatButtonStyle.Success : ChatButtonStyle.Primary, row));
            }
            row++;
        }
        for (var i = 0; i < Keys.Count; i++)
            buttons.Add(new ChatButton(Ids.Key(Keys[i].Name, uid), Keys[i].Label, Row: row + i / 5));
        buttons.Add(new ChatButton(Ids.Screen(uid), "🔄 Screen", Row: row + (Keys.Count - 1) / 5));
        return buttons;
    }

    /// <summary>The approval menu on <paramref name="screen"/> and its stamp, or null when there is none.</summary>
    public static (IReadOnlyList<ApprovalParser.ApprovalOption> Options, string Stamp)? Approval(string? screen)
    {
        if (string.IsNullOrEmpty(screen) || !ApprovalParser.ContainsApprovalPattern(screen)) return null;
        var prompt = ApprovalParser.ParseApprovalPrompt(screen);
        if (prompt is null || prompt.Options.Count == 0) return null;
        return (prompt.Options, Stamp(ApprovalParser.GetApprovalFingerprint(screen) ?? prompt.Command));
    }

    /// <summary>Eight hex digits naming one prompt — short enough for a button id (Discord: 100 characters).</summary>
    public static string Stamp(string text)
        => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();

    /// <summary>The action ids the gateway puts on buttons and lists.</summary>
    public static class Ids
    {
        public const string Lobby = "az:lobby";
        public const string Pick = "az:pick";
        public const string OpenPrefix = "az:open:";
        public const string ScreenPrefix = "az:screen:";
        public const string KeyPrefix = "az:key:";
        public const string ApprovePrefix = "az:ap:";
        public static string Open(string uid) => OpenPrefix + uid;
        public static string Screen(string uid) => ScreenPrefix + uid;

        /// <summary><c>az:key:&lt;name&gt;:&lt;uid&gt;</c>.</summary>
        public static string Key(string name, string uid) => $"{KeyPrefix}{name}:{uid}";

        /// <summary><c>az:ap:&lt;option index&gt;:&lt;prompt stamp&gt;:&lt;uid&gt;</c>.</summary>
        public static string Approve(string uid, int index, string stamp) => $"{ApprovePrefix}{index}:{stamp}:{uid}";
    }

    private static int Urgency(string state) => state switch
    {
        "blocked" => 0,
        "done" => 1,
        "working" => 2,
        "idle" => 3,
        "not-started" => 5,
        _ => 4,
    };

    private static List<string> Lines(string? screen)
    {
        var lines = TerminalScreenText.Tidy(screen).Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        return lines;
    }

    /// <summary>A code block; a fence inside the screen is broken with zero-width spaces so it cannot close ours.</summary>
    private static string Fence(IEnumerable<string> lines)
        => "```\n" + string.Join('\n', lines).Replace("```", "`​`​`") + "\n```";

    /// <summary>Markdown in a title (an underscore, a star) would format the header instead of showing.</summary>
    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '*' or '_' or '`' or '~' or '|' or '>' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
