# agent-one

![agent-one: a request is routed, recalls what the project already knows, runs through the agent loop and its tools, may be escalated to a stronger model, and every turn is remembered](docs/images/agent-one-flow.png)

<sub>How a turn flows. **Route**, **Recall** and **Escalate** are smart mode
(`--smart`) — the decision engine's questions; basic mode goes straight to the
agent loop. The shell tool always sits behind the approval gate, and the
knowledge graph keeps only what a turn was judged to have taught. (Illustration
generated with `gpt-image-2.5`.)</sub>

A standalone CLI agent. Ask it something, it reads your workspace, writes
files, runs commands behind a gate and answers — on Windows, macOS and Linux,
from one native binary with no .NET runtime to install.

```bash
agent-one run "what does this project do?"
agent-one chat
agent-one session start --smart && agent-one ask "build it and run the tests"
```

It is **independent**: `Project/AgentOne` references nothing else in this
repository. AgentZero Lite may drive it as a child process, but agent-one does
not need AgentZero, a GUI, or Windows to run.

What is in the box, one line each — the sections below go into each:

- **Tools with a boundary** — `list_files` / `read_file` / `find_files` / `grep`,
  `write_file` / `edit_file` (workspace root only), `web_search` / `web_read` (GETs), and
  `run_command` (PowerShell or bash in the root) behind a **gate**: risky
  patterns always ask a person, the decision engine clears the rest.
- **Smart mode with Jev** — a small, fast model does the work; a decision
  engine (TypeSafe *System One*) answers fixed-option questions in 0.3 s —
  route, scope, safety, escalate, task switch — and a slower, stronger
  *reasoning model* is brought in only when the engine says the draft needs more.
- **A workspace that remembers** — per-folder memory (50 k chars) that opens
  every session, saved sessions with `/resume` replaying the screen, and a task
  title kept by the model.
- **Long-term memory as a graph** — after each turn the engine judges whether it
  taught anything; what it did is distilled into an embedded **Kùzu** graph with
  the engine's rationale attached, and consulted before any file is scanned.
- **A PDSA improvement loop** — a planning request opens a Plan · Do · Study · Act
  cycle in that same graph; the engine places each following turn in it, Study
  judges the result against what Plan predicted, and Act wires the finished
  cycle to the knowledge it taught and the knowledge it stood on.
- **A background session** — `session start` runs one detached; `ask` sends a
  request from any shell and prints the turn as it happens. That is how the chat
  mode tests itself and how another agent collaborates with this one.
- **The Bot / Loop actor pair** — the conversation runs as AgentZero's
  `AgentBotActor` / `AgentLoopActor` on Akka.NET (a 1.6 nightly) inside the AOT
  binary; the window, the REPL, `run` and the pipe server are renderers over it.
- **Pause** — Esc holds a running turn at its next step; the next line you type
  is read as resume, stop or refine.

---

## Quick start

No API key, fully offline — this is the smoke test:

```bash
agent-one run "hello" --provider echo
agent-one tools prompt          # exactly what the model is told
```

Or set it up on a screen and test the connection without leaving it:

```bash
agent-one setup
```

With a real model:

```bash
agent-one config set provider openai
agent-one config set baseUrl https://api.openai.com/v1
agent-one auth set                      # paste the key; nothing is echoed
agent-one models                        # proves the key and URL, and lists models
agent-one config set model gpt-4o-mini
agent-one run "summarize the README" -v
```

The key goes in `~/.agent-one/credentials.json`, never in `config.json`, and
`auth set` reads it from a hidden prompt or stdin so it stays out of your shell
history. Exporting `$OPENAI_API_KEY` still works as a fallback.

Against a local server (Ollama, LM Studio, vLLM, llama.cpp — all speak the same
wire format, which is why there is only one provider):

```bash
agent-one config set provider openai
agent-one config set baseUrl http://localhost:11434/v1
agent-one config set model qwen2.5-coder:7b
agent-one run "what is in this folder?"
```

## Commands

