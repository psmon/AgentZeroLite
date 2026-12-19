using System.Text.Json;
using Agent.Common.Chat;
using Agent.Common.Services;
using Akka.Actor;
using Akka.Cluster;
using AkkaClusterEvent = Akka.Cluster.ClusterEvent;

namespace Agent.Common.Cluster;

/// <summary>
/// The client's one actor (<c>/user/cluster-client</c>): says hello with its proof once it is Up (again every few
/// seconds until welcomed), checks the server's welcome, and carries out the server's commands on this window's
/// terminals — only commands from the server it joined, signed under the key, with a sequence number higher than
/// the last. Everything it does is reported, so the person at this machine sees what is being done to it.
/// </summary>
public sealed class ClusterClientActor : ReceiveActor, IWithTimers
{
    public sealed record SayBye(string Reason);
    private sealed record HelloTick;
    private sealed record WelcomeDue;

    /// <summary>How long after Up a welcome may take before the attempt counts as failed.</summary>
    public static readonly TimeSpan WelcomeTimeout = TimeSpan.FromSeconds(30);
    private sealed record Done(ClusterReply Reply, IActorRef ReplyTo, string Note, bool Release);

    /// <summary>What the client tells its manager.</summary>
    public sealed record Welcomed(string ServerId, string ServerName);

    private readonly string _key;
    private readonly string _nodeId;
    private readonly string _name;
    private readonly int _wakePort;
    private readonly Address _server;
    private readonly IChatTerminals? _terminals;
    private readonly Action<ClusterActivity> _report;
    private readonly Action<Welcomed> _welcomed;
    private readonly Action<ClientEnd, string> _ended;
    private readonly Akka.Cluster.Cluster _cluster = Akka.Cluster.Cluster.Get(Context.System);
    private bool _admitted;
    private long _lastSeq;

    public ITimerScheduler Timers { get; set; } = null!;

    public ClusterClientActor(string key, string nodeId, string name, int wakePort, Address server, IChatTerminals? terminals,
        Action<ClusterActivity> report, Action<Welcomed> welcomed, Action<ClientEnd, string> ended)
    {
        _key = key;
        _nodeId = nodeId;
        _name = name;
        _wakePort = wakePort;
        _server = server;
        _terminals = terminals;
        _report = report;
        _welcomed = welcomed;
        // Once: while this system shuts down it also sees the server go, and that must not overwrite the first reason.
        var over = false;
        _ended = (end, reason) =>
        {
            if (over) return;
            over = true;
            ended(end, reason);
        };

        Receive<AkkaClusterEvent.MemberUp>(e =>
        {
            if (e.Member.Address.Equals(_cluster.SelfAddress) && !_admitted)
            {
                SendHello();
                Timers.StartPeriodicTimer("hello", new HelloTick(), TimeSpan.FromSeconds(3));
                Timers.StartSingleTimer("welcome-due", new WelcomeDue(), WelcomeTimeout);
            }
        });
        // The server left on purpose (it stopped): no downing happens on this side — nothing is unreachable — so
        // this node would stay Up alone. End it; the manager retries.
        Receive<AkkaClusterEvent.MemberRemoved>(e => { if (e.Member.Address.Equals(_server)) _ended(ClientEnd.ServerGone, "the server left"); });
        Receive<AkkaClusterEvent.MemberExited>(e => { if (e.Member.Address.Equals(_server)) _ended(ClientEnd.ServerGone, "the server is leaving"); });
        Receive<AkkaClusterEvent.UnreachableMember>(e =>
        {
            if (e.Member.Address.Equals(_server)) _report(new ClusterActivity("unreachable", "the server stopped answering"));
        });
        Receive<AkkaClusterEvent.ReachableMember>(e =>
        {
            if (e.Member.Address.Equals(_server)) _report(new ClusterActivity("reachable", "the server is back"));
        });
        Receive<WelcomeDue>(_ => { if (!_admitted) _ended(ClientEnd.NoWelcome, "the server did not welcome this node"); });
        Receive<AkkaClusterEvent.IMemberEvent>(_ => { });
        Receive<AkkaClusterEvent.IReachabilityEvent>(_ => { });
        Receive<AkkaClusterEvent.CurrentClusterState>(_ => { });
        Receive<HelloTick>(_ => { if (!_admitted) SendHello(); else Timers.Cancel("hello"); });
        Receive<ClusterWelcome>(OnWelcome);
        Receive<ClusterRejected>(r =>
        {
            if (!Sender.Path.Address.Equals(_server)) return;
            Timers.Cancel("hello");
            _ended(ClientEnd.Rejected, r.Reason);
        });
        Receive<ClusterCommand>(OnCommand);
        Receive<Done>(d =>
        {
            d.ReplyTo.Tell(d.Reply);
            if (d.Note.Length > 0) _report(new ClusterActivity("command", d.Note));
            if (d.Release) _ended(ClientEnd.Released, "the server released this node");
        });
        Receive<SayBye>(b =>
        {
            if (_admitted) ServerActor().Tell(new ClusterBye(_nodeId, b.Reason));
        });
    }

