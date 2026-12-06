namespace AgentDeskTest;

/// <summary>One parsed command line: <c>agent-desk-test &lt;verb&gt; ["message"] [--step s] [--title t]</c>.</summary>
public sealed record DeskCommand(string Verb, string Message, string? Step, string? Title)
{
    public const string Usage = """
        agent-desk-test — the E2E companion panel (always on top, lower-right, never takes focus or clicks)

          agent-desk-test show      ["msg"] [--title t]   open the panel (a new test: the clock restarts)
          agent-desk-test hands-off ["msg"] [--step s]    red: the test is using the mouse/keyboard — don't touch
          agent-desk-test free      ["msg"] [--step s]    green: the person may use the mouse/keyboard again
          agent-desk-test say       "msg"   [--step s]    blue: progress, nothing asked of the person
          agent-desk-test result    pass|fail "what"      record one check for the summary
          agent-desk-test done      ["msg"]               finished: the summary stays up until its ✕ is clicked
          agent-desk-test fail      ["msg"]               finished badly: the same, in red
          agent-desk-test hide                            close the panel now
          agent-desk-test focus-back                      bring back the window that was in front at "show"
          agent-desk-test status                          print the current state (JSON)

        done / fail also bring back the window that was in front at "show" (this terminal, usually).
        Every verb but status/hide/focus-back opens the panel if it is not up. State file: %TEMP%/agent-desk-test/state.json
        (AGENT_DESK_TEST_HOME overrides) — any script can write it directly.
        """;

    public static readonly string[] Verbs = ["show", "hands-off", "free", "say", "result", "done", "fail", "hide", "status", "focus-back", "help"];

    /// <summary>Parses the arguments; an unknown verb comes back as <c>help</c> with the verb as the message.</summary>
    public static DeskCommand Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return new("help", "", null, null);
        var verb = args[0].Trim().ToLowerInvariant() switch
        {
            "-h" or "--help" or "/?" => "help",
            "handsoff" or "hands_off" or "busy" => "hands-off",
            "ok" or "release" => "free",
            "close" or "stop" => "hide",
            var v => v,
        };
        if (!Verbs.Contains(verb)) return new("help", args[0], null, null);
        string? step = null, title = null;
        var words = new List<string>();
        for (var i = 1; i < args.Count; i++)
        {
            if (args[i] is "--step" && i + 1 < args.Count) step = args[++i];
            else if (args[i] is "--title" && i + 1 < args.Count) title = args[++i];
            else words.Add(args[i]);
        }
        return new(verb, string.Join(' ', words).Trim(), step, title);
    }

    /// <summary>The state this command leaves, from the one before it (null when there is none).</summary>
    public DeskState Apply(DeskState? before, DateTime nowUtc, long frontWindow = 0)
    {
        // A new test: "show", nothing before, a closed panel, or a running verb after a finished one.
        // "result" and "hide" never start one — a late result still belongs to the summary on screen.
        var fresh = Verb == "show" || before is null || before.Phase == DeskPhase.Closed
                    || (before.Phase is DeskPhase.Done or DeskPhase.Failed && Verb is not ("result" or "hide"));
        var basis = fresh
            ? new DeskState { StartedUtc = nowUtc, Title = before?.Title ?? "E2E test", ReturnWindow = frontWindow }
            : before!;
        var (phase, fallback) = Verb switch
        {
            "hands-off" => (DeskPhase.HandsOff, "마우스와 키보드를 움직이지 마세요"),
            "free" => (DeskPhase.Free, "테스트가 마우스·키보드를 돌려드렸습니다"),
            "done" => (DeskPhase.Done, "E2E 테스트가 끝났습니다"),
            "fail" => (DeskPhase.Failed, "E2E 테스트가 실패했습니다"),
            "hide" => (DeskPhase.Closed, ""),
            "show" => (DeskPhase.Info, "E2E 테스트를 준비하고 있습니다"),
            _ => (DeskPhase.Info, ""),
        };
        if (Verb == "result")
        {
            var words = Message.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var pass = words.Length > 0 && words[0].ToLowerInvariant() is "pass" or "ok" or "passed" or "통과";
            var text = words.Length > 1 ? words[1] : (words.Length > 0 ? words[0] : "");
            return basis with
            {
                Results = [.. basis.Results, new DeskResult(pass, text, nowUtc)],
                UpdatedUtc = nowUtc,
                Seq = (before?.Seq ?? 0) + 1,
            };
        }
        return basis with
        {
            Title = Title ?? basis.Title,
            Phase = phase,
            Message = Message.Length > 0 ? Message : fallback,
            // A step stays until another one is named; a new test starts without one.
            Step = Step ?? (fresh ? "" : basis.Step),
            UpdatedUtc = nowUtc,
            Seq = (before?.Seq ?? 0) + 1,
        };
    }
}
