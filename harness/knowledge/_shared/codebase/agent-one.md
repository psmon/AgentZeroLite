# agent-one: layout, TUI, smart mode, actors, AOT

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

### `Project/AgentOne` — a standalone CLI agent (`agent-one`), npm-bound

A second, **independent** product in this repo: a cross-platform CLI agent that
publishes as a Native AOT single binary (win-x64 / linux-x64 / osx-arm64 — no
osx-x64 since the Intel macOS runners were retired; ~22 MB with Akka.NET and Kùzu's loader inside, no runtime to install) and ships through npm as
`@webnori/agent-one`. Skeleton borrowed from `C:\code\psmon\CodeScan` — argv
switch in `Program.cs` → `Commands/`, all state under `~/.agent-one/`
(`Services/AppPaths`), `version.txt` MSBuild auto-bump, `packaging/npm/` wrapper
that downloads a release asset and verifies its SHA256. Full guide:
`Project/AgentOne/README.md`.

```bash
dotnet build Project/AgentOne/AgentOne.csproj -c Debug
dotnet test  Project/AgentOne.Tests/AgentOne.Tests.csproj     # headless, cross-platform
Project/AgentOne/bin/Debug/net10.0/agent-one run "hello" --provider echo
dotnet publish Project/AgentOne/AgentOne.csproj -c Release -r win-x64 -o out/win-x64

# Dev shortcut: builds if missing/stale, then runs. Works from any directory.
Project/AgentOne/agent-one.ps1 run "hello" --provider echo
Project/AgentOne/agent-one.ps1 tui
```

`agent-one.ps1` declares **no** PowerShell parameters on purpose — agent-one's
own flags include `-r`, `-p`, `-m` and `-v`, and PowerShell would bind those to
any parameter whose name starts with the same letter (`-r` → `-Rebuild`) before
the binary saw them. It reads `$args` raw and lifts out only `-Rebuild` /
`-NoBuild`. It also pins the version from `version.txt` so the wrapper never
dirties that tracked file, and calls the exe directly (not `Start-Process`)
because the TUI needs the real console.

**It references nothing else in this solution, and nothing references it.** That
is the point, not an oversight: ZeroCommon's agent loop is bound to Akka, EF
Core, LLamaSharp and ONNX with `runtimes/win-x64-*` natives — none of which
survives Native AOT or a non-Windows target. agent-one reimplements the small
part it needs (`Agent/AgentLoop` over `IChatProvider` + `IToolbelt`, one JSON
envelope per turn) so it stays extractable into its own repo. The intended
integration is process-level: launch `agent-one --json` and read one object off
stdout, the way the GUI launches `AgentZeroWearable.exe`.

**Settings TUI** (`agent-one setup`; `tui` and `config tui` are aliases) — a five-step stack
over `~/.agent-one/config.json`: **1. Connection** (provider, baseUrl, apiKeyEnv)
→ **2. Model** → **3. Reasoning** (the slow, strong model hard questions are
escalated to: `reasoningBaseUrl` / `reasoningApiKey` / `reasoningModel`, each
empty meaning "same as the step before"; `AgentConfig.ForReasoning()` derives
the config a provider needs, and `ApiKey.Resolve` honours its `KeySlot`) →
**4. Options** → **5. Smart**. The order is the dependency: you cannot pick a
model until the endpoint and key are right, and the endpoint is what knows which
models exist. **Arriving at step 2 calls `GET {baseUrl}/models`**, which is
deliberately also the health check for step 1 — one request covers base URL,
network and key — so an empty or rejected list is reported as a failure naming
both suspects rather than as an empty picker. `t` sends one real request through
the settings as they stand. `Esc` means "back a step" and only quits from the
first one. Built on **Termina** (`Tui/`), the one TUI measured to survive Native
AOT here — see `Docs/agent-netclaw/README.md`. The rules live in
`Tui/ConfigTuiModel.cs`, a state machine over `ConsoleKeyInfo` with no terminal
in it, so the steps and the key map are unit tested; the Termina page only
projects it. `agent-one setup --selftest` drives the real screen from a scripted
key source — run it by hand in a terminal: with no terminal attached it never
returns (measured on the first release tag: all three build jobs held 30 min),
so the release smoke test is only `--version`, `--help`, one echo `run` and
`session selftest`, under a 3-minute step timeout.

**Smart mode** (`--smart`, or Shift+Tab in chat) asks `IDecisionEngine` (Jev)
two fixed-option questions per turn, in `Agent/SmartRouter` — no planning LLM
call (a planner-generated option set cost 12–15 s and rarely separated; a fixed
one costs 0.3 s). **① Route**, before the loop: web / files / answer directly;
a confident choice is *enforced* — `AgentLoop.RunAsync(…, families)` refuses a
call outside the family rather than merely suggesting, because a small model
treats a suggestion as one option among many — but the enforcement **gives way
to the model asking twice** (`AgentLoopGuards.RefuseFamily`): the first refusal
stands, the second lets every tool through for the rest of the turn and logs a
`route-overruled` step. Measured: "테트리스 웹게임 만들어" in an empty folder routed
`answer_directly` at 0.77, both `write_file` calls were turned away, and the
model then reported three files created with nothing on disk. A refused call is
also un-recorded (`Guards.Forget`) so the retry is insistence, not repetition —
otherwise the repeat nudge intercepts it before the family check ever runs. **② Escalate**, after the
everyday model's draft: the engine sees the request, every tool result, the
draft and *both model names*, and if it says the problem needs more,
`Agent/ReasoningSubtask` hands the same material to the reasoning model (TUI
step 3, `AgentConfig.ForReasoning()`) and its answer goes back into the
everyday model's conversation as `[reasoning:<model>]` for that model to write
the final answer. Requests under `SmartRouter.MinRequestChars` (10) skip the
engine; a route steers only at or above `jevConfidenceFloor`, but escalation
follows the engine's choice alone (a two-option judgement call sat at 0.25 for
a plainly shallow draft — the strong model costs time, not correctness); a
failed engine or unreachable strong model leaves the turn as basic mode would
have run it.
`run` is one turn of the same `ChatSession`, so there is exactly one copy of
this flow.

