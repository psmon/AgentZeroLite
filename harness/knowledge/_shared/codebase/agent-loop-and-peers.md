# Agent loop, peer terminals and the bot transcript

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

**Agent vocabulary (M0013)** — the agent loop layer (`Project/ZeroCommon/Llm/Tools/`) uses canonical "agent loop" naming aligned with the Anthropic *Building effective agents* post + Claude Agent SDK: `IAgentLoop` (backend-agnostic contract), `LocalAgentLoop` / `ExternalAgentLoop` (LLamaSharp+GBNF / OpenAI-compat REST), `IAgentToolbelt` (side-effect surface), `AgentLoopRun` (one RunAsync result), `AgentLoopGuards` (repeat / hard-stop / transient-retry defenses). The actor wraps one `IAgentLoop` per session — **`AgentBotActor` is the UI gateway, `AgentLoopActor` is the agent**. Full vocabulary table at `harness/knowledge/_shared/agent-architecture.md`.

**The tool chain's turn budget is a setting, in both hosts** — `LlmRuntimeSettings.AgentLoopMaxTurns`
(default 12, clamped 1–200 by `ResolveAgentLoopMaxTurns`) reaches the loop as
`AgentLoopOptions.MaxIterations`. Each host's `OptionsFactory` (WPF `AgentBotWindow`, Avalonia
`AgentLoopWiring`) used to pass only the per-turn token cap and the temperature, so the budget was a
constant nobody could reach and a long job could only end in "max iterations (12) reached without
'done'". One turn is one model call plus the tool it asks for — a relay through another terminal
(send + wait + read) spends three on its own, which is why the default is 12 rather than a handful.
The stored default deliberately equals `AgentLoopOptions`' own and a test pins the two together, so a
settings file written before the field existed behaves exactly as it did. The screens are
Settings → LLM → *AIMODE Turns* (WPF) and Settings → LLM → *AGENT LOOP (AI MODE)* (Avalonia); both
clamp through the settings object rather than repeating the bounds. The wearable host still runs the
loop at its default — `wearable-settings.json` has no such key.

**Two terminal agents talking through the bot** (measured 2026-11-24, Codex × Hermes in one workspace: the
conversation never started). Five things were wrong and each has a name now; tests in `PeerRelayTests`:

- **Enter after the echo, not after 50 ms** (`Services/TerminalSubmit`, used by both hosts' `WriteAndSubmit` and
  `WriteAndEnter`). A
  pseudo-console hands text over as key events and Codex draws a fast run only when it ends — 278 characters after
  346 ms, 1,239 after 999 ms, 3,079 after 3,202 ms — so the CR that followed the 1,394-character handshake was a line
  break in its composer and the message sat there unsent. The Enter waits for a floor of 1.2 ms a character, for
  something drawn since the write (paste-sized text only) and for 250 ms with nothing drawn. "Drawn" excludes escape
  sequences: Codex sends an empty `ESC[?2026h ESC[?2026l` frame every 100 ms, so raw output length never settles.
- **A peer's reply that arrives mid-run is not lost** (`Llm/Tools/PeerSignalInbox`, owned by `AgentBotActor`). It
  used to become a second `StartAgentLoop`, which a Running loop ignores. Now the loop's `wait` tool returns early
  with `peer_signals`, and what the run never took starts the next cycle when its result comes back (only after a run
  that ended well). `AgentLoopOptions.WaitForPeerSignals` is null for loops with no peer channel (the watch).
- **`--from` is the sender** (`Actors/PeerEnvelope`, both hosts). `DONE(Codex, …) --from Hermes` is Hermes speaking
  *to* Codex; reading the first word as the sender made the bot relay Hermes' words back to Hermes. The name inside
  the envelope counts only without `--from`.
- **The handshake names this GUI's exe by absolute path** (`Actors/PeerHandshake`, one text for both hosts). A bare
  `AgentZeroLite.exe` is resolved by whoever runs it, and Codex runs commands in its shared app-server daemon, whose
  PATH is not the tab's — with a Debug build beside the installed one the reply would reach the other window. The
  exe decides the pipe, so the path decides the window.
- **`read_terminal` is the screen** (both hosts' tool hosts, `Services/TerminalScreenText`): the raw tail of a TUI is the same reply redrawn
  three times with its spaces gone. And `Agents/PeerCliFault` adds a note when that screen shows the agent cannot run
  commands at all (Codex: `helper_sandbox_lock_failed` — its daemon cannot re-ACL `~/.codex/.sandbox-bin`; a fault
  of that installation), so the bot reads that peer from the screen instead of waiting for a callback.

`AgentLoopGuards` clears its wait / read_terminal repeat counts after a successful send (a relay's 4th `wait(20)`
was blocked as a repeat), the prompt has a PEER-TO-PEER section (`AgentToolGrammar`), and `-cli terminal-rename
<g> <t> <name>` (Avalonia) renames a tab — the title is the peer name and the `--from` identity. Not done: `wait`
does not end when a screen-only peer finishes its turn, so that side is polled.

**The bot transcript is components, not text** (`Agents/BotCards`, after A2UI — https://a2ui.org: the agent's
output is data from a small fixed catalog, the host draws each node natively). The pane used to print a tool's
arguments and result as the JSON they travelled in, 10–12 px, a line as wide as the window. The catalog is four
nodes — `BotText` (body / heading / caption / code / quote), `BotField`, `BotList`, `BotDivider` — built by
`BotMarkdown.Parse` (a model's answer), `BotJson.ToNodes` (any tool's arguments or result: scalars → fields, arrays
→ lists of one-line summaries, long strings → paragraphs; MCP tools need no template of their own) and
`BotScreen.Summary` (a terminal read, folded). Avalonia's `ChatItem` builds its `Nodes` / `DetailNodes` in the
constructor and `AgentBotView.axaml` has one `DataTemplate` per node type; `Text` / `Detail` stay as the source
strings (tests assert on them). A result opens by default when it failed or is ≤ 6 rows. Two things under it:
`TerminalReadResult.Normalize` — both loops wrapped the host's own `{ok,…,text}` envelope as the `text` of another,
so the model and the pane got JSON inside a JSON string with every line break a literal `\n`; and the view model
must hand `BotJson` whole JSON (a 160-character prefix does not parse). WPF's bot window is not converted.

Actor names sometimes contain user input (workspace names, terminal IDs). Route them through `ActorNameSanitizer` before constructing paths — Akka rejects characters like `/`, `:`, spaces.
