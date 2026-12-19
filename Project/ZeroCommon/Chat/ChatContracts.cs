namespace Agent.Common.Chat;

// The seam between the gateway's rules (ChatGatewayCore) and one chat service. Hermes keeps the
// same split — BasePlatformAdapter + normalised events (Docs/agent-hermes/README.md, R1): the rules
// say what to show and who may act; a platform says how its service draws a button or a thread.
// Discord is the first platform; Telegram would be a second implementation of IChatPlatform.
// Ids are the service's own, as strings (Discord's are 64-bit snowflakes).

/// <summary>
/// A button under a message. <see cref="Id"/> comes back in <see cref="ChatAction.Id"/>. Buttons with the same
/// <see cref="Row"/> sit on one line (Discord: five a line, five lines a message, lists included).
/// </summary>
public sealed record ChatButton(string Id, string Label, ChatButtonStyle Style = ChatButtonStyle.Secondary, int Row = 0);

public enum ChatButtonStyle { Primary, Secondary, Success, Danger }

/// <summary>One choice of a <see cref="ChatSelect"/>.</summary>
public sealed record ChatSelectOption(string Value, string Label, string? Description = null);

/// <summary>A drop-down list under a message (Discord: at most 25 options).</summary>
public sealed record ChatSelect(string Id, string Placeholder, IReadOnlyList<ChatSelectOption> Options);

/// <summary>A file sent with a message — a screen too long for the message itself.</summary>
public sealed record ChatFile(string Name, string Text);

/// <summary>
/// What the gateway sends. <see cref="MentionOwner"/> asks the platform to ping the owner (a turn
/// finished, an approval waits) — the mention syntax is the platform's.
/// </summary>
public sealed record ChatOutMessage(string Text)
{
    public IReadOnlyList<ChatButton> Buttons { get; init; } = [];
    public IReadOnlyList<ChatSelect> Selects { get; init; } = [];
    public ChatFile? File { get; init; }
    public bool MentionOwner { get; init; }
}

/// <summary>The answer channel of one command or action — a platform must answer within seconds.</summary>
public interface IChatReply
{
    /// <summary>"Working on it" — buys the platform's longer deadline for what follows.</summary>
    Task DeferAsync(bool ephemeral);

    /// <summary>The answer (after <see cref="DeferAsync"/>, or instead of it). Ephemeral = only the asker sees it.</summary>
    Task RespondAsync(ChatOutMessage message, bool ephemeral);

    /// <summary>
    /// Replace the message the pressed button sits on — a key or a refresh updates its snapshot in place
    /// instead of adding a message per press. (A file is not carried over: the message shows the bottom.)
    /// </summary>
    Task UpdateAsync(ChatOutMessage message);
}

/// <summary>A command typed by someone (Discord: a slash command).</summary>
public sealed record ChatCommand(string Name, string UserId, string ChannelId, IChatReply Reply);

/// <summary>A pressed button or a chosen option.</summary>
public sealed record ChatAction(string Id, IReadOnlyList<string> Values, string UserId, string ChannelId, IChatReply Reply);

/// <summary>A plain message posted in a channel or thread the bot reads.</summary>
public sealed record ChatInbound(string UserId, string ChannelId, string Text, bool FromBot, string? MessageId = null);

/// <summary>A tab's state in one detection pass — what the gateway watches a turn by.</summary>
/// <param name="State">The tracker's activity in lower case (<c>working</c>, <c>blocked</c>, <c>done</c>, <c>idle</c>…).</param>
/// <param name="HasAgent">An agent's own log was found for it, so its answer can be read (<see cref="IChatTerminals.LastReply"/>).</param>
public sealed record ChatTabState(string Uid, string State, bool HasAgent);

public enum ChatConnection { Disconnected, Connecting, Connected, Failed }

/// <summary>One chat service (R1). Events may be raised on any thread.</summary>
public interface IChatPlatform : IAsyncDisposable
{
    /// <summary>Short name for logs and the page ("discord").</summary>
    string Name { get; }

