# Project/Plugins/ — Third-party plugin SDK

External WebDev plugins shipped alongside the AgentZero Lite repo but
**not compiled into the app**. The `AgentZeroWpf.csproj` only includes
its own folder tree; nothing in `Project/Plugins/` is touched by the
build, so a broken or experimental plugin can never block a release.

A plugin is a static web app (HTML + JS + CSS, no build step required)
that runs inside the WebDev WebView2 panel and reaches the host through
a JS bridge — **`window.zero.*`** — getting access to the LLM, voice
(STT/TTS/VAD), token telemetry, and other native services AgentZero Lite
exposes.

---

## Quick start — your first plugin (3 files)

```
Project/Plugins/hello/
├── manifest.json
├── index.html
└── hello.js
```

**`manifest.json`**
```json
{
  "id": "hello",
  "name": "Hello",
  "entry": "index.html",
  "version": "0.1.0",
  "icon": "👋",
  "description": "Smallest possible AgentZero plugin"
}
```

**`index.html`**
```html
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <title>Hello</title>
  <!-- The host mounts every plugin under https://plugin.local/<id>/ and
       publishes the shared bridge at https://zero.local/common/. -->
  <script src="https://zero.local/common/zero-bridge.js"></script>
</head>
<body>
  <h1 id="title">…</h1>
  <button id="speak">Speak it</button>
  <script src="hello.js"></script>
</body>
</html>
```

**`hello.js`**
```js
(async () => {
  if (!window.zero) {
    document.body.textContent = "Open this from inside AgentZero Lite (WebDev menu).";
    return;
  }
  const { version } = await window.zero.version();
  document.getElementById('title').textContent = `Hello from AgentZero ${version}`;
  document.getElementById('speak').onclick = () => window.zero.voice.speak('Hello.');
})();
```

Install the folder via **WebDev → + Install Plugin → From Git URL…** (or
ZIP it). The viewer will mount it at `https://plugin.local/hello/index.html`
and call into the host every time you click the button.

---

## The `window.zero` API surface

Everything below is exposed by `Project/AgentZeroWpf/Wasm/common/zero-bridge.js`
(JS wrapper) and dispatched by `Project/AgentZeroWpf/Services/Browser/WebDevBridge.cs`
(.NET host). All methods return `Promise`s. All events are subscribed via
`zero.on(channel, handler)` and return an `unsubscribe()` function.

> **No HTTP / no network**. The bridge is a `chrome.webview.postMessage`
> JSON-RPC channel — `{ id, op, args }` ↔ `{ id, ok, result, error }` —
> entirely in-process. Your plugin cannot be MITMed, and equally cannot
> reach external services through the bridge (use `fetch` for that).

### 1) Core

| Call | Returns | Notes |
|---|---|---|
| `zero.version()` | `{ version }` | App SemVer (matches `Project/version.txt`). |
| `zero.invoke(op, args)` | `Promise<any>` | Low-level RPC; the namespaced helpers below are sugar over this. |
| `zero.on(channel, handler)` | `() => void` | Subscribe to a host-pushed event. Returns an unsubscribe fn. |

### 2) LLM (chat)

The host owns the active LLM provider — local Gemma 4 / Nemotron Nano,
or any of the OpenAI-compatible backends configured in Settings. Plugins
just talk to whichever is active.

| Call | Returns / events | Notes |
|---|---|---|
| `zero.chat.status()` | `{ available, backend, model, detail }` | Shows the active backend and a one-line `detail` (warm-up state, error). Call this on plugin load to gate UI. |
| `zero.chat.send(text)` | `{ ok, reply, turn, error }` | Synchronous full-reply turn. Maintains conversation state inside the host. |
| `zero.chat.stream(text, onToken)` | `Promise<void>` (resolves on `chat.done`) | Streams tokens via `onToken(string)` callbacks. Internally subscribes to the `chat.token` / `chat.done` events; resolves/rejects when the stream closes. |
| `zero.chat.reset()` | `{ reset: true }` | Drops the conversation history. New `send`/`stream` start a fresh turn. |