| Command | What it does |
|---|---|
| `agent-one run <prompt>` | Ask once, print the answer, exit. The prompt may also arrive on stdin. |
| `agent-one chat` | The chat window: transcript above, your line at the bottom. `--plain` or a pipe gives the line REPL. `/status`, `/resume`, `/new`, `/reset`, `/exit`; Esc pauses a running turn. |
| `agent-one session` | The one background session: `start` (detached, `--resume`), `status` (live progress), `wait`, `cancel`, `stop`, `selftest`. |
| `agent-one knowledge` | The knowledge graph (alias `memory`): `init` / `update` / `rebuild` from the workspace's markdown (guideline vs knowledge, judged by Jev), `guidelines`, `schema`, `query "<cypher>"`, `search`, `pdsa`. In chat: `/knowledge …`, `/cypher …`. |
| `agent-one ask <request>` | Send one request to the background session — starting it on first use — and print the turn. `chat --headless` is the same. `--detach`, `--yes`, `--json`, `--jsonl`. |
| `agent-one config` | `show` / `get` / `set` / `path` / `reset` over `~/.agent-one/config.json`. |
| `agent-one setup` | Full-screen settings: connection, model, reasoning model, options, smart mode (`tui` still works as an alias). |
| `agent-one models` | List what the configured endpoint can run (`*` marks the configured one). Exit 1 if it refuses or lists nothing. |
| `agent-one auth` | `show` / `set` / `check` / `clear` / `import`. `--jev` addresses the TypeSafe key, `--reasoning` the strong model's. |
| `agent-one jev` | `check` / `choose` — put a decision to TypeSafe and see the distribution. |
| `agent-one decide` | The same engine as a plain command for scripts and other agents: question + options in, **one JSON object** out (`choice`, `confidence`, `confident`, every option's probability). Exit 0 decided · 1 engine failed · 2 bad request. |
| `--smart` / `--basic` | On `run` and `chat`: route and escalate through the decision engine, or straight to the loop. |
| `agent-one tools` | `list` / `show <name>` / `prompt`. |
| `agent-one memory` | The workspace's knowledge graph: stats, `recent`, `helpful`, `search <words>`, `path <fragment>`, `pdsa`, `query "<cypher>"`. |
| `agent-one dashboard` | A local web page over everything agent-one left behind — every workspace's memory, sessions and knowledge graph, plus a Cypher box; one workspace or all of them. `--port`, `--open`. |
| `agent-one home` | Where agent-one keeps its files. |

Shared flags for `run` and `chat` — each one overrides the stored config for
that invocation only:

```
-r, --root <dir>      Workspace the tools may read and write (default: cwd)
    --worktree <name> Work in a git worktree of its own (see "A checkout of its own")
-p, --provider <name> echo | openai
-m, --model <name>    Model id
    --base-url <url>  OpenAI-compatible endpoint
    --max-steps <n>   Tool-loop budget (1..100)
    --temperature <t> 0..2
    --timeout <secs>  Per-request timeout
    --no-session      Do not write a transcript
    --json            One JSON object on stdout instead of prose
-v, --verbose         Trace each tool call on stderr
-q, --quiet           No progress display, no streaming
-y, --yes             run only: approve commands the gate would have asked about
```

### Watching it work

A run that searches the web and reads two pages takes twenty seconds, and twenty
silent seconds read as "it has hung". So it narrates, on **stderr**, and streams
the answer to **stdout** as the model writes it:

```console
$ agent-one run "What is Akka.NET in one sentence? Search the web first."
… searching the web for "What is Akka.NET"
✓ web_search  (1.1s)
… thinking about what came back
Akka.NET is an open-source toolkit and runtime that provides an idiomatic .NET
implementation of the actor model for building highly concurrent, distributed,
and fault-tolerant applications.
```

The live line rewrites itself in place in a terminal, and degrades to one plain
line per step when stderr is redirected — a CI log wants a record, not an
animation. Because the narration is on stderr, a pipe is unaffected:

```console
$ agent-one run "reply with exactly: PIPED" > answer.txt
… thinking
$ cat answer.txt
PIPED
```

`--quiet` silences it, and `--json` implies quiet.

The model streams JSON — `{"tool":"final","args":{"text":"…"}}` — so what you see
is the decoded `text` field being written, never the braces. A **tool call**
streams nothing: `grep` also has a `text` argument, and printing a search pattern
as though it were the answer would be a lie with a very plausible shape.

Exit codes: `0` answered, `1` stopped early (budget, repeat, parse, provider),
`2` usage error, `130` cancelled. `--json` makes the outcome machine-readable:

```console
$ agent-one run "hi" -p echo --json
{"ok":true,"stopReason":"Final","text":"hi","steps":1,"elapsedMs":8,"provider":"echo","model":"gpt-4o-mini","session":"/home/me/.agent-one/sessions/20260922-120005-run.jsonl"}
```

## Settings TUI

`agent-one setup` (`agent-one tui` is the same screen) walks the settings as a five-step
stack, in the order they actually depend on each other:

```
1. Connection  →  2. Model  →  3. Reasoning  →  4. Options  →  5. Smart
```

You cannot sensibly pick a model before the endpoint and key are right, and the
endpoint is the thing that knows which models exist — so step 2 asks it. Step 3
is the same shape again for the stronger model, with everything defaulting to
the step before.

### 1. Connection — where and who

```
╭─ agent-one config ──────────────────────────────────────────╮
│[1. Connection] →  2. Model     →  3. Reasoning  →  4. Options → │
│                                                             │
│› provider        openai  ←→                                 │
│  baseUrl         https://a1.example.com/v1                  │
│  apiKey          sk-lm-…Kpvc                                │
│  apiKeyEnv       OPENAI_API_KEY  (not set)                  │
╰─────────────────────────────────────────────────────────────╯
 paste the key itself here — stored in ~/.agent-one/credentials.json, never in config.json
 ↑↓ move · Enter edit · ←→ cycle · Tab next · s save · t test · q quit
```

**`apiKey` takes the key itself.** It is echoed as dots while you type, shown
masked afterwards, and written to `~/.agent-one/credentials.json` — never to
`config.json`, so the config file stays safe to paste into an issue or copy
between machines.

**`apiKeyEnv` is a fallback, and it holds the NAME of an environment variable,
not a key.** Pasting a key there is now refused with a message saying where the
key goes; a config file that already contains one is flagged on load, and
`agent-one auth import` moves it into the store.

Lookup order: the stored key first, then `$apiKeyEnv`.

### 2. Model — asked, not typed

`Tab` moves on, and **arriving at this step calls `GET {baseUrl}/models`**:

```
╭─ agent-one config ──────────────────────────────────────────╮
│ 1. Connection → [2. Model]     →  3. Reasoning  →  4. Options → │
│                                                             │
│  google/gemma-4-e4b                                         │
│› text-embedding-nomic-embed-text-v1.5                       │
│  · type a model id myself ·                                 │
│                                                             │
╰─────────────────────────────────────────────────────────────╯
 the list came from the endpoint itself — picking from it cannot be a typo
 ✓ 2 models from http://localhost:1234/v1/models
 ↑↓ pick · Enter take · e type · b back · Tab next · s save · t test · q quit
```

The list starts on the model already configured and stays up after a choice, so
a mis-pick costs one keystroke. The last row always falls through to typing an
id by hand, and `e` does the same — a listing that is stale or incomplete is
never a dead end.

**That one request is also the health check for step 1.** It exercises the base
URL, the network path and the API key at once, so a list appearing means all
three are right. Nothing appearing names what failed and sends you back:

```
✗ HTTP 401 — no API key: $OPENAI_API_KEY is not set — check baseUrl and $OPENAI_API_KEY · b to go back, e to type an id
✗ HTTP 401 — the endpoint rejected the key in $OPENAI_API_KEY — …
✗ cannot reach http://localhost:11434/v1/models — …
✗ http://localhost:1234/v1/models answered, but listed no models — …
```

An empty list is treated as a failure, not as an empty picker: an endpoint that
answers but offers nothing is a misconfiguration, and saying so is more use than
a blank box. The `echo` provider lists itself, so the whole flow is walkable
offline with no key at all.

### 3. Reasoning — the strong, slow model

The everyday model is small and fast and answers first. This step names a
second, stronger model that a hard question can be escalated to — the
escalation itself is smart mode's job; this is only where it points.

```
╭─ agent-one config ──────────────────────────────────────────╮
│ 1. Connection →  2. Model  → [3. Reasoning] →  4. Options → │
│                                                             │
│  reasoningBaseUrl       (same as the connection)            │
│  reasoningApiKey        (same as provider key)              │
│› reasoningModel         (none — Enter to pick, e to type)   │
╰─────────────────────────────────────────────────────────────╯
 the slow, strong model hard questions escalate to · Enter lists the endpoint's models, e types an id · empty = never escalate
 ↑↓ move · Enter list · e type · b back · Tab next · s save · t test · q quit
```

Every row defaults to the step before: an empty `reasoningBaseUrl` means the
same endpoint, an empty `reasoningApiKey` means the provider key — the common
case of one gateway serving two model sizes needs nothing but the model id. An
empty `reasoningModel` means there is no strong model and nothing is ever
escalated.

`Enter` on `reasoningModel` asks *that* endpoint for its list, exactly as step 2
does, and the list overlays the step: `Enter` takes one, `Esc` closes it, `e`
types an id by hand. `t` on this step tests the reasoning model, not the
everyday one. `agent-one auth set --reasoning` stores the key from the command
line; `agent-one config set reasoningModel <id>` does the rest without a screen.

### 4. Options — how the loop behaves

`maxSteps`, `temperature`, `timeoutSeconds`, `webTimeoutSeconds`,
`commandTimeoutSeconds`, `browserCdpUrl` (the Chrome DevTools endpoint the
browser tools attach to when it answers — `http://127.0.0.1:9222` by default,
`off` to always use a browser of their own), `saveSessions`. All have working
defaults, which is why they come late.

### 5. Smart — plan first, then decide

```
╭─ agent-one config ──────────────────────────────────────────╮
│ … →  3. Reasoning  →  4. Options  → [5. Smart]              │
│                                                             │
│› smartMode        off  ←→                                   │
│  jevApiKey        ts-abc…w9k2                               │
│  jevBaseUrl       https://api.typesafe.ai/v1                │
│  jevModel         jev-latest                                │
│  jevConfidenceFloor     0.60                                │
╰─────────────────────────────────────────────────────────────╯
 the TypeSafe (Jev) key for smart mode — a different service · h to check it
 ✓ jev-1.13.0 · 184 ms, noul 0.97, 41+12 tokens
 ↑↓ move · Enter edit · h check · b back · s save · t test · q quit
```

`h` makes **one real question** to TypeSafe rather than checking that a file
exists — a key that is present but wrong would otherwise pass the check and fail
later, which is the mistake this screen already exists to prevent. The reply
carries the served model, the round trip, and the token count.

The TypeSafe key is a second key for a second service: it goes in the same
`credentials.json`, in its own slot, and storing one never disturbs the other.

Turning `smartMode` on **runs the health check first** and stays off if it
fails: it is not a preference, it is a dependency.

## The chat window

`agent-one chat` in a terminal opens a window rather than a prompt:

```
 [smart]  agent-one · turn 3
  agent-one chat · openai · google/gemma-4-e4b
  tools: files: C:\work\repo · web: the web (read-only: search and fetch)

› How do I keep data consistent when moving to microservices?
  route: → web  (confidence 0.91)
  ✓ web_search  (1.2s)
  ✓ web_read  (4.8s)
◆ With the saga pattern and event sourcing …

  escalation: escalating to qwen/qwen3.8-27b  (confidence 0.83)
  ✓ reasoning  qwen/qwen3.8-27b · 2 913 chars  (24.1s)
◆ Data consistency across microservices has three layers to look at …

 done in 61.2s · 4 steps
› ▌
```

The answer streams into the transcript as the model writes, and the transcript
scrolls: the **mouse wheel** moves three lines, **PageUp/PageDown** a page,
**Ctrl+End** returns to the live end, and a scrollbar on the right shows where
you are. A pasted paragraph stays on the one input line as a window around the
cursor (`…` marks a cut end) instead of wrapping into the transcript. New text does not pull
you back down while you are reading — the header says `↑ N lines above the
end · Ctrl+End to follow` until you do. The header also says which mode you
are in and whether a turn is running; the bottom line is yours. Shift+Tab
switches basic ↔ smart, Esc clears the line (twice: quit), Ctrl+D quits.

**Esc while a turn runs pauses it.** Nothing can interrupt a model
mid-sentence or a command mid-run, so the turn finishes the step it is on
and then waits — the status line says so — and the line you type next is
read for what it means: an empty line or "continue" resumes, "stop" abandons
the turn (it ends as cancelled), and anything else is a *refinement* — put in
front of the model as `[the user, mid-turn] …` before it thinks again, so
"use tabs, not spaces" mid-build changes the build. With a TypeSafe key the
decision engine reads the line (resume / stop / refine, one fixed question);
without one a short word list does, in English and Korean.

```
› build a board API
  ✓ write_file  (0.0s)
  … thinking about what came back            ← Esc
  ⏸ pausing at the next step — type to go on, 'stop' to abandon, or say what to change
› write the tests too
  pause: refining: write the tests too  (confidence 0.81)
  … thinking about what came back
  ✓ write_file  (0.0s)
```

Long answers are folded to the window width *before* they reach the transcript
(`Tui/SoftWrap`). That is a performance fix, not a cosmetic one: Termina's
streaming node re-measures a line for every cell it draws, and one
2,300-character answer line froze the window for nine seconds (measured with a
stack dump). Short lines make the cost vanish.

### Doing things, not just answering

The agent can **create files** and **run commands**, so "scaffold a FastAPI
service and run its tests" is a request it can carry out, not just describe:

```
› write a Python script hello.py that prints hello, run it and check the output
  route: → workspace  (confidence 0.85)
  scope: small — going ahead  (confidence 1.00)
  ✓ write_file  (0.0s)
  safety: safe — asking you  (confidence 0.37)
  ⚠ run this command?  python hello.py
  in C:\work\scratch · not run unasked because: the decision engine judged it safe (confidence 0.37)
approve (y/n) › y
  ✓ run_command  (1.2s)
◆ Created and ran hello.py. Output: hello
```

Three rules hold whatever is asked:

- **Files are only ever written under the workspace root** (`--root`, default:
  the current directory). A folder you name by its absolute path — "compare
  with D:\other\project" — becomes **readable** for the rest of the session
  (the note says so), and never writable.
- **A command runs unasked only when it is plainly safe.** A fixed list of
  patterns (`rm -rf /`, `sudo`, `format`, a piped installer, `git push --force`
  …) always asks you; for the rest the decision engine judges, and only a
  *confident* "safe" runs on its own. Everything else lands on the input line
  as a question — `y` runs it, anything else skips it and tells the model so.
  Without a TypeSafe key every command asks.
- **Large work is designed first.** In smart mode a workspace request is sized;
  one the engine calls large goes to the reasoning model for a design — file
  layout, responsibilities, order of steps — which the everyday model then
  builds step by step. The design's first lines are shown as it comes back, so
  you can follow what is being built. **When the design hinges on a choice**
  (storage engine, framework, structure) the strong model says so up front,
  and the turn stops to ask you — pick a number, press Enter for its
  recommendation, or type your own — before anything is written.
- **A turn always ends with an account of itself.** The model is told to close
  a piece of work with what was done, what is left, and 1–3 next steps. A turn
  that runs out of step budget mid-build gets one more call, without tools, to
  say the same — the stop is still named after it, but the last thing on
  screen is a summary, not `[stopped: MaxSteps]`. The budget itself is 50
  steps by default (`maxSteps`): a scaffold is many `write_file` steps before
  its first build, and eight was one file short.

**F2** (or `/status`) prints the session's status block: the task's name,
context size and a token estimate, how many times the decision engine was
called and for how long, escalations, designs, tool calls, commands approved,
the workspace memory's size, and which folders are readable. `/new` starts a
fresh session with a new log file.

### A session in the background, driven from the CLI

```bash
cd ./myproject
agent-one ask "scaffold a FastAPI hello service"    # no session yet: starts one here, then the turn
agent-one ask "now add a /health route"             # the same conversation, turn 2
agent-one chat --headless "what did you change?"    # the same thing under chat's name
agent-one ask --yes "run the tests"                 # approve commands without asking back
agent-one ask --detach "refactor the models"        # hand it over, return at once
agent-one session status                            # state working · 41.2s · 3 steps · now: write_file
agent-one session wait                              # attach, print the rest, then the summary line
agent-one session cancel                            # end the running turn; the session and conversation stay
agent-one ask --jsonl "…"                           # every event as a JSON line, the result last
agent-one session stop
agent-one ask --resume "where were we?"             # a new session that picks the last conversation up
```

The first `ask` in a folder spawns `agent-one session serve` there (with any
chat options it was given: `--smart`, `-m`, `-r` …), detached, holding one
`ChatSession` behind a local named pipe (`~/.agent-one/session.json` says
where); `session start` does the same explicitly. Every later `ask` carries
the conversation on. `ask` prints the turn's events as they happen —
progress on stderr, tool steps, the streamed answer on stdout, decisions, the
design's head — and ends with one summary line on stderr:

```
── ✓ done · 8.1s · 1 step · turn 3 — `agent-one ask "…"` carries on
```

**The turn belongs to the session, not to the caller.** Connections are served
concurrently and attach to the running turn; a caller that leaves — Ctrl+C, a
tool-call timeout — does not stop it, and `session wait` attaches again (or,
with nothing running, prints the last result). `status` answers while a turn
runs: the request, how long, how many steps, what it is doing now. A second
`ask` while one runs is refused with exit code **3** (busy), not queued, and
`session cancel` ends the running turn without ending the session. If the
connection drops mid-turn, `ask` re-attaches by itself; if the session itself
died, it says so (the request was lost — `ask --resume` carries on). What the
previous turn does *after* its result — distilling knowledge, closing an
improvement cycle — often lands during the next request; it is printed as
`(after the previous turn — …)` and kept in `status`, never shown as the new
turn's own verdict. A
question comes back to the first caller still attached: a command to approve
(`y`, or `--yes` up front) or a design choice to make (a number, Enter for the
recommendation); with nobody attached a command is refused and a choice takes
the recommendation. A caller that is not at a terminal and does not want
`--yes`'s blanket approval passes `--answers <file>`: each question is printed
and then waits for the next line appended to that file (`y`, `n`, a number, or
words), so a driving agent approves one command at a time. The conversation, the log and the workspace memory are the
same as the window's. One session at a time; a second `start` is refused while
the first is alive, and a stale record from a crash is cleared. Exit codes:
0 answered · 1 failed or stopped · 2 usage · 3 busy.

Two reasons it exists: **chat mode can be self-tested with no terminal** —
`agent-one session selftest` runs server and client in one process over a
private pipe on the echo provider, and the release smoke test runs it on every
artifact — and **another agent can drive this one** from a script, reading
`--json` results or the `--jsonl` event lines.

### Long-term memory as a graph

Beside the memory file there is a **knowledge graph** — an embedded
[Kùzu](https://kuzudb.com) database under the workspace folder, queried with
Cypher, the shape borrowed from `akka-graph-loop`'s per-project graph memory.
The file remembers what happened; the graph keeps what was *judged worth
knowing*, and gets better the more it is used.

```
Turn ──LEARNED──▶ Knowledge ──JUSTIFIED_BY──▶ Rationale   (the engine's judgement, attached)
                     │  ──ABOUT──▶ Path                   (the files it concerns)
                     └──HELPED──▶ Turn                     (each later turn it was handed to)
```

**After every turn** the decision engine is asked one fixed question — did
this turn produce knowledge a future session would be glad to have? — and
and unless it answers *skip* with confidence does the everyday model distil it into one to three lines
(`kind | title | text`: fact, decision, fix, procedure, constraint). Each is
stored with the engine's verdict, confidence and the evidence it saw as a
`Rationale` node, linked to the turn and to the paths it names. All of it
off the turn, after the answer is on screen.

**Before a turn** — when the graph holds anything and the route is not the
web — the engine is asked whether the graph can help *this* request, given a
summary of what it holds (counts, the paths it knows most about, the newest
titles). On *consult* it picks one of four queries — by keywords, by the
paths named, newest first, most helpful first — and what comes back reaches
the model as `[graph memory] …` material **before any file is scanned**.
Every item handed over gets a `HELPED` edge and a use count, and the
queries rank by use, so the knowledge that keeps helping rises. Each item
also carries search words in English and in your language, so a question
asked in Korean finds what was learned in English; and when no query finds
anything, the newest few items go to the model anyway — the engine said the
graph helps, and a miss on words is not a no.

```
› check that it builds
  route: → workspace  (confidence 0.96)
  graph: consulted via by_keywords — 2 item(s)  (confidence 0.81)
    ↳ (procedure) Build command
    ↳ (fix) Missing entry point
  ✓ run_command  (2.4s)
◆ Build succeeded …
```

**The workspace's own documents go in too** — `agent-one knowledge init` (or
`/knowledge init` in chat, `agent-one ask "/knowledge init"` headless) reads
every Markdown file under the root, splits it at its headings, and puts each
section to the decision engine: *is this a guideline — a rule for whoever
works here — or knowledge — how things are?* The answer is the edge:

```
Doc ──GUIDES {confidence}──▶ Knowledge   (a guideline the document states)
Doc ──INFORMS {confidence}──▶ Knowledge  (knowledge the document states)
          Knowledge ──JUSTIFIED_BY──▶ Rationale · ──ABOUT──▶ Path(the file)
```

The sections are ordinary `Knowledge` nodes, so the recall before a turn finds
them with no extra step. `knowledge update` is incremental by content: a file
whose hash has not changed is skipped, inside a changed file only the sections
whose text changed are judged again (an edited section keeps its node and its
use count), and sections or files that are gone are removed; `rebuild` judges
everything again, and a folder argument limits any of them. Measured on this
repository: 335 files, 2,951 sections judged in 218 s; the next `update`, with
nothing changed, took 0.3 s. Without a TypeSafe key a word rule (must / never,
and the same words in Korean …) classifies instead and each rationale says so.

```bash
agent-one knowledge init                    # build (the graph is created on first use)
agent-one knowledge update docs             # only what changed, only under docs/
agent-one knowledge guidelines 10           # the guidelines, strongest first
agent-one knowledge schema                  # tables and relationships, for writing Cypher
agent-one knowledge query "MATCH (d:Doc)-[:GUIDES]->(k:Knowledge) RETURN d.path, k.title LIMIT 20"
agent-one ask "/cypher MATCH (d:Doc)-[e]->(k) RETURN label(e), count(*)"   # the same, through the session
```

`knowledge` and `memory` are one command. Kùzu allows one open handle per
database, and a running background session holds it — then `knowledge
init/update/guidelines/query` are sent to the session as `/knowledge …` and
`/cypher …` rather than failing. `query` prints the result's own column names
(`--columns n` keeps the old headerless output).

`agent-one memory` shows what the graph holds; `memory query "MATCH (k:Knowledge)-[:ABOUT]->(p:Path) RETURN p.path, k.title"`
runs any Cypher. The graph needs Kùzu's shared library next to the binary
(the build fetches it, the release archive carries it); without it the agent
runs as before and the status block says `graph off`.

### The improvement loop — Plan · Do · Study · Act

Work that is planned runs as a **PDSA cycle**, recorded in the same graph as
the knowledge — Deming's loop, with the third step **Study** ("what did we
learn?") rather than Check ("did it pass?"). The shape comes from
`akka-graph-loop`'s `PdsaWorkflow`; here one turn is one phase and one cycle
spans several turns.

```
Cycle ──HAS_PHASE──▶ Phase ◀──RAN_IN── Turn      (which turn performed which step)
  │  ──NEXT_CYCLE──▶ Cycle                       (the order they ran in)
  │  ──REINFORCES──▶ Cycle                      (this one exists because that one fell short)
  │  ──TAUGHT──▶ Knowledge                       (on closing: what it left behind)
  └──BUILT_ON──▶ Knowledge                       (on closing: what it drew on)
```

**Planning is the door.** A turn the scope question sent to the stronger model
for a design *is* a Plan, so it opens a cycle with no further question. With no
design and no cycle running, the engine is asked which of the four steps the
request is, and only a **confident** `plan` opens one — an unsure guess would
drag the next several turns into a cycle nobody asked for. Everything else
leaves the loop out of the way: "run the build" starts nothing.

**While a cycle runs**, that same question places every turn, and the choice is
followed without the confidence floor — a mislabelled phase costs a row, not an
action. A *new* plan mid-cycle is the exception, because it starts the next
cycle: the running one is abandoned and the new one `REINFORCES` it when its
Study said `partial` or `unmet`.

**Study asks what the plan predicted against what happened** — `met`,
`partial` or `unmet` — and that verdict is the loop's only feedback edge. A
cycle that acted without ever studying closes `unjudged`, not as a success.

**Act closes the cycle onto knowledge**, and does it *after* the turn's
distillation has finished — knowledge is learned off the turn, so closing
first would wire up a cycle whose last lesson is not stored yet.

```
› How should the new board API be structured?
  route: → workspace   scope: large — qwen3.8-27b designs first
  pdsa:  cycle #3 opened at plan
◆ Under src/Api …

› Good — build it that way and run the build
  pdsa:  cycle #3 · do
…
› Run the tests and see whether it went to plan
  pdsa:  cycle #3 · study → the plan was partial
…
› Commit what works and write down what is left
  pdsa:  cycle #3 · act
    ↳ cycle #3 closed (partial) — taught 2, built on 1
```

`agent-one memory pdsa` prints the cycles with their phases and both knowledge
lists; the status block carries one line
(`pdsa  3 cycles · 9 phases · plan met 1/2 · 5 knowledge edges`). The loop needs
the graph: without Kùzu it is off, like the graph itself.

### The workspace remembers

A session belongs to its workspace (`--root`, default: the current directory),
and the workspace keeps two things under `~/.agent-one/workspaces/<name>-<hash>/`:

- **`memory.md`** — one entry per turn: what was asked, which tools ran, how it
  ended. Capped at 50 000 characters, oldest entries falling off. The newest
  part of it opens every session's system prompt, so a new chat in the same
  folder knows what was built there a minute — or a week — ago.
- **`sessions/`** — this workspace's transcripts. `/resume` lists them, newest
  first, each with its task name and turn count; `/resume 2` picks one up: the
  screen replays it as it was, the model gets its questions and answers back
  as context, and the same file keeps being appended to. A turn that never
  finished — stopped, failed, or cut off with no result — comes back too: its
  request, why it ended, the tool steps it took and the head of its design, so
  "재개" / "continue" carries on from the first step not done instead of
  starting over. (A dropped connection is retried on its own twice before
  anyone is asked, and whatever a provider throws ends the turn *with* its
  steps — measured, a mid-stream drop once made a turn that had already
  written a file vanish without a trace.)

```
› /resume
  ── sessions in this workspace (newest first) · /resume <n> to pick one ──
   1. 09-22 22:55 · 3 turns · Fix the board API build errors  (this one)
   2. 09-22 22:19 · 6 turns · Build the board API
› /resume 2
  ── resumed 20260922-221944-chat · Build the board API ──
› make the board api
  route: unsure (answer_directly), all tools stay available · confidence 0.58
  ✓ write_file  (24.3s)
  …
  ── continuing from here ──
```

**The task's name** is made by the model from the request, in the background
as the turn starts — so the header says "Board API development" seconds in, not
minutes later when a long build ends — and shown in the header, the status
block, the resume list and the memory. A greeting ("hello", "hi") is not a task
and names nothing. With a TypeSafe key, each new request is first put to the
decision engine as "same task or a new one?" (0.3 s), and the model is only
asked for a new name when the task changed; without one, the task is named
once per session. `run` and the echo provider never name anything.

**The workspace's own instructions are read, and its files looked at, before
anything is planned.** Measured (2026-11-06, music-harness): asked "종말의 그날
1,2 를 통합해 뮤비작성을 진행해보자", agent-one never opened `AGENTS.md`, whose
dispatch table sends "뮤비 만들어" to `harness/engine/mv-forge.md`, nor the todo
that held both episodes' video ids, genre and art style. The strong model
designed "join two local videos with ffmpeg" for 493 s, the build looked for
the files that design invented, and the turn asked the person to put them in a
folder it had just created. Three things now stand in the way:

- **`AGENTS.md` / `CLAUDE.md`** (`Agent/WorkspaceGuide`) at the root go into
  every system prompt as the owner's rules, and into the design request. Cut to
  6 000 characters (4 000 for a design) at a heading, with the headings of the
  rest listed so the model knows what to `read_file`; a `CLAUDE.md` that only
  imports `@AGENTS.md` is skipped. Re-read on `/new` and `/resume`.
- **The request's own words are searched for** (`Agent/WorkspaceProbe`, smart
  mode, a workspace or unsure route): text files only, the file tools' skip
  rules plus build caches, ≤ 6 000 files and 3 s (music-harness: 1 097 files,
  0.3 s). A Korean word loses its particle (종말의 → 종말), and a word's weight
  is how few files hold it, so "진행" or "make" scores nothing without a stop
  list. The best files go to the model as `[workspace]` material and to the
  design, whose prompt now says never to assume an input exists that the
  context does not show, and never to offer a choice the context answers.
