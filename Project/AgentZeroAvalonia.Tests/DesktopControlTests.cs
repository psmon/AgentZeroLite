using System.Text.Json;
using Agent.Common.Llm;
using Agent.Common.Platform;
using AgentZeroAvalonia.Cli;
using AgentZeroAvalonia.Services;
using Xunit;

namespace AgentZeroAvalonia.Tests;

/// <summary>
/// The desktop tools' two gates: the build (DESKTOP_CONTROL, Windows download builds) and the
/// switch in Settings → LLM (off by default). Neither may be skipped by a model that simply names
/// a tool, and a build without them must say which edition has them.
/// </summary>
public class DesktopControlTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "az-desk-" + Guid.NewGuid().ToString("N"));
    private readonly IDisposable _profile;

    public DesktopControlTests()
    {
        Directory.CreateDirectory(_root);
        _profile = AppPaths.OverrideRoot(_root);
    }

    public void Dispose()
    {
        _profile.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Desktop_control_is_off_by_default()
        => Assert.False(new LlmRuntimeSettings().AgentDesktopControl);

    [Fact]
    public async Task With_the_switch_off_every_desktop_tool_refuses_and_names_the_switch()
    {
        LlmSettingsStore.Save(new LlmRuntimeSettings { AgentDesktopControl = false });
        Agent.Common.Llm.Tools.IAgentToolbelt host = new WorkspaceToolHost(() => [], () => null);

        foreach (var reply in new[]
        {
            await host.OsListWindowsAsync(null, CancellationToken.None),
            await host.OsElementTreeAsync(1, 5, "General", CancellationToken.None),
            await host.OsTypeTextAsync("hello", CancellationToken.None),
            await host.ChatReadAsync(1, false, null, 8000, CancellationToken.None),
        })
        {
            var root = JsonDocument.Parse(reply).RootElement;
            Assert.False(root.GetProperty("ok").GetBoolean());
            var error = root.GetProperty("error").GetString() ?? "";
            Assert.True(error.Contains("Desktop control", StringComparison.OrdinalIgnoreCase) || error.Contains("not available", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("needs Windows", StringComparison.OrdinalIgnoreCase), error);
        }
    }

    [Fact]
    public void A_build_without_chat_capture_says_which_edition_has_it()
    {
        var router = new CliCommandRouter(null) { Groups = () => [] };
        var reply = JsonDocument.Parse(router.HandleAsync("{\"command\":\"capture\",\"verb\":\"status\"}", CancellationToken.None).Result).RootElement;
        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Contains("download", reply.GetProperty("error").GetString());
    }
}
