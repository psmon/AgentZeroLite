using Agent.Common.Workspace;
using AgentZeroAvalonia.ViewModels;
using Xunit;

namespace AgentZeroAvalonia.Tests;

/// <summary>
/// A tab moves to another working tree only after the agent has reported it two passes in a row:
/// Claude's transcript cwd follows a Bash `cd`, so a short visit is not a move.
/// </summary>
public sealed class TabTreeSettleTests
{
    private static readonly GitWorktreeInfo Ui = new(@"C:\r\.claude\worktrees\ui", "worktree-ui", null, false);
    private static readonly GitWorktreeInfo Fix = new(@"C:\r\.claude\worktrees\fix", "worktree-fix", null, false);

    [Fact]
    public void A_new_tree_applies_on_its_second_pass_in_a_row()
    {
        var tab = new TerminalTabViewModel("Claude", 1, null);
        Assert.False(tab.Settle(Ui, 2));
        Assert.True(tab.Settle(Ui, 2));
        Assert.True(tab.SetTree(Ui));
        Assert.True(tab.Settle(Ui, 2));          // already there: nothing pending
        Assert.False(tab.HasPendingTree);
    }

    [Fact]
    public void A_one_pass_visit_never_moves_the_tab()
    {
        var tab = new TerminalTabViewModel("Claude", 1, null);
        Assert.False(tab.Settle(Ui, 2));         // cd into the worktree…
        Assert.True(tab.Settle(null, 2));        // …and straight back: home is where it is
        Assert.False(tab.HasPendingTree);
        Assert.False(tab.Settle(Ui, 2));         // the count starts over
    }

    [Fact]
    public void Going_home_and_switching_trees_also_wait_a_pass()
    {
        var tab = new TerminalTabViewModel("Claude", 1, null);
        tab.SetTree(Ui);
        Assert.False(tab.Settle(Fix, 2));
        Assert.False(tab.Settle(null, 2));       // a different verdict restarts the count
        Assert.True(tab.Settle(null, 2));
    }
}
