using Agent.Common.Services;
using AgentZeroAvalonia.Layout;
using AgentZeroAvalonia.ViewModels;
using Xunit;

namespace AgentZeroAvalonia.Tests;

/// <summary>Smart split: the plans offered per tab count, applying one, gathering back. The menu's previews are checked by a person.</summary>
public class SmartLayoutTests
{
    private static IEnumerable<int> SlotsOf(LayoutShape s) => s switch
    {
        SlotShape slot => [slot.Slot],
        SplitShape split => split.Children.SelectMany(SlotsOf),
        _ => [],
    };

    [Fact]
    public void Every_plan_has_one_slot_per_tab_each_used_once()
    {
        for (var n = 2; n <= 12; n++)
        {
            var plans = SmartLayout.For(n);
            Assert.NotEmpty(plans);
            Assert.Equal(plans.Count, plans.Select(p => p.Id).Distinct().Count());
            foreach (var p in plans)
                Assert.Equal(Enumerable.Range(0, n), SlotsOf(p.Shape).OrderBy(x => x));
        }
    }

    [Fact]
    public void One_terminal_has_nothing_to_split() => Assert.Empty(SmartLayout.For(1));

    [Theory]
    [InlineData(2, "columns,rows")]
    [InlineData(3, "main-left,columns,main-top,rows")]
    [InlineData(4, "grid,main-left,columns,main-top")]
    [InlineData(5, "grid,main-left,columns")]
    [InlineData(7, "grid,main-left")]
    public void Plans_offered_per_count(int n, string ids) => Assert.Equal(ids, string.Join(",", SmartLayout.For(n).Select(p => p.Id)));

    [Theory]
    [InlineData(4, "Grid 2×2")]
    [InlineData(5, "Grid 3×2")]
    [InlineData(9, "Grid 3×3")]
    [InlineData(10, "Grid 4×3")]
    public void Grid_is_near_square(int n, string title) => Assert.Equal(title, SmartLayout.For(n).Single(p => p.Id == "grid").Title);

    [Fact]
    public void Main_left_keeps_the_rest_stacked_until_a_grid_fits_better()
    {
        Assert.Equal("Main left + 3 stacked", SmartLayout.For(4).Single(p => p.Id == "main-left").Title);
        Assert.Equal("Main left + 4 in a grid", SmartLayout.For(5).Single(p => p.Id == "main-left").Title);
        var shape = (SplitShape)SmartLayout.For(4).Single(p => p.Id == "main-left").Shape;
        Assert.False(shape.Vertical);                         // main | rest, side by side
        Assert.Equal(new SlotShape(0), shape.Children[0]);   // the main slot first, on the left
    }

    private static (WorkspaceLayout<string> Layout, List<string> Tabs) Tabs(int n)
    {
        var tabs = Enumerable.Range(1, n).Select(i => $"T{i}").ToList();
        var layout = new WorkspaceLayout<string>();
        foreach (var t in tabs) layout.AddTab(t);
        return (layout, tabs);
    }

    [Fact]
    public void Arrange_as_a_grid_stores_like_a_hand_made_split_and_restores()
    {
        var (layout, tabs) = Tabs(4);
        var raised = 0;
        layout.Changed += () => raised++;
        layout.Arrange(SmartLayout.For(4).Single(p => p.Id == "grid").Shape, tabs);
        Assert.Equal(1, raised);
        Assert.Equal(4, layout.PaneCount);
        Assert.All(layout.Panes, p => Assert.Single(p.Tabs));
        Assert.Equal(tabs, layout.ReadingOrder);
        var json = layout.ToJson(tabs);
        Assert.Equal("{\"Children\":[{\"Children\":[{\"Tabs\":[0],\"Vertical\":false},{\"Tabs\":[1],\"Vertical\":false}],\"Vertical\":false},"
                     + "{\"Children\":[{\"Tabs\":[2],\"Vertical\":false},{\"Tabs\":[3],\"Vertical\":false}],\"Vertical\":false}],\"Vertical\":true}", json);
        var restored = WorkspaceLayout<string>.FromDock(DockPaneLayout.FromJson(json), tabs);
        Assert.Equal(json, restored.ToJson(tabs));
    }

    [Fact]
    public void Arrange_refuses_a_shape_of_another_size()
    {
        var (layout, tabs) = Tabs(3);
        Assert.Throws<ArgumentException>(() => layout.Arrange(SmartLayout.For(4)[0].Shape, tabs));
    }

    [Fact]
    public void Gather_puts_every_tab_back_into_one_pane_in_screen_order()
    {
        var (layout, tabs) = Tabs(5);
        layout.Arrange(SmartLayout.For(5).Single(p => p.Id == "main-left").Shape, ["T3", "T1", "T2", "T4", "T5"]);
        Assert.Equal(5, layout.PaneCount);
        layout.Gather(layout.ReadingOrder, "T4");
        Assert.Equal(1, layout.PaneCount);
        Assert.Equal(new[] { "T3", "T1", "T2", "T4", "T5" }, layout.FirstPane.Tabs);
        Assert.Equal("T4", layout.FirstPane.ActiveTab);
        Assert.Null(layout.ToJson(tabs));
    }

    [Fact]
    public void Workspace_arranged_with_a_main_tab_then_gathered_keeps_that_order_after_a_restart()
    {
        // What MainWindowViewModel.ArrangeTabs / GatherTabs do to the model, without the window.
        var ws = new WorkspaceViewModel(@"C:\w", "w");
        foreach (var t in new[] { "a", "b", "c", "d" })
        {
            var tab = new TerminalTabViewModel(t, 1, null);
            ws.Tabs.Add(tab);
            ws.Layout.AddTab(tab);
        }
        var order = ws.Layout.ReadingOrder.ToList();
        var main = order[2];                  // "c" right-clicked
        order.Remove(main);
        order.Insert(0, main);
        for (var i = 0; i < order.Count; i++) ws.Tabs.Move(ws.Tabs.IndexOf(order[i]), i);
        ws.Layout.Arrange(SmartLayout.For(4).Single(p => p.Id == "main-left").Shape, order);
        Assert.Equal("c,a,b,d", string.Join(",", ws.Layout.ReadingOrder.Select(t => t.Title)));

        var json = ws.DockLayoutJson;
        var again = new WorkspaceViewModel(@"C:\w", "w");
        foreach (var t in ws.Tabs) again.Tabs.Add(new TerminalTabViewModel(t.Title, 1, null));
        again.RestoreLayout(json);
        Assert.Equal(4, again.Layout.PaneCount);
        Assert.Equal("c,a,b,d", string.Join(",", again.Layout.ReadingOrder.Select(t => t.Title)));
    }
}
