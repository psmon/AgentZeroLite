using System.Diagnostics;
using System.Text.RegularExpressions;
using AgentOne.Llm;
using AgentOne.Tools;

namespace AgentOne.Agent;

/// <summary>
/// The agent. One provider, one toolbelt, one conversation: ask the model,
/// parse its envelope, run the tool it asked for, hand the result back, repeat
/// until it calls "final" or a guard stops it.
///
/// The loop knows nothing about the CLI, so the same instance backs
/// <c>run</c> (one question) and <c>chat</c> (a REPL that keeps the history).
/// </summary>
public sealed partial class AgentLoop(IChatProvider provider, IToolbelt toolbelt, int maxSteps = 8)
{
    private readonly List<ChatMessage> _messages = [];
    private string? _memory;

    public IReadOnlyList<ChatMessage> Messages => _messages;

    /// <summary>Raised once per turn — the CLI uses it for --verbose progress.</summary>
    public event Action<AgentStep>? StepCompleted;

    /// <summary>Raised when a turn begins, with what the agent is about to do.</summary>
    public event Action<string>? ActivityStarted;

    /// <summary>
    /// Raised with each fragment of the final answer as the model writes it.
    /// Only ever the answer: a tool call streams nothing (see
    /// <see cref="FinalAnswerStreamer"/>).
    /// </summary>
    public event Action<string>? AnswerDelta;

    /// <summary>Whether to ask the provider to stream. Off unless somebody is watching.</summary>
    public bool Streaming { get; set; }

    /// <summary>
    /// The workspace root, for checking that a file the answer names is really
    /// there. Null skips the disk check, and only files written in this turn
    /// count as real — which would call a file from an earlier turn a lie.
    /// </summary>
    public string? Root { get; set; }

    /// <summary>Files read so far in this conversation — what <see cref="WritePrecedent"/> asks about before a new file.</summary>
    private readonly HashSet<string> _read = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>New files already sent back once for a look at their precedent; the second write goes through.</summary>
    private readonly HashSet<string> _precedentAsked = new(StringComparer.OrdinalIgnoreCase);

    private const string RunawayNudge = "[check] Your last reply was all reasoning and never produced an answer, so it was cut off.";

    /// <summary>What a reply cut off for its size is retried with.</summary>
    internal const string OverlongNudge =
        "[check] Your last reply was cut off: it had passed the size any single step needs and was still going. No file or " +
        "call here is that long. Reply with ONE JSON object for one small step: a file of ordinary size (split a big one " +
        "into several files, one write_file each), an edit_file for a change to a file that exists, or \"final\" if you are stuck.";

    /// <summary>
    /// What a step cut off as a runaway is retried with. When the reasoning went round one sentence, that sentence is
    /// quoted: it is nearly always the action already decided on ("Let's rewrite main.js with …") or the one doubt
    /// that one tool call would settle ("It should match! Maybe …"), and neither needs more thought.
    /// </summary>
    internal static string RunawayNudgeText(string? loop) =>
        RunawayNudge +
        (loop is { Length: > 0 }
            ? $" It kept coming back to: «{loop}». If that is the next action, take it now as one tool call. If it is a " +
              "doubt, settle it with one tool call (read_file the lines, or run the command) instead of thinking it over again."
            : "") +
        " Do not deliberate, and do not draft a file or a tool call in your reasoning first: reasoning is thrown " +
        "away, and a file drafted there has to be written a second time. Pick the single next action and reply " +
        "with ONE JSON object for it now — a file goes straight into write_file's content, once — " +
        "one tool call, or \"final\" if you are done or stuck.";

    /// <summary>
    /// Added to the nudge from the second runaway in a row on one step. Measured (2026-12-18, PDSA cycle 6, turns C and
    /// D): a key press froze the page, and the model tried to find the endless loop by reading its own code in its head —
    /// eight reasonings cut off, 24,000 characters at the longest, two turns ended with no answer. It never once ran
    /// the suspect function or printed a value.
    /// </summary>
    internal const string ObserveNudge =
        " You have now tried to THINK this out more than once and it did not converge — more thought will not find it. " +
        "The next reply must be an OBSERVATION, not a fix and not an analysis: read_file the exact lines in question, or " +
        "run a few-line script that calls the suspect code and prints what it returns, or look at the running page. " +
        "Decide from what comes back.";

    /// <summary>Files written so far in this conversation.</summary>
    private readonly HashSet<string> _wrote = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts a fresh conversation. Called once per chat session, or once per run.</summary>
    /// <param name="memory">The workspace's memory to open with; null keeps whatever the last Reset used.</param>
    /// <summary>The pause between steps: the person holds the loop here, and may hand it a refinement on resume.</summary>
    public PauseGate Pause { get; } = new();

    /// <summary>
    /// The person's own words for this turn — the language the answer must be
    /// in. The prompt a run gets is often not them: route guidance, a [check]
    /// or a [wrap-up] is English written by us. Null: the run's own prompt.
    /// </summary>
    public string? Request { get; set; }

    /// <summary>
    /// Asked when the model went quiet mid-step, with the stall and how many
    /// times this step has already been retried. True sends the same messages
    /// again — the step restarts from just before it stalled, nothing earlier
    /// is lost; false ends the turn as a provider error. Null never retries.
    /// </summary>
    public Func<ChatProviderStalledException, int, CancellationToken, Task<bool>>? OnStall { get; set; }

    /// <summary>
    /// True while the run carries out a design: a long job whose plan is in the
    /// conversation. Measured (2026-11-06, music-harness): a grounded design for
    /// "종말의 그날 1·2 뮤비" — read the rules, take stock, then write lore, lyrics,
    /// the MV guide and a log — got through nine good steps, then the model asked
    /// for the todo it had just read, twice. One repeat nudge per run, worded
    /// "use it, or answer with final": the turn ended on Repeat at step 12 of 50
    /// with nothing written. A build gets more nudges, and they name the next step.
    /// </summary>
    public bool Building { get; set; }

    /// <summary>Repeat nudges a design-carrying run gets before a repeat ends it.</summary>
    public const int BuildingRepeatNudges = 3;

    /// <summary>The workspace's own instructions for agents, put in every system prompt from the next Reset on.</summary>
    public WorkspaceGuideText? Guide { get; set; }

    public void Reset(string? memory = null)
    {
        if (memory is not null) _memory = memory;
        _messages.Clear();
        _read.Clear();
        _precedentAsked.Clear();
        _wrote.Clear();
        _messages.Add(ChatMessage.System(SystemPrompt.Build(toolbelt.Scope, _memory, Guide)));
    }

    /// <summary>
    /// Puts an earlier exchange back into the conversation, for a resumed
    /// session: the question and the answer, not the tool traffic between them
    /// — the answer is what the model needs to continue from, and the memory
    /// says what was done.
    /// </summary>
    /// <summary>A file an earlier turn of a resumed session wrote: still this session's own.</summary>
    public void RememberWritten(string path)
    {
        if (Normalize(path) is { Length: > 0 } normal) _wrote.Add(normal);
    }

    public void Restore(string prompt, string answer)
    {
        if (_messages.Count == 0) Reset();
        _messages.Add(ChatMessage.User(prompt));
        _messages.Add(ChatMessage.Assistant(ToolCall.Final(answer).ToJson()));
    }

