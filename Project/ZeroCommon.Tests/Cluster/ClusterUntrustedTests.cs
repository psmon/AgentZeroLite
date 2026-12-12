using Agent.Common.Cluster;
using Akka.Actor;
using Xunit;

namespace ZeroCommon.Tests.Cluster;

/// <summary>
/// The cluster's actor system runs Akka.Remote in untrusted mode: a peer reaches only the two cluster actors (and
/// Akka.Cluster's own), never another actor by selection — and cannot deploy one here.
/// </summary>
[Trait("Category", "Network")]
public class ClusterUntrustedTests
{
    private sealed class Echo : ReceiveActor
    {
        public Echo() => ReceiveAny(_ => { });
    }

    [Fact]
    public void The_cluster_config_is_untrusted()
    {
        var c = ClusterHocon.Build("127.0.0.1", 0, ClusterHocon.SeedAddress("127.0.0.1", 1), ClusterHocon.ClientRole, null);
        Assert.True(c.GetBoolean("akka.remote.untrusted-mode"));
        Assert.Contains("/user/" + ClusterHocon.ServerActorName, c.GetStringList("akka.remote.trusted-selection-paths"));
    }

    [Fact]
    public async Task A_peer_reaches_a_trusted_actor_but_not_any_other()
    {
        var port = ClusterRulesTests.FreeTcpPort();
        var seed = ClusterHocon.SeedAddress("127.0.0.1", port);
        using var server = ActorSystem.Create(ClusterHocon.SystemName, ClusterHocon.Build("127.0.0.1", port, seed, ClusterHocon.ServerRole, null));
        using var peer = ActorSystem.Create(ClusterHocon.SystemName, ClusterHocon.Build("127.0.0.1", 0, seed, ClusterHocon.ClientRole, null));
        server.ActorOf(Props.Create(() => new Echo()), ClusterHocon.ServerActorName);
        server.ActorOf(Props.Create(() => new Echo()), "not-for-peers");

        var trusted = await peer.ActorSelection($"{seed}/user/{ClusterHocon.ServerActorName}")
            .Ask<ActorIdentity>(new Identify(1), TimeSpan.FromSeconds(10));
        Assert.NotNull(trusted.Subject);

        await Assert.ThrowsAsync<AskTimeoutException>(() => peer.ActorSelection($"{seed}/user/not-for-peers")
            .Ask<ActorIdentity>(new Identify(2), TimeSpan.FromSeconds(3)));

        await Task.WhenAll(CoordinatedShutdown.Get(peer).Run(CoordinatedShutdown.ClrExitReason.Instance),
            CoordinatedShutdown.Get(server).Run(CoordinatedShutdown.ClrExitReason.Instance));
    }
}
