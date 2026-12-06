namespace AgentZeroAvalonia.Layout;

/// <summary>The shape of a layout: a pane holding one slot, or a split of shapes (equal shares).</summary>
public abstract record LayoutShape;

/// <summary>One pane; <see cref="Slot"/> numbers the tab it gets, in the order the tabs are handed over.</summary>
public sealed record SlotShape(int Slot) : LayoutShape;

/// <summary>Children side by side (<see cref="Vertical"/> = false) or stacked top to bottom — the split tree's own rule.</summary>
public sealed record SplitShape(bool Vertical, IReadOnlyList<LayoutShape> Children) : LayoutShape;

/// <summary>A recommended arrangement: an id for <c>-cli layout smart &lt;id&gt;</c>, a caption, the shape.</summary>
public sealed record LayoutPlan(string Id, string Title, LayoutShape Shape);

/// <summary>
/// "Smart split": the arrangements worth offering for <c>n</c> terminals — side by side or stacked for
/// two, one main pane beside the rest, a grid. Only what the split tree can express (nested
/// horizontal / vertical splits with equal shares), so every plan applies as an ordinary layout and is
/// stored exactly like a hand-made one. Slot 0 is the main pane in every plan (the tab the person
/// right-clicked goes there); the rest follow in reading order.
/// </summary>
public static class SmartLayout
{
    /// <summary>The plans for <paramref name="n"/> terminals, the most useful first. None for one.</summary>
    public static IReadOnlyList<LayoutPlan> For(int n)
    {
        if (n < 2) return [];
        var plans = new List<LayoutPlan>();
        if (n == 2)
        {
            plans.Add(new("columns", "Side by side", Columns(0, 2)));
            plans.Add(new("rows", "Stacked", Rows(0, 2)));
            return plans;
        }

        var cols = GridColumns(n);
        if (n >= 4) plans.Add(new("grid", $"Grid {cols}×{(n + cols - 1) / cols}", Grid(0, n, cols)));

        // One main pane on the left, the rest stacked beside it (or in a grid once that column gets crowded).
        var rest = n - 1;
        var restShape = rest <= 3 ? Rows(1, rest) : Grid(1, rest, GridColumns(rest));
        plans.Add(new("main-left", rest <= 3 ? $"Main left + {rest} stacked" : $"Main left + {rest} in a grid",
            new SplitShape(false, [new SlotShape(0), restShape])));

        if (n <= 6) plans.Add(new("columns", $"{n} columns", Columns(0, n)));
        if (n <= 4) plans.Add(new("main-top", $"Main top + {rest} side by side",
            new SplitShape(true, [new SlotShape(0), Columns(1, rest)])));
        if (n == 3) plans.Add(new("rows", "3 rows", Rows(0, 3)));
        return plans;
    }

    /// <summary>How many slots a shape has.</summary>
    public static int Slots(LayoutShape shape) => shape switch
    {
        SlotShape => 1,
        SplitShape s => s.Children.Sum(Slots),
        _ => 0,
    };

    /// <summary>Columns for a near-square grid: 4 → 2, 5–6 → 3, 7–9 → 3, 10–12 → 4…</summary>
    public static int GridColumns(int n) => Math.Max(1, (int)Math.Ceiling(Math.Sqrt(n)));

    /// <summary><paramref name="count"/> slots from <paramref name="first"/>, side by side.</summary>
    public static LayoutShape Columns(int first, int count) => Line(false, first, count);

    /// <summary><paramref name="count"/> slots from <paramref name="first"/>, stacked.</summary>
    public static LayoutShape Rows(int first, int count) => Line(true, first, count);

    /// <summary>
    /// Rows of <paramref name="cols"/> slots, stacked; a short last row keeps its panes wider rather
    /// than leaving a hole (the tree has no empty pane to stand in for one).
    /// </summary>
    public static LayoutShape Grid(int first, int count, int cols)
    {
        var rows = new List<LayoutShape>();
        for (var at = 0; at < count; at += cols) rows.Add(Columns(first + at, Math.Min(cols, count - at)));
        return rows.Count == 1 ? rows[0] : new SplitShape(true, rows);
    }

    private static LayoutShape Line(bool vertical, int first, int count) =>
        count == 1 ? new SlotShape(first) : new SplitShape(vertical, Enumerable.Range(first, count).Select(i => (LayoutShape)new SlotShape(i)).ToList());
}