    ChatConnection Connection { get; }

    /// <summary>Why the last connect failed, in the user's terms (a missing intent, a bad token), or null.</summary>
    string? LastError { get; }

    event Action<ChatConnection>? ConnectionChanged;
    event Func<ChatCommand, Task>? CommandReceived;
    event Func<ChatAction, Task>? ActionReceived;
    event Func<ChatInbound, Task>? MessageReceived;

    Task ConnectAsync(CancellationToken ct);
    Task DisconnectAsync();

    /// <summary>Post in a channel or thread. Returns false when it is gone (deleted thread, no access).</summary>
    Task<bool> SendAsync(string channelId, ChatOutMessage message);

    /// <summary>Open a thread under <paramref name="parentChannelId"/>; returns its id, or null.</summary>
    Task<string?> CreateThreadAsync(string parentChannelId, string name);

    /// <summary>A link to a channel or thread inside a message (Discord: <c>&lt;#id&gt;</c>).</summary>
    string LinkTo(string channelId);

    /// <summary>Put (or take off) a reaction on a message — the gateway's "got it" 👀 and "done" ✅ (Hermes' processing acks).</summary>
    Task ReactAsync(string channelId, string messageId, string emoji, bool add);

    /// <summary>"… is typing" in a channel for a few seconds; call again to keep it up.</summary>
    Task TypingAsync(string channelId);
}

/// <summary>
/// A tab as the gateway sees it — what the lobby lists and a thread is bound to. <see cref="Resumable"/>: its
/// agent keeps conversations that can be reopened (Claude, Codex…).
/// </summary>
public sealed record ChatTab(string Uid, string Workspace, string Title, string Definition, bool Started, string State,
    bool Resumable = false);

/// <summary>What a new tab can run (a CLI definition). <see cref="Agent"/> is set when its sessions can be resumed.</summary>
public sealed record ChatDefinition(int Id, string Name, string? Agent);

/// <summary>
/// A conversation an agent can reopen. <see cref="TabLast"/>: the one this tab ran last. <see cref="OpenIn"/>: another
/// running tab has it open — never offered (two agents on one transcript write over each other).
/// </summary>
public sealed record ChatSession(string Id, string Headline, DateTime LastActivityUtc, string? Tree, bool TabLast, string? OpenIn);

/// <summary>A workspace and its tabs, in the window's order.</summary>
public sealed record ChatWorkspace(string Name, string Directory, IReadOnlyList<ChatTab> Tabs)
{
    /// <summary>
    /// The AgentZero Cluster client it is on (its name), or null for this PC's own. Set by <see cref="ClusterChatTerminals"/>
    /// on a server; a client's own list never carries it.
    /// </summary>
    public string? Node { get; init; }

    /// <summary>The workspace's own name — <see cref="Name"/> without the node in front of it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ShortName => Node is { } n && Name.StartsWith(n + ClusterChatTerminals.NodeSeparator, StringComparison.Ordinal)
        ? Name[(n.Length + ClusterChatTerminals.NodeSeparator.Length)..]
        : Name;
}

/// <summary>
/// The host's side (the Avalonia window): what is open and what is on a terminal's screen. Like the
/// Remote page's <c>IRemoteTerminals</c>, an implementation marshals to its UI thread itself.
/// </summary>
public interface IChatTerminals
{
    IReadOnlyList<ChatWorkspace> Workspaces();

    /// <summary>The tab with that uid, or null when it was closed.</summary>
    ChatTab? Find(string uid);

    /// <summary>What the terminal shows now (rendered, not the raw stream), or null when it has not started.</summary>
    string? Screen(string uid);

    /// <summary>Type <paramref name="text"/> and Enter (after the program has taken the text in). False when not running.</summary>
    bool SendText(string uid, string text);

