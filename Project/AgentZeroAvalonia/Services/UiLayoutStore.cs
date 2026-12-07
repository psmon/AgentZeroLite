using System.Text.Json;
using Agent.Common.Platform;

namespace AgentZeroAvalonia.Services;

/// <summary>
/// Sizes the person dragged in the main window: the workspace sidebar's width and how its height is
/// shared between the workspace list and the sessions below it. One small JSON file in the data
/// profile (<c>ui-layout.json</c>), read once and written on a drag's release — a size is a
/// preference of this machine's screen, not workspace data, so it stays out of the database.
/// </summary>
public sealed class UiLayout
{
    public const double DefaultSidebarWidth = 220;
    public const double MinSidebarWidth = 170;
    public const double MaxSidebarWidth = 520;

    /// <summary>The share of the sidebar's height the workspace list gets (3 : 2, as it looked before it could move).</summary>
    public const double DefaultWorkspaceShare = 0.6;
    public const double MinWorkspaceShare = 0.15;
    public const double MaxWorkspaceShare = 0.85;

    public double SidebarWidth { get; set; } = DefaultSidebarWidth;
    public double WorkspaceShare { get; set; } = DefaultWorkspaceShare;

    /// <summary>Brings any stored value (hand-edited, or from a much larger screen) back into range.</summary>
    public UiLayout Clamped() => new()
    {
        SidebarWidth = double.IsFinite(SidebarWidth) ? Math.Clamp(SidebarWidth, MinSidebarWidth, MaxSidebarWidth) : DefaultSidebarWidth,
        WorkspaceShare = double.IsFinite(WorkspaceShare) ? Math.Clamp(WorkspaceShare, MinWorkspaceShare, MaxWorkspaceShare) : DefaultWorkspaceShare,
    };
}

public static class UiLayoutStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static string FilePath => AppPaths.File("ui-layout.json");

    public static UiLayout Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return (JsonSerializer.Deserialize<UiLayout>(File.ReadAllText(FilePath), Json) ?? new UiLayout()).Clamped();
        }
        catch { /* unreadable → defaults; the next drag rewrites it */ }
        return new UiLayout();
    }

    public static void Save(UiLayout layout)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(layout.Clamped(), Json));
        }
        catch { /* a size that is not remembered is not worth an error */ }
    }
}