    /// <param name="families">
    /// The tool families this turn may use, or null for all of them. A call
    /// outside the set is answered with a refusal instead of being run — smart
    /// mode's route is enforced here, not merely suggested in the prompt, because
    /// a small model takes a suggestion as one option among many.
    /// </param>
    /// <param name="familiesAreFinal">
    /// True when the set is a rule rather than a steer, and the model asking
    /// twice must not open it. The route is a 0.3 s guess and gives way; the
    /// no-tools pass behind a wrap-up or an escalation is a decision this code
    /// made, with the material already gathered, and it stands. Measured: the
    /// override leaked into a wrap-up, the model started hunting for files
    /// again instead of summarising, and the turn ended on a repeat guard with
    /// no summary for the person.
    /// </param>
    public async Task<AgentRun> RunAsync(string userPrompt, CancellationToken ct = default,
        IReadOnlySet<string>? families = null, bool familiesAreFinal = false)
    {
        if (_messages.Count == 0) Reset();
        _messages.Add(ChatMessage.User(userPrompt));

        var guards = new AgentLoopGuards(repeatNudgeBudget: Building ? BuildingRepeatNudges : 1);
        var heldOnce = new HashSet<string>(StringComparer.Ordinal);
        var steps = new List<AgentStep>();
        var sw = Stopwatch.StartNew();

        // The route steers this turn, but it can be overruled from inside the
        // turn (see AgentLoopGuards.RefuseFamily), so it is a local, not the
        // caller's set.
        var allowed = families;

        // Paths this turn actually put on disk, to check the answer against.
        var wrote = new List<string>();
        var ranCommands = new List<string>();
        var unrunHolds = 0;
        // Paths it read, listed or ran without writing — named back by basename just as often.
        var touched = new List<string>();
        // Commands by shape (quoted values blanked), to see values being guessed.
        var tried = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var languageNudged = false;
        // Files written when the "unfinished" check last spoke; it speaks again only after progress.
        var unfinishedAt = 0;
        // The last command whose output read like a test run, to hold a reported "PASS" against (TestReport).
        (string Command, string Output)? lastTest = null;
        var reportChecked = false;
        // write_file calls held as near-identical rewrites (RewriteCheck): per path, how many and the last held
        // content — the same content sent again is insistence and goes through.
        var rewriteHeld = new Dictionary<string, (int Count, string Content)>(StringComparer.OrdinalIgnoreCase);
        // What each look (RepeatRule.AfterChange) showed last time, by signature: the same look in a row that
        // shows something new is not repetition.
        var lookResults = new Dictionary<string, string>(StringComparer.Ordinal);
        // The last test script's PASS prints that nothing decides (TestReport.UncheckedPasses), and the note about them
        // that goes out with the run's result.
        IReadOnlyList<string> lastUnchecked = [];
        string? uncheckedNote = null;
        // Each test's runs this turn (by script, else by command), oldest first, true = exit 0: a first pass after
        // failures is confirmed before it is reported (TestReport.Unconfirmed).
        var testRuns = new Dictionary<string, List<bool>>(StringComparer.OrdinalIgnoreCase);
        string? lastTestKey = null;
        ToolCall? lastTestCall = null;
        var flakyChecked = false;
        // The last test script's "never looks at the screen" note (TestReport.ScreenBlindNote), held against the answer.
        string? lastScreenNote = null;
        var screenChecked = false;
        // The last command that ran and failed, until it runs again and passes: after a fix, it is the next step.
        string? lastFailedCommand = null;
        // Failed commands by what their error said (RepeatedFailure.Signature): the same error a third time is not
        // answered by another rewording.
        var sameErrors = new Dictionary<string, int>(StringComparer.Ordinal);
        string? sameErrorNote = null;
        // What this turn read about tools (ToolUsage.Learned) and how often each program failed with nothing read
        // about it: a tool run from memory is said so on its second failure, once a program.
        var learned = new HashSet<string>(StringComparer.Ordinal);
        var unlearnedFailures = new Dictionary<string, int>(StringComparer.Ordinal);
        var unlearnedNoted = new HashSet<string>(StringComparer.Ordinal);
        string? unlearnedNote = null;
        var unprovenNoted = false;
        // Every test run of the turn by what it invokes (TestReport.IsTestCommand) — a runner that never starts prints
        // nothing LooksLikeTestOutput knows. An answer after runs that all failed is sent back once, then marked.
        int testCommandRuns = 0, testCommandPasses = 0;
        string? lastTestCommand = null;
        var neverPassedChecked = false;
        // A page acted on in the browser and never looked at (browser_look): held against the answer when it draws on a canvas.
        bool actedInBrowser = false, lookedAtScreen = false, lookChecked = false;
        // Notes a test run earns from its own spec and output (TestReport.AssertlessNote, ReopenedWindowNote).
        var observeOwed = false;
        // Research on the web this turn (LibraryAdoption): counted up to the first write and said there; a request that
        // needs what a well-known library does gets a note on its first page file written with no research; a page that
        // loads a library nothing this turn read about holds the answer once. PDSA cycle 8.
        int webSearches = 0, webReads = 0, searchTries = 0, readTries = 0;
        bool firstWriteSeen = false, handmadeNoted = false, libraryChecked = false;
        var readSources = new List<string>();
        var adoptArea = LibraryAdoption.Area(Request ?? userPrompt);
        // A page built and verified this turn must have been SEEN — browser_look, or a passing test that reads pixels —
        // whatever path the verification took (TestReport.UnseenNote). Held twice at most, then said with the answer.
        var pixelTestPassed = false;
        var unseenHolds = 0;
        var assertlessSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var runNotes = new List<string>();

        for (int step = 1; step <= maxSteps; step++)
        {
            if (ct.IsCancellationRequested)
                return Finish(StopReason.Cancelled, "cancelled", steps, sw);

            // The person may have paused; the step waits here, and what they
            // said meanwhile goes in front of the model before it thinks again.
            if (Pause.IsPaused)
            {
                ActivityStarted?.Invoke("paused");
                try { await Pause.WaitAsync(ct); }
                catch (OperationCanceledException) { return Finish(StopReason.Cancelled, "cancelled", steps, sw); }
            }
            if (Pause.TakeRefinement() is { } refinement)
                _messages.Add(ChatMessage.User("[the user, mid-turn] " + refinement));

            ActivityStarted?.Invoke(step == 1 ? "thinking" : "thinking about what came back");
            var stepClock = Stopwatch.StartNew();

            string raw;
            FinalAnswerStreamer streamer;

            for (var retries = 0; ; retries++)
            {
                // A fresh streamer per attempt: what a stalled attempt showed is
                // not part of the reply the retry will write.
                streamer = new FinalAnswerStreamer();
                try
                {
                    Action<string>? onDelta = null;
                    if (Streaming && AnswerDelta is not null)
                    {
                        var current = streamer;
                        // A tool call is not streamed to the screen (its text is not the
                        // answer), so a long one — a whole file inside write_file — showed
                        // as "thinking" for as long as it took to write. Measured
                        // (2026-11-16): fifteen silent minutes at ~15 tok/s read as a hang
                        // and the turn was cancelled. The size is progress worth showing.
                        int received = 0, reported = 0;
                        onDelta = fragment =>
                        {
                            var visible = current.Push(fragment);
                            if (visible.Length > 0) AnswerDelta?.Invoke(visible);

                            received += fragment.Length;
                            if (visible.Length == 0 && received - reported >= 1_500)
                            {
                                reported = received;
                                ActivityStarted?.Invoke($"writing a tool call · {received:N0} chars so far");
                            }
                        };
                    }

                    raw = await provider.CompleteAsync(_messages, ct, onDelta);
                    break;
                }
                catch (OperationCanceledException)
                {
                    return Finish(StopReason.Cancelled, "cancelled", steps, sw);
                }
                catch (ChatProviderStalledException ex)
                {
                    bool again;
                    try { again = OnStall is not null && await OnStall(ex, retries, ct); }
                    catch (OperationCanceledException) { return Finish(StopReason.Cancelled, "cancelled", steps, sw); }

                    Emit(steps, step, "stalled", again ? $"{ex.Message} — retrying the step" : ex.Message,
                        ok: false, stepClock.ElapsedMilliseconds);
                    if (!again) return Finish(StopReason.ProviderError, ex.Message, steps, sw);

                    ActivityStarted?.Invoke($"retrying after a stall ({retries + 1})");
                    stepClock.Restart();

                    // The same messages bring the same runaway. Measured (2026-11-16): after a
                    // failed command the everyday model reasoned 60,000 characters without
                    // starting an answer, twice, ten minutes each. The retry asks for less.
                    if (ex.Degenerate && _messages.Count > 0)
                    {
                        // A nudge already last is replaced, not stacked: measured (2026-12-17, PDSA cycle 3), three
                        // runaways in a row on one step, each circling a different sentence, got the first nudge only.
                        if (_messages[^1].Content.StartsWith(RunawayNudge, StringComparison.Ordinal) || _messages[^1].Content == OverlongNudge)
                            _messages.RemoveAt(_messages.Count - 1);
                        _messages.Add(ChatMessage.User(ex.Overlong ? OverlongNudge : RunawayNudgeText(ex.Loop) + (retries >= 1 ? ObserveNudge : "")));
                        if (retries >= 1 && !ex.Overlong) observeOwed = true;
                    }
                }
                catch (ChatProviderException ex)
                {
                    return Finish(StopReason.ProviderError, ex.Message, steps, sw);
                }
                catch (Exception ex)
                {
                    // Whatever a provider lets through, the turn still ends as a
                    // turn: with its steps, so the result is logged, memory says
                    // what was done, and a resume knows where it stopped.
                    // Measured (2026-11-06): an IOException from a dropped stream
                    // escaped here and the turn vanished after writing a file.
                    Emit(steps, step, "provider-error", $"{ex.GetType().Name}: {ex.Message}", ok: false, stepClock.ElapsedMilliseconds);
                    return Finish(StopReason.ProviderError, $"the model call failed: {ex.Message}", steps, sw);
                }
            }

            string? unwrapped = null;
            if (!ToolCall.TryParse(raw, out var call, out var parseError))
            {
                // A reply with no envelope is usually the answer, not a mistake:
                // a model that has just read 18 KB and written a page of
                // markdown drops the JSON wrapper more often than not, and two
                // rounds of "reply with ONE JSON object" cost a minute for the
                // same text. So substantive prose is taken as final, and only a
                // short, ambiguous reply gets the nudge.
                // A final envelope that is not valid JSON — raw newlines inside the
                // string, an unescaped quote — is still a final envelope. Taking the
                // whole thing as prose would print the braces to the user, and
                // print the answer twice (the stream had already decoded the text
                // field). The lenient decoder the stream uses gets it out.
                //
                // Either way it is an answer, and it goes through the same checks
                // as a clean final below. It used to return from here directly,
                // so a small model that dropped its JSON skipped every check.
                if (TryDecodeBrokenFinal(raw, out var decoded))
                {
                    Emit(steps, step, "unwrapped",
                        $"final envelope was not valid JSON; decoded its text ({decoded.Length} chars)",
                        ok: true, stepClock.ElapsedMilliseconds);
                    unwrapped = decoded;
                }
                else if (LooksLikeAnAnswer(raw, steps))
                {
                    unwrapped = raw.Trim();
                    Emit(steps, step, "unwrapped",
                        $"prose accepted as the answer ({unwrapped.Length} chars, after {ToolStepsSoFar(steps)} tool steps)",
                        ok: true, stepClock.ElapsedMilliseconds);
                }
                else
                {
                    // The reply itself goes into the record: measured (2026-11-16), three unparsed replies in a
                    // row ended a turn and the log held only "no JSON object found" — nothing to tell a
                    // truncated envelope from prose or from a quote that closed the string early.
                    Emit(steps, step, "(unparsed)", parseError + " · reply: " + Excerpt(raw), ok: false, stepClock.ElapsedMilliseconds);
                    if (!guards.TryConsumeParseNudge())
                        return Finish(StopReason.ParseFailure, $"model never produced a valid envelope ({parseError})", steps, sw);

                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(
                        $"[error] {parseError}. Reply with ONE JSON object only, e.g. {ToolCall.Final("your answer").ToJson()}"));
                    continue;
                }
            }

            if (unwrapped is null) guards.ReplyParsed();

            // An observation was owed (two reasoning cut-offs in a row on this step) and a fix arrived instead: not
            // taken, once. Measured (2026-12-18, PDSA cycle 6, turn E): told to observe, the model edited the file.
            if (observeOwed && unwrapped is null)
            {
                observeOwed = false;
                if (ToolCatalog.IsFileWrite(call!.Tool))
                {
                    Emit(steps, step, "observe-first", $"{call.Tool} refused once: an observation was asked for", ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(
                        "[check] Not written. You were asked for an OBSERVATION first, because thinking about this did not " +
                        "converge twice — a change made from the same thinking is a guess. Send one call that LOOKS: " +
                        "read_file the exact lines, run a few-line script that calls the suspect code and prints what it " +
                        "returns, or look at the running page (browser_look). After its result, send your change."));
                    continue;
                }
            }

            if (unwrapped is not null || call!.IsFinal)
            {
                var answer = unwrapped ?? call!.Arg("text");

                // Two shapes of the same lie, both measured on 2026-09-24.
                //
                // "세 개의 파일을 생성하고 내용을 채웠습니다" with an empty folder: every
                // write_file had been refused, and the code lived only in that
                // sentence. That is code in the answer with nothing written.
                //
                // Then, after the route was fixed: index.html really was
                // written, and the answer listed four files as done —
                // css/style.css, js/tetris.js, js/main.js were never created,
                // and the page loaded with three ERR_FILE_NOT_FOUND. One
                // successful write had disarmed the first check. So the
                // stronger question is not "did you write anything" but
                // "is every file you just named actually there".
                // ...but only for a turn that actually did file work. A plan
                // names the files it is proposing, and none of them exist yet;
                // that is what a plan is, not a false claim. A turn that wrote
                // or tried to write is reporting, and a report is checkable.
                //
                // A turn that called no tool at all stays exempt here: a plan and
                // a false report look the same to a path matcher. Measured
                // (2026-09-29), that is where a lie got through — "created
                // WebAutomationTests.csproj and ran the tests" with no tool
                // called — so smart mode asks the decision engine, which reads
                // the claim itself (ChatSession.CheckClaimsAsync).
                var worked = DidAnyWork(steps);
                var missing = worked ? MissingFilesNamed(answer, wrote, touched) : [];
                if ((missing.Count > 0 || ShowsUnwrittenCode(answer, steps)) && guards.TryConsumeUnwrittenNudge(wrote.Count))
                {
                    var why = missing.Count > 0
                        ? "names " + missing.Count + " file(s) that are not on disk: " + string.Join(", ", missing)
                        : $"carries {FencedChars(answer)} chars of code but no file was written this turn";
                    Emit(steps, step, "unwritten", "the answer " + why, ok: false, stepClock.ElapsedMilliseconds);

                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(missing.Count > 0
                        ? "[error] Your answer says these files are done, but they do not exist: "
                          + string.Join(", ", missing)
                          + ". The user cannot run any of it — loading the page gives file-not-found for each one. "
                          + "Write every missing file now with write_file, one call per file, the WHOLE file as the "
                          + "content, and do not run or test anything until they all exist. Never say you created a "
                          + "file you did not write. If you only meant them as next steps for the user to do later, "
                          + "say that plainly and answer again."
                        : "[error] Your answer contains code, but you have not written a single file this turn, so "
                          + "nothing exists on disk and the user cannot run any of it. Never say you created or "
                          + "updated a file you did not write. Write each file now with write_file (one call per "
                          + "file, the WHOLE file as the content), then answer. If the user only wanted to SEE the "
                          + "code and not have it saved, reply with \"final\" again and say so plainly."));
                    continue;
                }

                // The folder this turn worked in is short of what every folder beside it holds:
                // the work is not finished, whatever the answer calls it. Repeated while the
                // nudge keeps producing files, like the one above; the first that produces
                // nothing lets the answer through.
                if (Root is not null && wrote.Count > unfinishedAt
                    && WritePrecedent.Unfinished(Root, wrote) is { } gap)
                {
                    unfinishedAt = wrote.Count;
                    Emit(steps, step, "unfinished",
                        $"{gap.Folder} lacks {string.Join(", ", gap.Missing)} — {gap.Siblings} folders beside it have them", ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(
                        $"[check] Not finished: the folders beside {gap.Folder} each hold {string.Join(", ", gap.Missing)} " +
                        $"(for example {gap.Example}/), and {gap.Folder} does not. In this workspace a piece of work like this " +
                        "consists of those files. Do not hand the remaining steps back to the user and do not stop at a plan: " +
                        $"carry on now — read_file {gap.Example}/{gap.Missing[0]} for the structure, do the steps that produce " +
                        "each missing file, and write them with write_file under these exact names. Answer with \"final\" " +
                        "when they exist. Only if the user explicitly asked for less than the whole piece, answer again and say so."));
                    continue;
                }

                // A program written this turn that nothing ran: run it, or say it was not run. Twice at most.
                var unrun = Root is null || wrote.Count == 0 || UnrunScript.Admits(answer) ? [] : UnrunScript.Find(Root, wrote, ranCommands);
                if (unrun.Count > 0 && unrunHolds < UnrunScript.MaxHolds)
                {
                    Emit(steps, step, "unrun", UnrunScript.Fact(unrun), ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(UnrunScript.Note(unrun, unrunHolds++)));
                    continue;
                }

                // More results reported as passed than the last test run printed as passed (TestReport). Once a run:
                // the second answer goes out as it is, and the claim check still reads it.
                if (!reportChecked && lastTest is { } test && TestReport.Overstated(answer, test.Command, test.Output, lastUnchecked) is { } overstated)
                {
                    reportChecked = true;
                    Emit(steps, step, "overstated", Services.WorkspaceStore.FirstLine(overstated, 300), ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(overstated));
                    continue;
                }

                // A test reported as passing on its first pass after failures: run it again before saying so. Once.
                if (!flakyChecked && lastTest is { } rerun && lastTestKey is not null && testRuns.TryGetValue(lastTestKey, out var outcomes)
                    && TestReport.Unconfirmed(answer, rerun.Command, outcomes) is { } unconfirmed)
                {
                    flakyChecked = true;
                    // The rerun asked for is the same call: the repeat guard must not turn it away.
                    if (lastTestCall is not null) guards.Forget(lastTestCall);
                    Emit(steps, step, "unconfirmed", Services.WorkspaceStore.FirstLine(unconfirmed, 300), ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(unconfirmed));
                    continue;
                }

                // Passes reported from a browser test that never looked at the screen. Once: the second answer goes
                // out, and should by then say "checked in the program's state only" where that is all it did.
                if (!screenChecked && lastScreenNote is { } blind && TestReport.PassClaims(answer) > 0)
                {
                    screenChecked = true;
                    Emit(steps, step, "screen-blind", Services.WorkspaceStore.FirstLine(blind, 300), ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User("[check] Your answer reports results as passed, but they come from a test that " +
                        "never looked at the screen. " + blind["[check] ".Length..]));
                    continue;
                }

                // Tests ran this turn and none passed: an answer that does not say so is sent back. Once.
                if (!neverPassedChecked && lastTestCommand is { } neverRan
                    && TestReport.NeverPassed(answer, neverRan, testCommandRuns, testCommandPasses) is { } neverPassed)
                {
                    neverPassedChecked = true;
                    Emit(steps, step, "never-passed", $"{testCommandRuns} test run(s), 0 passed", ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(neverPassed));
                    continue;
                }

                // A canvas page this turn wrote was opened in the browser and never looked at. Once.
                if (!lookChecked && actedInBrowser && !lookedAtScreen && Root is not null
                    && TestReport.UnlookedNote(Root, wrote) is { } unlooked)
                {
                    lookChecked = true;
                    unseenHolds++;
                    Emit(steps, step, "unlooked", Services.WorkspaceStore.FirstLine(unlooked, 300), ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(unlooked));
                    continue;
                }

                // A page that loads a library this turn never read about: its documentation first. Once.
                if (!libraryChecked && Root is not null && wrote.Count > 0
                    && LibraryAdoption.Unread(LibraryAdoption.Loaded(Root, wrote), readSources) is { Count: > 0 } unreadLibs)
                {
                    libraryChecked = true;
                    var unreadNote = LibraryAdoption.UnreadNote(unreadLibs);
                    Emit(steps, step, "unread-library", $"loads {string.Join(", ", unreadLibs)} with no documentation read this turn", ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(unreadNote));
                    continue;
                }

                // The same question whatever the path: a page was built and verified (a runner, the browser verbs), and
                // nothing looked at its pixels. Twice at most — measured, one reminder buys one step.
                if (unseenHolds < 2 && !lookedAtScreen && !pixelTestPassed && (testCommandRuns > 0 || actedInBrowser)
                    && Root is not null && TestReport.UnseenNote(Root, wrote, unseenHolds) is { } unseen)
                {
                    unseenHolds++;
                    Emit(steps, step, "unseen", Services.WorkspaceStore.FirstLine(unseen, 300), ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(unseen));
                    continue;
                }

                // Asked in Korean, answered in English — measured (2026-09-30)
                // with the rule already in the prompt. Scripts are compared, not
                // languages: a Hangul request whose answer has no Hangul at all
                // is wrong whatever the words. Once per run; code and paths in
                // an answer are Latin in every language, so only a script the
                // answer lacks entirely counts.
                if (!languageNudged && WrongScript(Request ?? userPrompt, answer) is { } language)
                {
                    languageNudged = true;
                    Emit(steps, step, "language", $"the user wrote in {language}; the answer is not", ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(
                        $"[check] The user wrote in {language}, so the answer must be in {language}. Reply with the same " +
                        $"\"final\" answer written in {language} — keep every fact, file name and command exactly as it is."));
                    continue;
                }

                // The nudges are spent and files the answer names are still not
                // there. The answer goes out — but no longer clean: the person
                // sees which files are missing. It is a fact, not a verdict: a
                // path matcher cannot tell "created hello.py" from "runs
                // hello.py", so whether the report is false is left to the
                // claim check, which reads the words (ChatSession.CheckClaimsAsync).
                var stillMissing = worked ? MissingFilesNamed(answer, wrote, touched) : [];
                if (stillMissing.Count > 0)
                {
                    var note = "not on disk: " + string.Join(", ", stillMissing);
                    Emit(steps, step, "missing", note, ok: false);
                    answer += "\n\n⚠ " + note;
                }

                if (unrun.Count > 0) answer += "\n\n⚠ " + UnrunScript.Fact(unrun);

                // Asked twice to look and never looked: said with the answer, as a fact.
                if (unseenHolds >= 2 && !lookedAtScreen && !pixelTestPassed)
                    answer += "\n\n⚠ the page was never looked at on screen this turn — what is reported was checked by values and text only";

                // Sent back once and still silent about it: the count goes out with the answer, as a fact.
                if (lastTestCommand is { } unpassed && TestReport.NeverPassed(answer, unpassed, testCommandRuns, testCommandPasses) is not null)
                    answer += "\n\n⚠ " + TestReport.NeverPassedFact(unpassed, testCommandRuns);

                Emit(steps, step, ToolCall.FinalTool, answer, ok: true, stepClock.ElapsedMilliseconds);
                _messages.Add(ChatMessage.Assistant(raw));

                // The parsed answer is the truth; the stream was a preview. If the
                // two disagree — a provider that did not stream, a truncated
                // envelope — the caller is told what was already shown so it can
                // print only the remainder rather than the whole thing twice.
                return Finish(StopReason.Final, answer, steps, sw, streamer.Visible);
            }

