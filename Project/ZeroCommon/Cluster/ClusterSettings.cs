using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Agent.Common.Platform;
using Agent.Common.Security;

namespace Agent.Common.Cluster;

/// <summary>What this AgentZero is in the cluster.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClusterMode
{
    /// <summary>Not part of a cluster (the default).</summary>
    Off,

    /// <summary>The controller and the only seed: other AgentZeros join it, it sees and drives their terminals.</summary>
    Server,

    /// <summary>Joins a server; once admitted the window turns into its mini form and is driven by the server.</summary>
    Client,
}

/// <summary>
/// AgentZero Cluster as the person set it up — <c>cluster-settings.json</c>. Internal network only: every address
/// here must pass <see cref="LanAddress.IsInternal"/>, and nothing starts until the person picks a mode.
/// </summary>
public sealed class ClusterSettings
{
    public const int DefaultServerPort = 25520;
    public const int DefaultDiscoveryPort = 25521;
    public const int DefaultWakePort = 25522;

    public ClusterMode Mode { get; set; } = ClusterMode.Off;

    /// <summary>Start the chosen mode when the app opens.</summary>
    public bool AutoStart { get; set; }

    /// <summary>This installation's id — stable across restarts, so the server knows a node it is asked to wake.</summary>
    public string NodeId { get; set; } = "";

    /// <summary>The name the other side shows. Empty = the machine name.</summary>
    public string NodeName { get; set; } = "";

    /// <summary>The LAN address to bind. Empty = picked (the server: the first internal IPv4; a client: the one that routes to the server).</summary>
    public string BindAddress { get; set; } = "";

    /// <summary>The server's Akka port (TCP) — fixed, because it is the seed every client names.</summary>
    public int ServerPort { get; set; } = DefaultServerPort;

    /// <summary>UDP: the server answers "who is a server here?" on it.</summary>
    public int DiscoveryPort { get; set; } = DefaultDiscoveryPort;

    /// <summary>UDP: a paused client listens on it for the server's wake call.</summary>
    public int WakePort { get; set; } = DefaultWakePort;

    /// <summary>
    /// The cluster key both sides hold — admission, the server's proof, every command and wake call are signed with
    /// it (HMAC). Sealed at rest (<see cref="SecretProtection"/>); plaintext only in memory.
    /// </summary>
    public string ClusterKey { get; set; } = "";

    /// <summary>A client's server: <c>host</c> or <c>host:port</c> (found by discovery or typed).</summary>
    public string ServerHost { get; set; } = "";

    /// <summary>A server, on start: wake every known client (one that paused while this server was away).</summary>
    public bool WakeKnownOnStart { get; set; } = true;

    public string ResolveNodeName() => string.IsNullOrWhiteSpace(NodeName) ? Environment.MachineName : NodeName.Trim();

    public ClusterSettings Clone() => (ClusterSettings)MemberwiseClone();

    /// <summary>Gives a fresh settings object its node id (once).</summary>
    public bool EnsureNodeId()
    {
        if (!string.IsNullOrWhiteSpace(NodeId)) return false;
        NodeId = Guid.NewGuid().ToString("N")[..12];
        return true;
    }