```js
// Streaming example — a typing-effect chat reply
await zero.chat.stream('Summarise the README in 3 bullets.', (tok) => {
  out.textContent += tok;
});
```

> See the built-in **`chat-test`** sandbox under `AgentZeroWpf/Wasm/chat-test/`
> for a complete one-screen reference UI.

### 3) Voice — TTS, mic capture, summarization

#### 3a) TTS (text → speech)

| Call | Returns | Notes |
|---|---|---|
| `zero.voice.providers()` | `{ stt, tts, llmBackend }` | Active provider names. Use to label your UI. |
| `zero.voice.speak(text)` | `{ ok, provider, bytes, format, error }` | Plays through whichever TTS the user configured (Win11 SAPI neural by default — free, OS-level). |
| `zero.voice.stop()` | `{ stopped: true }` | Cancels the currently-playing utterance. |

#### 3b) VAD-gated mic capture (`note.*`) — auto-transcribed utterances

This is the same engine the voice-note plugin uses. The host runs Voice
Activity Detection on the mic; each utterance is auto-transcribed by the
active STT provider (Whisper.net by default). Your plugin **never sees raw
audio** — only finished transcript strings + meter telemetry.

| Call | Returns | Notes |
|---|---|---|
| `zero.note.start(sensitivity?)` | `{ ok, capturing, sensitivity, threshold }` | `sensitivity` is 0..100 (omit to use Settings/Voice's stored value). |
| `zero.note.stop()` | `{ ok }` | Releases the mic. |
| `zero.note.pause()` / `zero.note.resume()` | `{ paused }` | Quick mute without releasing the mic. |
| `zero.note.setSensitivity(value)` | `{ sensitivity, threshold }` | Adjust at runtime; matched VAD threshold returned. |
| `zero.note.status()` | `{ capturing }` | Cheap probe. |

**Events** (all via `zero.note.on*(handler)`):

| Event | Payload | When |
|---|---|---|
| `onTranscript` | `{ text }` | A full utterance has been transcribed. |
| `onUtteranceStart` | `{}` | VAD believes the user just started speaking. |
| `onUtteranceEnd` | `{}` | Trailing-silence boundary hit; STT is about to fire. |
| `onSpeaking` | `{ speaking: bool }` | Frame-level VAD decision (~50 Hz). For instant level meter colouring. |
| `onAmplitude` | `{ rms, threshold }` | RMS amplitude (~10 Hz). `threshold` rides every tick so a meter can draw the "must be this loud" line. |
| `onError` | `{ message }` | Mic / STT failure surface. |

```js
zero.note.onTranscript(({ text }) => log.append(text));
zero.note.onAmplitude(({ rms, threshold }) => {
  meter.style.width = (rms * 100) + '%';
  meter.classList.toggle('above', rms > threshold);
});
await zero.note.start(75);   // 75% sensitivity
```

#### 3c) Summarization

| Call | Returns | Notes |
|---|---|---|
| `zero.summarize(text, maxChars?)` | `{ ok, summary, inputChars, chunks, error }` | LLM summarization with **automatic length-chunked recursion** — long inputs are halved on a sentence boundary, summarised in parallel, then merged. `maxChars` defaults to 6000. |

This is a thin wrapper over `zero.chat.*` aimed at one-shot text → text;
useful when you don't want to manage conversation state. The voice-note
plugin uses it as the "Summarise" button.

> The built-in **`voice-test`** sandbox under `AgentZeroWpf/Wasm/voice-test/`
> wires up TTS / STT / chat in a single screen for end-to-end testing.

### 4) Token telemetry (`tokens.*`) — read-only

The host runs an internal collector that polls Claude Code
(`~/.claude*/projects/**/*.jsonl`) and Codex CLI
(`~/.codex/sessions/**/rollout-*.jsonl`) on a 10-minute cadence and persists
per-turn rows in AgentZero's SQLite DB. Multiple Claude profiles
(`CLAUDE_CONFIG_DIR` siblings) are auto-discovered; account is pinned per
file at first ingest.

Plugins query the cumulative dataset (read-only, no write surface beyond
aliases). Subscribe to `tokens.tick` for live refresh after each cycle.

| Call | Returns | Notes |
|---|---|---|
| `zero.tokens.summary(sinceHours?)` | `{ range, totals, byVendor, collector }` | Cards-shaped one-shot. |
| `zero.tokens.byVendor(sinceHours?)` | `[{ vendor, input, output, cacheCreate, cacheRead, reasoning, total, records }]` | |
| `zero.tokens.byAccount(sinceHours?)` | `[{ vendor, accountKey, … same fields … }]` | `accountKey` = Claude profile dir name (`claude`, `claude-qa`) or Codex `plan_type:cli_version`. |
| `zero.tokens.byProject(sinceHours?, limit?)` | `[{ project, pathSample, vendors, …, total, sessions, lastSeen }]` | `project` = leaf folder name of `cwd`. |
| `zero.tokens.timeseries(rangeHours, bucketMinutes)` | `[{ bucketUtc, vendor, input, output, total }]` | For charts. |
| `zero.tokens.sessions(sinceHours?, limit?)` | `[{ vendor, sessionId, cwd, model, lastSeen, …, records }]` | Most-recent sessions. |
| `zero.tokens.recent(limit?)` | Per-row recent rows (default 50). | For "live tail" UIs. |
| `zero.tokens.profiles()` | `[{ vendor, accountKey, fileCount, lineCount, lastUpdatedUtc }]` | Per-checkpoint summary. |
| `zero.tokens.aliases()` | `[{ id, vendor, accountKey, alias, updatedAt }]` | User-assigned friendly names. |
| `zero.tokens.setAlias(vendor, accountKey, alias)` | `AliasRow` | UPSERT. Empty `alias` is **not** a delete — call `removeAlias`. |
| `zero.tokens.removeAlias(vendor, accountKey)` | `{ removed: bool }` | |
| `zero.tokens.refresh()` | `TickSummary` | Force a one-off out-of-band collector tick. |
| `zero.tokens.reset()` | `{ rowsDeleted, checkpointsDeleted }` | Wipes records + checkpoints (UI confirmation strongly recommended). |
| `zero.tokens.status()` | `CollectorState` | Cheap probe. |

**Event**: `zero.tokens.onTick((s) => …)` fires after every collector cycle.
Payload: `{ filesScanned, rowsInserted, claudeRows, codexRows, finishedAt, error }`.

```js
const refresh = async () => {
  const s = await zero.tokens.summary(24);
  cardTotal.textContent = s.totals.total.toLocaleString();
};
zero.tokens.onTick(refresh);
refresh();
```

> The **`token-monitor`** plugin (shipped) is a complete reference for
> this surface — cards, vanilla-canvas chart, alias inline rename, and
> the `tokens.tick` auto-refresh wiring.

### 5) Workspaces & sessions (`sessions.*`) — Avalonia host

What the sidebar's ACTIVE SESSIONS shows: every workspace, its running terminals, which agent
each one runs and the state detected for it. There is no `zero.sessions` helper in
`zero-bridge.js` yet — call the ops through `zero.invoke`.

| Call | Returns | Notes |
|---|---|---|
| `zero.invoke('sessions.list')` | `{ supported, updatedAt, workspaces: [{ group, name, path, active, sessions: [{ group, tab, title, agent, state, focused, needsAttention, subagents?, worktree? }] }] }` | `worktree` (`{ name, tag, path }`, omitted at home): the worktree the tab's agent works in when that is not the workspace's own tree; `tag` is the name in at most three characters — the first letters of its first three hyphenated words, else its first three letters, Claude's `worktree-` prefix dropped (`worktree-analysis-doc` → `AD`).  `agent`: `claude` · `codex` · `agentone` · `netclaw` · `hermes` · `shell` (what runs below the tab's shell, else its CLI definition, else its title). `state`: `working` · `blocked` · `done` (not seen yet) · `done-seen` · `idle` · `running` (nothing detected). Refreshed every ~1.5 s — poll. `supported: false` on a host that does not publish (the WPF host, for now). `subagents` (Claude, Codex and Hermes tabs, omitted otherwise): `[{ id, parentId?, type, description, depth, background, state, tool?, tools, startedAt, endedAt? }]` — the sub-agents the tab's session is running or finished in the last 2 min: Claude's Agent / Task tool, read from its own transcripts (`~/.claude/projects/<slug>/<session>/subagents/`), Codex's multi-agent `spawn_agent` (`SubAgentActivity` started/completed in the thread's rollout, one rollout per sub-agent; the task text is encrypted, so `description` is the task name and nickname, e.g. `busan_weather — James`), and Hermes' `delegate_task` (type `delegate`), read from its `state.db` (sessions whose `parent_session_id` is the tab's conversation). `state`: `working` · `done` · `stopped` (no end recorded, quiet 10 min); `parentId` names the sub-agent that started a nested one; `tool` is the last call with a short hint (`Read · Program.cs`); times are Unix ms. **Garden harness (Claude only)** — when the tab's session folder (or a parent, up to the repository root) has `harness/harness.config.json` with `"$schema": "kakashi-harness"`: a sub-agent launched as one of its experts carries `expert: { name, persona?, type?, description? }` (its launch prompt names exactly one `harness/agents/<name>.md`, or says "acting as the <name>", or its description leads with the name — "lyricist review of Comma"; a survey naming several agent files is not an expert), and the session carries `harness: { name, version?, experts, onDuty: [{ name, persona?, type?, via, state, startedAt, endedAt? }] }` — `onDuty` is the experts the main conversation works as itself for the current turn (`via`: `read` = it read the expert's definition — Read, Grep, or a shell command naming that one file, `log` = it wrote the expert's log under `harness/logs/<name>/`, `command` = `/harness-creator` was typed, `skill` = the harness-creator skill was called; an edit of an agent file — Edit/Write or a shell write — is tending the garden and takes that expert off). Any other harness, and any other agent, carries neither. |
| `zero.invoke('sessions.focus', { group, tab })` | `{ ok }` | Jumps to that terminal (switches workspace, shows the Terminals page) — what clicking its ACTIVE SESSIONS row does. |

