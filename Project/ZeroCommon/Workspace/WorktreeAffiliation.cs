namespace Agent.Common.Workspace;

/// <summary>
/// Which working tree a terminal belongs to. A tab is opened in its workspace's folder, but the
/// agent in it can move: Claude Code's "work in a worktree" switches the session to
/// <c>&lt;repo&gt;/.claude/worktrees/&lt;name&gt;</c> and reports that folder as its cwd
/// (measured on 2.1.334: <c>~/.claude/sessions/&lt;pid&gt;.json</c> carried the worktree path
/// seconds after the switch, the shell below it still sat in the main tree). From then on the
/// terminal works for that tree, so that is where the sidebar has to show it.
///
/// <para>No IO: the trees' resolved paths come from the scan; the folder is compared as text.</para>
/// </summary>
public static class WorktreeAffiliation
{
    /// <summary>
    /// The tree of <paramref name="set"/> that <paramref name="folder"/> is in — its root or
    /// anything below. The deepest one wins: Claude's worktrees live inside the main tree, so
    /// the main tree's root is a prefix of theirs. Null when the folder is in none.
    /// </summary>
    public static GitWorktreeInfo? TreeOf(GitWorktreeSet? set, string? folder)
    {
        if (set is null || string.IsNullOrWhiteSpace(folder)) return null;
        string full;
        try { full = GitWorktreeScanner.Normalize(folder); }
        catch { return null; }

        GitWorktreeInfo? best = null;
        var bestLength = -1;
        foreach (var tree in set.Worktrees)
        {
            // Either spelling: git's resolved path, or the path as the workspace names it.
            var length = Math.Max(MatchLength(full, tree.Path), MatchLength(full, tree.Real));
            if (length > bestLength)
            {
                best = tree;
                bestLength = length;
            }
        }
        return best;
    }

    /// <summary>
    /// The tree an agent moved to: <see cref="TreeOf"/> when it is not the scanned folder's own
    /// tree, else null — a terminal whose agent is still at home (or in a folder of no tree).
    /// </summary>
    public static GitWorktreeInfo? AwayTree(GitWorktreeSet? set, string? agentFolder)
    {
        var tree = TreeOf(set, agentFolder);
        if (tree is null || set?.Self is not { } self) return null;
        return GitWorktreeScanner.SamePath(tree.Real, self.Real) ? null : tree;
    }

    /// <summary>
    /// <see cref="AwayTree"/> under the rule for a Claude Code session (operator decision 2026-12-03,
    /// harness/knowledge/_shared/worktree-detection-signals.md §3-b): a Claude worktree is
    /// <c>&lt;main tree&gt;/.claude/worktrees/&lt;name&gt;</c> — a direct child of the repository's own pool
    /// that the scan lists as a worktree — or anything below it. The main tree itself is the other place a
    /// session can be. Any other tree is not followed: measured, Claude once made a worktree outside the
    /// repository (<c>../repo-feature</c>), worked there five minutes, then admitted the slip and moved it into
    /// <c>.claude/worktrees</c>; a host that followed it would have filed the tab under a tree about to vanish.
    /// <paramref name="agentFolder"/> is the session's working folder (its transcript's cwd), never the status file's.
    /// </summary>
    public static GitWorktreeInfo? ClaudeAwayTree(GitWorktreeSet? set, string? agentFolder)
    {
        var tree = TreeOf(set, agentFolder);
        if (tree is null || set?.Self is not { } self) return null;
        if (!tree.IsMain && !IsClaudePoolTree(set, tree)) return null;
        return GitWorktreeScanner.SamePath(tree.Real, self.Real) ? null : tree;
    }

    /// <summary><paramref name="tree"/> is a direct child of the main tree's <c>.claude/worktrees</c> folder.</summary>
    public static bool IsClaudePoolTree(GitWorktreeSet set, GitWorktreeInfo tree)
    {
        if (tree.IsMain || tree.Origin != WorktreeOrigin.Claude) return false;
        var main = set.Worktrees.FirstOrDefault(t => t.IsMain);
        var roots = main is null ? new[] { set.MainPath } : new[] { main.Path, main.Real };
        foreach (var root in roots.Distinct())
        {
            var pool = Path.Combine(root, ".claude", "worktrees");
            if (GitWorktreeScanner.SameFolder(Path.GetDirectoryName(tree.Path), pool)
                || GitWorktreeScanner.SameFolder(Path.GetDirectoryName(tree.Real), pool))
                return true;
        }
        return false;
    }

    /// <summary><paramref name="folder"/> is <paramref name="root"/> or below it (both normalized).</summary>
    public static bool IsAtOrBelow(string folder, string root) => MatchLength(folder, root) >= 0;

    private static int MatchLength(string folder, string root)
    {
        if (string.IsNullOrEmpty(root)) return -1;
        root = root.TrimEnd('\\', '/');
        if (folder.Length < root.Length) return -1;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!folder.StartsWith(root, comparison)) return -1;
        // "C:\r-feat" is not below "C:\r".
        if (folder.Length > root.Length && folder[root.Length] is not ('\\' or '/')) return -1;
        return root.Length;
    }
}
