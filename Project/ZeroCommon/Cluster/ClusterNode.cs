using System.Net;
using Agent.Common.Chat;
using Akka.Actor;

namespace Agent.Common.Cluster;

/// <summary>Where a node is in its life.</summary>
public enum ClusterState
{
    /// <summary>Not started (or stopped by the person).</summary>
    Off,
    /// <summary>Server: up, the seed, admitting clients.</summary>
    Serving,
    /// <summary>Client: trying to join (the first time, or after a wake).</summary>
    Joining,
    /// <summary>Client: admitted — the server drives this window.</summary>
    Connected,
    /// <summary>Client: the connection was lost; retrying until the retry window ends.</summary>
    Reconnecting,
    /// <summary>Client: retries stopped after the window; waits for the server's wake call.</summary>
    Paused,
    /// <summary>Could not start, or the key was refused. <see cref="ClusterNode.LastError"/> says why.</summary>
    Failed,
}

/// <summary>
/// One AgentZero's place in the cluster — the facade the page, the CLI and the tests use. Thread-safe: every
/// transition runs under one gate, and a generation number makes the end of an old actor system (a stop, a retry)
/// harmless to the state that replaced it.
/// <para><b>Server</b>: one actor system bound to an internal address on the fixed port, seed of itself; answers
/// discovery; wakes known clients.</para>
/// <para><b>Client</b>: every join attempt is a new actor system (a node that left or was downed cannot rejoin in
/// the same one). Lost → <see cref="ClusterState.Reconnecting"/> for at most <see cref="RetryWindow"/> (10 min,
/// operator's rule), then <see cref="ClusterState.Paused"/> with only the UDP wake listener open; a signed wake call
/// from the server starts a new window. Stopping is the person's choice and is final — a stopped client does not
/// listen for wake calls.</para>
/// </summary>
public sealed class ClusterNode : IAsyncDisposable, IClusterDriver
{
    public bool IsServing => Mode == ClusterMode.Server && State == ClusterState.Serving;

    private readonly IChatTerminals? _terminals;
    private readonly Action<ClusterKnownNode>? _remember;
    private readonly Func<IReadOnlyList<ClusterKnownNode>>? _known;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private ActorSystem? _system;
    private IActorRef? _actor;
    private CancellationTokenSource? _udp;
    private ClusterSettings _settings = new();
    private int _gen;
    private DateTime _windowStartUtc;
    private ClientEnd? _clientEnd;
    private IPAddress _lastBind = IPAddress.Any;
    private string _clientEndReason = "";

    public ClusterNode(IChatTerminals? terminals, Action<ClusterKnownNode>? remember = null,
        Func<IReadOnlyList<ClusterKnownNode>>? known = null)
    {
        _terminals = terminals;
        _remember = remember;
        _known = known;
    }

