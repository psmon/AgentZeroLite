using System.Text.Json;
using Agent.Common.Module;
using Agent.Common.Services;
using Xunit;

namespace ZeroCommon.Tests;

/// <summary>
/// A tab's own id (<see cref="ITerminalTabIdentity"/>) survives what positions, titles and row ids do
/// not — every save rewrites the rows — so a chat thread bound to a terminal still finds it.
/// </summary>
public class TerminalTabUidTests
{
    [Fact]
    public void New_ids_are_32_hex_digits_and_distinct()
    {
        var a = TerminalTabUid.New();
        var b = TerminalTabUid.New();
        Assert.Matches("^[0-9a-f]{32}$", a);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void A_tab_with_its_own_id_is_saved_with_it()
        => Assert.Equal("own", CliWorkspacePersistence.UidFor(new IdTab("own"), stored: "older"));

    [Fact]
    public void A_host_without_ids_keeps_the_stored_one()
        // The WPF host's tabs know no id: re-saving them must not mint new ones, or a binding to the
        // tab would be lost the first time that host saved.
        => Assert.Equal("kept", CliWorkspacePersistence.UidFor(new PlainTab(), stored: "kept"));

    [Fact]
    public void A_tab_with_nothing_stored_gets_a_new_id()
    {
        Assert.Matches("^[0-9a-f]{32}$", CliWorkspacePersistence.UidFor(new PlainTab(), stored: null));
        Assert.Matches("^[0-9a-f]{32}$", CliWorkspacePersistence.UidFor(new IdTab(""), stored: " "));
    }

    [Fact]
    public void Terminal_list_carries_the_uid_of_tabs_that_have_one()
    {
        var json = TerminalCatalogJson.BuildTerminalListJson([new Group(new IdTab("abc"), new PlainTab())]);
        var tabs = JsonDocument.Parse(json).RootElement.GetProperty("groups")[0].GetProperty("tabs");
        Assert.Equal("abc", tabs[0].GetProperty("uid").GetString());
        Assert.False(tabs[1].TryGetProperty("uid", out _));
    }

    private class PlainTab : IConsoleTabInfo
    {
        public string Title => "CMD";
        public int CliDefinitionId => 1;
        public ITerminalSession? Session => null;
        public bool IsTerminalStarted => false;
    }

    private sealed class IdTab(string uid) : PlainTab, ITerminalTabIdentity
    {
        public string Uid { get; } = uid;
    }

    private sealed class Group(params IConsoleTabInfo[] tabs) : ICliGroupInfo
    {
        public string DirectoryPath => @"C:\ws";
        public string DisplayName => "ws";
        public IReadOnlyList<IConsoleTabInfo> TabsView { get; } = tabs;
        public int ActiveTabIndex => 0;
        public string? DockLayoutJson => null;
    }
}
