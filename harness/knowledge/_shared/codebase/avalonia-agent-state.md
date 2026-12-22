# Avalonia: worktree affiliation and active sessions

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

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