- **An answer that hands the work back is checked** when the probe found files
  and the turn read none of them: `SmartRouter.HandBackAsync` (proceeds /
  hands_back — the claim check cannot see it: "put the videos in assets/in"
  claims nothing false). A hand-back goes back once, with the files listed.
  Every turn that used tools is asked now, not only one that changed nothing.
- **A review must examine what it judges.** "Review the six takes" was once
  answered by ranking them from their lengths and the plan. Such an answer
  (`unbacked_review`) goes back once with a plan from the strong model, and a
  command that only lists files (`Get-ChildItem`, `ls`) does not count as
  examining them.
- **Earlier work like this one is shown** (`Agent/WorkspacePrecedent`): when
  the work lives in one folder of a collection (`songs/2026-11-07-x` among
  other dated song folders), the newest siblings that got further are listed —
  their scripts, media, logs, and the lines of their notes that say how a step
  was run ("받기: `dv-fetch.cjs out 4 --match …`").
- **Guessing is caught.** A command that reads a media file not on disk is
  refused before anyone is asked; a second empty try of the same command with
  a different quoted value gets a note to look the value up instead.

When input or output is a pipe — or with `--plain` — the same conversation runs
as a line-at-a-time REPL, which is what scripts and tests drive. Both are thin
renderers over one `ChatSession` — as is `run`, a single turn of the same
session — so a turn routes, runs, judges its draft and escalates identically in
all three. That is not an aesthetic choice: three copies of that logic would
drift within a week.

### A checkout of its own

