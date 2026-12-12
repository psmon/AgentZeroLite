using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Agent.Common.Cluster;

/// <summary>A server found on the LAN.</summary>
public sealed record DiscoveredServer(string Name, string NodeId, string Host, int Port)
{
    /// <summary>What goes in the client's server field.</summary>
    public string Endpoint => Port == ClusterSettings.DefaultServerPort ? Host : $"{Host}:{Port}";
}

/// <summary>A wake call that passed every check: join <see cref="Host"/>:<see cref="Port"/> again.</summary>
public sealed record WakeCall(string ServerName, string Host, int Port);

/// <summary>
/// The cluster's UDP side, internal network only: <b>discovery</b> (a client broadcasts "who is a server here?", a
/// server answers to the asker alone) and <b>wake</b> (a server calls a client whose retries paused). Discovery is
/// public — it says no more than a port scan would, and the welcome a client then checks is signed — so only wake is
/// signed: under the cluster key, with a time and a nonce, so a recorded call cannot be played back later.
/// Datagrams are small JSON objects read field by field; nothing is deserialized into a type the datagram names.
/// </summary>
public static class LanBeacon
{
    private const int MaxDatagram = 2048;
    private static readonly TimeSpan WakeMaxSkew = TimeSpan.FromMinutes(2);

    // ── discovery ──

    /// <summary>
    /// Answers probes on <paramref name="port"/> until <paramref name="ct"/> ends. Only askers with an internal
    /// address are answered. Throws if the port cannot be bound (another server on this machine).
    /// </summary>
    public static Task ServeDiscoveryAsync(int port, IPAddress bind, Func<DiscoveredServer> describe, CancellationToken ct)
    {
        var udp = Bind(bind, port);
        return Task.Run(async () =>
        {
            using (udp)
            {
                while (!ct.IsCancellationRequested)
                {
                    UdpReceiveResult got;
                    try { got = await udp.ReceiveAsync(ct); }
                    catch (OperationCanceledException) { break; }
                    catch (SocketException) { continue; }   // ICMP port unreachable from an earlier reply
                    if (!LanAddress.IsInternal(got.RemoteEndPoint.Address) || got.Buffer.Length > MaxDatagram) continue;
                    var probe = Parse(got.Buffer);
                    if (probe is null || Str(probe, "t") != "probe") continue;
                    var me = describe();
                    var reply = new JsonObject
                    {
                        ["v"] = 1, ["t"] = "server", ["name"] = me.Name, ["node"] = me.NodeId,
                        ["host"] = me.Host, ["port"] = me.Port, ["nonce"] = Str(probe, "nonce"),
                    };
                    try { await udp.SendAsync(Encoding.UTF8.GetBytes(reply.ToJsonString()), got.RemoteEndPoint, ct); }
                    catch (Exception) when (!ct.IsCancellationRequested) { }
                    catch (OperationCanceledException) { break; }
                }
            }
        }, CancellationToken.None);
    }

    /// <summary>Broadcasts a probe (every internal subnet, the limited broadcast, and this machine) and collects answers.</summary>
    public static async Task<IReadOnlyList<DiscoveredServer>> DiscoverAsync(int port, TimeSpan listenFor, CancellationToken ct = default)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        var probe = Encoding.UTF8.GetBytes(new JsonObject { ["v"] = 1, ["t"] = "probe", ["nonce"] = nonce }.ToJsonString());
        var targets = LanAddress.BroadcastTargets().Append(IPAddress.Loopback).Distinct();
        foreach (var target in targets)
        {
            try { await udp.SendAsync(probe, new IPEndPoint(target, port), ct); }
            catch (SocketException) { /* no route on that interface */ }
        }

        var found = new Dictionary<string, DiscoveredServer>();
        using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
        window.CancelAfter(listenFor);
        while (!window.IsCancellationRequested)
        {
            UdpReceiveResult got;
            try { got = await udp.ReceiveAsync(window.Token); }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { continue; }
            if (!LanAddress.IsInternal(got.RemoteEndPoint.Address) || got.Buffer.Length > MaxDatagram) continue;
            var reply = Parse(got.Buffer);
            if (reply is null || Str(reply, "t") != "server" || Str(reply, "nonce") != nonce) continue;
            var host = Str(reply, "host");
            // A server's own bind address is what a client must join; an answer naming an external one is dropped.
            if (!LanAddress.IsInternal(host)) continue;
            var server = new DiscoveredServer(Str(reply, "name"), Str(reply, "node"), host, Int(reply, "port"));
            if (server.Port is <= 0 or > 65535) continue;
            found[$"{server.NodeId}@{server.Host}:{server.Port}"] = server;
        }
        // The same server heard on loopback and on the LAN: keep the LAN address unless loopback is all there is.
        return found.Values
            .GroupBy(s => s.NodeId)
            .Select(g => g.OrderBy(s => IPAddress.TryParse(s.Host, out var ip) && IPAddress.IsLoopback(ip) ? 1 : 0).First())
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ── wake ──

