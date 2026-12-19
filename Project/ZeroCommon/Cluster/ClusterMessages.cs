using System.Security.Cryptography;
using System.Text;

namespace Agent.Common.Cluster;

// The cluster's own wire messages. Every one is an IClusterWire, bound to ClusterWireSerializer — a closed table
// of these types and nothing else, so a peer on the LAN can never name a .NET type for us to build (the reason the
// "json" serializer, Newtonsoft with type names, is replaced by one that refuses: ClusterHocon).
//
// Trust: both sides hold the cluster key. A client proves it in its hello (bound to its own unique address, so a
// sniffed hello is worthless from another address); the server proves it in the welcome (bound to both addresses);
// every command carries a MAC and a rising sequence number, so a node that is in the cluster without the key —
// it joined, and is downed within ClusterServerActor.AdmissionTimeout — cannot drive a client meanwhile.

/// <summary>Marker: serialized by <see cref="ClusterWireSerializer"/>.</summary>
public interface IClusterWire;

/// <summary>Client → server, as soon as the client is Up. <see cref="Proof"/> = <see cref="ClusterProof.Hello"/>.</summary>
public sealed record ClusterHello(string NodeId, string Name, string Os, string Version, int WakePort, string Proof) : IClusterWire;

/// <summary>Server → client: admitted. <see cref="Proof"/> = <see cref="ClusterProof.Welcome"/> — the client checks it.</summary>
public sealed record ClusterWelcome(string ServerId, string ServerName, string Proof) : IClusterWire;

/// <summary>Server → client: not admitted (wrong key) — the client stops instead of retrying.</summary>
public sealed record ClusterRejected(string Reason) : IClusterWire;

/// <summary>Client → server: it is leaving on purpose (the person stopped joining) — not a lost node.</summary>
public sealed record ClusterBye(string NodeId, string Reason) : IClusterWire;

/// <summary>Server → client: one thing to do. <see cref="Mac"/> = <see cref="ClusterProof.Command"/>.</summary>
public sealed record ClusterCommand(long Seq, string Kind, string Uid, string Arg, string Mac) : IClusterWire;

/// <summary>Client → server: the answer to <see cref="ClusterCommand"/> with the same <see cref="Seq"/>. <see cref="Json"/> is the result.</summary>
public sealed record ClusterReply(long Seq, bool Ok, string? Error, string? Json) : IClusterWire;

/// <summary>What a <see cref="ClusterCommand"/> asks.</summary>
public static class ClusterCommandKinds
{
    /// <summary>The client's workspaces and tabs (JSON array of <see cref="Chat.ChatWorkspace"/>).</summary>
    public const string Workspaces = "workspaces";
    /// <summary>One tab's screen (<see cref="ClusterCommand.Uid"/>).</summary>
    public const string Screen = "screen";
    /// <summary>Type <see cref="ClusterCommand.Arg"/> and Enter.</summary>
    public const string Send = "send";
    /// <summary>Press one key (<see cref="ClusterCommand.Arg"/> = a <see cref="Services.TerminalControl"/> name).</summary>
    public const string Key = "key";
    /// <summary>Answer an approval menu with option <see cref="ClusterCommand.Arg"/> (0-based).</summary>
    public const string Choose = "choose";
    /// <summary>Round trip, nothing else.</summary>
    public const string Ping = "ping";
    /// <summary>Leave the cluster (the server lets the node go; it does not retry).</summary>
    public const string Release = "release";
    /// <summary>What a new tab can run (JSON array of <see cref="Chat.ChatDefinition"/>).</summary>
    public const string Definitions = "definitions";
    /// <summary>Open a tab and start it: <see cref="ClusterCommand.Arg"/> = <see cref="NewTabArg"/> as JSON; the reply is <c>{"uid":…}</c>.</summary>
    public const string NewTab = "newtab";
    /// <summary>Close the tab <see cref="ClusterCommand.Uid"/> (its terminal ends).</summary>
    public const string Close = "close";

    // 2026-12-20 — for the Discord gateway on the server, which drives a client's tabs the way it drives its own.
    // A client older than these refuses them ("refused"); the server says which node needs updating (Since2612).

    /// <summary>Start the not-started tab <see cref="ClusterCommand.Uid"/>: <see cref="ClusterCommand.Arg"/> = a session id to reopen, or empty for a new one.</summary>
    public const string Start = "start";
    /// <summary>The conversations tab <see cref="ClusterCommand.Uid"/>'s agent can reopen (JSON array of <see cref="Chat.ChatSession"/>).</summary>
    public const string Sessions = "sessions";
    /// <summary>The last finished answer of tab <see cref="ClusterCommand.Uid"/>'s agent (JSON <see cref="Agents.AgentReply"/>, or <c>null</c>).</summary>
    public const string Reply = "reply";
    /// <summary>Rename tab <see cref="ClusterCommand.Uid"/> to <see cref="ClusterCommand.Arg"/> (the server's right-click → Rename…).</summary>
    public const string Rename = "rename";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
        { Workspaces, Screen, Send, Key, Choose, Ping, Release, Definitions, NewTab, Close, Start, Sessions, Reply, Rename };

    /// <summary>The kinds a client before 2026-12-20 does not know.</summary>
    public static readonly IReadOnlySet<string> Since2612 = new HashSet<string> { Start, Sessions, Reply, Rename };

    /// <summary>
    /// What to tell the person when a client refused <paramref name="kind"/>: a client that predates the command
    /// answers "refused" (it checks the kind against its own list), which says nothing about what to do.
    /// </summary>
    public static string Explain(string kind, string? error, string nodeName)
        => error == "refused" && Since2612.Contains(kind)
            ? $"{nodeName} runs an older AgentZero that cannot do this — update AgentZero on {nodeName}"
            : error ?? "no answer";
}

/// <summary>The argument of <see cref="ClusterCommandKinds.NewTab"/>: which workspace, which CLI definition.</summary>
public sealed record NewTabArg(string Workspace, int Definition)
{
    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this);

    public static NewTabArg? Parse(string json)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<NewTabArg>(json); }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

/// <summary>HMAC-SHA256 under the cluster key, one purpose string per use so a value made for one cannot pass as another.</summary>
public static class ClusterProof
{
    public static string Hello(string key, string clientUniqueAddress, string nodeId)
        => Sign(key, $"hello\n{clientUniqueAddress}\n{nodeId}");

    public static string Welcome(string key, string serverUniqueAddress, string clientUniqueAddress)
        => Sign(key, $"welcome\n{serverUniqueAddress}\n{clientUniqueAddress}");

    public static string Command(string key, string serverUniqueAddress, long seq, string kind, string uid, string arg)
        => Sign(key, $"cmd\n{serverUniqueAddress}\n{seq}\n{kind}\n{uid}\n{arg}");

    public static string Wake(string key, string body) => Sign(key, $"wake\n{body}");

    public static string Sign(string key, string text)
    {
        var k = Encoding.UTF8.GetBytes(ClusterSettings.NormalizeKey(key));
        return Convert.ToBase64String(HMACSHA256.HashData(k, Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Constant-time comparison of two proofs.</summary>
    public static bool Matches(string? expected, string? given)
    {
        if (expected is null || given is null) return false;
        var a = Encoding.ASCII.GetBytes(expected);
        var b = Encoding.ASCII.GetBytes(given);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