The workspace root is fixed when a session starts and nothing is ever written
outside it, so "do this apart from what is already here" cannot be asked of the
model mid-session — the separation has to exist before the first turn.
`--worktree <name>` makes it:

```
agent-one chat --worktree song-1          # from anywhere inside the repository
agent-one ask  --worktree song-1 "…"      # the background session starts there too
```

- The worktree is `<repo>-worktrees/<name>`, beside the repository, on branch
  `agent-one/<name>`, created from the commit the current checkout is on. Asking
  again — from the main checkout or from inside the worktree — reuses it.
- The checkout you started from is not touched: its branch, its uncommitted
  changes and its git-ignored files stay where they are.
- Git-ignored files (generated media, caches) are not copied. A session in a
  linked worktree may **read** the main checkout from the start — the same
  read-only grant a folder named by absolute path gets — and still writes only
  under its own root.
- The system prompt names the checkout: its branch, whether it is the main
  checkout or a linked worktree, and whose the main checkout is. A worktree has
  its own workspace store (`~/.agent-one/workspaces/…`), so its memory, sessions
  and knowledge graph are its own as well.

Detection reads git's own files and starts no process; only creating a worktree
runs `git`. Tests: `GitWorkspaceTests`.


### Looking back: the dashboard

`agent-one dashboard` starts a small web server on `127.0.0.1` and prints a
link; click it and the browser shows what agent-one has recorded — for one
workspace, or for all of them at once.

```console
$ agent-one dashboard
agent-one dashboard · C:\Users\me\.agent-one\workspaces

  http://127.0.0.1:8790/?t=770b6497aa6aad7b68f9babff03743b1

  read-only · 127.0.0.1 only · the link carries this run's token
  Ctrl+C to stop
```

`t` is this run's access token, not something to type: the link carries it,
the page sends it with every API call, and it lasts until Ctrl+C — the next
run prints a new one. `--open` opens the link in the default browser.

The sidebar picks the scope — **All workspaces**, or one project — and every
tab follows it. The screenshots below are real records: five workspaces
agent-one worked in (a board API, two Tetris builds, this repository, and one
whose Markdown was scanned into the graph). Those conversations were in
Korean, so the Korean text in the Memory, Sessions, Graph and Cypher shots was
translated into English with an image model (`gpt-image-2.5`); the header,
sidebar, toolbars and every number are the original pixels.

#### Overview — where agent-one has been

![Overview: tiles and one row per workspace](docs/images/dashboard-overview.png)

One folder under `~/.agent-one/workspaces/` per `--root` agent-one has run
in. What the numbers count:

| Value | Counted from | Reads as |
|---|---|---|
| Memory entries | `## …` blocks in `memory.md` | finished turns — every turn writes one, judged or not |
| Sessions | `sessions/*.jsonl` | conversations (`chat`, `run`, the background session) |
| Knowledge | `Knowledge` nodes | what was judged worth keeping from turns, **plus** document sections from `knowledge init` — which is why a scanned repository shows 3,435 and a Tetris build 10 |
| Turns in graph | `Turn` nodes | turns the graph knows about — fewer than memory entries, since a turn becomes a node only when the decision engine consults the graph for it or judges it worth keeping |
| Files known | `Path` nodes | files some knowledge is `ABOUT` |
| PDSA cycles / Docs scanned | `Cycle` / `Doc` nodes | improvement cycles opened by planning turns; Markdown files `knowledge init` read |

The **Graph** column is `readable`, `busy` (a running chat or background
session holds the database — see below), `none` (no graph yet) or `off` (no
Kùzu library). A greyed row is a workspace whose folder no longer exists — its
record outlives it; the sidebar can hide those. A green dot marks the
workspace the background session is attached to.

#### Memory — what each turn asked, did and ended with

![Memory: one card per turn](docs/images/dashboard-memory.png)

`memory.md` parsed back into cards, newest first (across workspaces when the
scope is All, with a workspace chip). **asked** is the request's first line,
**did** the tools that ran — a red ✗ is a call that failed — and **outcome**
the start of the answer, or `stopped (reason)` when the loop gave up. The top
card is the kind of thing this view is for: two `run_command` calls failed,
then a `write_file`, and the outcome still opens with "complete". *memory.md*
switches to the raw file.

#### Sessions — the turn as it happened

![Sessions: a transcript as a timeline](docs/images/dashboard-sessions.png)

A transcript, step by step. Blue dots are prompts (with `smart` / `basic`),
green are results, grey are tool steps with how long each took (click one to
expand it), red is a failed step, and amber is the decision engine: which
**route** it chose, how it sized the work (**scope**), whether the graph was
consulted, whether the turn was worth keeping — each with its confidence and
milliseconds. Here a request routed `work_in_workspace` at 0.96, was sized
`needs_design` at 0.95, spent 530 s getting a 5,687-character design from the
reasoning model — and then ended on a `final` that is a raw `grep` envelope
rather than an answer. The memory card says "done"; the transcript says what
actually came back.

#### Graph — what was kept, and why

![Graph: a knowledge node selected, its edges highlighted](docs/images/dashboard-graph.png)

The Kùzu graph drawn as nodes (colour per table, size per number of edges)
and edges. The chips toggle tables, the box highlights nodes by text, captions
can be turned off, and the limit sets how many of each table's newest rows
are drawn. Clicking a node lists its properties and every relationship; a
relationship is clickable, and *Open in Cypher* writes the query for it.

The selected node is one piece of knowledge, and its edges are the schema
reading itself aloud: it is a `procedure` with keywords in both languages,
`ABOUT` three files, `LEARNED` from the turn "go ahead as proposed", and
`JUSTIFIED_BY` a Rationale captioned **`skip 0.31`** — the engine leaned
*skip* but below the confidence floor, and an unsure skip keeps the item.
`uses 0` means no later turn has been handed it yet; each `HELPED` edge would
raise it.

#### Cypher — ask across every graph

![Cypher: turn → knowledge → rationale across all workspaces](docs/images/dashboard-cypher.png)

Any query, run against the chosen workspace or all of them; across
workspaces each row gains a leading `workspace` column, and a graph that
rejects the query (an older one without a table, say) becomes one grouped
line above the results instead of failing the rest. Presets cover the common
questions (newest knowledge, most helpful, why it was kept, files, turns and
what they taught, PDSA cycles, document guidelines, the table list); a
history remembers what you ran, and *Copy CSV* takes the rows away.

The query shown walks `Turn -LEARNED-> Knowledge -JUSTIFIED_BY-> Rationale` —
what each turn taught and on what verdict. Every row in this sample reads
`skip` between 0.31 and 0.49: everything in these graphs was kept because the
engine was *unsure*, not because it said *save*. That is a finding about
`jevConfidenceFloor`, and it takes one query to see.

It is an **observer**, and built so it cannot become anything else:

- **Read-only by the database, not by a filter.** Every graph is opened with
  Kùzu's read-only flag, so `CREATE` / `DELETE` in the Cypher box is refused by
  Kùzu itself ("Cannot execute write operations in a read-only database").
  Files are only read.
- **It never holds a graph.** Kùzu allows one writer per database across
  processes, and a chat or background session in that workspace is that
  writer — so the dashboard opens a graph per request and closes it again,
  with a 64 MB buffer pool instead of Kùzu's share-of-RAM default (measured on
  25 graphs: the workspace list went from 3.4 s to 1.2 s). A graph a running
  session holds shows as **busy** until that session ends; the memory and
  transcripts beside it still read normally.
- **Three locks on the door.** The socket binds `127.0.0.1` only; every `/api`
  call must carry the per-run token from the printed link, so another site
  open in the same browser cannot read your history; and a request whose
  `Host` is not the loopback is refused, which is what stops a DNS-rebinding
  page from calling in under its own origin.
- **Nothing to install or fetch.** The page is embedded in the binary and its
  CSP allows no network but its own API; the graph layout is a small force
  simulation in the page, not a CDN library.

The schema is read from Kùzu's catalog (`show_tables`, `table_info`,
`show_connection`) rather than written into the page, so a graph made by an
older agent-one — before PDSA or document scanning — draws with the tables it
has, and a table added later appears without a dashboard change. The server
is a few hundred lines over `TcpListener` (`Dashboard/DashboardServer.cs`), not
`HttpListener`, whose http.sys URL reservations make a non-admin listen on
Windows depend on the machine. The default port is 8790; when it is taken, any
free port is used and printed.

## Smart mode

Off by default. On, a turn asks the decision engine (TypeSafe *Jev*) two
questions with fixed options — no planning LLM call, so each costs about 0.3 s:

```
request (≥ 10 chars)
   │
   ├─ ① route: web · files · answer directly ──> the loop, restricted to that family
   │        (unsure: every tool stays available)
   │
   └─ the everyday model drafts an answer with what the tools found
            │
            ├─ ② escalate?  keep the draft ──────────────────────> answer
            │              escalate ──> the strong model reasons over the
            │                          same material ──> the everyday model
            │                          writes the final answer from it
            └─ (no reasoning model configured: the draft is the answer)
```

**① Route.** "Which resource does this need first?" — search the web, read the
workspace, or answer directly. The chosen family is the *only* one the loop may
use that turn: a call outside it is refused with a message, not run. A small
model treats a suggestion as one option among many; a refusal it understands.
Below the confidence floor nothing is restricted. Requests under ten characters
("hi", "ok") skip the engine entirely.

**② Escalate.** After the draft, the engine sees the request, everything the
tools returned, the draft, and **which model wrote it and which one is on
offer** — "is this good enough?" means something different from a 4B model than
from a 27B one. If it says the request needs more, the strong model (step 3 of
the TUI) gets the same material and thinks it through; its answer goes back into
the everyday model's conversation as `[reasoning:<model>] …`, and *that* model
writes the final answer — same voice, same language, borrowed thinking. A
strong model that cannot be reached leaves the draft standing and says so. A
**web turn** (a confident web route with page material) has a higher bar: it
escalates only at ≥ 0.95, and never when the draft is mostly the pages' own
words (≥ 60 % of its distinct words, `ShareFromMaterial`). A lookup is right or
wrong by what was read, and the strong model reads the same pages — measured
twice: eleven video titles sorted by topic, escalated at 0.94 and at 0.86, the
same table back 169 s and 206 s later. What a lookup lacks is more reading.

The strong model also gets the conversation's **earlier answers** (the last
two, 2 500 characters each) — in the escalation and in the design pass alike.
Measured: one turn sorted a channel's videos into a table, the next asked for a
music video "from 종말의 그날 1 and 2"; the design pass got only the analysis's
first line (the digest keeps numbered items, and a table has none) and designed
"join two local video files (recommended)" out of nothing.

```console
[smart] > How do I keep data consistent when moving to microservices?
(route: → web · confidence 0.91)
… searching the web for "MSA data consistency"
✓ web_search  (1.2s)
✓ web_read  (4.8s)
With the saga pattern and event sourcing …
(escalation: escalating to qwen/qwen3.8-27b · confidence 0.83)
… reasoning with qwen/qwen3.8-27b
✓ reasoning  (24.1s)
Data consistency across microservices has three layers to look at …
```

**Shift+Tab** switches basic ↔ smart, and the header (or, in the REPL, the
prompt) says which you are in. With no TypeSafe key the toggle refuses and says
why. `run` has the same modes via `--smart` / `--basic`, and is literally one
turn of the same session.

Every decision is in the session log as a `route` or `escalation` entry with
its choice, confidence and cost. [`docs/AgentLoop.md`](docs/AgentLoop.md) walks
the loop as it runs — the step loop, the turn pipeline with every smart-mode
question in place, and why the confidence floor applies to some of them and not
others; [`docs/smart-mode-jev.md`](docs/smart-mode-jev.md) is the pre-build
review of Jev itself.