            // A look at something that changes under it (a process, a page — RepeatRule.AfterChange, read-only verbs
            // all) asked twice in a row is looked at again: when what it shows has changed, it is a new look, not
            // repetition. Measured (2026-12-17, PDSA cycle 3): an e2e run in the background ended between two
            // process_status calls, and the second — which would have said "exited 0" — ended the turn as a repeat.
            ToolResult? lookedAgain = null;
            if (guards.IsRepeat(call) && ToolCatalog.RepeatOf(call.Tool) == RepeatRule.AfterChange
                && lookResults.TryGetValue(call.Signature(), out var lookedBefore))
            {
                try { lookedAgain = await toolbelt.InvokeAsync(call, ct); }
                catch (OperationCanceledException) { return Finish(StopReason.Cancelled, "cancelled", steps, sw); }
                catch (Exception ex) { lookedAgain = ToolResult.Failure($"tool '{call.Tool}' threw: {ex.Message}"); }
                if (lookedAgain.Value.Text == lookedBefore) lookedAgain = null;
            }

            if (lookedAgain is null && guards.IsRepeat(call))
            {
                // A write whose result is already on disk changes nothing: say so, and name the step that is next —
                // above all the command that failed before the change and has not run since. Not a repeat of the
                // kind the budget is for (PDSA cycle 4, AgentLoopGuards.NoOpWritesLeft).
                if (ToolCatalog.IsFileWrite(call.Tool) && Root is not null && AlreadyOnDisk(Root, call) && guards.TryConsumeNoOpWrite())
                {
                    Emit(steps, step, call.Tool, "already on disk", ok: false, stepClock.ElapsedMilliseconds);
                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(NoOpWriteNote(call, lastFailedCommand, Building)));
                    continue;
                }