    protected override void PreStart()
        => _cluster.Subscribe(Self, AkkaClusterEvent.SubscriptionInitialStateMode.InitialStateAsEvents,
            typeof(AkkaClusterEvent.IMemberEvent), typeof(AkkaClusterEvent.IReachabilityEvent));

    protected override void PostStop() => _cluster.Unsubscribe(Self);

    private ActorSelection ServerActor()
        => Context.ActorSelection(new RootActorPath(_server) / "user" / ClusterHocon.ServerActorName);

    private void SendHello()
    {
        var proof = ClusterProof.Hello(_key, ClusterIds.Unique(_cluster.SelfUniqueAddress), _nodeId);
        ServerActor().Tell(new ClusterHello(_nodeId, _name, OsName(), Module.AppVersionProvider.GetDisplayVersion(), _wakePort, proof));
    }

    private UniqueAddress? ServerUnique()
        => _cluster.State.Members.FirstOrDefault(m => m.Address.Equals(_server))?.UniqueAddress;

    private void OnWelcome(ClusterWelcome w)
    {
        if (_admitted || !Sender.Path.Address.Equals(_server) || ServerUnique() is not { } server) return;
        var expected = ClusterProof.Welcome(_key, ClusterIds.Unique(server), ClusterIds.Unique(_cluster.SelfUniqueAddress));
        if (!ClusterProof.Matches(expected, w.Proof))
        {
            // Something answering at the server's address without the key: not our server. Keep saying hello; the
            // real one (if any) answers, and the join gives up on its own clock otherwise.
            _report(new ClusterActivity("info", "a welcome without a valid proof was ignored"));
            return;
        }
        _admitted = true;
        Timers.Cancel("hello");
        Timers.Cancel("welcome-due");
        _welcomed(new Welcomed(w.ServerId, w.ServerName));
    }

    private void OnCommand(ClusterCommand cmd)
    {
        var replyTo = Sender;
        if (!_admitted || !replyTo.Path.Address.Equals(_server) || ServerUnique() is not { } server)
        {
            replyTo.Tell(new ClusterReply(cmd.Seq, false, "not admitted", null));
            return;
        }
        var expected = ClusterProof.Command(_key, ClusterIds.Unique(server), cmd.Seq, cmd.Kind, cmd.Uid, cmd.Arg);
        if (!ClusterProof.Matches(expected, cmd.Mac) || cmd.Seq <= _lastSeq || !ClusterCommandKinds.All.Contains(cmd.Kind))
        {
            replyTo.Tell(new ClusterReply(cmd.Seq, false, "refused", null));
            return;
        }
        _lastSeq = cmd.Seq;
        // Terminals marshal to their UI thread; this actor's thread must not wait on it.
        var self = Self;
        Task.Run(async () => await Execute(cmd).ConfigureAwait(false))
            .ContinueWith(t => t.IsCompletedSuccessfully
                ? new Done(t.Result.Reply with { Seq = cmd.Seq }, replyTo, t.Result.Note, cmd.Kind == ClusterCommandKinds.Release)
                : new Done(new ClusterReply(cmd.Seq, false, t.Exception?.GetBaseException().Message, null), replyTo, "", false))
            .PipeTo(self);
    }

