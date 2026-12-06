# agent-desk-test — the E2E companion panel

> 🇰🇷 한국어: [README-KR.md](README-KR.md)

A desktop E2E test that drives the **real mouse and keyboard** needs the person at the computer to keep
their hands off — and to know when they may use them again. `agent-desk-test` is a small always-on-top
panel in the screen's lower-right corner that says exactly that, while the test runs:

![A tab of AgentZero being dragged by an E2E test, with the panel saying "don't touch the mouse"](docs/agentzero-tab-drag-e2e.png)

*AgentZero's tab drag, checked with the real mouse: the dragged tab is dimmed, a bar marks where it will
land, and the panel says "mouse and keyboard in use — don't move them" with the step and the elapsed time.*

When the test ends it shows the summary for five seconds (its ✕ closes it sooner) and the panel process exits, and the focus goes back to
the window that was in front when the test began (the terminal running the test, usually):

![The finished summary: 2/2 passed](docs/panel-summary.png)

It is **a test tool, not part of AgentZero**: it references nothing in this repository and nothing
references it, so a test of any desktop app can use it. AgentZero's own tests are one user of it.

## Use

```powershell
agent-desk-test show --title "tab drag"          # a new test: panel up, clock started, front window recorded
agent-desk-test hands-off "dragging T3" --step 1/2   # red: the test is using the mouse/keyboard
#   … drive the app …
agent-desk-test free --step 1/2                  # green: the person may use them again
agent-desk-test result pass "drag 1: [T1,T4,T3]" # one check for the summary (pass | fail)
agent-desk-test done                             # summary for 5 s, then the panel exits; focus back to the window from "show"
```

`say "…"` shows progress (blue), `fail` ends in red, `hide` closes it, `focus-back` returns the focus on
demand, `status` prints the state. Every call **waits for itself** (a console program), so the order a
script calls them in is the order they apply.

## How it works

- **The protocol is one file**, `%TEMP%\agent-desk-test\state.json` (`AGENT_DESK_TEST_HOME` overrides): the
  commands write it (temp file + move over, under a named mutex), the panel polls it five times a second.
  Works the same on every OS, needs no port, and a script in any language can write it.
- **The panel never takes the focus and lets clicks through while the test runs** — on Windows
  `WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW`, topmost. Once finished it takes
  clicks (for the ✕) but still never the focus.
- **The panel is the same exe started detached** (`--panel`): on Windows through `CreateProcessW` with
  handle inheritance off and `DETACHED_PROCESS` — no console window, and a caller capturing the command's
  output is never left waiting on a pipe the panel holds.
- **Per-OS pieces sit behind `IDeskPlatform`** (no-focus overlay, click-through, front window, focus
  return). Windows and **macOS** are implemented; Linux runs the generic one (topmost, no hits on the
  content, no focus return yet) — an empty X11 input shape is the next one.

Measured on the way (Windows 11, build 26300): as a WinExe the commands returned at once, so 150 calls in a
row ran concurrently and fought over the file; a reader without `FILE_SHARE_DELETE` made the writer's
replace fail with *access denied* (and the panel took an unreadable instant for "no test" and closed);
Windows gives the foreground back only to a process allowed to take it, so `focus-back` taps Alt once when
the plain `SetForegroundWindow` is refused, and checks the result.

macOS (measured on 15.6, 2026-12-06), over the Objective-C runtime with no binding package
(`DeskPlatform.Mac.cs`): the panel is a floating, all-Spaces window that ignores the mouse while the test runs;
the "front window" is the frontmost **app** (its pid), handed back with an `activate` Apple Event because since
macOS 14 a process that is not active may not activate another. Three traps: Avalonia activates its app at
launch even as an accessory (no Dock icon), so the panel watches `NSApp.isActive` for its first seconds and gives
the activation straight back, and `show` waits for that (`panel.settled` beside the state file) — otherwise a
script that brought the app under test forward right after `show` lost it to the hand-back, and its next clicks only
re-activated the window (deactivating alone, or a prohibited activation policy, did not work); NSWorkspace's `frontmostApplication` only changes on a turn of the caller's run
loop, which a command-line call never has, so `done` reported a failed focus return while the terminal was in
front — the read now turns the run loop once; and inside the panel the same value was stale (it read the
terminal a moment before the panel took over), so the panel asks its own app instead.

Three things the scripts learned (Windows PowerShell 5.1): a script without a UTF-8 **BOM** is read in the
system code page, so its Korean strings break and it fails silently — the scripts are saved with one; an
Avalonia context menu and its submenus appear in UI Automation **under the owner window**, not as windows of
their own; and the same name can appear twice (a tab and its chip in a side list) — the top-most one is taken.

## Build and test

```bash
dotnet build Project/AgentDeskTest/AgentDeskTest.csproj -c Debug
dotnet test  Project/AgentDeskTest.Tests/AgentDeskTest.Tests.csproj     # headless: protocol, phases, summary, corner
```

`scripts/ui-drag.ps1` is the Windows sample that produced the pictures above: it finds two elements by
their UI Automation names (read only), raises the panel's hands-off, drags from one to the other with the
real mouse, and hands the mouse back (`-Desk`, `-Step`, `-ScreenShot`). `scripts/ui-menu.ps1` right-clicks an element and clicks through a menu path
(`-Path "Smart split>Main left + 4 in a grid"`) — this is how AgentZero's smart split was checked:

![AgentZero's tab menu open on Smart split, the layouts drawn as previews, the panel saying "don't touch"](docs/agentzero-smart-split-e2e.png)

On macOS, `scripts/mac-ui.swift` (`trusted`, `find <app> <name>`, `dump`, `click`, `drag`) reads the
accessibility tree — Avalonia publishes its controls there, tab names included — and posts real mouse events;
`scripts/ui-drag-mac.sh <app or pid> <from> <to> --desk <exe> --step k/n` is the counterpart of `ui-drag.ps1`.
The terminal running them needs Accessibility permission. Measured: AgentZero's tab drag on macOS, three drags
matched over `-cli terminal-list`, the focus back in the terminal after each `done`.

`scripts/panel-check.ps1` checks
the panel itself: its extended style, the foreground window, and that the window under its centre is the
one below it (click-through).
