# agent-one: knowledge graph, PDSA, dashboard, sessions

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

**The knowledge graph** (`Graph/`: `KuzuNative` P/Invoke + `KuzuGraph` wrapper
taken from `C:\code\psmon\akka-graph-loop`, `KnowledgeGraph` schema and
queries; `Agent/GraphMemory` the session-level use; `Agent/KnowledgeDistiller`
the 1–3-line extraction; `Commands/MemoryCommand`). An embedded **Kùzu**
database at `<workspace>/graph/knowledge.kuzu`; the shared library
(`kuzu_shared.dll` / `libkuzu.so` / `libkuzu.dylib`, ~13 MB) is downloaded
once by `native/Kuzu.targets` into the gitignored `native/_cache/` and copied
next to the build, test and publish output — the release workflow stages it
into the archive and the smoke test checks it is there. No library → `Open`
returns null → the agent runs without the graph and says so. Schema: `Turn
-LEARNED-> Knowledge -JUSTIFIED_BY-> Rationale`, `Knowledge -ABOUT-> Path`,
`Knowledge -HELPED-> Turn {how}`; one open handle per database (a test that
wants to look inside disposes the session first). Three more fixed-option Jev
questions in `SmartRouter`: after a turn `WorthSavingAsync` (save/skip —
`KeepsKnowledge`: save on the choice, but skip must clear the floor, an unsure
skip keeps; measured "skip" at 0.16 for a turn that wrote a run script → distil
and `Learn` off the turn, on `_background`; the verdict is logged and shown as
a `knowledge:` note); before a turn, when
the graph holds anything and the route is not web, `GraphHelpsAsync`
(consult/skip) then `GraphStrategyAsync` (by_keywords / by_paths / recent /
most_helpful — the "best Cypher" is one of four, run with the request's
words; keywords is the fallback when the chosen one finds nothing), and hits
are injected as `[graph memory]` material with `MarkHelped` edges + use
counts, so ranking learns from use. Two measured misses shaped the rest:
knowledge distilled in English was invisible to a Korean question, so the
distiller's line is now `kind | title | text | keywords` (search words in
English and the user's language, stored in a `keywords` column that
`EnsureSchema` adds to older graphs with `ALTER TABLE`), and when the chosen
query and the keyword pass both find nothing the newest items go anyway
(`recent (fallback)`) — the engine said the graph helps, and a miss on words is
not a no. `ChatSession.UsesGraph` is the test
switch (like `NamesTasks`): consulting and learning would eat a scripted
engine's answers. **`knowledge init|update|rebuild`** (`Agent/KnowledgeScanner`,
`Graph/KnowledgeGraph.Docs.cs`) turns the workspace's Markdown into graph
knowledge: sections split at ATX headings (not inside fences), each put to
`SmartRouter.GuidelineOrKnowledgeAsync` (4 in flight; a word rule without a
key), stored as ordinary `Knowledge` (`source = doc`, so recall finds them)
with the verdict on the edge — `(Doc)-[:GUIDES|:INFORMS {confidence}]->` — and
a Rationale. Incremental by content: Doc hash skips a file, section hash skips
a section, ids are file + heading path + ordinal so an edit updates in place
and keeps `uses`. The commands live in `ChatSession` (`/knowledge`, `/cypher`),
not in a renderer, because the session holds Kùzu's one handle; the CLI opens
the graph itself and forwards to the background session when it cannot.
`KuzuGraph.QueryTable` reads column names from the result. Git Bash rewrites a
leading "/" into its install path, so `AskCommand.UndoMsysPath` puts a
converted slash command back (measured: `/knowledge update` reached the model
as `C:/Program Files/Git/knowledge update`). **Dispose is idempotent** — the graph tests dispose the
session early to open the database themselves.

