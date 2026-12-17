using AgentOne.Tools;

namespace AgentOne.Agent;

/// <summary>
/// The defenses that keep a small model from burning a run: the same tool call
/// over and over, and a reply that never parses. Both are cheap to detect and
/// both are worth one corrective nudge before the loop gives up — a model that
/// is told exactly what went wrong usually recovers on the next turn.
/// </summary>
public sealed class AgentLoopGuards(int repeatNudgeBudget = 1, int parseNudgeBudget = 2)
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    /// <summary>The call that ran last, for verbs that repeat only when called twice in a row.</summary>
    private string? _last;

    public int RepeatNudgesLeft { get; private set; } = repeatNudgeBudget;
    public int ParseNudgesLeft { get; private set; } = parseNudgeBudget;

    /// <summary>
    /// Correction attempts for resending an identical call whose last result FAILED. Measured
    /// (2026-12-16): a malformed write_file was resent identically and the single repeat nudge let the
    /// turn die at the first retry. A fixable failure (bad args, broken JSON, shell quoting) is exactly
    /// the self-recovery case, so it gets its own budget with escalating, specific coaching.
    /// </summary>
    public int FixNudgesLeft { get; private set; } = 3;

    /// <summary>Consumes one fix nudge for a repeated call that failed last time. False = budget gone.</summary>
    public bool TryConsumeFixNudge()
    {
        if (FixNudgesLeft <= 0) return false;
        FixNudgesLeft--;
        return true;
    }

    /// <summary>
    /// Resends of a write whose result is already on disk, answered as a no-op instead of spending the repeat budget.
    /// Measured (2026-12-17, PDSA cycle 4, turn A): a build sent the same successful write_file of game.js three times
    /// in a row, spending all three of a build's repeat nudges, and later re-sent an edit that had just landed — the
    /// fourth repeat ended the turn before the fixed test was ever run. Bounded, so a model stuck resending still ends.
    /// </summary>
    public int NoOpWritesLeft { get; private set; } = 3;

    /// <summary>Consumes one no-op answer for a write already on disk. False = spent; the repeat rules apply.</summary>
    public bool TryConsumeNoOpWrite()
    {
        if (NoOpWritesLeft <= 0) return false;
        NoOpWritesLeft--;
        return true;
    }

    /// <summary>Which correction attempt this is (1-based), read right after <see cref="TryConsumeFixNudge"/>.</summary>
    public int FixAttempt => 3 - FixNudgesLeft;
    /// <summary>How many files were on disk when the last unwritten nudge went out; -1 before the first.</summary>
    private int _writesAtLastNudge = -1;

    /// <summary>Unwritten nudges sent so far, for the record.</summary>
    public int UnwrittenNudges { get; private set; }

    /// <summary>How many times a call was turned away because the route ruled its family out.</summary>
    public int FamilyRefusals { get; private set; }

    /// <summary>
    /// Counts one refusal and says whether the route should now be abandoned.
    ///
    /// The route is enforced, not suggested, because a small model treats a
    /// suggestion as one option among many — but enforcing it forever turns a
    /// 0.3 s guess into a wall. Measured: "테트리스 웹게임 만들어" routed to
    /// answer_directly at 0.77, the model's write_file for index.html and
    /// style.css were both turned away, and it then told the user it had
    /// created three files. Nothing was on disk.
    ///
    /// So the first refusal stands — that is the guard doing its job against a
    /// model idly reaching for the wrong family. A <em>second</em> one is the
    /// model insisting, and the model insisting is better evidence about the
    /// request than the route's one-shot guess was.
    /// </summary>
    public bool RefuseFamily()
    {
        FamilyRefusals++;
        return FamilyRefusals >= 2;
    }

    /// <summary>
    /// Whether to send the model back again for files it said it wrote and did
    /// not. Bounded by <em>progress</em>, not by a count.
    ///
    /// A flat budget of one was measured to be exactly one file's worth:
    /// nudged after writing index.html, the model wrote css/style.css, then
    /// claimed all six were done — and the spent budget let that through, with
    /// four files missing. Each nudge buys about one file, so a six-file build
    /// needs about six.
    ///
    /// The stop condition is the model giving up rather than a number: nudge
    /// again only when something was actually written since the last one.
    /// A model that was told what is missing and wrote nothing will not write
    /// anything the next time either, and the loop's own step budget bounds
    /// the rest.
    /// </summary>
    /// <param name="writesSoFar">Files successfully written in this turn.</param>
    public bool TryConsumeUnwrittenNudge(int writesSoFar)
    {
        if (_writesAtLastNudge >= 0 && writesSoFar <= _writesAtLastNudge) return false;
        _writesAtLastNudge = writesSoFar;
        UnwrittenNudges++;
        return true;
    }

    /// <summary>True when this exact call was already made in this run.</summary>
    /// <remarks>
    /// "Exact" depends on the verb (<see cref="ToolCatalog.RepeatOf"/>): a look at a page that may have changed is
    /// a repeat only straight after the same look; an action like pressing End to load more never is.
    /// </remarks>
    public bool IsRepeat(ToolCall call) => ToolCatalog.RepeatOf(call.Tool) switch
    {
        RepeatRule.Free => false,
        RepeatRule.AfterChange => _last == call.Signature(),
        _ => _seen.Contains(call.Signature())
    };

    public void Record(ToolCall call)
    {
        var signature = call.Signature();
        _seen.Add(signature);
        _last = signature;
        if (call.Tool == "run_command") _commands.Add(signature);
        else if (call.Tool is "list_files" or "find_files" or "grep") _treeLooks.Add(signature);
        else if (call.Tool == "read_file" && call.Arg("path") is { Length: > 0 } path) _reads[PathKey(path)] = signature;
    }

    /// <summary>Commands run so far — the calls whose result a change on disk makes stale.</summary>
    private readonly HashSet<string> _commands = new(StringComparer.Ordinal);

    /// <summary>Listings and searches of the tree — a new file changes what they return.</summary>
    private readonly HashSet<string> _treeLooks = new(StringComparer.Ordinal);

    /// <summary>read_file calls by the path they read — writing that path changes what it returns.</summary>
    private readonly Dictionary<string, string> _reads = new(StringComparer.OrdinalIgnoreCase);

    private static string PathKey(string path)
    {
        var p = path.Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p.TrimEnd('/');
    }

    private void Unsee(string signature)
    {
        _seen.Remove(signature);
        if (_last == signature) _last = null;
    }

    /// <summary>
    /// A file was written: every command run before it may now give a different result, so
    /// running one again is a new look, not a repetition.
    ///
    /// Measured twice (2026-11-16): the generation script rejected guide.md, the model rewrote
    /// guide.md and ran the script again; a compositor failed for want of timeline.json, the
    /// model wrote timeline.json and ran it again. Both re-runs were answered "you already made
    /// that exact call", and the second ended the turn on the repeat guard. Fix the file, run it
    /// again is the whole of how work on a machine proceeds.
    ///
    /// The same holds for looking: a listing or search of the tree, and a read of the file that
    /// was written, return something else afterwards. Measured (2026-11-18): after writing a lore
    /// file the model was sent back by the unfinished check (guide.md, lyrics.md missing) and
    /// listed a folder it had listed before the write to find its bearings — "repeated call", and
    /// with the budget already spent on a rewrite, a 21-step turn ended on the repeat guard.
    /// A read of a file the write did not touch stays a repeat.
    /// </summary>
    /// <param name="writtenPath">The file that was written, when known.</param>
    public void WorkspaceChanged(string? writtenPath = null)
    {
        foreach (var signature in _commands) Unsee(signature);
        _commands.Clear();
        foreach (var signature in _treeLooks) Unsee(signature);
        _treeLooks.Clear();
        if (writtenPath is { Length: > 0 } && _reads.Remove(PathKey(writtenPath), out var read)) Unsee(read);
    }

    /// <summary>
    /// A command ran: it may have written any file — a log, a report, an output — so every read and every
    /// listing taken before it is a new look afterwards. The command itself stays recorded: running it again
    /// with nothing changed in between is still a repeat.
    ///
    /// Measured (2026-12-16, PDSA cycle 2): the model read <c>server_e2e.log</c>, fixed the server, ran the
    /// e2e test — which rewrote that log with the next error (<c>rooms.get is not a function</c>) — and read
    /// the log again to find it. Both reads were answered "repeated call" and the turn ended on the repeat
    /// guard one step from the cause.
    /// </summary>
    public void CommandRan()
    {
        foreach (var signature in _treeLooks) Unsee(signature);
        _treeLooks.Clear();
        foreach (var signature in _reads.Values) Unsee(signature);
        _reads.Clear();
    }

    /// <summary>
    /// Un-records a call that never ran, so asking for it again is not counted
    /// as repetition. A call the route turned away produced no result for the
    /// model to use, and the repeat guard's whole premise — "you already have
    /// its result" — is false for it. Without this, the model's second attempt
    /// is intercepted by the repeat nudge and never reaches the family check
    /// that would have let the route give way.
    /// </summary>
    public void Forget(ToolCall call)
    {
        var signature = call.Signature();
        _seen.Remove(signature);
        if (_last == signature) _last = null;
    }

    /// <summary>Consumes one repeat nudge. False means the budget is gone and the run should stop.</summary>
    public bool TryConsumeRepeatNudge()
    {
        if (RepeatNudgesLeft <= 0) return false;
        RepeatNudgesLeft--;
        return true;
    }

    /// <summary>Consumes one parse nudge. False means the budget is gone and the run should stop.</summary>
    public bool TryConsumeParseNudge()
    {
        if (ParseNudgesLeft <= 0) return false;
        ParseNudgesLeft--;
        return true;
    }

    private readonly int _parseNudgeBudget = parseNudgeBudget;

    /// <summary>
    /// A reply parsed: the budget is for replies in a row, so it starts again. Measured (2026-12-18, PDSA cycle 5,
    /// turn A): the model slipped into its native call syntax three times in a 16-step build, recovered on the
    /// nudge the first two times, and the third ended the turn — the two recoveries had used the budget up.
    /// </summary>
    public void ReplyParsed() => ParseNudgesLeft = _parseNudgeBudget;
}
