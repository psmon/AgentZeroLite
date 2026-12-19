# Store listing — paste-ready text for Partner Center

Everything below is English (en-us listing). Review, then paste into the matching field.

## Product name
AgentZero Lite

## Short description (≤ 200 chars — used on smaller surfaces)
A multi-CLI shell for AI coding agents: terminal tabs for Claude Code, Codex and agent-one, split panes, workspaces, and an on-device assistant.

## Description
AgentZero Lite is a desktop home for the command-line AI tools you already use.

Open Claude Code, Codex, agent-one, netclaw, PowerShell or any shell side by side in real terminal
tabs, arrange them in split panes, and keep each project in its own workspace. The app
checks whether each agent CLI is installed and can install it for you with npm.

A built-in assistant can read what the terminals show, send them input, and relay work
between agents — running on a local model on your PC, or on any OpenAI-compatible
endpoint you configure. Everything is scriptable from any shell with
`AgentZeroLite.exe -cli`.

Your data stays on your PC: no account, no telemetry. The project is open source.

Support: psmon@live.co.kr, or open an issue at https://github.com/psmon/AgentZeroLite/issues

## What's new in this version (1.35.0.0 — submission 33)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Discord + Cluster: when this PC is a Cluster server and the Discord remote is on, the terminals of the PCs joined to it are in the same Discord lobby, marked with the PC's name. Open one in a thread and use it like this PC's own: read the screen, type, press keys, answer an approval, open a new terminal there. Alerts (waiting for you, finished) come from those PCs too.
- /az ws now lists the running terminals first, the ones waiting for you on top, and folds the terminals that have not started into one line per workspace.
- Rename a terminal on another PC from the server: right-click it under REMOTESPACE or Active Sessions and choose Rename, or use the pencil button in the remote view.
- Starting, resuming, renaming and reading the agent's answer on another PC need that PC updated to this version too; an older one says so instead of failing silently.

## What's new in version 1.34.0.0 (submission 32)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- New: Turn history. Right-click a workspace, a worktree or a terminal tab → Turn history. Every agent turn that changed files is listed with the tab that made it, the time and the files, and its diff is one click away.
- Put files back: revert one file or a whole turn to how it was before that turn. If a file was changed again after the turn, nothing is written until you confirm.
- Works per git worktree: each agent's turns are listed with the tree it worked in, and turns of two agents that overlapped in one folder are marked.
- The snapshots are kept in the app's own data folder. Your repository is not touched: no commits, branches or stash entries are made, and a folder without git history works too (git must be installed).
- New on-device ear: Cohere Transcribe 2 Nano (Settings → Voice). It transcribes a finished sentence on your PC in 14 languages including Korean, with punctuation. About 490 MB, downloaded when you choose it.

## What's new in version 1.33.0.0 (submission 31)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- New: Cluster (link icon in the left bar). AgentZeros on your own network work as one: one PC is the server and the others join it as clients. The server sees each client's workspaces and terminals and can read a screen, type, press keys, answer an approval, and open or close a terminal there (CMD, PowerShell, Claude, Codex...).
- On the server the clients appear in the Terminals view itself: REMOTESPACE under the workspaces (PC, workspace, tab, each foldable) and remote rows in Active Sessions with the agent's state (working, waiting for you, done). A remote terminal opens in the main area under a REMOTE banner.
- A client finds servers on the network or takes an address, and joins with the cluster key the server made. Once admitted its window turns into a small one that shows who is driving it, with a Leave button.
- If the connection is lost a client retries for 10 minutes, then pauses until the server wakes it.
- Internal networks only (10.x, 172.16-31.x, 192.168.x); nothing goes to the internet. Every command is signed with the key. Off until you choose Server or Client.

## What's new in version 1.32.0.0 (submission 30)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- New: Settings → Decision AI. A judgement engine that sits beside the chat model. Give it a situation, a question and a short list of options, and it answers with one option and how sure it is (the full distribution). The chat model talks; this one judges.
- Two engines. Jev is TypeSafe's hosted engine, used with your own API key. If agent-one is installed, its key can be imported. The key is stored encrypted on this PC and only its last four characters are ever shown.
- Or run it on this PC: Mica 4B, an open model (Apache-2.0) that handles Korean and English, downloaded once (2.5 GB). It runs on the GPU in about 0.2 s, or on the CPU. On our 38 test questions (28 in Korean) it chose like the hosted engine on 37.
- A confidence floor decides when the answer is sure enough to act on and when a person should decide. Try a question on the page before you rely on it.
- Off by default. Nothing is sent anywhere until you choose Jev and enter a key.

