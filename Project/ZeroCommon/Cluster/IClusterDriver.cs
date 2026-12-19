namespace Agent.Common.Cluster;

/// <summary>
/// What a server offers to drive its clients — <see cref="ClusterNode"/> in the app, a fake in tests. The Discord
/// gateway's <see cref="Chat.ClusterChatTerminals"/> sees the clients' tabs through it.
/// </summary>
public interface IClusterDriver
{
    /// <summary>A server that is serving now — the only time there are clients to drive.</summary>
    bool IsServing { get; }

    /// <summary>The clients the server knows (connected, pending, unreachable).</summary>
    Task<IReadOnlyList<ClusterNodeView>> NodesAsync();

    /// <summary>One command to a connected client.</summary>
    Task<ClusterReply> AskAsync(string nodeId, string kind, string uid = "", string arg = "", TimeSpan? timeout = null);
}