> The **`agent-stage`** plugin (shipped) is the reference: a canvas stage with a zone per
> workspace and an animated avatar per terminal, a Claude avatar's sub-agents as a crew around it,
> `sessions.focus` on click.

### 6) Monitor (`monitor.*`) — Avalonia host first

Long jobs' progress and the machine's load — what Agent Stage's Monitor page draws. Sampled **on
request only**: the host opens its counters on the first `monitor.system` and closes them when the
asking plugin is closed (its bridge is disposed) or after 60 s with no request. Ask on a steady
cadence for as long as the plugin is open; do not stop and start with your own pages.

| Call | Returns | Notes |
|---|---|---|
| `zero.invoke('monitor.system')` | `{ supported, at, cpu, gpu, memUsedGb, memTotalGb, drives: [{ name, label, model, freeGb, totalGb, active, bytesPerSec }], note? }` | Windows. `cpu` = `Processor Information(_Total)\% Processor Utility` (Task Manager's figure); `gpu` = `GPU Engine` utilisation summed over every process per engine type, the busiest type; `null` when unread. `drives`: physical internal only — fixed drives whose disk is not on USB / SD / MMC / a file-backed virtual disk (network drives are not fixed). `active` = 100 − `% Idle Time`. A faster caller than once a second gets the cached sample. `supported: false` elsewhere. |
| `zero.invoke('monitor.jobs')` | `{ supported, dir, folders, jobs: [{ id, workspace, folder, tree?, title, state, phase?, done?, total?, unit?, detail?, startedAt?, ageMs, elapsedMs }] }` | The progress files under every published workspace, its `.claude/worktrees/*` and the worktree a tab's agent works in. Running first, then the most recently written; an ended job (`done` / `failed`) is listed for 30 min after its last write. `tree` names the worktree when the file is not in the workspace's own folder. |

**The progress-file convention** (music-harness' progress-pane mod, `harness/knowledge/tools/long-job-progress.md`
there): a job writes `<its folder>/.local/progress/{id}.json` — to `{id}.json.tmp` first, then a rename,
so a reader never sees half a file:

```json
{ "title": "Backup F", "state": "running", "phase": "copy: songs",
  "done": 4.9, "total": 18, "unit": "GB", "detail": "3.2 MB/s", "startedAt": "2026-12-09T10:00:00+09:00" }
```

`done` + `total` → a bar and a percentage (and step dots when `total` ≤ 60 is a whole number); no
`total` → "waiting to finish" with the elapsed time. A running job whose file has not changed for
10 min is shown as possibly stuck.

---

## Shipped plugins (catalogue)

| Plugin | Status | What it demonstrates |
|---|---|---|
| `voice-note/` | shipped (M0008) | `note.*` VAD-gated capture + `summarize` chunked recursion. 3-tier IndexedDB storage (raw timeline / summary / meta). Per-utterance auto-transcript stream. |
| `token-monitor/` | shipped (M0009) | `tokens.*` read-only dashboard. Cards, vanilla-canvas time-series chart, by-vendor/account/project tables, alias inline rename, Reset & Re-scan, `tokens.tick` auto-refresh. |
| `agent-stage/` | shipped | `sessions.list` / `sessions.focus`. A zone per workspace (hue from its path, the active one framed in teal) and an avatar per terminal (Claude ✳, Codex ◆, AgentOne ❖, Netclaw ✦, Hermes — its own desktop icon, `img/hermes.png`, MIT, see `img/NOTICE.md` —, shell ›_) whose motion follows the detected state — thinking ring, orbiting sparks, rising code glyphs and typing bars while working; a red pulse when it needs you; a burst when it finishes. The label is the tab's title, led by the agent's name when the title does not say it (`Hermes · PW5`). An agent that moved to a worktree carries its three-character tag on the avatar's lower-right corner (`AD`, tinted per tree; the full name is in the tooltip). A Claude, Codex or Hermes session's sub-agents form a crew above its avatar: each flies out from its parent along a tether (dots flow while it works), nested ones fan out beyond the sub-agent that started them, a finished one sends a comet back and fades; ⑂ n counts the working crew, hover shows type · task · last tool · elapsed. A Claude working in a garden harness (harness-kakashi) wears the garden's mark ❀ (its name is beside the workspace's too); an expert sub-agent is a gold-rimmed hexagon on a vine-green tether, labelled with its persona (작사가, Security Guard); an expert the conversation takes on itself is a hexagonal emblem strapped to the avatar's side for that turn, sent back as a comet when the turn ends; the header counts "experts on duty". At most 5 experts are drawn per avatar — past that the finished ones leave first, oldest first, and a "+N" chip (names in the tooltip) stands for the rest. Click → that terminal. **Pages** (`pages.js`: one per `<section class="as-page">`, so another monitor is one more section and script): ① Stage, ② **Monitor** (`monitor.js`, `monitor.*`) — a card per long job (gradient bar with a shimmer while it runs, step dots, phase, detail, elapsed and time left, a sweep for "waiting to finish", amber when silent 10 min) and a dock of CPU / GPU / memory gauges with a 3-minute trace and the physical internal drives (free space, % busy, throughput), coloured by the operator's thresholds (CPU 60 / 80, GPU 80 / 95, memory 75 / 90, drive used 80 / 90). Header tabs, keys 1–9 and `[` `]`; **auto** turns the page every N s (3–600, remembered), the line under the header being the clock, held while the pointer is over the page. The stage draws only while its page is shown. `?demo` (or opened outside the app) runs on simulated sessions and jobs; `?page=monitor` opens on page 2. Avalonia host only. |
| `agent-band/` | shipped (M0025) | `music.*` live AST AudioSet classifier + log-banded spectrum. Vanilla Canvas 2D stage with performer sprite registry (4-frame idle/play animation), label→sprite regex mapping (19 performers: strings/woodwinds/brass/keys/percussion/vocals), 3 selectable backgrounds. ~330 LOC plugin code, ~250 LOC host bridge. |

