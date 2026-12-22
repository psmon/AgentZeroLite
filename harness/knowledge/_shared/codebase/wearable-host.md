# Wearable host and watch firmware

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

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
*Chat capture* in `avalonia-features.md`), but the watch's toolbelt does not route them yet. Two measured traps the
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
