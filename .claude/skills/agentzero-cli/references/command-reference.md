# AgentZero Lite CLI — command reference

Authoritative source is the live binary: `AgentZeroLite.exe -cli help` and
`-cli help <topic>` (topics include `agentzero`, `orchestrate`). This file is a
navigation aid; when a flag disagrees, trust the binary.

All examples assume `$Exe` resolved via `find-cli.ps1` and invocation through
`Start-Process $Exe -ArgumentList '-cli',… -NoNewWindow -Wait` (or the
`AgentZeroLite.ps1` wrapper). `<G>`/`<T>` = group/tab index (zero-based).

**Hosts.** Sections marked **(WPF host)** exist only in the WPF reference build
(`find-cli.ps1 -HostKind wpf`); sections marked **(Avalonia host)** only in the
official Avalonia build. Unmarked sections answer the same JSON on both. The
Avalonia CLI reaches its GUI over a named pipe, not `WM_COPYDATA`; the global
options are the same.

## Global options

| Option | Effect |
|--------|--------|
| `--no-wait` | Send command, skip the memory-mapped-file response wait. Fire-and-forget. |
| `--timeout <ms>` | Max wait for the IPC reply. Default 5000. |

## App / window

| Command | GUI? | Notes |
|---------|------|-------|
| `status` | yes | Status bar text + workspace count. |
| `open-win` | no | Launch the GUI (or foreground it if already running). |
| `close-win` | yes | Post `WM_CLOSE` to the GUI. |
| `console` | no | Open PowerShell in the app directory. |
| `copy` | yes | Copy captured text to the clipboard. |
| `version` / `-v` | no | Build identity: version, exe path, base dir. Use to confirm which build answers. |
| `log [--last N] [--clear]` | no | CLI action history. |

## Terminals (IPC — GUI required)

