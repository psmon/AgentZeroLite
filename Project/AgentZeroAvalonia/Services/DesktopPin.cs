using System.Text.Json.Nodes;
using Agent.Common;
using Agent.Common.Os;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AgentZeroAvalonia.Services;

/// <summary>
/// Keeps this app on one Windows virtual desktop — the single-monitor test loop, run like a
/// headless browser: the build under test lives on a "test" desktop (<c>--desktop 테스트</c> at launch,
/// or <c>-cli window desktop 테스트</c>) while the person and the coding agent stay on theirs. The agent
/// drives it over <c>-cli</c>, presses its buttons with <c>window press</c> and looks at it with
/// <c>window capture</c>; the person switches desktops when they want to see it. Neither the screen
/// nor the keyboard and mouse change hands.
///
/// <para>Only this process's windows can be moved (the documented API), so the app moves itself.
/// Once pinned, every window it opens later is put on the same desktop — a new top-level window
/// otherwise appears on the desktop the person is looking at.</para>
///
/// <para><b>Away, the app never activates a window</b> (<see cref="Away"/>: pinned, and the pinned
/// desktop is not the one on screen). Activating a window on another desktop is what makes Windows
/// switch the person's screen to it. Measured (build 26300) and found by the stack of each activation
/// (<see cref="Watch"/> still logs one), the four ways it happened:</para>
/// <list type="bullet">
/// <item>a window shown while away took the foreground on the hidden desktop, so the person's keys
/// went into it — such a window is now shown with <see cref="Window.ShowActivated"/> off (Avalonia reads
/// it in <c>ShowCore</c> after setting <c>IsVisible</c>, which is where it is turned off);</item>
/// <item>a modal dialog, when it closes, activates its owner — Avalonia's <c>ShowCore</c> registers
/// <c>owner.Activate()</c> on the dialog's close. Away, dialogs go through <see cref="ShowDialogAsync{T}"/>
/// (owned, not modal);</item>
/// <item>a web view that gets focus — the terminal is focused after a tab starts — hands it to WebView2,
/// which activates the window. Away, a <see cref="NativeWebView"/>'s focus is refused;</item>
/// <item>pressing a button through UI Automation (<c>InvokePattern</c>) activates its window first.
/// So the test presses buttons in-process (<see cref="Press"/>, the button's own automation peer),
/// never through UIA or input; and the host's own <c>Activate()</c> calls go through <see cref="Activate"/>.</item>
/// </list>
/// </summary>
internal static class DesktopPin
{
    private static Guid? _pinned;
    private static Window? _main;
    private static bool _installed;

    /// <summary>The desktop asked for at launch: <c>--desktop &lt;name|number&gt;</c>, else <c>AGENTZERO_DESKTOP</c>.</summary>
    public static string? Requested(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i].Equals("--desktop", StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        var env = Environment.GetEnvironmentVariable("AGENTZERO_DESKTOP");
        return string.IsNullOrWhiteSpace(env) ? null : env;
    }

    /// <summary>Moves <paramref name="main"/> to the desktop named by <paramref name="query"/> and pins the app there. Null on success.</summary>
    public static string? Move(Window main, string query, out VirtualDesktopInfo? desktop)
    {
        desktop = null;
        if (!OperatingSystem.IsWindows()) return "virtual desktops are a Windows feature";
        var all = VirtualDesktops.List();
        desktop = VirtualDesktops.Find(all, query);
        if (desktop is null)
            return all.Count == 0
                ? "no virtual desktops recorded (create one in Task View first)"
                : $"no desktop '{query}' — have: {string.Join(", ", all.Select(d => $"{d.Number} {d.Name}"))}";
        if (Handle(main) is not { } hwnd) return "the main window has no handle yet";
        if (VirtualDesktops.MoveWindow(hwnd, desktop.Id) is { } error) return error;
        _pinned = desktop.Id;
        _main = main;
        Install();
        foreach (var w in Windows().Where(w => !ReferenceEquals(w, main))) Follow(w);
        AppLogger.Log($"[Desktop] pinned to virtual desktop {desktop.Number} '{desktop.Name}'");
        return null;
    }