## What's new in version 1.31.0.0 (submission 29)

- Agent Stage has pages. Page 2, Monitor, shows the progress of long jobs and the machine's load. A render, an analysis, a backup or a wait on a generator appears as a card when it writes .local/progress/<id>.json in a workspace or one of its worktrees. Each card shows a progress bar, the current step and the time left. Jobs from every terminal session appear together.
- Pinned to the bottom of the page: CPU, GPU and memory gauges with a three-minute trace, and each internal drive's free space and activity. Network and USB drives are left out.
- Switch pages with the header tabs or the 1 and 2 keys, or let them turn on their own every few seconds. The pages stop turning while the pointer is over them.
- The system load is read only while Agent Stage is open.
- The Plugins page runs one plugin at a time: opening another plugin closes the one on the page. A plugin moved into its own window keeps running until that window is closed. Its close button now closes the plugin rather than putting it back on the page.

## What's new in version 1.30.0.0 (submission 28)

- Discord remote (satellite icon in the left bar): connect your own Discord bot and one channel of your server becomes this PC's terminal lobby. /az ws lists the workspaces and terminals; pick one and it gets its own thread with the screen and the alerts (an approval waiting, a turn finished).
- Write in a terminal's thread and it is typed into that terminal. The agent's own answer comes back as a chat message (eyes reaction, "typing…", the answer, a check mark), and approval options arrive as buttons. Esc, Ctrl+C and the arrows are buttons too.
- Start terminals from Discord: New terminal picks a workspace and an agent, then a new conversation or a past one; a restored tab can be started, or reopen its last conversation, from its thread.
- Only the owner account you set can operate; others in the channel only watch. The app makes one outgoing connection to Discord, opens no port, stores the bot token encrypted, and connects nothing until you turn it on.

## What's new in version 1.29.1.0 (submission 27)

- Resizable sidebar: drag its right edge to make the workspace list wider or narrower, and drag the line between the workspaces and the sessions to share its height between them. Both sizes are kept the next time the app opens.
- Slim scroll bars throughout the app and in the terminals. They no longer widen over the content on hover, which used to cover the close button of a workspace row just as the pointer reached it.
- Larger close buttons on workspace rows and terminal tabs, highlighted on hover, and larger tool icons on the tab strips and the bottom panel.
- A floating AgentBot window now stays on screen when the main window is minimized.