    /// <summary>
    /// A new cluster key: 12 characters from an alphabet without look-alikes, grouped by four (60 bits) — typed by a
    /// person on the client, so it is short; the LAN-only rule and the per-address proof carry the rest.
    /// </summary>
    public static string NewKey()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<byte> bytes = stackalloc byte[12];
        RandomNumberGenerator.Fill(bytes);
        var chars = new char[14];
        int c = 0;
        for (var i = 0; i < 12; i++)
        {
            if (i is 4 or 8) chars[c++] = '-';
            chars[c++] = alphabet[bytes[i] % alphabet.Length];
        }
        return new string(chars);
    }

    /// <summary>A key as typed: case and separators do not matter (<c>k7q4 m2xd …</c> is the same key).</summary>
    public static string NormalizeKey(string? key)
        => new((key ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>Why this cannot start in <paramref name="mode"/>, or null.</summary>
    public string? Problem(ClusterMode mode)
    {
        if (NormalizeKey(ClusterKey).Length < 8) return "the cluster key is missing (at least 8 letters or digits)";
        if (!ValidPort(ServerPort) || !ValidPort(DiscoveryPort) || !ValidPort(WakePort)) return "a port is out of range (1–65535)";
        if (BindAddress.Length > 0 && !LanAddress.IsInternal(BindAddress)) return $"{BindAddress} is not an internal-network address";
        if (mode == ClusterMode.Client)
        {
            if (!TryParseServer(ServerHost, ServerPort, out var host, out _)) return "no server address — find one or type its LAN address";
            if (!LanAddress.IsInternal(host)) return $"{host} is not an internal-network address (external networks are not supported)";
        }
        return null;
    }

    private static bool ValidPort(int port) => port is > 0 and <= 65535;

    /// <summary><c>host</c> or <c>host:port</c> → its parts; the port defaults to <paramref name="defaultPort"/>.</summary>
    public static bool TryParseServer(string? text, int defaultPort, out string host, out int port)
    {
        host = "";
        port = defaultPort;
        var t = (text ?? "").Trim();
        if (t.Length == 0) return false;
        var colon = t.LastIndexOf(':');
        if (colon > 0 && t.IndexOf(':') == colon)
        {
            if (!int.TryParse(t[(colon + 1)..], out port) || port is <= 0 or > 65535) return false;
            t = t[..colon];
        }
        host = t;
        return host.Length > 0;
    }
}

/// <summary>JSON persistence for <see cref="ClusterSettings"/> (key sealed). Never throws on load.</summary>
public static class ClusterSettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string DefaultPath => Path.Combine(AppPaths.DataRoot, "cluster-settings.json");

    public static ClusterSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        ClusterSettings settings;
        try
        {
            settings = File.Exists(path)
                ? JsonSerializer.Deserialize<ClusterSettings>(File.ReadAllText(path), JsonOpts) ?? new ClusterSettings()
                : new ClusterSettings();
            settings.ClusterKey = SecretProtection.Unprotect(settings.ClusterKey);
        }
        catch
        {
            settings = new ClusterSettings();
        }
        if (settings.EnsureNodeId())
        {
            try { Save(settings, path); } catch { /* the id is regenerated next time; nothing depends on it yet */ }
        }
        return settings;
    }

    public static void Save(ClusterSettings settings, string? path = null)
    {
        path ??= DefaultPath;
        var stored = settings.Clone();
        stored.ClusterKey = SecretProtection.Protect(settings.ClusterKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(stored, JsonOpts));
    }
}

/// <summary>A client the server has admitted once — what it needs to wake it later.</summary>
public sealed record ClusterKnownNode(string NodeId, string Name, string Host, int WakePort, string Os, DateTime LastSeenUtc);

/// <summary>The server's list of clients it has admitted (<c>cluster-known-nodes.json</c>). Never throws.</summary>
public static class ClusterKnownNodesStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static string DefaultPath => Path.Combine(AppPaths.DataRoot, "cluster-known-nodes.json");

    public static List<ClusterKnownNode> Load(string? path = null)
    {
        path ??= DefaultPath;
        lock (Gate)
        {
            try
            {
                return File.Exists(path)
                    ? JsonSerializer.Deserialize<List<ClusterKnownNode>>(File.ReadAllText(path), JsonOpts) ?? []
                    : [];
            }
            catch { return []; }
        }
    }

    /// <summary>Adds or replaces the node with the same id; keeps the newest 64.</summary>
    public static void Upsert(ClusterKnownNode node, string? path = null)
    {
        path ??= DefaultPath;
        lock (Gate)
        {
            var list = Load(path).Where(n => n.NodeId != node.NodeId).ToList();
            list.Insert(0, node);
            if (list.Count > 64) list.RemoveRange(64, list.Count - 64);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(list, JsonOpts));
            }
            catch { /* a lost entry only means one node cannot be woken from a restarted server */ }
        }
    }

    public static void Remove(string nodeId, string? path = null)
    {
        path ??= DefaultPath;
        lock (Gate)
        {
            var list = Load(path).Where(n => n.NodeId != nodeId).ToList();
            try { File.WriteAllText(path, JsonSerializer.Serialize(list, JsonOpts)); } catch { }
        }
    }
}
