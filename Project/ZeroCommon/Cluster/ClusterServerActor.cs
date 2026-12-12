using Akka.Actor;
using Akka.Cluster;
using AkkaClusterEvent = Akka.Cluster.ClusterEvent;

namespace Agent.Common.Cluster;

/// <summary>A client as the server sees it.</summary>
/// <param name="State"><c>pending</c> (joined, not admitted yet), <c>connected</c>, <c>unreachable</c>.</param>
public sealed record ClusterNodeView(string NodeId, string Name, string Host, string Os, string Version, string State,
    string Address, DateTime SinceUtc);

/// <summary>Something that happened in the cluster, for the page's activity list and the log.</summary>
/// <param name="Kind"><c>admitted</c>, <c>rejected</c>, <c>lost</c>, <c>left</c>, <c>unreachable</c>, <c>reachable</c>,
/// <c>welcomed</c>, <c>command</c>, <c>released</c>, <c>info</c>.</param>
public sealed record ClusterActivity(string Kind, string Text, ClusterNodeView? Node = null);

/// <summary>
/// The server's one actor (<c>/user/cluster-server</c>): watches members, admits a client only on a valid hello (and
/// downs one that sends none within <see cref="AdmissionTimeout"/>), keeps the list the page shows, and sends the
/// server's commands — each signed, with a rising sequence number.
/// </summary>
public sealed class ClusterServerActor : ReceiveActor, IWithTimers
{
    public static readonly TimeSpan AdmissionTimeout = TimeSpan.FromSeconds(15);

    public sealed record GetNodes;
    public sealed record AskNode(string NodeId, string Kind, string Uid, string Arg, TimeSpan Timeout);
    private sealed record AdmissionDue(Address Address);
    private sealed record DownLater(Address Address);

    private sealed class Entry
    {
        public required Address Address;
        public UniqueAddress? Unique;
        public string State = "pending";
        public DateTime SinceUtc = DateTime.UtcNow;
        public ClusterHello? Hello;
        public bool SaidBye;
        public bool Released;
    }

    private readonly string _key;
    private readonly string _serverId;
    private readonly string _serverName;
    private readonly Action<ClusterActivity> _report;
    private readonly Action<ClusterKnownNode>? _remember;
    private readonly Akka.Cluster.Cluster _cluster = Akka.Cluster.Cluster.Get(Context.System);
    private readonly Dictionary<Address, Entry> _members = new();
    private long _seq;

    public ITimerScheduler Timers { get; set; } = null!;

    public ClusterServerActor(string key, string serverId, string serverName, Action<ClusterActivity> report,
        Action<ClusterKnownNode>? remember)
    {
        _key = key;
        _serverId = serverId;
        _serverName = serverName;
        _report = report;
        _remember = remember;

        Receive<AkkaClusterEvent.MemberUp>(e => OnUp(e.Member));
        Receive<AkkaClusterEvent.MemberJoined>(e => OnUp(e.Member));
        Receive<AkkaClusterEvent.UnreachableMember>(e => SetReachable(e.Member, false));
        Receive<AkkaClusterEvent.ReachableMember>(e => SetReachable(e.Member, true));
        Receive<AkkaClusterEvent.MemberRemoved>(e => OnRemoved(e.Member));
        Receive<AkkaClusterEvent.IMemberEvent>(_ => { });
        Receive<AkkaClusterEvent.CurrentClusterState>(_ => { });

        Receive<ClusterHello>(OnHello);
        Receive<ClusterBye>(OnBye);
        Receive<AdmissionDue>(OnAdmissionDue);
        Receive<DownLater>(d =>
        {
            _members.Remove(d.Address);
            _cluster.Down(d.Address);
        });
        Receive<GetNodes>(_ => Sender.Tell(Views()));
        Receive<AskNode>(OnAsk);
        Receive<ClusterReply>(_ => { });   // a late reply after its ask timed out
    }

    protected override void PreStart()
        => _cluster.Subscribe(Self, AkkaClusterEvent.SubscriptionInitialStateMode.InitialStateAsEvents,
            typeof(AkkaClusterEvent.IMemberEvent), typeof(AkkaClusterEvent.IReachabilityEvent));

    protected override void PostStop() => _cluster.Unsubscribe(Self);

    private bool IsSelf(Member m) => m.Address.Equals(_cluster.SelfAddress);

    private void OnUp(Member m)
    {
        if (IsSelf(m)) return;
        if (_members.TryGetValue(m.Address, out var known))
        {
            known.Unique = m.UniqueAddress;
            return;
        }
        _members[m.Address] = new Entry { Address = m.Address, Unique = m.UniqueAddress };
        Timers.StartSingleTimer(("admit", m.Address), new AdmissionDue(m.Address), AdmissionTimeout);
        _report(new ClusterActivity("info", $"{m.Address.Host} joined — waiting for its key"));
    }

