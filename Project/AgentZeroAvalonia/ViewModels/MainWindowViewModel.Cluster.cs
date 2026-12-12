using Agent.Common;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// AgentZero Cluster's wiring — compiled only when <c>IncludeCluster</c> is true (every edition but the Mac App Store's). The node
/// sees this window's tabs through <see cref="GuiChatTerminals"/>, the same adapter the Discord gateway uses; as a
/// client, being admitted turns the window into its mini form (<see cref="MainWindowViewModel.ClusterMini"/>).
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The Cluster page; null only if it could not be built.</summary>
    public ClusterViewModel? Cluster { get; private set; }

    partial void InitCluster()
    {
        try
        {
            Cluster = new ClusterViewModel(new GuiChatTerminals(this));
            Cluster.MiniChanged += (mini, text) =>
            {
                ClusterMiniText = text;
                ClusterMini = mini;
            };
            Cluster.DrivenBy += note => ClusterMiniActivity = $"{DateTime.Now:HH:mm:ss}  {note}";
            RemoteSpace.Attach(Cluster.Node);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("[Cluster] page init failed", ex);
        }
    }

    partial void ClusterPageShown(bool visible) => Cluster?.PageShown(visible);

    partial void ClusterLeave() => _ = Cluster?.LeaveCommand.ExecuteAsync(null);

    /// <summary><c>-cli cluster …</c>.</summary>
    public Task<string> ClusterCommandAsync(string verb, string node, string uid, string arg)
    {
        if (Cluster is null) return Task.FromResult(CliIpcError("the Cluster page failed to start — see the app log"));
        if (verb == "open")
        {
            if (!ClusterMini) Page = AppPage.Cluster;
            verb = "status";
        }
        return Cluster.CliCommandAsync(verb, node, uid, arg);
    }

#if !CHAT_GATEWAY
    private static string CliIpcError(string message) => Agent.Common.Platform.CliIpcProtocol.ErrorJson(message);
#endif
}