| Command | Notes |
|---------|-------|
| `terminal-list` | Groups → tabs, each with `tab_index`, `title`, `active`, `running`, `session_id`, `hwnd`. Also dumps raw JSON. |
| `terminal-send <G> <T> <text…>` | Types text **+ Enter** into the tab. Accepts `--alias <name>` in place of `<G> <T>`. |
| `terminal-key <G> <T> <key>` | Raw key, no text. Keys: `cr lf crlf esc tab backspace del ctrlc ctrld up down left right hex:XX`. Accepts `--alias <name>`. |
| `terminal-read <G> <T> [--last N]` | Console output text; `--last N` = last N chars (default all). Accepts `--alias <name>`. |
| `terminal-wait <G> <T> [flags]` | Block until settled/state. See below. |
| `terminal-alias <list\|set <G> <T> <name>\|rm <name>>` | Stable name → terminal. `set` names the tab; then any send/key/read can target it with `--alias <name>` instead of volatile indices. Aliases persist to `terminal-aliases.json`. |
| `workspace-list` | **Avalonia only.** Every workspace with its tabs — `tab_index`, `uid`, `title`, `definition`, `started`, agent `state` (`not-started` for a restored tab never shown), `resumable` — and the CLI `definitions` a new tab can use (`id`, `name`, `agent`). |
| `terminal-new <ws> <definition> [--resume new\|ask\|<id>]` | **Avalonia only.** Open a tab for a definition (id or name) in a workspace (index or name) and start it; the person's current workspace does not change. Default `--resume new` shows no dialog; `ask` shows the resume dialog on screen; a session id reopens it. Replies with the tab's `uid`. |
| `terminal-start <G> <T> [--resume new\|ask\|last\|<id>]` | **Avalonia only.** Start a tab that has not started (restored tabs wait until shown) without showing it. `last` = the tab's previous conversation (else new). A session another running tab has open is refused. Already running → `ok` with `already_started`. |
| `terminal-sessions <G> <T>` | **Avalonia only.** The conversations that agent tab can resume, newest first: `id`, `headline`, `last_activity_utc`, `folder`/`tree` (a worktree's session), `tab_last`, `open_in` (another tab has it). |
| `discord status\|start\|stop\|open` | **Avalonia, all editions but the Mac App Store.** The Discord page: connection, what setting is missing, bound thread count, the bot's invite link. Token, server, lobby and owner are set on the page — never a CLI argument. `stop` disconnects only; the saved settings stay. |
| `discord lobby` · `discord screen <uid>` · `discord send <uid> <text>` · `discord key <uid> <key>` | **Avalonia.** What the gateway posts or types, without Discord: the `/az ws` card (text, lists, buttons — running tabs first; on a cluster server every client's tabs too, uid `<nodeId>~<uid>`), a tab's snapshot, a line + Enter, one key (`Escape`, `Interrupt`, `Enter`, `UpArrow`, …). For E2E. |
| `--uid <id>` | **Avalonia only.** Any `<G> <T>` target can be `--uid <id>` — the tab's own id from `workspace-list`/`terminal-list`. Unlike indexes it does not move when an earlier tab closes; unlike titles it is not renamed. |
| `terminal-rename <G> <T> <name>` | **Avalonia only.** Rename a tab. The title is the peer name AgentBot greets the terminal with and the `--from` identity its replies are routed by — rename a tab still called "CMD"/"PW5" before two agents in it talk through the bot. Refuses a name another tab of the workspace has. |

`terminal-wait` flags:
- `--idle-ms N` (default 1500) — consider settled after output is unchanged this long.
- `--timeout-ms N` (default 60000) — overall cap; exit code 2 on timeout.
- `--until <working\|blocked\|idle\|done>` — wait for a **detected agent lifecycle state** (not just idle). Pair with `--agent <name>` to pick the detection manifest.
- `--stall-ms N` (default 8000) — with `--until`, give up (exit 3) if the detected state stops changing before the target.

Exit codes: `0` reached/idle · `2` timeout · `3` stalled.

## Agent state / resume

| Command | GUI? | Notes |
|---------|------|-------|
| `agent-state` | yes | Per-tab detected state + "needs attention" rollup (blocked / done-unseen). |
| `agent-resume <G> <T>` | yes | Prints `claude --resume <id>` for that tab's workspace. Does **not** auto-restart. |
| `agent-resume-launch <G> <T>` | yes | Same discovery, but **injects** the resume command into the live terminal (`WriteAndSubmit`) instead of only printing it. Accepts `--alias <name>`. |
| `agent-resume-cmd [cwd]` | no | Same as agent-resume, for an arbitrary folder (default CWD). |

## Peer channel (IPC — GUI required)

| Command | Notes |
|---------|-------|
| `bot-chat "<text>" [--from <name>]` | Deliver a message to the AgentBot broker. From a peer terminal, wrap replies as `DONE(<text>)` and set `--from <peerName>` matching the tab identity, or the broker drops it as an inactive-peer signal. `--from` default is `CLI`. |

## Browser / web tools (IPC — GUI required) — M0032

| Command | Notes |
|---------|-------|
| `web open <url> [--tab N]` | Open a URL in the GUI's Browser page (tab 0 = new tab). Prints `{ok, tab, url, title, text…}`; the page is shown to the user. |
| `web search <query...> [--max N]` | DuckDuckGo search in the Browser page. Prints `{ok, query, results:[{title,url,snippet}]}`. |
| `web read [--tab N] [--mode summary\|links\|find] [--find <kw>] [--max-chars N]` | Extract an open tab (tab 0 = active). `summary` = title + main text, `links` = the page's links, `find` = paragraphs containing the keyword. |
| `web tabs` | List open tabs. |

The group's default `--timeout` is 45 s (page loads). Replies are produced asynchronously on the GUI side and carry a `req` id; the CLI waits for the matching one. The wearable host is the main caller (its `web_*` tools), which is why the page opens in the GUI: the user sees what the watch's agent is reading. Exit code 0 when the JSON's `ok` is true.

## Worktrees (WPF host: in-process git — no GUI)

| Command | Notes |
|---------|-------|
| `worktree list` | List worktrees in the current repo. |
| `worktree add <path> [branch] [--trust]` | Create isolated checkout. `--trust` pre-marks the folder trusted for hosted agent CLIs so their trust prompt won't eat injected keystrokes. |
| `worktree remove <path> [--force]` | Remove a worktree. |

The **Avalonia host**'s `worktree` is about the sidebar instead (GUI required):
`worktree list` (workspaces, their branch, the worktrees detected under each),
`worktree open <path|branch>` (switch to it, opening it as a workspace the first
time), `worktree close <path|branch>` (close that workspace; the folder stays).

## Turn checkpoints (Avalonia host, GUI required)

Every agent turn (a tab going Working/Blocked → done) that changed files is kept as two snapshots of
the tab's tree in a shadow git repository under the data root — the folder's own repository is never
touched, and folders that are not repositories work too (git binary needed).

| Command | Notes |
|---------|-------|
| `turns list [workspace]` | Turns newest first: `id`, tab, tree, start/end, files, `+adds −dels`, `overlaps` (another tab in the same tree at the same time), reverted paths. |
| `turns show <id>` | The turn's changed files (start → end, or → now while running). |
| `turns open [workspace] [--tab <uid>] [--tree <path>]` | Open the ⏱ Turn history window (one per workspace; reopening re-filters it). |
| `turns revert <id> [path…] [--force]` | Put files back as they were before the turn (created files are deleted). Writes nothing and lists `conflicts` when a file changed after the turn; `--force` overwrites. |

## Orchestration (supervised multi-agent DAG) — (WPF host)

| Command | GUI? | Notes |
|---------|------|-------|
| `orchestrate list` | no | Last 20 runs. |
| `orchestrate create <file.json>` | no | Create a run. JSON: `{ "name": "...", "tasks": [ { "key","prompt","deps":[] } ] }`. |
| `orchestrate status <runId>` | no | Task states + dependency arrows. |
| `orchestrate run <runId>` | yes | Hands off to the GUI coordinator to dispatch live agents. Workers signal done with `bot-chat "DONE(...)" --from <worker>`. |

## Automation (scheduled runs — no GUI to create; GUI scheduler fires) — (WPF host)

| Command | Notes |
|---------|-------|
| `automation create --schedule "<S>" --prompt "<P>" [--name N] [--workspace path]` | Schedule forms: `every 30m`, `hourly`, `daily HH:mm`. Computes next fire time. |
| `automation list` | All automations with next-run UTC. |
| `automation due` | What's due right now. |
| `automation remove <id>` | Delete one. |

## Cost (no GUI — reads local telemetry DB)

| Command | Notes |
|---------|-------|
| `cost` | Estimated USD from recorded token usage, total + per-model. Prices are editable defaults, not a live feed. |
| `cost [--all] [--json]` (Avalonia host) | This month against the Settings → Budget cap, by model and by project folder (the workspace that holds the agent's cwd), all-time total, models no price matched. `--all` lists every project; `--json` prints one object. |

## Native OS control (`os …` — in-process, no GUI) — (WPF host)

Read-only verbs always available; input verbs gated by `--allow-input` or env
`AGENTZERO_OS_INPUT_ALLOWED=1`. All return JSON. HWND = decimal or `0x`-hex.

| Verb | Notes |
|------|-------|
| `os list-windows [--filter S] [--include-hidden]` | Enumerate top-level windows. |
| `os get-window-info <hwnd>` | Detail one window. |
| `os screenshot [--hwnd N] [--color] [--full]` | PNG → `tmp/os-cli/screenshots/`. Default grayscale + full desktop. |
| `os element-tree <hwnd> [--depth N] [--search S]` | UI Automation tree (depth default 30, clamp 1–100). |
| `os text-capture <hwnd>` | Text from a window's UI tree. |
| `os activate <hwnd>` | Foreground the window. |
| `os dpi` | System + monitor DPI report. |
| `os mouse-click <x> <y> [--right] [--double] [--allow-input]` | Gated. |
| `os mouse-move <x> <y> [--allow-input]` | Gated. |
| `os mouse-wheel <x> <y> <delta> [--allow-input]` | Gated. |
| `os keypress <spec> [--allow-input]` | Gated. `'ctrl+c'`, `'alt+f4'`, `'f5'`, `'escape'`, `'ctrl+shift+t'`. |
| `os audit [--last N]` | Today's OS-control audit log. |

## Integration / installer helpers (in-process, modify user profiles — consented) — (WPF host)

| Command | Notes |
|---------|-------|
| `agent-hook-install` / `agent-hook-uninstall` | Add/remove state-reporting hooks in `~/.claude*/settings.json` (also Codex/Cursor). |
| `agent-hook --event <e> [--state s] [--session id] [--detail t]` | Fire a state report (fire-and-forget). Installed hooks call this. |
| `trust-workspace [path]` | Pre-trust a folder for Cursor/Copilot/Codex CLIs (default CWD). |
| `skill-stub-install` / `skill-stub-uninstall` | Inject/remove the tiny anti-drift AgentZero discovery stub into `~/.claude*` skills. |

## Avalonia host only (GUI required unless noted)

| Command | Notes |
|---------|-------|
| `layout status\|split-right\|split-down\|close-tab\|close-pane\|add\|next-tab\|prev-tab\|move-tab\|focus-<dir>\|float\|dock` | The active workspace's panes and tabs. `layout workspace <name\|index>` switches workspace. `layout smart` lists the recommended splits for the tab count (`plans`), `layout smart <plan> [main tab]` applies one (`grid`, `main-left`, `columns`, `rows`, `main-top`; the named tab takes the main pane), `layout gather` puts every tab back into one pane. |
| `bot-ask <text…>` | Ask AgentBot in AI mode (starts an agent-loop turn). |
| `code open [path]\|close\|status` | The code view (bottom panel). `code view preview\|plain` for Markdown; `code tab files\|gitlog\|diff\|ai` picks the face — `diff` is the working tree against HEAD (untracked included), `ai` what the bot's AI mode wrote this run. `code status` carries `gitLog` and `diff` (source, summary, rows, notes, aiChanges). |
| `attention status\|test` | "An agent needs you" notifications: the settings in effect, or a sample alert (corner popup + taskbar flash / Dock bounce). |
| `window status\|desktop <name\|n>\|list\|press <button>\|capture [file]` | Test a GUI on another Windows virtual desktop without taking the operator's screen, keyboard or mouse: `desktop` moves the GUI there (or launch it with `--desktop <name>` / `AGENTZERO_DESKTOP`), `list` names every open window (dialogs too) and its buttons, `press` clicks one **in-process** (never UIA — UIA activates the window and the screen follows it), `capture` takes a PNG of the main window or `--title <part>`'s while hidden. `status.away` = pinned and off screen. |
| `mcp list\|import\|refresh\|allow\|deny\|call …` | MCP servers for AI mode; `mcp help`. |
| `plugin list\|open\|call\|eval\|capture\|detach\|dock\|close\|sync\|reload …` | The Plugins page; `call` runs `window.zero.invoke` inside the page, `eval` a JS expression there (value back as JSON). One docked plugin runs at a time — opening another closes it; `close` unloads a plugin (what a detached window's close box does). |
| `selftest pty\|ipc\|secrets\|all` | CI self-checks; **no GUI**. |
