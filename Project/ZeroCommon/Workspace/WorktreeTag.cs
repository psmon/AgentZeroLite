namespace Agent.Common.Workspace;

/// <summary>
/// A worktree's name in at most three characters, for places with no room for a branch name (an
/// avatar's badge on Agent Stage): the first letter of each of the first three words when the name
/// is hyphenated (<c>analysis-doc</c> → <c>AD</c>, <c>fix-login-page-crash</c> → <c>FLP</c>), else
/// its first three letters (<c>hotfix</c> → <c>HOT</c>).
///
/// <para>Claude names every worktree branch <c>worktree-&lt;name&gt;</c>; that prefix is dropped
/// first, or every tag would begin with W. A Codex-managed tree has no branch — its pool id
/// (<c>63a1</c>) is its name.</para>
/// </summary>
public static class WorktreeTag
{
    private const string ClaudePrefix = "worktree-";

    public static string Of(GitWorktreeInfo tree) =>
        tree.Origin == WorktreeOrigin.Codex && tree.Branch is null
            ? Of(WorktreeOrigins.CodexId(tree.Path))
            : Of(tree.Branch ?? tree.Label);

    public static string Of(string? name)
    {
        var text = (name ?? "").Trim();
        if (text.Length > ClaudePrefix.Length && text.StartsWith(ClaudePrefix, StringComparison.OrdinalIgnoreCase))
            text = text[ClaudePrefix.Length..];

        var words = text.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Letters).Where(w => w.Length > 0).ToList();
        var tag = words.Count > 1
            ? string.Concat(words.Take(3).Select(w => char.IsSurrogate(w[0]) && w.Length > 1 ? w[..2] : w[..1]))
            : Take(words.Count == 1 ? words[0] : Letters(text), 3);
        return tag.ToUpperInvariant();
    }

    /// <summary>The letters and digits of a word — a tag made of "(" or "/" says nothing.</summary>
    private static string Letters(string word) => new(word.Where(c => char.IsLetterOrDigit(c) || char.IsSurrogate(c)).ToArray());

    /// <summary>The first <paramref name="count"/> characters, never cutting a surrogate pair in two.</summary>
    private static string Take(string text, int count)
    {
        var end = 0;
        for (var taken = 0; end < text.Length && taken < count; taken++)
            end += char.IsHighSurrogate(text[end]) && end + 1 < text.Length ? 2 : 1;
        return text[..end];
    }
}
