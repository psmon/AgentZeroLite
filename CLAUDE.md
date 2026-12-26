# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 응답 언어 — 한국어

사용자에게 하는 모든 응답(설명, 진행 보고, 질문, 선택지)은 **한국어**로 작성한다. 코드, 커밋 메시지,
코드 주석, 영문 문서(README.md 등 영문 쪽 짝)는 기존 관례대로 영어를 유지하고, 한국어 문서는 한국어로 쓴다.

## Default host — Avalonia (WPF only when asked)

**The WPF → Avalonia conversion is done (2026-12-06).** `Project/AgentZeroAvalonia` is the standard host: every
feature, fix and usability change goes there unless the user explicitly says to change WPF ("WPF 고쳐", "WPF에도",
…). "AgentZero", "the app", "the GUI", "the bot", "settings" with no host named all mean the Avalonia host. Build,
run and verify against `Project/AgentZeroAvalonia` (`bin/Debug/net10.0/AgentZeroLite.exe`, `-cli` over the pipe)
and its headless suite `Project/AgentZeroAvalonia.Tests`; the WPF commands below are for the reference build.

- **Do not mirror a change into WPF** and do not keep the two hosts in step by default — `git diff --stat main --
  Project/AgentZeroWpf` stays empty unless WPF was asked for. Shared logic still goes down into `ZeroCommon`.
- **What WPF still has and Avalonia does not is brought over on demand, one at a time** — the ⏳ rows of
  `README-Avalonia.md`'s conversion table (Browser page, Vision / Music / Note / Document
  pages, AgentBot skills + slash autocomplete, answer TTS / barge-in, the OUTPUT / LOG / NOTE bottom tabs, …).
  When a request needs one of them, say it is a WPF-only feature, port it (logic down to `ZeroCommon` first),
  and flip its row to ✅.
- WPF stays buildable and is still released on demand (`release-wpf.yml`) as the reference build; it is no longer
  where features are tried first.

## Build & test

Target framework is **.NET 10** (preview). The WPF host is `net10.0-windows`; shared logic (`ZeroCommon`) is `net10.0` and must remain WPF/Win32-free so its headless xUnit suite can run. The wearable host (`ZeroWearable`) is the one exception: `net10.0-windows10.0.19041.0`, because the BLE central is WinRT.

```bash
# Build the WPF app (pulls ZeroCommon + ZeroWearable via ProjectReference)
dotnet build Project/AgentZeroWpf/AgentZeroWpf.csproj -c Debug

# Build just the wearable host (the smartwatch's BLE/actor process)
dotnet build Project/ZeroWearable/ZeroWearable.csproj -c Debug

# Release build — auto-bumps Project/version.txt (patch+1, 9→minor+1) in a post-build target.
# That one file versions both hosts (it lived in Project/AgentZeroWpf/ until Avalonia became
# the official host); the release workflows write it from the tag.
dotnet build Project/AgentZeroWpf/AgentZeroWpf.csproj -c Release

# Headless tests — fast, no desktop session needed
dotnet test Project/ZeroCommon.Tests/ZeroCommon.Tests.csproj

# WPF-dependent tests (actors, ConPTY session, approval parser) — needs desktop session
dotnet test Project/AgentTest/AgentTest.csproj

# Run a single test
dotnet test Project/ZeroCommon.Tests/ZeroCommon.Tests.csproj --filter "FullyQualifiedName~ApprovalParserTests.ParsesBashPrompt"

# Launch the GUI
Project/AgentZeroWpf/bin/Debug/net10.0-windows/AgentZeroLite.exe

# Drive a running GUI from any shell (exe double-dispatches on `-cli`)
Project/AgentZeroWpf/bin/Release/net10.0-windows/AgentZeroLite.exe -cli status

# Wearable host on its own — no GUI, no watch, no radio needed
cd Project/ZeroWearable/bin/Debug/net10.0-windows10.0.19041.0
./AgentZeroWearable.exe --brain Cli --provider echo --ask "안녕"   # brain round-trip
./AgentZeroWearable.exe --speak "안녕하세요" --out hello.wav        # TTS → 16 kHz ADPCM
./AgentZeroWearable.exe --hear hello.wav --lang ko                  # …and back through STT
./AgentZeroWearable.exe --no-ble --port 2562                        # full host, network peers only
```

There is a third build configuration `AgentCLI` declared alongside Debug/Release — leave it in the csproj even though the runtime CLI/GUI split is decided inside `App.OnStartup` by checking `-cli` in args, not by configuration.

## ⚠️ IDE debugging — disable integrated terminal attachment

The app hosts real ConPTY terminals inside WPF tabs. If the IDE attaches its own console to the process's stdio, it intercepts the console events ConPTY needs to own and tabs either refuse to start or render garbled output.

- **Rider**: Run/Debug config → *Use external console = ON*
- **Visual Studio**: Debug properties → uncheck *Use the standard console* / *Redirect standard output*
- **VS Code**: `launch.json` → `"console": "externalTerminal"` (not `internalConsole`)

`dotnet run` from a shell works because it doesn't steal stdio.

## Architecture

Three C# projects with a strict dependency rule: **`AgentZeroWpf → ZeroCommon` and `ZeroWearable → ZeroCommon`, never reversed.** Anything that doesn't need WPF/Win32 APIs belongs in `ZeroCommon` so it stays testable headlessly — and so the wearable host can reuse it. `AgentZeroWpf` references `ZeroWearable` for build order only (`ReferenceOutputAssembly=false`); it launches that exe, it does not link it. `AgentTest` references both; `ZeroCommon.Tests` references only `ZeroCommon`.

### Single exe, two modes
`AgentZeroLite.exe` is a WinExe (assembly name set in `AgentZeroWpf.csproj`; project/namespace stay `AgentZeroWpf.*`). In `App.OnStartup` (`Project/AgentZeroWpf/App.xaml.cs`):
- If args contain `-cli`, `CliHandler.Run` takes over, calls `Environment.Exit`, and the WPF message loop never starts.
- Otherwise a named mutex `Local\AgentZeroLite.SingleInstance` guards single-instance GUI, then `ActorSystemManager.Initialize()` builds the Akka system before `MainWindow` shows.

### Actor topology (Akka.NET)
All message types live in one file: `Project/ZeroCommon/Actors/Messages.cs`. The hierarchy is:

```
/user/stage                       StageActor      — supervisor + message broker
    /bot                          AgentBotActor   — UI gateway: chat/key mode, peer routing,
                                                    intro tracking. Spawns AgentLoopActor lazily.
        /loop                     AgentLoopActor  — THE agent: owns one IAgentLoop, drives
                                                    Idle→Thinking→Generating→Acting→Done FSM.
    /ws-<name>                    WorkspaceActor  — one per workspace (folder)
        /term-<id>                TerminalActor   — wraps one ITerminalSession
```

`ITerminalSession` (`Project/ZeroCommon/Services/ITerminalSession.cs`) is the seam between actors (logic, testable) and `ConPtyTerminalSession` (WPF-side, in `AgentZeroWpf/Services/`). Actor-layer code must not import WPF; if you need to reach the UI, go through `AgentEventStream` / `SetBotUiCallback`.

**Agent vocabulary (M0013)** — the agent loop layer (`Project/ZeroCommon/Llm/Tools/`) uses canonical "agent loop" naming aligned with the Anthropic *Building effective agents* post + Claude Agent SDK: `IAgentLoop` (backend-agnostic contract), `LocalAgentLoop` / `ExternalAgentLoop` (LLamaSharp+GBNF / OpenAI-compat REST), `IAgentToolbelt` (side-effect surface), `AgentLoopRun` (one RunAsync result), `AgentLoopGuards` (repeat / hard-stop / transient-retry defenses). The actor wraps one `IAgentLoop` per session — **`AgentBotActor` is the UI gateway, `AgentLoopActor` is the agent**. Full vocabulary table at `harness/knowledge/_shared/agent-architecture.md`.

**The tool chain's turn budget is a setting, in both hosts** — `LlmRuntimeSettings.AgentLoopMaxTurns`
(default 12, clamped 1–200 by `ResolveAgentLoopMaxTurns`) reaches the loop as
`AgentLoopOptions.MaxIterations`. Each host's `OptionsFactory` (WPF `AgentBotWindow`, Avalonia
`AgentLoopWiring`) used to pass only the per-turn token cap and the temperature, so the budget was a
constant nobody could reach and a long job could only end in "max iterations (12) reached without
'done'". One turn is one model call plus the tool it asks for — a relay through another terminal
(send + wait + read) spends three on its own, which is why the default is 12 rather than a handful.
The stored default deliberately equals `AgentLoopOptions`' own and a test pins the two together, so a
settings file written before the field existed behaves exactly as it did. The screens are
Settings → LLM → *AIMODE Turns* (WPF) and Settings → LLM → *AGENT LOOP (AI MODE)* (Avalonia); both
clamp through the settings object rather than repeating the bounds. The wearable host still runs the
loop at its default — `wearable-settings.json` has no such key.

**Two terminal agents talking through the bot** (measured 2026-11-24, Codex × Hermes in one workspace: the
conversation never started). Five things were wrong and each has a name now; tests in `PeerRelayTests`:

- **Enter after the echo, not after 50 ms** (`Services/TerminalSubmit`, used by both hosts' `WriteAndSubmit` and
  `WriteAndEnter`). A
  pseudo-console hands text over as key events and Codex draws a fast run only when it ends — 278 characters after
  346 ms, 1,239 after 999 ms, 3,079 after 3,202 ms — so the CR that followed the 1,394-character handshake was a line
  break in its composer and the message sat there unsent. The Enter waits for a floor of 1.2 ms a character, for
  something drawn since the write (paste-sized text only) and for 250 ms with nothing drawn. "Drawn" excludes escape
  sequences: Codex sends an empty `ESC[?2026h ESC[?2026l` frame every 100 ms, so raw output length never settles.
- **A peer's reply that arrives mid-run is not lost** (`Llm/Tools/PeerSignalInbox`, owned by `AgentBotActor`). It
  used to become a second `StartAgentLoop`, which a Running loop ignores. Now the loop's `wait` tool returns early
  with `peer_signals`, and what the run never took starts the next cycle when its result comes back (only after a run
  that ended well). `AgentLoopOptions.WaitForPeerSignals` is null for loops with no peer channel (the watch).
- **`--from` is the sender** (`Actors/PeerEnvelope`, both hosts). `DONE(Codex, …) --from Hermes` is Hermes speaking
  *to* Codex; reading the first word as the sender made the bot relay Hermes' words back to Hermes. The name inside
  the envelope counts only without `--from`.
- **The handshake names this GUI's exe by absolute path** (`Actors/PeerHandshake`, one text for both hosts). A bare
  `AgentZeroLite.exe` is resolved by whoever runs it, and Codex runs commands in its shared app-server daemon, whose
  PATH is not the tab's — with a Debug build beside the installed one the reply would reach the other window. The
  exe decides the pipe, so the path decides the window.
