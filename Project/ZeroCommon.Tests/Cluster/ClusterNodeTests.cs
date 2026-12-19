using System.Collections.Concurrent;
using System.Text.Json;
using Agent.Common.Agents;
using Agent.Common.Chat;
using Agent.Common.Cluster;
using Agent.Common.Services;
using Xunit;
using Xunit.Abstractions;

namespace ZeroCommon.Tests.Cluster;

/// <summary>
/// A real two-node cluster on loopback (two actor systems in this process): admission by key, the server driving the
/// client's terminals, a wrong key, leaving, and the client's retry window → pause → wake.
/// </summary>
[Trait("Category", "Network")]
public class ClusterNodeTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Key = "ABCD-EFGH-JKLM";
    private readonly List<ClusterNode> _nodes = [];
    private readonly ConcurrentDictionary<string, ClusterKnownNode> _known = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var n in _nodes) await n.DisposeAsync();
    }

    private ClusterSettings ServerSettings(int port) => new()
    {
        Mode = ClusterMode.Server, NodeId = "server-1", NodeName = "desk-server", BindAddress = "127.0.0.1",
        ServerPort = port, DiscoveryPort = ClusterRulesTests.FreeUdpPort(), ClusterKey = Key, WakeKnownOnStart = false,
    };

    private static ClusterSettings ClientSettings(int serverPort, string key = Key) => new()
    {
        Mode = ClusterMode.Client, NodeId = "client-1", NodeName = "laptop", BindAddress = "127.0.0.1",
        ServerHost = $"127.0.0.1:{serverPort}", ServerPort = serverPort, WakePort = ClusterRulesTests.FreeUdpPort(), ClusterKey = key,
    };

    private ClusterNode Server()
    {
        var n = new ClusterNode(null, k => _known[k.NodeId] = k, () => _known.Values.ToList());
        n.Activity += a => output.WriteLine($"[server] {a.Kind}: {a.Text}");
        _nodes.Add(n);
        return n;
    }

    private ClusterNode Client(FakeTerminals? terminals = null, TimeSpan? window = null)
    {
        var n = new ClusterNode(terminals ?? new FakeTerminals()) { RetryWindow = window ?? TimeSpan.FromMinutes(10), RetryPause = TimeSpan.FromSeconds(1) };
        n.Activity += a => output.WriteLine($"[client] {a.Kind}: {a.Text}");
        _nodes.Add(n);
        return n;
    }

    private static async Task WaitFor(Func<bool> condition, TimeSpan timeout, string what)
    {
        var until = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"timed out waiting for: {what}");
            await Task.Delay(200);
        }
    }

    [Fact]
    public async Task A_client_with_the_key_is_admitted_and_driven_by_the_server()
    {
        var port = ClusterRulesTests.FreeTcpPort();
        var server = Server();
        await server.StartServerAsync(ServerSettings(port));
        Assert.Equal(ClusterState.Serving, server.State);

        var terminals = new FakeTerminals();
        var client = Client(terminals);
        await client.JoinAsync(ClientSettings(port));
        await WaitFor(() => client.State == ClusterState.Connected, TimeSpan.FromSeconds(30), "client connected");
        Assert.Equal("desk-server", client.ServerName);

        var nodes = await server.NodesAsync();
        var node = Assert.Single(nodes, n => n.State == "connected");
        Assert.Equal("laptop", node.Name);
        Assert.True(_known.ContainsKey("client-1"));

        var ws = await server.AskAsync("client-1", ClusterCommandKinds.Workspaces);
        Assert.True(ws.Ok, ws.Error);
        var list = JsonSerializer.Deserialize<List<ChatWorkspace>>(ws.Json!)!;
        Assert.Equal("u1", list[0].Tabs[0].Uid);

        var screen = await server.AskAsync("client-1", ClusterCommandKinds.Screen, "u1");
        Assert.True(screen.Ok, screen.Error);
        Assert.Equal("PS C:\\> ", JsonSerializer.Deserialize<string>(screen.Json!));

        Assert.True((await server.AskAsync("client-1", ClusterCommandKinds.Send, "u1", "dir")).Ok);
        Assert.True((await server.AskAsync("client-1", ClusterCommandKinds.Key, "u1", "Interrupt")).Ok);
        Assert.Equal(["text:dir", "key:Interrupt"], terminals.Inputs);

        var bad = await server.AskAsync("client-1", ClusterCommandKinds.Key, "u1", "Format-C");
        Assert.False(bad.Ok);
        var gone = await server.AskAsync("client-1", ClusterCommandKinds.Screen, "nope");
        Assert.False(gone.Ok);

        // The person at the client stops joining: the server hears a goodbye, not a lost node.
        var left = new TaskCompletionSource<ClusterActivity>();
        server.Activity += a => { if (a.Kind is "left" or "lost") left.TrySetResult(a); };
        await client.StopAsync();
        Assert.Equal(ClusterState.Off, client.State);
        var how = await left.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("left", how.Kind);
        Assert.False(client.WakeListening);
    }

    [Fact]
    public async Task The_server_opens_and_closes_a_terminal_on_the_client()
    {
        var port = ClusterRulesTests.FreeTcpPort();
        var server = Server();
        await server.StartServerAsync(ServerSettings(port));
        var client = Client();
        await client.JoinAsync(ClientSettings(port));
        await WaitFor(() => client.State == ClusterState.Connected, TimeSpan.FromSeconds(30), "client connected");

        var defs = await server.AskAsync("client-1", ClusterCommandKinds.Definitions);
        Assert.True(defs.Ok, defs.Error);
        Assert.Contains(JsonSerializer.Deserialize<List<ChatDefinition>>(defs.Json!)!, d => d.Name == "Claude");

        var opened = await server.AskAsync("client-1", ClusterCommandKinds.NewTab, arg: new NewTabArg("infra", 5).ToJson());
        Assert.True(opened.Ok, opened.Error);
        var uid = JsonDocument.Parse(opened.Json!).RootElement.GetProperty("uid").GetString()!;
        var ws = await server.AskAsync("client-1", ClusterCommandKinds.Workspaces);
        Assert.Contains(uid, ws.Json);

        Assert.False((await server.AskAsync("client-1", ClusterCommandKinds.NewTab, arg: new NewTabArg("infra", 99).ToJson())).Ok);
        Assert.False((await server.AskAsync("client-1", ClusterCommandKinds.NewTab, arg: "not json")).Ok);

        Assert.True((await server.AskAsync("client-1", ClusterCommandKinds.Close, uid)).Ok);
        Assert.DoesNotContain(uid, (await server.AskAsync("client-1", ClusterCommandKinds.Workspaces)).Json);
        Assert.False((await server.AskAsync("client-1", ClusterCommandKinds.Close, uid)).Ok);
    }

    /// <summary>2026-12-20: what the server's Discord gateway needs beyond the terminal view — start, sessions, the answer.</summary>
    [Fact]
    public async Task The_server_starts_a_clients_tab_and_reads_its_sessions_and_answer()
    {
        var port = ClusterRulesTests.FreeTcpPort();
        var server = Server();
        await server.StartServerAsync(ServerSettings(port));
        var terminals = new FakeTerminals();
        var client = Client(terminals);
        await client.JoinAsync(ClientSettings(port));
        await WaitFor(() => client.State == ClusterState.Connected, TimeSpan.FromSeconds(30), "client connected");

        var sessions = await server.AskAsync("client-1", ClusterCommandKinds.Sessions, "u1");
        Assert.True(sessions.Ok, sessions.Error);
        Assert.Equal("fix the login", JsonSerializer.Deserialize<List<ChatSession>>(sessions.Json!)!.Single().Headline);

        Assert.True((await server.AskAsync("client-1", ClusterCommandKinds.Start, "u1", "s1")).Ok);
        Assert.True((await server.AskAsync("client-1", ClusterCommandKinds.Start, "u1")).Ok);
        Assert.False((await server.AskAsync("client-1", ClusterCommandKinds.Start, "nope")).Ok);
        lock (terminals.Inputs) Assert.Equal(["start:s1", "start:new"], terminals.Inputs.Where(i => i.StartsWith("start:")).ToArray());

        var reply = await server.AskAsync("client-1", ClusterCommandKinds.Reply, "u1");
        Assert.True(reply.Ok, reply.Error);
        Assert.Equal("all 3 tests pass", JsonSerializer.Deserialize<AgentReply>(reply.Json!)!.Text);
        Assert.Equal("null", (await server.AskAsync("client-1", ClusterCommandKinds.Reply, "nope")).Json);

        // Right-click → Rename… on the server: the client renames its own tab; its checks come back as the error.
        Assert.True((await server.AskAsync("client-1", ClusterCommandKinds.Rename, "u1", " build bot ")).Ok);
        var blank = await server.AskAsync("client-1", ClusterCommandKinds.Rename, "u1", "  ");
        Assert.Equal((false, "a tab needs a name"), (blank.Ok, blank.Error));
        Assert.False((await server.AskAsync("client-1", ClusterCommandKinds.Rename, "nope", "x")).Ok);
        lock (terminals.Inputs) Assert.Contains("rename:build bot", terminals.Inputs);
    }

    [Fact]
    public async Task A_released_client_turns_off_and_tells_its_window()
    {
        var port = ClusterRulesTests.FreeTcpPort();
        var server = Server();
        await server.StartServerAsync(ServerSettings(port));
        var client = Client();
        await client.JoinAsync(ClientSettings(port));
        await WaitFor(() => client.State == ClusterState.Connected, TimeSpan.FromSeconds(30), "client connected");

        // The window leaves its mini form on Changed: it must come with the Off state (measured: it did not).
        var offRaised = new TaskCompletionSource();
        client.Changed += () => { if (client.State == ClusterState.Off) offRaised.TrySetResult(); };
        var serverSaid = new TaskCompletionSource<ClusterActivity>();
        server.Activity += a => { if (a.Kind is "left" or "lost") serverSaid.TrySetResult(a); };

        Assert.True((await server.AskAsync("client-1", ClusterCommandKinds.Release)).Ok);
        await offRaised.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(ClusterMode.Off, client.Mode);
        var said = await serverSaid.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("left", said.Kind);
        Assert.Contains("released", said.Text);
    }

    [Fact]
    public async Task A_client_with_the_wrong_key_is_refused_and_does_not_retry()
    {
        var port = ClusterRulesTests.FreeTcpPort();
        var server = Server();
        await server.StartServerAsync(ServerSettings(port));
        var client = Client();
        await client.JoinAsync(ClientSettings(port, key: "ZZZZ-ZZZZ-ZZZZ"));
        await WaitFor(() => client.State == ClusterState.Failed, TimeSpan.FromSeconds(30), "client refused");
        Assert.Contains("wrong cluster key", client.LastError);
        Assert.DoesNotContain(await server.NodesAsync(), n => n.State == "connected");
    }

    [Fact]
    public async Task A_lost_client_retries_for_its_window_then_pauses_until_the_server_wakes_it()
    {
        var port = ClusterRulesTests.FreeTcpPort();
        var settings = ServerSettings(port);
        var server = Server();
        await server.StartServerAsync(settings);
        var client = Client(window: TimeSpan.FromSeconds(8));
        await client.JoinAsync(ClientSettings(port));
        await WaitFor(() => client.State == ClusterState.Connected, TimeSpan.FromSeconds(30), "client connected");

        await server.StopAsync();
        await WaitFor(() => client.State == ClusterState.Reconnecting, TimeSpan.FromSeconds(30), "client reconnecting");
        await WaitFor(() => client.State == ClusterState.Paused, TimeSpan.FromSeconds(40), "client paused");
        Assert.True(client.WakeListening);

        await server.StartServerAsync(settings);
        Assert.Equal(ClusterState.Serving, server.State);
        Assert.True(await server.WakeAsync("client-1") > 0);
        await WaitFor(() => client.State == ClusterState.Connected, TimeSpan.FromSeconds(40), "client woken and connected");
    }

    internal sealed class FakeTerminals : IChatTerminals
    {
        public List<string> Inputs { get; } = [];
        private static readonly ChatTab Tab = new("u1", "infra", "pwsh", "PW7", true, "idle");
        private readonly List<ChatTab> _opened = [];

        public IReadOnlyList<ChatWorkspace> Workspaces() { lock (_opened) return [new ChatWorkspace("infra", "C:\\infra", [Tab, .. _opened])]; }
        public ChatTab? Find(string uid) { lock (_opened) return uid == "u1" ? Tab : _opened.FirstOrDefault(t => t.Uid == uid); }
        public string? Screen(string uid) => uid == "u1" ? "PS C:\\> " : null;
        public bool SendText(string uid, string text) { if (uid != "u1") return false; lock (Inputs) Inputs.Add("text:" + text); return true; }
        public bool SendKey(string uid, TerminalControl key) { if (uid != "u1") return false; lock (Inputs) Inputs.Add("key:" + key); return true; }
        public Task<bool> ChooseAsync(string uid, int optionIndex) => Task.FromResult(uid == "u1");
        public IReadOnlyList<ChatDefinition> Definitions() => [new ChatDefinition(1, "CMD", null), new ChatDefinition(5, "Claude", "claude")];
        public Task<(string? Uid, string? Error)> NewTabAsync(string workspace, int definitionId, ResumeChoice resume)
        {
            if (workspace != "infra") return Task.FromResult<(string?, string?)>((null, $"no workspace {workspace}"));
            var def = Definitions().First(d => d.Id == definitionId);
            var tab = new ChatTab("n" + Guid.NewGuid().ToString("N")[..6], workspace, def.Name, def.Name, true, "running");
            lock (_opened) _opened.Add(tab);
            return Task.FromResult<(string?, string?)>((tab.Uid, null));
        }
        public Task<string?> CloseTabAsync(string uid)
        {
            lock (_opened) return Task.FromResult<string?>(_opened.RemoveAll(t => t.Uid == uid) > 0 ? null : "no such tab");
        }
        public Task<string?> RenameTabAsync(string uid, string title)
        {
            if (uid != "u1") return Task.FromResult<string?>("that terminal is closed");
            if (title.Trim().Length == 0) return Task.FromResult<string?>("a tab needs a name");
            lock (Inputs) Inputs.Add("rename:" + title.Trim());
            return Task.FromResult<string?>(null);
        }
        public Task<string?> StartAsync(string uid, ResumeChoice resume)
        {
            if (uid != "u1") return Task.FromResult<string?>("that terminal is closed");
            lock (Inputs) Inputs.Add("start:" + (resume.SessionId ?? "new"));
            return Task.FromResult<string?>(null);
        }
        public Task<IReadOnlyList<ChatSession>> SessionsAsync(string uid) => Task.FromResult<IReadOnlyList<ChatSession>>(
            uid == "u1" ? [new ChatSession("s1", "fix the login", new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc), null, true, null)] : []);
        public Task<IReadOnlyList<ChatSession>> SessionsAsync(string workspace, int definitionId) => Task.FromResult<IReadOnlyList<ChatSession>>([]);
        public AgentReply? LastReply(string uid)
            => uid == "u1" ? new AgentReply("all 3 tests pass", new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc), "k1") : null;
    }
}
