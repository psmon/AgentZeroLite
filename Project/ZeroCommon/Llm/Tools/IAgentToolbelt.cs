using System.Text.Json.Nodes;

namespace Agent.Common.Llm.Tools;

/// <summary>
/// Side-effect surface that a tool-using LLM (Gemma 4 / Nemotron Nano) acts
/// against — the agent's "toolbelt". The on-device model emits structured
/// tool calls; the toolbelt executes them. Real implementation talks to the
/// workspace + terminal actor topology; the test implementation
/// (<see cref="MockAgentToolbelt"/>) records calls and returns scripted
/// results so the LLM behavior can be verified deterministically.
/// </summary>
public interface IAgentToolbelt
{
    /// <summary>
    /// Returns the catalog of terminal groups and tabs as a compact JSON string,
    /// e.g. <c>{"groups":[{"index":0,"name":"main","tabs":[{"index":0,"title":"Claude","running":true}]}]}</c>.
    /// </summary>
    Task<string> ListTerminalsAsync(CancellationToken ct);

    /// <summary>
    /// Reads up to <paramref name="lastN"/> characters of recent output from
    /// the given terminal. Returns the raw text (may be multi-line).
    /// </summary>
    Task<string> ReadTerminalAsync(int group, int tab, int lastN, CancellationToken ct);

    /// <summary>
    /// Writes <paramref name="text"/> followed by Enter to the given terminal.
    /// Returns true if the terminal exists and accepted the write.
    /// </summary>
    Task<bool> SendToTerminalAsync(int group, int tab, string text, CancellationToken ct);

    /// <summary>
    /// Sends a control-key sequence (one of <c>cr</c>, <c>lf</c>, <c>crlf</c>,
    /// <c>esc</c>, <c>tab</c>, <c>shifttab</c> (alias <c>backtab</c>),
    /// <c>backspace</c>, <c>del</c>, <c>ctrlc</c>, <c>ctrld</c>, <c>up</c>,
    /// <c>down</c>, <c>left</c>, <c>right</c>).
    /// <c>shifttab</c> emits <c>ESC[Z</c> — Claude Code uses it to cycle
    /// accept-mode (default ↔ auto-accept ↔ plan).
    /// </summary>
    Task<bool> SendKeyAsync(int group, int tab, string key, CancellationToken ct);

    // ====================== OS-control surface (mission M0014) ===============
    // Default implementations return a "not supported" JSON envelope so test
    // doubles (MockAgentToolbelt) and any future host that doesn't carry the
    // Win32 surface keep compiling. The production WPF host implements them.

