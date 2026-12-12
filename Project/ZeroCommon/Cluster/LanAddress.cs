using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Agent.Common.Cluster;

/// <summary>One internal IPv4 address of this machine, with the broadcast address of its subnet.</summary>
public sealed record LanInterface(string Name, IPAddress Address, IPAddress Broadcast, bool HasGateway);

/// <summary>
/// The cluster's network rule: <b>internal networks only</b> (operator, 2026-12-12 — external networks come after the
/// feature is stable, and are a security question first). Every address the cluster binds, joins, answers or wakes
/// must be one of these: RFC 1918 (10/8, 172.16/12, 192.168/16), link-local 169.254/16, loopback 127/8 (one machine,
/// tests). IPv6 is not used: the beacon is an IPv4 broadcast and a LAN-only check on IPv6 would be a different rule.
/// </summary>
public static class LanAddress
{
    public static bool IsInternal(string? text)
        => IPAddress.TryParse((text ?? "").Trim(), out var ip) && IsInternal(ip);

    public static bool IsInternal(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10
               || (b[0] == 172 && b[1] is >= 16 and <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 169 && b[1] == 254)
               || b[0] == 127;
    }

    /// <summary>This machine's internal IPv4 addresses on interfaces that are up (loopback left out), best first.</summary>
    public static IReadOnlyList<LanInterface> Interfaces()
    {
        var found = new List<LanInterface>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                IPInterfaceProperties props;
                try { props = nic.GetIPProperties(); } catch { continue; }
                var hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                 && !g.Address.Equals(IPAddress.Any));
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (!IsInternal(ua.Address) || IPAddress.IsLoopback(ua.Address)) continue;
                    found.Add(new LanInterface(nic.Name, ua.Address, BroadcastOf(ua.Address, ua.IPv4Mask), hasGateway));
                }
            }
        }
        catch { /* no interfaces readable: the caller falls back to loopback */ }
        // An interface with a gateway is the network people mean; link-local (169.254) only when nothing else is up.
        return found.OrderByDescending(i => i.HasGateway)
            .ThenBy(i => i.Address.GetAddressBytes()[0] == 169 ? 1 : 0)
            .ToList();
    }

    /// <summary>The address a server binds when the person picked none.</summary>
    public static IPAddress DefaultBind() => Interfaces().FirstOrDefault()?.Address ?? IPAddress.Loopback;

    /// <summary>
    /// The local address that routes to <paramref name="remote"/> — a connected UDP socket picks it, no packet is sent.
    /// A client binds it, so the server can reach it back on the same network.
    /// </summary>
    public static IPAddress LocalFor(IPAddress remote)
    {
        if (IPAddress.IsLoopback(remote)) return IPAddress.Loopback;
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(new IPEndPoint(remote, 9));
            if (probe.LocalEndPoint is IPEndPoint local && IsInternal(local.Address)) return local.Address;
        }
        catch { }
        return DefaultBind();
    }

    /// <summary>The broadcast addresses to send a probe or wake call to: each subnet's, and the limited one.</summary>
    public static IReadOnlyList<IPAddress> BroadcastTargets()
    {
        var list = Interfaces().Select(i => i.Broadcast).Distinct().ToList();
        list.Add(IPAddress.Broadcast);
        return list;
    }

    private static IPAddress BroadcastOf(IPAddress address, IPAddress? mask)
    {
        if (mask is null) return IPAddress.Broadcast;
        var a = address.GetAddressBytes();
        var m = mask.GetAddressBytes();
        if (m.Length != 4) return IPAddress.Broadcast;
        var b = new byte[4];
        for (var i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
        return new IPAddress(b);
    }
}