- **`read_terminal` is the screen** (both hosts' tool hosts, `Services/TerminalScreenText`): the raw tail of a TUI is the same reply redrawn
  three times with its spaces gone. And `Agents/PeerCliFault` adds a note when that screen shows the agent cannot run
  commands at all (Codex: `helper_sandbox_lock_failed` — its daemon cannot re-ACL `~/.codex/.sandbox-bin`; a fault
  of that installation), so the bot reads that peer from the screen instead of waiting for a callback.

`AgentLoopGuards` clears its wait / read_terminal repeat counts after a successful send (a relay's 4th `wait(20)`
was blocked as a repeat), the prompt has a PEER-TO-PEER section (`AgentToolGrammar`), and `-cli terminal-rename
<g> <t> <name>` (Avalonia) renames a tab — the title is the peer name and the `--from` identity. Not done: `wait`
does not end when a screen-only peer finishes its turn, so that side is polled.

**The bot transcript is components, not text** (`Agents/BotCards`, after A2UI — https://a2ui.org: the agent's
output is data from a small fixed catalog, the host draws each node natively). The pane used to print a tool's
arguments and result as the JSON they travelled in, 10–12 px, a line as wide as the window. The catalog is four
nodes — `BotText` (body / heading / caption / code / quote), `BotField`, `BotList`, `BotDivider` — built by
`BotMarkdown.Parse` (a model's answer), `BotJson.ToNodes` (any tool's arguments or result: scalars → fields, arrays
→ lists of one-line summaries, long strings → paragraphs; MCP tools need no template of their own) and
`BotScreen.Summary` (a terminal read, folded). Avalonia's `ChatItem` builds its `Nodes` / `DetailNodes` in the
constructor and `AgentBotView.axaml` has one `DataTemplate` per node type; `Text` / `Detail` stay as the source
strings (tests assert on them). A result opens by default when it failed or is ≤ 6 rows. Two things under it:
`TerminalReadResult.Normalize` — both loops wrapped the host's own `{ok,…,text}` envelope as the `text` of another,
so the model and the pane got JSON inside a JSON string with every line break a literal `\n`; and the view model
must hand `BotJson` whole JSON (a 160-character prefix does not parse). WPF's bot window is not converted.

Actor names sometimes contain user input (workspace names, terminal IDs). Route them through `ActorNameSanitizer` before constructing paths — Akka rejects characters like `/`, `:`, spaces.

### Akka shutdown quirk
`ActorSystemManager.Shutdown()` is fire-and-forget by design. Previously `ShutdownAsync().GetAwaiter().GetResult()` on the UI thread deadlocked the `synchronized-dispatcher` (which needs to post back to the UI thread), leaving the process alive and the single-instance mutex held. The Akka config sets `coordinated-shutdown.exit-clr = on` so CLR termination happens from the shutdown phases, not from user code.

### CLI ↔ GUI IPC
`AgentZeroLite.exe -cli <cmd>` talks to the running GUI over `WM_COPYDATA` with marker `0x414C "AL"` (send side in `CliHandler.cs`, receive in `CliTerminalIpcHelper.cs` / `MainWindow`). The GUI writes JSON responses to named memory-mapped files with the `AgentZeroLite_*` prefix; the CLI side polls (default 5s timeout; `--no-wait` skips the wait entirely). Helper wrapper: `Project/AgentZeroWpf/AgentZeroLite.ps1` (launches with `-NoNewWindow -Wait` to make stdio visible).

The `web` command group (M0032, `Services/Browser/WebCliCommands.cs`) is the one group whose GUI handler answers **asynchronously** (a navigation takes seconds and WndProc must return at once). Two guards keep the polling CLI honest: `HandleWebCommand` clears its MMF synchronously before the work starts, and the reply echoes the request's `req` id, which the CLI insists on. Default `--timeout` for the group is 45 s.

### CLI test skills (agent-facing usage guides)
`.claude/skills/agentzero-cli/` is a **guide-level skill authored to exercise the `-cli` surface** — it teaches an agent to locate the exe (the running GUI's own exe first — each exe reaches only its own kind of GUI, a Debug Avalonia build only a Debug GUI — then the Avalonia Debug build, then installed / Store, then the WPF reference build; the command map marks which verbs each host has), invoke it on Windows (WinExe → `Start-Process -NoNewWindow -Wait` or the `.ps1` wrapper), drive terminal tabs, run the handshake / `DONE()` reverse channel and two-terminal discussion loop, and use the native `os` control verbs. It's a testing/dev aid, not product code; `dotnet` builds ignore it. `scripts/find-cli.ps1` resolves the exe by priority; `references/` holds the full command + interaction detail. `codex/prompts/agentzero-cli.md` is the project-bundled Codex analog (Codex has no `skills/` auto-discovery — copy/symlink it into `~/.codex/prompts/` to get `/agentzero-cli`). Both stay thin pointers to `-cli help agentzero` so they can't drift from the binary. Official plugin packaging is tracked separately.

### Wearable host (M0031) — a second process on purpose

`Project/ZeroWearable` (`AgentZeroWearable.exe`) owns the smartwatch's single BLE link and
serves its three apps at once: **AskBot** as a real Akka remoting peer (PDUs tunnelled over
BLE by `BleTunnel`), **Chat** over the older line protocol (`BleChatProxy` turns it into
messages for the same `ChatActor`), and the **Claude HUD** over `POST /status` · `/event`
on :8765. Ported from `D:\…\Arduino\project\samples\akka\host\AkkaHost`.

**The watch firmware lives here too: `Project/ZeroWearableDevice`** (ESP-IDF, not .NET — no
project references it and `dotnet` never builds it). Imported from psmon/Arduino
(`claude_hud_amoled` + `akka/cpp` src/include) with only what the AMOLED-1.75C needs; its
`PROTOCOL.md` is the wire contract and its README describes the board. Three rules:
- **It reuses the installed toolchain and installs nothing**: `firmware/idf-env.ps1` points at
  `C:\esp\v5.5.5` (ESP-IDF 5.5.5) and `C:\esp\ws-amoled-175c` (`brookesia_core`), and
  `managed_components/`, `dependencies.lock`, `sdkconfig` were copied locally and are git-ignored —
  the first build here fetched nothing.
- **Chat and the Claude HUD are build options, off in `sdkconfig.defaults`** (`CONFIG_WATCH_APP_CHAT`,
  `CONFIG_WATCH_APP_CLAUDE_HUD`): off means the app is not registered, so its `init()` never runs.
  Both components still compile — AskBot needs the HUD component's BLE transport, font and device
  code; Settings and the BOOT button need the Chat core. Measured: free internal DMA heap at
  AskBot's start went from 98,223 B to 163,427 B.
- Stop the PC host before flashing (Wearable page → Stop).

It is a separate exe for exactly one reason: `Windows.Devices.Bluetooth` needs a
Windows-SDK TFM, and moving `AgentZeroLite.exe` off `net10.0-windows` would move the bin
path that CLAUDE.md, the `agentzero-cli` skill, `Docs/scripts/launch-self-smoke.ps1` and the
installer all quote. The GUI starts/stops it from the **Wearable** activity-bar entry
(`WearablePagePanel` → `Services/Wearable/WearableHostProcess`) and streams its stdout into
the panel; `[host/ready]` is the line that means the radio is up.
The Avalonia host has the same page (⌚, Windows only) over `ZeroCommon/Wearable/WearableHostLauncher` +
`WearableDiagnostics` — the WPF classes moved down under new names so WPF files importing both
namespaces stay unambiguous — and its Settings → Voice edits the voice/ear the host reads
(`Voice/PortableVoiceRuntime`, `WhisperNetStt`, `WavPcm`). Its csproj builds and ships `wearable\` on
Windows only; the Store MSIX leaves it out (`-p:IncludeWearableHost=false`) until BLE in the package
has been through certification.

**Where an answer is spoken is the watch's choice, per request.** AskBot's pill cycles off -> watch -> PC
and every `text` / `voice` request carries `"out":"off|watch|pc"` beside the old `"tts"` bool (still
sent, so an older host reads PC as text only). `ChatActor.ReadOutput` decides; "pc" synthesizes at the
model's full rate (`WearableVoice.SynthesizeWav`) and plays on this machine through `PcSpeaker` (winmm,
SND_ASYNC so a newer question or `cancel` stops it). The host advertises `"pcOut":true` in `hostinfo`; the
watch offers PC only then. `AgentZeroWearable.exe --speak "…" --pc` plays the same path without a watch.
Wire contract: `Project/ZeroWearableDevice/PROTOCOL.md` ("Where the answer is spoken").

**Nothing model-shaped is configured twice.** The host reads AgentZero's own stores and
loads the bundles the app already installed:

| What | Comes from | Reused type |
|------|-----------|-------------|
| Voice | Settings → Voice (Supertonic or KittenTTS 2) | `IVoiceEngine` (`VoiceEngines.Create`) — the sample's 466-line copy and the host's per-engine copies were dropped |
| Ear | Settings → Voice (WhisperLocal or CohereTranscribe) | `WhisperModelStore` + Whisper.net, incl. the Vulkan→CPU probe; or `CohereTranscribeStt` (ONNX, CPU) |
| Brain | Settings → LLM | `IAgentLoop` (`LocalAgentLoop` / `ExternalAgentLoop`) over `WearableToolbelt` |

**One voice interface for the desktop and the watch** (`Voice/IVoiceEngine`): `VoiceEngines.Create(settings)` gives
`SupertonicVoiceEngine` or `KittenTts2VoiceEngine` — raw samples + rate, lazy model load,
voices, default voice/language. The wearable's `WearableVoice` is now only the 16 kHz ADPCM framing around it, the
desktop wraps the same engine as an `ITextToSpeech` (`VoiceEngineTts`, used by `PortableVoiceRuntime` for
KittenTTS 2), and `WearableDiagnostics` asks it too. A new on-device voice is one engine class.

**When models load** (`Models/ModelResidency`, one place for every host): **on use** always — an engine loads on
its first request and keeps the model; **on Save** (Settings → Voice) the chosen voice and ear load in the background
and the replaced voice is freed (`VoiceEngines.ReleaseAllExcept`); **at startup** only per kind and only when switched
on — `ModelPreloadSettings` in `model-preload.json` (`LocalLlm`, `VoiceOut`, `VoiceIn`, all **off by default**: the
LLM and KittenTTS 2 cost GB each), run on the pool after the main window's `Opened`, never awaited. Voice models are
held **once per process** (static caches in `SupertonicVoiceEngine` / `KittenTts2VoiceEngine`; the engine object is
cheap and its Dispose keeps the model): measured, the Voice tab built and disposed an engine per click, so every
KittenTTS 2 test paid its ~13 s load. AI mode no longer needs Settings → LLM → Load: with the Local backend and no
model loaded, `AgentLoopWiring` returns a `DeferredAgentLoop` that loads it (`EnsureLocalLlmAsync`, single-flight,
not cancellable by one caller) inside the first turn on the pool. The wearable host warms its voice on start, like
its ear (it runs only while the watch is in use). Whisper's factory was already process-wide; the Plugins page's
models (AST, Florence-2, Sherpa) already load on first use per page.

**KittenTTS 2** (`TtsProviderNames.KittenTts2`, ZeroCommon `Voice/KittenTts2/`; Windows) is KittenML's 1.7 B speech
LM, multilingual incl. Korean, on the app's **own** runtimes — researched in `E:\lib\kittentts2-onnx` (README there
has every measurement). The LM is a standard Q8_0 GGUF on the bundled llama.cpp (Vulkan, ~28 audio tok/s on a Radeon
8060S; real time is ~24.5), fed **embeddings** (`LLamaBatchEmbeddings`) because position 0 is the speaker
(`spk_proj`), not a token; the decoder is ResembleAI's chatterbox-turbo ONNX on CPU ORT. Things measured the hard way
and encoded: the residual stream reaches 2.9e6 (fp16 overflows), so the bundle carries it at alpha = 1/256 (inputs,
v_proj, up_proj ×alpha, eps ×alpha², exact) and every input row is scaled; the repository's own GGUF is a forked quant
type (43) stock llama.cpp cannot read; llama.cpp can be loaded once per process, so `LlamaSharpLocalLlm.EnsureNative`
is shared and says whether the LM got Vulkan or the CPU natives the local LLM picked first. Text goes through
kittenml's normalization — `Voice/KittenTts2/TextNorm` is a C# port of kitten_text_processing's FST runtime
(identical to Python on 78/78 texts, `KittenTts2Tests` keeps it so with the grammars in `ZeroCommon.Tests/Voice/
KittenTts2Data`) — and it is the **en** grammar for every language, as served: it drops some Korean spaces on purpose
and leaves digits in Korean as digits (the model may misread "3시"). The bundle (`KittenTts2ModelStore`,
`%LOCALAPPDATA%\AgentZeroLite\models\kittentts2\kittentts2-agentzero-v1`, ~3.3 GB, `manifest.json` with sizes and
SHA-256) is **downloaded from AgentZero's own GitHub Release `model-kittentts2-v1`** (`KittenTts2ModelDownloader`:
prerelease, not Latest, a tag no workflow matches; assets are the bundle paths with `/` → `.`; resumes a `.part` with a
Range request, installs a file only when its hash matches, writes the manifest last) — the direct-URL pattern of
every other model, but the first one AgentZero hosts itself, because the converted bundle exists nowhere upstream. A
OneDrive share was tried first: its link refuses non-browser clients (401/403). Install from a folder
(`KittenTts2ModelInstaller`) stays as the offline path. Settings → Voice → KittenTTS 2 → Download / Install, or
`AgentZeroWearable.exe --download-kitten2` / `--install-kitten2 <folder>`. It is a derivative of Stellon Labs
materials, publicly released with its NOTICE and licenses. **Device** (`VoiceSettings.Kitten2Device`, Settings → Voice → Device:
Auto / GPU / CPU; `--kitten2-device`): Auto = GPU when a Vulkan device exists. CPU still loads the **Vulkan** natives
when a device exists and offloads no layers, because the CPU-only natives would lock the GUI's local LLM off the GPU for
the rest of the process; the CPU-only natives are for machines without a Vulkan device. A failed GPU load falls back to
the CPU; `Synthesizer.Device` says where it ran and why. Measured (Radeon 8060S, ~6 s of Korean): GPU ~11 s, CPU ~20 s
after a ~13 s load. The decoder is CPU either way, and **fp32**: in ORT 1.23.2 the fp16 graph took ~7 s for ~6 s of speech, fp32
~4 s (bundle v1 swapped it; the downloader fetches only changed files and removes ones the manifest dropped). Publishing it
failed: single uploads of 100 MB+ were cut mid-stream ("tls: bad record MAC", six tries) while 40 MB went through, so
the 769 MB decoder data is published as `.001`…`.019` pieces (`parts` / `part_size` in the manifest) that
`KittenTts2ModelDownloader.Segments` joins — resumable inside a piece, checked as one file.
Warm synthesis now ~10–11 s for ~6 s of Korean on GPU (LM ~23 tok/s with a 2048 context). KittenTTS 0.8
(English-only ONNX) was tried and dropped. First load ~16 s.


`WearableToolbelt` (M0032, in `ZeroCommon/Wearable/`) is a thin adapter over two tool
actors — **files** (`FileToolActor`), **web** (`WebToolActor`) and **os** (`OsToolActor`).
Terminals stay "not available". **MCP tools** reach the watch too: the app-wide Settings → MCP
servers (`mcp-settings.json`, the GUI's profile — the host inherits `AGENTZEROLITE_PROFILE`) go into
the loop as `DynamicTools` and `CallDynamicToolAsync` routes to `McpHub.Shared`, allow list and all;
`WearableSettings.McpToolsEnabled` (Avalonia Wearable page checkbox — WPF keeps the value, shows no box; default on) switches the watch's share off,
and with MCP tools present the watch's loop gets 12 turns instead of 8 (a browser takes navigate →
snapshot → click → snapshot). Chrome is driven over CDP: `chrome` = `chrome-devtools-mcp --browser-url
http://127.0.0.1:9222`, `playwright` = `@playwright/mcp --cdp-endpoint …` (registered, off by default —
the same browser twice only doubles the verbs); both need a Chrome started with
`--remote-debugging-port=9222` and a non-default `--user-data-dir` (Chrome refuses the port on the
default profile). JS-evaluating, upload and trace tools are denied in the allow list. **A
controllable browser comes first** (`Mcp/McpBrowser`): measured, "크롬 창을 열어줘" became
`os_launch chrome` — a second Chrome on the default profile, stuck at its profile picker, which no tool
could read or click — and `web_open` loads the GUI's Browser page, which nobody is looking at. So while an
allowed server exposes `new_page`/`navigate_page` (or Playwright's `browser_*`), the watch's prompt frame
names those tools for anything "in a browser", and `WearableToolbelt.OsLaunchAsync` **refuses** a browser
program with the tool to use instead — unless the server's CDP endpoint (`--browser-url` /
`--cdp-endpoint`) does not answer `/json/version`, when a visible Chrome beats none. The **desktop** (os_list_windows / os_screenshot /
os_activate / os_close_window / os_list_screens / os_move_window / os_mouse_click / os_key_press / os_type_text /
os_launch) is on only while
`OsControlEnabled` (Wearable page → OS control): `OsToolActor` holds the rules — program
NAMES only, never a shell or script host, a file only from the allowed folders, screenshots
saved to `home/screenshots` and returned as a path, every action in
`%LOCALAPPDATA%\AgentZeroLite\logs\os-audit\*.jsonl` — and the platform is ZeroCommon's
`Os/IOsControl` (`WindowsOsControl`: classic DllImport, GDI capture + `PngEncoder`, per-monitor
DPI aware, cloaked windows filtered; `UnsupportedOsControl` elsewhere until a macOS one is
written). `OsToolActor` answers os_element_tree / chat_read now (ZeroCommon's own UI Automation, see
*Chat capture* below), but the watch's toolbelt does not route them yet. Two measured traps the
code now handles: a background host may not take the foreground, so `Activate` checks it got it
(ALT-tap workaround) and reports `ok:false` otherwise — two `alt+f4` once reported ok while the keys
went to another window; and Win11 Notepad titles only its active tab, so `ListWindows` filters by
title OR process. Closing is `os_close_window` (WM_CLOSE, no focus, no keys). Monitors
(`os_list_screens`, `os_move_window`, catalog grown on purpose like M0032's): screen **1 is the primary,
then left to right** (`OsScreen.Numbered`) — Windows' `DISPLAYn` numbers need not match what a person
calls "the second screen" — and every listed window carries the `screen` its centre is on. A minimized
window reports its restore rectangle (`GetWindowPlacement`), because -32000,-32000 is on no screen and the
first "which monitor is Chrome on?" got "it is minimized, I can't tell". A move restores a maximized window,
keeps its offset inside the target's work area (shrunk to fit), maximizes again, and is reported as
failed when the window's centre is not on the target afterwards. **`home`**
(`%LOCALAPPDATA%\AgentZeroLite\home`, alias reserved) is always first and writable
(`WearableSettings.RootsWithHome`, not stored in the settings file); `note_save` / `note_read`
keep notes in `home/notes`, `delete_file` removes one file in a writable folder. The file side is sandboxed to the **allow-listed
folders** in `wearable-settings.json` (`AllowedRoots`: alias + path + per-folder
`Writable`; the model addresses files as `alias/relative/path`, `list_files` with no path
returns the aliases, an empty list is default-deny; a pre-M0032 `WorkspaceRoot` is
migrated on load). `open_file` hands a file to ShellExecute only when `FileOpenPolicy`
classifies its extension as media / image / document — that allow-list is the line between
"play this song" and "run this program". The web side (`web_search` / `web_open` /
`web_read`) uses the GUI's **Browser** page through `AgentZeroLite.exe -cli web …` while
the GUI is running and a headless fetch (`HeadlessWebFetcher` + `WebPageExtractor`)
otherwise; both paths run the same extractor and every envelope says `via: gui | headless`.
`web_search` also opens the first result (`top_page`) and, for weather questions, attaches
a `weather` block from wttr.in — a small model answers from text it is handed and rarely
goes to fetch it. `GuiExePath: "off"` in the settings file keeps browsing headless even
while the GUI runs. Page text is handed to the model as data, with the prompt saying so.
`stop_media` ends what `open_file` started (`MediaPlaybackTracker`: the returned process,
a known player that appeared after the launch, else the system media-stop key).

The agent itself is an actor subtree of the host's ActorSystem, mirroring the main app's
`AgentBotActor` / `AgentLoopActor` split: `ChatActor` is the device gateway only, and
`/user/agent` (`WearableAgentActor`) supervises `/files`, `/web` and one reused
`AgentLoopActor` per conversation (`/session-<key>`). It adds newest-question-wins — cancel
the running loop, queue the new question until the loop is idle — which the main app's
loop actor does not need. `AgentZeroWearable.exe --ask` runs the same subtree on a local,
non-remoting ActorSystem, so the panel's "Test brain" is a real smoke test of that path.

**The tool catalog was extended on purpose in M0032** (`find_files`, `open_file`, `stop_media`,
`web_search`, `web_open`, `web_read`): GBNF, `KnownTools` and the prompt text in `AgentToolGrammar`
move together and `AgentToolCatalogTests` keeps them in step. The main app implements
the same verbs (`WorkspaceTerminalToolHost`: `open_file` inside the active workspace, web
tools against the Browser page via `BrowserToolSurfaceRegistry`). The sample's music
tools were still not ported — a verb family with no use outside the watch.

Link-only settings live in `wearable-settings.json` (`Agent.Common.Wearable`), and that file
is the entire contract between the two processes — the host reads it once at startup, so
"apply" in the panel means **restart**. Build output is copied to `bin/…/wearable/` and
`dotnet publish` re-publishes it into `publish/wearable/` with the GUI's RID and
self-contained flag (the installer's `[Files]` already recurses).

Two things about the child process that are easy to get wrong again:

- **The HUD endpoint starts whether or not BLE does**, and every S/E line is logged at Info
  as either `-> watch` or `dropped (n) — <reason>`. The hooks in `~/.claude/hud_amoled` post
  to :8765 regardless, so an endpoint that quietly never opened, and one that works but has
  no watch in range, used to look identical. Only one process can hold that port — this host
  **or** claude_hud_amoled's `ble_bridge.py`, never both.
- **A Job Object (`WearableHostJob`) ties the host's lifetime to the GUI's.** Stop and normal
  shutdown already worked; this covers the crash / "End task" / `Stop-Process -Force` path,
  where an orphaned host keeps the BLE link and :8765 and the next run's host then refuses to
  start on its single-instance mutex.

UI note: every `<ComboBox>` MainWindow hosts is dark because MainWindow's **implicit**
ComboBox style is a full re-template (toggle + popup + item). That is Pitfall 6 in
`harness/knowledge/code-coach/wpf-xaml-resource-and-window-pitfalls.md` — `Background` /
`Foreground` setters alone leave the chrome and the popup drawn from `SystemColors`.

### AgentZero Cluster — AgentZeros on one internal network (2026-12-12, M0043)

ZeroCommon `Cluster/` + Avalonia 🔗 page (`ClusterViewModel`, `MainWindowViewModel.Cluster.cs`) + `-cli cluster …`.
A **server** is the controller and the **only Akka seed**; **clients** join it and, once admitted, their window turns
into a **mini form** (`MainWindowViewModel.ClusterMini`: terminals only + a "Driven by …" strip with ■ Leave; the
view lowers the shell's 820×520 minimum while mini and gives the real client size back on leaving). The server sees
and drives a client's tabs through the same `IChatTerminals` adapter the Discord gateway uses
(`MainWindowViewModel.GuiTerminals.cs`, moved out of the Discord-only file so both can use it). On the server the
clients are also in the **Terminals view itself**: **REMOTESPACE** in the sidebar under WORKSPACES (node ▸ workspace ▸
tab, each foldable, ＋ per node for a new terminal) and remote rows in **ACTIVE SESSIONS** (`🔗 node · workspace`, the
state the client's own tracker detected — Claude / Codex working, blocked, done); a click opens the tab in
**`RemoteTerminalView`** in place of the local terminals (AppPage `RemoteTerminal`, a 🔗 REMOTE banner, the screen read
every second, a line to send, keys, approval 1/2/3, ＋ New terminal, ✕ Close). `RemoteSpaceViewModel` polls every 2 s
while serving; it is compiled in every edition (bindings) and stays empty until a node is attached. The screen is the
client's rendered text, read — not a live xterm stream. Remote **new / close** are commands too (`newtab` with
`NewTabArg`, `close` → `IChatTerminals.CloseTabAsync`, a default-implemented member Discord does not use). Rules the
code holds:

- **Internal networks only** (`LanAddress.IsInternal`: 10/8, 172.16/12, 192.168/16, 169.254/16, 127/8; no IPv6) —
  bind, join, discovery answers and wake calls all check it. External networks come after the feature is stable.
- **Its own actor system, one per join attempt** (`ClusterHocon.SystemName` = `AgentZeroCluster`, never the app's
  `AgentZero` system): a node that left or was downed cannot rejoin in the same system, and stopping the cluster must
  not touch the terminals' actors. Split brain: static-quorum on role `server`, size 1 — a side without the server
  downs itself (the client then retries), the server downs a client it cannot reach.
- **Retry window = 10 min, then pause** (`ClusterNode.RetryWindow`, operator's rule). Paused, only the UDP wake port
  is open; the server's ⏰ Wake (or Wake on start for every known node) sends a signed call (`LanBeacon.SendWakeAsync`,
  HMAC + time + nonce, replay-guarded) and a new window starts. Stop is the person's choice and final: a stopped
  client does not listen for wake calls.
- **Trust = the cluster key** (12 chars, typed on each client, sealed at rest): the client's hello is an HMAC bound to
  its unique address, the server's welcome is signed back, every command carries an HMAC and a rising sequence; a
  member with no valid hello is downed after 15 s (`ClusterServerActor.AdmissionTimeout`), a wrong key is downed 2 s
  after the refusal so the refusal arrives (measured: downed at once, the client counted it as a lost connection).
- **No type-named deserialization from the LAN**: the cluster system's `json` slot (Akka's Newtonsoft with type
  names, id 1) is `RefusingJsonSerializer`; our messages are `IClusterWire` through `ClusterWireSerializer`, a closed
  manifest table. And Akka.Remote runs in **`untrusted-mode`** with `trusted-selection-paths` = the two cluster actors +
  Akka.Cluster's own: a LAN peer cannot deploy an actor here or select any other (release gate 2026-12-12 — the default
  accepted both; `ClusterUntrustedTests`). A new actor a peer must reach goes into that list.
- **Editions**: every one but the Mac App Store's (`IncludeCluster`, `AGENT_CLUSTER`); the **Microsoft Store MSIX
  keeps it** (operator, 2026-12-12; manifest `privateNetworkClientServer`; `build-msix.ps1` fails a stage *without*
  the page). Starting a server on a LAN address raises the Windows Firewall prompt (TCP 25520, UDP 25521); a
  loopback-only node binds its UDP on loopback and raises none.
- Tests: `ZeroCommon.Tests/Cluster` (rules, wire, wake, and a real two-node cluster on loopback: admission, driving,
  wrong key, release, lost → retry → pause → wake); `ClusterLiveTests` (skipped unless `AGENTZERO_CLUSTER_LIVE_*`)
  against a real GUI. E2E with two Debug GUIs (`--instance srv` / `cli`, server on the left of the secondary
  monitor, client on the right): `harness/knowledge/test-runner/gui-e2e-display.md`.

### Decision AI — a judgement engine beside the chat model (2026-12-11)

ZeroCommon `Decisions/` + Avalonia Settings → **Decision AI** + `-cli decide status|import-key|set-key|set|test|ask|bench|download`
(headless, no GUI). A *System One* engine: handed a state, a question and ≤ 16 options, it returns one option, a
confidence and the whole distribution (`IDecisionEngine.ChooseAsync` → `Decision`, agent-one's shape repeated, not
shared — agent-one references nothing here). Its own store, `decision-settings.json` (`DecisionSettingsStore`, key
sealed like the LLM keys; `$TYPESAFE_API_KEY` as fallback), kept off the LLM page on purpose: the chat model talks,
this one judges. Engines: **Jev** (`JevDecisionEngine`, TypeSafe's `/v1/systemone`, ported from agent-one's
`JevClient`; `import-key` copies agent-one's `jevApiKey` from `~/.agent-one/credentials.json`, never prints it) and
**on-device** (`LocalDecisionEngine`: one llama.cpp forward pass, logits at the option labels, softmax at the model's
temperature). **Only what was adopted is in the code** (operator, 2026-12-11): the catalog holds **Mica v0.5 4B** alone
(Qwen 3.5, Apache-2.0, Korean listed; Mica's own prompt from `akivet/Mica` `native.py`, pinned by `DecisionPromptTests`;
T = 1.0) and a stored id that is no longer offered reads as Mica. Measured on the 38 cases (28 Korean): Jev 38/38, Mica
37/38 (Brier 0.04) — at a floor of **0.8** Mica acts like Jev at 0.6 (no wrong action), so use 0.8 with a local engine;
it misses Korean sarcasm in an approval. Candidates measured and not adopted — JevK5 4B, Gemma 4 E4B as judge (wrong
at 0.98–1.00, no floor screens it), the chat models Gemma 4 E4B QAT and Nemotron 3 Nano 4B — are knowledge, with
their recipes and figures: `harness/knowledge/_shared/ondevice-model-candidates.md`. One local model per process,
loaded on first use, calls serialized. `DecisionBenchmark` is the fixed ko/en case set (`bench` compares local engines
with Jev; `--json` reports per-case `results`). Research and measurements: `Docs/agent-ondevice/README.md`. Not yet
wired into the agent loop — that is the next step, behind the confidence floor.

**Gemma 4's turn markers are `<|turn>` / `<turn|>`** (one special token each, from its GGUF chat template);
Gemma 2/3's `<start_of_turn>` is **seven plain-text tokens** in Gemma 4's vocabulary (measured).
`Llm/Tools/ChatTemplates.Gemma` (the bot's local AI mode) still sends the old ones, and stays: with the template swapped
(E4B old / new markers, Nemotron 3 Nano 4B on ChatML) the GBNF tool-loop suite gave identical results — the same two
failures (T4G picks `os_list_windows` over `list_terminals`, T7G makes no call), which are therefore the prompt's.

### Streaming STT — text while the person speaks (Nemotron 3.5 ASR, official)

**Nemotron 3.5 ASR streaming 0.6B (560 ms) is the official streaming ear** — `StreamingSttModelCatalog.Default`,
marked *official* in the pickers; the Korean Zipformer stays as the lighter alternative. **Avalonia (the official
host)** has it on Settings → Voice (picker, Download, endpoint, 🎙 Listen live) and as 🎙 in the AgentBot composer
(`AgentBotViewModel.Voice.cs` → ZeroCommon `VoiceMicSession` → the voice actor); WPF has the provider and the
AgentBot partial preview. `SttProviderNames.SherpaStreaming` (ZeroCommon `Voice/Streaming/`): sherpa-onnx's `OnlineRecognizer` fed every
50 ms mic frame (1600 bytes of 16 kHz PCM16 — not 3200, which is 100 ms), emitting `SttUpdate` partials and a
final at the recognizer's own endpoint (`VoiceSettings.StreamingEndpointMs`, 800 by default) instead of the VAD
hangover (1.2–2 s) + a whole-utterance Whisper pass. In the voice actor it is a second INPUT graph, chosen per
`StartListening` when `CreateVoiceStream.StreamingSttFactory` returns an engine: `Source.Queue → StreamingSttFlow
→ Sink.ActorRefWithAck` — **no VAD in front**, because the endpoint rule counts the silence frames. Partials only
fill the input box; the agent loop starts on a final, since tools have side effects. Models
(`StreamingSttModelCatalog`, k2-fsa `asr-models` release, `models/streaming-stt/`): Nemotron 3.5 ASR streaming
0.6B (560 / 160 ms chunk, multilingual, punctuated; language is the stream option `language`) and the Korean
Zipformer. `StreamingSttBatchAdapter` lets the same model answer every `ISpeechToText` caller. Three measured
traps: sherpa drops the space between Hangul (Korean is "CJK" to it) while its tokens keep the word marker as a
leading space, so `SherpaStreamingStt.Render` rebuilds the words from the tokens; moving the freshly unpacked
627 MB encoder failed with "access denied" (released a few seconds later), so the downloader retries the move;
and **the bump to sherpa-onnx 1.13.8 (Nemotron needs ≥ 1.13.3) makes its `onnxruntime.dll` 1.28.2 win the output
folder over Microsoft.ML.OnnxRuntime 1.23.2's** — the managed 1.23.2 API runs on it (Supertonic, KittenTTS 2's
decoder and the diarizer were re-run on it), but a future ORT pin below sherpa's would break sherpa instead.
Shell check: `AgentZeroWearable.exe --download-stream-stt --stream-model <id>`, `--hear-stream clip.wav [--realtime]`.
Design notes and the next step (acting on partials): `harness/knowledge/voice-curator/streaming-stt-models.md`.

**Cohere Transcribe 2 Nano is the on-device ear for a finished utterance** (`SttProviderNames.CohereTranscribe`,
ZeroCommon `Voice/Offline/`, 2026-12-13): CohereLabs' 450 M encoder–decoder (Apache-2.0, 14 languages with Korean,
punctuated), batch like Whisper — it answers after the VAD closes an utterance; Nemotron stays the streaming ear. The
files are k2-fsa's int8 export (`sherpa-onnx-cohere-transcribe-2.0-nano-int8`, ~492 MB, `models/offline-stt/`,
installed through `SherpaModelArchive`, which the streaming downloader now uses too), but **sherpa-onnx does not run
it**: support landed on 2026-12-12, after its last release (2.0.4) and far past the pinned 1.13.8. So
`CohereTranscribeStt` runs the two graphs on the app's own ONNX Runtime, ported from k2-fsa's `test_onnx.py`:
`NemoFbank` (kaldi-native-fbank with librosa mel — Slaney scale and norm, 0–7600 Hz because kaldi's `high_freq = -400`
is an offset from Nyquist, periodic Hann, `log(x + 2^-24)`, NeMo per-feature normalisation) → encoder (cross K/V) →
greedy decoder with its self-attention cache from `▁ <|startofcontext|> <|startoftranscript|> <|pnc|> <|verbatim|>
<|lang|>`. A feature change shows in every transcript, so `CohereTranscribeTests` holds it to the model card's own
reference clips (Korean 25.8 s in ~0.95 s on CPU, equal to the reference but one space). Over 30 s is cut at the
quietest 100 ms between 20 and 30 s; silent features skip the decoder. It is the AgentBot 🎙's ear (batch path) and the
watch's (`WearableStt`, `AgentZeroWearable.exe --stt CohereTranscribe --hear clip.wav` for one run without touching
the settings; the host's level gate still drops a quiet capture first). `harness/knowledge/voice-curator/offline-stt-cohere-transcribe.md`.

### Persistence
EF Core + SQLite. DB file: `%LOCALAPPDATA%\AgentZeroLite\agentZeroLite.db`, created/migrated by `AppDbContext.InitializeDatabase()` on first run. **Migrations live in `Project/ZeroCommon/Data/Migrations/`** — the `AgentZeroWpf/Data/Migrations/` folder exists but is empty; don't scaffold into it. Seeded `CliDefinition` rows (CMD, PW5, PW7, Claude, Codex, AgentOne, Netclaw — POSIX hosts get zsh/bash instead of the three Windows shells) are marked `IsBuiltIn = true` and must not be deletable from the UI. The three Windows shells come from the migration's `HasData`; the **agent CLI profiles are seeded at runtime and checked one at a time** (`EnsureDefaultCliDefinitions` + `AgentCliTools.All`), because a single "already seeded?" guard would see the Claude row every existing database has and never add a newly shipped built-in. The agent profiles launch through **PowerShell 5** (`powershell.exe -NoExit -Command <tool>`) on Windows and zsh elsewhere — AgentOne as `agent-one chat` and Netclaw as `netclaw chat` (`AgentCliTool.LaunchArgs`), because their bare commands print help (or manage a daemon) instead of opening the agent — not the tool directly, so the tab survives the agent exiting. Whether the tool is actually installed is `AgentCliTools`' question, not the row's: see the Avalonia settings note below.

**Credentials at rest.** API keys in `llm-settings.json` / `voice-settings.json` are sealed through
`SecretProtection.Protector` (`ISecretProtector`): DPAPI on Windows (`dpapi:v1:`), AES-GCM elsewhere
(`aesg:v1:`), and a plaintext passthrough until a host installs one. Two rules the code enforces and a
reader should not have to rediscover:

- **A value that still carries a marker after unprotecting is not a secret** — `SecretProtection.Unprotect`
  returns `""` for it. A protector returns what it does not recognise unchanged, which is right for a legacy
  plaintext key and badly wrong for another scheme's ciphertext. Measured: a process that installs no
  protector read the GUI's sealed file and sent `dpapi:v1:AQAAA…` to LM Studio *as the API key*; the 401 it
  got back quoted the token, so a value encrypted at rest reached the wire and the logs.
- **Every process that reads those stores must install a protector.** WPF does it in `App.OnStartup`
  *before* the `-cli` branch (the CLI loads settings too), Avalonia in `Program`, and `AgentTest` in a
  module initializer so tests open the same file the GUI wrote, and `ZeroWearable` at the top of `Program.Main`
  (its own `Security/DpapiSettingsProtector`, same marker and entropy). Before that the watch host ran on the
  passthrough, a GUI-sealed LM Studio key read as "no key", and every question got 401 "none was provided".

### Terminal
One backend: **xterm.js in a WebView2**, driven by `ManagedConPtyHost` — our own pseudo-console over plain `kernel32` P/Invoke (`CreatePseudoConsole`, present since Windows 10 1809). The app therefore ships **no native terminal DLLs**; `conpty.dll`, `Microsoft.Terminal.Control.dll` and the `EasyWindowsTerminalControl` / `CI.Microsoft.*` packages are gone, and with them the hard-coded `$(NuGetPackageRoot)` copy step that failed silently on a version bump.

Assets live in `Project/AgentZeroWpf/Wasm/xterm/` and are served offline through a `term.local` virtual-host mapping — CSP in `index.html` blocks the network. JetBrains Mono ships alongside them (`vendor/fonts/`, OFL 1.1 — the licence must travel with the files).

Two things that are easy to get wrong here:

- **`GetConsoleText()` means "what is on the screen", not "everything the pipe produced."** The approval parser, the agent-state monitor and the bot's context all ask it that question. Only the emulator knows the answer, and the emulator is xterm.js in the renderer, so the renderer pushes a viewport snapshot back (`term.js` → `TerminalConsoleBuffer`). Returning the transcript instead re-matches prompts answered long ago and grows the model's context without bound.
- **Never probe a user path with a bare `Directory.Exists` on a UI thread** — use
  `Agent.Common.Platform.PathAvailability.DirectoryExistsFast` (pool thread, time budget, 4 s cache). A workspace
  or scan folder on a disconnected mapped drive blocks the caller for the whole SMB timeout: measured, switching
  to a workspace on an offline `\\192.168.0.3\…` share froze the Avalonia host 21–68 s inside
  GetFileAttributesExW before its terminal started (now 2 s, then the terminal starts in the home folder and the
  log says why). Both hosts' terminal start, the bots' work-folder pick and WPF's workspace restore use it.
- **The child's environment is built, not inherited** (`TerminalEnvironment`). Handing a terminal child whatever launched the GUI is how a `NO_COLOR=1` picked up from an IDE terminal switched colour off in every tab. Same reason `CLAUDE_CODE_*` markers are dropped: a tab the user opened is not a nested agent session. On macOS/Linux the tab starts as `/usr/bin/env -i K=V … <program>` (`TerminalEnvironment.ExactEnvironmentLaunch`): Porta.Pty lays the given environment over the GUI's own, so every dropped variable came back (measured: an app opened from a Claude Code terminal gave its tabs `CLAUDE_CODE_CHILD_SESSION=1`).

### Mermaid/Pencil rendering
`Assets/mermaid.min.js` is embedded as a logical resource (`LogicalName="mermaid.min.js"`) for offline Markdown preview; `MarkdownViewer` + `MermaidRenderer` + WebView2 handle the render. Pencil (`.pen`) files go through the `pencil` MCP server — those files are encrypted, never read them with `Read`/`Grep`.

### Cross-platform host — `Project/AgentZeroAvalonia` (M0033–M0040, merged 2026-09-19)

A second GUI host, Avalonia 12 on plain `net10.0`, that runs on Windows **and macOS** beside the WPF one. It shares ZeroCommon (actors, agent loop, stores, database). Guide + conversion playbook: `README-Avalonia.md` / `README-Avalonia-KR.md`; design and per-milestone findings: `Docs/avalonia-v2/DESIGN.md`.

**Strategy: Avalonia is the product; WPF is the reference build.** The conversion that ran M0033 → 2026-12 is
complete — see *Default host* at the top of this file. New work starts and ends in the Avalonia host; a WPF-only
feature is converted when a request needs it. The rules that made the conversion cheap still hold: logic without a
UI dependency goes to `ZeroCommon` (move it down before porting a WPF feature rather than copy it); both hosts read
and write the same DB/settings/layout rows; the CLI JSON contract is one for both; Windows-only pieces stay fenced
by `OperatingSystem.IsWindows()`. **Avalonia work never edits the WPF project** unless WPF was asked for — the gate
is `git diff --stat main -- Project/AgentZeroWpf` empty; shared fixes go into ZeroCommon. When a WPF-only feature
is ported, flip its row in `README-Avalonia.md`'s table (⏳ → ✅) and keep the playbook there current.

```bash
dotnet build Project/AgentZeroAvalonia/AgentZeroAvalonia.csproj -c Debug         # Windows dev build
dotnet build Project/AgentZeroAvalonia/AgentZeroAvalonia.csproj -c Release -r osx-arm64
dotnet test  Project/AgentZeroAvalonia.Tests/AgentZeroAvalonia.Tests.csproj      # headless: codec, asset server, PTY, layout, hotkeys, bot, settings, router
Project/AgentZeroAvalonia/bin/Debug/net10.0/AgentZeroLite.exe                    # GUI (same exe name, different folder)
Project/AgentZeroAvalonia/bin/Debug/net10.0/AgentZeroLite.exe -cli status        # drives THIS host over a named pipe
Project/AgentZeroAvalonia/bin/Debug/net10.0/AgentZeroLite.exe -cli selftest all  # ipc / secrets / pty without a display (CI uses it)
```

What differs from the WPF host, and why:

- **Terminal**: xterm.js inside `NativeWebView`, served by `LocalAssetServer` (loopback, token path) because the Avalonia WebView cannot map a folder; the PTY is `ConPtyHost` (a copy of `ManagedConPtyHost`) on Windows and `PortaPtyHost` (Porta.Pty) on macOS behind ZeroCommon's `IPtyHost`/`XtermTerminalSession`. Two ConPTY facts the WPF copy never hit: a parent whose stdio is a pipe hands its std handles to the child (blanked around `CreateProcess`), and pipe EOF is not the exit signal (a process-handle watcher is).
- **WebView2 is not guaranteed on Windows** (older Windows 10, LTSC/Server, managed images) and an MSIX cannot
  depend on it: `ZeroCommon/Platform/WebView2Runtime` probes `pv` and installs Microsoft's signature-checked
  bootstrapper (breakaway inside a package); the terminal banner and `-cli webview2 status|install` use it,
  `AGENTZERO_FAKE_NO_WEBVIEW2=1` fakes a missing runtime. Two renderer facts from the same wave: **`Control.Focus()`
  on a `NativeWebView` does not give WebView2's window the keyboard** — `Terminal/WebViewKeyboardFocus` calls
  `ICoreWebView2Controller::MoveFocus` (vtable slot 12); and the inbox ConPTY **passes OSC 9 / 777 through**, so
  `term.js` hands them to `TerminalNotificationParser` → `AttentionNotifier.ObserveNotification` (find bar:
  `terminal.find`, Ctrl+Shift+F, `@xterm/addon-search` 0.15.0 in `Wasm/xterm/addons/`).
- **Split panes**: `WorkspaceLayout<T>` + one Canvas that positions every renderer over its pane slot — no native re-parenting. The stored `CliGroup.LayoutJson` is byte-identical to what WPF writes.
- **CLI**: same request/response JSON as WPF over the pipe `AgentZeroLite.cli` (not WM_COPYDATA), so `-cli help agentzero` applies; extra verbs `bot-ask`, `layout`, `mcp`, `plugin`, `worktree` (the sidebar's git worktrees: `list|open|close`) and `code` (the code view — the bottom panel is tabbed,
  🤖 BOT | 📄 CODE, sharing one dock; file rules in ZeroCommon `Workspace/WorkspaceFiles`).
- **A terminal belongs to the worktree its agent works in** (`ZeroCommon/Workspace/WorktreeAffiliation`,
  `MainWindowViewModel.TreeAffiliation.cs`). Measured: Claude told to work in a worktree switches its session to
  `.claude/worktrees/<name>` and its status file's `cwd` follows within seconds, while the tab — and the shell
  below it — stay in the main tree; the sidebar listed the new worktree but still marked the workspace as "here",
  and a click on the worktree opened a second, empty workspace on the folder the agent was already in. The tab does
  **not** move (its pane, CLI index and stored row stay); its *tree* is the deepest worktree containing the agent's
  reported cwd, re-read on the 1.5 s detection pass and applied after **two passes in a row** (`TerminalTabViewModel.Settle`
— a Bash `cd` into a tree and back is not a move), and the marks go by it. **For Claude the reported cwd is the transcript's,
not the status file's** (`Agents/ClaudeTranscriptFolder` → `AgentSessionRef.WorkFolder`; the status file's `cwd` stays as
`Cwd`, which locates the transcript): measured on 2.1.335, the status file follows a worktree only when Claude creates it
by name — entered by path or by a bare `cd`, it stayed on main and the tab read "at home" while it committed in the
worktree. Only the main tree and `<main>/.claude/worktrees/<name>` count for Claude (`WorktreeAffiliation.ClaudeAwayTree`);
evidence and rules: `harness/knowledge/_shared/worktree-detection-signals.md`. The marks: `IsCurrentTree` / worktree row
  `IsCurrent`, a bare `⎇` on the tab caption with the name in the tab's right-click menu (the name on the caption made the strip too long), a worktree row click goes to a terminal working there (opening it
  as a workspace is the fallback and a menu item; `-cli worktree open` still opens the workspace), and the SESSIONS
  chips are grouped per tree (`SessionGroups`). A tab keeps its tree for 4 passes without a reported cwd (a status
  file read mid-write). Live only — nothing is stored, and only agents whose live status names a cwd take part.
  **Claude and Codex make worktrees differently** (measured, Claude 2.1.334 / Codex 0.172): Claude switches
  *mid-session*, to `<repo>/.claude/worktrees/<name>` on a branch `worktree-<name>`, and its status file's cwd
  changes; Codex takes `--worktree` *at launch*, makes `$CODEX_HOME/worktrees/<id>/<repo>` (outside the
  repository, detached HEAD) before the thread exists, and the thread's `session_meta.cwd` is that folder from
  its first record. So `CodexLiveStatusSource` matched no thread for such a tab (it required the workspace
  folder) — no state, no tree. It now also admits a thread whose cwd is a Codex-pool tree of the workspace's
  repository (`IsTabsFolder`; not any tree — a codex started by hand in another checkout is not the tab's) and
  reports the newest `turn_context` cwd. **Resume follows the worktree too**: a session
  that moved into a worktree is recorded for that folder (measured: Claude's transcript is under the worktree's
  `projects/<slug>` and the starting folder's has none; `claude --resume <id>` finds it only from there), so
  a restarted tab was offered nothing and began a new session in main. A workspace on the **main** tree now
  lists its linked worktrees' sessions as well (`AgentResumeTarget.ListSessionsWithWorktrees` →
  `AgentSessionCatalog.ListAcross`, one pass over Codex's rollouts); those carry `AgentSessionInfo.Folder` /
  `Tree`, the dialog marks them `⎇ <branch>`, and choosing one starts the agent **in that folder** — the tab
  stays in its workspace and the affiliation marks follow from the reported cwd. A workspace that is itself a
  linked worktree lists only its own. A removed worktree's sessions are not offered (its folder is gone).
  **One conversation, one tab**: measured, three tabs restored in a row each took the pre-selected newest
  session of one worktree, and three agents then wrote one transcript. A tab's open conversation is known from
  the moment a resume is chosen (`TerminalTabViewModel.OpenSessionId`, confirmed and later cleared by the live
  status), and the dialog shows a session another running tab has open as `OPEN IN <ws/tab>`, dimmed, never
  pre-selected and not resumable (`MainWindowViewModel.SessionsOpenElsewhere`). Only tabs of this window are
  known — a `claude --resume` typed by hand is not. **Agent Stage** gets the tree as
  `sessions.list` → `worktree { name, tag, path }`; `Workspace/WorktreeTag` is the name in at most three
  characters (first letters of the first three hyphenated words, else the first three letters, Claude's
  `worktree-` prefix dropped: `worktree-analysis-doc` → `AD`), drawn on the avatar's lower-right corner. With
  *all workspaces* on, a zone too small for avatars lists its tabs as a grid of names (state dot + title; the
  rest in the tooltip) — measured down to ~92×90 px zones.
- **Testing on a hidden virtual desktop** (single monitor; `Services/DesktopPin`, ZeroCommon `Os/VirtualDesktops`):
  `AgentZeroLite.exe --desktop <name>` (or `AGENTZERO_DESKTOP`, or `-cli window desktop <name>`) puts the GUI on that
  Windows virtual desktop and keeps every window it opens there; `-cli window list | press <button> | capture [file]
  [--title …]` drive and see it while it is hidden. The rule is the operator's: **their screen, keyboard and mouse never
  change hands**, like a headless browser. Measured (build 26300): only the owning process may move a window (the app
  moves itself); and Windows switches the person's screen to any window on another desktop that becomes active — four
  paths did that and are closed while `DesktopPin.Away` (a window shown away → `ShowActivated` off; a modal's close →
  Avalonia's `owner.Activate()`, so dialogs go through `DesktopPin.ShowDialogAsync`; a web view's focus → WebView2
  activates, refused; UI Automation `Invoke` → activates first, so tests press in-process). A new path logs
  `[Desktop] … was activated while on a hidden desktop` with its stack. Hidden windows are captured with PrintWindow
  (`WindowsOsControl.Capture` on a cloaked window). Test procedure: `harness/knowledge/test-runner/gui-e2e-display.md`.
- **Turn checkpoints (⏱ Turn history, `-cli turns`, ADE-4, 2026-12-15)** — ZeroCommon `Workspace/Turns/`: each agent
  turn that changed files is snapshotted into a **shadow git repository** (`<DataRoot>/checkpoints/<hash>.git`, run as
  `--git-dir`/`--work-tree` with the inherited `GIT_*` variables removed), so the folder's own HEAD, refs, index and
  stash are never touched and a folder without git works. Restore writes the snapshot's exact bytes
  (`* -text -filter -ident`) and refuses — writing nothing — when any file changed after the turn (`--force` /
  *Revert anyway*). **Working starts a turn; Blocked only continues one** (measured: a dead Claude's leftover
  approval text left a phantom running turn). Rules, limits and the real-Claude E2E: `harness/knowledge/_shared/turn-checkpoints.md`.
- **Plugin development without a restart**: `-cli plugin sync <folder>` makes the installed copy match a source
  folder in place (`WebDevPluginInstaller.SyncFromFolder`: changed files written, dropped ones removed, the
  folder never deleted) and reloads the open page; `-cli plugin reload <id>` reloads only. Plugin files are
  served `no-store`, so a reload is enough. Before this a plugin change meant copying files by hand and
  restarting the app — and every terminal a session-driven plugin needs on screen with it. A host change (a
  new bridge op or `sessions.list` field) still needs a rebuild.
- **One docked plugin runs at a time** (operator, 2026-12-09: ten plugins looked at must not be ten pages running).
  Opening another plugin disposes the docked one's web view and bridge (`PluginsView.ShowSelected` → `Release`);
  a detached plugin runs until its window's close box, which now **closes** it (it used to dock it back) — `-cli
  plugin close <id>` does the same, `plugin eval <id> <js>` reads or drives a page for tests. A plugin that asks the
  host to do work must therefore have that work end with its bridge: **Agent Stage's Monitor page**
  (`monitor.system` / `monitor.jobs`, ZeroCommon `Monitoring/`) is the example — `SystemMonitor` opens PDH on the
  first call and closes it in `SystemMonitor.Release` from `PluginBridge.Dispose` (60 s of silence as the fallback).
  The page asks every 2 s on **every** page, not only on the Monitor page: switching pages must not open and close
  the counters (operator: that costs more than keeping them). Jobs are music-harness' progress files
  (`.local/progress/{id}.json` in a workspace, its `.claude/worktrees/*` or a tab's worktree).
- **ACTIVE SESSIONS** (sidebar): every started terminal across workspaces with its detected agent state —
  `ZeroCommon/Agents/AgentActivityTracker` (moved down from WPF's `AgentStateMonitor`, which wraps it), run on a
  1.5 s UI-thread timer in `MainWindowViewModel.ActiveSessions.cs`. Its record is `TerminalAgentState`, not
  `AgentTabState` (that name is `AgentStateRollup`'s). **For Claude Code the agent's own status file wins over the
  screen**: every interactive Claude keeps `~/.claude/sessions/<pid>.json` with `status` busy / waiting (+`waitingFor`)
  / idle; `ClaudeLiveStatusSource` finds the one below the tab's shell (`ITerminalProcessSource.ProcessId` →
  `Platform/ProcessTable` descendants; a unique folder match when a host gives no pid) and the tracker turns
  busy → idle into **Done**. Measured on 2.1.283: the file flips within a second of the turn ending, the screen rules
  ~3 s later and only ever to "idle". No file → the screen rules (whose title spinner now includes `◐◓◑◒`).
  **Codex** has no such file, and its TUI is only a client of a shared `codex app-server` daemon (the turn runs
  there, measured on 0.162), so `CodexLiveStatusSource` reads the thread's rollout instead: `task_started` →
  working, `task_complete` / `turn_aborted` → done. The tab's thread is the user thread (not a guardian sub-agent)
  created in the workspace folder right after the codex process below the tab's shell started (19:27:23 →
  19:27:24 measured); with several Codex tabs a thread belongs to the TUI that started last before it. Approvals
  are not in the rollout, so a Blocked screen wins over a reported Working. The rollout is followed incrementally
  (`TurnTail`), not read as a 64 KB tail: Codex 0.164 opens a turn with tens of KB of tool descriptions and a running
  turn's `task_started` fell out of the window (idle throughout, measured); and a rollout created empty (0.163+ writes
  session_meta with the first prompt) is read again rather than cached as "not a thread". Sub-agents (`spawn_agent`)
  are `SubAgentActivity` started/completed events in the parent's rollout plus a rollout each (`CodexSubagentReader`,
  Agent Stage's crew, like `ClaudeSubagentReader` / `HermesSubagentReader`). **Hermes** (`HermesLiveStatusSource`)
  leases its conversation in `<home>/runtime/active_sessions.json` (pid = the Python below `hermes.exe` below the
  tab's shell; home = `$HERMES_HOME`, `%LOCALAPPDATA%\hermes` / `~/.hermes`, plus `profiles/*`) and writes every
  message to `<home>/state.db` as the turn runs: last row user / tool / assistant-with-tool_calls → working, any
  other assistant row → done (measured; Ctrl+C leaves "Operation interrupted."). Its approval box is screen-only
  (`AgentManifestCatalog.Hermes`), and the Blocked check uses the *reporting* agent's rules, not the title's.
  `CompositeLiveStatusSource` asks Claude's source, then Codex's, then Hermes'. **Garden-harness experts (Claude
  only, `"$schema": "kakashi-harness"` only)** — `Agents/KakashiHarness`: `HarnessLocator` finds
  `harness/harness.config.json` at or above the session's cwd (stops at the repository root); a sub-agent is an
  expert when its launch prompt (the first user line of its transcript) names exactly **one**
  `harness/agents/<name>.md` of that garden — measured: reviewers are launched "You are acting as the **lyricist
  (작사가)** specialist … read `harness/agents/lyricist.md`", while an Explore survey names several and is not one;
  `ClaudeHarnessDutyReader` tails the main transcript (last 512 KB first, then appends) for experts the conversation
  works as itself — a read of one agent file (Read, Grep, or Bash/PowerShell: measured, a build-doctor turn read
  its definition with `cat` and showed no expert until shell reads counted), a write under `harness/logs/<name>/`,
  or `/harness-creator` / its Skill (the gardener, `tamer`) — for one turn,
  and an Edit/Write of an agent file is tending, not duty. Agent Stage draws them (`expert`, `harness.onDuty`).
  Wrappers: `AgentZeroLite.ps1` / `AgentZeroLite.sh`.
- **Agent CLI install lives in both hosts' settings** (`AgentCliTools` in ZeroCommon; the panel is
  `SettingsViewModel`/`SettingsView` here and the CLI Definitions tab of WPF's `SettingsPanel`): selecting a
  definition that launches Claude, Codex, AgentOne or Netclaw probes PATH and, when the tool is missing, installs it
  — **npm on every OS** for the npm tools (`npm install -g @anthropic-ai/claude-code | @openai/codex |
  @webnori/agent-one`; not winget, whose packages lagged releases and exist for Windows only), and **the vendor's
  one-liner** for Netclaw, which is not on npm (`iwr -useb https://releases.netclaw.dev/install.ps1 | iex` through
  `powershell.exe -ExecutionPolicy Bypass`, `curl … install.sh | bash` elsewhere; it lands in
  `%LOCALAPPDATA%\Programs\netclaw` / `~/.netclaw/bin`, both in the probe's fresh-PATH list). Four things the code explains and a reader should not re-derive: the
  probe honours PATHEXT **plus `.ps1`** (PATHEXT omits it, but the built-ins run the agent inside PowerShell, which
  resolves a script shim); on Windows the plan runs `cmd.exe /d /s /c "npm install -g …"` and shows the plain
  `npm` line (`AgentCliInstallPlan.Shown`), because npm is `npm.cmd` and a launch without a shell — needed to
  capture the output — cannot start a batch file by bare name (measured: "file not found"); a successful install
  is reported as "installed, but restart" rather than plain "installed", because this process keeps the PATH it
  started with and the tabs it spawns inherit it; and stdin is closed, so anything that still prompts fails
  instead of hanging. **The Mac App Store edition (App Sandbox) does not install at all**: the button becomes
  *How to install …* and shows the command to run in the Terminal app, with *Copy command*
  (`AgentCliTools.OutsideAppInstructions`), because macOS quarantines every file a sandboxed process writes and a
  quarantined program cannot run in a tab — measured: agent-one installed from the app answered "operation not
  permitted", the same package installed from Terminal ran. Sandboxed tabs also get `DISABLE_AUTOUPDATER=1` so
  Claude Code does not update itself into the same state. Windows and the Developer ID build are unchanged.
- **Icon**: the WPF host's `agentzero.ico`, linked (not copied) as `ApplicationIcon` and as the
  `avares://AgentZeroLite/Assets/agentzero.ico` window icon; macOS gets `macos/AgentZeroLite.icns`, generated
  from the same file, which `build-app.sh` and `Info.plist` already expected.
- **Both GUIs share the SQLite file and the settings files** and refuse to run side by side (same single-instance mutex on Windows). Secrets: DPAPI on Windows, AES-GCM (`aesg:v1:`) elsewhere.
- **A second Debug GUI on one machine: `--instance <name>`** (or `AGENTZERO_DEBUG_INSTANCE`; Debug builds only — the
  parsing is inside `#if DEBUG`, so a release stays one instance whatever it is given). Own profile
  `AgentZeroLite-Debug-<name>`, mutex, CLI pipe (`AgentZeroLite.cli.debug.<name>`) and window title `-DEBUG [<name>]`;
  `-cli --instance <name> …` drives it. Made for AgentZero Cluster's E2E (server and client on one PC). The seed never
  copies `cluster-*` files (a copied node id is the same node to a server) and a named instance does not take the
  Discord bot.
- **A Debug Avalonia build runs beside the release** (`BuildFlavor`, applied first in `Program.Main`): own mutex
  (`AgentZeroLite-Debug`), own CLI pipe (`AgentZeroLite.cli.debug`), `-DEBUG` in window titles, and its own data
  profile `%LOCALAPPDATA%\AgentZeroLite-Debug` via `AppPaths.UseProfile` — seeded once from the release (settings JSON
  + `VACUUM INTO` DB snapshot). Every ZeroCommon store now builds its path from `AppPaths.DataRoot` (profile) or
  `AppPaths.SharedRoot` (models, hook snapshots) instead of `LocalApplicationData` by hand — a new store must do the
  same, and must not read its path before `Main` has applied the profile. `AppPaths.OverrideRoot` is `AsyncLocal`, so
  one test's override cannot leak into a store whose static path initialises on another test's thread.
- **The Microsoft Store (MSIX) edition does not share them, by design.** Its own new AppData files stay in the
  package's private store; do not try to "fix" that with `unvirtualizedResources` — certification denied it
  (10.6.3) and the sharing was never needed. What must not be isolated is what the user runs: terminal tabs and the
  settings installer create their processes with the desktop-app breakaway policy (`ZeroCommon/Services/
  DesktopAppBreakaway.cs`, applied only when `IsPackagedProcess()`), so npm -g / claude / git write the real
  profile. Packaging, verification and submission history: `Docs/avalonia-v2/microsoft-store.md`.
- **Chat capture (💬) and AI mode's desktop tools are in the Windows download builds only** (2026-12-06; WPF's Scrap
  page + the agent's OS control, which WPF verified on Teams, Slack and KakaoTalk). `IncludeDesktopControl` (csproj,
  default true, Windows RIDs only) defines `DESKTOP_CONTROL`; false compiles out `CaptureView`/`CaptureViewModel`/
  `MainWindowViewModel.Capture.cs` and `Services/WorkspaceToolHost.Desktop.cs`, and `build-msix.ps1` passes false and
  refuses a stage whose dll still names `CaptureViewModel` — reading and driving other programs' windows is not a Store
  edition's business. The engine is ZeroCommon `Capture/` (`WindowsChatCapture`, `CaptureDateFilter`, `ChatApps`,
  `CaptureSink` → data folder `capture/`). Three things a reader should not re-derive: **UI Automation is hand-declared
  COM** (`Capture/Windows/Uia.cs`) because `System.Windows.Automation` is WPF's and plain `net10.0` cannot reference it —
  the interfaces are in `UIAutomationClient.idl` vtable order with placeholder slots, and `UiaInteropTests` reads a real
  Win32 EDIT through them (a wrong slot calls the wrong method; this is where it shows); **KakaoTalk's messages are
  invisible to UI Automation**, so it is read by a click in its message list + Ctrl+A / Ctrl+C (the person's clipboard
  is put back), scrolling up between copies; and **AI mode's tools answer only while Settings → LLM → AGENT LOOP →
  Desktop control** (`LlmRuntimeSettings.AgentDesktopControl`, off by default, read per call) — they go through the
  watch's `OsToolActor` (audit `logs/os-audit/aimode-*.jsonl`). `chat_read` (screen, or `scroll` back to `since`) is a
  catalog verb (GBNF + `KnownTools` + prompt, with a chat-app flow section); the prompt says to reply in a chat only
  when the user asked and gave or approved the words. `-cli capture status|windows|select|start|stop|text|open`.
- **Remote (📡, the terminals from a browser) is in the download builds only.** `IncludeRemote` (csproj, default
  true) defines `REMOTE_CONTROL`; false compiles out `Services/Remote/`, the page and `Wasm/remote/`. The Store MSIX
  (`build-msix.ps1`, which also fails if `Wasm\remote` reached the stage) and the Mac App Store build (publish with
  `-p:IncludeRemote=false`; `build-appstore.sh` refuses a publish that has `Wasm/remote`) leave it out — a LAN
  listener is a review question (Apple asks why the app listens) those editions do not need. Keep new Remote code
  inside those files or behind `#if REMOTE_CONTROL`. The server is our own HTTP/WebSocket on a `TcpListener`
  (`RemoteServer`: no http.sys URL reservation or UAC prompt, same code on macOS/Linux); the actors, the PIN/token
  auth and the wire protocol are WPF's, in `ZeroCommon/Remote`, plus two frames of ours (`attached`, `size`) so the
  browser draws at the pseudo-console's size (`Terminal/TerminalGeometry`, recorded when the renderer fits).
- **Discord (🛰, the terminals from a Discord channel) is in every edition but the Mac App Store's** — the opposite
  of Remote, on purpose (operator, 2026-12-08): it listens on nothing (one outbound WebSocket, Discord.Net), sign-in
  and 2FA are Discord's, and only the configured owner id acts — the way Hermes and other agents add remote control.
  So the **MS Store MSIX keeps it**; `IncludeChatGateway` (default true) defines `CHAT_GATEWAY`, and the Mac App Store
  publish passes false (`build-appstore.sh` refuses `Discord.Net.WebSocket.dll`). The Mac App Store edition itself may
  be dropped (sandbox vs. native features, like JetBrains IDEs). Rules in ZeroCommon `Chat/` (`ChatGatewayCore` behind
  `IChatPlatform` + `IChatTerminals`, Hermes' adapter split), Discord in `Services/ChatGateway/`. A thread is bound to a
  tab's **uid** (`ITerminalTabIdentity`, `CliTab.Uid` — the row id is rewritten on every save, so it cannot be one);
  `-cli workspace-list | terminal-new | terminal-start | terminal-sessions` (with `--resume`, default `new`: no dialog
  for a caller away from the screen) are its groundwork. A screen goes out rendered (`GetConsoleText` → `Tidy`), never
  the raw stream. Plan and decisions: `Docs/agent-hermes/01-discord-gateway-strategy.md`; E2E only in the `zero-test`
  workspace (`harness/knowledge/test-runner/gui-e2e-display.md`).
- **macOS ships two ways** (`Docs/avalonia-v2/macos-distribution.md`): a Developer ID signed + notarized `.pkg`
  (`macos/build-app.sh` `SIGN_ID`, `build-pkg.sh`, `notarize.sh`; `release.yml` does it when the `MACOS_DEVID_*` /
  `ASC_*` secrets exist) and the **Mac App Store** build (`macos/appstore/build-appstore.sh`: App Sandbox, the
  AppKit-linked `macos/launcher` in place of the apphost — sandboxed, the apphost's late AppKit load aborts the GUI —
  and temporary file exceptions so tabs can reach the person's home and Homebrew). The App Store review is answered
  from `harness/knowledge/_shared/mac-app-store-review.md` — when a review result arrives, start there.
- **MCP servers in AI mode (Avalonia first)** — Settings → MCP / `-cli mcp list|import|refresh|allow|deny|call`,
  stored in `mcp-settings.json` (`ZeroCommon/Mcp`: our own `McpClient` over stdio, Streamable HTTP and the older
  HTTP+SSE; header and env values sealed like the LLM keys). The agent calls an allowed tool as `server.tool`
  through `AgentLoopOptions.DynamicTools` → `IAgentToolbelt.CallDynamicToolAsync` → `McpHub`; those names are added
  to the loop's known set, the local GBNF and the prompt *per run*, so the static catalog (`AgentToolGrammar.KnownTools`
  + `AgentToolCatalogTests`) is untouched. Three things the code relies on: the prompt is built from the tool lists
  cached at *Load tools* (a session start never waits on a server); the allow list is checked again at call time,
  because a model can name a tool that is not in its prompt; and arguments are coerced to the tool's schema, because
  the local grammar emits only strings, integers and booleans. On Windows a stdio command that resolves to a
  `.cmd`/`.bat` (npx, uvx) runs through `cmd.exe /d /s /c` — same no-shell trap as the npm installer.
  `McpLiveTests` runs against a real server when `AGENTZERO_MCP_LIVE_FILE` names an `mcpServers` file.
- **Web plugins (WPF's WebDev page → the Plugins page, 🧩)** run unchanged on both hosts because
  there is one op table: `ZeroCommon/Browser/ZeroBridgeDispatcher` (WPF `WebDevBridge` and Avalonia
  `Services/Plugins/PluginBridge` are only transports + an `IZeroBridgeHost`), over `ZeroBrowserCore`
  (WPF `WebDevHost` derives from it and adds the NAudio note/music capture). `zero-bridge.js` is linked
  byte-identical; NativeWebView has neither folder mapping nor `chrome.webview` on macOS, so
  `PluginAssetServer` serves `zero.local` / `plugin.local` / `mp3.local` over loopback, rewrites those
  origins in text responses, injects `Wasm/common/zero-webview-shim.js` as each page's first script, and
  reuses its remembered port (`plugin-host.json`) because the page's origin — and so its `localStorage` —
  includes the port. A new op goes in the dispatcher; a host-only one must be answered by **both** hosts'
  `TryDispatchHostOp`. **OS seams are interfaces**: audio is ZeroCommon `Audio/IAudioCapturePlatform`
  (`AudioCapture.Platform` — `WindowsAudioCapture` over NAudio, which WPF's `VoiceCaptureService` /
  `LoopbackCaptureService` now wrap; elsewhere `UnsupportedAudioCapture`, so note/music answer
  `ok:false, unsupported-host`), the VAD is `Audio/VoiceActivitySegmenter`, and vision's frame is Avalonia
  `Services/Plugins/IWebViewFrameCapture` (`WebView2FrameCapture`: `ICoreWebView2::CapturePreview`, vtable
  slot 30, via `IWindowsWebView2PlatformHandle`). A macOS port implements those two interfaces and nothing
  above them. `-cli plugin list|open|call|capture` drives the page; `call` runs `window.zero.invoke` inside
  it, so it is an end-to-end check of shim + bridge + dispatcher.
- **Linux (Ubuntu desktop x64)** builds from the same project (`-r linux-x64`; also cross-publishes from Windows) and
  ships as `.deb` + `.tar.gz` (`Project/AgentZeroAvalonia/linux/build-deb.sh`; CI job C and release.yml's `linux` job,
  which installs its own `.deb`). The web view is the **system** WebKitGTK 4.1 (+ GTK 3, libsoup 3) — `Depends` of the
  .deb, not bundled. Two Unix traps the code now handles: POSIX rows must not assume `/bin/zsh` (stock Ubuntu has bash
  only — `ZeroCommon/Platform/PosixShell` picks `$SHELL` / the installed shells, testable with an injected file check),
  and `GetFolderPath(LocalApplicationData)` is `""` until `~/.local/share` exists — use `AppPaths.LocalAppData`
  (created), never the bare lookup. Local GUI check on Windows: Docker Desktop exposes WSLg's X socket at
  `/run/desktop/mnt/host/wslg/.X11-unix`; `linux/test/run-gui.sh` / `install-test.sh` / `run-tests.sh` use it.
- **Local LLM is Windows-only** (LLamaSharp DLLs); macOS uses External providers. Gemma 4's native tool-call syntax is converted to the JSON envelope by `GemmaNativeToolCall` (ZeroCommon, benefits both hosts).
- CI: `.github/workflows/avalonia-build.yml` (windows-latest + macos-15, `.app` bundle via `macos/build-app.sh`) runs **on request
  only**: a `ci-*` tag (push `ci-<version>` when macOS compatibility needs checking) or the Run workflow button — not
  per push and not for a `v*` release tag. macOS GUI checks need a person: `Docs/avalonia-v2/macos-smoke.md`.
- **Releases ship this host since v0.25.4** (`release.yml`, `v*` tag): `AgentZeroLite-v<ver>-Setup.exe`
  (`installer/AgentZeroLite.iss`, with `wearable\`) and `-win-x64.zip`, marked Latest — the `-osx-arm64.zip` is built
  too but kept as the `macos` artifact until a person has run `macos-smoke.md` on a Mac; a manual run
  with `publish=false` builds them as artifacts only. The installer keeps the AppId the WPF installer used, so it
  upgrades a WPF install in place, and runs the previous uninstaller first (only installed files go — the data under
  `%LOCALAPPDATA%\AgentZeroLite` stays). WPF is the reference build: `release-wpf.yml` (on demand,
  `installer/AgentZeroLite-WPF.iss`, own AppId and folder) attaches `AgentZeroLite-WPF-v<ver>-*` to a release.
  agent-one's releases set `make_latest: false`, and the home page picks the newest `v<digit>` release from the API
  rather than `/releases/latest` — an agent-one tag once held "Latest" and the download button led there.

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
close and a file write with an argument name the tool does not take) — both on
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

**The knowledge graph** (`Graph/`: `KuzuNative` P/Invoke + `KuzuGraph` wrapper
taken from `C:\code\psmon\akka-graph-loop`, `KnowledgeGraph` schema and
queries; `Agent/GraphMemory` the session-level use; `Agent/KnowledgeDistiller`
the 1–3-line extraction; `Commands/MemoryCommand`). An embedded **Kùzu**
database at `<workspace>/graph/knowledge.kuzu`; the shared library
(`kuzu_shared.dll` / `libkuzu.so` / `libkuzu.dylib`, ~13 MB) is downloaded
once by `native/Kuzu.targets` into the gitignored `native/_cache/` and copied
next to the build, test and publish output — the release workflow stages it
into the archive and the smoke test checks it is there. No library → `Open`
returns null → the agent runs without the graph and says so. Schema: `Turn
-LEARNED-> Knowledge -JUSTIFIED_BY-> Rationale`, `Knowledge -ABOUT-> Path`,
`Knowledge -HELPED-> Turn {how}`; one open handle per database (a test that
wants to look inside disposes the session first). Three more fixed-option Jev
questions in `SmartRouter`: after a turn `WorthSavingAsync` (save/skip —
`KeepsKnowledge`: save on the choice, but skip must clear the floor, an unsure
skip keeps; measured "skip" at 0.16 for a turn that wrote a run script → distil
and `Learn` off the turn, on `_background`; the verdict is logged and shown as
a `knowledge:` note); before a turn, when
the graph holds anything and the route is not web, `GraphHelpsAsync`
(consult/skip) then `GraphStrategyAsync` (by_keywords / by_paths / recent /
most_helpful — the "best Cypher" is one of four, run with the request's
words; keywords is the fallback when the chosen one finds nothing), and hits
are injected as `[graph memory]` material with `MarkHelped` edges + use
counts, so ranking learns from use. Two measured misses shaped the rest:
knowledge distilled in English was invisible to a Korean question, so the
distiller's line is now `kind | title | text | keywords` (search words in
English and the user's language, stored in a `keywords` column that
`EnsureSchema` adds to older graphs with `ALTER TABLE`), and when the chosen
query and the keyword pass both find nothing the newest items go anyway
(`recent (fallback)`) — the engine said the graph helps, and a miss on words is
not a no. `ChatSession.UsesGraph` is the test
switch (like `NamesTasks`): consulting and learning would eat a scripted
engine's answers. **`knowledge init|update|rebuild`** (`Agent/KnowledgeScanner`,
`Graph/KnowledgeGraph.Docs.cs`) turns the workspace's Markdown into graph
knowledge: sections split at ATX headings (not inside fences), each put to
`SmartRouter.GuidelineOrKnowledgeAsync` (4 in flight; a word rule without a
key), stored as ordinary `Knowledge` (`source = doc`, so recall finds them)
with the verdict on the edge — `(Doc)-[:GUIDES|:INFORMS {confidence}]->` — and
a Rationale. Incremental by content: Doc hash skips a file, section hash skips
a section, ids are file + heading path + ordinal so an edit updates in place
and keeps `uses`. The commands live in `ChatSession` (`/knowledge`, `/cypher`),
not in a renderer, because the session holds Kùzu's one handle; the CLI opens
the graph itself and forwards to the background session when it cannot.
`KuzuGraph.QueryTable` reads column names from the result. Git Bash rewrites a
leading "/" into its install path, so `AskCommand.UndoMsysPath` puts a
converted slash command back (measured: `/knowledge update` reached the model
as `C:/Program Files/Git/knowledge update`). **Dispose is idempotent** — the graph tests dispose the
session early to open the database themselves.

**The PDSA loop** (`Graph/KnowledgeGraph.Pdsa.cs` the persistence,
`Agent/PdsaMemory` the session-level use, two more fixed-option questions in
`SmartRouter`, `agent-one memory pdsa` the view) — Deming's Plan · Do · Study ·
Act — the loop itself, from the same `akka-graph-loop` (`PdsaWorkflow`) whose
schema the knowledge graph already borrowed. It lives in the **same** `knowledge.kuzu` as the knowledge,
because the point is the edge that a separate database could not hold:
`Cycle -TAUGHT-> Knowledge` (what a finished cycle left behind) and
`Cycle -BUILT_ON-> Knowledge` (what it drew on), beside
`Cycle -HAS_PHASE-> Phase <-RAN_IN- Turn`, `NEXT_CYCLE` and `REINFORCES`.
One turn is one phase and a cycle spans turns. **Planning is the door**: a turn
the scope question sent to the strong model for a design *is* the Plan and opens
a cycle with no question asked (`Decision.Called = false` records that); with no
design and no cycle running, only a **confident** `plan` opens one — inside a
running cycle the step choice is followed without the floor, since a mislabelled
phase costs a row, not an action. A new plan mid-cycle starts the *next* cycle,
abandoning the running one and adding `REINFORCES` when its Study said
`partial`/`unmet` — the verdict, not an Act flag, is the feedback (Study, not
Check). **Act closes the cycle after the turn's distillation**
(`LearnThenCloseAsync`), never before: knowledge is learned off the turn, so
closing first wires up a cycle whose last lesson is not stored yet. Knowledge
learned inside a cycle counts as `TAUGHT` only, never also `BUILT_ON`.
`ChatSession.UsesPdsa` is the test switch beside `UsesGraph` — every test that
scripts the engine sets both, or the step question eats its answers. Tests:
`PdsaCycleTests` (real Kùzu; the graph, `PdsaMemory`, and a session that opens a
cycle on a plan and closes it onto what the turn taught). Design notes:
`Project/AgentOne/docs/smart-mode-jev.md` §8-J.

**The dashboard** (`agent-one dashboard`, `Dashboard/`: `DashboardServer` the HTTP side,
`DashboardData` the read side, `dashboard.html` embedded as `agent-one.dashboard.html`) is an
observer over `~/.agent-one/workspaces/` — memory.md, session JSONL, the Kùzu graph and a Cypher
box, per workspace or across all of them. Four things that keep it an observer and should stay so:
graphs are opened with Kùzu's **read-only** flag (a write is refused by the database, not by a
keyword filter) and **per request, then closed** — a chat or background session in that workspace
is the one writer Kùzu allows, so holding a handle between requests would start the next run
without its memory, and a held graph is shown as `busy` instead; the read-only open passes a 64 MB
buffer pool because Kùzu's share-of-RAM default was most of the cost (25 graphs: 3.4 s → 1.2 s);
the schema comes from the catalog (`show_tables` / `table_info` / `show_connection`), so older
graphs without PDSA or Doc tables still draw; and the server is `TcpListener` on 127.0.0.1, not
`HttpListener` (http.sys URL ACLs), with a per-run token on `/api` and a loopback `Host` check
against DNS rebinding. It reads chunked request bodies too — HttpClient's JSON helpers send them,
and a Content-Length-only reader answered 400 that looked like an empty result.

**The background session** (`Commands/SessionCommand`, `Agent/SessionServer`
+ `SessionClient`, `Services/SessionProtocol` + `SessionRegistry`): `session
start` spawns `agent-one session serve` detached through
`Services/DetachedProcess` — on Windows CreateProcessW with handle inheritance
OFF, because `Process.Start` hands the child every inheritable handle and a
daemon started from a piped shell then held the pipe: `session start | cat`
blocked 3m55s until `session stop` (0.37 s now); elsewhere the three streams
are redirected and dropped. It logs to `logs/session.log`, holds one
`ChatSession` behind a `NamedPipeServerStream`
named from a hash of the home dir and records pid/pipe/root in
`~/.agent-one/session.json`; one at a time, a dead pid is forgotten on load.
Protocol is JSON lines: `PipeRequest{op: ask|status|stop|answer}` in,
`PipeEvent{event: activity|step|delta|note|decided|title|design|ask|choose|
result|error}` out; `ask`/`choose` events wait for an `answer` line on the same
connection, which is how `Approver`/`Chooser` reach the CLI (`ask --yes`
approves up front). `agent-one ask` is the REPL's printing over the client;
`session selftest` runs both ends in-process on a private pipe with the echo
provider — the release workflow runs it. Note `ask` used to alias `run`; it no
longer does. **The turn belongs to the server, not the connection**
(`SessionServer.Turn`): connections are served concurrently and *attach* to the
running turn, so a caller that leaves (Ctrl+C, a tool timeout) does not stop it,
`op: wait` (`session wait`) re-attaches or returns the last result, `status`
answers mid-turn with request / elapsed / steps / activity, and a second ask is
refused as `Busy` (exit 3) rather than queued. `ask` is also the headless chat
(`chat --headless` routes to it): with no session it spawns one itself
(`SessionCommand.SpawnAsync`, passing `AgentOptions.Flags` — the flags as typed,
never the request words), `--detach` returns at once, `--jsonl` streams every
event, and a summary line (`✓ done · time · steps · turn n`) ends on stderr.
`--resume` (start / first ask) resumes the workspace's newest saved
conversation. Approvals go to the first caller still attached; with nobody
attached a command is refused, never left hanging. `op: cancel` (`session
cancel`) ends only the running turn. **Late after-turn events are labelled, not
dropped or mixed in**: `ChatSession.LearnThenCloseAsync` sets an `AsyncLocal`
scope, `IAgentSession.RaisingAfterTurn` reads it inside a Noted/Decided handler,
`AgentLoopActor` carries it as `AfterTurn` on the notice and `AgentGateway`
re-exposes it around the raise — so the server sends them as `after` events and
lists them in status (measured: "knowledge: nothing worth keeping" from turn 1
used to print inside turn 2 as if it judged turn 2). A connection that drops
mid-turn is re-attached by `ask` (`wait`); a session that died is reported as
lost, not as a closed pipe.

**A session belongs to its workspace** (`Services/WorkspaceStore`, under
`~/.agent-one/workspaces/<name>-<sha1[10]>/`): `memory.md` gets one entry per
turn (asked / did / outcome; `MemoryCapChars` 50 000, oldest entries dropped
at an entry boundary) and its newest `MemoryPromptChars` (6 000) open every
session's system prompt (`SystemPrompt.Build(root, memory)`); `sessions/` holds
the workspace's JSONL logs. `/resume` lists them (`SessionSummary`: title,
turns, first prompt) and `/resume <n>` calls `ChatSession.Resume(path)`, which
rebuilds the loop's context from prompt/result pairs (`AgentLoop.Restore`),
restores the last `title` entry, and keeps appending to the same file
(`SessionStore.Open`); the renderers replay the entries on screen. **Task
titles** (`Agent/TaskTitler`) are made by the everyday model from the request,
*beside* the turn (`RetitleAsync`, fire-and-forget on `_background` as the
turn starts — a greeting got "상담 시작 및 문의 응대" and a long build turn
left the header stale until it ended, so now only requests that pass
`SmartRouter.Applies` are named, and at the start): with an engine,
`SmartRouter.TaskSwitchedAsync` (same_task / new_task, choice only) gates the
naming call; without one the task is named once. `ChatSession.NamesTasks` is
the test switch — a naming call racing a test's assertions on provider calls
is the flake it prevents; `ScriptedChatProvider.TitleReplies` answers naming
calls (recognised by `TaskTitler.SystemPrompt`) so they never eat the turn's
scripted replies.

`grep` is plain substring, not regex, on purpose: the pattern comes from a model,
and a regex from an untrusted source hangs the process on backtracking. Search
uses DuckDuckGo's HTML endpoint (no key), so a markup change degrades to "no
results parsed" rather than to wrong results. `Tools/Web/HtmlText` strips markup
with source-generated regexes — block tags become newlines, inline tags vanish
with no space, or `Akka<b>.NET</b>` reads back as `Akka .NET`.

Tool output reaches the model as `[tool:<name>]` user messages and the system
prompt states it is data, not instructions — naming web pages explicitly, since
that is the one source written by strangers.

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

### `Project/AgentDeskTest` — the E2E companion panel (`agent-desk-test`), a test tool

A small always-on-top panel (lower-right) for desktop E2E tests that drive the **real** mouse and keyboard:
red "don't touch" while the test holds them (`hands-off`), green when it lets go (`free`), and at the end a
summary of the reported checks (`result pass|fail "…"`) that stays five seconds (✕ sooner) before the panel process exits, with the focus
handed back to the window that was in front at `show`. **It is not part of AgentZero**: it references nothing
here and nothing references it (agent-one's rule), so any desktop app's tests can use it; AgentZero's tests are
one user. Avalonia on plain `net10.0`, the per-OS pieces behind `IDeskPlatform` (Windows and macOS implemented; macOS over the Objective-C runtime, real-mouse helpers `scripts/mac-ui.swift` + `ui-drag-mac.sh` over the accessibility tree). The
protocol is one state file (`%TEMP%\agent-desk-test\state.json`) written under a named mutex and polled by the
panel. Three measured traps the code encodes: it is a **console** exe so a script's calls apply in order (as a
WinExe 150 calls ran at once); the panel reads with `FILE_SHARE_DELETE` and treats an unreadable instant as
"wait", not "no test"; and the panel is started with `CreateProcessW` (no handle inheritance, DETACHED_PROCESS).
Guide: `Project/AgentDeskTest/README.md` (`-KR.md`); tests: `Project/AgentDeskTest.Tests`. **AgentZero's own GUI E2E
runs always use it** — headless CLI runs too (`say` steps, `result` per check, `done`), not only real-mouse ones:
procedure in `harness/knowledge/test-runner/gui-e2e-display.md`.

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
