namespace Agent.Common.Capture;

/// <summary>The chat programs the capture knows by name — each needs its own reading strategy.</summary>
public enum ChatAppKind
{
    /// <summary>Not a known chat app: the generic strategies (UI Automation, then keyboard + clipboard).</summary>
    Other,
    /// <summary>KakaoTalk: native controls whose messages UI Automation does not expose — read by Ctrl+A / Ctrl+C.</summary>
    KakaoTalk,
    /// <summary>Microsoft Teams (classic or new): a Chromium/WebView2 window, read through UI Automation.</summary>
    Teams,
    /// <summary>Slack: Electron, read through UI Automation.</summary>
    Slack,
}

/// <summary>How the window draws itself, which decides where its text can be found.</summary>
public enum UiFramework
{
    Native,
    Chromium,
    Flutter,
}

/// <summary>What a window is, for the capture: the app, its UI framework, and a label for people.</summary>
public sealed record ChatApp(ChatAppKind Kind, UiFramework Framework, string Label)
{
    /// <summary>Chat apps put the newest message at the bottom, so their capture scrolls up.</summary>
    public CaptureDirection DefaultDirection => Kind == ChatAppKind.Other ? CaptureDirection.Down : CaptureDirection.Up;

    public bool IsChat => Kind != ChatAppKind.Other;
}

/// <summary>
/// Recognizes Teams, Slack and KakaoTalk windows (and Chromium / Flutter frameworks) from a
/// window's class name, process name and title. The class names are the WPF Scrap page's
/// lists; the process names were read off the running apps.
/// </summary>
public static class ChatApps
{
    /// <summary>Window classes drawn by Chromium / Electron / WebView2 — UI Automation reaches their DOM.</summary>
    public static readonly IReadOnlySet<string> ChromiumClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Chrome_WidgetWin_1", "Chrome_WidgetWin_0", "TeamsWebView", "CefBrowserWindow", "WebView2", "Chrome_RenderWidgetHostHWND",
    };

    private static readonly HashSet<string> FlutterClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "FLUTTER_RUNNER_WIN32_WINDOW", "FLUTTERWINDOW",
    };

    /// <summary>Electron apps by process name, for windows whose class does not say so.</summary>
    private static readonly string[] ElectronProcessHints =
        ["electron", "teams", "ms-teams", "slack", "discord", "code", "spotify", "notion", "obsidian", "figma", "postman"];

    /// <summary>KakaoTalk's windows are all <c>EVA_Window…</c> (main list, each chat room).</summary>
    public static bool IsKakaoClass(string className) => className.StartsWith("EVA_Window", StringComparison.OrdinalIgnoreCase);

    public static ChatApp Detect(string className, string processName, string? title = null)
    {
        className ??= "";
        processName ??= "";
        var framework = FrameworkOf(className, processName);

        if (IsKakaoClass(className) || processName.Equals("KakaoTalk", StringComparison.OrdinalIgnoreCase))
            return new ChatApp(ChatAppKind.KakaoTalk, UiFramework.Native, "KakaoTalk");
        if (processName.Equals("ms-teams", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("Teams", StringComparison.OrdinalIgnoreCase)
            || className.Equals("TeamsWebView", StringComparison.OrdinalIgnoreCase))
            return new ChatApp(ChatAppKind.Teams, UiFramework.Chromium, "Microsoft Teams");
        if (processName.Equals("slack", StringComparison.OrdinalIgnoreCase))
            return new ChatApp(ChatAppKind.Slack, UiFramework.Chromium, "Slack");

        var label = framework switch
        {
            UiFramework.Chromium => "Chromium / Electron",
            UiFramework.Flutter => "Flutter",
            _ => "Native",
        };
        return new ChatApp(ChatAppKind.Other, framework, label);
    }

    public static UiFramework FrameworkOf(string className, string processName)
    {
        if (FlutterClasses.Contains(className) || processName.Contains("flutter", StringComparison.OrdinalIgnoreCase))
            return UiFramework.Flutter;
        if (ChromiumClasses.Contains(className)) return UiFramework.Chromium;
        foreach (var hint in ElectronProcessHints)
            if (processName.Contains(hint, StringComparison.OrdinalIgnoreCase)) return UiFramework.Chromium;
        return UiFramework.Native;
    }

    /// <summary>Process names of the three chat apps, for a "chat windows" list.</summary>
    public static readonly IReadOnlyList<string> ChatProcesses = ["ms-teams", "Teams", "slack", "KakaoTalk"];
}