    /// <summary>How long a client keeps retrying after it lost the server (or could not reach it).</summary>
    public TimeSpan RetryWindow { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The breath between two join attempts.</summary>
    public TimeSpan RetryPause { get; init; } = TimeSpan.FromSeconds(3);

    public ClusterState State { get; private set; } = ClusterState.Off;

    /// <summary>The mode the node is running in (Off when stopped).</summary>
    public ClusterMode Mode { get; private set; } = ClusterMode.Off;

    public string? LastError { get; private set; }

    /// <summary>This node's Akka address (<c>host:port</c>) while it runs.</summary>
    public string? BoundAddress { get; private set; }

    /// <summary>A client: the server's name once welcomed.</summary>
    public string? ServerName { get; private set; }

    /// <summary>A client: the server it joins (<c>host:port</c>).</summary>
    public string? ServerEndpoint { get; private set; }

    /// <summary>A client retrying: when the retries stop.</summary>
    public DateTime? RetryUntilUtc => State is ClusterState.Joining or ClusterState.Reconnecting ? _windowStartUtc + RetryWindow : null;

    /// <summary>A server: whether the discovery port could be opened (another server on this machine holds it).</summary>
    public bool DiscoveryOpen { get; private set; }

    /// <summary>A paused client: whether the wake port could be opened.</summary>
    public bool WakeListening { get; private set; }

    public event Action? Changed;
    public event Action<ClusterActivity>? Activity;

    // ── server ──

    public async Task StartServerAsync(ClusterSettings settings)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync(sayBye: false).ConfigureAwait(false);
            _settings = settings.Clone();
            Mode = ClusterMode.Server;
            LastError = null;
            if (_settings.Problem(ClusterMode.Server) is { } problem)
            {
                Fail(problem);
                return;
            }
            var bind = _settings.BindAddress.Length > 0 ? _settings.BindAddress : LanAddress.DefaultBind().ToString();
            var port = _settings.ServerPort;
            var gen = ++_gen;
            try
            {
                var system = ActorSystem.Create(ClusterHocon.SystemName,
                    ClusterHocon.Build(bind, port, ClusterHocon.SeedAddress(bind, port), ClusterHocon.ServerRole, giveUpAfter: null));
                _system = system;
                _actor = system.ActorOf(Props.Create(() => new ClusterServerActor(_settings.ClusterKey, _settings.NodeId,
                    _settings.ResolveNodeName(), Report, Remember)), ClusterHocon.ServerActorName);
                _ = system.WhenTerminated.ContinueWith(_ => OnServerTerminated(gen), TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                await TerminateAsync().ConfigureAwait(false);
                Fail($"could not listen on {bind}:{port} — {Root(ex).Message}");
                return;
            }
            BoundAddress = $"{bind}:{port}";
            _udp = new CancellationTokenSource();
            try
            {
                var me = new DiscoveredServer(_settings.ResolveNodeName(), _settings.NodeId, bind, port);
                _ = LanBeacon.ServeDiscoveryAsync(_settings.DiscoveryPort, LanBeacon.UdpBindFor(IPAddress.Parse(bind)), () => me, _udp.Token);
                DiscoveryOpen = true;
            }
            catch (Exception ex)
            {
                DiscoveryOpen = false;
                Report(new ClusterActivity("info", $"discovery port {_settings.DiscoveryPort} is busy ({Root(ex).Message}) — clients must type this server's address"));
            }
            State = ClusterState.Serving;
            Report(new ClusterActivity("info", $"serving on {BoundAddress}"));
        }
        finally { _gate.Release(); }
        RaiseChanged();

        if (_settings.WakeKnownOnStart && _known?.Invoke() is { Count: > 0 } nodes)
            foreach (var n in nodes) _ = WakeAsync(n.NodeId);
    }