## Built-in reference samples (in-app, not in `Project/Plugins/`)

These ship inside the exe under `Project/AgentZeroWpf/Wasm/` and serve as
canonical minimal references for the bridge. Open the WebDev sample list
in a running app to view their source through DevTools (right-click → Inspect).

| Sample | Demonstrates |
|---|---|
| `chat-test/` | `chat.status / send / stream / reset` end-to-end. Backend label, model name, turn counter, streaming reply rendering. |
| `voice-test/` | `voice.providers`, `voice.speak`, plus a single-screen STT → LLM → TTS loop. Free Win11 OS-level voice path. |

---

## `manifest.json` contract

Strict validator: `Project/AgentZeroWpf/Services/Browser/PluginManifest.cs`.

```json
{
  "id": "voice-note",
  "name": "Voice Note",
  "entry": "index.html",
  "version": "0.1.0",
  "description": "STT-driven voice journal with summary",
  "icon": "🎙"
}
```

| Field | Required | Rule |
|---|---|---|
| `id` | yes | Lower-case kebab-case, 1–63 chars, leading letter or digit. Becomes the URL segment and install dir name. |
| `name` | yes | Display name in the WebDev sample list. |
| `entry` | yes | Relative `.html` path inside the plugin folder. No `..`, no `\`, no leading `/`. |
| `version` | no | Free-form (SemVer recommended). Surfaced in the install dialog and sample list. |
| `description` | no | One-liner shown in the install dialog metadata panel. |
| `icon` | no | Single emoji (rendered next to the name). |

A folder name disagreeing with `manifest.id` logs a warning but the folder
name wins for the install path.

---

## Installing — three channels

End users install plugins from the running app via **WebDev → + Install
Plugin** (globe icon → bottom-left). The dialog has three sections:

### 1. Official catalogue (auto-discovered)

A combo at the top that runtime-discovers every subfolder of
`psmon/AgentZeroLite/Project/Plugins/` via the GitHub Trees API and
fetches each `manifest.json` for the metadata panel. **Nothing is
hardcoded** — pushing a new plugin to that folder makes it appear in the
combo on next dialog open. (`Project/AgentZeroWpf/Services/Browser/OfficialPluginCatalog.cs`)

### 2. Custom — local ZIP

1. Zip the plugin folder so `manifest.json` sits at the root (or inside
   one top-level subdirectory — the installer auto-unwraps).
2. WebDev → + Install Plugin → **From .zip…** → pick the file.
3. Extracted to `%LOCALAPPDATA%\AgentZeroLite\Wasm\plugins\<id>\`.

### 3. Custom — Git URL

Point the installer at a folder inside any public Git repo:

```
https://github.com/<owner>/<repo>/tree/<branch>/<path-to-plugin-folder>
```

Flow:
1. Parses `{owner, repo, branch, path}`.
2. Fetches `manifest.json` via the raw URL first (rejects early if
   missing/invalid).
3. `PluginManifest` validates (same contract as ZIP).
4. Walks the GitHub Trees API to enumerate every file in the folder.
5. Downloads each (limits: 200 files, 25 MB / file).
6. Mounts to `%LOCALAPPDATA%\AgentZeroLite\Wasm\plugins\<id>\`.

**No local `git` CLI required** — the installer talks plain HTTPS.

### Self-install loop (this repo)

After a plugin folder lands in this repo's `main`, you can install it
back into a running AgentZero Lite — it's a real, self-contained
zero-install deployable.

```bash
# Local ZIP path
cd Project/Plugins/voice-note
zip -r ../voice-note.zip .

