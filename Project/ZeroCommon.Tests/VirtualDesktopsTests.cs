using Agent.Common.Os;

namespace ZeroCommon.Tests;

/// <summary>
/// The registry side of <see cref="VirtualDesktops"/>: how Task View's desktops are read and named.
/// Moving a window needs a desktop session and is checked by hand (README-Avalonia, `-cli window`).
/// </summary>
public class VirtualDesktopsTests
{
    private static readonly Guid A = Guid.Parse("40cd5f12-b7ca-46fd-b8ce-810135a7c8db");
    private static readonly Guid B = Guid.Parse("542e538a-727d-4d44-95e5-9fe03bc9479b");
    private static readonly Guid C = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

    [Fact]
    public void ParseIds_ReadsGuidsBackToBackInOrder()
    {
        var raw = A.ToByteArray().Concat(B.ToByteArray()).ToArray();
        Assert.Equal([A, B], VirtualDesktops.ParseIds(raw));
    }

    [Fact]
    public void ParseIds_IgnoresATrailingPartialGuid()
    {
        var raw = A.ToByteArray().Concat(new byte[7]).ToArray();
        Assert.Equal([A], VirtualDesktops.ParseIds(raw));
    }

    [Fact]
    public void Describe_NumbersFromOne_NamesUnnamedLikeTaskView_MarksCurrent()
    {
        var names = new Dictionary<Guid, string> { [B] = "테스트" };
        var list = VirtualDesktops.Describe([A, B, C], names, current: B);

        Assert.Equal(new[] { 1, 2, 3 }, list.Select(d => d.Number));
        Assert.Equal(new[] { "Desktop 1", "테스트", "Desktop 3" }, list.Select(d => d.Name));
        Assert.Equal(new[] { false, true, false }, list.Select(d => d.IsCurrent));
    }

    [Theory]
    [InlineData("테스트", 2)]
    [InlineData("  maiin ", 1)]          // case and surrounding spaces ignored
    [InlineData("2", 2)]                 // 1-based number
    [InlineData("{542e538a-727d-4d44-95e5-9fe03bc9479b}", 2)]
    public void Find_ByNameNumberOrId(string query, int expected)
    {
        var list = VirtualDesktops.Describe([A, B], new Dictionary<Guid, string> { [A] = "Maiin", [B] = "테스트" }, A);
        Assert.Equal(expected, VirtualDesktops.Find(list, query)?.Number);
    }

    [Theory]
    [InlineData("")]
    [InlineData("3")]
    [InlineData("nowhere")]
    public void Find_UnknownIsNull(string query)
    {
        var list = VirtualDesktops.Describe([A, B], new Dictionary<Guid, string>(), A);
        Assert.Null(VirtualDesktops.Find(list, query));
    }

    [Fact]
    public void Find_PrefersANameThatLooksLikeANumber()
    {
        // A desktop literally named "2" wins over the second desktop.
        var list = VirtualDesktops.Describe([A, B], new Dictionary<Guid, string> { [A] = "2" }, A);
        Assert.Equal(1, VirtualDesktops.Find(list, "2")?.Number);
    }
}