## What's new in version 1.28.0.0 (submission 26)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Smart split: right-click a terminal tab and choose Smart split to see layouts that fit the number of terminals — side by side or stacked for two; one main pane beside the rest, columns or a grid for more — each drawn as a small preview with the tabs' names. Pick one and the panes take that shape; the tab you right-clicked gets the main pane.
- Gather all tabs into one pane, from the same menu, puts every terminal back into a single pane as tabs.
- Drag a tab to move it: along its tab strip to change the order, or onto another pane's strip. A bar shows where it will land, and the new order is kept the next time the app opens.
- When a restored Claude or Codex tab asks which session to resume, it can now be closed without starting anything (Close terminal, or the window's close button) — for a tab whose work is already done.

## What's new in version 1.27.5.0 (submission 25)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- A terminal follows Claude Code into a worktree however it got there. Entering an existing worktree by its path, or moving into one with a plain cd, used to leave the terminal marked as working in the main tree; the sidebar now reads the folder Claude is actually working in, and moves the terminal to that worktree.
- Claude's worktrees are the ones under the repository's .claude/worktrees folder; a terminal is not filed under a worktree Claude created somewhere else by mistake.
- A terminal changes worktree only after the move has been seen twice in a row, so a quick look into another folder no longer makes it jump back and forth.

## What's new in version 1.27.4.0 (submission 24)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- A terminal now belongs to the git worktree its agent works in. When Claude Code or Codex moves into a worktree, the sidebar marks that worktree as "here", the sessions of a workspace are grouped per worktree, and clicking a worktree goes to the terminal working there instead of opening a second workspace. The terminal's right-click menu names the worktree.
- Codex started with --worktree is recognised: its state and its worktree are shown like Claude's.
- Resuming follows the worktree: when a terminal starts again, the sessions that moved into a worktree are offered too, marked with the branch, and the agent starts in that worktree.
- One conversation, one terminal: a session that another running terminal already has open is marked "OPEN IN" and cannot be resumed a second time, so two agents no longer write the same conversation.
- Agent Stage shows a short worktree tag on an agent that works in one, and with "all workspaces" on, small workspace boxes list their terminals by name so they stay readable.
- Plugin authors can update a plugin without restarting the app (plugin sync / plugin reload from the command line).

## What's new in version 1.27.3.0 (submission 23)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- The assistant's conversation is easier to read: its answers are shown with headings, lists and code blocks, and what a tool was asked and what it returned appear as labelled fields and short lists instead of raw JSON. A failed tool stands out in red with its error open, long results fold away, and what you and the agents say is shown in a larger size.
- Two terminal agents can talk to each other through the assistant: ask it to have, for example, Codex and Hermes discuss a topic, and it passes each one's reply to the other, turn by turn. Long messages are now reliably sent to Codex, a reply that arrives while the assistant is busy is no longer lost, and each reply is attributed to the agent that sent it.
- When an agent in a terminal cannot run commands itself, the assistant notices and reads that agent's reply from its screen instead of waiting.

## What's new in version 1.27.2.0 (submission 22)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Agent Stage shows the experts at work: when Claude Code works in a folder with a garden harness (made by the harness-kakashi plugin), the experts it launches appear as gold hexagons named after their role, and an expert the conversation takes on itself is shown as an emblem at its side for that turn. The harness's name is shown beside the workspace and the header counts the experts on duty.
- At most five experts are drawn per agent; finished ones make room first, and a "+N" badge lists the rest when you hover over the agent.

## What's new in version 1.27.1.0 (submission 21)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Settings now open on Terminal, with CLI definitions and Shortcuts next. The terminal font is picked from the fonts installed on your PC (monospace ones first) with a live preview.
- New terminal definitions without memorising flags: pick a shell found on your PC (PowerShell 7 and Git Bash appear only when installed) or browse for a program, and type only the command to run, such as claude. The shell options that keep the terminal open are added for you, and the full command line is shown.
- LLM settings show only what applies to the backend you chose, with one Save and one Test for both — Test on the local backend loads the selected model first. For an external server, pick the model from the list the server reports; only chat models are listed.
- Sidebar: Active sessions sit right under your workspaces, and the current workspace's terminals are shown three to a row with the selected one highlighted.

## What's new in version 1.27.0.0 (submission 20)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Each Claude and Codex terminal now remembers the conversation it last ran — also after you start a new one inside the agent. When the terminal opens again, that conversation is offered first as "Continue this tab's session", so with several agent terminals in one folder you no longer have to guess which session was whose. The full list of the folder's sessions is still there to pick from.

## What's new in version 1.26.9.0 (submission 19)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Code view in its own window: float it beside your terminals, pin it on top, and bring it back with "Dock back".
- The code view's file tree now picks up new and deleted files when you open or select a folder, and refresh keeps your place — open folders, selection and scroll position stay where they were.
- Images in the code view fit the panel; switch to actual size with "1:1" or a double-click.
- Settings and Plugins use the full width of the window.
- Fixes: workspaces can no longer be lost when saving them fails partway; resuming a session is offered in terminals started through a profile command (such as a second Claude account).

## What's new in version 1.26.8.0 (submission 18)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Terminals now work on PCs without the Microsoft Edge WebView2 runtime (older Windows 10, LTSC/Server or managed installs): instead of a blank tab you see why, and one click installs Microsoft's runtime.
- Find in a terminal: press Ctrl+Shift+F to search the whole scrollback, with a match count, previous/next, match case and regular expressions.
- Any program in a terminal can now notify you — Gemini CLI, OpenCode, build scripts and others that send standard terminal notifications appear in the same corner popup, with their own message. Settings → Notifications.

## What's new in version 1.26.7.0 (submission 17)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Talk to the assistant: press the microphone button beside its input box and speak — your words appear while you are still talking and are sent the moment you pause. Speech recognition runs on your PC with NVIDIA's Nemotron streaming model (Korean, English and many more languages, punctuation included); download it once in Settings → Voice.
- Settings → Voice → Listen live shows the recognized words as you speak, to try a model and a microphone before using it.
- KittenTTS 2: a new on-device voice that speaks many languages, Korean included, on your GPU when it has one. Download it in Settings → Voice.
- Voice models now load when first used and stay ready, instead of loading again for every test.

## What's new in version 1.26.5.0 (submission 16)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Know when an agent needs you: when an agent in any terminal is blocked on a question or finishes its work, a small popup appears in the corner of the screen (click it to go to that terminal) and the taskbar button flashes. Settings → Notifications.
- Budget: see what the agents in your terminals have cost this month, by model and by project, against an optional monthly cap. The month's spend is on the status bar. Prices are editable, and the built-in prices now follow the current Claude models.
- Diff review: a DIFF tab beside the code view shows the workspace's changes, new files included. Add a note to any line and send all notes to the agent in the terminal or to the assistant. Files the assistant wrote in AI mode can be kept or reverted one by one.
- Command palette (Ctrl+Shift+P) to jump to any terminal, workspace, page or command, and Settings → Shortcuts to change the keys.

## What's new in version 1.26.4.0 (submission 15)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Hermes Agent (Nous Research) is now a built-in agent: a ready-made terminal profile, an install button when it is missing, and live status in Active sessions and on Agent Stage — working, waiting for your approval, done.
- Agent Stage shows the parallel sub-agents of Codex and Hermes as a crew around their terminal, as it already did for Claude.
- Fixed: a Codex tab could read as idle while it was working, with recent Codex versions.

## What's new in version 1.26.3.0 (submission 14)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Agent Stage knows a Claude tab by what runs in it, not by its name: a renamed tab, a second-account profile (such as a claude-sam command) or claude typed into a plain PowerShell tab now shows Claude ✳ — the same for Codex, AgentOne and Netclaw.
- A second Claude account (its own CLAUDE_CONFIG_DIR, e.g. ~/.claude-<name>) is now followed from its own status: working, waiting and done in Active sessions, and its sub-agent crew on Agent Stage.

## What's new in version 1.26.2.0 (submission 13)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Agent Stage: when Claude splits a job into sub-agents, they now appear as a crew around its avatar — each with its own colour and role name (lyricist, Explore, Plan …), work flowing along its tether while it runs, nested sub-agents fanned out beyond the one that started them, and a comet back to the parent when one hands in its report. Hover a crew member for its task, last tool, tool count and elapsed time. Read from Claude Code's own session records — nothing to set up.

## What's new in version 1.26.1.0 (submission 12)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Agent Stage (new official plugin): see your workspaces as stages and every terminal as an agent — Claude, Codex, AgentOne, Netclaw or a shell. While an agent works it animates (thinking ring, rising code, typing bars); it pulses red when it needs you and bursts when it finishes. Click an agent to jump to its terminal. Plugins page → Install official plugin → Agent Stage.
- The workspace you are in is now marked in teal in the sidebar — apart from the focused terminal's blue — and the sessions list names its workspace.
- Fix: long worktree names end in "…" and their close button no longer sits on the sidebar edge.

## What's new in version 1.25.9.0 (submission 11)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Git log: a GIT LOG tab beside CODE lists the workspace's recent commits — subject, author and age, the full message on hover. Read with your local git; the tab is off for folders git cannot read.
- Code view: select a folder to see its files with size, modified and created dates. The path button copies a relative or an absolute path; open shows the folder in File Explorer.
- Sidebar: right-click a workspace or worktree to open its folder or copy its path. The sidebar now scrolls when the bottom panel is tall, and a small arrow on the panel hides and shows it.

## What's new in version 1.25.8.0 (submission 10)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Agent status you can trust: ACTIVE SESSIONS now reads what Claude Code and Codex record about themselves, not only the screen. A working agent stays "working" for the whole turn, a question to you shows as "waiting", and a finished turn shows "done" within a second — until you look at it.
- Fix: a git worktree opened through a linked folder is recognised and nested under its repository.

## What's new in version 1.25.7.0 (submission 9)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Resume an agent session: when a Claude Code or Codex terminal opens, pick one of the conversations that agent already has for this folder (newest first, with its title and first prompt) — or start a new one. "Don't ask again" turns the question off per agent; Settings → Terminal turns it back on.
- Git worktrees in the sidebar: a workspace shows its branch and lists the repository's other worktrees under it — including the ones Claude Code (.claude/worktrees) and Codex create — so you can switch to one, or open it, with a click. New worktrees appear on their own.
- Fix: a terminal whose folder cannot be reached now starts in your home folder.

## What's new in version 1.25.6.0 (submission 8)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Code view: browse the workspace's files in a new CODE tab of the bottom panel, next to the bot (📄 on the left bar or Ctrl+Alt+E). Syntax highlighting with VS Code's grammars, images, and Markdown shown rendered — with Mermaid diagrams — or as source. It can float in its own window too.
- Plugins can be detached into their own window: pin it on top and set its opacity to keep a plugin beside your terminals. The spot is remembered per plugin.
- Fix: renaming a terminal tab now updates the tab strip and the session lists at once.

## What's new in version 1.25.5.0 (submission 7)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Detach a terminal into its own window and dock it back: right-click a tab → Detach to window, the ⤢ button on a pane, or Ctrl+Alt+F (Ctrl+Alt+D to dock). The terminal keeps running and keeps its screen; closing the window puts it back in its pane.
- Fix: the first output of a newly opened terminal (the start of its prompt) could be lost.

## What's new in version 1.25.4.0 (submission 6)
Paste into Store listings → English → "What's new in this version" (≤ 1500 chars).

- Plugins page: run web plugins inside the app. Install from the official list, a GitHub folder or a .zip — Voice Note (speech-to-text with speaker labels), Agent Band (live music recognition with a YouTube/MP3 stage), Token Monitor and Token Remaining.
- Settings → Models: download the on-device music classifier, vision model and speaker-diarization models.
- Settings → Voice: pick text-to-speech and speech recognition (local Whisper or OpenAI) and test them without a microphone.
- MCP servers for the assistant's AI mode: add stdio or HTTP servers and allow their tools one by one.
- Active sessions in the sidebar: every running terminal of every workspace with its agent state (working, waiting for you, done) — one click to jump there; the focused session is highlighted.
- Fixes: no more freeze when a workspace folder is on an offline network drive; OpenAI reasoning models (gpt-5 family) work with the token limit; token telemetry is faster.

## Features (one per line, ≤ 200 chars each)
- Real terminal tabs (ConPTY + xterm.js) for Claude Code, Codex, agent-one and any shell
- Split panes and per-project workspaces, remembered between sessions
- Agent CLI check and one-click install for Claude Code, Codex, agent-one, netclaw and Hermes Agent
- Built-in assistant that can read and drive your terminals, on a local model or any OpenAI-compatible API
- Scriptable from any shell: AgentZeroLite.exe -cli
- Web plugins: Agent Stage, Voice Note, live music recognition and token dashboards, installed from the official list
- Active-sessions sidebar showing which agent is working, waiting for you or done — from Claude Code's, Codex's and Hermes' own status, and Agent Stage showing their sub-agents as a crew
- Code view: the workspace's files with VS Code syntax highlighting, Markdown with Mermaid diagrams, its git log, and a diff to review and annotate
- Notifications when an agent needs you or a terminal program sends one, a monthly cost view by model and project, and a command palette
- Find in terminal (Ctrl+Shift+F) across the whole scrollback
- Speak to the assistant with on-device speech recognition that shows your words while you talk, and on-device voices
- Resume a Claude Code or Codex conversation when its terminal opens
- Git worktrees listed under their workspace, including those Claude Code and Codex create
- Turn history: what each agent turn changed, as a diff, with revert per file or per turn
- Use your terminals from a Discord channel — and, on a Cluster server, the terminals of the other PCs on your network too
- No account, no telemetry — settings and history stay on your PC
- Open source

## Keywords (≤ 7)
terminal, AI agent, Claude Code, Codex, developer tools, CLI, LLM

## Category
Developer tools

## Privacy policy URL
https://psmon.github.io/AgentZeroLite/Home/privacy-policy.html
(a real web page on GitHub Pages — submission 2 was rejected for the github.com/…/blob/… file view)

## Website / support
- Website: https://github.com/psmon/AgentZeroLite
- Support contact (Partner Center has one field — the reviewer asked for a direct contact): psmon@live.co.kr
- Issues (in the description and the privacy policy): https://github.com/psmon/AgentZeroLite/issues

---

## Restricted capability justifications

### runFullTrust
AgentZero Lite is a desktop terminal host. It creates pseudo-consoles (ConPTY) and starts
the user's shells and command-line tools (PowerShell, Claude Code, Codex, agent-one) as
child processes, talks to its own command-line interface over a named pipe, and serves
its terminal renderer from a loopback HTTP server to WebView2. None of this can run in an
AppContainer; the app is a packaged Win32 desktop application.

_unvirtualizedResources was requested in submission 1 and denied (policy 10.6.3,
2026-09-30); the package no longer declares it — see Docs/avalonia-v2/microsoft-store.md._

---

## Notes for certification
No account or sign-in is needed. Add a workspace (any folder), then open a terminal tab
from its + menu — choose PW5 (Windows PowerShell), which every Windows install has — and
type any command to see the terminal working. The built-in assistant
(AgentBot) needs a model: either download a local model in Settings → LLM, or enter any
OpenAI-compatible endpoint; this is optional for testing the rest of the app. Agent CLI
tabs (Claude Code, Codex, agent-one, netclaw) require those tools to be installed; Settings →
CLI Definitions shows their status and offers an install (npm, which requires Node.js, or
netclaw's own install script).

About generative AI content (policy 11.16): every answer the built-in assistant (AgentBot)
writes carries a "⚑ Report" button on its bubble. It opens a "Report this AI answer" panel
— category (inappropriate or offensive / harmful or dangerous / wrong or misleading / other),
an optional note — and sends the report, with the answer quoted, as a pre-filled e-mail to
the support contact or as a pre-filled GitHub issue; the user reviews and sends it. To see
it without configuring a model, any message delivered to the assistant shows the button,
e.g. from a terminal: AgentZeroLite.exe -cli bot-chat "sample answer" --from AgentBot

About the microphone (new in 1.25.4.0): the package declares the microphone device
capability for the Plugins page. Capture starts only when the user presses Start in the
Voice Note or Agent Band plugin (microphone source) and stops with Stop; the audio is turned
into text or labels on the device and no recording is kept. To try it: Plugins (puzzle icon
in the left bar) → Install official plugin → Voice Note → open it → Start. The same plugins
can listen to system audio instead (WASAPI loopback), which needs no capability.

About the Discord remote (new in 1.30.0.0): the satellite icon in the left bar opens a page
where the user connects their own Discord bot (bot token, server id, channel id, owner user
id). It is off by default and makes no connection until the user turns it on and fills
everything in, so nothing needs to be configured to test the rest of the app. When on, the
app opens one outgoing WebSocket to Discord's gateway (discord.com) and listens on no port.
Only the owner account the user entered may operate terminals from Discord; other members
of that channel only see what is posted. The bot token is encrypted at rest (DPAPI). What
is sent is described in the privacy policy.

About AgentZero Cluster (new in 1.33.0.0) and the privateNetworkClientServer capability:
the link icon in the left bar opens the Cluster page. It is off by default; nothing listens
until the user picks Server or Client and presses Start server / Join. A server listens on
the user's internal network only (TCP 25520, UDP 25521 for discovery; a paused client listens
on UDP 25522 for a wake call) — addresses outside 10.x / 172.16-31.x / 192.168.x / link-local
/ loopback are refused, and nothing goes to the internet. Clients must hold the cluster key
the server generated; admission and every command are signed with it. To try it on one PC:
Cluster → Mode: Server → Network address: 127.0.0.1 → Start server; the page shows
"Serving on 127.0.0.1:25520". (A second PC on the same network, set to Client with the same
key, joins it and appears under REMOTESPACE in the Terminals view.) What is exchanged is
described in the privacy policy.

About write virtualization: this package does not declare unvirtualizedResources. The
app's own new files under AppData stay in the package's private store. Terminal tabs and
the Settings install are started with the desktop-app breakaway process policy
(PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY), so the shells and tools the user runs there
(npm, node, git, Claude Code) read and write the user's real profile, as they would in any
other terminal.

About the Windows App Certification Kit's optional "Blocked executables" finding: the app
is a terminal host, so it references and starts cmd.exe, PowerShell and other shells —
only when the user opens a terminal tab or runs a command in one. It does not launch them
on its own. Every mandatory WACK test passes (overall result: PASS).