# Git URL path — paste this in WebDev → + Install Plugin → From Git URL…
https://github.com/psmon/AgentZeroLite/tree/main/Project/Plugins/voice-note
```

### Development loop — sync and reload, no restart (Avalonia host)

While you edit a plugin in this repository, the running app can take the change without being
restarted — so the terminals and agent sessions a plugin such as `agent-stage` needs on screen
stay up between tries:

```bash
AgentZeroLite.exe -cli plugin sync Project/Plugins/agent-stage    # installed copy := this folder, then reload the open page
AgentZeroLite.exe -cli plugin reload agent-stage                  # reload only (docked or detached, where it is)
AgentZeroLite.exe -cli plugin capture agent-stage out.png         # look at the result
```

`sync` reads the folder's `manifest.json` for the id, updates the installed copy **in place**
(changed files written, files the folder no longer has removed, dot-files skipped), and reloads the
page when anything changed (`--force` reloads anyway). It answers
`{ id, versionBefore, version, written, removed, unchanged, reloaded }`, so a version bump in the
manifest shows as `versionBefore` → `version`. Plugin files are served `no-store`, which is why a
plain reload is enough. A change to the *host* (a new bridge op, a new field in `sessions.list`)
still needs a rebuild and a restart.

---

## Hosting model — what runs where

```
WebDev panel (WebView2)
  ├─ https://zero.local/<sample>/      ← built-in samples shipped in the exe
  │                                      under Project/AgentZeroWpf/Wasm/<name>/
  └─ https://plugin.local/<id>/         ← user-installed plugins
                                         under %LOCALAPPDATA%/AgentZeroLite/Wasm/plugins/<id>/
                          ↑
              SetVirtualHostNameToFolderMapping
                          ↑
              chrome.webview.postMessage  ← the only channel
                          ↓
   WebDevBridge.cs (JSON RPC dispatcher) → IZeroBrowser → host services
