# Avalonia: testing, plugins, capture, remote, Discord, MCP

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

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
  workspace (`harness/knowledge/test-runner/gui-e2e-display.md`). **On a cluster server the gateway drives the clients
  too** (2026-12-20, `Chat/ClusterChatTerminals`): a client's tab is `<nodeId>~<uid>` in `<node> ▸ <workspace>`, and the
  gateway calls only `IChatTerminals`' **async** members (a client's tab is a round trip; the sync ones may run on the UI
  thread) — a new gateway feature must too. `/az ws` lists running tabs first. Starting / resuming / reading the answer of
  a client's tab are the cluster commands `start` / `sessions` / `reply` (`ClusterCommandKinds.Since2612`): the client
  must be updated as well, an older one is named as the one to update. One server and one bot at a time: E2E takes both
  over from the installed GUI and gives them back (`Docs/scripts/discord-cluster-e2e.ps1`, `-Restore`).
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
