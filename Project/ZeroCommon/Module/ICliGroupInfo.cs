namespace Agent.Common.Module;

public interface IConsoleTabInfo
{
    string Title { get; }
    int CliDefinitionId { get; }

    /// <summary>The live session once the terminal has started, else null (M0033: lifted
    /// into the contract so <see cref="TerminalCatalogJson"/> can answer <c>terminal-list</c>
    /// for any host; the WPF tab already had both members).</summary>
    Agent.Common.Services.ITerminalSession? Session { get; }

    bool IsTerminalStarted { get; }
}

/// <summary>
/// A tab's own id — the one name for a terminal that survives what the others do not. Its
/// position moves when a tab before it closes, its title is renamed, and the database row is
/// written anew on every save (<see cref="CliWorkspacePersistence.SaveCliGroups"/> replaces
/// all rows), so none of those can stand for "this terminal" in something kept outside the
/// app — a Discord thread bound to a tab, for one. Hosts that do not implement it keep the id
/// the stored row already had.
/// </summary>
public interface ITerminalTabIdentity
{
    string Uid { get; }
}

public static class TerminalTabUid
{
    /// <summary>A new id: 32 lower-case hex digits.</summary>
    public static string New() => Guid.NewGuid().ToString("N");
}

public interface ICliGroupInfo
{
    string DirectoryPath { get; }
    string DisplayName { get; }
    IReadOnlyList<IConsoleTabInfo> TabsView { get; }

    /// <summary>Which tab this workspace was last on — persisted so returning to the
    /// workspace starts that terminal rather than the first one.</summary>
    int ActiveTabIndex { get; }

    /// <summary>How this workspace's tabs were split, serialised for storage, or
    /// null while it is unsplit. Persisted so the arrangement outlives a restart
    /// and not just a workspace switch.</summary>
    string? DockLayoutJson { get; }
}