    /// <summary>List visible top-level windows. Returns JSON envelope.</summary>
    Task<string> OsListWindowsAsync(string? titleFilter, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>Capture a PNG screenshot. <paramref name="hwnd"/> = 0 means full virtual desktop.</summary>
    Task<string> OsScreenshotAsync(long hwnd, bool grayscale, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>Bring a window to the foreground.</summary>
    Task<string> OsActivateAsync(long hwnd, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>Close a window (WM_CLOSE). JSON envelope with <c>closed</c>.</summary>
    Task<string> OsCloseWindowAsync(long hwnd, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>The monitors: 1 = primary, then left to right. JSON envelope.</summary>
    Task<string> OsListScreensAsync(CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>Move a window to another monitor (1-based, numbered as <see cref="OsListScreensAsync"/> does).</summary>
    Task<string> OsMoveWindowAsync(long hwnd, int screen, bool maximize, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>UI Automation tree dump for a window.</summary>
    Task<string> OsElementTreeAsync(long hwnd, int maxDepth, string? search, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>
    /// Read the conversation in a chat window (Teams, Slack, KakaoTalk, …): what is on screen, or
    /// scrolled back through the history when <paramref name="scroll"/> — stopping at
    /// <paramref name="since"/> (yyyy-mm-dd) when given. JSON envelope with the newest
    /// <paramref name="maxChars"/> characters.
    /// </summary>
    Task<string> ChatReadAsync(long hwnd, bool scroll, string? since, int maxChars, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"chat reading is not available in this host\"}");

    /// <summary>Synthesize a mouse click at screen coordinates. Gated by approval.</summary>
    Task<string> OsMouseClickAsync(int x, int y, bool right, bool dbl, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>Synthesize a key press by spec ("ctrl+c", "alt+f4", "f5"). Gated by approval.</summary>
    Task<string> OsKeyPressAsync(string keySpec, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>Type literal text into the focused window.</summary>
    Task<string> OsTypeTextAsync(string text, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    /// <summary>Start a program by name, optionally with an allowed file. JSON envelope.</summary>
    Task<string> OsLaunchAsync(string program, string? file, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"os tools not available in this host\"}");

    // ====================== File surface (mission W8, orca-adoption) =========
    // Default implementations return a "no workspace" envelope so test doubles
    // and any host without a bound workspace root keep compiling AND stay
    // default-deny. The production WPF host binds the active workspace folder
    // and delegates to the pure <see cref="FileToolCore"/> (sandboxed to root).

    /// <summary>Read a UTF-8 text file inside the workspace root. Returns JSON envelope.</summary>
    Task<string> ReadFileAsync(string path, int maxBytes, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"no workspace root bound\"}");

    /// <summary>Create/overwrite a text file inside the workspace root. Returns JSON envelope.</summary>
    Task<string> WriteFileAsync(string path, string content, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"no workspace root bound\"}");

    /// <summary>Replace old→new text in a file inside the workspace root. Returns JSON envelope.</summary>
    Task<string> EditFileAsync(string path, string oldString, string newString, bool replaceAll, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"no workspace root bound\"}");

    /// <summary>Regex search across text files under the workspace root. Returns JSON envelope.</summary>
    Task<string> GrepAsync(string pattern, string? pathFilter, int maxResults, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"no workspace root bound\"}");

    /// <summary>List files/dirs under the workspace root so the agent can find exact names. JSON envelope.</summary>
    Task<string> ListFilesAsync(string? pathFilter, int maxEntries, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"no workspace root bound\"}");

    // ====================== Open + web surface (mission M0032) ================
    // Default implementations keep every existing host and test double compiling.
    // The wearable host implements all four (file open through FileOpenPolicy, web
    // through the GUI's Browser page or a headless fetch); the WPF host implements
    // them against the active workspace and its own Browser page.

    /// <summary>Find files by kind (media / image / document / any) and name words across the host's folders. JSON envelope.</summary>
    Task<string> FindFilesAsync(string? query, string? kind, int maxResults, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"no workspace root bound\"}");

    /// <summary>Open a media / image / document file with the OS default program. JSON envelope.</summary>
    Task<string> OpenFileAsync(string path, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"open_file not available in this host\"}");

    /// <summary>Stop the media playback that <see cref="OpenFileAsync"/> started. JSON envelope.</summary>
    Task<string> StopMediaAsync(CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"stop_media not available in this host\"}");

    /// <summary>Delete one file in a writable folder. JSON envelope.</summary>
    Task<string> DeleteFileAsync(string path, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"delete_file not available in this host\"}");

    /// <summary>Save (or append to) a note under the host's home folder. JSON envelope.</summary>
    Task<string> NoteSaveAsync(string title, string text, bool append, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"notes not available in this host\"}");

    /// <summary>Read a note by title, or list them when the title is empty. JSON envelope.</summary>
    Task<string> NoteReadAsync(string? title, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"notes not available in this host\"}");

    /// <summary>Web search; returns <c>{ok, results:[{title,url,snippet}]}</c>.</summary>
    Task<string> WebSearchAsync(string query, int maxResults, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"web tools not available in this host\"}");

    /// <summary>Open a URL in a browser tab (0 = new tab) and return a short summary of the page.</summary>
    Task<string> WebOpenAsync(string url, int tab, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"web tools not available in this host\"}");

    /// <summary>Read an open tab: mode summary | links | find.</summary>
    Task<string> WebReadAsync(int tab, string? mode, string? find, int maxChars, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"web tools not available in this host\"}");

    // ====================== Dynamic tools (MCP servers) ========================
    // A host that passes AgentLoopOptions.DynamicTools implements this; the Avalonia
    // host routes it to McpHub. Everything else keeps the "not available" default.

    /// <summary>Run a tool from <see cref="AgentLoopOptions.DynamicTools"/> by its full name. JSON envelope.</summary>
    Task<string> CallDynamicToolAsync(string name, JsonObject args, CancellationToken ct)
        => Task.FromResult("{\"ok\":false,\"error\":\"MCP tools are not available in this host\"}");
}

/// <summary>
/// Parsed tool-call result from one model turn.
/// </summary>
public sealed record ToolCall(string Tool, JsonObject Args);

/// <summary>
/// One full request → tool-call → result cycle inside an agent loop run.
/// </summary>
public sealed record ToolTurn(ToolCall Call, string ToolResult);

/// <summary>
/// Outcome of one <see cref="IAgentLoop.RunAsync"/> execution — turns,
/// final user-visible message, and termination metadata.
/// </summary>
public sealed record AgentLoopRun(
    IReadOnlyList<ToolTurn> Turns,
    string FinalMessage,
    bool TerminatedCleanly,
    string? FailureReason)
{
    public int TurnCount => Turns.Count;

    /// <summary>
    /// Guard activity over the run — non-zero values mean the loop hit
    /// repeat-blocks or transient-retry budgets. Defaults to <see cref="GuardStats.Empty"/>
    /// so callers from before the guard rollout keep compiling.
    /// </summary>
    public GuardStats GuardStats { get; init; } = GuardStats.Empty;
}
