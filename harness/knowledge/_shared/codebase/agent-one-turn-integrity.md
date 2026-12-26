# agent-one: stalls, claim checks, grounding, e2e lessons

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

**Progress and streaming**: `AgentLoop` raises `ActivityStarted` per turn and
`AnswerDelta` per fragment; `ProgressDisplay` renders a live line on **stderr**
(rewritten in place on a TTY, one plain line per step when redirected) and the
answer streams to **stdout**, so pipes and `--json` are unaffected. Providers
take an optional `onDelta` — the OpenAI one then switches to SSE, and the
accumulated return value stays the truth while deltas are only a preview
(`AgentRun.Unstreamed` is what is left to print). `FinalAnswerStreamer` decodes
the `text` field out of the JSON envelope as it arrives, and deliberately streams
**nothing** for a tool call, because `grep` also has a `text` argument and
printing a search pattern as the answer would be a plausible-looking lie.

**A silent stream is a stall, and a stall is offered again, not dropped.**
`HttpClient.Timeout` stops at the headers when a stream reads them first, so
`StreamAsync` keeps its own idle clock (`timeoutSeconds`, restarted by every
line) — measured: a design call got headers and then nothing, and the chat sat
36 minutes with the socket open. Silence and request timeouts throw
`ChatProviderStalledException`; `AgentLoop.OnStall`, the design pass and the
escalation put **retry** (the same messages, so the step restarts from just
before it stalled) and their alternatives to `ChatSession.Chooser`. The design
never quietly builds without its plan on a stall. Unattended (`run`, a
background session nobody is attached to) the recommendation is retry twice
(`UnattendedStallRetries`), then the last option, so a dead endpoint cannot
retry forever. Tests: `StallRetryTests`.
**A dropped connection is a stall too, and a turn never vanishes** (`ResumeAfterDropTests`). Measured (2026-11-06):
mid-stream, a long MV build's connection dropped after it had written the lore file; the `IOException` escaped
(`StreamAsync` caught only the idle cancel), and the turn ended with no result, no memory, no steps. Now an
`IOException`/`HttpRequestException` while sending or reading is `ChatProviderStalledException { Dropped = true }`,
retried on its own twice (5 s, 20 s; `DroppedRetryDelay`) before `Chooser` is asked; `AgentLoop` turns anything else a
provider throws into `ProviderError` **with the steps so far**; and `ChatSession.Resume` restores a turn with no
successful result as its request + `UnfinishedNote` (why, the tool steps it took, the design's head), so "재개" after a
restart carries on from the first step not done — a short request right after an unfinished turn also gets the build's
repeat allowance. `WrongScript` now counts the request's script as a share of the answer's prose (code and inline
code removed, ≥ 10 %): an English answer whose only Hangul was a title used to pass.

**A report is held against the tool record before anything builds on it.**
Measured (2026-09-29): asked to write and run unit tests, the model called no
tool and reported a created `.csproj` and "tests performed"; the strong model
polished it, and three false facts were learned and fed back as `[graph
memory]`. The file check never ran — a no-tool turn is exempt (a plan names
files that do not exist yet) and `.csproj` was not an extension it knew. Now:
answers taken as prose or decoded from a broken envelope go through the same
final checks as a clean final (they used to return early); files still missing
after the nudges are appended as `⚠ not on disk: …` (a fact, not a verdict — a
path matcher cannot tell "created hello.py" from "runs hello.py"); and in smart
mode `ChatSession.CheckClaimsAsync` asks Jev `SmartRouter.ClaimAsync`
(backed / unbacked_change / unbacked_run) whenever the turn lacks a successful
`write_file` or `run_command`. The verdict counts only where the record agrees
(unbacked_change with a write in hand is ignored). A contradiction gets one
`[check]` correction pass with every tool; if the report still does not hold,
the answer carries `⚠ unverified` and `AgentRun.Unverified` is set — such a turn
is not escalated, not learned from, and is written to memory.md as
`UNVERIFIED`. The reasoning prompt also says only the material shows what was
done. `ChatSession.ChecksClaims` is the test switch beside `UsesGraph` /
`UsesPdsa` — a test that scripts the engine sets all three. Tests:
`ClaimCheckTests`.

**The workspace is read before anything is planned** (`Agent/WorkspaceGuide`, `Agent/WorkspaceProbe`,
`WorkspaceGroundingTests`). Measured (2026-11-06, music-harness): "종말의 그날 1,2 를 통합해 뮤비작성" — agent-one
never opened AGENTS.md (its dispatch table sends "뮤비 만들어" to `harness/engine/mv-forge.md`) nor the todo holding
both episodes' ids, genre and art style; the strong model designed "join two local videos with ffmpeg" for 493 s,
and the turn asked the person to supply the files it had invented. Now: root `AGENTS.md` / `CLAUDE.md` go into every
system prompt (6 000 chars, cut at a heading with the rest's headings listed; an `@AGENTS.md`-only CLAUDE.md is
skipped; re-read on reset) and into the design request (4 000); in smart mode a workspace/unsure route first searches
the request's own words in text files (particle-stripped Korean, IDF-weighted so generic words score nothing, ≤ 6 000
files / 3 s) and hands the best files to the model as `[workspace]` material and to the design, whose prompt forbids
assuming inputs the context does not show; and when the probe found files the turn never read, `HandBackAsync`
(proceeds / hands_back) sends a hand-back answer back once with those files (`ChecksClaims` is its test switch,
`ProbesWorkspace` the probe's). **Analysis → work in one session** is the case this serves: the design pass and the
escalation now get the conversation's last two answers (`EarlierAnswers`, 2 500 chars each) — the design used to get
only `Digest()` (an answer's first line + numbered items; a table has none), so "make the MV from those two episodes"
was designed blind. memory.md keeps an answer as de-marked-up text (`MemoryText`: no `**`/`###`/table rules, cells
joined with " · ", 600 chars) instead of 300 raw characters; the worth-saving option names looked-up facts (titles,
dates, ids, links) as knowledge; an escalated turn keeps the draft's steps (memory said "did: (no tools)" after a
`browser_open`). Session logs are NOT searched automatically — an earlier session is reached by `/resume`. A web turn
(steered web route with page material) escalates only at ≥ 0.95 and never when the draft is ≥ 60 % the pages' own
words (`ShareFromMaterial`) — measured 0.94 / 0.86, the same table back after 169 s / 206 s. Also
`KnownCliTool.PythonModule` finds a pip-only tool (`python -m yt_dlp`); PowerShell hints say a command inside `-and`
needs its own parentheses. Measured on the e2e runs of the same chain: a design-carrying run (`AgentLoop.Building`)
gets 3 repeat nudges that name the next step instead of "use it, or answer with final" (one re-read of a todo ended a
50-step build at step 12 with nothing written); gemma's `key:="…"` / `key="…"` is a string (`GemmaNativeCall` —
PowerShell was handed `="Get-Content AGENTS.md"` three times); the design and system prompts say files are read with
read_file, never Get-Content/cat, and the design stays under ~3 000 characters (a 7 351-char one took 1 002 s).

