using Agent.Common.Agents;
using Agent.Common.Data;
using Agent.Common.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Agent.Common.Module;

public sealed record WindowStateSnapshot(
    double Left,
    double Top,
    double Width,
    double Height,
    bool IsMaximized,
    int LastActiveGroupIndex,
    int LastActiveTabIndex,
    bool IsBotDocked,
    bool IsSidebarCollapsed);

public sealed record CliDefinitionSnapshot(
    int Id,
    string Name,
    string ExePath,
    string? Arguments,
    bool IsRemote = false,
    string? SshHost = null,
    string? SshUser = null,
    string? SshAuthMethod = null,
    string? SshKeyPath = null,
    string? EncryptedPassword = null,
    bool ReducedMotion = false);

public sealed record CliTabSnapshot(
    string Title,
    int CliDefinitionId,
    string ExePath,
    string? Arguments,
    bool IsRemote = false,
    string? SshHost = null,
    string? SshUser = null,
    string? SshAuthMethod = null,
    string? SshKeyPath = null,
    string? EncryptedPassword = null,
    bool ReducedMotion = false,
    string? AgentSessions = null,
    string? Uid = null);

public sealed record CliGroupSnapshot(
    string DirectoryPath,
    string DisplayName,
    IReadOnlyList<CliTabSnapshot> Tabs,
    int ActiveTabIndex = 0,
    string? DockLayoutJson = null);

public static class CliWorkspacePersistence
{
    public static WindowStateSnapshot? LoadWindowState()
    {
        using var db = new AppDbContext();
        var state = db.AppWindowStates.Find(1);
        return state is null
            ? null
            : new WindowStateSnapshot(
                state.Left,
                state.Top,
                state.Width,
                state.Height,
                state.IsMaximized,
                state.LastActiveGroupIndex,
                state.LastActiveTabIndex,
                state.IsBotDocked,
                state.IsSidebarCollapsed);
    }

    public static void SaveWindowState(
        double left,
        double top,
        double width,
        double height,
        bool isMaximized,
        int lastActiveGroupIndex,
        int lastActiveTabIndex,
        bool isBotDocked,
        bool isSidebarCollapsed)
    {
        using var db = new AppDbContext();
        var state = db.AppWindowStates.Find(1) ?? new AppWindowState();
        state.Left = left;
        state.Top = top;
        state.Width = width;
        state.Height = height;
        state.IsMaximized = isMaximized;
        state.LastActiveGroupIndex = lastActiveGroupIndex;
        state.LastActiveTabIndex = lastActiveTabIndex;
        state.IsBotDocked = isBotDocked;
        state.IsSidebarCollapsed = isSidebarCollapsed;

        if (db.AppWindowStates.Any(row => row.Id == 1))
            db.AppWindowStates.Update(state);
        else
            db.AppWindowStates.Add(state);

        db.SaveChanges();
    }

    /// <summary>
    /// Writes only <see cref="AppWindowState.IsBotDocked"/> (M0041).
    /// </summary>
    /// <remarks>
    /// Both GUI hosts share this row, and <see cref="SaveWindowState"/> writes all nine
    /// columns. A host that wants to remember where its bot is must not stamp its own
    /// geometry over the other host's — that is how the WPF window ends up jumping to the
    /// Avalonia window's position on its next launch. Hence one column, read-modify-write.
    /// </remarks>
    public static void SaveBotDocked(bool isBotDocked)
    {
        using var db = new AppDbContext();
        var state = db.AppWindowStates.Find(1);
        if (state is null)
        {
            db.AppWindowStates.Add(new AppWindowState { IsBotDocked = isBotDocked });
        }
        else
        {
            if (state.IsBotDocked == isBotDocked) return;
            state.IsBotDocked = isBotDocked;
            db.AppWindowStates.Update(state);
        }

        db.SaveChanges();
    }

