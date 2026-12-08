using Agent.Common.Agents;

namespace AgentZeroAvalonia.Services;

/// <summary>
/// The sessions an agent tab can reopen — what the resume dialog lists and what <c>-cli terminal-sessions</c>
/// answers, from one place. Reads the agent's own session files, so call it off the UI thread.
/// </summary>
internal static class TabResumeSessions
{
    private const int Page = 30;

    /// <summary>
    /// The folder's sessions and, among them, the one this tab last ran. With several tabs in one
    /// folder the tab's conversation can be older than the newest 30, so a remembered id missing
    /// from the first page is looked for in a longer one before it is given up.
    /// </summary>
    /// <param name="tabSessions">The tab's remembered conversations (<see cref="TabSessionMemory"/>).</param>
    /// <param name="wanted">A session chosen in advance; when it is not on the first page a longer one is read,
    /// so it is found with its folder (a worktree's session reopens in that worktree).</param>
    public static (IReadOnlyList<AgentSessionInfo> Sessions, AgentSessionInfo? TabLast) List(
        AgentResumeTarget target, string? tabSessions, string cwd, IReadOnlyDictionary<string, string>? env,
        string? wanted = null)
    {
        // The workspace's worktrees too: a session whose agent moved into one is recorded there.
        var trees = Agent.Common.Platform.PathAvailability.DirectoryExistsFast(cwd)
            ? Agent.Common.Workspace.GitWorktreeScanner.Scan(cwd) : null;
        var sessions = target.ListSessionsWithWorktrees(cwd, trees, env, Page);
        if (wanted is not null && sessions.All(s => s.Id != wanted))
            sessions = target.ListSessionsWithWorktrees(cwd, trees, env, 300);
        var last = TabSessionMemory.Pick(tabSessions, target.Tool, sessions);
        if (last is null && sessions.Count >= Page && TabSessionMemory.Has(tabSessions, target.Tool)
            && TabSessionMemory.Pick(tabSessions, target.Tool, target.ListSessionsWithWorktrees(cwd, trees, env, 300)) is { } older)
            return (sessions.Append(older).ToList(), older);
        return (sessions, last);
    }
}