    private async Task<(ClusterReply Reply, string Note)> Execute(ClusterCommand cmd)
    {
        static ClusterReply Ok(string? json = null) => new(0, true, null, json);
        static ClusterReply Fail(string error) => new(0, false, error, null);

        switch (cmd.Kind)
        {
            case ClusterCommandKinds.Ping:
                return (Ok("\"pong\""), "");
            case ClusterCommandKinds.Release:
                return (Ok(), "the server released this node");
        }
        if (_terminals is null) return (Fail("this node has no terminals"), "");
        switch (cmd.Kind)
        {
            case ClusterCommandKinds.Workspaces:
                return (Ok(JsonSerializer.Serialize(_terminals.Workspaces())), "");
            case ClusterCommandKinds.Screen:
            {
                // Not reported: the server's terminal view reads the screen every second.
                var screen = _terminals.Screen(cmd.Uid);
                if (screen is null) return (Fail("that terminal has not started or is closed"), "");
                return (Ok(JsonSerializer.Serialize(Tail(screen, 20_000))), "");
            }
            case ClusterCommandKinds.Definitions:
                return (Ok(JsonSerializer.Serialize(_terminals.Definitions())), "");
            case ClusterCommandKinds.NewTab:
            {
                if (NewTabArg.Parse(cmd.Arg) is not { } a || a.Workspace.Length == 0)
                    return (Fail("which workspace and which definition?"), "");
                var def = _terminals.Definitions().FirstOrDefault(d => d.Id == a.Definition);
                if (def is null) return (Fail("that agent or shell is not available on this PC"), "");
                var (uid, error) = await _terminals.NewTabAsync(a.Workspace, a.Definition, Agents.ResumeChoice.New).ConfigureAwait(false);
                return uid is null
                    ? (Fail(error ?? "the tab could not be opened"), "")
                    : (Ok(JsonSerializer.Serialize(new { uid })), $"server opened {def.Name} in {a.Workspace}");
            }
            case ClusterCommandKinds.Close:
            {
                var what = Describe(cmd.Uid);
                if (_terminals.Find(cmd.Uid) is null) return (Fail("that terminal is already closed"), "");
                var error = await _terminals.CloseTabAsync(cmd.Uid).ConfigureAwait(false);
                return error is null ? (Ok(), $"server closed {what}") : (Fail(error), "");
            }
            case ClusterCommandKinds.Start:
            {
                var what = Describe(cmd.Uid);
                if (_terminals.Find(cmd.Uid) is null) return (Fail("that terminal is closed"), "");
                var choice = cmd.Arg.Length == 0 ? Agents.ResumeChoice.New : Agents.ResumeChoice.Session(cmd.Arg);
                var error = await _terminals.StartAsync(cmd.Uid, choice).ConfigureAwait(false);
                return error is null
                    ? (Ok(), $"server started {what}{(cmd.Arg.Length == 0 ? "" : " (reopened a conversation)")}")
                    : (Fail(error), "");
            }
            case ClusterCommandKinds.Rename:
            {
                var what = Describe(cmd.Uid);
                if (_terminals.Find(cmd.Uid) is null) return (Fail("that terminal is closed"), "");
                var error = await _terminals.RenameTabAsync(cmd.Uid, cmd.Arg).ConfigureAwait(false);
                return error is null ? (Ok(), $"server renamed {what} to {Short(cmd.Arg.Trim())}") : (Fail(error), "");
            }
            case ClusterCommandKinds.Sessions:
                return (Ok(JsonSerializer.Serialize(await _terminals.SessionsAsync(cmd.Uid).ConfigureAwait(false))), "");
            case ClusterCommandKinds.Reply:
                // Reads the agent's own log — this runs on the pool already (Task.Run above).
                return (Ok(JsonSerializer.Serialize(_terminals.LastReply(cmd.Uid))), "");
            case ClusterCommandKinds.Send:
                return _terminals.SendText(cmd.Uid, cmd.Arg)
                    ? (Ok(), $"server typed into {Describe(cmd.Uid)}: {Short(cmd.Arg)}")
                    : (Fail("that terminal is not running"), "");
            case ClusterCommandKinds.Key:
                if (!Enum.TryParse<TerminalControl>(cmd.Arg, ignoreCase: true, out var key) || !Enum.IsDefined(key))
                    return (Fail($"unknown key '{cmd.Arg}'"), "");
                return _terminals.SendKey(cmd.Uid, key)
                    ? (Ok(), $"server pressed {key} in {Describe(cmd.Uid)}")
                    : (Fail("that terminal is not running"), "");
            case ClusterCommandKinds.Choose:
                if (!int.TryParse(cmd.Arg, out var option) || option is < 0 or > 9) return (Fail("option must be 0–9"), "");
                return await _terminals.ChooseAsync(cmd.Uid, option).ConfigureAwait(false)
                    ? (Ok(), $"server chose option {option + 1} in {Describe(cmd.Uid)}")
                    : (Fail("that terminal is not running"), "");
            default:
                return (Fail($"unknown command '{cmd.Kind}'"), "");
        }
    }

    private string Describe(string uid) => _terminals?.Find(uid) is { } tab ? $"{tab.Workspace}/{tab.Title}" : uid;

    private static string Short(string text) => text.Length <= 60 ? text : text[..57] + "…";

    private static string Tail(string text, int max) => text.Length <= max ? text : text[^max..];

    public static string OsName() => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
}

/// <summary>Why a client's session ended from its own side.</summary>
public enum ClientEnd
{
    /// <summary>Wrong key — do not retry.</summary>
    Rejected,
    /// <summary>The server let this node go — do not retry.</summary>
    Released,
    /// <summary>The server left the cluster — retry.</summary>
    ServerGone,
    /// <summary>Up, but never welcomed — retry.</summary>
    NoWelcome,
}