    private static void Install()
    {
        if (_installed) return;
        _installed = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
        {
            Follow(w);
            Watch(w);
        }, RoutingStrategies.Direct);
        if (_main is { } main) Watch(main);
        // A web view that gets focus hands it to WebView2 (ICoreWebView2Controller focus), which
        // activates the window: measured, the terminal focus posted after a tab starts switched the
        // screen. Away, the focus is refused before it gets there.
        InputElement.GettingFocusEvent.AddClassHandler<NativeWebView>((_, e) =>
        {
            if (Away) e.TryCancel();
        });
        Visual.IsVisibleProperty.Changed.AddClassHandler<Window>((w, e) =>
        {
            if (e.NewValue is not true || !w.ShowActivated || !Away) return;
            w.ShowActivated = false;
            // Show() runs synchronously after IsVisible; the window keeps its own setting for later.
            Dispatcher.UIThread.Post(() => w.ShowActivated = true);
        });
    }

    /// <summary>
    /// An activation while away is a path this class does not cover yet — it is what switches the
    /// person's screen. Logged with the stack, because the stack is how each path so far was found.
    /// </summary>
    private static void Watch(Window w) => w.Activated += (_, _) =>
    {
        if (!Away) return;
        AppLogger.Log($"[Desktop] '{w.Title}' was activated while on a hidden desktop — the screen follows it; caller:\n{Environment.StackTrace}");
    };

    /// <summary>Pinned to a desktop the person is not looking at — the app must not activate anything.</summary>
    public static bool Away =>
        _pinned is not null && _main is { } m && Handle(m) is { } h && VirtualDesktops.Where(h) is { OnCurrent: false };

    /// <summary>
    /// <see cref="Window.ShowDialog{TResult}(Window)"/>, except while <see cref="Away"/>: then the dialog is
    /// shown owned but not modal, and awaited until it closes (the result is null — read the dialog's
    /// own result). A modal dialog cannot be used away: Avalonia's <c>ShowCore</c> activates the owner
    /// when the dialog closes (<c>owner.Activate()</c> → <c>SetForegroundWindow</c>), and that switched
    /// the person's screen to the test desktop every time (measured).
    /// </summary>
    public static async Task<T?> ShowDialogAsync<T>(Window dialog, Window owner)
    {
        if (!Away) return await dialog.ShowDialog<T?>(owner);
        var closed = new TaskCompletionSource();
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.Show(owner);
        await closed.Task;
        return default;
    }

    /// <summary><see cref="Window.Activate"/>, except while <see cref="Away"/> (it would switch the person's screen).</summary>
    public static void Activate(Window w)
    {
        if (Away) return;
        w.Activate();
    }

    private static void Follow(Window w)
    {
        if (_pinned is not { } id || Handle(w) is not { } hwnd) return;
        if (VirtualDesktops.Where(hwnd) is { } at && at.Desktop == id) return;
        if (VirtualDesktops.MoveWindow(hwnd, id) is { } error)
            AppLogger.Log($"[Desktop] could not move '{w.Title}' to the pinned desktop: {error}");
    }

    private static IReadOnlyList<Window> Windows() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.ToList() ?? [];

    public static long? Handle(Window w) =>
        w.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero ? h.ToInt64() : null;

    // ── -cli window ──────────────────────────────────────────────────────────

    /// <summary>
    /// <c>-cli window status | desktop &lt;name|number&gt; | list | press &lt;button&gt; | capture [file.png]</c>,
    /// answered on the UI thread. <paramref name="title"/> (<c>--title</c>) picks the window for
    /// <c>press</c> / <c>capture</c> by part of its title; without it <c>capture</c> takes the main window and
    /// <c>press</c> looks in every window, newest first (a dialog before the window it belongs to).
    /// </summary>
    public static string Command(Window main, string verb, string arg, string title)
    {
        var reply = verb switch
        {
            "" or "status" => Status(main),
            "desktop" when arg.Trim().Length == 0 => Fail("usage: window desktop <name|number>"),
            "desktop" => Move(main, arg, out _) is { } error ? Fail(error) : Status(main),
            "list" => List(main),
            "press" when arg.Trim().Length == 0 => Fail("usage: window press <button text> [--title <window>]"),
            "press" => Press(arg.Trim(), title),
            "capture" => Capture(main, arg, title),
            _ => Fail($"unknown verb '{verb}' (status | desktop <name|number> | list | press <button> | capture [file.png])"),
        };
        return reply.ToJsonString();
    }

    private static JsonObject Fail(string error) => new() { ["ok"] = false, ["error"] = error };

    private static JsonObject Status(Window main)
    {
        var hwnd = Handle(main);
        var where = hwnd is { } h ? VirtualDesktops.Where(h) : null;
        var desktops = new JsonArray();
        foreach (var d in VirtualDesktops.List())
            desktops.Add(new JsonObject
            {
                ["number"] = d.Number, ["name"] = d.Name, ["id"] = d.Id.ToString(),
                ["current"] = d.IsCurrent, ["window"] = where?.Desktop == d.Id,
            });
        return new JsonObject
        {
            ["ok"] = true,
            ["hwnd"] = hwnd,
            ["title"] = main.Title,
            ["state"] = main.WindowState.ToString(),
            ["onCurrentDesktop"] = where?.OnCurrent,
            ["away"] = Away,
            ["pinned"] = _pinned is { } p ? VirtualDesktops.List().FirstOrDefault(d => d.Id == p)?.Name ?? p.ToString() : null,
            ["desktops"] = desktops,
        };
    }

    /// <summary>Every open window with the buttons a test can press in it.</summary>
    private static JsonObject List(Window main)
    {
        var windows = new JsonArray();
        foreach (var w in Windows())
        {
            var buttons = new JsonArray();
            foreach (var b in Buttons(w)) buttons.Add(new JsonObject { ["text"] = Text(b), ["enabled"] = b.IsEffectivelyEnabled });
            windows.Add(new JsonObject
            {
                ["title"] = w.Title,
                ["main"] = ReferenceEquals(w, main),
                ["active"] = w.IsActive,
                ["hwnd"] = Handle(w),
                ["buttons"] = buttons,
            });
        }
        return new JsonObject { ["ok"] = true, ["away"] = Away, ["windows"] = windows };
    }

    /// <summary>
    /// Presses a button by its text through the button's own automation peer — the click a person
    /// makes, raised in-process: no input, no focus, no activation (UIA from outside activates first).
    /// </summary>
    private static JsonObject Press(string text, string title)
    {
        var candidates = Windows().Reverse().Where(w => Matches(w, title)).ToList();
        if (candidates.Count == 0) return Fail(title.Length > 0 ? $"no open window titled like '{title}'" : "no open window");
        foreach (var w in candidates)
        {
            var button = Buttons(w).FirstOrDefault(b => string.Equals(Text(b), text, StringComparison.OrdinalIgnoreCase));
            if (button is null) continue;
            if (!button.IsEffectivelyEnabled) return Fail($"'{text}' in '{w.Title}' is disabled");
            if (ControlAutomationPeer.CreatePeerForElement(button).GetProvider<IInvokeProvider>() is not { } invoke)
                return Fail($"'{text}' in '{w.Title}' cannot be invoked");
            invoke.Invoke();
            AppLogger.Log($"[Desktop] -cli window press '{text}' in '{w.Title}'");
            return new JsonObject { ["ok"] = true, ["window"] = w.Title, ["pressed"] = Text(button) };
        }
        return Fail($"no button '{text}' in {string.Join(", ", candidates.Select(w => $"'{w.Title}'"))}");
    }

    private static JsonObject Capture(Window main, string path, string title)
    {
        if (!OperatingSystem.IsWindows()) return Fail("window capture is Windows-only");
        var window = title.Length == 0 ? main : Windows().Reverse().FirstOrDefault(w => Matches(w, title));
        if (window is null) return Fail($"no open window titled like '{title}'");
        if (Handle(window) is not { } hwnd) return Fail("the window has no handle yet");
        var shot = new WindowsOsControl().Capture(hwnd, grayscale: false, maxWidth: 3840, maxHeight: 2160);
        if (shot is null) return Fail("capture failed (minimized?)");
        path = path.Trim().Trim('"');
        if (path.Length == 0)
            path = Path.Combine(Path.GetTempPath(), $"agentzero-window-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, shot.Png);
        return new JsonObject
        {
            ["ok"] = true, ["window"] = window.Title, ["path"] = path, ["width"] = shot.Width, ["height"] = shot.Height,
            ["onCurrentDesktop"] = VirtualDesktops.Where(hwnd)?.OnCurrent,
        };
    }

    private static bool Matches(Window w, string title) =>
        title.Length == 0 || (w.Title?.Contains(title, StringComparison.OrdinalIgnoreCase) ?? false);

    private static IEnumerable<Button> Buttons(Window w) =>
        w.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && Text(b).Length > 0);

    private static string Text(Button b) => b.Content switch
    {
        string s => s.Trim(),
        TextBlock t => t.Text?.Trim() ?? "",
        _ => Avalonia.Automation.AutomationProperties.GetName(b)?.Trim() ?? "",
    };
}