    /// <summary>
    /// Sends a signed wake call for <paramref name="nodeId"/> to its last known address and to every internal
    /// broadcast address (its address may have changed). Returns how many datagrams went out.
    /// </summary>
    public static async Task<int> SendWakeAsync(string key, string nodeId, string serverName, string serverHost, int serverPort,
        string? knownHost, int wakePort, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["v"] = 1, ["t"] = "wake", ["node"] = nodeId, ["server"] = serverName, ["host"] = serverHost, ["port"] = serverPort,
            ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["nonce"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)),
        };
        var text = body.ToJsonString();
        var datagram = Encoding.UTF8.GetBytes(new JsonObject { ["body"] = text, ["mac"] = ClusterProof.Wake(key, text) }.ToJsonString());

        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        var targets = new List<IPAddress>();
        if (IPAddress.TryParse(knownHost, out var known) && LanAddress.IsInternal(known)) targets.Add(known);
        targets.AddRange(LanAddress.BroadcastTargets());
        var sent = 0;
        foreach (var target in targets.Distinct())
        {
            try { await udp.SendAsync(datagram, new IPEndPoint(target, wakePort), ct); sent++; }
            catch (SocketException) { }
        }
        return sent;
    }

    /// <summary>
    /// Listens on <paramref name="port"/> for wake calls addressed to <paramref name="nodeId"/> (or to every node,
    /// <c>*</c>) and signed with <paramref name="key"/>; <paramref name="onWake"/> gets each one that passes. Throws if
    /// the port cannot be bound.
    /// </summary>
    public static Task ListenForWakeAsync(int port, IPAddress bind, string key, string nodeId, Action<WakeCall> onWake, CancellationToken ct)
    {
        var udp = Bind(bind, port);
        var seen = new WakeReplayGuard();
        return Task.Run(async () =>
        {
            using (udp)
            {
                while (!ct.IsCancellationRequested)
                {
                    UdpReceiveResult got;
                    try { got = await udp.ReceiveAsync(ct); }
                    catch (OperationCanceledException) { break; }
                    catch (SocketException) { continue; }
                    if (!LanAddress.IsInternal(got.RemoteEndPoint.Address) || got.Buffer.Length > MaxDatagram) continue;
                    if (ReadWake(got.Buffer, key, nodeId, DateTimeOffset.UtcNow, seen) is { } call) onWake(call);
                }
            }
        }, CancellationToken.None);
    }

    /// <summary>The checks a wake datagram must pass, in order; null when any fails. Public for the tests.</summary>
    public static WakeCall? ReadWake(byte[] datagram, string key, string nodeId, DateTimeOffset now, WakeReplayGuard seen)
    {
        var outer = Parse(datagram);
        if (outer is null) return null;
        var text = Str(outer, "body");
        if (!ClusterProof.Matches(ClusterProof.Wake(key, text), Str(outer, "mac"))) return null;
        var body = Parse(Encoding.UTF8.GetBytes(text));
        if (body is null || Str(body, "t") != "wake") return null;
        var target = Str(body, "node");
        if (target != nodeId && target != "*") return null;
        var ts = DateTimeOffset.FromUnixTimeSeconds(Long(body, "ts"));
        if ((now - ts).Duration() > WakeMaxSkew) return null;
        if (!seen.FirstTime(Str(body, "nonce"), now)) return null;
        var host = Str(body, "host");
        var port = Int(body, "port");
        if (!LanAddress.IsInternal(host) || port is <= 0 or > 65535) return null;
        return new WakeCall(Str(body, "server"), host, port);
    }

    /// <summary>
    /// A node bound to loopback listens on loopback only (one machine, tests — and no firewall prompt); otherwise on
    /// every interface, since a broadcast is received only there.
    /// </summary>
    public static IPAddress UdpBindFor(IPAddress nodeBind) => IPAddress.IsLoopback(nodeBind) ? IPAddress.Loopback : IPAddress.Any;

    private static UdpClient Bind(IPAddress bind, int port)
    {
        var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        if (OperatingSystem.IsWindows())
        {
            // Without this a reply to a client that has gone ends the next ReceiveAsync with WSAECONNRESET.
            const int SIO_UDP_CONNRESET = -1744830452;
            try { udp.Client.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null); } catch { }
        }
        udp.Client.Bind(new IPEndPoint(bind, port));
        return udp;
    }

    private static JsonObject? Parse(byte[] bytes)
    {
        try { return JsonNode.Parse(bytes) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string Str(JsonObject o, string name)
        => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static int Int(JsonObject o, string name)
        => o[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    private static long Long(JsonObject o, string name)
        => o[name] is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0;
}

/// <summary>Remembers the nonces of recent wake calls, so one heard twice (or recorded and replayed) counts once.</summary>
public sealed class WakeReplayGuard
{
    private readonly Dictionary<string, DateTimeOffset> _seen = new();

    public bool FirstTime(string nonce, DateTimeOffset now)
    {
        if (nonce.Length < 8) return false;
        lock (_seen)
        {
            foreach (var old in _seen.Where(kv => now - kv.Value > TimeSpan.FromMinutes(5)).Select(kv => kv.Key).ToList())
                _seen.Remove(old);
            return _seen.TryAdd(nonce, now);
        }
    }
}