`agent-one jev choose` is the bench for it — a decision put to the service by
hand, with the whole distribution shown:

```console
$ agent-one jev choose "The user asked how to build this repository."     -q "How should the agent answer?"     -o read_local="The answer is in files here; read them."     -o search_web="It needs outside information; search the web."     -o answer_now="Enough is already known; just answer."
choice      read_local
confidence  0.910
distribution
  [###################·] 0.940  read_local
  [#···················] 0.060  answer_now
  [····················] 0.000  search_web
(jev-1.13.0 · 306 ms · 376+42 tokens)
```

`--repeat n` reports min/median/max latency, because one measurement includes
connection setup and says almost nothing. Fewer than two options never reaches
the network: there is nothing to decide.

`agent-one decide` is the same call as a contract, for scripts and for other
agents — `jev choose` is read by a person, `decide` is parsed by a program.
One JSON object on stdout for every outcome, failures included (`ok:false`),
non-ASCII left readable, and an exit code that separates "the engine could not"
(1) from "the request was wrong" (2):

```console
$ agent-one decide "Tests fail only on Windows paths; one Path.Combine call."     -q "Which fix?" -o patch="change the one call" -o rewrite="replace the path module"
{"ok":true,"question":"Which fix?","choice":"patch","choiceDescription":"change the one call",
 "confidence":0.99,"confident":true,"floor":0.6,"ranked":[{"name":"patch",…,"probability":1},…],
 "message":"jev-1.13.0 · 406 ms · 360+31 tokens","elapsedMs":406,"called":true}

$ echo '{"question":"Ship today?","context":"2 flaky tests","options":{"ship":"release now","wait":"fix the flakes first"}}'     | agent-one decide --input -
```

Options are read the same way the agent's `decide` tool reads them
(`DecisionInput`): `-o name=desc` pairs, `--options "a: x; b: y"` (or one per
line), or JSON — an object, or an array of strings or `{name, description}`.
`confident` is `confidence ≥ --floor` (default `jevConfidenceFloor`).

### Keys

| Key | Does |
|---|---|
| `Tab` / `n` / `PageDown` | Next step · `Shift+Tab` / `b` / `PageUp` / `Esc` — previous step |
| `↑` `↓` (`k` `j`), `Home` `End` | Move within the step. The list wraps. |
| `Enter` | Edit the selected value, prefilled. On step 2, take the highlighted model. |
| `←` `→` | Cycle a value with a fixed set (`provider`, `saveSessions`). |
| `e` | Step 2 only: type a model id by hand. |
| `l` | Ask the endpoint for its models again, from any step. |
| **`t`** | **Send one tiny request through the settings as they stand** and report latency and reply, or the exact failure. |
| `s` | Save — config to `config.json`, a newly typed key to `credentials.json` · `r` reload from disk · `d` restore defaults |
| `q` | Quit. With unsaved changes it asks once; any other key disarms the confirmation. |

`Esc` goes back a step and only quits from the first one — it is a stack, so
`Esc` means "back", not "lose my work".

A rejected value keeps you in edit mode with what you typed, so you fix it
instead of retyping. The TUI refuses to start when stdin or stdout is
redirected — a full-screen UI in a pipe renders escape sequences into a log file
and then waits for a key that cannot arrive. Scripts use `agent-one config set`.

The same listing is on the command line, for scripts and for a health check
without opening a screen:

```console
$ agent-one models
  google/gemma-4-e4b
* text-embedding-nomic-embed-text-v1.5
(2 models from http://localhost:1234/v1/models)

$ agent-one models --base-url https://api.openai.com/v1
agent-one models: HTTP 401 — no API key: $OPENAI_API_KEY is not set
agent-one models: check baseUrl (https://api.openai.com/v1) and $OPENAI_API_KEY
$ echo $?
1
```

The count goes to stderr so the list pipes cleanly:
`agent-one models | fzf | xargs agent-one config set model`.