    private void OnHello(ClusterHello hello)
    {
        var from = Sender.Path.Address;
        var member = _cluster.State.Members.FirstOrDefault(x => x.Address.Equals(from));
        if (member is null) return;   // not a member (yet): the client says hello again
        if (_members.TryGetValue(from, out var refused) && refused.State == "refused") return;
        if (!_members.TryGetValue(from, out var entry))
            _members[from] = entry = new Entry { Address = from };
        entry.Unique = member.UniqueAddress;

        var expected = ClusterProof.Hello(_key, ClusterIds.Unique(member.UniqueAddress), hello.NodeId);
        if (!ClusterProof.Matches(expected, hello.Proof))
        {
            Sender.Tell(new ClusterRejected("wrong cluster key"));
            _report(new ClusterActivity("rejected", $"{hello.Name} ({from.Host}) — wrong cluster key"));
            // Down it a moment later: downed at once, its system can stop before the refusal arrives, and it would
            // count the end as a lost connection and try again.
            entry.State = "refused";
            Timers.StartSingleTimer(("down", from), new DownLater(from), TimeSpan.FromSeconds(2));
            return;
        }

        // The same node coming back on a new address: the old entry is gone or going.
        foreach (var stale in _members.Values.Where(e => e != entry && e.Hello?.NodeId == hello.NodeId).ToList())
            _members.Remove(stale.Address);

        var first = entry.State == "pending";
        entry.Hello = hello;
        entry.State = "connected";
        if (first) entry.SinceUtc = DateTime.UtcNow;
        Timers.Cancel(("admit", from));
        var proof = ClusterProof.Welcome(_key, ClusterIds.Unique(_cluster.SelfUniqueAddress), ClusterIds.Unique(member.UniqueAddress));
        Sender.Tell(new ClusterWelcome(_serverId, _serverName, proof));
        if (!first) return;
        var view = View(entry);
        _remember?.Invoke(new ClusterKnownNode(hello.NodeId, hello.Name, from.Host ?? "", hello.WakePort, hello.Os, DateTime.UtcNow));
        _report(new ClusterActivity("admitted", $"{hello.Name} ({from.Host}) connected", view));
    }

    private void OnBye(ClusterBye bye)
    {
        if (!_members.TryGetValue(Sender.Path.Address, out var entry) || entry.Hello?.NodeId != bye.NodeId) return;
        entry.SaidBye = true;
    }

    private void OnAdmissionDue(AdmissionDue due)
    {
        if (!_members.TryGetValue(due.Address, out var entry) || entry.State != "pending") return;
        _report(new ClusterActivity("rejected", $"{due.Address.Host} sent no key within {AdmissionTimeout.TotalSeconds:0} s — removed"));
        _members.Remove(due.Address);
        _cluster.Down(due.Address);
    }

    private void SetReachable(Member m, bool reachable)
    {
        if (!_members.TryGetValue(m.Address, out var entry) || entry.Hello is null) return;
        entry.State = reachable ? "connected" : "unreachable";
        _report(new ClusterActivity(reachable ? "reachable" : "unreachable",
            $"{entry.Hello.Name} {(reachable ? "is back" : "stopped answering")}", View(entry)));
    }

    private void OnRemoved(Member m)
    {
        if (!_members.Remove(m.Address, out var entry) || entry.Hello is null) return;
        Timers.Cancel(("admit", m.Address));
        // This server stopping takes every member with it: that is not a client lost.
        if (_cluster.SelfMember.Status != MemberStatus.Up) return;
        _report(entry.Released ? new ClusterActivity("left", $"{entry.Hello.Name} was released", View(entry))
            : entry.SaidBye ? new ClusterActivity("left", $"{entry.Hello.Name} left", View(entry))
            : new ClusterActivity("lost", $"{entry.Hello.Name} was lost — it retries for 10 min, then waits to be woken", View(entry)));
    }

    private void OnAsk(AskNode ask)
    {
        var entry = _members.Values.FirstOrDefault(e => e.Hello?.NodeId == ask.NodeId && e.State == "connected");
        if (entry is null)
        {
            Sender.Tell(new ClusterReply(0, false, "that node is not connected", null));
            return;
        }
        if (ask.Kind == ClusterCommandKinds.Release) entry.Released = true;
        var seq = ++_seq;
        var mac = ClusterProof.Command(_key, ClusterIds.Unique(_cluster.SelfUniqueAddress), seq, ask.Kind, ask.Uid, ask.Arg);
        var cmd = new ClusterCommand(seq, ask.Kind, ask.Uid, ask.Arg, mac);
        var target = Context.ActorSelection(new RootActorPath(entry.Address) / "user" / ClusterHocon.ClientActorName);
        target.Ask<ClusterReply>(cmd, ask.Timeout)
            .ContinueWith(t => t.IsCompletedSuccessfully
                ? t.Result
                : new ClusterReply(seq, false, t.Exception?.GetBaseException() is AskTimeoutException
                    ? "the node did not answer in time" : t.Exception?.GetBaseException().Message ?? "cancelled", null))
            .PipeTo(Sender);
    }

    private List<ClusterNodeView> Views() => _members.Values.Where(e => e.Hello is not null).Select(View)
        .Concat(_members.Values.Where(e => e.Hello is null).Select(View))
        .ToList();

    private static ClusterNodeView View(Entry e) => new(e.Hello?.NodeId ?? "", e.Hello?.Name ?? e.Address.Host ?? "",
        e.Address.Host ?? "", e.Hello?.Os ?? "", e.Hello?.Version ?? "", e.State, e.Address.ToString(), e.SinceUtc);
}

/// <summary>How a node's address is written into a proof.</summary>
public static class ClusterIds
{
    public static string Unique(UniqueAddress u) => $"{u.Address}#{u.Uid}";
}
