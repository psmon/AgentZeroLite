using System.Text.Json;
using Agent.Common.Chat;
using Agent.Common.Cluster;
using Xunit;
using Xunit.Abstractions;

namespace ZeroCommon.Tests.Cluster;

/// <summary>
/// Against a real AgentZero GUI in another process (skipped unless the environment names one). Two directions:
/// <list type="bullet">
/// <item><c>AGENTZERO_CLUSTER_LIVE_JOIN=host:port</c> — the GUI serves; this test joins as client <c>live-client</c>
/// and stays for <c>AGENTZERO_CLUSTER_LIVE_HOLD</c> seconds (default 60) while a script drives it through the GUI's
/// <c>-cli cluster …</c>; whatever was typed or pressed is printed.</item>
/// <item><c>AGENTZERO_CLUSTER_LIVE_SERVE=port</c> — this test serves on 127.0.0.1; the GUI joins it
/// (<c>-cli cluster join 127.0.0.1:port</c>); the test lists the GUI's real tabs, reads one screen, then releases it.</item>
/// </list>
/// Both need <c>AGENTZERO_CLUSTER_LIVE_KEY</c>, the key the GUI holds.
/// </summary>
[Trait("Category", "Live")]
public class ClusterLiveTests(ITestOutputHelper output)
{
    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    /// <summary>
    /// Setup for a two-GUI run: run under <c>AGENTZEROLITE_PROFILE=&lt;profile&gt;</c> with
    /// <c>AGENTZERO_CLUSTER_LIVE_WORKSPACE=&lt;folder&gt;</c> — creates that profile's database and one workspace
    /// <c>zero-test</c> on the folder, so a Debug instance starts with nothing of the person's.
    /// </summary>
    [SkippableFact]
    public void Prepares_a_test_profile_with_a_zero_test_workspace()
    {
        var folder = Env("AGENTZERO_CLUSTER_LIVE_WORKSPACE");
        Skip.If(folder.Length == 0, "AGENTZERO_CLUSTER_LIVE_WORKSPACE not set");
        Skip.If(Agent.Common.Platform.AppPaths.Profile is null, "run under AGENTZEROLITE_PROFILE — never the release's data");
        Directory.CreateDirectory(folder);
        Agent.Common.Data.AppDbContext.InitializeDatabase();
        using var db = new Agent.Common.Data.AppDbContext();
        if (!db.CliGroups.Any(g => g.DisplayName == "zero-test"))
        {
            db.CliGroups.Add(new Agent.Common.Data.Entities.CliGroup { DirectoryPath = folder, DisplayName = "zero-test" });
            db.SaveChanges();
        }
        output.WriteLine($"profile {Agent.Common.Platform.AppPaths.DataRoot}: workspaces {db.CliGroups.Count()}");
    }

    [SkippableFact]
    public async Task Joins_a_gui_server_and_is_driven_by_it()
    {
        var join = Env("AGENTZERO_CLUSTER_LIVE_JOIN");
        Skip.If(join.Length == 0, "AGENTZERO_CLUSTER_LIVE_JOIN not set");
        var hold = int.TryParse(Env("AGENTZERO_CLUSTER_LIVE_HOLD"), out var h) ? h : 60;
        var terminals = new ClusterNodeTests.FakeTerminals();
        await using var node = new ClusterNode(terminals);
        node.Activity += a => output.WriteLine($"[live-client] {a.Kind}: {a.Text}");
        ClusterSettings.TryParseServer(join, ClusterSettings.DefaultServerPort, out var host, out var port);
        await node.JoinAsync(new ClusterSettings
        {
            Mode = ClusterMode.Client, NodeId = "live-client", NodeName = "live-client", ServerHost = join, ServerPort = port,
            BindAddress = host, WakePort = ClusterRulesTests.FreeUdpPort(), ClusterKey = Env("AGENTZERO_CLUSTER_LIVE_KEY"),
        });
        var until = DateTime.UtcNow.AddSeconds(30);
        while (node.State != ClusterState.Connected && DateTime.UtcNow < until) await Task.Delay(200);
        Assert.Equal(ClusterState.Connected, node.State);
        output.WriteLine($"connected to {node.ServerName} as {node.BoundAddress}");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "az-cluster-live.ready"), node.BoundAddress);

        until = DateTime.UtcNow.AddSeconds(hold);
        while (DateTime.UtcNow < until && node.State == ClusterState.Connected) await Task.Delay(250);
        lock (terminals.Inputs) output.WriteLine("inputs: " + string.Join(" | ", terminals.Inputs));
        lock (terminals.Inputs) File.WriteAllText(Path.Combine(Path.GetTempPath(), "az-cluster-live.inputs"), string.Join("\n", terminals.Inputs));
        output.WriteLine($"end state: {node.State}");
    }

    [SkippableFact]
    public async Task Serves_and_drives_a_gui_client()
    {
        var serve = Env("AGENTZERO_CLUSTER_LIVE_SERVE");
        Skip.If(serve.Length == 0, "AGENTZERO_CLUSTER_LIVE_SERVE not set");
        await using var node = new ClusterNode(null);
        node.Activity += a => output.WriteLine($"[live-server] {a.Kind}: {a.Text}");
        await node.StartServerAsync(new ClusterSettings
        {
            Mode = ClusterMode.Server, NodeId = "live-server", NodeName = "live-server", BindAddress = "127.0.0.1",
            ServerPort = int.Parse(serve), DiscoveryPort = ClusterRulesTests.FreeUdpPort(), ClusterKey = Env("AGENTZERO_CLUSTER_LIVE_KEY"),
            WakeKnownOnStart = false,
        });
        Assert.Equal(ClusterState.Serving, node.State);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "az-cluster-live.ready"), node.BoundAddress);

        ClusterNodeView? client = null;
        var until = DateTime.UtcNow.AddSeconds(90);
        while (client is null && DateTime.UtcNow < until)
        {
            client = (await node.NodesAsync()).FirstOrDefault(n => n.State == "connected");
            if (client is null) await Task.Delay(500);
        }
        Assert.NotNull(client);
        output.WriteLine($"client: {client.Name} ({client.Os} {client.Version}) at {client.Address}");

        var ws = await node.AskAsync(client.NodeId, ClusterCommandKinds.Workspaces);
        Assert.True(ws.Ok, ws.Error);
        var list = JsonSerializer.Deserialize<List<ChatWorkspace>>(ws.Json!)!;
        foreach (var w in list)
            output.WriteLine($"  {w.Name}: " + string.Join(", ", w.Tabs.Select(t => $"{t.Title}[{t.State}]")));
        var started = list.SelectMany(w => w.Tabs).FirstOrDefault(t => t.Started);
        if (started is not null)
        {
            var screen = await node.AskAsync(client.NodeId, ClusterCommandKinds.Screen, started.Uid);
            Assert.True(screen.Ok, screen.Error);
            var text = JsonSerializer.Deserialize<string>(screen.Json!) ?? "";
            output.WriteLine($"screen of {started.Workspace}/{started.Title}: {text.Length} chars");
        }

        var hold = int.TryParse(Env("AGENTZERO_CLUSTER_LIVE_HOLD"), out var h) ? h : 10;
        await Task.Delay(TimeSpan.FromSeconds(hold));   // the mini form is on screen meanwhile
        var release = await node.AskAsync(client.NodeId, ClusterCommandKinds.Release);
        Assert.True(release.Ok, release.Error);
        await Task.Delay(3000);
        output.WriteLine("released");
    }
}