**A report is held to what the tools examined, and the next step comes from earlier work like it**
(2026-11-07 e2e, music-harness: generate on deevid → review the takes; `ResumeAfterDropTests.cs`). The review step
failed for a day in ways each fix below names: the everyday model ranked six takes from their lengths and the plan,
read its own earlier unmeasured report back as evidence, guessed `--match` values, and handed "upload the mp3s" back.
- **Review claims** — `SmartRouter.UnbackedReview` (judging files/media no tool examined); a listing command
  (`ChatSession.ListsOnly`: Get-ChildItem, ls, Select-Object…) examines nothing, so it no longer backs a review — the
  engine's 0.97 was ignored once because `Get-ChildItem` had succeeded; an unsure `backed` (< floor) yields to an
  unbacked runner-up with ≥ 25 % (`UnsureBackedYields`, measured "backed" at 0.31). The redo is planned by the strong
  model (`PlanRedoAsync`) over `DesignContext`.
- **Precedent** (`Agent/WorkspacePrecedent`) — the work folder's newest siblings that got further (songs/2026-11-05-x
  beside songs/2026-11-07-y): their files, script folders, media, the logs named after them, and **`how:` lines** — the
  lines of their notes/logs that name a script ("받기: `dv-fetch.cjs out 4 --match …`", "측정: `mv/judge-takes.py`").
  Names alone were not enough: the model never opened notes.md. A fresh session takes the work folder from what the
  turn looked at most (`WorkFolderLookedAt`), not only from writes.
- **Hand-back** is asked of every tool-using smart turn (writing + running no longer exempts it: a turn wrote two
  reports, ran ffprobe over nothing and asked for an upload).
- **Commands** — reading a media file that is not on disk is refused before anyone is asked
  (`MissingMediaInputs`; output flags and the last of several media paths are writes); trying a second different
  quoted value of the same command after an empty result gets a note to look the value up instead
  (`AgentLoop.GuessNote`, script path normalised to its name; `CameBackEmpty` counts `ERR`/`no match` text because
  `…; Pop-Location` exits 0).