    private void OnServerTerminated(int gen)
    {
        if (gen != Volatile.Read(ref _gen)) return;
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (gen != _gen) return;
                _system = null;
                _actor = null;
                StopUdp();
                Fail("the cluster stopped unexpectedly");
            }
            finally { _gate.Release(); }
            RaiseChanged();
        });
    }

    /// <summary>A server: the clients it knows now (connected, pending, unreachable).</summary>
    public async Task<IReadOnlyList<ClusterNodeView>> NodesAsync()
    {
        if (Mode != ClusterMode.Server || _actor is not { } actor) return [];
        try { return await actor.Ask<List<ClusterNodeView>>(new ClusterServerActor.GetNodes(), TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch { return []; }
    }

    /// <summary>A server: one command to a connected client.</summary>
    public async Task<ClusterReply> AskAsync(string nodeId, string kind, string uid = "", string arg = "", TimeSpan? timeout = null)
    {
        if (Mode != ClusterMode.Server || State != ClusterState.Serving || _actor is not { } actor)
            return new ClusterReply(0, false, "this AgentZero is not serving a cluster", null);
        if (!ClusterCommandKinds.All.Contains(kind)) return new ClusterReply(0, false, $"unknown command '{kind}'", null);
        var wait = timeout ?? TimeSpan.FromSeconds(10);
        try
        {
            return await actor.Ask<ClusterReply>(new ClusterServerActor.AskNode(nodeId, kind, uid, arg, wait), wait + TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);
        }
        catch (Exception ex) { return new ClusterReply(0, false, Root(ex).Message, null); }
    }

    /// <summary>
    /// A server: wake a paused client (or every known one, <c>*</c>) — a signed call to its last address and every
    /// internal broadcast address. Returns how many datagrams went out.
    /// </summary>
    public async Task<int> WakeAsync(string nodeId)
    {
        if (Mode != ClusterMode.Server || State != ClusterState.Serving || BoundAddress is null) return 0;
        var known = _known?.Invoke() ?? [];
        var targets = nodeId == "*" ? known : known.Where(n => n.NodeId == nodeId).ToList();
        if (targets.Count == 0 && nodeId != "*") return 0;
        if (!ClusterSettings.TryParseServer(BoundAddress, _settings.ServerPort, out var host, out var port)) return 0;
        var sent = 0;
        foreach (var t in targets)
        {
            try
            {
                sent += await LanBeacon.SendWakeAsync(_settings.ClusterKey, t.NodeId, _settings.ResolveNodeName(), host, port,
                    t.Host, t.WakePort > 0 ? t.WakePort : _settings.WakePort).ConfigureAwait(false);
            }
            catch (Exception ex) { Report(new ClusterActivity("info", $"wake {t.Name} failed: {Root(ex).Message}")); }
        }
        if (sent > 0) Report(new ClusterActivity("info", nodeId == "*" ? $"woke {targets.Count} known node(s)" : $"woke {targets[0].Name}"));
        return sent;
    }

    // ── client ──

    /// <summary>A client: join the server in <paramref name="settings"/> — a new retry window starts.</summary>
    public async Task JoinAsync(ClusterSettings settings)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync(sayBye: false).ConfigureAwait(false);
            _settings = settings.Clone();
            Mode = ClusterMode.Client;
            LastError = null;
            ServerName = null;
            if (_settings.Problem(ClusterMode.Client) is { } problem)
            {
                Fail(problem);
                return;
            }
            _windowStartUtc = DateTime.UtcNow;
            AttemptLocked(ClusterState.Joining);
        }
        finally { _gate.Release(); }
        RaiseChanged();
    }

    private void AttemptLocked(ClusterState state)
    {
        var gen = ++_gen;
        _clientEnd = null;
        var remaining = _windowStartUtc + RetryWindow - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            PauseLocked();
            return;
        }
        ClusterSettings.TryParseServer(_settings.ServerHost, _settings.ServerPort, out var host, out var port);
        if (!IPAddress.TryParse(host, out var serverIp))
        {
            try { serverIp = Dns.GetHostAddresses(host).FirstOrDefault(a => LanAddress.IsInternal(a)); }
            catch { serverIp = null; }
            if (serverIp is null)
            {
                ScheduleRetryLocked(gen, state, $"{host} does not resolve to an internal-network address");
                return;
            }
        }
        if (!LanAddress.IsInternal(serverIp))
        {
            Fail($"{serverIp} is not an internal-network address");
            return;
        }
        var bind = _settings.BindAddress.Length > 0 ? _settings.BindAddress : LanAddress.LocalFor(serverIp).ToString();
        _lastBind = IPAddress.TryParse(bind, out var bound) ? bound : IPAddress.Any;
        ServerEndpoint = $"{serverIp}:{port}";
        try
        {
            var system = ActorSystem.Create(ClusterHocon.SystemName,
                ClusterHocon.Build(bind, 0, ClusterHocon.SeedAddress(serverIp.ToString(), port), ClusterHocon.ClientRole, remaining));
            _system = system;
            var server = Akka.Actor.Address.Parse(ClusterHocon.SeedAddress(serverIp.ToString(), port));
            _actor = system.ActorOf(Props.Create(() => new ClusterClientActor(_settings.ClusterKey, _settings.NodeId,
                _settings.ResolveNodeName(), _settings.WakePort, server, _terminals, Report,
                w => OnWelcomed(gen, w), (end, reason) => OnClientEnded(gen, end, reason))), ClusterHocon.ClientActorName);
            var self = Akka.Cluster.Cluster.Get(system).SelfAddress;
            BoundAddress = $"{self.Host}:{self.Port}";
            _ = system.WhenTerminated.ContinueWith(_ => OnClientTerminated(gen), TaskScheduler.Default);
            State = state;
        }
        catch (Exception ex)
        {
            _ = TerminateAsync();
            ScheduleRetryLocked(gen, state, $"could not start on {bind}: {Root(ex).Message}");
        }
    }

    private void OnWelcomed(int gen, ClusterClientActor.Welcomed w)
    {
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (gen != _gen) return;
                ServerName = w.ServerName;
                LastError = null;
                State = ClusterState.Connected;
                Report(new ClusterActivity("welcomed", $"connected to {w.ServerName} ({ServerEndpoint})"));
            }
            finally { _gate.Release(); }
            RaiseChanged();
        });
    }

    private void OnClientEnded(int gen, ClientEnd end, string reason)
    {
        if (gen != Volatile.Read(ref _gen) || _clientEnd is not null) return;
        _clientEnd = end;
        _clientEndReason = reason;
        if (end is ClientEnd.Released or ClientEnd.Rejected)
            Report(new ClusterActivity(end == ClientEnd.Released ? "released" : "rejected", reason));
        // Leaving ends the system; OnClientTerminated decides what comes next.
        if (_system is { } system) _ = Akka.Cluster.Cluster.Get(system).LeaveAsync();
        _ = TerminateLaterAsync(gen, TimeSpan.FromSeconds(5));
    }

    private async Task TerminateLaterAsync(int gen, TimeSpan grace)
    {
        await Task.Delay(grace).ConfigureAwait(false);
        if (gen == Volatile.Read(ref _gen) && _system is { } s && !s.WhenTerminated.IsCompleted) await s.Terminate().ConfigureAwait(false);
    }

    private void OnClientTerminated(int gen)
    {
        if (gen != Volatile.Read(ref _gen)) return;
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (gen != _gen) return;
                var was = State;
                _system = null;
                _actor = null;
                BoundAddress = null;
                // No early return from here: Changed must be raised whatever the end was (a released client's
                // window has to leave its mini form — measured, it stayed small after a release).
                if (_clientEnd == ClientEnd.Rejected)
                    Fail($"the server refused this node: {_clientEndReason}");
                else if (_clientEnd == ClientEnd.Released)
                {
                    Mode = ClusterMode.Off;
                    State = ClusterState.Off;
                    ServerName = null;
                }
                else
                {
                    if (was == ClusterState.Connected)
                    {
                        _windowStartUtc = DateTime.UtcNow;
                        Report(new ClusterActivity("lost", $"lost {ServerName ?? "the server"} — retrying for {Span(RetryWindow)}"));
                    }
                    ScheduleRetryLocked(gen, was == ClusterState.Connected ? ClusterState.Reconnecting : was, null);
                }
            }
            finally { _gate.Release(); }
            RaiseChanged();
        });
    }

    private void ScheduleRetryLocked(int gen, ClusterState state, string? why)
    {
        if (why is not null) LastError = why;
        if (DateTime.UtcNow - _windowStartUtc >= RetryWindow)
        {
            PauseLocked();
            return;
        }
        State = state is ClusterState.Connected or ClusterState.Off or ClusterState.Failed ? ClusterState.Reconnecting : state;
        _ = Task.Run(async () =>
        {
            await Task.Delay(RetryPause).ConfigureAwait(false);
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (gen != _gen || Mode != ClusterMode.Client) return;
                AttemptLocked(State);
            }
            finally { _gate.Release(); }
            RaiseChanged();
        });
    }

    private void PauseLocked()
    {
        ++_gen;
        State = ClusterState.Paused;
        Report(new ClusterActivity("info", $"retries paused after {Span(RetryWindow)} — the server can wake this node"));
        StopUdp();
        _udp = new CancellationTokenSource();
        try
        {
            _ = LanBeacon.ListenForWakeAsync(_settings.WakePort, LanBeacon.UdpBindFor(_lastBind), _settings.ClusterKey, _settings.NodeId, OnWake, _udp.Token);
            WakeListening = true;
        }
        catch (Exception ex)
        {
            WakeListening = false;
            LastError = $"wake port {_settings.WakePort} is busy ({Root(ex).Message}) — only Join on this machine resumes it";
        }
    }

    private void OnWake(WakeCall call)
    {
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Mode != ClusterMode.Client || State != ClusterState.Paused) return;
                StopUdp();
                // The call is signed under the key, so its address is the server's own word: a server that moved
                // (a new DHCP lease) is followed.
                _settings.ServerHost = call.Port == ClusterSettings.DefaultServerPort ? call.Host : $"{call.Host}:{call.Port}";
                _settings.ServerPort = call.Port;
                _windowStartUtc = DateTime.UtcNow;
                LastError = null;
                Report(new ClusterActivity("info", $"woken by {call.ServerName} — joining {call.Host}:{call.Port}"));
                AttemptLocked(ClusterState.Joining);
            }
            finally { _gate.Release(); }
            RaiseChanged();
        });
    }

    /// <summary>
    /// The server address a wake call last pointed at, to keep in the settings (null when unchanged) — the page saves it.
    /// </summary>
    public string CurrentServerHost => _settings.ServerHost;

    // ── both ──

    /// <summary>Stop: a server stops serving; a client stops joining (or leaves) and does not wait for wake calls.</summary>
    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync(sayBye: true).ConfigureAwait(false);
            Mode = ClusterMode.Off;
            State = ClusterState.Off;
            LastError = null;
            ServerName = null;
            ServerEndpoint = null;
        }
        finally { _gate.Release(); }
        RaiseChanged();
    }

    private async Task StopCoreAsync(bool sayBye)
    {
        ++_gen;
        StopUdp();
        if (_system is not { } system) return;
        if (sayBye && Mode == ClusterMode.Client && State == ClusterState.Connected && _actor is { } actor)
        {
            actor.Tell(new ClusterClientActor.SayBye("stopped by the person at this machine"));
            await Task.Delay(300).ConfigureAwait(false);   // the bye goes out before the leave
        }
        try
        {
            var leave = Akka.Cluster.Cluster.Get(system).LeaveAsync();
            await Task.WhenAny(leave, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        }
        catch { }
        await TerminateAsync().ConfigureAwait(false);
        BoundAddress = null;
    }

    private async Task TerminateAsync()
    {
        var system = _system;
        _system = null;
        _actor = null;
        if (system is null) return;
        try { await Task.WhenAny(system.Terminate(), Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false); }
        catch { }
    }

    private void StopUdp()
    {
        _udp?.Cancel();
        _udp?.Dispose();
        _udp = null;
        WakeListening = false;
        DiscoveryOpen = false;
    }

    private void Fail(string why)
    {
        ++_gen;
        StopUdp();
        LastError = why;
        State = ClusterState.Failed;
        Report(new ClusterActivity("info", why));
    }

    private void Report(ClusterActivity a)
    {
        AppLogger.Log($"[Cluster] {a.Kind}: {a.Text}");
        try { Activity?.Invoke(a); } catch { }
        if (a.Kind is "admitted" or "lost" or "left" or "unreachable" or "reachable" or "rejected") RaiseChanged();
    }

    private void Remember(ClusterKnownNode node) => _remember?.Invoke(node);

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch { }
    }

    private static string Span(TimeSpan t) => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} min" : $"{t.TotalSeconds:0} s";

    private static Exception Root(Exception ex) => ex is AggregateException a ? a.GetBaseException() : ex.InnerException ?? ex;

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
