# Avalonia host: build, terminal, profiles, installs, releases

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

### Cross-platform host — `Project/AgentZeroAvalonia` (M0033–M0040, merged 2026-09-19)

A second GUI host, Avalonia 12 on plain `net10.0`, that runs on Windows **and macOS** beside the WPF one. It shares ZeroCommon (actors, agent loop, stores, database). Guide + conversion playbook: `README-Avalonia.md` / `README-Avalonia-KR.md`; design and per-milestone findings: `Docs/avalonia-v2/DESIGN.md`.

**Strategy: Avalonia is the product; WPF is the reference build.** The conversion that ran M0033 → 2026-12 is
complete — see *Default host* in the root `CLAUDE.md`. New work starts and ends in the Avalonia host; a WPF-only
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
