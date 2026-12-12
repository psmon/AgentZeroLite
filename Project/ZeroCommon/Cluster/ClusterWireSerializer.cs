using System.Text.Json;
using Akka.Actor;
using Akka.Serialization;

namespace Agent.Common.Cluster;

/// <summary>
/// The serializer for <see cref="IClusterWire"/>: System.Text.Json over a closed table of manifests. An unknown
/// manifest is refused — the type to build is never read off the wire.
/// </summary>
public sealed class ClusterWireSerializer : SerializerWithStringManifest
{
    public const int Id = 4417;

    private static readonly Dictionary<string, Type> ByManifest = new()
    {
        ["hello"] = typeof(ClusterHello),
        ["welcome"] = typeof(ClusterWelcome),
        ["rejected"] = typeof(ClusterRejected),
        ["bye"] = typeof(ClusterBye),
        ["cmd"] = typeof(ClusterCommand),
        ["reply"] = typeof(ClusterReply),
    };

    private static readonly Dictionary<Type, string> ByType = ByManifest.ToDictionary(kv => kv.Value, kv => kv.Key);

    /// <summary>Largest message accepted — under Akka.Remote's 128 000-byte frame (a screen, the biggest thing sent, is a few KB).</summary>
    public const int MaxBytes = 120_000;

    public ClusterWireSerializer(ExtendedActorSystem system) : base(system) { }

    public override int Identifier => Id;

    public override string Manifest(object o)
        => ByType.TryGetValue(o.GetType(), out var m) ? m : throw new ArgumentException($"not a cluster message: {o.GetType().Name}");

    public override byte[] ToBinary(object obj)
    {
        Manifest(obj);
        return JsonSerializer.SerializeToUtf8Bytes(obj, obj.GetType());
    }

    public override object FromBinary(byte[] bytes, string manifest)
    {
        if (!ByManifest.TryGetValue(manifest, out var type))
            throw new System.Runtime.Serialization.SerializationException($"unknown cluster manifest '{manifest}'");
        if (bytes.Length > MaxBytes)
            throw new System.Runtime.Serialization.SerializationException("cluster message too large");
        return JsonSerializer.Deserialize(bytes, type)
               ?? throw new System.Runtime.Serialization.SerializationException("empty cluster message");
    }

    /// <summary>For tests: round trip without an actor system.</summary>
    internal static (string Manifest, byte[] Bytes) Encode(object o)
        => (ByType[o.GetType()], JsonSerializer.SerializeToUtf8Bytes(o, o.GetType()));

    internal static object Decode(byte[] bytes, string manifest)
        => ByManifest.TryGetValue(manifest, out var type)
            ? JsonSerializer.Deserialize(bytes, type)!
            : throw new System.Runtime.Serialization.SerializationException($"unknown cluster manifest '{manifest}'");
}

/// <summary>
/// Takes the place of Akka's default "json" serializer (Newtonsoft with type names, identifier 1) in the cluster's
/// actor system: a message arriving with that serializer id could name any .NET type to build. Nothing of ours uses
/// it — Akka's own cluster and remoting messages have protobuf serializers, ours have <see cref="ClusterWireSerializer"/>
/// — so it refuses both ways, and a message that would have fallen back to it fails loudly in the log.
/// </summary>
public sealed class RefusingJsonSerializer : Serializer
{
    public RefusingJsonSerializer(ExtendedActorSystem system) : base(system) { }

    /// <summary>Akka builds the "json" slot with its settings section.</summary>
    public RefusingJsonSerializer(ExtendedActorSystem system, Akka.Configuration.Config config) : base(system) { }

    public override int Identifier => 1;
    public override bool IncludeManifest => true;

    public override byte[] ToBinary(object obj)
        => throw new System.Runtime.Serialization.SerializationException(
            $"the cluster sends only its own messages; {obj.GetType().FullName} has no cluster serializer");

    public override object FromBinary(byte[] bytes, Type type)
        => throw new System.Runtime.Serialization.SerializationException("refused: the cluster accepts no type-named JSON");
}