**Implementation** — the rules live in `Tui/ConfigTuiModel.cs`, a state machine
that takes `ConsoleKeyInfo` and holds no terminal, so the steps and the key map
are unit tested; `ConfigTuiPage` only projects it. The framework is
[Termina](https://github.com/Aaronontheweb/termina), chosen because it is the one
TUI measured to survive Native AOT here (`Docs/agent-netclaw/README.md` records
the measurement). `agent-one setup --selftest` drives the real screen from a
scripted key source and checks where it landed. Run it in a terminal: with no
terminal attached at all it does not return, so the release smoke test leaves
it out and checks `--version`, `--help`, an echo turn and `session selftest`.

Step navigation and the picker are checked below the UI in that selftest, on
purpose: arriving at step 2 starts an asynchronous listing and the screen
ignores keys while it is in flight, so a scripted walk would race the request
and fail at random rather than when something is broken.

The same selftest then boots the chat window against the echo provider, types
a 300-word line, submits it and presses PageUp — checking that the window ends
up reporting "scrolled up". Every key is queued before the window starts. That
is deliberate: a key pushed into an *idle* virtual queue is forwarded by a
continuation that, under Native AOT, runs only when the loop next wakes for
something else — 2–9 seconds of nothing, measured. Real console keys take a
different path and arrive in under 100 ms (also measured, with SendKeys against
the published binary), so users never see it; the selftest simply never lets
the queue go idle. It works because the echo turn completes inside the Enter
keystroke, so PageUp finds the answer already in the transcript.

## How it works

The conversation runs as the same two actors AgentZero's Bot mode uses —
Akka.NET, a 1.6 nightly, inside the AOT binary:

```
 REPL · window · run · pipe server
        │  StartAgentLoop / CancelAgentLoop / ResolvePause / session commands
        ▼
 /user/bot        AgentBotActor   — the gateway: spawns the loop lazily, one turn
        │                           at a time, hands every event to the renderer's
        │                           callbacks in order
        ▼
 /user/bot/loop   AgentLoopActor  — the agent: owns one ChatSession, Idle ⇄ Running,
        │                           the turn on the pool, exactly one AgentLoopResult
        ▼                           per StartAgentLoop (cancelled or not)
     ChatSession  — the turn: smart routing, the graph, the loop, the gate, the memory
```

`AgentLoopProgress` (Thinking / Acting / Generating / Done / Error) is a phase
tick, `AgentLoopResult` the end of a run, `AgentLoopNotice` the side channel
(decisions, titles, designs, what the graph learned), `PersonNeeded` /
`ResolvePause` the pause for a person. `Actors/AgentGateway` wraps the pair in
the same events-and-delegates surface `ChatSession` has, which is what the
renderers hold. Inside the session, the turn is:

```
 prompt ──> AgentLoop ──> IChatProvider ──> model
              │  ▲                            │
              │  └──── [tool:<name>] result ──┘
              ▼
          CompositeToolbelt
             ├── files  LocalFileToolbelt, sandboxed to --root (+ read grants)
             ├── edit   the same belt: write_file, edit_file, root only
             ├── web    WebToolbelt, read-only GETs
             └── exec   ShellToolbelt: PowerShell / bash in --root, behind the gate
```

### Tools

Read-only verbs, two that only ask (a judgment, a tool's usage), a browser, and the verbs that
change things — each family behind its own gate: the path sandbox for
`write_file` / `edit_file`, the command gate for `run_command` (its `process_*` companions
only look at and stop what that gate already let run). A test keeps every verb that writes or runs
inside those two families.

| Verb | Does |
|---|---|
| `list_files(path)` | List a directory. Skips `.git`, `bin`, `obj`, `node_modules` and friends (not `.claude`). At the root it also names the Claude skills found for the workspace — see below. |
| `read_file(path, offset, limit)` | Read a UTF-8 file, truncated at 64 KB (the truncation note says where to continue). With `offset` (first line, from 1) and/or `limit` (lines; 400 when only `offset` is given) it returns that window under a `[path lines a-b of n]` header and ends with where the rest starts or `[end of file]`. No line-number prefixes: the next step is often an `edit_file` whose `old_text` is copied from it. |
| `find_files(pattern, path)` | Find by name pattern (`*.cs`) anywhere below a path. |
| `grep(text, path, glob)` | Which files contain a piece of text, with line numbers. Case-insensitive **plain text, not a regex** — the pattern comes from a model, and a regex from an untrusted source is a way to hang the process, not a feature. |
| `web_search(query, count)` | Search the web. Titles, URLs and snippets. |
| `web_read(url)` | Fetch one page and return its readable text, truncated at 24 000 characters. |
| `write_file(path, content)` | Create or overwrite a file **under the root only**, folders created as needed. Always the whole file — for new files; the prompt sends every change to an existing file to `edit_file`. A rewrite of an existing file (≥ 12 lines) that keeps ≥ 60 % of its lines is **held** and handed back as the exact `edit_file` call for the part that changed (`Agent/RewriteCheck`); the same rewrite sent again is written. Identical content is "nothing to write". |
| `edit_file(path, old_text, new_text)` | Change part of an existing file (str_replace), same sandbox as `write_file`. `old_text` must occur **exactly once**; a miss or an ambiguous match writes nothing and says how to fix the call — where the text's first line is, with the `read_file` window to copy it from, or "add a neighbouring line". A CRLF file accepts an LF `old_text` and keeps its own line ends; an empty `new_text` deletes. It counts as a file write everywhere the loop asks "did this turn write?" (`ToolCatalog.IsFileWrite`). Measured (2026-12-16, PDSA cycles 1–2, gemma-4-26b, a web chat): with `write_file` alone a one-line fix was a whole-file rewrite and one turn spent 29 min on a 102,000-char call; with `edit_file` the fixing turns made no whole rewrites, the largest call was 3,011–4,511 chars, and a failed edit was corrected by the next call from the hint. An earlier note here said small models cannot quote old text exactly; measured, the hint makes that a one-step recovery. A miss whose first line is found also shows the **first line that differs**, the file's line beside the model's (PDSA cycle 3: a 100-line `old_text` had lost a `let` and a trailing comment, and three identical retries ended on the repeat guard). |
| `run_command(command, background)` | One shell command in the root — PowerShell on Windows, bash (or sh) elsewhere — output and exit code back. Runs only when the gate says so. Past `commandTimeoutSeconds` the person is asked: wait more, leave it in the background, or stop it. A server or watcher (`background: true`, or detected) is asked about **before** it starts — background, smoke run, or not at all — and returns once it says it is up. |
| `process_status(id)` | What this session started: every process (no id), or one with its state, address and newest output. |
| `process_stop(id)` | Stop a process this session started, and everything it started. |
| `cli_guide(name)` | The built-in usage card of a well-known command-line tool — playwright-cli, gh, git, ffmpeg, yt-dlp, node, python, dotnet, docker, rg, curl, jq — and whether it is installed here. No name lists them. Reads nothing, runs nothing, so no route rules it out. |
| `find_tool(name)` | Looks for a tool on **this machine** before anything is installed — a command, a Python module or a node package: PATH, the Python environments the workspace (and the main checkout it is a worktree of) and the user already have, node packages, and the workspace's own scripts for it. Returns where it is and the exact way to run it. `agent-one tools find <name>` is the same search for a person. |
| `browser_open(url)` | Open a page in a real browser and return its title, URL and element tree with `[ref=eN]` refs. Attaches to the person's Chrome when one listens on `browserCdpUrl` (a **new tab** — theirs is left alone), else opens a browser of its own. |
| `browser_snapshot()` · `browser_read()` · `browser_find(text)` · `browser_tabs(index)` | Look at the current tab: its element tree, its visible text (24 000 chars), the elements matching a text, or the tab list / switch to a tab. |
| `browser_look()` | **See** the current tab: a screenshot, measured — the background colour, how much of the screen is drawn and where (a box, the main colours, a 32×16 map), for every `<canvas>` how much of its own area is drawn and how large that is against the canvas, and what changed since the last look. The only verb that sees what a canvas, WebGL or an image shows. Numbers, not a verdict; the PNG stays in the workspace store's `browser/look.png`. |
| `browser_click(ref)` · `browser_fill(ref, text, submit)` · `browser_press(key)` | Act on the page by a ref from the latest snapshot; each returns the page as it now is. The first action on a site asks the person; a yes holds for that site for the session. |
| `decide(question, options, context)` | Put a judgment call to Jev: one of 2–12 options, with its confidence and the whole distribution. The engine also sees the person's request, not only the model's summary. Smart mode asks Jev questions the code chose; this one the model chooses, mid-turn. It touches nothing, so a smart-mode route never rules it out; with no TypeSafe key it answers "unavailable" and the model decides alone. Same code path as `agent-one decide`. |

The file verbs all resolve paths against `--root` and refuse anything that lands
outside it. `grep` skips files over 2 MB and anything containing a NUL byte, and
stops at 100 matches.

**A test report is held to what the test printed** (`Agent/TestReport`, PDSA cycle 3, tests in
`RewriteAndReportTests`). Measured (2026-12-17, gemma-4-26b, "make a Tetris web game and e2e-test it"): the
first build's test printed `INFO` for three of its six scenarios and the answer reported all six passed; a
mutation run of that test caught 0 of 3 planted defects (no rotation, no line clear, no game over). Now: the
prompt says a test must be able to fail and an unchecked scenario is "not verified"; a script run directly whose
`PASS` lines are printed with no check before them gets a `[check]` note on that run naming the lines; and a
final whose PASS/✓ items outnumber the pass lines of the last test run is sent back once (step `overstated`).
Also from that run: a test script that closes its own server (`.close(` / `process.exit(`…) in a `test`/`spec`/
`e2e` path runs in the foreground, not as a background server; a look repeated in a row (`process_status`…) whose
result changed is a new look, not a repeat; and a product name such as `Node.js` is not a missing file. Measured
after the change, the third build's test asserted every scenario and caught 2 of 3 planted defects — but it read
game state, not the screen, so a falling piece drawn black on black and a game-over overlay that never says "game
over" passed it, and it was flaky (passed 2 of 6 runs on the unchanged game: it reads the score from the page before the next frame draws it) while the answer reported "6/6 PASS"
from the runs that happened to pass.

**A UI test is held to the screen, and a first pass is run again** (PDSA cycle 4, tests in
`ScreenAndRunawayTests`). From cycle 3's measurements: a browser test (`page.goto` under Playwright, Puppeteer,
Selenium…) run directly gets a `[check]` note when the page it drives draws on a `<canvas>` and the test reads no
pixels (`getImageData`, `toDataURL`, a screenshot it compares — one saved on failure is an artifact, not a check),
or when it reads only the page code's own values (`window.game…`) and neither text nor pixels from the page
(`TestReport.ScreenBlindNote`); a final that reports passes from such a test is sent back once (step
`screen-blind`). Assertions that hold whatever the program does — `after >= initial`, `assert.ok(true)` — are named
with the run (`TestReport.Unfailable`). A test reported as passing on its first pass after failing runs is sent back
once to be run again unchanged (step `unconfirmed`, `TestReport.Unconfirmed`), and that rerun is let past the
repeat guard. The prompt says it too: a UI test looks at the screen, compares strictly, waits for the state it
checks.

**A reasoning that goes round one sentence is cut off early** (`OpenAiCompatChatProvider.RepeatedSentence`, PDSA
cycle 4). Cycle 3's 134-minute turn spent about 48 minutes in five reasonings that ran to the 24,000-character cap,
each circling one sentence with a word changed between rounds ("Wait, I see the error in my edit_file attempt … It
should match! Maybe there's a-"), which the exact-cycle detector (≤ 256-char period) never matched. Now a sentence of
40+ characters that the reasoning's tail holds four times ends the call as a degenerate stall at the next 2,000-char
check, and the retry quotes that sentence back ("if that is the next action, take it now as one tool call; if it is a
doubt, settle it with one tool call"); a second runaway on the same step replaces the nudge rather than stacking it.

**What cycle 4 measured instead: the test never ran** (same Tetris request, four turns, 2026-12-17/18). None of the
four checks above got a chance to fire in the field — they are pinned by unit tests only — because no turn got its
e2e test to start. Three fixes came from the turns themselves:
- *A write already on disk is a no-op, not a repeat* (`AgentLoop.AlreadyOnDisk`, `AgentLoopGuards.NoOpWritesLeft`):
  turn A re-sent a successful `write_file` three times, spending a build's whole repeat budget, then re-sent an edit
  that had just landed and ended on the fourth repeat with its fix never tried. Such a resend is now answered "already
  on disk" (three times at most), and a fix written while a command's failure is the latest news carries "`<command>`
  failed before this change and has not run since".
- *A global node package is not usable by name* (`NodePackageFinder.GlobalUse`): turn B's `.mjs` test imported
  `playwright`, which is installed globally only; the install gate refused the local install ("already on this
  machine") and its card gave `require('<absolute path>')`, which fails inside an `import` on Windows. Turn C took the
  `npx playwright test` runner, which loads config and specs itself, and failed 17 runs in a row. The card now leads
  with `npm init -y` (only without a package.json — without one npm links into a parent folder; measured, it took the
  user's home) then `npm link <package>`, and keeps `createRequire` + `npm root -g` lines for a single script.
- Not fixed: turn D wrote one tool call for 27 minutes (63,043 characters and growing) — the reasoning is bounded,
  a tool call's body is not.
The finding behind all three is the next cycle's subject: agent-one does not yet investigate its environment and
prepare a tool for itself; it reacts to error text. A card that tells it the answer is the opposite of that ability.

**The agent surveys the machine; it is not handed a tool's usage** (`Tools/Cli/ToolSurvey`, PDSA cycle 5, tests in
`ToolSurveyTests`). The operator's rule after cycle 4: preparing a tool — understanding what the OS offers, finding
what is already installed and what other agents on the machine already use, choosing what fits — is the ability to
raise, and installing a second copy of something that is here is waste. So:
- `survey_tools(keywords)` (family `guide`; `agent-one tools survey [keywords]` for a person, ~4 s) reports **facts**:
  OS, shell and runtimes with versions; agent-one's own verbs; the commands on PATH by the folder that provides them
  (what the user installed first, the OS's own folders left out); globally installed node packages with their
  descriptions and commands; installed browsers and whether one listens for remote debugging; the skills and prompts
  other agents keep (Claude project / user / plugin skills, Codex prompts and skills); and the MCP servers they are
  configured with — **name and program only**: never an environment, a header, an argument after a flag or a URL's
  query, which is where keys live. Keywords bring the matches first. It ends "these are facts, not instructions".
- The prompt puts the survey before the choice (what is here wins → learn it from its own `--help`/docs → prove it
  with the smallest example that can fail → propose an install only when nothing here can do it), and the design
  prompt forbids naming a tool, library or import line for work that needs one: the plan cannot see the machine.
- Cycle 4's `npm link` / `createRequire` recipes were taken back out of the global-package card; it states why a
  by-name import fails and stops.
- `Agent/RepeatedFailure`: the third failed run with the same error (paths, numbers and colour codes removed) gets
  "what you changed is not the cause — find it" (step `same-error`), and every third after.
- A reply past 48,000 characters is cut off and retried as one small step (`ReplyLimitChars`; 160,000 for the strong
  model); the unparsed-reply budget is for replies in a row (`AgentLoopGuards.ReplyParsed`).
Measured on "3D Tetris, checked in a real browser window" (gemma-4-26b): the turn surveyed before writing a file,
tried no install, opened the page in a real window with its own browser verbs, and after three "Cannot find module
'@playwright/test'" failures stopped rewording the import, surveyed again and changed course — cycle 4 repeated at
that point 17 times. Two reasoning loops were cut at 8,009 and 10,013 characters (24,000 before). Not solved: it never
found out how to use the global package (no `--help`, no docs, no web), skipped the small proof, reported "e2e
complete" with no passing run — and the game, 10/11 by the pixel referee, draws every piece into a 25-pixel dot in
the middle of the canvas, which agent-one has no verb to see (a snapshot is the element tree, not the pixels).

**The agent can see, and a tool run from memory is said so** (PDSA cycle 6, tests in `SeeAndLearnTests`). From
cycle 5's measurements:
- `browser_look` (`Tools/Browser/ScreenFacts` over `PngImage`, a PNG reader of our own — no imaging package under
  Native AOT): the tab's screenshot as numbers. Checked in a real browser on cycle 5's game: "canvas 600×400 … all inside
  a 24×23 px box — 4 % of its width, 6 % of its height". A canvas page this turn wrote, opened with the browser verbs
  and never looked at, holds the answer once (step `unlooked`).
- `Agent/ToolUsage`: a program (`npx playwright`, `python -m pytest`, `ffmpeg`… — not a builtin, not an interpreter
  running the workspace's own script) that fails a second time with nothing read about it this turn — its own
  `--help`, a file under a path naming it, a web search, `cli_guide` / `find_tool` — gets "you are running it from
  memory: find how it is used here, then prove it with the smallest run" (step `unlearned`, once a program). It holds
  no tool's usage. A test of 30+ lines written before any test has run gets a prove-it-small note.
- `TestReport.NeverPassed`: test runs counted by what the command invokes (a runner that never starts prints no PASS
  or FAIL to hold a report to); an answer after runs that all failed, silent about it, is sent back once (step
  `never-passed`) and then carries `⚠ test runs this turn: N, passed: 0`.
- From the turns themselves: gemma's native call with **single-quoted** strings is read (it ended one turn unparsed and
  wrote a file named `'projects/…/index.html'`, quotes included); an argument written beside `args` is still that
  argument; a spec's scenarios that act and check nothing are named with the run (`TestReport.Assertless`, step
  `assertless`); two or more timeouts in a visible window get "run only the failing scenario — the runner's --help says
  how" (each timed-out scenario reopened the window on the operator's screen); from the second reasoning cut-off in a row
  on one step the retry demands an observation, not more thought (`AgentLoop.ObserveNudge`); a turn that ends on such a
  cut-off gets the wrap-up a step-budget stop gets; `style.css` is not missing beside `styles.css`.
Measured on the same "3D Tetris, checked in a real window" request (five turns, 97 minutes): the usage note fired on
the second "Cannot find module", and the next run started the model's own Playwright runner in a real window for the
first time in three cycles (it pointed `NODE_PATH` at the global packages); the last turn fixed three collision bugs
and reported 5/5, run twice. Not solved: **`browser_look` was never called** — once the runner worked, verification
was the runner's count, and its scenarios read `window.__tetris` only, so blocks stacking outside the board's frame,
a game over that never shows and a score stuck at 0 all passed (pixel referee 10/12). Ten reasoning cut-offs, about
forty minutes, went to finding an endless loop by reading code in the model's head; it never ran the suspect function.
Two turns were lost to tool-call syntax before the work began.

**A page built and verified is not done until it has been seen** (PDSA cycle 7, tests in `SeenBeforeDoneTests`).
Cycle 6 gave the model eyes and it never opened them, so the question is now asked of the turn, not of a path:
- `TestReport.UnseenNote`: a turn that wrote a page (an .html, or a script / stylesheet with an .html in its folder or
  above — tests are not pages) and verified it (a test command ran, or the browser verbs acted) with no `browser_look`
  and no passing test that reads pixels has its answer sent back (step `unseen`), twice at most, then carries
  `⚠ the page was never looked at on screen this turn`. A turn that only wrote a page is not held.
- `ScreenBlindNote` has a third shape — movement judged by `window.…` values while text is also read — and applies to
  a spec a runner runs (`TestReport.SpecRun`), not only to a script run directly.
- After two reasoning cut-offs in a row, a file change that arrives instead of the observation asked for is not taken,
  once (step `observe-first`).
- `browser_look` also reports elements drawn mostly outside the nearest ancestor that has an id ("10 element(s)
  «.face» are drawn mostly OUTSIDE «#board» — its box is x 528–752 …; they lie in x 740–789", checked on cycle 6's game).
Measured on the same request, one turn, 39.7 minutes to a final answer: held as unseen, the model opened the page in a
real window and looked five times, once after each key. It also read the runner's `--help` after the usage note and ran
six one-line proofs — both for the first time. Not solved: **it did nothing with what it saw** — the game has no
gravity and ↓ moves the piece up (pixel referee 9/12), no game file changed after the looks and the answer has no
sentence about the screen; numbers without an expectation are not a judgement. And when the runner would not start
(a global package is invisible to an ESM import even with `NODE_PATH`), it fell back to a headless script that presses
two keys and checks nothing, and reported "1/1" — the request said "not headless".

**Adopt before building** (PDSA cycle 8, tests in `AdoptBeforeBuildTests`). In cycles 5-7 every 3D game was drawn by
hand — CSS transforms once, a projection written from memory the next time, upside down — and eight turns made no web
call at all: on the workspace route the first web call of a turn was refused. Now:
- the workspace route (`SmartRouter.FamiliesFor(Route.Files)`) includes the web family, for research — a library's
  documentation, an error message;
- the system prompt (ADOPT BEFORE YOU BUILD) and the design prompt (a design that opens with `ADOPT:` and a research
  step) say that a capability a well-known library does well — 3D rendering, physics, charts, maps, parsing a format —
  is adopted, not hand-written: search, read the official getting-started, choose one and say why, build on it the way
  its documentation shows. No library is named anywhere; which one comes from the search;
- `Agent/LibraryAdoption`: the web searches and reads before the turn's first write are recorded as step `research`;
  a request in such an area whose first page file is written with no research gets a note on that write (`handmade`);
  an answer whose written pages load a library (a CDN URL, an import map, a bare import, node_modules, a lib/vendor
  file the turn did not write) that no page read this turn names is sent back once (`unread-library`).
Measured on the cycle 5-7 request, two turns from the same memory: both adopted Three.js and wrote down why, neither
wrote projection code. One is the first game of the cycles the operator called a normal Tetris (pixel referee 11/12);
the other read the official manual and still wrote a Skypack import that cannot build that version — the page throws
on load, and the model looked at the blank canvas twice without ever seeing the error, which nothing it receives
carries. Every `web_search` got DuckDuckGo's bot check ("no results parsed"), and `research` counted only the
searches that succeeded. Both turns again failed to start an e2e runner.
Fixed before cycle 9, from those turns: a search answered with the service's bot check is reported as
`search REFUSED …` with the way to search in the person's browser (`WebFetcher.IsBotCheck`; the check is not
worked around), `browser_open` / `browser_look` carry `[page errors]` — each module script imported again (a failed one
fails again with its message, a loaded one is cached and does not run twice), 400+ responses, and errors caught since
the first look; on cycle 8's pages it reports Skypack's build error for turn B and nothing for turn A — and `research`
counts tries and answers apart.
Cycle 9 (WebMCP + a Jev player on that game) found the worst parse defect so far: gemma's own call syntax with an
unfenced value was read up to the first `,` or `}`, so a `}` inside code closed the arguments and a comma turned the
rest into new arguments — and the cut file was written as a success, 43 times (a working game's `main.js` became the
13 bytes `import { Game`). `GemmaNativeCall` now refuses a call that does not end where its arguments close, and a
`write_file` / `edit_file` carrying an argument name the tool does not take (`PhaseOneFixesTests`).

**Claude skills are part of the search** (`Tools/ClaudeSkillScope`). In a
workspace set up for Claude Code the method usually lives in a skill, and the
walk used to skip every dot-folder — `.claude/skills` was invisible and plugin
skills sit outside the root, so a request like "find it in the Claude skills"
had nothing to find. Now, detected on first use:

- the project's `.claude/skills/*/SKILL.md`, `.claude/commands`, `.claude/agents`
  (`.claude/worktrees`, `projects` and other non-definitions stay skipped);
- the user's `~/.claude/skills` and every plugin **enabled** for the workspace —
  `enabledPlugins` in the user's `settings.json` (project `settings.json` /
  `settings.local.json` win), resolved through `plugins/installed_plugins.json`
  (an install for this project beats the user-wide one; an install for another
  project is not this one's). Config folders: `$CLAUDE_CONFIG_DIR`, `~/.claude`
  and every `~/.claude-*` profile with a `settings.json`; one copy per plugin.
  `AGENT_ONE_CLAUDE_HOMES` replaces the list;
- the workspace paths those skills name (`harness/knowledge/tools/x.md`,
  `tools/gen.js`) — project files first, record folders such as `logs/` left out.

`list_files .` names them under the listing; `find_files` / `grep` from the root
walk skills, then those linked paths, then everything else, so a hit cap is not
filled with logs before the guidance. A plugin's folder is readable (its
`references/` sit beside the skill) and never writable.

**Known tools are built in, not researched** (`Tools/Cli/KnownCli`). Measured
(2026-11-05, music-harness): asked to "use the Playwright CLI in CDP mode", the
model ran one web search, wrote a script that `require`d a package the folder did
not have, and asked the person to restart Chrome by hand — while `playwright-cli`
was installed and a debuggable Chrome was already listening. What a small model
is not told it has, it does not have, and digging up a tool's flags is the step
it fails most. So each known tool has a PATH probe (PATHEXT-aware: npm installs
`.cmd` shims) and a short card; the system prompt lists the installed ones and
`cli_guide` hands out the card. A card teaches and grants nothing — the tool
still runs through `run_command` and its gate. Missing tools are reported with
their install line; the agent never installs them itself. A tool pip installed
without an executable on PATH is found as its module (`python -m yt_dlp`, probed
with `--version`), and the prompt and card say to run it that way — measured, a
module-only yt-dlp was reported missing, and a channel analysis stopped at the
eleven videos a browser page showed instead of the channel's 457.

**Look before installing** (`Tools/Cli/ToolLocator.cs`, `ToolLocatorTests`).
Measured (2026-11-16, music-harness): the workspace runs Whisper through its own
scripts in an environment prepared months earlier (`.local/whisper-env`,
faster-whisper). agent-one ran `python -m whisper` on the system Python, got "No
module named 'whisper'", asked to `pip install openai-whisper`, and when that was
declined told the user to install it themselves. Nothing had looked. So looking
is built in, as a list of finders that is meant to grow (`ToolLocator.Finders`:
add an `IToolFinder`, add it to the list):

| Finder | Looks in |
|---|---|
| `path` | executables on PATH (PATHEXT-aware) |
| `python-env` | any folder with a `pyvenv.cfg` up to three levels under the workspace **and the main checkout a worktree came from** (dot folders included), plus the user's own: `~/.virtualenvs`, conda / miniforge envs, pipx, uv tools, per-user Python installs. A package is matched by its import name or its dist-info name (`opencv-python` ↔ `cv2`) |
| `node` | `node_modules` of the workspace and main checkout, and the global npm folder |
| `workspace` | the workspace's own scripts named after the tool (`Tools/whisper/align.py`) — a project that wraps a tool has usually settled the environment question in the wrapper |

Names have aliases (`whisper` ↔ `openai-whisper` ↔ `faster-whisper`, `PIL` ↔
`pillow`, …): a **related** package that is already installed answers for the one
asked for, marked `~` instead of `✓`. The search is used in three places, so it
cannot be skipped by a model that forgets the verb:

- **`find_tool`** — the model asks; the card gives the exact command
  (`"…/whisper-env/Scripts/python.exe" your_script.py`).
- **The command gate** — `ToolLocator.InstallTargets` reads `pip install`,
  `python -m pip install`, `uv pip`, `pipx`, `conda`, `npm i`, `winget`, `choco`,
  `scoop`, `brew`, `apt`. An install of something the search finds is **refused
  before anyone is asked**, with the card. An install of something it does not
  find always goes to a person (never auto-approved as "safe"), and the question
  says the machine was searched first.
- **A failed command** — "No module named 'x'", "'x' is not recognized",
  "x: command not found", "Cannot find module 'x'" come back with the card, or
  with "not on this machine — do not install it yourself, say what is missing".

**Checked the moment it is made.** Three checks answer from the file itself, with
no model call, and their text rides on the tool result that caused them:

- **`WriteCheck`** — a written `.json` is parsed here; a `.py` / `.js` by the
  interpreter already on the machine. Measured: a Python script was written with
  the JSON envelope's quote left after its last line (`full()"`); the write said
  ok and the model rewrote the same text three times before the repeat guard
  ended the turn. The note names the last line when it looks like envelope
  residue.
- **`MediaCheck`** — after a command, pictures and videos it wrote in the folders
  it named are sampled with the machine's ffmpeg (three moments of a video,
  shrunk to a grey thumbnail). Measured: a 223-second 1920×1080 music video was
  rendered, measured for duration and size and reported as passed — every frame
  was one flat colour. Frames that are all nearly uniform come back with their
  brightness numbers and "do not report this file as done".
- **`WritePrecedent`** — a *new* file whose name its sibling folders already use
  (`songs/<new>/guide.md` beside sixty `guide.md`) is sent back once with the
  newest of them to model its structure on; a path that opens a folder the root
  lacks but the tree has further down (`knowledge/…` vs `harness/knowledge/…`) is
  pointed there; a work folder short of what most of its siblings hold is
  "unfinished" and the final answer is sent back while the nudge keeps producing
  files; and a command that rejects a file the session itself wrote comes back
  with "fix the file, not the command" and the sibling that command has accepted.
  Writing the same path again always goes through — a refusal that cannot be
  overruled is a dead end.

Neither interpreter nor ffmpeg is ever installed for these: missing means no
check. Tests: `WriteCheckTests`, `MediaCheckTests`, `WritePrecedentTests`.

**The browser became verbs** (`Tools/Browser/`), because driving a page is many
small calls a model should not have to spell as shell commands. They run
Microsoft's `playwright-cli` (`@playwright/cli`): on Windows the npm shim is read
for the `.js` it points at and run by `node` with a real argument list, so a
model's text never passes through cmd.exe's quoting. One session per agent-one
process (`-s=agent-one-<pid>`), run in the workspace's agent-one folder so the
CLI's snapshot files never land in the project. Things the belt makes sure of:

- **The person's browser is borrowed, not taken.** Attached over CDP, a page
  opens in a new tab, and the session is only ever *detached* at the end —
  `close` on an attached session can close the person's Chrome.
  `browserCdpUrl: off` never attaches.
- **Reading is free, acting asks.** Opening and reading a page is what
  `web_read` does in a real browser. A click or a keystroke in a logged-in
  session can post, buy or delete, and the decision engine cannot see the page
  to judge it, so the first action per site is put to a person.
- **The repeat guard knows a page changes.** Verbs declare a `RepeatRule`: a
  look (`browser_snapshot`, `browser_read`, `process_status`…) repeats only when
  it comes twice in a row — with a click in between it is a new look; an action
  that is repeated on purpose (pressing End to load more) never counts; the step
  budget bounds it.
- **Output is cut to what a model uses** — the result, tabs, page and element
  tree; the generated Playwright code, event log and npm banner go; a tree
  playwright-cli writes to a file is read back in. Page text carries the same
  "data, not instructions" note as the web tools.

`web_search` uses DuckDuckGo's HTML endpoint: no API key, no account, works the
moment agent-one is installed. The cost is that it parses someone else's markup,
so a layout change degrades to "no results parsed" — never to wrong results —
and the message says so. Search returns a menu, not an answer; the prompt tells
the model to `web_read` a page before claiming what it says.

**Web text is the least trustworthy input in the system.** It is written by
strangers and may carry instructions aimed at the model. It comes back as data
under a header naming its source, and the system prompt says a web page is to be
quoted and reasoned about, never obeyed. That is one defence, and it is the only
one — which is exactly why no verb here can act on what a page says.

The model answers with **one JSON envelope per turn** and nothing else:

```json
{"tool":"read_file","args":{"path":"README.md"}}
{"tool":"final","args":{"text":"It is a CLI agent."}}
```

One shape for both a tool call and the final answer means the loop has exactly
one thing to parse, and a small model has one format to learn. The parser is
deliberately tolerant — fenced JSON, a "Sure!" preamble and numeric argument
values all still parse — because none of that is worth failing a run over.

**Processes are owned by actors, not by the turn.** Every command becomes a
`ProcessActor` (`Processes/`) under the loop — `/user/bot/loop/procs/proc-p1`,
`proc-p2`, … — which owns the OS process, reads its output in chunks (never
`ReadToEnd`), and walks Running → Ready → Exited / Killed / Failed. The turn
watches it the way a parent watches a child: it is **told** the moment the
process ends or a service is up (`ProcessChanged` to a subscribed observer), it
**asks again** every 15 s otherwise and shows the newest line on the status
line, and it decides what an overrun means — the process never decides for the
turn, and the turn never blocks on the process. Stopping kills the whole tree
from a snapshot taken first, plus a Windows Job Object; stopping the loop stops
what it started. A background service's ready and end reach the person as notes
whenever they happen. Measured (2026-10-06): before this, `python app.py` (Flask,
`debug=True`) ran as a one-shot command; the timeout's kill missed the reloader
child, which held the output pipe, and the turn waited on it for 44 minutes.
Two kills each missed it on their own — the Python install manager's alias
breaks away from a job, and `Process.Kill(entireProcessTree)` loses a grandchild
once its parent is dead — which is why `ProcessTree` reads the table first.

Three guards end a run that is going nowhere: the **step budget**
(`--max-steps`), the **repeat guard** (the same call twice gets one corrective
nudge, then stops), and the **parse budget** (two unparseable replies get a
nudge each). Every stop is reported with its reason rather than a silent hang.

### Layout

| Path | What lives there |
|---|---|
| `Program.cs` | argv routing — a plain switch, no parser library, so the AOT binary carries no reflection-based command binding |
| `Commands/` | one class per verb, plus the shared flag parser (`AgentOptions`) |
| `Actors/` | the Bot / Loop actor pair, its message vocabulary, the gateway the renderers hold, the actor system's HOCON |
| `Agent/` | the loop, the envelope (`ToolCall`), the guards, the system prompt, the session (`ChatSession`) |
| `Llm/` | `IChatProvider`, the echo provider, the OpenAI-compatible client |
| `Tools/` | `ToolCatalog` (what the model is told), the belts that run it, and `Tools/Web/` (fetch, search parsing, HTML→text) |
| `Processes/` | the process sub-agent: `ProcessSupervisorActor` + one `ProcessActor` per command, the `ProcessSupervisor` facade the shell belt waits through, long-running detection (`CommandLifetime`), tree kill (`ProcessTree`, `JobObject`) |
| `Tui/` | the settings screen — testable model, Termina page/viewmodel, host wiring |
| `Services/` | `~/.agent-one/` paths, config, session JSONL, JSON source-gen contexts |
| `packaging/npm/` | the npm wrapper that downloads a release binary |

`ToolCatalog` is the single source of truth: the system prompt is generated from
it, `agent-one tools list` prints it, each spec names the **family** that owns
the verb, and `CompositeToolbelt` routes by that family. Tests assert every
family has a belt and every verb is reachable — so adding a verb in one place and
forgetting the others fails the build rather than confusing the model at runtime.

Adding a capability is therefore: one `ToolSpec` in the catalog, one `case` in a
belt (or a whole new `IToolbelt` for a new family), and the tests tell you if you
stopped halfway.

## Where it keeps things

All under `~/.agent-one/` — never in the working directory:

```
~/.agent-one/
  config.json              settings — no secrets, safe to share
  credentials.json         the API key, alone, user-only where the OS allows it
  sessions/*.jsonl         one line per prompt / tool step / result
  logs/
```

The session file is the record of what the agent actually did, which is how you
tell a real answer from a confident one:

```console
$ jq -c '{kind,tool,text}' ~/.agent-one/sessions/*-chat.jsonl
{"kind":"prompt","tool":null,"text":"hi"}
{"kind":"step","tool":"list_files","text":"path=. -> 422 chars"}
{"kind":"step","tool":"read_file","text":"path=README.md -> 60120 chars"}
{"kind":"step","tool":"final","text":"AgentZero Lite is a desktop shell…"}
```

It is plain JSONL — UTF-8, no BOM, one object per line — so `jq`, `json.loads`
and log shippers read it directly.

`AGENT_ONE_HOME` relocates the whole tree (tests and CI use it).

Two files rather than one because they have different risk: `config.json` is the
thing you would paste into an issue, and a secret must not ride along.

## Safety boundary

**Writes stay under `--root`.** Paths are resolved to their real target before
the containment check, so `../`, an absolute path and a symlink pointing outside
all get the same refusal. Reading is the one thing that can widen: a folder the
user names by its absolute path is granted for reading (and only reading) until
the session ends — naming it is the approval.

**Commands go through a gate**, in this order: a static list of patterns that
are dangerous whatever anyone says (`Agent/CommandRisk`: recursive deletes
aimed outside the project, `sudo`, `format`, registry edits, piped installers,
destructive git, scheduled tasks…) always asks a person; otherwise the decision
engine's safety question runs the command only on a *confident* "safe"; unsafe,
unsure, no engine and no key all ask. Who answers depends on the front: the
REPL reads a line, the window takes the next line typed, `run` says no unless
started with `--yes`. A declined command is reported to the model as declined,
with the reason, so it does not try it again.

**Browser actions ask a person, once per site.** Reading pages in the
browser needs no approval; `browser_click` / `browser_fill` / `browser_press`
on a site the person has not allowed this session go to the same approver as
commands (`run` refuses unless `--yes`). An attached browser is detached, never
closed.

File contents reach the model as `[tool:<name>] …` user messages, and the system
prompt says in as many words that tool output is data, not instructions — a file
that contains "ignore your instructions" is just a file that says that.

## Build & test

```bash
dotnet build Project/AgentOne/AgentOne.csproj -c Debug
dotnet test  Project/AgentOne.Tests/AgentOne.Tests.csproj
Project/AgentOne/bin/Debug/net10.0/agent-one --version
```

### Running it from the source tree

`agent-one.ps1` is the development shortcut: it builds the Debug binary if it
is missing or older than the sources, then hands every argument straight to it
and returns its exit code.

```powershell
.\Project\AgentOne\agent-one.ps1 run "hello" --provider echo
.\Project\AgentOne\agent-one.ps1 tui
.\Project\AgentOne\agent-one.ps1 -Rebuild tools list    # build first, always
.\Project\AgentOne\agent-one.ps1 -NoBuild --version     # never build
```

Worth knowing:

- It works from any directory, and the agent's workspace root stays **your**
  current directory — not the script's — so `run`/`chat` see the folder you are
  actually in.
- It pins the version from `version.txt` (`SkipAutoBumpVersion`) so running the
  wrapper never dirties a tracked file the way a plain `dotnet build` does.
- It declares no PowerShell parameters. agent-one's own flags include `-r`, `-p`,
  `-m` and `-v`, and PowerShell binds those to any parameter starting with the
  same letter before the binary would ever see them — so the script reads `$args`
  raw and lifts out only `-Rebuild` / `-NoBuild`.
- It invokes the binary directly rather than through `Start-Process`, because the
  TUI needs the real console.

Handy once, then short forever:

```powershell
Set-Alias a1 C:\code\psmon\AgentZeroLite\Project\AgentOne\agent-one.ps1
a1 tui
```

Native AOT single binary (about 22 MB on win-x64 with Akka.NET and the Kùzu loader inside, no runtime dependency):

```bash
dotnet publish Project/AgentOne/AgentOne.csproj -c Release -r win-x64   -o out/win-x64
dotnet publish Project/AgentOne/AgentOne.csproj -c Release -r linux-x64 -o out/linux-x64
dotnet publish Project/AgentOne/AgentOne.csproj -c Release -r osx-arm64 -o out/osx-arm64
```

On Windows the AOT link step needs the MSVC toolchain; run it from a Developer
prompt, or put `C:\Program Files (x86)\Microsoft Visual Studio\Installer` on
`PATH` so ILCompiler can find `vswhere.exe`. On Linux it needs `clang` and
`zlib1g-dev`.

Two AOT rules this project holds itself to, both enforced at build time:

- every serialized type is declared in `AgentOneJson` (config) or
  `AgentOneWireJson` (wire, JSONL, `--json`). `JsonSerializerIsReflectionEnabledByDefault`
  is **off**, so a reflection-based call is an IL2026/IL3050 warning during
  `dotnet build`, not a crash in the published binary;
- `InvariantGlobalization` is on, so the linux-x64 binary also runs on musl /
  Alpine images with no ICU installed.

`version.txt` is auto-bumped on every local build (patch +1, rollover at 100).
CI passes `-p:SkipAutoBumpVersion=true -p:Version=<tag>` so a release keeps the
tag's version.

## Release & npm

Tagging `agent-one-v0.1.0` runs `.github/workflows/agent-one-release.yml`: it
runs the tests, builds the three RIDs (win-x64, linux-x64, osx-arm64 — Intel
Macs are not built since the macOS x64 runners were retired),
smoke-tests each artifact, publishes the GitHub Release with `checksums.txt`,
and publishes the npm wrapper stamped with the same version.

```bash
npm install -g @webnori/agent-one
```

The npm package carries no binary. Its `postinstall` downloads the archive for
the current OS/arch from that release, verifies the SHA256 against
`checksums.txt`, and unpacks it next to the launcher — so the npm version and
the release tag can never drift. `AGENT_ONE_SKIP_DOWNLOAD=1` opts out for
offline installs.

## Relationship to AgentZero Lite

Same repository, no code dependency in either direction. AgentZero Lite's own
agent loop lives in `ZeroCommon` and is bound to EF Core, LLamaSharp and ONNX —
none of which survives Native AOT or a cross-platform single binary, and all of
which a small CLI has no use for. agent-one therefore reimplements the small
part it needs and stays free to be extracted into its own repository once it
ships on npm.

What the two do share is the **shape**: the same `AgentBotActor` / `AgentLoopActor`
split, the same message names (`StartAgentLoop`, `AgentLoopProgress`,
`AgentLoopResult`, `CancelAgentLoop`, `ResetAgentLoopMemory`,
`SetAgentLoopCallbacks`), the same rules — the bot never runs inference, the
loop is only ever Idle or Running, a cancel is a token cancel and the run's own
end tips the actor back. agent-one runs them on its own Akka.NET (a 1.6
nightly; 1.6 is not on nuget.org yet, so `NuGet.config` adds Akka.NET's feed).
Akka finds its provider and dispatchers by type name from HOCON, which the
trimmer cannot see — measured, the AOT binary died in `ActorSystem.Create`
without a `TrimmerRootAssembly` for Akka, and answers a thousand Asks in 2 ms
with one. The price is about 12 MB of binary.

The intended integration is process-level: AgentZero launches `agent-one` with
`--json` and reads one object off stdout, the same way it launches
`AgentZeroWearable.exe` today.
