using System.Globalization;
using Akka.Configuration;

namespace Agent.Common.Cluster;

/// <summary>
/// The cluster's actor system configuration. A separate actor system from the app's own (<c>AgentZero</c>, local, with
/// the UI dispatcher): a cluster node that left or was downed cannot join again in the same system, so every join
/// attempt is a new one, and stopping the cluster must never touch the terminals' actors.
/// </summary>
public static class ClusterHocon
{
    public const string SystemName = "AgentZeroCluster";
    public const string ServerRole = "server";
    public const string ClientRole = "client";
    public const string ServerActorName = "cluster-server";
    public const string ClientActorName = "cluster-client";

    /// <summary>The address every client joins: the server is the only seed.</summary>
    public static string SeedAddress(string host, int port) => $"akka.tcp://{SystemName}@{host}:{port}";

    /// <param name="bindHost">An internal address of this machine (checked by the caller).</param>
    /// <param name="port">The server's fixed port, or 0 for a client.</param>
    /// <param name="seed">The server's address (itself, for the server).</param>
    /// <param name="giveUpAfter">A client: stop the join attempt after this long (null: never — the server).</param>
    public static Config Build(string bindHost, int port, string seed, string role, TimeSpan? giveUpAfter)
    {
        var giveUp = giveUpAfter is { } g
            ? $"{Math.Max(5, (int)Math.Ceiling(g.TotalSeconds)).ToString(CultureInfo.InvariantCulture)}s"
            : "off";
        return ConfigurationFactory.ParseString($$"""
            akka {
                loglevel = INFO
                stdout-loglevel = WARNING
                log-dead-letters = 0
                log-dead-letters-during-shutdown = off
                actor {
                    provider = cluster
                    serializers {
                        agentzero-cluster = "Agent.Common.Cluster.ClusterWireSerializer, Agent.Common"
                        json = "Agent.Common.Cluster.RefusingJsonSerializer, Agent.Common"
                    }
                    serialization-bindings {
                        "Agent.Common.Cluster.IClusterWire, Agent.Common" = agentzero-cluster
                    }
                }
                remote {
                    log-remote-lifecycle-events = off
                    # A peer on the LAN may not deploy actors here (DaemonMsgCreate names a type to build), send
                    # PossiblyHarmful system messages, or select actors other than these: the two cluster actors and
                    # what Akka.Cluster itself selects across nodes.
                    untrusted-mode = on
                    trusted-selection-paths = [
                        "/user/{{ServerActorName}}",
                        "/user/{{ClientActorName}}",
                        "/system/cluster/core/daemon",
                        "/system/cluster/heartbeatReceiver",
                        "/system/cluster/core/daemon/heartbeatSender",
                        "/system/cluster/core/daemon/crossDcHeartbeatSender"
                    ]
                    dot-netty.tcp {
                        hostname = "{{bindHost}}"
                        port = {{port}}
                    }
                }
                cluster {
                    seed-nodes = ["{{seed}}"]
                    roles = ["{{role}}"]
                    seed-node-timeout = 5s
                    retry-unsuccessful-join-after = 5s
                    shutdown-after-unsuccessful-join-seed-nodes = {{giveUp}}
                    log-info = off
                    run-coordinated-shutdown-when-down = on
                    # The server is the authority: a side with no server downs itself (a client that lost its server
                    # leaves and starts over), the server downs a client it cannot reach.
                    downing-provider-class = "Akka.Cluster.SBR.SplitBrainResolverProvider, Akka.Cluster"
                    split-brain-resolver {
                        active-strategy = static-quorum
                        stable-after = 10s
                        static-quorum {
                            quorum-size = 1
                            role = "{{ServerRole}}"
                        }
                    }
                }
                coordinated-shutdown {
                    default-phase-timeout = 3s
                    terminate-actor-system = on
                    exit-clr = off
                    run-by-clr-shutdown-hook = off
                }
            }
            """);
    }
}
