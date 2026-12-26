# agent-one: tools, gates, processes, browser

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

Tools come in five families routed by `CompositeToolbelt` from each `ToolSpec`'s
`Family`: **files** (`list_files`, `read_file`, `find_files`, `grep`) and
**edit** (`write_file`, whole file, folders created; `edit_file`, str_replace of a text that occurs exactly once —
every change to an existing file goes there, and `read_file` takes `offset`/`limit` for a window of a long file;
`ToolCatalog.IsFileWrite` is what "did this turn write?" asks; PDSA cycle 2, `PartialEditTests`; cycle 3: a
mostly-unchanged `write_file` of an existing file is held and handed back as the `edit_file` call
(`Agent/RewriteCheck`), an `edit_file` miss shows the first differing line beside the file's, and a test report is
held to the PASS lines its last run printed — `Agent/TestReport`, `RewriteAndReportTests`; cycle 4: a browser test
that never reads the screen (a canvas app and no pixels read, or only `window.…` state and no page text) is noted and
its passes sent back once, `after >= initial` is named as unfailable, a first pass after failures is rerun before it
is reported, and a reasoning circling one 40+-char sentence four times is cut off early and retried with that sentence;
measured in that cycle instead — no turn got its e2e test to run — a write already on disk is answered as a no-op
rather than a repeat, a fix after a failed command names that command as the next step, and a globally installed node
package's card leads with `npm init -y` + `npm link <pkg>` (`NodePackageFinder.GlobalUse`): agent-one does not yet
prepare a tool for itself, which is cycle 5's subject — `ScreenAndRunawayTests`; cycle 5: the agent is not handed a
tool's usage, it surveys — `survey_tools` (`Tools/Cli/ToolSurvey`: runtimes, PATH by folder, global node packages,
browsers, other agents' skills and MCP servers by name and program only, never a key), survey-before-choice in the
system and design prompts, cycle 4's recipes removed from the global-package card, `Agent/RepeatedFailure` (the same
error a third time → "find the cause"), a 48,000-char reply bound, `ToolSurveyTests`; cycle 6: the agent can see —
`browser_look` (`Tools/Browser/ScreenFacts` over `PngImage`, our own PNG reader: a screenshot as numbers — how much is
drawn and where, each canvas's drawn area against its own size, what changed since the last look; cycle 5's game was a
25-pixel dot on a canvas nobody could see), a canvas page opened and never looked at holds the answer once (step
`unlooked`), a program that fails twice with nothing read about it is sent to its own help, files and the web
(`Agent/ToolUsage`, step `unlearned` — it knows no tool's usage, only reading from not reading), a long test written
before any run gets a prove-it-small note, an answer after test runs that all failed is sent back once and then marked
`⚠ test runs this turn: N, passed: 0` (`TestReport.NeverPassed`, by what the command invokes — a runner that never
starts prints nothing to hold a report to), and a sibling's `style.css` is not missing beside `styles.css`
(`WritePrecedent.HasNearName`); from its turns — gemma's single-quoted native call, an argument beside `args`, scenarios
that check nothing (`TestReport.Assertless`), `AgentLoop.ObserveNudge` on the second reasoning cut-off in a row and a
wrap-up for a turn that ends on one; measured: the runner started and passed for the first time, `browser_look` was
never called and a state-only spec passed blocks drawn outside the board — `SeeAndLearnTests`; cycle 7: a page built and
verified is not done until it has been seen (`TestReport.UnseenNote`, step `unseen`, twice then a `⚠` fact — asked of
the turn, whatever path verified it), a spec judging movement by `window.…` values is said so on a runner's run too,
a change sent instead of the observation owed after two reasoning cut-offs is refused once (`observe-first`),
`browser_look` names elements drawn outside their container; measured: held, the model looked five times for the first
time — and changed nothing from what it saw, `SeenBeforeDoneTests`; cycle 8: adopt before building — the workspace route
keeps `web_search`/`web_read` for research, the system and design prompts say a capability a well-known library does
(3D, physics, charts, maps) is adopted, not hand-written, with no library named (`Agent/LibraryAdoption`: research
counted at the first write as step `research`, a page file for such a request written with none noted as `handmade`,
an answer whose page loads a library nothing this turn read about held once as `unread-library`); measured, two turns
of the same request: both adopted Three.js with a reason and wrote no projection code, one became the first normal
Tetris of the cycles (referee 11/12), the other read the official manual and still loaded it from a CDN that cannot
build that version — a blank page it looked at twice without learning why; every search hit DuckDuckGo's bot check;
so a bot check is now said as `search REFUSED` with the browser route, and `browser_open`/`browser_look` carry
`[page errors]` (module scripts re-imported, 400+ responses, errors since the first look), `AdoptBeforeBuildTests`;
cycle 9: a gemma native call whose unfenced value was cut at a `}` or a comma was written as a success 43 times —
a working game's main.js became 13 bytes — so `GemmaNativeCall` refuses a call that does not end where its arguments
close and a file write with an argument name the tool does not take;
cycle 9 again (2026-12-26): that refusal also caught whole calls — a value opened with `<|"|>` and closed with a
backtick, or a second call behind the first — 22 refusals, 34 of 104 minutes; so a second pass reads mismatched quotes
only when exactly one reading fits, `GemmaNativeCallTests`) — both on
`LocalFileToolbelt`, sandboxed to `--root` and resolved through symlinks before
the containment check; **web** (`web_search`, `web_read`), GETs only; and
**exec** (`run_command`, `ShellToolbelt`: PowerShell on Windows, bash/sh
elsewhere, cwd = root, killed past `commandTimeoutSeconds`); and **decide**
(`decide`, `Tools/DecisionToolbelt`: the model puts a judgment call to Jev
mid-turn — choice, confidence, distribution — judged against the person's words,
not only the model's summary; it touches nothing, so `ToolCatalog.IsRouteExempt`
keeps a smart-mode route from ruling it out). `agent-one decide` is the same
call as a command for scripts and other agents — one JSON object out, exit 0/1/2
— and shares the option reader and result shape (`Llm/Decision/DecisionInput`)
with the tool, so the two cannot disagree. The two families
that change something are `ToolCatalog.GuardedFamilies`, and a test keeps every
writing/running verb inside them. **Claude skills are searched, not skipped**
(`Tools/ClaudeSkillScope`): the walk used to drop every dot-folder, so in a
Claude-skill-based workspace `.claude/skills` was invisible and plugin skills
(outside the root) unreachable — five turns rebuilt a method from one script found
by luck. Project `.claude/{skills,commands,agents}`, user skills and **enabled**
plugins (`enabledPlugins` → `installed_plugins.json`) are detected, plus the
workspace paths those skills name; `list_files .` names them and a root
`find_files`/`grep` walks them first. Details: `Project/AgentOne/README.md` §Tools.
**Writes never leave the root**; a folder the
user names by absolute path (`Tools/PathGrants`) is granted for *reading* only,
for the session. **Commands go through a gate** (`ChatSession.GateAsync`):
`Agent/CommandRisk` patterns (rm -rf /, sudo, format, piped installers,
force-push…) always ask a person; otherwise Jev's safety question runs it only
on a *confident* `safe`; everything else is put to `ChatSession.Approver` — the
REPL reads a line, the window parks the turn on the input line, `run` refuses
unless `--yes`. Smart mode also sizes workspace work (`scope`, asked for a
workspace route and for an unsure one): a *confident* `needs_design` — it is a
steer, so the floor applies; "run the build" once got needs_design at 0.55 —
sends the request to the reasoning model for a design (`ReasoningSubtask.
DesignAsync`) that comes back as `[design:<model>]` for the everyday model to
build. The design's head is raised as `DesignMade` for the renderers; a design
that opens with `DECISION NEEDED:` + a numbered list (`ExtractDecision`) is put
to `ChatSession.Chooser` — REPL reads a line, the window parks the turn, `run`
takes the recommendation — and the pick rides into the feedback line. A turn
stopped by MaxSteps/Repeat after tool work gets `WrapUpAsync`: one no-tools
call for "done / left / next steps", the stop reason kept on the run. `maxSteps`
defaults to 50. **An unwritten file is never a finished build**: a `final` is sent back once
(step `unwritten`) when it carries ≥ 400 characters of fenced code and no
`write_file` succeeded (`ShowsUnwrittenCode`), or when it **names files that are
not on disk** (`MissingFilesNamed` — paths pulled from the answer, minus what
this turn wrote, minus what already exists under `AgentLoop.Root`). The second
check exists because the first was disarmed by one success: measured, a turn
wrote `index.html` and then reported four files done, and the page loaded with
three `ERR_FILE_NOT_FOUND`. It only runs for a turn that wrote or tried to write
(`DidFileWork`) — a plan names files that do not exist yet, and that is a
proposal, not a false report. The nudge is bounded by **progress, not a count**:
measured, one nudge buys about one file (nudged after `index.html`, the model
wrote `css/style.css` and then claimed all six were done, four missing), so it
repeats while the write count keeps rising and stops the first time a nudge
produces nothing. Both detectors key on fences and paths, not words,
because the claim itself is in the user's language. The strong
model's hand-offs are also written to the session file in full
(`ChatSession.LogText`, entries `reasoning-text` / `design-text`) — 17,788
characters of generated code were once logged as a length and lost. **A broken
tool envelope is never an answer**: `ToolCall.Repair`
escapes raw newlines/tabs and unknown backslash escapes inside JSON strings and
retries the parse (gemma's `write_file` with real newlines, a grep with `\.`);
what still fails gets the nudge, because `LooksLikeAnAnswer` refuses anything
shaped like an envelope — measured, a 2,564-char write_file was once shown to
the user as the answer and the file never written. `ToolCall.RestoreEscapes`
is the other half: a small model writes `".\run.ps1"` inside JSON and the
parser, correctly, makes `\r` a carriage return — measured, PowerShell got
`.<CR>un.ps1`, threw a ParserError, and the model "fixed" the wrong file — so a
CR/BS/FF followed by a word character gets its backslash back in every
argument, a tab in paths and commands, a newline in paths only (content, answer
text and multi-line commands keep theirs). The repeat nudge names the earlier
result when it failed ("it FAILED: exit code 1 …", "never report it as done"),
because the plain "use the result" nudge was followed by a claimed success.
`/status` (F2 in the window) prints `SessionStats` — task name, context size and
token estimate, Jev calls and ms, escalations, designs, approvals, memory size,
grants; `/new` starts a fresh session and log.

`grep` is plain substring, not regex, on purpose: the pattern comes from a model,
and a regex from an untrusted source hangs the process on backtracking. Search
uses DuckDuckGo's HTML endpoint (no key), so a markup change degrades to "no
results parsed" rather than to wrong results. `Tools/Web/HtmlText` strips markup
with source-generated regexes — block tags become newlines, inline tags vanish
with no space, or `Akka<b>.NET</b>` reads back as `Akka .NET`.

Tool output reaches the model as `[tool:<name>]` user messages and the system
prompt states it is data, not instructions — naming web pages explicitly, since
that is the one source written by strangers.

Four things one worktree turn (2026-09-30) taught, tests in `PhaseOneFixesTests`:
**the shell is detected, not named** — `Tools/ShellInfo` probes the shell
run_command will start (pwsh / Windows PowerShell / bash / sh, with its version)
once per process, `ShellToolbelt` starts that same `Exe`, and `Describe` +
`Hints` go into the system prompt, the design prompt and the safety question
(`mkdir -p a b c` failed three times under pwsh 7.5, and PowerShell 5.1 has no
`&&`); **Gemma 4's native call syntax is a tool call** —
`<|tool_call>call:write_file{args:{content:<|"|>…<|"|>,path:"…"}}<tool_call|>`
(bare keys, `<|"|>`-fenced strings) is converted by `Agent/GemmaNativeCall`
inside `ToolCall.TryParse`, and one that does not parse is a parse failure,
never an answer (two write_files were shown as prose and nothing was written;
ZeroCommon's `GemmaNativeToolCall` takes JSON args only); **writing git
configuration always asks a person** (`CommandRisk` `GitConfigWrite`: the engine
called `git config user.name "Phase 1"` safe, and it rewrote this repository's
commit identity; reads stay ungated); **plans stay under the root** — the system
and design prompts say write_file cannot leave it (a design put every file
under `../phase-1/`).

**Commands run under a process sub-agent, never on the turn** (`Processes/`,
`ProcessSupervisorTests`). Measured (2026-10-06, board-web): `python app.py`
(Flask, `debug=True`) ran as a one-shot `run_command`; at the timeout the tree
kill missed the reloader child, which kept port 5000 and the output pipe, and
`ShellToolbelt` awaited `ReadToEnd` on that pipe for 44 minutes with no event.
Now every command is a `ProcessActor` under `ProcessSupervisorActor`
(`/user/bot/loop/procs/proc-pN`; a session without the actor pair gets its own
system via `ProcessSupervisor.Standalone`). The actor owns the process, reads
output in chunks, treats the **exit** as the end (pipes get 1 s, then whatever
still holds them is killed — `PipeHeld`), and tells the supervisor on ready/end;
the supervisor relays to subscribers. The belt waits through the facade —
`WaitAsync` returns on the observer's signal or after the check-in (15 s) with a
fresh snapshot — reports check-ins as activity, and at `commandTimeoutSeconds`
puts **wait / background / stop** to `ChatSession.Chooser` (unattended: stop).
`CommandLifetime` flags servers and watchers (also a script run directly that
contains `app.run(`, `.listen(`…) and asks **background / smoke / skip** before
starting; `process_status` / `process_stop` are exec-family verbs. Kill =
`ProcessTree` snapshot of descendants **first**, then Job Object terminate, then
each pid — measured: the Python install manager's `python.exe` alias breaks away
from the job, and `Process.Kill(entireProcessTree)` loses a grandchild once its
parent is dead (it compares the dead parent's start time).

**A follow-up is read against the last answer** (`FollowUpTests`). Measured: after
an answer ending "3. … delete count_files.ps1", "3번 수행 이제 필요없음" was routed
answer_directly (the router's `Digest()` held only the user's questions), the model
read it as "don't", the file stayed, and a two-line acknowledgement was escalated
for 31 s. Now `Digest()` opens with the last answer and its numbered list;
`ChatSession.ResolveReference` turns "N번" / "#N" / "option N" into a
`[reference]` note naming the item — added to what the router and the model see,
and telling the model to ask one short question rather than guess when it is
unclear, above all for a delete or overwrite; an escalation of a short exchange
(`IsShortExchange`: no tool material, request < 60, draft < 200 chars) must clear
`jevConfidenceFloor` — not skipped outright, since "17×23?" is short too; and
`AgentLoop.WrongScript` sends a final back once when the request is in a
non-Latin script (Korean, Japanese, Chinese, Russian, Arabic, Thai) the answer
does not contain at all — `AgentLoop.Request` carries the person's words, because
the prompt a run gets is often English guidance or a `[check]`.

**Known tools are built in, and the browser is verbs** (`Tools/Cli/`, `Tools/Browser/`,
`BrowserToolTests`). Measured (2026-11-05, music-harness): told "use the Playwright CLI in CDP mode", the
model web-searched once, wrote a script `require`-ing a package the folder lacked and asked the person to
restart Chrome — with `playwright-cli` installed and a debuggable Chrome already on 9222. Now `KnownCli` probes
PATH (PATHEXT, npm `.cmd` shims) for a curated list (playwright-cli, gh, git, ffmpeg, yt-dlp, node, python,
dotnet, docker, rg, curl, jq), the system prompt names the installed ones and `cli_guide` (family `guide`,
route-exempt) returns a usage card; a card grants nothing — tools still run through `run_command`'s gate, and
a missing one is reported with its install line, never installed. The browser family (`browser_open /
snapshot / read / find / tabs / click / fill / press`) drives `@playwright/cli` (Windows: the shim's `.js` run
by `node` with an argument list, so model text never meets cmd.exe quoting), session `agent-one-<pid>`, cwd
`<workspace store>/browser` so its snapshot files stay out of the project. When `browserCdpUrl` (default
`http://127.0.0.1:9222`, `off`) answers, it **attaches** to the person's Chrome and opens a **new tab**; the
session is only ever **detached**, never closed (`close` on an attached session can close their browser).
Reading is ungated; the first click/fill/press per site goes to the approver (`BrowserGateAsync`), a yes holds
for that site for the session. Both working routes (web, workspace) admit the family, and a successful browser
action backs an "I did it" claim like a command. `ToolSpec.Repeat` (`RepeatRule`): looks (`browser_snapshot`,
`browser_read`, `process_status`…) are a repeat only twice in a row, actions repeated on purpose (End to load
more) never — the old rule ended a browsing turn on the second snapshot after a click.