- **Model limits** — the everyday model's reasoning is also bounded by time (`ThinkingLimitTime` 12 min, strong model
  40 min; gemma at ~15 tok/s sat 34 min under the 60 000-char cap) and the strong model's char cap is 240 000; a bare
  file name found anywhere in the workspace is not "missing" (`ExistsAnywhere` — the false verdict overwrote a Korean
  lyrics.md in English); a broken call in a ```json fence is an envelope, not an answer.
Outcome: agent-one found the download script, fixed its path and reached deevid's history, but never fetched the
takes — the match text it needed (the prompt's first words, recorded in `harness/knowledge/tools/input-types.md`) was
never looked up. Repeated failed turns also poison what comes next: their reports, memory.md and graph facts are read
back as evidence.

**A checkout of its own, tools found before installed, and results checked as they are made**
(2026-11-16 e2e in a music-harness **worktree**: compose → generate on deevid → download → pick → onset →
on-device images → Python composite; tests `GitWorkspaceTests`, `WritePrecedentTests`, `ToolLocatorTests`,
`WriteCheckTests`, `MediaCheckTests`). The workspace was mid-work on a feature branch and agent-one had no notion of
a checkout; each item below is one measured failure of that run.
- **`--worktree <name>`** (`Services/GitWorkspace`): the root is fixed at session start and nothing is written
  outside it, so separation cannot be asked of the model mid-session. The flag creates or reuses
  `<repo>-worktrees/<name>` on branch `agent-one/<name>` from the current commit and works there. Detection reads
  git's own files (no process; a `.git` folder with no HEAD is not a repository — a stray one in a home folder made
  everything under it "a checkout"); the prompt names the branch and whose the main checkout is; a linked worktree
  may **read** the main checkout (git-ignored media and environments stay there). Git-ignored local configuration
  (`.env`, `.env.local`, `.secret`, `.secrets`) is **copied** in when the worktree's own rules ignore it and it is
  small — never through the model: the alternative a model finds is reading the key into its context.
- **Look before installing** (`Tools/Cli/ToolLocator`, a list of `IToolFinder`s meant to grow: PATH, Python
  environments of the workspace / main checkout / user, node packages, the workspace's own scripts; aliases so
  `whisper` finds an installed `faster_whisper`). One search, three users: the `find_tool` verb
  (`agent-one tools find <name>` for a person), the gate — an install of something found is refused before anyone
  is asked, and no install is ever auto-approved — and the note on a "no such module / command" failure.
- **Precedent on disk** (`Agent/WritePrecedent`): a new file named like its siblings is sent back once with the
  newest of them (a guide.md in a format of the model's own beside sixty the generation script parses); a folder the
  root lacks but the tree has further down is pointed out; a work folder short of what most siblings hold is
  `unfinished`; a command that rejects the session's own file answers "fix the file, not the command". The same
  path written again always goes through.
- **Checked as made**: `Tools/WriteCheck` parses a written `.json` here and a `.py`/`.js` with the interpreter
  already present (a script ended `full()"` — the envelope's quote — and was rewritten identically three times);
  `Tools/MediaCheck` samples frames of media a command wrote (a 223 s 1080p video of one flat colour was reported
  as passed on duration and size). No interpreter or ffmpeg means no check, never an install.
  `Tools/ModuleLinks` (2026-12-26) notes a relative import whose name the target no longer exports, in both
  directions: a module rewritten without an export its neighbour used stopped a whole page, each file parsing on
  its own. CommonJS, `export *`, destructured exports and files not written yet are left unmentioned (`ModuleLinksTests`).
- **A program written is a program run**: `Agent/UnrunScript` (2026-12-26) holds the answer, twice at most, when a
  command-line program written this turn was named by no command (a 393-byte stub was reported as the finished e2e tool,
  never run, the playing left as "next steps"). An answer that says it was not run goes out; one that stays silent gets
  the fact appended. Page modules, test specs, configs and modules another written file uses are not programs
  (`UnrunScriptTests`). Node's own modules (`fs`, `path`…) no longer count as libraries to read about.