```

- **Two virtual hosts**: `zero.local` for the shared bridge + built-in
  samples (read-only, in the exe), `plugin.local` for installed plugins
  (read/write under LocalAppData).
- **No file:// access** — every load is via the virtual hosts.
- **No raw network through the bridge** — your plugin can still `fetch()`
  the open internet through WebView2 like any web page; the bridge itself
  doesn't proxy traffic.

---

## Limitations & FAQ

**Can a plugin talk to actors / terminals?** Not directly. The bridge is
deliberately scoped to the surfaces above (LLM, voice, tokens). If you
need a new capability, the path is to add a method to `IZeroBrowser` /
`WebDevHost`, expose it in `WebDevBridge.DispatchAsync`, and add the JS
wrapper in `zero-bridge.js` — then the contract is available to every
plugin.

**Can two plugins share data?** Each plugin has its own IndexedDB origin
(`https://plugin.local/<id>/` is a distinct origin per id). Cross-plugin
state belongs in the host; ask before designing for it.

**Hot reload while developing?** Yes — DevTools refresh (F5) reloads the
plugin without restarting the host. The bridge re-attaches automatically.

**ZIP / Git URL is rejected — why?** Common causes: `id` regex (lower-case
kebab-case only), `entry` not pointing at an `.html`, manifest at the
wrong nesting level, > 200 files in the folder, > 25 MB per file.
Detailed error in the dialog.

