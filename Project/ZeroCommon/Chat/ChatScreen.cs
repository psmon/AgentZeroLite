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
        {
            var wake = new List<ChatButton> { new(Ids.Start("new", tab.Uid), "▶ Start new", ChatButtonStyle.Success) };
            if (tab.Resumable)
            {
                wake.Add(new ChatButton(Ids.Start("last", tab.Uid), "⟲ Last session", ChatButtonStyle.Primary));
                wake.Add(new ChatButton(Ids.ResumeList(tab.Uid), "Resume…", ChatButtonStyle.Primary));
            }
            wake.Add(new ChatButton(Ids.Screen(tab.Uid), "🔄 Screen"));
            return new ChatOutMessage(header + "\n○ Not started yet." + (tab.Resumable ? " Start a new conversation or reopen one." : ""))
            { Buttons = wake };
        }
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
    /// The lobby card: the running terminals first, across workspaces (and cluster clients), the ones that want
    /// their person on top (blocked, then finished); then the tabs that have not started, one line per workspace —
    /// a running terminal is why someone opens the lobby (operator, 2026-12-20: grouping by workspace mixed the
    /// running ones in among the stopped ones). The lists to pick from follow the same order.
    /// </summary>
    public static ChatOutMessage Lobby(IReadOnlyList<ChatWorkspace> workspaces, Func<string, bool> hasThread)
    {
        var sb = new StringBuilder("**AgentZero terminals**\n");
        var all = workspaces.SelectMany(w => w.Tabs.Select(t => (Ws: w, Tab: t))).ToList();
        // OrderBy is stable: within one state the window's order stays, this PC before the cluster's clients.
        var active = all.Where(x => x.Tab.Started).OrderBy(x => Urgency(x.Tab.State)).ToList();
        var stopped = all.Where(x => !x.Tab.Started).ToList();

        if (all.Count == 0) sb.Append("\nNo terminals are open.");
        if (active.Count > 0)
        {
            sb.Append($"\n**▶ Active ({active.Count})**\n");
            foreach (var (ws, t) in active)
                sb.Append($"{StateMark(t.State)} {Escape(Place(ws))}/{Escape(t.Title)} · {t.Definition} · {t.State}{(hasThread(t.Uid) ? " 🧵" : "")}\n");
        }
        if (stopped.Count > 0)
        {
            sb.Append($"\n**○ Not started ({stopped.Count})**\n");
            foreach (var group in stopped.GroupBy(x => x.Ws.Name))
                sb.Append($"{Escape(Place(group.First().Ws))}: {string.Join(", ", group.Select(x => Escape(x.Tab.Title)))}\n");
        }
        var text = sb.ToString();
        if (text.Length > MessageLimit) text = text[..(MessageLimit - 2)] + "\n…";

        var ordered = active.Concat(stopped).ToList();
        var selects = new List<ChatSelect>();
        for (var i = 0; i < ordered.Count && selects.Count < SelectsPerCard; i += SelectLimit)
        {
            var page = ordered.Skip(i).Take(SelectLimit).ToList();
            selects.Add(new ChatSelect(Ids.Pick + ":" + selects.Count,
                selects.Count == 0 ? "Open a terminal in a thread…" : "More terminals…",
                page.Select(x => new ChatSelectOption(x.Tab.Uid, Clip($"{Place(x.Ws)}/{x.Tab.Title}", 100),
                    Clip($"{StateMark(x.Tab.State)} {x.Tab.Definition} · {x.Tab.State}", 100))).ToList()));
        }
        return new ChatOutMessage(text)
        {
            Selects = selects,
            Buttons = [new ChatButton(Ids.New, "➕ New terminal", ChatButtonStyle.Success), new ChatButton(Ids.Lobby, "🔄 Refresh")],
        };
    }

    // ── the agent's answer as a chat message ──

    /// <summary>Messages one answer may take before the rest goes as a file (Hermes: eight; a terminal thread wants fewer).</summary>
    public const int ReplyMessages = 3;

    /// <summary>
    /// The agent's answer as ordinary messages — its own markdown, split at line ends within the limit, a code fence
    /// closed and reopened across a split. Longer than <see cref="ReplyMessages"/> messages: the first part and the
    /// whole as <c>reply.md</c>. The last message carries 📺 (a fresh snapshot, posted, not edited over the answer).
    /// </summary>
    public static IReadOnlyList<ChatOutMessage> Reply(ChatTab tab, string text)
    {
        var header = $"💬 **{Escape(tab.Workspace)}/{Escape(tab.Title)}**\n";
        var chunks = Split(text.Trim(), MessageLimit - header.Length - 10);
        var buttons = new List<ChatButton> { new(Ids.Show(tab.Uid), "📺 Screen") };
        if (chunks.Count > ReplyMessages)
            return [new ChatOutMessage(header + chunks[0] + "\n…") { File = new ChatFile("reply.md", text), Buttons = buttons }];
        return chunks.Select((c, i) => new ChatOutMessage((i == 0 ? header : "") + c)
        {
            Buttons = i == chunks.Count - 1 ? buttons : [],
        }).ToList();
    }

    /// <summary>Cut at line ends; a line longer than the limit is cut where it must. Fences stay balanced per piece.</summary>
    internal static List<string> Split(string text, int limit)
    {
        var pieces = new List<string>();
        var current = new StringBuilder();
        var inFence = false;
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var line = raw;
            while (line.Length > limit - 8)
            {
                Flush();
                pieces.Add(line[..(limit - 8)]);
                line = line[(limit - 8)..];
            }
            if (current.Length + line.Length + 1 > limit - 8) Flush();
            current.Append(line).Append('\n');
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) inFence = !inFence;
        }
        Flush();
        return pieces.Count == 0 ? [""] : pieces;

        void Flush()
        {
            if (current.Length == 0) return;
            var piece = current.ToString().TrimEnd('\n');
            if (inFence) piece += "\n```"; // close here, reopen in the next piece
            pieces.Add(piece);
            current.Clear();
            if (inFence) current.Append("```\n");
        }
    }

    // ── D3 pickers: workspace → definition → session ──

    /// <summary>
    /// Where a tab is, as the lobby says it: the workspace, and for a cluster client's tab the node in front
    /// (<c>🔗 rtx-note ▸ infra</c>).
    /// </summary>
    public static string Place(ChatWorkspace ws) => ws.Node is null ? ws.Name : "🔗 " + ws.Name;

    /// <summary>Lists a picker message may carry (Discord: five rows; the picker has no buttons).</summary>
    public const int PickerSelects = 5;

    /// <summary>
    /// Which workspace a new terminal goes in: one list per machine (this PC, then each cluster client), 25 a list —
    /// a server with clients has more workspaces than one list holds.
    /// </summary>
    public static ChatOutMessage WorkspacePicker(IReadOnlyList<ChatWorkspace> workspaces)
    {
        if (workspaces.Count == 0) return new ChatOutMessage("No workspace is open — add a folder in AgentZero first.");
        var selects = new List<ChatSelect>();
        foreach (var machine in workspaces.GroupBy(w => w.Node))
            for (var i = 0; i < machine.Count() && selects.Count < PickerSelects; i += SelectLimit)
            {
                var label = machine.Key is null ? (workspaces.Any(w => w.Node is not null) ? "This PC" : "") : "🔗 " + machine.Key;
                selects.Add(new ChatSelect(selects.Count == 0 ? Ids.NewWorkspace : $"{Ids.NewWorkspace}:{selects.Count}",
                    label.Length == 0 ? "Workspace…" : $"{label} — workspace…", machine.Skip(i).Take(SelectLimit)
                        // The name (unique across machines) rather than a position, which a closed workspace would shift.
                        .Select(w => new ChatSelectOption(Clip(w.Name, 100), Clip(w.ShortName, 100), Clip(w.Directory, 100))).ToList()));
            }
        return new ChatOutMessage("**New terminal** — which workspace?") { Selects = selects };
    }

    public static ChatOutMessage DefinitionPicker(string token, string workspace, IReadOnlyList<ChatDefinition> definitions)
        => new($"**New terminal** in **{Escape(workspace)}** — run what?")
        {
            Selects = [new ChatSelect(Ids.NewDefinition(token), "Agent or shell…", definitions.Take(SelectLimit)
                .Select(d => new ChatSelectOption(d.Id.ToString(), Clip(d.Name, 100), d.Agent is null ? "shell / program" : $"{d.Agent} — sessions can be resumed"))
                .ToList())],
        };

    /// <summary>
    /// "New conversation" first, then the sessions that can be reopened — never one another tab has open.
    /// <paramref name="actionId"/> is where the choice goes (a new tab, or a not-started one).
    /// </summary>
    public static ChatOutMessage SessionPicker(string actionId, string title, IReadOnlyList<ChatSession> sessions)
    {
        var options = new List<ChatSelectOption> { new("new", "✨ New conversation", "start fresh") };
        foreach (var s in sessions.Where(s => s.OpenIn is null).Take(SelectLimit - 1))
            options.Add(new ChatSelectOption(s.Id, Clip((s.TabLast ? "★ " : "") + s.Headline, 100),
                Clip($"{s.LastActivityUtc.ToLocalTime():MM-dd HH:mm}{(s.Tree is null ? "" : " · ⎇ " + s.Tree)}", 100)));
        var open = sessions.Count(s => s.OpenIn is not null);
        return new ChatOutMessage($"**{Escape(title)}** — new, or reopen a conversation?" +
                                  (open > 0 ? $" ({open} already open in another tab — not listed)" : ""))
        {
            Selects = [new ChatSelect(actionId, "Conversation…", options)],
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
        public const string ShowPrefix = "az:show:";
        /// <summary>Post a fresh snapshot as a new message (under an answer, which must not be overwritten).</summary>
        public static string Show(string uid) => ShowPrefix + uid;
        public const string New = "az:new";
        public const string NewWorkspace = "az:nw";
        public const string NewDefinitionPrefix = "az:nd:";
        public const string NewSessionPrefix = "az:ns:";
        public const string StartPrefix = "az:start:";
        public const string ResumeListPrefix = "az:resume:";
        public const string ResumePickPrefix = "az:rs:";
        public static string NewDefinition(string token) => NewDefinitionPrefix + token;
        public static string NewSession(string token) => NewSessionPrefix + token;

        /// <summary><c>az:start:&lt;new|last&gt;:&lt;uid&gt;</c>.</summary>
        public static string Start(string mode, string uid) => $"{StartPrefix}{mode}:{uid}";
        public static string ResumeList(string uid) => ResumeListPrefix + uid;
        public static string ResumePick(string uid) => ResumePickPrefix + uid;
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
