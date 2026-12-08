namespace Agent.Common.Agents;

/// <summary>
/// How an agent tab starts: a session to reopen (null = start a new one), whether to stop asking,
/// or — <see cref="CloseTerminal"/> — not to start the tab at all and close it (the work it was
/// restored for is finished). The resume dialog answers with one; a caller that is not at the
/// screen (<c>-cli terminal-start --resume</c>, a chat gateway) hands one over in advance, and the
/// dialog is not shown.
/// </summary>
public sealed record ResumeChoice(string? SessionId, bool DontAskAgain, bool CloseTerminal = false)
{
    public static ResumeChoice Close { get; } = new(null, false, CloseTerminal: true);

    /// <summary>Start a new conversation, asking nothing.</summary>
    public static ResumeChoice New { get; } = new(null, false);

    /// <summary>Reopen <paramref name="sessionId"/>, asking nothing.</summary>
    public static ResumeChoice Session(string sessionId) => new(sessionId, false);
}