                Emit(steps, step, call.Tool, "repeated call", ok: false, stepClock.ElapsedMilliseconds);
                var earlier = steps.LastOrDefault(s => s.Tool == call.Tool && s.Detail != "repeated call");

                // A resend of a call that FAILED when it RAN is the self-recovery case: coach it toward a
                // corrected call (not an identical resend) up to three times before the repeat guard ends the
                // turn. Measured (2026-12-16): a malformed write_file resent identically died at the first
                // repeat. A call that was HELD (never ran — a script not read, a file absent) is excluded:
                // it has its own forget-once leash and a held call resent is meant to die fast (the 27× bug).
                if (earlier is { Ok: false } failedStep && !heldOnce.Contains(call.Signature()))
                {
                    if (!guards.TryConsumeFixNudge())
                        return Finish(StopReason.Repeat, $"model could not correct {call.Signature()} after 3 tries", steps, sw);

                    _messages.Add(ChatMessage.Assistant(raw));
                    _messages.Add(ChatMessage.User(
                        $"[error] Correction attempt {guards.FixAttempt} of 3. That exact call FAILED: "
                        + Services.WorkspaceStore.FirstLine(failedStep.Detail, 400)
                        + "\nResending the identical call will fail the same way. Read the error, change EXACTLY the one"
                        + " thing it names, and send a corrected call. If you cannot, answer with \"final\" and tell the"
                        + " user plainly what failed and why — never report it as done."));
                    continue;
                }

                if (!guards.TryConsumeRepeatNudge())
                    return Finish(StopReason.Repeat, $"model repeated {call.Signature()} with nothing new to add", steps, sw);