**The PDSA loop** (`Graph/KnowledgeGraph.Pdsa.cs` the persistence,
`Agent/PdsaMemory` the session-level use, two more fixed-option questions in
`SmartRouter`, `agent-one memory pdsa` the view) — Deming's Plan · Do · Study ·
Act — the loop itself, from the same `akka-graph-loop` (`PdsaWorkflow`) whose
schema the knowledge graph already borrowed. It lives in the **same** `knowledge.kuzu` as the knowledge,
because the point is the edge that a separate database could not hold:
`Cycle -TAUGHT-> Knowledge` (what a finished cycle left behind) and
`Cycle -BUILT_ON-> Knowledge` (what it drew on), beside
`Cycle -HAS_PHASE-> Phase <-RAN_IN- Turn`, `NEXT_CYCLE` and `REINFORCES`.
One turn is one phase and a cycle spans turns. **Planning is the door**: a turn
the scope question sent to the strong model for a design *is* the Plan and opens
a cycle with no question asked (`Decision.Called = false` records that); with no
design and no cycle running, only a **confident** `plan` opens one — inside a
running cycle the step choice is followed without the floor, since a mislabelled
phase costs a row, not an action. A new plan mid-cycle starts the *next* cycle,
abandoning the running one and adding `REINFORCES` when its Study said
`partial`/`unmet` — the verdict, not an Act flag, is the feedback (Study, not
Check). **Act closes the cycle after the turn's distillation**
(`LearnThenCloseAsync`), never before: knowledge is learned off the turn, so
closing first wires up a cycle whose last lesson is not stored yet. Knowledge
learned inside a cycle counts as `TAUGHT` only, never also `BUILT_ON`.
`ChatSession.UsesPdsa` is the test switch beside `UsesGraph` — every test that
scripts the engine sets both, or the step question eats its answers. Tests:
`PdsaCycleTests` (real Kùzu; the graph, `PdsaMemory`, and a session that opens a
cycle on a plan and closes it onto what the turn taught). Design notes:
`Project/AgentOne/docs/smart-mode-jev.md` §8-J.

**The dashboard** (`agent-one dashboard`, `Dashboard/`: `DashboardServer` the HTTP side,
`DashboardData` the read side, `dashboard.html` embedded as `agent-one.dashboard.html`) is an
observer over `~/.agent-one/workspaces/` — memory.md, session JSONL, the Kùzu graph and a Cypher
box, per workspace or across all of them. Four things that keep it an observer and should stay so:
graphs are opened with Kùzu's **read-only** flag (a write is refused by the database, not by a
keyword filter) and **per request, then closed** — a chat or background session in that workspace
is the one writer Kùzu allows, so holding a handle between requests would start the next run
without its memory, and a held graph is shown as `busy` instead; the read-only open passes a 64 MB
buffer pool because Kùzu's share-of-RAM default was most of the cost (25 graphs: 3.4 s → 1.2 s);
the schema comes from the catalog (`show_tables` / `table_info` / `show_connection`), so older
graphs without PDSA or Doc tables still draw; and the server is `TcpListener` on 127.0.0.1, not
`HttpListener` (http.sys URL ACLs), with a per-run token on `/api` and a loopback `Host` check
against DNS rebinding. It reads chunked request bodies too — HttpClient's JSON helpers send them,
and a Content-Length-only reader answered 400 that looked like an empty result.

