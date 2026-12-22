# AgentZero Cluster

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

### AgentZero Cluster — AgentZeros on one internal network (2026-12-12, M0043)

ZeroCommon `Cluster/` + Avalonia 🔗 page (`ClusterViewModel`, `MainWindowViewModel.Cluster.cs`) + `-cli cluster …`.
A **server** is the controller and the **only Akka seed**; **clients** join it and, once admitted, their window turns
into a **mini form** (`MainWindowViewModel.ClusterMini`: terminals only + a "Driven by …" strip with ■ Leave; the
view lowers the shell's 820×520 minimum while mini and gives the real client size back on leaving). The server sees
and drives a client's tabs through the same `IChatTerminals` adapter the Discord gateway uses
(`MainWindowViewModel.GuiTerminals.cs`, moved out of the Discord-only file so both can use it). On the server the
clients are also in the **Terminals view itself**: **REMOTESPACE** in the sidebar under WORKSPACES (node ▸ workspace ▸
tab, each foldable, ＋ per node for a new terminal) and remote rows in **ACTIVE SESSIONS** (`🔗 node · workspace`, the
state the client's own tracker detected — Claude / Codex working, blocked, done); a click opens the tab in
**`RemoteTerminalView`** in place of the local terminals (AppPage `RemoteTerminal`, a 🔗 REMOTE banner, the screen read
every second, a line to send, keys, approval 1/2/3, ＋ New terminal, ✕ Close). `RemoteSpaceViewModel` polls every 2 s
while serving; it is compiled in every edition (bindings) and stays empty until a node is attached. The screen is the
client's rendered text, read — not a live xterm stream. Remote **new / close** are commands too (`newtab` with
`NewTabArg`, `close` → `IChatTerminals.CloseTabAsync`, a default-implemented member Discord does not use), and so is
**rename** (2026-12-20: right-click a remote row → *Rename…*, or ✎ in the banner; `rename` → `IChatTerminals.RenameTabAsync`,
the client checks the name; `-cli cluster rename <node> <uid> <name>`). A command added after a client was released is
refused by it as "refused" — `ClusterCommandKinds.Explain` turns that into "update AgentZero on <node>". Rules the
code holds:

- **Internal networks only** (`LanAddress.IsInternal`: 10/8, 172.16/12, 192.168/16, 169.254/16, 127/8; no IPv6) —
  bind, join, discovery answers and wake calls all check it. External networks come after the feature is stable.
- **Its own actor system, one per join attempt** (`ClusterHocon.SystemName` = `AgentZeroCluster`, never the app's
  `AgentZero` system): a node that left or was downed cannot rejoin in the same system, and stopping the cluster must
  not touch the terminals' actors. Split brain: static-quorum on role `server`, size 1 — a side without the server
  downs itself (the client then retries), the server downs a client it cannot reach.
- **Retry window = 10 min, then pause** (`ClusterNode.RetryWindow`, operator's rule). Paused, only the UDP wake port
  is open; the server's ⏰ Wake (or Wake on start for every known node) sends a signed call (`LanBeacon.SendWakeAsync`,
  HMAC + time + nonce, replay-guarded) and a new window starts. Stop is the person's choice and final: a stopped
  client does not listen for wake calls.
- **Trust = the cluster key** (12 chars, typed on each client, sealed at rest): the client's hello is an HMAC bound to
  its unique address, the server's welcome is signed back, every command carries an HMAC and a rising sequence; a
  member with no valid hello is downed after 15 s (`ClusterServerActor.AdmissionTimeout`), a wrong key is downed 2 s
  after the refusal so the refusal arrives (measured: downed at once, the client counted it as a lost connection).
- **No type-named deserialization from the LAN**: the cluster system's `json` slot (Akka's Newtonsoft with type
  names, id 1) is `RefusingJsonSerializer`; our messages are `IClusterWire` through `ClusterWireSerializer`, a closed
  manifest table. And Akka.Remote runs in **`untrusted-mode`** with `trusted-selection-paths` = the two cluster actors +
  Akka.Cluster's own: a LAN peer cannot deploy an actor here or select any other (release gate 2026-12-12 — the default
  accepted both; `ClusterUntrustedTests`). A new actor a peer must reach goes into that list.
- **Editions**: every one but the Mac App Store's (`IncludeCluster`, `AGENT_CLUSTER`); the **Microsoft Store MSIX
  keeps it** (operator, 2026-12-12; manifest `privateNetworkClientServer`; `build-msix.ps1` fails a stage *without*
  the page). Starting a server on a LAN address raises the Windows Firewall prompt (TCP 25520, UDP 25521); a
  loopback-only node binds its UDP on loopback and raises none.
- Tests: `ZeroCommon.Tests/Cluster` (rules, wire, wake, and a real two-node cluster on loopback: admission, driving,
  wrong key, release, lost → retry → pause → wake); `ClusterLiveTests` (skipped unless `AGENTZERO_CLUSTER_LIVE_*`)
  against a real GUI. E2E with two Debug GUIs (`--instance srv` / `cli`, server on the left of the secondary
  monitor, client on the right): `harness/knowledge/test-runner/gui-e2e-display.md`.
