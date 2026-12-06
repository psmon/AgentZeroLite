namespace AgentZeroAvalonia.Layout;

/// <summary>
/// Where a tab dragged along a tab strip lands — pure arithmetic over the chips' horizontal
/// extents, so the rules are tested without a window (the drag itself needs a person: see
/// <c>harness/knowledge/test-runner/gui-e2e-display.md</c>).
/// </summary>
public static class TabDrop
{
    /// <summary>
    /// The gap the pointer is nearest, 0..<c>chips.Count</c>: before chip <c>i</c> while the pointer is
    /// left of that chip's middle, after the last one past its middle. Chips are (left, width) in
    /// strip coordinates, in order.
    /// </summary>
    public static int Slot(IReadOnlyList<(double Left, double Width)> chips, double x)
    {
        for (var i = 0; i < chips.Count; i++)
            if (x < chips[i].Left + chips[i].Width / 2) return i;
        return chips.Count;
    }

    /// <summary>
    /// The index the tab ends up at (<see cref="WorkspaceLayout{T}.PlaceTab"/>'s, counted without it)
    /// for a drop into gap <paramref name="slot"/>. <paramref name="from"/> is the tab's index in the
    /// same strip, or -1 when it comes from another pane: the gaps after it shift left by one once it
    /// is taken out.
    /// </summary>
    public static int Index(int from, int slot) => from >= 0 && slot > from ? slot - 1 : slot;

    /// <summary>A drop that changes nothing: the gap just before or just after the tab itself.</summary>
    public static bool IsNoMove(int from, int slot) => from >= 0 && (slot == from || slot == from + 1);

    /// <summary>
    /// Where <paramref name="tab"/> goes in the workspace's flat tab list once it sits in
    /// <paramref name="paneTabs"/> — the argument for <c>ObservableCollection.Move(current, result)</c>.
    /// The flat order is what is stored (the tabs' sort order), and an unsplit workspace stores no
    /// layout at all, so its one pane's order <i>is</i> the flat order: without this a reordered
    /// strip came back in the old order after a restart. The tab goes just before its new right-hand
    /// neighbour, else just after its left-hand one; the rest of the flat list keeps its order (it
    /// also numbers the tabs for <c>-cli</c>).
    /// </summary>
    public static int FlatIndex<T>(IReadOnlyList<T> flat, T tab, IReadOnlyList<T> paneTabs) where T : class
    {
        var current = IndexOf(flat, tab);
        var at = IndexOf(paneTabs, tab);
        if (current < 0 || at < 0) return current;
        if (at + 1 < paneTabs.Count)
        {
            var next = IndexOf(flat, paneTabs[at + 1]);
            return current < next ? next - 1 : next;
        }
        if (at > 0)
        {
            var prev = IndexOf(flat, paneTabs[at - 1]);
            return current < prev ? prev : prev + 1;
        }
        return current;
    }

    private static int IndexOf<T>(IReadOnlyList<T> list, T item) where T : class
    {
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], item)) return i;
        return -1;
    }
}