    /// <summary>
    /// Replaces the stored workspaces and tabs with <paramref name="groups"/> — all of it or none.
    /// </summary>
    /// <remarks>
    /// The delete and the inserts run in one transaction. Measured (2026-11-09): the delete was
    /// its own committed SaveChanges, a CLI process held the database for a moment, the next
    /// insert failed with "SQLite Error 5: database is locked", and the profile came back with
    /// no workspaces at all — ten workspaces and fourteen tabs gone. A failed save now leaves the
    /// previous rows exactly as they were.
    /// </remarks>
    public static void SaveCliGroups(IReadOnlyList<ICliGroupInfo> groups)
    {
        using var db = new AppDbContext();
        using var transaction = db.Database.BeginTransaction();

        // A host whose tabs keep no session memory (IAgentSessionMemory) or own id
        // (ITerminalTabIdentity) must not erase the one another host recorded: its tab keeps the
        // stored value while it is still the same tab (same workspace, position, title and definition).
        var previous = db.CliTabs
            .Where(tab => tab.AgentSessions != null || tab.Uid != null)
            .Select(tab => new { tab.Group.DirectoryPath, tab.SortOrder, tab.Title, tab.CliDefinitionId, tab.AgentSessions, tab.Uid })
            .ToList();

        db.CliTabs.RemoveRange(db.CliTabs);
        db.CliGroups.RemoveRange(db.CliGroups);
        db.SaveChanges();

        for (int groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            var group = groups[groupIndex];
            var dbGroup = new CliGroup
            {
                DirectoryPath = group.DirectoryPath,
                DisplayName = group.DisplayName,
                SortOrder = groupIndex,
                ActiveTabIndex = group.ActiveTabIndex,
                LayoutJson = group.DockLayoutJson,
            };

            db.CliGroups.Add(dbGroup);
            db.SaveChanges();

            for (int tabIndex = 0; tabIndex < group.TabsView.Count; tabIndex++)
            {
                var tab = group.TabsView[tabIndex];
                var definitionId = tab.CliDefinitionId > 0 ? tab.CliDefinitionId : 1;
                var stored = previous.FirstOrDefault(p => p.SortOrder == tabIndex && p.Title == tab.Title
                    && p.CliDefinitionId == definitionId
                    && string.Equals(p.DirectoryPath, group.DirectoryPath, StringComparison.OrdinalIgnoreCase));
                var sessions = tab is IAgentSessionMemory memory ? memory.AgentSessions : stored?.AgentSessions;
                var uid = UidFor(tab, stored?.Uid);
                db.CliTabs.Add(new CliTab
                {
                    GroupId = dbGroup.Id,
                    Title = tab.Title,
                    CliDefinitionId = definitionId,
                    SortOrder = tabIndex,
                    AgentSessions = sessions,
                    Uid = uid,
                });
            }
        }

        db.SaveChanges();
        transaction.Commit();
    }

    /// <summary>
    /// The id a tab is saved with: its own (<see cref="ITerminalTabIdentity"/>), else the one its stored row
    /// had — a host that does not know ids must not hand every tab a new one on each save, or a thread
    /// bound to it would lose it the first time that host saved — else a new one.
    /// </summary>
    public static string UidFor(IConsoleTabInfo tab, string? stored)
        => tab is ITerminalTabIdentity identity && !string.IsNullOrWhiteSpace(identity.Uid) ? identity.Uid
            : !string.IsNullOrWhiteSpace(stored) ? stored
            : TerminalTabUid.New();

    public static IReadOnlyList<CliGroupSnapshot> LoadCliGroups()
    {
        using var db = new AppDbContext();
        return db.CliGroups
            .Include(group => group.Tabs)
            .ThenInclude(tab => tab.CliDefinition)
            .OrderBy(group => group.SortOrder)
            .Select(group => new CliGroupSnapshot(
                group.DirectoryPath,
                group.DisplayName,
                group.Tabs
                    .OrderBy(tab => tab.SortOrder)
                    .Select(tab => new CliTabSnapshot(
                        tab.Title,
                        tab.CliDefinitionId,
                        tab.CliDefinition.ExePath,
                        tab.CliDefinition.Arguments,
                        tab.CliDefinition.IsRemote,
                        tab.CliDefinition.SshHost,
                        tab.CliDefinition.SshUser,
                        tab.CliDefinition.SshAuthMethod,
                        tab.CliDefinition.SshKeyPath,
                        tab.CliDefinition.EncryptedPassword,
                        tab.CliDefinition.ReducedMotion,
                        tab.AgentSessions,
                        tab.Uid))
                    .ToList(),
                group.ActiveTabIndex,
                group.LayoutJson))
            .ToList();
    }

    public static IReadOnlyList<CliDefinitionSnapshot> LoadCliDefinitions()
    {
        using var db = new AppDbContext();
        return db.CliDefinitions
            .OrderBy(definition => definition.SortOrder)
            .Select(definition => new CliDefinitionSnapshot(
                definition.Id,
                definition.Name,
                definition.ExePath,
                definition.Arguments,
                definition.IsRemote,
                definition.SshHost,
                definition.SshUser,
                definition.SshAuthMethod,
                definition.SshKeyPath,
                definition.EncryptedPassword,
                definition.ReducedMotion))
            .ToList();
    }
}