**Chat has two faces over one pipeline.** `agent-one chat` in a terminal opens a
Termina window (`Tui/ChatTui*`: transcript in a `StreamingTextNode`, input line at
the bottom, mode in the header); piped or with `--plain` it is the line REPL in
`ChatCommand.RunPlainAsync`. Both are renderers over `Agent/ChatSession`, which
owns the loop, smart mode, the pause-for-a-person and the resume. Put a turn
rule in ChatSession, never in a renderer, or the two will drift. The window's
selftest boots it with scripted keys, runs one echo turn, then PageUp, with
**every key queued before the window starts**. Two Termina facts it encodes: a
key pushed into an *idle* `VirtualInputSource` is, under Native AOT, delivered
only when the loop next wakes for something else (2–9 s measured; real console
keys arrive in <100 ms, so only the selftest cares — hence never let the queue
go idle, which works because the echo turn completes inside the Enter
keystroke); and `StreamingTextNode` re-measures a line per cell it draws, so
`Tui/SoftWrap` folds every transcript line to the window width first (one
2,300-char answer line used to freeze the window for 9 s). ChatSession has its
own deterministic tests for pause/resume.

**The conversation runs as AgentZero's Bot / Loop actor pair** (`Actors/`, on
Akka.NET — a 1.6 nightly, `1.6.0-beta20260922000138`, from Akka.NET's feedz.io
feed via `Project/AgentOne/NuGet.config` and its twin in the tests; 1.6 is not
on nuget.org). `AgentBotActor` at `/user/bot` is the gateway: spawns
`AgentLoopActor` (`/user/bot/loop`) lazily, holds the renderer's callbacks
(`SetAgentLoopCallbacks`: progress, result, notice, pause), refuses a second
`StartAgentLoop` while one runs (`TurnRefused`), forwards session commands
(`IAgentSessionCommand`) with the sender kept. `AgentLoopActor` owns one
`ChatSession` — the loop — as Idle ⇄ Running: the turn runs on the pool
(`Task.Run` + `PipeTo`), every session event comes back through the mailbox
as a private internal record before it is told to the parent, cancel is
`_cts.Cancel()` only and the run's own end tips it back to Idle, so there is
exactly one `AgentLoopResult` per start. The vocabulary is AgentZero's
(`Messages.cs` §8 / `harness/knowledge/_shared/agent-architecture.md`):
`AgentLoopProgress` (phase tick: Thinking / Acting with the `AgentStep` /
Generating with the fragment / Done / Error) and `AgentLoopResult` (end of
run, carrying the `AgentRun`) are never reused for each other; agent-one adds
`AgentLoopNotice` (decision / note / title / design / learned) and
`PersonNeeded` → `ResolvePause` for the approval and design-choice pauses
(the session's `Approver`/`Chooser` delegates post the question through the
mailbox from the pool thread and await a TCS). `Actors/AgentGateway` is what
the commands hold: `IAgentSession` — the same events / delegates / commands
as `ChatSession` — implemented as a Tell of `StartAgentLoop` plus a wait for
the one result, and blocking Asks for the session commands. **The bot's
callbacks only enqueue**: one pump task raises the gateway's events in order
on its own thread, and `ChatTuiViewModel` posts every handler to Termina's
loop (`ReactiveViewModel.Post`, once `OnActivated` has wired it) — AgentZero's
rule (the UI registers delegates that marshal; the actor never runs UI code),
learned here the hard way: raised on the bot's thread, the window's first
repaint deadlocked against Termina's loop, the turn never came back and no
key was read again, which the person saw as "blocked during a request".
`ChatTuiOverActorsTests` boots the real headless window over the gateway and
asserts the turn ends with no further key. `ChatSession` implements
`IAgentSession` too, so the TUI selftest and the tests drive it directly.
**Esc pauses a running turn** (`Agent/PauseGate`, asked by `AgentLoop` before
every step — a model mid-answer or a command mid-run cannot be interrupted):
`IAgentSession.Pause()` holds it, and `ResumeAsync(line)` reads the next line
as resume / stop / refine — `SmartRouter.PauseVerdictAsync` (one fixed
question, choice only) with a key, `ChatSession.JudgePauseLine`'s word list
without — then resumes, cancels the turn's own linked token (`_turnCts`, so
a stop ends that turn only), or resumes with the line put in front of the
model as `[the user, mid-turn] …`. Actor messages `PauseAgentLoop` /
`ResumeAgentLoop` → `AgentLoopPaused` / `AgentLoopResumed`; in the window
`ChatEffect.Pause` (Esc while busy) and `ChatTuiModel.Paused` let Enter
through while held. `AgentActorSystem` is the HOCON: Akka's own log lines go to
**stderr** (`StderrLogger`, kept for reflection with `DynamicDependency`),
`exit-clr = off` — the command owns the exit code. **AOT needs
`TrimmerRootAssembly Include="Akka"`**: Akka resolves its provider,
dispatchers and serializers by type name from HOCON; measured, without the
root the published binary dies in `ActorSystem.Create` ("'akka.actor.provider'
is not a valid type name"), with it a thousand Asks take 2 ms and the binary
grows from ~6 MB to ~22 MB. `session selftest` runs the gateway on every
release RID, which is the AOT proof per platform. Tests:
`AgentActorTests` (TestKit: the probe as the loop's parent; the bot's lazy
spawn, refusal and callback isolation; the gateway end to end).
`SessionState` keeps its lock: the counters are touched from the turn's
pool thread, not the actor's.

**Every stdin read goes through `Services/StandardInput`.** `Console.In` decodes
a redirected stream with the console code page, which turns piped Korean into
mojibake. That was fixed once in `run` and then reappeared in `chat`, which is
why there is now one reader instead of a fix per call site.

**The API key never goes in `config.json`.** It lives alone in
`~/.agent-one/credentials.json` (`CredentialStore`), and `ApiKey.Resolve` is the
single place that decides the order: stored key first, then `$apiKeyEnv`. The
`apiKeyEnv` field holds the NAME of a variable and now refuses anything that is
not one — a real incident had a key pasted there, where it silently did nothing
and surfaced only as an unexplained 401. `ConfigStore.Load` flags such a file and
`agent-one auth import` repairs it. `agent-one auth set` reads the key from a
hidden prompt or stdin, never from argv, so it stays out of shell history.

Two things about that selftest: step navigation and the picker are verified
**below** the UI, because arriving at step 2 starts an async listing during which
the screen ignores keys — a scripted walk would race it and fail at random. And
`ConfigTuiModel.StepFields` is the single source of truth for which key belongs
to which step; a test asserts every `AgentConfig.Keys` entry is owned by exactly
one step (with `model` being the Model step itself).

Three things that are easy to break here:

- **AOT means no reflection-based JSON.** Every serialized type is declared in
  `AgentOneJson` (config, indented) or `AgentOneWireJson` (wire / JSONL /
  `--json`, compact), and the csproj sets
  `JsonSerializerIsReflectionEnabledByDefault=false` so a stray
  `JsonSerializer.Serialize(obj, type, options)` is an IL2026/IL3050 **warning at
  build time** instead of a crash that only appears in the published binary.
- **`ToolCatalog` is the single source of truth** for the verbs — the system
  prompt is generated from it, `agent-one tools list` prints it, and
  `ToolCatalogTests` asserts the toolbelt answers every verb in it. Add a verb in
  one place only and the tests fail rather than the model getting confused.
- **`AGENT_ONE_HOME` is a process-wide environment variable**, so every test class
  that relocates it joins the `AgentOneHomeCollection` xUnit collection and they
  run one at a time. Add a class that sets it without joining, and unrelated
  config tests start failing in parallel runs for no visible reason.
- **The Windows AOT link step needs `vswhere.exe` on `PATH`** (
  `C:\Program Files (x86)\Microsoft Visual Studio\Installer`) or a Developer
  prompt; Linux needs `clang` + `zlib1g-dev`. The release workflow
  (`.github/workflows/agent-one-release.yml`, tag `agent-one-v*`) handles both and
  smoke-tests each artifact before it reaches the release page.
