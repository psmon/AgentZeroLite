using Akka.Actor;
using Agent.Common;
using Agent.Common.Actors;
using Agent.Common.Llm;
using Agent.Common.Llm.Tools;
using Agent.Common.Os;
using Agent.Common.Wearable;
using Agent.Common.Wearable.Actors;
using AgentZeroAvalonia.Actors;

namespace AgentZeroAvalonia.Services;

/// <summary>
/// AI mode's desktop tools — windows, the UI Automation tree, the mouse and keyboard, and
/// <c>chat_read</c> for Teams / Slack / KakaoTalk — so the agent can find a channel, open it, read
/// it and answer in it, as the WPF host's agent could. Compiled only with <c>DESKTOP_CONTROL</c>
/// (the Windows download builds: the Store MSIX passes <c>IncludeDesktopControl=false</c>), and
/// answering only while Settings → LLM → AGENT LOOP → <i>Desktop control</i>
/// (<see cref="LlmRuntimeSettings.AgentDesktopControl"/>, off by default) is on.
///
/// <para>The rules are the watch's: one <see cref="OsToolActor"/> (program names only for
/// <c>os_launch</c>, screenshots saved under <c>home/screenshots</c>, every action in
/// <c>logs/os-audit/aimode-*.jsonl</c>), spawned once for the host.</para>
/// </summary>
internal sealed partial class WorkspaceToolHost
{
    internal const string DesktopOffReason =
        "desktop control is off for AI mode — the user can turn it on in Settings → LLM → AGENT LOOP (AI MODE) → Desktop control";

    private static readonly TimeSpan OsTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ChatTimeout = OsToolActor.ChatScrollBudget + TimeSpan.FromSeconds(30);
    private static readonly object OsGate = new();
    private static IActorRef? _osActor;

    /// <summary>The host's one OS tool actor, made on first use (the actor system is up by then).</summary>
    private static IActorRef OsActor()
    {
        lock (OsGate)
        {
            if (_osActor is not null) return _osActor;
            var roots = new AllowedRootResolver(new WearableSettings().RootsWithHome().Take(1));
            _osActor = ActorSystemManager.System.ActorOf(
                Props.Create(() => new OsToolActor(OsControl.Create(), roots, true, new OsAuditLog("aimode", null), DesktopOffReason)),
                "aimode-os");
            return _osActor;
        }
    }

    /// <summary>On Windows, and switched on in the LLM settings (read per call, so the switch applies to a running chat).</summary>
    private static string? DesktopRefusal()
    {
        if (!OperatingSystem.IsWindows()) return "desktop control needs Windows";
        return LlmSettingsStore.Load().AgentDesktopControl ? null : DesktopOffReason;
    }

    private static async Task<string> AskOs(object message, CancellationToken ct, TimeSpan? timeout = null)
    {
        if (DesktopRefusal() is { } refusal) return ToolJson.Fail(refusal);
        try { return await OsActor().Ask<string>(message, timeout ?? OsTimeout, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return ToolJson.Fail($"{message.GetType().Name}: {ex.Message}"); }
    }

    public Task<string> OsListWindowsAsync(string? titleFilter, CancellationToken ct) => AskOs(new OsToolActor.ListWindows(titleFilter), ct);
    public Task<string> OsScreenshotAsync(long hwnd, bool grayscale, CancellationToken ct) => AskOs(new OsToolActor.Screenshot(hwnd, grayscale), ct);
    public Task<string> OsActivateAsync(long hwnd, CancellationToken ct) => AskOs(new OsToolActor.Activate(hwnd), ct);
    public Task<string> OsCloseWindowAsync(long hwnd, CancellationToken ct) => AskOs(new OsToolActor.CloseWindow(hwnd), ct);
    public Task<string> OsListScreensAsync(CancellationToken ct) => AskOs(new OsToolActor.ListScreens(), ct);
    public Task<string> OsMoveWindowAsync(long hwnd, int screen, bool maximize, CancellationToken ct) => AskOs(new OsToolActor.MoveWindow(hwnd, screen, maximize), ct);
    public Task<string> OsElementTreeAsync(long hwnd, int maxDepth, string? search, CancellationToken ct) => AskOs(new OsToolActor.ElementTree(hwnd, maxDepth, search), ct);
    public Task<string> OsMouseClickAsync(int x, int y, bool right, bool dbl, CancellationToken ct) => AskOs(new OsToolActor.Click(x, y, right, dbl), ct);
    public Task<string> OsKeyPressAsync(string keySpec, CancellationToken ct) => AskOs(new OsToolActor.Key(keySpec), ct);
    public Task<string> OsTypeTextAsync(string text, CancellationToken ct) => AskOs(new OsToolActor.TypeText(text), ct);
    public Task<string> OsLaunchAsync(string program, string? file, CancellationToken ct) => AskOs(new OsToolActor.Launch(program, file), ct);

    public Task<string> ChatReadAsync(long hwnd, bool scroll, string? since, int maxChars, CancellationToken ct)
        => AskOs(new OsToolActor.ChatRead(hwnd, scroll, since, maxChars), ct, scroll ? ChatTimeout : OsTimeout);
}
