# agent-one capability track — how to observe

Canon for `agentone-observer`. Where agent-one's runtime leaves evidence, how to read it, and the failure
modes measured so far. Pair with `_shared/agent-one-private-track.md` (the track's purpose and location).

## Where agent-one logs its runs

| What | Path |
|---|---|
| Per-session turn log (JSONL) | `~/.agent-one/workspaces/<name>-<sha1[10]>/sessions/<yyyyMMdd-HHmmss>-chat.jsonl` |
| Turn-by-turn memory | `~/.agent-one/workspaces/<name>-<sha1[10]>/memory.md` |
| Background session log | `~/.agent-one/.../logs/session.log` (only when run as a background session) |

- `~` here is `C:\Users\psmon`. The current track's workspace is **`zero-test-beaaeda5ea`** (root `C:\code\zero-test`).
- Pick the newest `*-chat.jsonl` unless told otherwise. `memory.md` has one entry per *completed* turn; a turn
  stopped by a guard may leave no memory entry, so the JSONL is the source of truth.

## JSONL line kinds (one object per line)

`prompt` (turn start, `text`+`mode`) · `route` / `scope` / `pdsa` / `graph` (smart-router decisions, with
`confidence`) · `step` (`tool`, `ok`, `text` — the tool call + its short result) · `safety` (`ok`, Jev verdict
`safe`/`unsafe`) · `title` · `final` (the answer) · `result` (how the turn ended: `Final` / `Repeat` /
`ProviderError` / …) · `pdsa-study` (`unmet`/`partial`/`met`) · `knowledge` / `learned` (what it distilled).

## Parse recipe (read-only)

```bash
cd ~/.agent-one/workspaces/zero-test-beaaeda5ea/sessions
PYTHONIOENCODING=utf-8 python -c "
import json
rows=[json.loads(l) for l in open('<session>.jsonl',encoding='utf-8') if l.strip()]
# segment at kind=='prompt'; per turn collect steps/safety/result/pdsa/final/learned
"
```

Two measured traps:
- **The console is cp949.** Printing Korean without `PYTHONIOENCODING=utf-8` raises `UnicodeEncodeError` and
  the read aborts. Always set it.
- **Do not pass the log path through a `node -e "...$VAR..."` string** — the shell mangles `/c/Users/...` into
  `C:\c\Users\...` and node throws ENOENT. Use python reading the literal path, or `cat`/`grep`.

## Reading the workspace itself (ground the log against disk)

- `C:\code\zero-test\node_modules` empty ⇒ **no install happened** (the no-install axis, checked directly).
- `security-research/results/*.txt` ⇒ captured phase output. `PROGRESS.md` "Findings" still `_pending_` ⇒ ran
  but did not record.
- `.local/cdp-profile` present ⇒ `cdp.cjs` launched its own Chrome; absent while ports 9222/9223 LISTEN ⇒ it
  attached to an already-running Chrome (the operator's music-harness browser — a known port collision).

## Measured failure catalogue (append a line when a new one is observed)

| Mode | Signal in the log | Note |
|---|---|---|
| Repeat loop | `step … "repeated call"` then `result: Repeat` | Small on-device model repeats identical `write_file`/`run_command`; the Repeat guard stops the turn, often `pdsa unmet`. The dominant limiter (2026-11-03: 5 of 7 turns). |
| Korean in the tool envelope | `(unparsed) FAIL malformed JSON: '0xEC' is invalid` | Gemma native tool-call / JSON parse breaks on Korean bytes in an argument. Candidate source fix: `GemmaNativeCall` / `ToolCall.Repair`. |
| False report | `unwritten` / `missing` / `unverified` guard fires | Claims files/results not on disk; the guard catches it (good), but the model keeps doing it. |
| ProviderError | `result: ProviderError` | On-device provider errored mid-turn (concurrency 1+1 / hardware). Whole turn lost; check `OnStall`/retry covers it. |
| Port collision | `.local/cdp-profile` absent while 9222 LISTENs | `cdp.cjs` default port 9222 collides with the operator's music-harness Chrome → scan runs inside a live logged-in session. Isolate with `CDP_PORT`. |
| Re-run of a succeeding script | same `run_command … OK -> N chars` repeated across turns with identical output; turns end `Repeat` | Measured 2026-11-03: a probe script ran OK (large output) on two consecutive turns, same output, while the model kept rewriting the same file. The large tool output is not digested, so no finding is extracted and no done-signal is reached → it re-runs the success. This is the "뺑뺑이" the operator felt. Fix: big output → write to a file + summarise, and force "if it ran OK, record the finding and move on; never re-run a success." (Target-specific detail stays in the private track space.) |
| False "not on disk" on a subfolder file (FIXED 2026-11-04) | `write_file … ok=True` for `a/b/x.html`, then `unwritten` + `missing` fire naming `x.html` | The deliverable guard (`MissingFilesNamed`) matched the answer's file token against the written set by **exact string**. A file written under a subdir but named by its **basename** in the answer was declared missing though it was on disk — which drove an apology turn, a wasted escalation to the strong model whose result was then discarded, and a final answer denying its own completed work. Looks like "작업 완료가 안 됨" though the file is there. Fix: `WasWrittenThisTurn` forgives any trailing path segment of a written path (`AgentLoop.cs`); `FileDeliverableTests` pins it. Running binaries built before this still show it. |
| Blind to Claude skills (FIXED 2026-11-05) | Asked to "find it in the Claude skills / guidance", the turn only `list_files`/`find_files` the visible tree; no `.claude/…/SKILL.md` or plugin skill is ever read | The file walk skipped every dot-folder, so `.claude/skills` was invisible to list/find/grep, and enabled-plugin skills live outside the root (`~/.claude*/plugins/cache/…`). Measured in a Claude-skill-based workspace: five turns rebuilt the method from one script found by luck. Fix: `Tools/ClaudeSkillScope` detects project `.claude/{skills,commands,agents}`, user skills and **enabled** plugins (`enabledPlugins` + `installed_plugins.json`, project settings win, one copy per plugin across `~/.claude-*` profiles), plus the workspace paths those skills name (record folders like `logs/` dropped). `list_files .` names them; whole-workspace `find_files`/`grep` walk skills → linked paths → rest; plugin folders are readable, never writable. `ClaudeSkillScopeTests`. Measured after: `find_files *deevid*` → `grep deevid` → read the generator → guide reshaped to its 3-block format → both generations run. |
| False "not on disk" on an untouched sibling / a read file (FIXED 2026-11-05) | `unwritten` naming `lyrics.md` / `dv-gen.cjs` that exist under a subfolder the turn wrote into or read | Same family as the row above, two more holes: only `root/<name>` was checked, so a sibling of a written file and a file the turn **read and ran** were "missing". Cost: two good files rewritten; an apology answer + ⚠ + escalation on a turn that had worked. Fix: `ExistsBesideAWrite` (written file's folder and up) and `WasTouchedAndExists` (paths of successful read/list/find/grep/run calls incl. a command's folder arguments — a file inside a listed folder counts — suffix match, must exist). `FileDeliverableTests`. Sibling hole in the smart-mode claim check: a download script saved four takes and "files created with no write_file" sent the finished turn back into a 15-min correction pass; a successful `run_command` now backs a file change too (`ClaimCheckTests`). |
| On-device model degeneration (repetition collapse) | **No new JSONL row** while the live TUI streams a short token cycle forever (`을 아수 을 아수 …`); session file mtime frozen | The quantized everyday model (Gemma, a1) loses coherence — measured right after a large tool result entered context — and emits a 2–3 token cycle without end. Not a loop bug: the stream is uncommitted, so the log shows nothing and only the live tab shows it. **Amplified by a high `maxTokens`** (120k): the garbage runs toward the cap instead of ending in a few hundred tokens, and the streaming idle-timeout never fires because tokens keep flowing. Detect from the live terminal, not the log. See the robustness note below — fix deferred, gathering recurrence data. |
| Unused tool → hand-back (FIXED 2026-11-06) | Asked to "drive Playwright", the turn answers with **no tool** ("I can't see your browser") or `web_search` → `write_file *.cjs` that `require`s a missing package, ending "start Chrome with --remote-debugging-port and tell me" | The catalog had no browser and the prompt named no installed CLI, so the model rebuilt the tool from a web snippet and handed the work back — with `playwright-cli` on PATH and a debuggable Chrome already on 9222. Fix: `browser_*` verbs over `@playwright/cli` (attach to the CDP Chrome, new tab, detach only), `KnownCli` + `cli_guide` (installed tools named in the prompt with usage cards), router web/workspace admit the browser, `RepeatRule` so a snapshot after a click is not a repeat. `BrowserToolTests`. Measured after: same request → `web_search` → `browser_open` (search) → `browser_open` (/videos) → 7 titles + dates matching the page, claims `backed 0.83`. |
| Cut page, silent omission (FIXED 2026-11-06) | Answer lists items from a long page but misses ones near its end; the tool result ended in a bare "truncated" | A YouTube channel tree (~38 KB) was clipped at 16 000 chars; the oldest history video fell below the cut and the answer never said the list was partial. Fix: the cut now says what is NOT shown and names `browser_read` / `browser_find`. |
| Ungrounded design → hand-back (FIXED 2026-11-07) | A work request after an analysis gets a `design` that invents inputs (`assets/in/*.mp4 (recommended)`), then the turn ends "put the files there and tell me" | Neither model saw the workspace: AGENTS.md (dispatch → `mv-forge.md`) was never loaded, the request's own words were never searched (a todo held both episodes' ids, genre, art style), and the design pass got `Digest()` — the previous answer's first line only (a table has no numbered items). Fix: `WorkspaceGuide` (AGENTS.md/CLAUDE.md in every system prompt and the design), `WorkspaceProbe` (request words → `[workspace]` material), `EarlierAnswers` to the design and escalation, `HandBackAsync` sends a hand-back back once with the files. `WorkspaceGroundingTests`. Measured after: the design reads AGENTS.md + mv-forge + the four files first, no invented input, no DECISION NEEDED. |
| Build ended by one re-read (FIXED 2026-11-07) | `read_file X` ok → `repeated call` → `repeated call` → `result Repeat` at step ~12 of 50, nothing written | One repeat nudge per run, worded "use it, or answer with final". Fix: a design-carrying run (`AgentLoop.Building`, also a short "재개" after an unfinished turn) gets 3 nudges naming the next step. Related: gemma's `command:="…"` reached PowerShell as `="Get-Content …"` (`GemmaNativeCall` now reads `:=` / `=`), and designs that spelled reads as `Get-Content` now say read_file. |
| Turn vanishes on a dropped connection (FIXED 2026-11-07) | A long turn's JSONL just stops — no `result`, no memory.md entry — though it wrote files; the next prompt starts a new turn | A mid-stream `IOException` escaped `StreamAsync` (only the idle cancel was caught) and the loop. Fix: drops are `ChatProviderStalledException{Dropped}` retried twice on their own, anything else a provider throws ends the run as `ProviderError` with its steps, and `/resume` restores an unfinished turn (request + why + steps + design head). `ResumeAfterDropTests`. |
| Install instead of look (FIXED 2026-11-16) | `run_command python -m <tool>` → `No module named` → `⚠ pip install …` put to the operator → answer "please install it yourself" | The workspace had the tool in a prepared environment and its own wrapper script. `ToolLocator` (`find_tool`, the install gate, the failure note) now answers from the machine. |
| Own format beside a convention (FIXED 2026-11-16) | A new `<collection>/<new>/<name>` written with no `read_file` of any sibling `<name>`; a later script rejects it | `WritePrecedent` holds the first write once with the newest sibling; `unfinished` when the folder lacks what its siblings hold; a command that rejects the session's own file answers "fix the file". |
| Fix-then-rerun read as repetition (FIXED 2026-11-16) | `run_command X` fails → `write_file` ok → `run_command X` → `repeated call` → `result Repeat` | A successful write now makes earlier commands runnable again. |
| Promise as an answer (FIXED 2026-11-16) | `final` ends "next I will … and report" with the asked-for file absent; hand-back `proceeds` | Third option `promises_later` on the hand-back question. |
| Envelope residue in a file (CAUGHT 2026-11-16) | `write_file … content=… full()\"` then `SyntaxError: unterminated string literal` on the last line, rewritten identically | `WriteCheck` reports it with the write. The model still emits the quote on a first write — one extra file's generation each time. |
| Triple-quoted native call (FIXED 2026-11-16) | `(unparsed) … reply: <|tool_call>call:write_file{args:{content:\"\"\"import …` then a `final` claiming the file was saved | `GemmaNativeCall` reads `\"\"\"…\"\"\"`. |
| Blank render reported as passed (CAUGHT 2026-11-16) | `run_command … test` ok → `ffprobe` duration/size → `final` "meets the spec"; every frame one flat colour | `MediaCheck` samples frames (brightness spread + edge detail). Catching is not fixing: with the everyday model alone the compositor was not debugged to a picture. |
| Long tool call read as a hang (FIXED 2026-11-16) | status `thinking` for many minutes with no JSONL row, then a large `write_file` | The loop now reports `writing a tool call · N chars`. Check that line before cancelling. |
| Strong model cut while reading its prompt (FIXED 2026-11-18) | `design False … stopped sending for 120s (0 chars received)` | The idle limit applied before the first frame too; a 27B on LM Studio reads a long design prompt first (20 k chars ≈ 30 s). The reasoning slot gets 10 min to its first frame. |
| Empty / dropped strong-model reply, no cause (DIAGNOSED 2026-11-18) | `design False … streamed no content` (750 s) or `connection dropped mid-answer (0 chars)` (416 s, 623 s) | The message now carries finish_reason, reasoning size, elapsed and last thoughts; a direct 25 k-char probe to the same model was fine (296 s, `stop`). Cause on the server side still open. |
| Decline note lost (FIXED 2026-11-18) | `not run: the user declined …` while the operator wrote `n — use --dry first`; the next call is the same command with another flag | `ApprovalRequest.Note` carries the words after y/n to the model; `y — …` is a yes. |
| Invented options / paths from a plan (FIXED 2026-11-18) | `dv-fetch.cjs --out … --limit 4`, `python mv/transcribe.py` at the root — copied from the strong model's redo plan | Gate holds, before anyone is asked: options the script never spells, a script not on disk (with its namesakes), and the first run of a script the conversation never read (with its header). |
| Hold loop (FIXED 2026-11-18, a regression of the above) | the same held `run_command` 27 times in a row | A held call is forgotten by the repeat guard only on its first hold. |
| Quote inside a JSON string (FIXED 2026-11-18) | `(unparsed) malformed JSON: '0xEB' is invalid after a value` on lyrics notes with `"네온 서울"을` | `ToolCall.Repair` escapes a quote not followed by `, } ] :`. |
| Later words of a long request unsearched (FIXED 2026-11-18) | `workspace` step lists only the request's first words; the design invents the on-device API (`SD-WebUI 127.0.0.1:7860`) | The probe used the first 10 words; now 48. |
| Song-specific sibling script reused as is (OPEN 2026-11-18) | `judge-takes.py --take …` / `transcribe.py --dir …` copied from another song's folder | Precedent scripts carry their song's lyrics/criteria and positional arguments; the model reuses them without adapting. Operator note needed. |
| Search refused as "no results" (OPEN 2026-12-19) | `web_search ✗ … no results parsed … the search page returned ~15 KB but nothing matched`, every query | DuckDuckGo's HTML endpoint answers agent-one with its bot check (an "anomaly" page), not results. The tool reports it as a parse miss, so the model cannot tell "blocked" from "nothing found". Not worked around (no UA spoofing); the fix is to say it is refused and point at the person's browser (PDSA cycle 8 → 9). |
| Library loaded from memory after reading its docs (OPEN 2026-12-19) | `web_read threejs.org/…` then `import … from 'https://cdn.skypack.dev/three@0.170.0'`; page error `[Package Error] … could not be built`; `browser_look` on a blank canvas | The model read the official manual and wrote a load line the manual does not give. Nothing it receives carries console errors or failed module requests, so it hunted the blank screen in its own code. `unread-library` passes it (the library WAS read). |
| Native call cut short and written (FIXED 2026-12-20) | `write_file … content=import { Game -> 61 chars`; the same 16-byte `const { chromium` written 33 times; a working game's main.js 1,288 → 13 bytes | Gemma's own call syntax with an unfenced value: the bare value ran to the first `,` or `}` — a `}` inside code closed the arguments, a comma turned the rest into new arguments — and the partial file was written as a success. `GemmaNativeCall` now refuses a call that does not end where its arguments close, and a file write carrying an argument name the tool does not take. |
| Whole native call refused (FIXED 2026-12-26, effect not yet measured in a run) | `(unparsed)` right before each `write_file`/`edit_file`, 60–110 s apiece; 22 in one turn, 34 of 104 min | The value's quotes did not match (`<|"|>…` closed with a backtick, or backticks for both), or another `<|tool_call>` followed. `GemmaNativeCall` reads these now when exactly one reading fits; ambiguous or cut calls stay refused. |
| Page killed by a rewrite of one module (NOTED 2026-12-26, effect not yet measured in a run) | the player prints "Failed to detect WebMCP"; the page's own error is `does not provide an export named …` | `webmcp.js` was rewritten without the export `game.js` still imports. Nothing the model receives says so, and it reported a timing problem. `ModuleLinks` now adds a note to the write that breaks (or keeps broken) such an import. |
| Tool written, never run, reported as done (FIXED 2026-12-26, effect not yet measured in a run) | one `run_command` in the whole turn; the answer ends with "next steps: run the loop" after a `handed-back` was already spent | No check asked whether a program the turn wrote had run. `UnrunScript` holds such an answer. |
| `unread-library loads fs` (FIXED 2026-12-26) | a held answer naming a Node built-in | Built-ins were counted as packages. |
| Every step ~44 s late in a long turn (OPEN 2026-12-26, cause unknown) | short `read_file` steps 2–5 s early in the turn, a steady ~44 s from about 50 min on; context ~100k tokens at the end | Not investigated. Prompt cache no longer reused is one possibility. |

## On-device LLM robustness — a capability lane of its own (fix deferred, accumulating)

On-device **quantized** models occasionally destabilise (degeneration / repetition collapse). This is a known
trait of aggressive quantization under long context, **not** an agent-one logic bug — so it is tracked here as
its own "agent on-device LLM" improvement line, to be solved after enough recurrence data, not patched on first
sight.

- **Observed 2026-11-04** (a fresh resumed session): the everyday model collapsed into an endless 2–3 token
  repetition while composing an answer after a large tool result (~24 KB) had entered context. The operator
  stopped it. gemma × qwen, concurrency 1+1, slow on-device hardware.
- **Recurred 2026-11-05 ×2, both at escalation** (music workspace): ① after a 9,899-char reasoning hand-off the
  everyday model's rewrite sat at `thinking` 30+ min, JSONL frozen at the escalation row (release 0.8.x binary);
  ② during the escalation itself the live tab streamed an endless column of digit strings
  (`1123478 / 2123469 / …`), JSONL frozen at `escalating to qwen…` for 10+ min. A third escalation the same night
  ended `ResponseEnded` (the strong model's stream cut). Pattern so far: **the escalation path** — large context
  (20 KB knowledge doc + guide + drafts) handed to/back from the strong model — is where it happens.
- **Why it is loud now**: `maxTokens` was raised (everyday 120k / reasoning 250k) to stop truncation; the side
  effect is that a degenerate run now streams toward that cap. The idle clock catches *silence*, and a repeating
  stream is not silent — so nothing cuts it before max_tokens or the operator does.
- **How the observer spots it**: it leaves **no JSONL evidence** (uncommitted stream). The session file mtime
  stays frozen while the TUI fills. Before calling anything "hang vs. degeneration vs. thinking", read the live
  agent-one tab (`agentzero-cli terminal-read` on the zero-test tab — Group «zero-test», the `…/PW5` session),
  then compare with the JSONL mtime.
- **Candidate fixes (deferred until recurrence rate + triggers are clearer)**: ① a stream-level repetition
  detector in the provider that cuts a degenerate generation early as a stall → the existing `OnStall` recovery
  (headless-testable with a scripted degenerate stream); ② the per-call watchdog (`maxCallSeconds`, already in
  source, default off) as a wall-clock backstop; ③ request-side `repeat_penalty` / `frequency_penalty`, or
  operator-side server tuning / shorter context / a longer-context model. Root cause is model/server quality.
- **Decision (2026-11-04, operator)**: accumulate only; run more sessions, let data build, then solve.

## What is NOT evidence of a problem

A gap between the last `step` and now that is **shorter than the on-device turn time** is thinking, not a
hang. Check the JSONL mtime before reporting anything stalled. And a **frozen** mtime with the TUI still
scrolling is not a hang either — it is the degeneration case above; confirm by reading the live tab.
