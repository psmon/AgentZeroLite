using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json.Nodes;
using Agent.Common.Cluster;
using Xunit;

namespace ZeroCommon.Tests.Cluster;

/// <summary>The cluster's rules that need no network: internal addresses only, the key, the wire, the wake call.</summary>
public class ClusterRulesTests
{
    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.0.3", true)]
    [InlineData("169.254.10.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("100.64.0.1", false)]   // carrier-grade NAT is not the person's LAN
    [InlineData("::1", false)]          // IPv6 is not used at all
    [InlineData("example.com", false)]
    [InlineData("", false)]
    public void Only_internal_IPv4_addresses_count(string address, bool expected)
        => Assert.Equal(expected, LanAddress.IsInternal(address));

    [Fact]
    public void A_new_key_is_three_groups_of_four_without_look_alikes()
    {
        var key = ClusterSettings.NewKey();
        Assert.Matches("^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$", key);
        Assert.NotEqual(key, ClusterSettings.NewKey());
    }

    [Fact]
    public void A_key_is_the_same_key_however_it_is_typed()
    {
        Assert.Equal(ClusterSettings.NormalizeKey("K7Q4-M2XD-AB3C"), ClusterSettings.NormalizeKey("k7q4 m2xd ab3c"));
        Assert.Equal(ClusterProof.Sign("K7Q4-M2XD-AB3C", "x"), ClusterProof.Sign("k7q4m2xdab3c", "x"));
        Assert.NotEqual(ClusterProof.Sign("K7Q4-M2XD-AB3C", "x"), ClusterProof.Sign("K7Q4-M2XD-AB3D", "x"));
    }

    [Theory]
    [InlineData("192.168.0.3", "192.168.0.3", 25520)]
    [InlineData("192.168.0.3:26000", "192.168.0.3", 26000)]
    [InlineData(" 10.0.0.7:25520 ", "10.0.0.7", 25520)]
    public void A_server_field_is_a_host_and_an_optional_port(string text, string host, int port)
    {
        Assert.True(ClusterSettings.TryParseServer(text, 25520, out var h, out var p));
        Assert.Equal(host, h);
        Assert.Equal(port, p);
    }

    [Fact]
    public void A_client_needs_a_key_and_an_internal_server()
    {
        var s = new ClusterSettings { ServerHost = "192.168.0.3" };
        Assert.Contains("key", s.Problem(ClusterMode.Client));
        s.ClusterKey = ClusterSettings.NewKey();
        Assert.Null(s.Problem(ClusterMode.Client));
        s.ServerHost = "8.8.8.8";
        Assert.Contains("not an internal-network address", s.Problem(ClusterMode.Client));
        s.ServerHost = "";
        Assert.Contains("no server address", s.Problem(ClusterMode.Client));
        Assert.Null(s.Problem(ClusterMode.Server));
        s.BindAddress = "203.0.113.5";
        Assert.Contains("not an internal-network address", s.Problem(ClusterMode.Server));
    }

    [Fact]
    public void Settings_keep_the_key_sealed_and_the_node_id_stable()
    {
        var path = Path.Combine(Path.GetTempPath(), "az-cluster-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var first = ClusterSettingsStore.Load(path);
            Assert.False(string.IsNullOrEmpty(first.NodeId));
            first.ClusterKey = "ABCD-EFGH-JKLM";
            first.Mode = ClusterMode.Client;
            ClusterSettingsStore.Save(first, path);
            var again = ClusterSettingsStore.Load(path);
            Assert.Equal(first.NodeId, again.NodeId);
            Assert.Equal("ABCD-EFGH-JKLM", again.ClusterKey);
            Assert.Equal(ClusterMode.Client, again.Mode);
            Assert.Contains("\"Client\"", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Every_cluster_message_round_trips_and_nothing_else_is_read()
    {
        object[] messages =
        [
            new ClusterHello("n1", "desk", "windows", "1.0", 25522, "p"),
            new ClusterWelcome("s1", "server", "p"),
            new ClusterRejected("wrong cluster key"),
            new ClusterBye("n1", "stopped"),
            new ClusterCommand(7, ClusterCommandKinds.Send, "uid", "echo 안녕", "m"),
            new ClusterReply(7, true, null, "{\"a\":1}"),
        ];
        foreach (var m in messages)
        {
            var (manifest, bytes) = ClusterWireSerializer.Encode(m);
            Assert.Equal(m, ClusterWireSerializer.Decode(bytes, manifest));
        }
        Assert.Throws<SerializationException>(() =>
            ClusterWireSerializer.Decode("{}"u8.ToArray(), "System.Diagnostics.Process, System.Diagnostics.Process"));
    }

    // ── wake ──

    private const string Key = "ABCD-EFGH-JKLM";

    private static byte[] WakeDatagram(string key, string node, string host = "192.168.0.3", int port = 25520,
        DateTimeOffset? ts = null, string nonce = "0123456789AB")
    {
        var body = new JsonObject
        {
            ["v"] = 1, ["t"] = "wake", ["node"] = node, ["server"] = "server", ["host"] = host, ["port"] = port,
            ["ts"] = (ts ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds(), ["nonce"] = nonce,
        }.ToJsonString();
        return Encoding.UTF8.GetBytes(new JsonObject { ["body"] = body, ["mac"] = ClusterProof.Wake(key, body) }.ToJsonString());
    }

    [Fact]
    public void A_wake_call_signed_for_this_node_wakes_it_once()
    {
        var seen = new WakeReplayGuard();
        var now = DateTimeOffset.UtcNow;
        var call = LanBeacon.ReadWake(WakeDatagram(Key, "n1"), Key, "n1", now, seen);
        Assert.Equal(new WakeCall("server", "192.168.0.3", 25520), call);
        Assert.Null(LanBeacon.ReadWake(WakeDatagram(Key, "n1"), Key, "n1", now, seen));   // the same nonce again: a replay
        Assert.NotNull(LanBeacon.ReadWake(WakeDatagram(Key, "*", nonce: "FFFFFFFFFFFF"), Key, "n1", now, seen));
    }

    [Fact]
    public void A_wake_call_that_fails_any_check_is_ignored()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Null(LanBeacon.ReadWake(WakeDatagram("ZZZZ-ZZZZ-ZZZZ", "n1"), Key, "n1", now, new()));            // other key
        Assert.Null(LanBeacon.ReadWake(WakeDatagram(Key, "n2"), Key, "n1", now, new()));                         // other node
        Assert.Null(LanBeacon.ReadWake(WakeDatagram(Key, "n1", ts: now.AddMinutes(-10)), Key, "n1", now, new())); // old
        Assert.Null(LanBeacon.ReadWake(WakeDatagram(Key, "n1", host: "203.0.113.5"), Key, "n1", now, new()));    // external
        Assert.Null(LanBeacon.ReadWake("not json"u8.ToArray(), Key, "n1", now, new()));

        // A body changed after signing.
        var good = JsonNode.Parse(WakeDatagram(Key, "n1"))!.AsObject();
        good["body"] = good["body"]!.GetValue<string>().Replace("192.168.0.3", "192.168.0.66");
        Assert.Null(LanBeacon.ReadWake(Encoding.UTF8.GetBytes(good.ToJsonString()), Key, "n1", now, new()));
    }

    [Fact]
    public async Task A_server_answers_a_probe_with_its_address()
    {
        var port = FreeUdpPort();
        using var cts = new CancellationTokenSource();
        _ = LanBeacon.ServeDiscoveryAsync(port, System.Net.IPAddress.Loopback, () => new DiscoveredServer("desk-server", "s1", "127.0.0.1", 25520), cts.Token);
        try
        {
            var found = await LanBeacon.DiscoverAsync(port, TimeSpan.FromSeconds(1.5));
            var server = Assert.Single(found, s => s.NodeId == "s1");
            Assert.Equal("desk-server", server.Name);
            Assert.Equal("127.0.0.1", server.Endpoint);
        }
        finally { cts.Cancel(); }
    }

    internal static int FreeUdpPort()
    {
        using var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)u.Client.LocalEndPoint!).Port;
    }

    internal static int FreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