**Do plugin updates auto-trigger?** No. Re-install via the same dialog —
the installer overwrites the existing mount atomically (staging dir →
`Directory.Move`).

**Can plugins ship native code?** No. WebView2 sandbox only — HTML / JS /
CSS / WASM modules / static assets. The host is the native shell.

---

## Where to look in the source

| Concern | File |
|---|---|
| JS bridge wrapper | `Project/AgentZeroWpf/Wasm/common/zero-bridge.js` |
| RPC dispatcher (.NET) | `Project/AgentZeroWpf/Services/Browser/WebDevBridge.cs` |
| Host implementation | `Project/AgentZeroWpf/Services/Browser/WebDevHost.cs` |
| Public host contract (WPF-free) | `Project/ZeroCommon/Browser/IZeroBrowser.cs` |
| Manifest validator | `Project/AgentZeroWpf/Services/Browser/PluginManifest.cs` |
| Installer (ZIP + Git URL) | `Project/AgentZeroWpf/Services/Browser/WebDevPluginInstaller.cs` |
| Official catalogue (GitHub Trees) | `Project/AgentZeroWpf/Services/Browser/OfficialPluginCatalog.cs` |
| Sample / plugin discovery | `Project/AgentZeroWpf/Services/Browser/WebDevSampleCatalog.cs` |

(Add new plugin rows to the **Catalogue** above as they land here.)