- **Loop guards corrected**: a successful `write_file` makes earlier commands runnable again
  (`AgentLoopGuards.WorkspaceChanged` — fix-the-file-then-rerun was answered "you already made that call" and ended
  two turns), and a command that ran makes earlier reads and listings new looks (`CommandRan`, 2026-12-16: an e2e
  run rewrote its log with the next error and both re-reads were refused as repeats); `MissingMediaInputs` reads each statement of a chained command on its own (three renames with `;`
  were refused); the hand-back question has a third option, `promises_later` ("next I will analyse and pick" with
  nothing made), with its own order; the everyday model's reasoning budget is 24 000 characters (was 60 000: ten
  minutes per runaway) and a cut-off reply records its last thoughts, an unparsed one its head and tail; a long tool
  call shows "writing a tool call · N chars" instead of reading as a hang; child processes get
  `PYTHONUTF8`/`PYTHONIOENCODING` (a script died in its last `print` under cp949); the prompt carries today's date.
- **`ask --answers <file>`**: a caller with no terminal approves one command at a time by appending lines — `--yes`
  was all or nothing, and a generation that spends credits must not ride on the same yes as a listing.
- Second day (2026-11-17), the same run closed end to end — `out/mv-…-v2.mp4`, 1080p30, the song's full 222.9 s, scenes per the plan with lyrics — but the composite needed three code-level hints from the operator (a zoom argument of 0.0 passed positionally, `cues.json` iterated as a list when it is an object of arrays, a made-up `--dur`). Two more fixes came of it: `WriteCheck` removes a single stray envelope quote when that alone makes the file parse (seven identical rewrites in a row carried it), and the prompt and the runaway retry say not to draft a file in the reasoning (the budget was spent five times drafting a 120-line script there).
- Still open: a blank render is caught, but a render with pictures and **no text**, or one **shorter than its audio**, is not; a pick was justified by duration alone while its report spoke of hook and groove (`backed` at 0.96, since ffprobe had run); and an operator driving `ask` from Git Bash must pass the request on stdin — MSYS rewrites `C:/…` paths inside an argument.

**The strong model plans, the disk checks what it planned, and what the person says is kept** (2026-11-18 e2e,
second cycle, with qwen3.8-27b loaded as the strong model this time: a new song from nothing to
`out/mv-v1-final.mp4`, 1080p30, 183.18 s against the pick's 183.19 s; log
`harness/logs/agentone-observer/2026-11-18-22-00-cycle2-strong-small-music-to-mv.md`). The strong model's designs got the
order of the work right and invented its facts — script options (`dv-fetch.cjs --out --limit`), paths
(`python mv/transcribe.py` at the root), a service (SD-WebUI on 127.0.0.1:7860) — and the everyday model copied them.
- **The gate checks a command against the disk before anyone is asked** (`ChatSession.GateAsync`, all as `GateVerdict.Hold`):
  options a workspace script never spells (`UnknownScriptFlags`, only scripts that spell options literally), a script not on
  disk with its namesakes in the tree (`MissingScripts`), and the first run of a script the conversation has neither read nor
  written, with its header (`UnreadScripts`, once per script). Each statement is resolved from the folder it runs in
  (`StatementsWithCwd`: cd / Set-/Push-/Pop-Location) — both "any folder" and "the root only" were measured wrong. A held call
  is forgotten by the repeat guard on its **first** hold only (`ToolResult.NotRun`): forgetting every hold let one held
  command come back 27 times.
- **What the person says beside a yes or no reaches the model and every later design** (`ApprovalRequest.Note`, set by the
  server, the REPL and the window; `ChatCommand.AnswerNote`; the last eight in `DesignContext`): "n — use --dry first" used
  to arrive as "the user declined", and the next design repeated what had just been declined. `y — …` is a yes.
- **Strong-model calls**: the reasoning slot gets 10 minutes to its first frame (a long design prompt is read before anything
  streams; 120 s cut one at 0 chars); an empty or dropped reply says finish_reason, reasoning size, elapsed and last thoughts;
  a reply that only thought and closed is a runaway retried as one (gemma drafted a whole script in its reasoning, a
  ProviderError ended a 57-step turn).
- Smaller fixes, each measured: a quote inside a JSON string that does not end it is escaped (`"네온 서울"을` in lyrics notes);
  a write refreshes the tree's listings and the written file's reads for the repeat guard; a design-sized job is a build
  even when its design failed; the workspace probe searches 48 of a request's words (the first 10 missed "로컬 이미지 API");
  a URL is not a missing media input; MediaCheck reports a video it cannot read a frame from (an audio-only test clip).
- Still open: the everyday model reuses an earlier song's scripts (judge, compositor) without adapting them, and cannot
  debug its own new scripts — the last two stages took nine operator hints. The strong model is asked to plan, never to
  debug. A redo plan does not see what is already on disk. A long unattended run needs the PC kept awake (Modern Standby
  froze a 6-minute render for 1 h 45 min).
