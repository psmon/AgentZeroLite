using System.Collections.ObjectModel;
using AgentZeroAvalonia.Layout;
using AgentZeroAvalonia.ViewModels;
using Xunit;

namespace AgentZeroAvalonia.Tests;

/// <summary>
/// Moving a tab along a tab strip (drag, or <c>-cli terminal-move</c>): the layout rule, the drop-gap
/// arithmetic and the flat order that is stored. The drag gesture itself is checked by a person.
/// </summary>
public class TabReorderTests
{
    private static (WorkspaceLayout<string> Layout, List<string> Tabs) Four()
    {
        var tabs = new List<string> { "a", "b", "c", "d" };
        var layout = new WorkspaceLayout<string>();
        foreach (var t in tabs) layout.AddTab(t);
        return (layout, tabs);
    }

    // ── WorkspaceLayout.PlaceTab ──

    [Theory]
    [InlineData("a", 2, "b,c,a,d")]
    [InlineData("d", 0, "d,a,b,c")]
    [InlineData("b", 3, "a,c,d,b")]
    [InlineData("c", 99, "a,b,d,c")]   // clamped to the end
    [InlineData("c", -5, "c,a,b,d")]   // clamped to the start
    public void PlaceTab_reorders_inside_its_pane(string tab, int index, string expected)
    {
        var (layout, _) = Four();
        Assert.True(layout.PlaceTab(tab, layout.FirstPane, index));
        Assert.Equal(expected, string.Join(",", layout.FirstPane.Tabs));
        Assert.Equal(tab, layout.FirstPane.ActiveTab);
    }

    [Fact]
    public void PlaceTab_to_where_it_is_changes_nothing_and_raises_nothing()
    {
        var (layout, _) = Four();
        var raised = 0;
        layout.Changed += () => raised++;
        Assert.False(layout.PlaceTab("b", layout.FirstPane, 1));
        Assert.Equal(0, raised);
    }

    [Fact]
    public void PlaceTab_into_another_pane_inserts_at_the_gap_and_collapses_an_emptied_pane()
    {
        var (layout, tabs) = Four();
        var right = layout.SplitOut("d", vertical: false)!;      // [a b c] | [d]
        Assert.True(layout.PlaceTab("b", right, 0));            // [a c] | [b d]
        Assert.Equal(new[] { "a", "c" }, layout.FirstPane.Tabs);
        Assert.Equal(new[] { "b", "d" }, right.Tabs);
        Assert.Equal("b", right.ActiveTab);

        Assert.True(layout.PlaceTab("b", layout.FirstPane, 1));  // [a b c] | [d]
        Assert.True(layout.PlaceTab("d", layout.FirstPane, 4));  // the right pane empties and goes
        Assert.Equal(1, layout.PaneCount);
        Assert.Equal(new[] { "a", "b", "c", "d" }, layout.FirstPane.Tabs);
        Assert.Null(layout.ToJson(tabs));
    }

    // ── TabDrop ──

    private static readonly (double, double)[] Chips = [(0, 100), (100, 80), (180, 120)];   // middles 50, 140, 240

    [Theory]
    [InlineData(-10, 0)]
    [InlineData(49, 0)]
    [InlineData(51, 1)]
    [InlineData(139, 1)]
    [InlineData(141, 2)]
    [InlineData(239, 2)]
    [InlineData(241, 3)]
    [InlineData(5000, 3)]
    public void Slot_is_the_gap_nearest_the_pointer(double x, int slot) => Assert.Equal(slot, TabDrop.Slot(Chips, x));

    [Fact]
    public void Slot_of_an_empty_strip_is_zero() => Assert.Equal(0, TabDrop.Slot([], 42));

    [Theory]
    [InlineData(0, 3, 2)]    // dragged right past two chips: the gaps after it shift left
    [InlineData(2, 0, 0)]    // dragged left: unchanged
    [InlineData(-1, 2, 2)]   // from another pane: unchanged
    public void Index_counts_without_the_tab(int from, int slot, int index) => Assert.Equal(index, TabDrop.Index(from, slot));

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, true)]
    [InlineData(1, 0, false)]
    [InlineData(1, 3, false)]
    [InlineData(-1, 0, false)]
    public void Dropping_beside_itself_is_no_move(int from, int slot, bool none) => Assert.Equal(none, TabDrop.IsNoMove(from, slot));

    [Fact]
    public void Drop_math_and_PlaceTab_agree_for_every_gap()
    {
        // Every (tab, gap) of a four-tab strip ends with the tab exactly in that gap.
        for (var from = 0; from < 4; from++)
            for (var slot = 0; slot <= 4; slot++)
            {
                var (layout, tabs) = Four();
                var tab = tabs[from];
                var expected = tabs.ToList();
                expected.Insert(slot, "*");
                expected.Remove(tab);
                expected[expected.IndexOf("*")] = tab;
                var moved = layout.PlaceTab(tab, layout.FirstPane, TabDrop.Index(from, slot));
                Assert.Equal(!TabDrop.IsNoMove(from, slot), moved);
                Assert.Equal(expected, layout.FirstPane.Tabs);
            }
    }

    // ── the flat order (what is stored) ──

    [Fact]
    public void FlatIndex_keeps_an_unsplit_workspace_in_strip_order_so_a_restart_restores_it()
    {
        var ws = new WorkspaceViewModel(@"C:\w", "w");
        foreach (var t in new[] { "a", "b", "c", "d" })
        {
            var tab = new TerminalTabViewModel(t, 1, null);
            ws.Tabs.Add(tab);
            ws.Layout.AddTab(tab);
        }
        Move(ws, "a", 2);   // b c a d
        Move(ws, "d", 0);   // d b c a
        Assert.Equal("d,b,c,a", string.Join(",", ws.Layout.FirstPane.Tabs.Select(t => t.Title)));
        Assert.Equal("d,b,c,a", string.Join(",", ws.Tabs.Select(t => t.Title)));
        Assert.Null(ws.DockLayoutJson);   // unsplit: the flat order is all that is stored

        var restored = new WorkspaceViewModel(@"C:\w", "w");
        foreach (var t in ws.Tabs) restored.Tabs.Add(new TerminalTabViewModel(t.Title, 1, null));
        restored.RestoreLayout(ws.DockLayoutJson);
        Assert.Equal("d,b,c,a", string.Join(",", restored.Layout.FirstPane.Tabs.Select(t => t.Title)));
    }

    [Fact]
    public void FlatIndex_places_a_tab_moved_into_another_pane_next_to_its_new_neighbour()
    {
        var flat = new ObservableCollection<string> { "a", "b", "c", "d" };
        var pane = new List<string> { "d", "a" };   // "a" dropped after "d" in a pane of its own
        var to = TabDrop.FlatIndex(flat, "a", pane);
        flat.Move(flat.IndexOf("a"), to);
        Assert.Equal(new[] { "b", "c", "d", "a" }, flat);
    }

    /// <summary>What <c>MainWindowViewModel.MoveTab</c> does to the model, without the window.</summary>
    private static void Move(WorkspaceViewModel ws, string title, int index)
    {
        var tab = ws.Tabs.First(t => t.Title == title);
        var pane = ws.Layout.PaneOf(tab)!;
        Assert.True(ws.Layout.PlaceTab(tab, pane, index));
        var to = TabDrop.FlatIndex(ws.Tabs, tab, pane.Tabs);
        ws.Tabs.Move(ws.Tabs.IndexOf(tab), to);
    }
}
