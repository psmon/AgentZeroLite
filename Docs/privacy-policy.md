# AgentZero Lite — Privacy Policy

_Last updated: 2026-12-20._

Published page: <https://psmon.github.io/AgentZeroLite/Home/privacy-policy.html>
(this Markdown file is its source — keep the two in step).

AgentZero Lite ("the app") is a desktop shell for command-line AI tools. It is open
source: <https://github.com/psmon/AgentZeroLite>.

## What the app collects

**Nothing is collected by the developer.** The app has no accounts, no analytics, no
telemetry and no crash reporting service. The developer does not receive any data from
the app.

## What the app stores on your computer

Workspaces, terminal layouts, settings, conversation history of the built-in assistant,
downloaded models and logs are stored only on your computer. API keys you enter are
encrypted at rest with Windows DPAPI (tied to your Windows account).

- **Microsoft Store edition:** in the app's own package storage, which Windows removes
  when you uninstall the app.
- **Edition installed from GitHub:** under `%LOCALAPPDATA%\AgentZeroLite\`. Uninstalling
  does not delete this folder; you can delete it yourself.

**Files of other programs the app reads, on your computer only:** to offer resuming a
conversation and to show whether an agent is working, the app reads the session and status
files Claude Code, Codex and Hermes Agent keep in your user folder (`.claude` and Claude's profile
folders such as `.claude-<name>`, `.codex`, and Hermes' folder — `%LOCALAPPDATA%\hermes` or
`~/.hermes` — whose conversation database is opened read-only) and the list of
running processes (to find which terminal an agent runs in); to show git worktrees, it reads
a workspace's `.git` folder. To estimate what the agents have cost (Settings → Budget), it
reads the token counts Claude Code and Codex record in those session files. To show a
workspace's history and changes (the code view's GIT LOG and DIFF tabs), it runs the git
installed on your computer in that folder, which reads the folder's files. To show what an agent's turn
changed and let you put files back (Turn history), it uses the same git to keep copies of the workspace folder's
files — as they were when each turn started and ended — in the app's own data folder (`checkpoints`); files your
`.gitignore` leaves out and files over 10 MB are not copied, the folder's own repository is not changed, and the
copies of older turns are dropped (the newest 50 turns per terminal are kept). When you press *Import from agent-one*
(Settings → Decision AI), it reads the Jev key that agent-one keeps in `~/.agent-one/credentials.json` (only that key; the file is never written) and stores it encrypted like your other keys. Nothing from them
leaves your computer — except, when you turn on the Discord remote, the answer an agent wrote
at the end of a turn you sent from Discord, which goes to your Discord channel (below).

## When the app connects to the internet

Only for features you use, and only to the service involved:

| Feature | Connects to | What is sent |
|---|---|---|
| External LLM (Settings → LLM) | The endpoint **you** configure (e.g. an OpenAI-compatible API, or a server on your own network) | Your prompts, and the context the assistant includes with them |
| Model downloads (local LLM, voice, music) | huggingface.co, github.com | A standard download request |
| Web tools of the assistant | html.duckduckgo.com, the pages it opens, wttr.in (weather) | The search query or page address |
| Agent CLI install (Settings → CLI Definitions) | The npm registry (`npm install -g`), or releases.netclaw.dev / hermes-agent.nousresearch.com for the netclaw / Hermes installers | A standard package or download request |
| Install WebView2 runtime (Windows, shown only when the runtime is missing) | go.microsoft.com and Microsoft's download servers | A standard download request for Microsoft's installer, which then runs as Microsoft's own setup |
| Voice with the OpenAI provider (Settings → Voice) | api.openai.com, with **your** API key | The text to speak, or the recorded speech to transcribe |
| MCP servers (Settings → MCP) | The servers **you** add | The tool calls the assistant makes and their arguments |
| Plugins page — official list and install | api.github.com, raw.githubusercontent.com, github.com (or the address you paste) | A standard download request |
| Plugins that play or describe YouTube videos | youtube.com | The video address (to embed the player and read its title) |
| Discord remote (🛰 Discord page — off until you turn it on and enter your own bot token) | Discord (discord.com, its gateway and API), as **your** bot | The terminal list (workspace and tab names), the screen text of terminals you open in a thread, the answers agents write in those terminals, alerts ("waiting for you", "finished"). It receives the messages the owner you set writes in those threads and types them into the terminal. Your bot token is encrypted at rest; Discord's own privacy policy applies to what is in your server |
| Decision AI with Jev (Settings → Decision AI — off until you choose Jev and give your own TypeSafe key) | api.typesafe.ai, with **your** API key | The situation, the question and the short list of options to judge. The on-device engine (Mica) sends nothing — its model is a standard download from huggingface.co |
| Code view — a Markdown file shown rendered | The web addresses of pictures written in that file (for example a badge in a README) | A standard image request; the file's text itself stays on your computer |

Programs you run inside the app's terminal tabs (for example Claude Code, Codex,
agent-one, netclaw or Hermes) are separate software with their own privacy policies; the app
does not see or forward their traffic — except what the Discord remote, when you turn it on, sends
to your channel: the screens and answers of the terminals you open there.

## On your own network — AgentZero Cluster

The Cluster page (🔗) connects AgentZeros **on your own internal network** (addresses such as 10.x, 172.16–31.x,
192.168.x, link-local, or this computer) — never to the internet, and nothing reaches the developer. It is **off until
you choose Server or Client and start it**.

- **Server**: listens on your network (TCP 25520 for the connection, UDP 25521 to answer "is there a server here?").
  It receives, from each client that joined with your cluster key, that computer's name, workspace and tab names, the
  state of its terminals, and the screen text of a terminal you open; it sends the text and keys you type, and requests
  to open, start, rename or close a terminal there (and, for an agent's terminal, to list the conversations it can
  reopen and read the answer it last wrote).
- **Client**: joins a server you pick or type, and sends it the information above; while joined its window shows who is
  driving it and the last thing done, with a button to leave. A paused client listens on UDP 25522 for the server's wake
  call.
- **The cluster key** you set is encrypted at rest with Windows DPAPI; admission, the server's reply and every command
  are signed with it. The server keeps a list of clients it has admitted (name, address, last seen) in
  `cluster-known-nodes.json`, on your computer only. Windows may ask you to allow the app through the firewall when a
  server starts.
- **With the Discord remote on, a server puts its clients in your Discord lobby too.** Their names, workspace and tab
  names and states, the screen text of a client's terminal you open in a thread, and the answers its agent writes there
  go to your Discord channel through your bot, as this computer's own terminals do (above); what the owner writes in
  that thread is typed into the client's terminal. A client itself sends nothing to Discord.

## Microphone and system audio

Only when you start it: in a plugin (for example Voice Note or Agent Band), with the
microphone button of the assistant, or with "Listen live" in Settings → Voice. The app then
listens to the microphone or to what your speakers play, turns it into text or labels
**on your computer** (streaming speech recognition, Whisper, the AudioSet classifier, speaker
labels), and shows the result there — the assistant's microphone puts the text in its input
box and sends it as if you had typed it. No recording is kept. If you chose the OpenAI provider
for speech recognition, the speech is sent to OpenAI to be transcribed. Stopping the plugin or
pressing the microphone button again stops the capture.

## Children

The app is a developer tool and is not directed at children.

## Contact

Questions: email <psmon@live.co.kr> or open an issue at <https://github.com/psmon/AgentZeroLite/issues>.