**The background session** (`Commands/SessionCommand`, `Agent/SessionServer`
+ `SessionClient`, `Services/SessionProtocol` + `SessionRegistry`): `session
start` spawns `agent-one session serve` detached through
`Services/DetachedProcess` — on Windows CreateProcessW with handle inheritance
OFF, because `Process.Start` hands the child every inheritable handle and a
daemon started from a piped shell then held the pipe: `session start | cat`
blocked 3m55s until `session stop` (0.37 s now); elsewhere the three streams
are redirected and dropped. It logs to `logs/session.log`, holds one
`ChatSession` behind a `NamedPipeServerStream`
named from a hash of the home dir and records pid/pipe/root in
`~/.agent-one/session.json`; one at a time, a dead pid is forgotten on load.
Protocol is JSON lines: `PipeRequest{op: ask|status|stop|answer}` in,
`PipeEvent{event: activity|step|delta|note|decided|title|design|ask|choose|
result|error}` out; `ask`/`choose` events wait for an `answer` line on the same
connection, which is how `Approver`/`Chooser` reach the CLI (`ask --yes`
approves up front). `agent-one ask` is the REPL's printing over the client;
`session selftest` runs both ends in-process on a private pipe with the echo
provider — the release workflow runs it. Note `ask` used to alias `run`; it no
longer does. **The turn belongs to the server, not the connection**
(`SessionServer.Turn`): connections are served concurrently and *attach* to the
running turn, so a caller that leaves (Ctrl+C, a tool timeout) does not stop it,
`op: wait` (`session wait`) re-attaches or returns the last result, `status`
answers mid-turn with request / elapsed / steps / activity, and a second ask is
refused as `Busy` (exit 3) rather than queued. `ask` is also the headless chat
(`chat --headless` routes to it): with no session it spawns one itself
(`SessionCommand.SpawnAsync`, passing `AgentOptions.Flags` — the flags as typed,
never the request words), `--detach` returns at once, `--jsonl` streams every
event, and a summary line (`✓ done · time · steps · turn n`) ends on stderr.
`--resume` (start / first ask) resumes the workspace's newest saved
conversation. Approvals go to the first caller still attached; with nobody
attached a command is refused, never left hanging. `op: cancel` (`session
cancel`) ends only the running turn. **Late after-turn events are labelled, not
dropped or mixed in**: `ChatSession.LearnThenCloseAsync` sets an `AsyncLocal`
scope, `IAgentSession.RaisingAfterTurn` reads it inside a Noted/Decided handler,
`AgentLoopActor` carries it as `AfterTurn` on the notice and `AgentGateway`
re-exposes it around the raise — so the server sends them as `after` events and
lists them in status (measured: "knowledge: nothing worth keeping" from turn 1
used to print inside turn 2 as if it judged turn 2). A connection that drops
mid-turn is re-attached by `ask` (`wait`); a session that died is reported as
lost, not as a closed pipe.

**A session belongs to its workspace** (`Services/WorkspaceStore`, under
`~/.agent-one/workspaces/<name>-<sha1[10]>/`): `memory.md` gets one entry per
turn (asked / did / outcome; `MemoryCapChars` 50 000, oldest entries dropped
at an entry boundary) and its newest `MemoryPromptChars` (6 000) open every
session's system prompt (`SystemPrompt.Build(root, memory)`); `sessions/` holds
the workspace's JSONL logs. `/resume` lists them (`SessionSummary`: title,
turns, first prompt) and `/resume <n>` calls `ChatSession.Resume(path)`, which
rebuilds the loop's context from prompt/result pairs (`AgentLoop.Restore`),
restores the last `title` entry, and keeps appending to the same file
(`SessionStore.Open`); the renderers replay the entries on screen. **Task
titles** (`Agent/TaskTitler`) are made by the everyday model from the request,
*beside* the turn (`RetitleAsync`, fire-and-forget on `_background` as the
turn starts — a greeting got "상담 시작 및 문의 응대" and a long build turn
left the header stale until it ended, so now only requests that pass
`SmartRouter.Applies` are named, and at the start): with an engine,
`SmartRouter.TaskSwitchedAsync` (same_task / new_task, choice only) gates the
naming call; without one the task is named once. `ChatSession.NamesTasks` is
the test switch — a naming call racing a test's assertions on provider calls
is the flake it prevents; `ScriptedChatProvider.TitleReplies` answers naming
calls (recognised by `TaskTitler.SystemPrompt`) so they never eat the turn's
scripted replies.
