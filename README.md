# AgentZero Lite

**A desktop home for the command-line AI agents you already use — Claude Code, Codex and any shell, side by side in one window.**

> 🇰🇷 한국어: [README-KR.md](README-KR.md)

![AgentZero Lite — Claude Code and Codex working side by side, with their live state in the sidebar](Home/readme/main.png)

Open Claude Code, Codex, PowerShell or any other CLI in real terminal tabs, arrange them in split
panes, and keep each project in its own workspace. AgentZero Lite tells you which agent is working,
which one is waiting for you and which one is done; a built-in assistant can read the terminals
and drive them for you; and everything is scriptable from any shell.

No account, no telemetry — your settings and history stay on your PC. Open source.

🎬 Demo — driving Claude and Codex in parallel:

<a href="https://www.youtube.com/watch?v=Bpj8n29W6wY"><img src="https://img.youtube.com/vi/Bpj8n29W6wY/mqdefault.jpg" width="240" alt="Watch on YouTube"></a>

## Install

| Edition | Where | Notes |
|---|---|---|
| **Microsoft Store** (recommended) | [apps.microsoft.com/detail/9NRHDFMD38H7](https://apps.microsoft.com/detail/9NRHDFMD38H7) | Windows 10/11 x64. Updates itself. |
| Windows installer | [Releases](https://github.com/psmon/AgentZeroLite/releases/latest) → `AgentZeroLite-v<ver>-Setup.exe` | Self-contained, no .NET to install. |
| Windows portable | Releases → `AgentZeroLite-v<ver>-win-x64.zip` | Unzip and run. |
| **macOS (Apple Silicon) — TestFlight beta** (recommended) | [testflight.apple.com/join/j6yhYKsa](https://testflight.apple.com/join/j6yhYKsa) (install the TestFlight app first) | The App Store build, through Apple's beta review, while the Mac App Store edition is in review. TestFlight updates it. No local LLM, no Remote. |
| macOS (Apple Silicon) — .pkg test build | Releases → `AgentZeroLite-v<ver>-osx-arm64.pkg` | Signed and notarized, with Remote. No local LLM. |
| Ubuntu (x64) — test build | `curl -fsSL https://psmon.github.io/AgentZeroLite/Home/install-linux.sh \| bash` | `.deb` from the newest release. |

The Store edition keeps its data (database, settings) inside its package, separate from a
Releases install. Home page: <https://psmon.github.io/AgentZeroLite/Home/>

---

## What you get

### Terminals for your agents — tabs, split panes, workspaces

- **Real terminals.** Each tab is a Windows pseudo-console (ConPTY) drawn by xterm.js — Claude Code,
  Codex, Hermes Agent, netclaw, PowerShell, CMD or any program you add. On macOS and Linux it is a
  real PTY with zsh or bash.
- **Split panes.** Split right or down, move tabs between panes, or detach a terminal into its own
  window and dock it back — it keeps running and keeps its screen.
- **Workspaces.** One per project folder, each with its own tabs and layout, restored the next time
  you open the app. The sidebar shows the folder's git branch and lists its worktrees — including
  the ones Claude Code and Codex create — so you can switch to one with a click.
- **Find in terminal** (Ctrl+Shift+F) across the whole scrollback, with match case and regular
  expressions.

### Know which agent needs you

The **ACTIVE SESSIONS** list in the sidebar (top screenshot) shows every running terminal across
all workspaces as *working*, *waiting for you* or *done*. For Claude Code, Codex and Hermes Agent
the state comes from what each agent records about itself, not only from the screen, so a turn that
is still running stays *working* until it really ends. When an agent finishes or asks a question, a
small popup appears in the corner of the screen and the taskbar button flashes; click it to jump
to that terminal (Settings → Notifications). Any program that sends a standard terminal
notification shows up the same way.

### Resume a conversation when its terminal opens

![Resume a previous Codex session — the agent's own conversations for this folder, newest first](Home/readme/resume.png)

Opening a Claude Code or Codex tab offers the conversations that agent already has for this folder,
newest first, with their title and first prompt — or a new session. "Don't ask again" turns it off
per agent.

### Agent CLIs checked and installed for you

![Settings → CLI definitions — the built-in agents, and whether each one is installed](Home/readme/agent-cli.png)

Settings → CLI definitions holds the shells and agents the `+` menu can open. Selecting a built-in
agent (Claude Code, Codex, AgentOne, netclaw, Hermes Agent) checks whether it is installed and
offers to install it — with npm, or with the vendor's own install script for netclaw and Hermes.
Add your own entries for any other command, such as a second Claude account.

### AgentBot — an assistant that reads and drives your terminals

![AgentBot in AI mode reads the Claude and Codex terminals and sums up what each one just did](Home/readme/agentbot.png)

The **BOT** panel at the bottom sends what you type to the terminal in focus, and has three modes:

| Mode | What it does |
|---|---|
| **CHT** | Types your text into the active terminal. |
| **KEY** | Passes keys straight through — Ctrl+C, arrows, Tab. |
| **AI** | An agent that reads the terminals, sends them input, waits for the answer and relays work between agents. |

AI mode runs on a **local model on your PC** (Windows) or on **any OpenAI-compatible endpoint** you
set in Settings → LLM, and can call tools from **MCP servers** you add and allow one by one in
Settings → MCP. You can also **talk to it**: the microphone button transcribes as you speak, on your
PC (NVIDIA Nemotron streaming speech recognition — Korean, English and many more languages).
Settings → Voice also has on-device text-to-speech voices; models are downloaded once from there.

### Code view, git log and diff review

![The code view under the terminals: the workspace's files with syntax highlighting](Home/readme/code-view.png)

The **CODE** tab (📄 on the left bar, or Ctrl+Alt+E) browses the workspace's files: VS Code
syntax highlighting, images that fit the panel, and Markdown rendered with Mermaid diagrams.
New and deleted files show up when you open or select a folder.

![The code view in its own window, rendering a Mermaid diagram from a Markdown file](Home/readme/code-window.png)

Float it into its own window beside your terminals, pin it on top, and bring it back with
**Dock back**.

![GIT LOG — the workspace's recent commits](Home/readme/git-log.png)

**GIT LOG** lists the workspace's recent commits, read with your local git. **DIFF** shows the
working tree's changes, new files included; add a note to any line and send all the notes to the
agent in the terminal or to AgentBot.

### Agent Stage and other plugins

![Agent Stage — Claude and Codex working, with Claude's two Explore sub-agents around it](Home/readme/agent-stage.png)

The **Plugins** page (🧩) runs web plugins inside the app. **Agent Stage** draws each workspace as a
stage and each terminal as an agent that animates while it works, pulses when it needs you, and
shows the sub-agents Claude Code, Codex and Hermes start as a crew around it. When a Claude works in a
garden harness ([harness-kakashi](https://github.com/psmon/harness-kakashi)), its experts are drawn as
experts: a sub-agent launched as one is a hexagon labelled with its persona, and an expert the
conversation takes on itself is an emblem worn at the avatar's side. Click an agent to jump
to its terminal. Its second page, **Monitor**, shows the progress of long jobs and the machine's load.
A job (a backup, a render, a wait on a generator) shows up when it writes `.local/progress/<id>.json`
in a workspace or one of its worktrees. The load panel shows CPU, GPU, memory, and each physical
internal drive's free space and activity. Network and USB drives are left out. Switch pages with the
header tabs or the 1 and 2 keys, or let them turn on their own every few seconds. Other official
plugins — Voice Note (speech-to-text with speaker labels), Agent Band (live music recognition), token
dashboards — install from the list on the same page, or from a GitHub folder or a `.zip`. One plugin
runs on the page at a time; opening another closes it. A plugin detached into its own window keeps
running until that window is closed.

### Command palette, budget and shortcuts

![Command palette — jump to any terminal, workspace, page or command](Home/readme/palette.png)

- **Command palette** (Ctrl+Shift+P) — jump to any terminal, workspace, page or command.
- **Budget** — what the agents in your terminals have cost this month, by model and by project,
  against an optional monthly cap; the month's spend is on the status bar. Prices are editable.
- **Shortcuts** — Settings → Shortcuts changes the keys.

### Use the terminals from your phone — Remote (download edition)

Start the server on the **📡 Remote** page and a phone or another computer on the same network can
watch and type into this PC's terminals from a browser. A browser pairs once with a one-time code
issued in the app (8 digits, five minutes) and keeps a key afterwards (the app stores only its hash;
revoke it from the page at any time). The terminal is drawn at the PC's own columns and rows, with
buttons for the keys a phone lacks — Esc, Tab, Ctrl+C, arrows — and a field for sending a line.
Nothing listens until you start it. **Only the Releases builds have it** (installer, portable, macOS .pkg,
Ubuntu); the Microsoft Store and Mac App Store / TestFlight editions leave it out.

### Teams, Slack and KakaoTalk conversations as text — Chat capture (Windows download edition)

Pick a chat window on the **💬 Chat capture** page — from the list of open Teams, Slack and KakaoTalk
windows, or by dragging the ⊕ onto it — and it scrolls back through the whole conversation, reading it
into text (chat or document order, optionally only between two dates); the text is also saved to a
file. It uses the mouse wheel and keys in that window while it runs (KakaoTalk is read with Ctrl+A /
Ctrl+C, and the clipboard is put back). With **Settings → LLM → AGENT LOOP → Desktop control** on (off by
default), AI mode gets the desktop tools too — windows, the UI Automation tree, mouse, keys and
`chat_read` — so the agent can find a channel, open it, read it and, when you ask, answer in it. Every
action goes to an audit log. **Windows installer and portable only**; the Microsoft Store, macOS and
Ubuntu editions leave it out.

### Scriptable from any shell

Everything above can be driven by a script — or by another agent — through the same executable:

```powershell
AgentZeroLite.exe -cli terminal-list                          # workspaces and tabs
AgentZeroLite.exe -cli terminal-send 0 1 "run the tests"      # type into workspace 0, tab 1
AgentZeroLite.exe -cli terminal-wait 0 1 --until done         # wait for the agent to finish
AgentZeroLite.exe -cli terminal-read 0 1 --last 2000          # read what it answered
AgentZeroLite.exe -cli bot-ask "what is the Codex tab doing?" # ask AgentBot in AI mode
```

| Command | What it does |
|---|---|
| `status`, `terminal-list` | App state; workspaces and their tabs |
| `terminal-send` / `terminal-key` / `terminal-read` / `terminal-wait` | Type, press keys, read the screen, wait for an agent state |
| `terminal-alias` | Name a terminal and target it with `--alias <name>` |
| `agent-state`, `attention` | Each terminal's agent state; the "needs you" notifications |
| `layout` | Split, move and focus panes; switch workspaces |
| `bot-chat`, `bot-ask` | Post into AgentBot; ask it a question in AI mode |
| `code`, `worktree`, `plugin`, `mcp` | Code view, git worktrees, plugins, MCP servers |
| `cost` | This month's agent spend (no GUI needed) |
| `remote` | Remote server status, start / stop, issue a pairing code (download edition) |

`AgentZeroLite.exe -cli help` prints the full list, and `-cli help agentzero` is a guide written
for agents — teach it to a Claude or Codex tab once and the agents can talk to each other's
terminals.

---

## Privacy

AgentZero Lite has no account and sends no telemetry. Terminals, settings and history stay on
your PC, and API keys you enter are encrypted at rest (DPAPI on Windows). [Privacy policy](https://psmon.github.io/AgentZeroLite/Home/privacy-policy.html)

## Build from source

```bash
dotnet build Project/AgentZeroAvalonia/AgentZeroAvalonia.csproj -c Debug
Project/AgentZeroAvalonia/bin/Debug/net10.0/AgentZeroLite.exe
dotnet test  Project/AgentZeroAvalonia.Tests/AgentZeroAvalonia.Tests.csproj
dotnet test  Project/ZeroCommon.Tests/ZeroCommon.Tests.csproj
```

.NET 10 SDK. A Debug build runs beside an installed release with its own data. macOS and Linux
builds, packaging and the architecture are in [README-Avalonia.md](README-Avalonia.md).

## More

| Document | What it covers |
|---|---|
| [README-Avalonia.md](README-Avalonia.md) | The official host: stack, builds for Windows / macOS / Linux, Store packaging, design |
| [README-EX.en.md](README-EX.en.md) | Extended manual of the WPF reference build (features not yet ported to the Avalonia host are described here) |
| [Project/AgentOne/README.md](Project/AgentOne/README.md) | `agent-one`, an experimental standalone CLI agent from this repository |
| [Docs/avalonia-v2/microsoft-store.md](Docs/avalonia-v2/microsoft-store.md) | Microsoft Store submission history (Korean) |

Issues and questions: <https://github.com/psmon/AgentZeroLite/issues>

---

🚧 **In preparation** · <https://blumn.ai/>

<sub>design coaching: bk-mon · dev: psmon</sub>
