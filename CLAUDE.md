# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.
It is loaded into **every** session, so it holds only rules and an index. Design detail, measurements and
incident history live in `harness/knowledge/` — add new findings there and keep this file under ~15 KB.

## 응답 언어 — 한국어

사용자에게 하는 모든 응답(설명, 진행 보고, 질문, 선택지)은 **한국어**로 작성한다. 코드, 커밋 메시지,
코드 주석, 영문 문서(README.md 등 영문 쪽 짝)는 기존 관례대로 영어를 유지하고, 한국어 문서는 한국어로 쓴다.

## Default host — Avalonia (WPF only when asked)

`Project/AgentZeroAvalonia` is the standard host (since 2026-12-06): every feature, fix and usability change goes
there unless the user explicitly says WPF ("WPF 고쳐", "WPF에도", …). "AgentZero", "the app", "the GUI", "the bot",
"settings" with no host named all mean the Avalonia host.

- **Do not mirror a change into WPF**: `git diff --stat main -- Project/AgentZeroWpf` stays empty unless WPF was
  asked for. Shared logic goes down into `ZeroCommon`.
- A WPF-only feature (the ⏳ rows of `README-Avalonia.md`'s conversion table) is ported on demand, one at a time:
  say it is WPF-only, move its logic to `ZeroCommon` first, then flip its row to ✅.
- WPF stays buildable as the reference build (`release-wpf.yml`, on demand).

## Read before you change — knowledge index

**Before changing or diagnosing one of these areas, read its file** (not all of them). They record measured traps
that the code alone does not explain. Paths are under `harness/knowledge/_shared/codebase/`.

| Area | File |
|---|---|
| Actor topology, Akka shutdown, CLI ↔ GUI IPC, database + secrets, xterm / ConPTY, Mermaid | `platform-internals.md` |
| Agent loop vocabulary and turn budget, terminal-to-terminal relay, bot transcript cards | `agent-loop-and-peers.md` |
| Avalonia: build, terminal, WebView2, split panes, CLI install, debug profiles, MSIX, Linux, releases | `avalonia-host.md` |
| Avalonia: worktree affiliation, session resume, ACTIVE SESSIONS (Claude / Codex / Hermes status), harness experts | `avalonia-agent-state.md` |
| Avalonia: hidden-desktop testing, turn history, plugins, chat capture, Remote, Discord, macOS, MCP; `AgentDeskTest` | `avalonia-features.md` |
| AgentZero Cluster (server / clients, REMOTESPACE) | `cluster.md` |
| Decision AI (Jev, on-device Mica) | `decision-ai.md` |
| Voice out / in, KittenTTS 2, when models load, streaming STT, Cohere Transcribe | `voice-and-models.md` |
| `ZeroWearable`, watch firmware, the watch's file / web / OS tools | `wearable-host.md` |
| `AgentOne`: layout, settings TUI, smart mode, chat, actors, Native AOT | `agent-one.md` |
| `AgentOne`: tools, command gate, skills search, processes, browser | `agent-one-tools.md` |
| `AgentOne`: knowledge graph, PDSA, dashboard, background session, memory / resume | `agent-one-memory-and-sessions.md` |
| `AgentOne`: stalls, claim checks, workspace grounding, e2e lessons | `agent-one-turn-integrity.md` |

Other topics (GUI E2E, stores, code signing, test policy, pitfalls): `harness/knowledge/README.md`.

## Build & test

.NET 10. `ZeroCommon` is `net10.0` and must stay WPF/Win32-free so its headless suite can run.

```bash
# Avalonia host (default)
dotnet build Project/AgentZeroAvalonia/AgentZeroAvalonia.csproj -c Debug
dotnet test  Project/AgentZeroAvalonia.Tests/AgentZeroAvalonia.Tests.csproj        # headless
Project/AgentZeroAvalonia/bin/Debug/net10.0/AgentZeroLite.exe                      # GUI
Project/AgentZeroAvalonia/bin/Debug/net10.0/AgentZeroLite.exe -cli status          # drive the running GUI

# Shared logic — fast, headless; --filter "FullyQualifiedName~ApprovalParserTests" for one class
dotnet test Project/ZeroCommon.Tests/ZeroCommon.Tests.csproj

# WPF reference build (only when WPF is asked for; AgentTest needs a desktop session)
dotnet build Project/AgentZeroWpf/AgentZeroWpf.csproj -c Debug
dotnet test  Project/AgentTest/AgentTest.csproj

# Wearable host
dotnet build Project/ZeroWearable/ZeroWearable.csproj -c Debug
# …then, from Project/ZeroWearable/bin/Debug/net10.0-windows10.0.19041.0 (no GUI, watch or radio needed):
./AgentZeroWearable.exe --brain Cli --provider echo --ask "안녕"   # brain round-trip
./AgentZeroWearable.exe --speak "안녕하세요" --out hello.wav        # TTS → 16 kHz ADPCM
./AgentZeroWearable.exe --hear hello.wav --lang ko                  # …and back through STT
./AgentZeroWearable.exe --no-ble --port 2562                        # full host, network peers only

# agent-one (standalone CLI agent)
dotnet build Project/AgentOne/AgentOne.csproj -c Debug
dotnet test  Project/AgentOne.Tests/AgentOne.Tests.csproj
```

- A WPF **Release** build auto-bumps `Project/version.txt` (one file versions both hosts; release workflows write
  it from the tag).
- Leave the `AgentCLI` build configuration in the csproj; the CLI/GUI split is decided at runtime by `-cli`.
- **Debugging in an IDE**: use an external console (Rider *Use external console*; VS uncheck *Use the standard
  console*; VS Code `"console": "externalTerminal"`), or the ConPTY tabs break. `dotnet run` from a shell is fine.

## Architecture rules

- **Dependencies point at `ZeroCommon`, never back**: `AgentZeroAvalonia`, `AgentZeroWpf` and `ZeroWearable` →
  `ZeroCommon`. Anything without a UI/OS dependency belongs there. WPF references `ZeroWearable` for build order only.
- `AgentOne` and `AgentDeskTest` reference nothing in this solution and nothing references them. Keep it so.
- `ITerminalSession` is the seam between actors and terminals. Actor code never imports UI; it reaches the UI through
  `AgentEventStream` / `SetBotUiCallback`. All messages are in `Project/ZeroCommon/Actors/Messages.cs`.
  `AgentBotActor` is the UI gateway, `AgentLoopActor` is the agent.
- User input in an actor name (workspace, terminal id) goes through `ActorNameSanitizer`.
- `ActorSystemManager.Shutdown()` stays fire-and-forget; blocking on it from the UI thread deadlocks.
- Agent tools: GBNF, `KnownTools` and the prompt in `AgentToolGrammar` move together (`AgentToolCatalogTests`).
  In agent-one, `ToolCatalog` is the single source.
- Migrations live in `Project/ZeroCommon/Data/Migrations/` only, never in `AgentZeroWpf/Data/Migrations/`. Built-in
  `CliDefinition` rows must not be deletable from the UI.
- Every process that reads the settings stores installs a `SecretProtection.Protector` first. Never log or print keys.
- New stores build paths from `AppPaths.DataRoot` / `AppPaths.SharedRoot`, never from `LocalApplicationData`, and not
  before `Main` has applied the profile.
- Never call `Directory.Exists` on a user path from a UI thread: use `PathAvailability.DirectoryExistsFast`.
- `GetConsoleText()` means what is on the screen, not everything the pipe produced.
- Windows-only code is fenced by `OperatingSystem.IsWindows()`. Edition-limited features stay behind their build flags
  (`IncludeDesktopControl`, `IncludeRemote`, `IncludeChatGateway`, `IncludeCluster`, `IncludeWearableHost`) — which
  store edition carries what is a review commitment, so read the area's file first.
- agent-one is Native AOT: no reflection-based JSON (`AgentOneJson` / `AgentOneWireJson`), TUI on Termina, API key
  never in `config.json`.
- `.pen` files are encrypted: use the `pencil` MCP server, never `Read` / `Grep`.

## Testing the GUI

GUI E2E runs follow `harness/knowledge/test-runner/gui-e2e-display.md` and always use the `agent-desk-test` panel,
headless CLI runs too. The user's screen, keyboard and mouse are not taken over unannounced. Discord E2E runs only in
the `zero-test` workspace. Stop the PC wearable host before flashing the watch.

The `-cli` surface is taught by `.claude/skills/agentzero-cli/` (Codex: `codex/prompts/agentzero-cli.md`); both stay
thin pointers to `-cli help agentzero`.

## Documentation pairs — update both languages together

Three READMEs exist in two languages, and a change to one is not done until
the other says the same thing (translated, not summarised):

| English | Korean |
|---|---|
| `README.md` | `README-KR.md` |
| `README-EX.en.md` | `README-EX.md` |
| `README-Avalonia.md` | `README-Avalonia-KR.md` |

`Project/AgentOne/README.md`, `Project/AgentDeskTest/README.md` (`README-KR.md`) and `Docs/wearable-device.md` (`.kr.md`) follow
the same rule where a twin exists. Anchors differ per language — a section
link in the Korean file points at the Korean heading's slug.

## Ancestor reference — AgentWin (Origin)

AgentZeroLite was forked from `D:\Code\AI\AgentWin` (the **Origin** project). When the user mentions *"오리진"*, *"AgentWin"*, *"조상 프로젝트"*, *"the ancestor"*, or asks to *"compare with origin"* / *"오리진이랑 비교"* / *"오리진 참고"*, **read `Docs/agent-origin/` first** instead of crawling the Origin codebase from scratch:

- `Docs/agent-origin/README.md` — Executive summary + adoption priority table (P0~P3)
- `Docs/agent-origin/01-stack-comparison.md` — Per-item spec table (NuGet, csproj, DB, CLI/IPC, build)
- `Docs/agent-origin/02-architecture-comparison.md` — Diagrams + branching rationale (actors, LLM gateway, terminal, harness)
- `Docs/agent-origin/03-adoption-recommendations.md` — Adoption roadmap with cost & trade-offs

These docs are a 2026-04-27 snapshot. If they look stale (e.g. > 6 months) or the user asks about a topic not covered, re-survey `D:\Code\AI\AgentWin` directly and **update the relevant `Docs/agent-origin/*.md` file** so the snapshot stays useful for future sessions.

## Reference projects — read the analysis doc before crawling the clone

External codebases surveyed for adoption. Each has a `Docs/agent-<name>/` doc set;
**read it first**, and re-survey the clone only when the snapshot looks stale or the
topic is not covered — then update the doc so the next session inherits the answer.

| Mentioned as | Doc set | Clone (read-only, never copied into the repo) |
|---|---|---|
| orca, ADE, 병렬 에이전틱 IDE | `Docs/agent-orca/` | `E:\git-other\orca` |
| ADE landscape, 턴 기록, 체크포인트 | `Docs/agent-ade/` (ADE-4 as built: `harness/knowledge/_shared/turn-checkpoints.md`) | — (survey of many tools, no single clone) |
| herdr | `Docs/agent-herdr/` | — |
| netclaw, Termina, TUI, AOT TUI | `Docs/agent-netclaw/` | `C:\code\psmon\research\netclaw` |
| hermes, 게이트웨이, Discord/디스코드 연동 | `Docs/agent-hermes/` | `C:\code\psmon\research\hermes-agent` (NousResearch/hermes-agent; source only — never the installed `%LOCALAPPDATA%\hermes`, which holds credentials) |
| CodeScan (agent-one's skeleton) | — (see `Project/AgentOne/README.md`) | `C:\code\psmon\CodeScan` |
| Jev, TypeSafe, smart mode, System One | `Project/AgentOne/docs/smart-mode-jev.md` | — (hosted API, docs only) |

`C:\code\psmon\research\` is where reference clones for analysis live.

**One finding worth not re-deriving**: `Docs/agent-netclaw/README.md` records a
*measured* result — **Termina 0.16.2 publishes under Native AOT with zero trim
warnings and the published binary actually runs** (5.19 MB probe, headless via
`VirtualInputSource`). Terminal.Gui was not shown to do this: CodeScan ships it
with `-p:TrimMode=""` and a 112 MB non-trimmed binary. So a TUI added to
`Project/AgentOne` uses Termina, not Terminal.Gui. Only win-x64 was measured.