    /// <summary>Press one key. False when not running.</summary>
    bool SendKey(string uid, Services.TerminalControl key);

    /// <summary>Answer an approval menu with option <paramref name="optionIndex"/> (0-based: arrows down, Enter).</summary>
    Task<bool> ChooseAsync(string uid, int optionIndex);

    // ── D3: tabs that do not run yet ──

    /// <summary>The CLI definitions a new tab can use on this OS.</summary>
    IReadOnlyList<ChatDefinition> Definitions();

    /// <summary>
    /// Open a tab for <paramref name="definitionId"/> in <paramref name="workspace"/> and start it with
    /// <paramref name="resume"/> (no dialog). Returns the new tab's uid, or an error.
    /// </summary>
    Task<(string? Uid, string? Error)> NewTabAsync(string workspace, int definitionId, Agents.ResumeChoice resume);

    /// <summary>Start a tab that has not started, with <paramref name="resume"/>. Returns an error, or null.</summary>
    Task<string?> StartAsync(string uid, Agents.ResumeChoice resume);

    /// <summary>
    /// Close a tab (its terminal ends, as with the tab's ✕). Returns an error, or null. AgentZero Cluster's server uses
    /// it; a host that does not let a remote close tabs keeps the default.
    /// </summary>
    Task<string?> CloseTabAsync(string uid) => Task.FromResult<string?>("closing a tab is not supported here");

    /// <summary>
    /// Rename a tab (its title is also the peer name AgentBot and <c>--from</c> use). Returns an error, or null. AgentZero
    /// Cluster's server uses it (2026-12-20); a host that does not let a remote rename tabs keeps the default.
    /// </summary>
    Task<string?> RenameTabAsync(string uid, string title) => Task.FromResult<string?>("renaming a tab is not supported here");

    /// <summary>The conversations that tab's agent can reopen, newest first; empty when it has none.</summary>
    Task<IReadOnlyList<ChatSession>> SessionsAsync(string uid);

    /// <summary>The same before a tab exists: what <paramref name="definitionId"/> recorded for the workspace's folder.</summary>
    Task<IReadOnlyList<ChatSession>> SessionsAsync(string workspace, int definitionId);

    // ── what the gateway calls: asynchronous, because a cluster client's tab is a network round trip away ──
    // Each defaults to its synchronous twin, so a host whose tabs are all local implements nothing more;
    // ClusterChatTerminals (on a cluster server) answers a client's tab over the cluster.

    Task<IReadOnlyList<ChatWorkspace>> WorkspacesAsync() => Task.FromResult(Workspaces());

    Task<ChatTab?> FindAsync(string uid) => Task.FromResult(Find(uid));

    Task<string?> ScreenAsync(string uid) => Task.FromResult(Screen(uid));

    Task<bool> SendTextAsync(string uid, string text) => Task.FromResult(SendText(uid, text));

    Task<bool> SendKeyAsync(string uid, Services.TerminalControl key) => Task.FromResult(SendKey(uid, key));

    /// <summary>What a new tab in <paramref name="workspace"/> can run — a cluster client has definitions of its own.</summary>
    Task<IReadOnlyList<ChatDefinition>> DefinitionsAsync(string workspace) => Task.FromResult(Definitions());

    /// <summary><see cref="LastReply"/>, off the caller's thread (it reads a file).</summary>
    Task<Agents.AgentReply?> LastReplyAsync(string uid) => Task.Run(() => LastReply(uid));

    /// <summary>
    /// The last finished answer the tab's agent wrote in its own log (<see cref="Agents.AgentReplyReader"/>), or null — no
    /// agent log (a shell, Hermes for now) or none yet. Reads a file: call it off the UI thread.
    /// </summary>
    Agents.AgentReply? LastReply(string uid);
}

/// <summary>Why a terminal wants its person, for a bound thread or the lobby.</summary>
public sealed record ChatAlert(string Uid, string Workspace, string Title, Agents.AttentionKind Kind, string? Message);