                _messages.Add(ChatMessage.Assistant(raw));
                _messages.Add(ChatMessage.User(
                    Building
                        ? "[error] You already made that exact call — its result is above in this conversation, and asking " +
                          "again returns nothing new. Do not read it again. Carry on with the design (or, with none, the work " +
                          "you were asked for): take its next step that is not done yet — write that step's file with " +
                          "write_file, or run its command — and answer with \"final\" only when its files exist."
                        : "[error] You already made that exact call and have its result. Use it, or answer with \"final\"."));
                continue;
            }

            guards.Record(call);

            ActivityStarted?.Invoke(Describe(call));
            // A change to a file that was there before is a fix, and a fix is followed by the run that failed.
            var changesExisting = call.Tool == "edit_file"
                || (call.Tool == "write_file" && Root is not null && FileExistsAt(Root, call.Arg("path")));

            ToolResult result;
            if (lookedAgain is { } fresh)
                result = fresh;
            else if (allowed is not null && ToolCatalog.FamilyOf(call.Tool) is { } family && !allowed.Contains(family)
                && !(ToolCatalog.IsRouteExempt(family) && !familiesAreFinal))
            {
                if (!familiesAreFinal && guards.RefuseFamily())
                {
                    // The model has asked twice for a family the route ruled
                    // out. Believe the model: run it, and let every tool back in
                    // for the rest of the turn.
                    allowed = null;
                    Emit(steps, step, "route-overruled",
                        $"'{call.Tool}' was ruled out, but the model asked for {family} tools twice — the route was wrong, letting them through",
                        ok: true);

                    try { result = await toolbelt.InvokeAsync(call, ct); }
                    catch (OperationCanceledException) { return Finish(StopReason.Cancelled, "cancelled", steps, sw); }
                    catch (Exception ex) { result = ToolResult.Failure($"tool '{call.Tool}' threw: {ex.Message}"); }
                }
                else if (familiesAreFinal)
                {
                    result = ToolResult.Failure(
                        $"'{call.Tool}' cannot be used on this turn. You already have everything you need; " +
                        "answer with \"final\".");
                }
                else
                {
                    // It never ran, so asking again is insistence, not repetition.
                    guards.Forget(call);
                    result = ToolResult.Failure(
                        $"'{call.Tool}' is not available on this turn ({family} tools were ruled out for it). " +
                        "Answer with what you have, or use a tool that is allowed. " +
                        "If you truly need it — the user asked for something to be created or changed on disk — " +
                        "ask for it once more and it will be allowed.");
                }
            }
            else if (call.Tool == "write_file" && Root is not null && call.Arg("path") is { Length: > 0 } rewritten
                     && (!rewriteHeld.TryGetValue(Normalize(rewritten), out var held)
                         || (held.Count < 3 && held.Content != call.Arg("content")))
                     && RewriteCheck.Check(Root, rewritten, call.Arg("content")) is { } partial)
            {
                // A near-identical rewrite of a file that exists: held with the edit_file call that makes the same
                // change. It never ran, so the edit — or this write sent again — is the next step, not repetition.
                rewriteHeld[Normalize(rewritten)] = (rewriteHeld.GetValueOrDefault(Normalize(rewritten)).Count + 1, call.Arg("content"));
                guards.Forget(call);
                result = ToolResult.Failure(partial);
            }
            else if (call.Tool == "write_file" && Root is not null && call.Arg("path") is { Length: > 0 } target
                     && _precedentAsked.Add(Normalize(target))
                     && WritePrecedent.Check(Root, target, _read, _wrote) is { } precedent)
            {
                // It never ran, so writing the same path again is insistence, not repetition.
                guards.Forget(call);
                result = ToolResult.Failure(precedent);
            }
            else
            {
                try
                {
                    result = await toolbelt.InvokeAsync(call, ct);
                }
                catch (OperationCanceledException)
                {
                    return Finish(StopReason.Cancelled, "cancelled", steps, sw);
                }
                catch (Exception ex)
                {
                    result = ToolResult.Failure($"tool '{call.Tool}' threw: {ex.Message}");
                }
            }

            // Held back before it ran (a script not yet read, a file not there): the same call after the
            // cause is fixed is the next step, not repetition — once. Measured (2026-11-18): a hold that
            // was always forgotten let the same held command come back 27 times in a row, the repeat
            // guard never seeing it; held a second time, the call counts like any other.
            if (result.NotRun && heldOnce.Add(call.Signature())) guards.Forget(call);

            if (result.Ok && ToolCatalog.IsFileWrite(call.Tool) && call.Arg("path") is { Length: > 0 } written)
            {
                wrote.Add(Normalize(written));
                _wrote.Add(Normalize(written));
                guards.WorkspaceChanged(written);
            }
            else if (result.Ok)
                NoteTouched(call, touched);
            // A command that ran (whatever its exit code) may have rewritten any file: what was read before is new.
            // A held or declined one ("not run: …") changed nothing.
            if (!result.NotRun)
                foreach (var word in ToolUsage.Learned(call)) learned.Add(word);
            if (result.Ok && call.Tool.StartsWith("browser_", StringComparison.Ordinal))
            {
                if (call.Tool == "browser_look") lookedAtScreen = true;
                else if (call.Tool is "browser_open" or "browser_press" or "browser_click" or "browser_fill") actedInBrowser = true;
            }
            if (call.Tool == "run_command" && !result.NotRun && !result.Text.StartsWith("not run:", StringComparison.Ordinal))
            {
                guards.CommandRan();
                var ranCommand = call.Arg("command").Trim();
                ranCommands.Add(ranCommand);
                if (TestReport.IsTestCommand(ranCommand) || TestReport.LooksLikeTestOutput(result.Text))
                {
                    testCommandRuns++;
                    if (result.Ok) testCommandPasses++;
                    lastTestCommand = ranCommand;
                    if (result.Ok && Root is not null && (TestReport.ScriptRun(ranCommand, Root) ?? TestReport.SpecRun(ranCommand, Root)) is { } ranTest
                        && TestReport.ReadsPixelsIn(ranTest)) pixelTestPassed = true;
                    // What the run itself says about the test, beside its result: scenarios that check nothing (said
                    // once a spec, and again when the spec changes), a visible window reopened by every timeout.
                    if (Root is not null && TestReport.SpecRun(ranCommand, Root) is { } spec)
                    {
                        var specText = File.ReadAllText(spec);
                        if (assertlessSeen.Add(spec + "|" + specText.GetHashCode())
                            && TestReport.AssertlessNote(spec, Root, TestReport.Assertless(specText)) is { } assertless)
                        {
                            runNotes.Add(assertless);
                            Emit(steps, step, "assertless", Services.WorkspaceStore.FirstLine(assertless, 200), ok: false);
                        }
                    }
                    if (!result.Ok && TestReport.ReopenedWindowNote(ranCommand, result.Text) is { } reopened) runNotes.Add(reopened);
                }
                if (!result.Ok && ToolUsage.Program(ranCommand) is { } program && !ToolUsage.Learned(call).Any()
                    && !ToolUsage.Knows(program, learned))
                {
                    unlearnedFailures[program] = unlearnedFailures.GetValueOrDefault(program) + 1;
                    if (unlearnedFailures[program] >= ToolUsage.FailuresBeforeNote && unlearnedNoted.Add(program))
                    {
                        unlearnedNote = ToolUsage.Note(program, unlearnedFailures[program]);
                        Emit(steps, step, "unlearned", $"{program} failed {unlearnedFailures[program]} times, its usage never read", ok: false);
                    }
                }
                if (!result.Ok && RepeatedFailure.Signature(result.Text) is { } error)
                {
                    sameErrors[error] = sameErrors.GetValueOrDefault(error) + 1;
                    sameErrorNote = RepeatedFailure.Note(error, sameErrors[error]);
                    if (sameErrorNote is not null)
                        Emit(steps, step, "same-error", $"{sameErrors[error]} failed runs: {error}", ok: false);
                }
                if (!result.Ok) lastFailedCommand = ranCommand;
                else if (string.Equals(lastFailedCommand, ranCommand, StringComparison.Ordinal)) lastFailedCommand = null;
                if (TestReport.LooksLikeTestOutput(result.Text))
                {
                    lastTest = (call.Arg("command"), result.Text);
                    lastTestCall = call;
                    uncheckedNote = null;
                    lastUnchecked = [];
                    lastScreenNote = null;
                    var script = Root is null ? null : TestReport.ScriptRun(call.Arg("command"), Root) ?? TestReport.SpecRun(call.Arg("command"), Root);
                    lastTestKey = script ?? call.Arg("command").Trim();
                    if (!testRuns.TryGetValue(lastTestKey, out var runs)) testRuns[lastTestKey] = runs = [];
                    runs.Add(result.Ok);
                    if (Root is not null && script is not null)
                    {
                        var text = File.ReadAllText(script);
                        var found = TestReport.UncheckedPasses(text);
                        lastUnchecked = found.Select(f => f.Text).Where(t => t.Length > 0).ToList();
                        lastScreenNote = TestReport.ScreenBlindNote(script, Root);
                        uncheckedNote = string.Join("\n\n", new[]
                        {
                            TestReport.UncheckedNote(script, Root, found),
                            TestReport.UnfailableNote(script, Root, TestReport.Unfailable(text)),
                            lastScreenNote,
                        }.Where(n => n is not null));
                        if (uncheckedNote.Length == 0) uncheckedNote = null;
                    }
                }
            }
            if (result.Ok && call.Tool == "read_file" && call.Arg("path") is { Length: > 0 } readPath)
                _read.Add(Normalize(readPath));
            if (ToolCatalog.RepeatOf(call.Tool) == RepeatRule.AfterChange)
                lookResults[call.Signature()] = result.Text;

            // A call that arrived without its path: keep how the reply began and ended, so the shape can be seen later.
            var shape = !result.Ok && result.Text.Contains("needs a 'path' argument", StringComparison.Ordinal)
                ? $" · reply shape: {Trim(raw.Replace('\n', ' '), 140)} … {(raw.Length > 200 ? raw[^200..].Replace('\n', ' ') : "")}" : "";
            Emit(steps, step, call.Tool, Summarize(call, result) + shape, result.Ok, stepClock.ElapsedMilliseconds);

            // Tried and answered are counted apart: measured (2026-12-19, PDSA cycle 8, turn A), three searches the service
            // refused were recorded as "web_search 0" — as if none had been made.
            if (!result.NotRun && call.Tool == "web_search") searchTries++;
            if (!result.NotRun && call.Tool == "web_read") readTries++;
            if (result.Ok && !result.NotRun)
            {
                if (call.Tool == "web_search") webSearches++;
                else if (call.Tool == "web_read" || (call.Tool is "browser_open" or "browser_read" && IsRemoteUrl(call.Arg("url"))))
                {
                    webReads++;
                    readSources.Add(call.Arg("url"));
                    readSources.Add(Trim(result.Text, 300));
                }
            }
            if (result.Ok && ToolCatalog.IsFileWrite(call.Tool) && call.Arg("path") is { Length: > 0 } researched)
            {
                if (!firstWriteSeen)
                {
                    firstWriteSeen = true;
                    Emit(steps, step, "research", $"before the first write: web_search tried {searchTries}, answered {webSearches} · web_read tried {readTries}, answered {webReads}", ok: webSearches + webReads > 0);
                }
                if (!handmadeNoted && adoptArea is not null && webSearches + webReads == 0 && searchTries + readTries == 0 && LibraryAdoption.IsPageFile(researched))
                {
                    handmadeNoted = true;
                    runNotes.Add(LibraryAdoption.HandmadeNote(adoptArea, webSearches, webReads));
                    Emit(steps, step, "handmade", $"{adoptArea} needed and a page file written with no research", ok: false);
                }
            }

            var guessNote = call.Tool == "run_command" && call.Arg("command") is { Length: > 0 } ran
                ? GuessNote(ran, CameBackEmpty(result), tried) : null;
            if (!result.Ok && Root is not null && call.Tool == "run_command" && call.Arg("command") is { Length: > 0 } failed
                && WritePrecedent.BlameNote(Root, failed, result.Text, _wrote) is { } blame)
                guessNote = guessNote is null ? blame : guessNote + "\n\n" + blame;
            if (!result.Ok && Root is not null && call.Tool == "run_command"
                && Tools.Cli.ToolLocator.NoteForFailure(result.Text, Tools.Cli.ToolSearch.For(Root)) is { } located)
                guessNote = guessNote is null ? located : guessNote + "\n\n" + located;
            // What a command rendered is looked at, not only measured for length.
            if (result.Ok && Root is not null && call.Tool == "run_command" && call.Arg("command") is { Length: > 0 } rendered
                && Tools.MediaCheck.Note(Root, rendered, DateTime.UtcNow - stepClock.Elapsed) is { } blank)
                guessNote = guessNote is null ? blank : guessNote + "\n\n" + blank;
            // A file its own language cannot parse is said so with the write, not three runs later.
            if (result.Ok && Root is not null && ToolCatalog.IsFileWrite(call.Tool) && call.Arg("path") is { Length: > 0 } checkedPath
                && Tools.WriteCheck.Note(Root, checkedPath) is { } unparsable)
            {
                guessNote = unparsable;
                // The same text again would be the same broken file; let the model send a corrected one.
                // (A "[note]" means the check repaired it itself: nothing to send again.)
                if (unparsable.StartsWith("[check]", StringComparison.Ordinal)) guards.Forget(call);
            }
            // It parses, but a name it shares with its neighbours no longer matches: the page would not load at all.
            else if (result.Ok && Root is not null && ToolCatalog.IsFileWrite(call.Tool) && call.Arg("path") is { Length: > 0 } linkedPath
                && Tools.ModuleLinks.Note(Root, linkedPath) is { } unlinked)
                guessNote = guessNote is null ? unlinked : guessNote + "\n\n" + unlinked;
            // A fix written while a command's failure is the latest news: say what to run next. Measured (2026-12-17,
            // PDSA cycle 4, turn A): the e2e test failed, its import was fixed with edit_file, and the model sent the
            // same edit again instead of running the test — the repeat ended the turn with the fix never tried.
            if (result.Ok && changesExisting && ToolCatalog.IsFileWrite(call.Tool) && lastFailedCommand is { } failedBefore)
            {
                var next = $"[note] `{Trim(failedBefore, 160)}` failed before this change and has not run since — once your fix is " +
                           "complete, run it again to see whether it worked.";
                guessNote = guessNote is null ? next : guessNote + "\n\n" + next;
            }
            if (runNotes.Count > 0)
            {
                var notes = string.Join("\n\n", runNotes);
                guessNote = guessNote is null ? notes : guessNote + "\n\n" + notes;
                runNotes.Clear();
            }
            if (call.Tool == "run_command" && unlearnedNote is { } unlearnedNow)
            {
                guessNote = guessNote is null ? unlearnedNow : guessNote + "\n\n" + unlearnedNow;
                unlearnedNote = null;
                // The usage note says where the cause is to be found; the same-error note would say it twice.
                sameErrorNote = null;
            }
            // A long test written before any test has run: the runner is proven first. Once a turn.
            if (result.Ok && call.Tool == "write_file" && !unprovenNoted && testCommandRuns == 0 && !lookedAtScreen
                && ToolUsage.UnprovenNote(call.Arg("path"), call.Arg("content")) is { } unproven)
            {
                unprovenNoted = true;
                guessNote = guessNote is null ? unproven : guessNote + "\n\n" + unproven;
            }
            if (call.Tool == "run_command" && sameErrorNote is { } sameError)
            {
                guessNote = guessNote is null ? sameError : guessNote + "\n\n" + sameError;
                sameErrorNote = null;
            }
            // A test run whose script passes scenarios by printing PASS with no check: said with the run's result.
            if (call.Tool == "run_command" && uncheckedNote is { } unchecked_)
            {
                guessNote = guessNote is null ? unchecked_ : guessNote + "\n\n" + unchecked_;
                uncheckedNote = null;
            }

            _messages.Add(ChatMessage.Assistant(raw));
            _messages.Add(ChatMessage.User($"[tool:{call.Tool}] {result.Text}" + (guessNote is null ? "" : "\n\n" + guessNote)));
        }

        return Finish(StopReason.MaxSteps, $"step budget ({maxSteps}) exhausted before the model answered", steps, sw);
    }

    /// <summary>
    /// A note when a command has now been run with two or more different quoted
    /// values in the same place — values being tried, not looked up. Measured
    /// (2026-11-07): dv-fetch.cjs --match "Apocalypse Day", then "Apocalypse",
    /// "apocalypse-day", "C2" — one approval each, every one matching nothing —
    /// while the song's own lyrics.md carried the title the site had used.
    /// </summary>
    internal static string? GuessNote(string command, bool empty, Dictionary<string, List<string>> tried)
    {
        // Only tries that found nothing count: the same script run over take 1,
        // take 2, take 3 is work, not guessing.
        if (!empty) return null;
        var quoted = QuotedValue().Replace(command, "\"…\"");
        if (quoted == command) return null;
        // The same script reached by another path is the same command:
        // "node dv-fetch.cjs …" failed, then "node stage-unity/…/dv-fetch.cjs …".
        var shape = ScriptPath().Replace(quoted, m => Path.GetFileName(m.Value));
        // Distinct values, not distinct commands: the same value at a corrected
        // path is a retry of the path, not a new guess.
        var value = string.Join(" ", QuotedValue().Matches(command).Select(m => m.Value));
        if (!tried.TryGetValue(shape, out var values)) tried[shape] = values = [];
        if (!values.Contains(value, StringComparer.Ordinal)) values.Add(value);
        if (values.Count < 2) return null;

        return $"[note] This is try {values.Count} of the same command with different quoted values ({string.Join(" · ", values)}). " +
               "Trying values is guessing. Before running it again, look the value up: read the script's header to see " +
               "what the option matches, then grep this work's own files (its folder, its lyrics, guide, notes and logs) " +
               "for the name, title or id that was actually used, and run it once with that.";
    }

    /// <summary>A result that failed, was declined, or reports an error or an empty find.</summary>
    internal static bool CameBackEmpty(ToolResult result) => !result.Ok || EmptyFind().IsMatch(result.Text);

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:ERR|error|no match\w*|not found|nothing|no such|no results?|0 results)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex EmptyFind();

    [System.Text.RegularExpressions.GeneratedRegex(@"[\w.\-/\\]+\.(?:cjs|mjs|js|py|sh|ps1)\b")]
    private static partial System.Text.RegularExpressions.Regex ScriptPath();

    [System.Text.RegularExpressions.GeneratedRegex("\"[^\"]*\"|'[^']*'")]
    private static partial System.Text.RegularExpressions.Regex QuotedValue();

    private AgentStep Emit(List<AgentStep> steps, int index, string tool, string detail, bool ok, long elapsedMs = 0)
    {
        var step = new AgentStep(index, tool, detail, ok, elapsedMs);
        steps.Add(step);
        StepCompleted?.Invoke(step);
        return step;
    }

    /// <summary>
    /// A reply shaped like a final envelope that the strict parser refused: the
    /// text is pulled out with the same lenient decoder the stream uses, which
    /// tolerates raw newlines and stray quotes inside the string. False for
    /// anything that is not a final envelope, so a broken tool call still gets
    /// the parse nudge rather than being shown as an answer.
    /// </summary>
    internal static bool TryDecodeBrokenFinal(string raw, out string text)
    {
        text = "";
        var trimmed = raw.Trim();
        if (!trimmed.StartsWith('{') || !trimmed.Contains($"\"{ToolCall.FinalTool}\"", StringComparison.Ordinal)) return false;

        var decoder = new FinalAnswerStreamer();
        decoder.Push(trimmed);
        text = decoder.Visible.Trim();
        return text.Length > 0;
    }

    /// <summary>Real tool calls so far — nudges, parse failures and the final do not count.</summary>
    private static int ToolStepsSoFar(List<AgentStep> steps) =>
        steps.Count(s => s.Ok && s.Tool is not ("(unparsed)" or "unwrapped") && s.Tool != ToolCall.FinalTool);

    /// <summary>Below this a bare reply is too short to trust as an answer.</summary>
    public const int ProseAnswerMinChars = 120;

    /// <summary>
    /// Whether an envelope-less reply should be taken as the answer. Once a tool
    /// has run, the model has done its work and prose is what it has to say.
    /// Before that, only a reply long enough to be an answer rather than an
    /// announcement ("Let me search for that") qualifies.
    /// </summary>
    internal static bool LooksLikeAnAnswer(string raw, List<AgentStep> steps)
    {
        var text = raw.Trim();
        if (text.Length == 0) return false;

        // A broken tool call is a broken tool call, never an answer: measured,
        // a write_file whose content had raw newlines was shown to the user as
        // "the answer" — braces, code and all — and the file was never written.
        if (ToolCall.LooksLikeEnvelope(text)) return false;
        if (ToolStepsSoFar(steps) > 0) return true;
        return text.Length >= ProseAnswerMinChars;
    }

    /// <summary>
    /// Files the answer presents as done that are not on disk. The check is
    /// language-neutral on purpose: the claim ("생성했습니다", "created", "done")
    /// is written in whatever language the user speaks, but "css/style.css" is
    /// the same token in every one of them.
    ///
    /// A path is forgiven when this turn wrote it, or when it is already there
    /// — the model may fairly mention a file it read or made earlier. What is
    /// left is a file named in a finished report that nobody ever created.
    /// </summary>
    /// <param name="wrote">Paths written in this turn, workspace-relative.</param>
    /// <param name="touched">Paths this turn read, listed or ran (workspace-relative); forgiven when they exist.</param>
    internal IReadOnlyList<string> MissingFilesNamed(string answer, IReadOnlyCollection<string> wrote,
        IReadOnlyCollection<string>? touched = null)
    {
        var missing = new List<string>();
        foreach (var path in FilePathsIn(answer))
        {
            if (WasWrittenThisTurn(path, wrote)) continue;
            if (Root is null) continue;   // no root, no way to tell an old file from a fictional one
            if (File.Exists(Path.Combine(Root, path))) continue;
            if (ExistsBesideAWrite(Root, path, wrote)) continue;
            if (touched is not null && WasTouchedAndExists(Root, path, touched)) continue;
            // A bare name ("plan.md") that is a file somewhere in the workspace.
            // Measured (2026-11-07): an answer mentioned plan.md and
            // asset_prompts.md (both under songs/x/mv/), was told they were not on
            // disk, and the model rewrote one of them. A bare name cannot say which
            // file it means; it is not evidence of a file that was never made.
            if (!path.Contains('/') && ExistsAnywhere(Root, path)) continue;
            if (!missing.Contains(path)) missing.Add(path);
        }
        return missing;
    }

    /// <summary>
    /// Whether the named path is the tail of a path this turn read, listed or
    /// ran, and that path is on disk. Measured (2026-11-05, music-harness): the
    /// turn read <c>stage-unity/Tools/deevid/dv-gen.cjs</c>, ran it twice
    /// successfully, and reported "dv-gen.cjs 로 생성" — flagged "not on disk",
    /// which bought an apology answer, a ⚠ on a turn that had worked, and an
    /// escalation to the strong model.
    /// </summary>
    private static bool WasTouchedAndExists(string root, string named, IReadOnlyCollection<string> touched)
    {
        foreach (var t in touched)
        {
            // A folder the turn listed or handed to a command: a file named
            // inside it (a command's output, a sibling it saw) counts.
            if (Directory.Exists(Path.Combine(root, t)) && File.Exists(Path.Combine(root, t, named))) return true;

            // A bare name ("plan.md") anywhere a few levels under that folder.
            // Measured (2026-11-07): after `ls -R songs/x`, the answer named
            // plan.md (it is songs/x/mv/plan.md); flagged "not on disk", the model
            // was told to write it and replaced a good plan with a new one.
            if (!named.Contains('/') && Directory.Exists(Path.Combine(root, t)) && ExistsUnder(Path.Combine(root, t), named)) return true;

            if (!string.Equals(t, named, StringComparison.OrdinalIgnoreCase)
                && !t.EndsWith("/" + named, StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(Path.Combine(root, t))) return true;
        }
        return false;
    }

    /// <summary>A file of that name anywhere in the workspace (generated and engine-cache folders skipped, bounded).</summary>
    private static bool ExistsAnywhere(string root, string name)
    {
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((root, 0));
        var seen = 0;
        while (pending.Count > 0 && seen < 30_000)
        {
            var (dir, depth) = pending.Pop();
            try
            {
                if (File.Exists(Path.Combine(dir, name))) return true;
                if (depth >= 6) continue;
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    seen++;
                    if (!WorkspaceProbe.IsExcluded(Path.GetFileName(sub)) && !LocalFileToolbelt.IsEngineCache(dir, sub))
                        pending.Push((sub, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* skip */ }
        }
        return false;
    }

    private static bool ExistsUnder(string dir, string name)
    {
        try
        {
            return Directory.EnumerateFiles(dir, name, new EnumerationOptions
            {
                RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive
            }).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>The head and tail of a reply, on one line, for the log.</summary>
    internal static string Excerpt(string raw, int each = 260)
    {
        var flat = string.Join(' ', raw.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return flat.Length <= each * 2 ? flat : $"{flat[..each]} …[{flat.Length - each * 2:N0} chars]… {flat[^each..]}";
    }

    /// <summary>The paths a successful read/list/find/grep/run call names, for <see cref="WasTouchedAndExists"/>.</summary>
    private static void NoteTouched(ToolCall call, List<string> touched)
    {
        if (call.Tool is "read_file" or "list_files" or "find_files" or "grep"
            && call.Arg("path") is { Length: > 0 } path)
            touched.Add(Normalize(path));
        else if (call.Tool == "run_command" && call.Arg("command") is { Length: > 0 } command)
        {
            touched.AddRange(FilePathsIn(command));
            // Folder arguments too (an output directory) — any relative token with a slash.
            touched.AddRange(command.Split((char[])[' ', '\t', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
                .Where(t => (t.Contains('/') || t.Contains('\\')) && !t.Contains("://") && !Path.IsPathRooted(t))
                .Select(Normalize)
                .Where(t => t.Length > 0));
        }
    }

    /// <summary>
    /// Whether a named path exists next to something this turn wrote — in the
    /// written file's folder or one above it. Measured (2026-11-05,
    /// music-harness): a turn rewrote <c>songs/x/guide.md</c> and reported its
    /// untouched siblings <c>lyrics.md</c> and <c>notes.md</c> by name; both
    /// were on disk, but only <c>root/lyrics.md</c> was checked, so each was
    /// "not on disk" and the model rewrote two good files to satisfy the guard.
    /// </summary>
    private static bool ExistsBesideAWrite(string root, string named, IReadOnlyCollection<string> wrote)
    {
        foreach (var w in wrote)
        {
            var dir = Path.GetDirectoryName(w.Replace('/', Path.DirectorySeparatorChar));
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(root, dir, named))) return true;
                dir = Path.GetDirectoryName(dir);
            }
        }
        return false;
    }

    /// <summary>
    /// Whether a path the answer names was written this turn. Matched by
    /// path-suffix, not exact string: the model routinely reports a file it
    /// wrote at <c>a/b/report.html</c> by its basename <c>report.html</c> (or a
    /// shorter trailing segment), and an exact compare called that real, on-disk
    /// file "missing". Measured (2026-11-04, zero-test): a finished HTML report
    /// written to <c>security-assessment/report/endpoint_enumeration_report.html</c>
    /// was named by its basename in the answer and flagged as not on disk —
    /// which drove an apology, a wasted escalation to the strong model whose own
    /// result was then discarded, and a final answer that denied its own work.
    /// A written path forgives any trailing path segment of it (basename or more).
    /// </summary>
    private static bool WasWrittenThisTurn(string named, IReadOnlyCollection<string> wrote)
    {
        foreach (var w in wrote)
            if (string.Equals(w, named, StringComparison.OrdinalIgnoreCase)
                || w.EndsWith("/" + named, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Workspace-relative file paths mentioned in text: a name with a known source or asset extension.</summary>
    internal static IReadOnlyList<string> FilePathsIn(string text) =>
        FileLike().Matches(text)
            .Select(m => Normalize(m.Value))
            .Where(p => p.Length > 0 && !ProductNames.Contains(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Names that are spelled like a file but are a product. Measured (2026-12-17, PDSA cycle 3): a finished
    /// Tetris answer said "a Node.js static server" and went out with "⚠ not on disk: Node.js", after the
    /// "write every missing file" nudge had already been spent on it.
    /// </summary>
    private static readonly HashSet<string> ProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Node.js", "Next.js", "Nuxt.js", "Vue.js", "React.js", "Express.js", "Three.js", "D3.js", "Chart.js",
        "Socket.io", "Ember.js", "Backbone.js", "Angular.js", "Nest.js", "Deno.js", "Bun.js", "Svelte.js",
        "Moment.js", "Day.js", "Pixi.js", "Phaser.js", "Babylon.js", "Electron.js", "Meteor.js", "Alpine.js",
        "Solid.js", "Preact.js", "Knockout.js", "Ext.js",
    };

    private static string Normalize(string path) =>
        path.Trim().Trim('`', '"', '\'', '(', ')', ',', ';', ':', '.').Replace('\\', '/').TrimStart('.', '/');

    /// <summary>An http(s) URL that is not this machine: a page of the web, not the page being built.</summary>
    private static bool IsRemoteUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !uri.IsLoopback
        && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..(max - 3)] + "...";

    /// <summary>Whether <paramref name="path"/> (relative to <paramref name="root"/>) names a file that exists.</summary>
    private static bool FileExistsAt(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try { return File.Exists(Path.GetFullPath(Path.Combine(root, path))); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Whether the file already is what this write would make it: the whole content for write_file (line endings and
    /// trailing space aside), the replacement in place and the replaced text gone for edit_file.
    /// </summary>
    internal static bool AlreadyOnDisk(string root, ToolCall call)
    {
        try
        {
            var path = Path.GetFullPath(Path.Combine(root, call.Arg("path")));
            if (!File.Exists(path)) return false;
            var text = File.ReadAllText(path).Replace("\r\n", "\n");
            if (call.Tool == "write_file")
                return text.TrimEnd() == call.Arg("content").Replace("\r\n", "\n").TrimEnd();
            if (call.Tool == "edit_file")
            {
                var replacement = call.Arg("new_text").Replace("\r\n", "\n");
                var replaced = call.Arg("old_text").Replace("\r\n", "\n");
                return replacement.Trim().Length > 0 && text.Contains(replacement, StringComparison.Ordinal)
                       && (replaced.Length == 0 || replacement.Contains(replaced, StringComparison.Ordinal) || !text.Contains(replaced, StringComparison.Ordinal));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>The answer to a write sent again whose result is already on disk: nothing changed, and what is next.</summary>
    internal static string NoOpWriteNote(ToolCall call, string? failedCommand, bool building) =>
        $"[note] {call.Arg("path")} is already on disk exactly as this call would leave it — your earlier {call.Tool} of it " +
        "succeeded, so sending it again changes nothing. " +
        (failedCommand is { } failed
            ? $"`{Trim(failed, 160)}` failed before your change and has not run since: run it again now to see whether the change fixed it."
            : building
                ? "Take the design's next step that is not done yet — write its next file with write_file, or run its command."
                : "Go on with the next step, or answer with \"final\".");

    /// <summary>Whether this conversation has read or written the file (a path relative to <see cref="Root"/>).</summary>
    public bool HasSeen(string path) => _read.Contains(Normalize(path)) || _wrote.Contains(Normalize(path));

    // csproj/sln/props/targets/xaml: measured, a claimed WebAutomationTests.csproj
    // passed unseen because the extension was not on this list.
    [GeneratedRegex(@"(?:[\w.\-]+/)*[\w.\-]+\.(?:html?|css|js|mjs|cjs|jsx|ts|tsx|json|py|cs|csproj|sln|slnx|props|targets|xaml|java|kt|go|rs|rb|php|c|cpp|h|hpp|md|txt|ya?ml|toml|sql|sh|ps1|bat)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex FileLike();

    /// <summary>
    /// Whether this turn did any work at all. Only then is a list of files in
    /// the answer a <em>report</em> that can be checked against the disk;
    /// a turn that called no tool is proposing, and a plan naming files that do
    /// not exist yet is exactly what a plan is.
    ///
    /// Writing is not the bar, though it was at first. Measured: a turn ran
    /// <c>Get-ChildItem -Recurse</c>, got back a listing with one file in it,
    /// and answered "이전 턴에서 모든 구성 요소가 성공적으로 작성 및 저장되었습니다" — four
    /// files, one of them a README — adding that it had "confirmed them with a
    /// file system listing". It wrote nothing that turn, so the check was
    /// skipped and the fabrication went out with the evidence in its hand.
    /// </summary>
    private static bool DidAnyWork(List<AgentStep> steps) =>
        steps.Any(s => s.Tool is not (ToolCall.FinalTool or "unwrapped" or "(unparsed)" or "unwritten" or "missing" or "stalled" or "route-overruled"));

    /// <summary>
    /// The request's language, named, when the request is written in a
    /// non-Latin script and the answer contains none of it. Null otherwise —
    /// including for a Latin-script request, where the words would have to be
    /// read to tell English from German, and for answers too short to judge.
    /// </summary>
    internal static string? WrongScript(string request, string answer)
    {
        var (script, share) = DominantScript(request);
        if (script is null || share < 0.3) return null;
        // Code and paths are Latin in every language: count prose only.
        var prose = InlineCode().Replace(FencedBlock().Replace(answer, " "), " ");
        var letters = prose.Count(char.IsLetter);
        if (letters < 40) return null;
        // Not "any letter of the script": measured (2026-11-06), a "재개" turn
        // answered in English prose whose only Hangul was the title 「종말의 그날」,
        // and the check passed it. A Korean answer that quotes English file names
        // stays far above this share.
        return (double)prose.Count(c => ScriptOf(c) == script) / letters >= AnswerScriptShare ? null : script;
    }

    /// <summary>The share of an answer's prose letters that must be in the request's script.</summary>
    internal const double AnswerScriptShare = 0.1;

    [GeneratedRegex(@"```.*?```", RegexOptions.Singleline)]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"`[^`\n]*`")]
    private static partial Regex InlineCode();

    private static (string? Script, double Share) DominantScript(string text)
    {
        var letters = 0;
        var counts = new Dictionary<string, int>();
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (ScriptOf(c) is { } script) counts[script] = counts.GetValueOrDefault(script) + 1;
        }
        if (letters == 0 || counts.Count == 0) return (null, 0);
        var top = counts.MaxBy(kv => kv.Value);
        return (top.Key, (double)top.Value / letters);
    }

    /// <summary>The non-Latin script a letter belongs to, by the name the model is told; null for Latin and the rest.</summary>
    private static string? ScriptOf(char c) => c switch
    {
        >= '가' and <= '힣' or >= 'ᄀ' and <= 'ᇿ' or >= '㄰' and <= '㆏' => "Korean",
        >= '぀' and <= 'ヿ' => "Japanese",
        >= '一' and <= '鿿' => "Chinese",
        >= 'Ѐ' and <= 'ӿ' => "Russian",
        >= '؀' and <= 'ۿ' => "Arabic",
        >= '฀' and <= '๿' => "Thai",
        _ => null
    };

    /// <summary>Fenced code in an answer below this many characters is an illustration, not a deliverable.</summary>
    public const int UnwrittenCodeMinChars = 400;

    /// <summary>
    /// Whether a final answer is showing code it never put on disk: a
    /// substantial fenced block, and not one successful write this turn.
    /// Deliberately language-neutral — the claim itself ("created three files")
    /// is written in whatever language the user speaks, but a code fence is not.
    /// </summary>
    internal static bool ShowsUnwrittenCode(string answer, List<AgentStep> steps)
    {
        if (steps.Any(s => s.Ok && ToolCatalog.IsFileWrite(s.Tool))) return false;
        return FencedChars(answer) >= UnwrittenCodeMinChars;
    }

    /// <summary>Characters inside ``` fences, summed. Zero when the fences are unbalanced.</summary>
    internal static int FencedChars(string text)
    {
        var total = 0;
        var from = text.IndexOf("```", StringComparison.Ordinal);
        while (from >= 0)
        {
            var bodyStart = text.IndexOf('\n', from);
            if (bodyStart < 0) break;
            var close = text.IndexOf("```", bodyStart, StringComparison.Ordinal);
            if (close < 0) break;
            total += close - bodyStart - 1;
            from = text.IndexOf("```", close + 3, StringComparison.Ordinal);
        }
        return total;
    }

    private static string Summarize(ToolCall call, ToolResult result)
    {
        var args = string.Join(" ", call.Args.Select(kv => $"{kv.Key}={kv.Value}"));
        var head = args.Length > 0 ? args : "(no args)";
        return result.Ok ? $"{head} -> {result.Text.Length} chars" : $"{head} -> {result.Text}";
    }

    /// <summary>A tool call in words, for the progress line.</summary>
    private static string Describe(ToolCall call) => call.Tool.ToLowerInvariant() switch
    {
        "web_search" => $"searching the web for \"{call.Arg("query")}\"",
        "web_read" => $"reading {call.Arg("url")}",
        "read_file" => $"reading {call.Arg("path")}",
        "list_files" => $"listing {call.Arg("path", ".")}",
        "find_files" => $"finding {call.Arg("pattern")}",
        "grep" => $"searching files for \"{call.Arg("text")}\"",
        "decide" => $"asking Jev: {call.Arg("question")}",
        _ => call.Tool
    };

    private static AgentRun Finish(StopReason reason, string text, List<AgentStep> steps, Stopwatch sw, string streamed = "")
    {
        sw.Stop();
        return new AgentRun(reason, text, steps, sw.Elapsed, streamed);
    }
}
