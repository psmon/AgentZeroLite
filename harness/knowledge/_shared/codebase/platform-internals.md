# Platform internals: actors, IPC, persistence, terminal

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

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

### Akka shutdown quirk
`ActorSystemManager.Shutdown()` is fire-and-forget by design. Previously `ShutdownAsync().GetAwaiter().GetResult()` on the UI thread deadlocked the `synchronized-dispatcher` (which needs to post back to the UI thread), leaving the process alive and the single-instance mutex held. The Akka config sets `coordinated-shutdown.exit-clr = on` so CLR termination happens from the shutdown phases, not from user code.

### CLI ↔ GUI IPC
`AgentZeroLite.exe -cli <cmd>` talks to the running GUI over `WM_COPYDATA` with marker `0x414C "AL"` (send side in `CliHandler.cs`, receive in `CliTerminalIpcHelper.cs` / `MainWindow`). The GUI writes JSON responses to named memory-mapped files with the `AgentZeroLite_*` prefix; the CLI side polls (default 5s timeout; `--no-wait` skips the wait entirely). Helper wrapper: `Project/AgentZeroWpf/AgentZeroLite.ps1` (launches with `-NoNewWindow -Wait` to make stdio visible).

The `web` command group (M0032, `Services/Browser/WebCliCommands.cs`) is the one group whose GUI handler answers **asynchronously** (a navigation takes seconds and WndProc must return at once). Two guards keep the polling CLI honest: `HandleWebCommand` clears its MMF synchronously before the work starts, and the reply echoes the request's `req` id, which the CLI insists on. Default `--timeout` for the group is 45 s.

### CLI test skills (agent-facing usage guides)
`.claude/skills/agentzero-cli/` is a **guide-level skill authored to exercise the `-cli` surface** — it teaches an agent to locate the exe (the running GUI's own exe first — each exe reaches only its own kind of GUI, a Debug Avalonia build only a Debug GUI — then the Avalonia Debug build, then installed / Store, then the WPF reference build; the command map marks which verbs each host has), invoke it on Windows (WinExe → `Start-Process -NoNewWindow -Wait` or the `.ps1` wrapper), drive terminal tabs, run the handshake / `DONE()` reverse channel and two-terminal discussion loop, and use the native `os` control verbs. It's a testing/dev aid, not product code; `dotnet` builds ignore it. `scripts/find-cli.ps1` resolves the exe by priority; `references/` holds the full command + interaction detail. `codex/prompts/agentzero-cli.md` is the project-bundled Codex analog (Codex has no `skills/` auto-discovery — copy/symlink it into `~/.codex/prompts/` to get `/agentzero-cli`). Both stay thin pointers to `-cli help agentzero` so they can't drift from the binary. Official plugin packaging is tracked separately.

### Persistence
EF Core + SQLite. DB file: `%LOCALAPPDATA%\AgentZeroLite\agentZeroLite.db`, created/migrated by `AppDbContext.InitializeDatabase()` on first run. **Migrations live in `Project/ZeroCommon/Data/Migrations/`** — the `AgentZeroWpf/Data/Migrations/` folder exists but is empty; don't scaffold into it. Seeded `CliDefinition` rows (CMD, PW5, PW7, Claude, Codex, AgentOne, Netclaw — POSIX hosts get zsh/bash instead of the three Windows shells) are marked `IsBuiltIn = true` and must not be deletable from the UI. The three Windows shells come from the migration's `HasData`; the **agent CLI profiles are seeded at runtime and checked one at a time** (`EnsureDefaultCliDefinitions` + `AgentCliTools.All`), because a single "already seeded?" guard would see the Claude row every existing database has and never add a newly shipped built-in. The agent profiles launch through **PowerShell 5** (`powershell.exe -NoExit -Command <tool>`) on Windows and zsh elsewhere — AgentOne as `agent-one chat` and Netclaw as `netclaw chat` (`AgentCliTool.LaunchArgs`), because their bare commands print help (or manage a daemon) instead of opening the agent — not the tool directly, so the tab survives the agent exiting. Whether the tool is actually installed is `AgentCliTools`' question, not the row's: see *Agent CLI install* in `avalonia-host.md`.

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

## Build, IDE debugging and single exe — full notes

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

