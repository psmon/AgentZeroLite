using System.Runtime.Versioning;

namespace Agent.Common.Capture.Windows;

/// <summary>The facts about a target window the capture page shows and the strategies branch on.</summary>
public sealed record CaptureWindow(
    long Hwnd, string ClassName, string Title, string ProcessName, int ProcessId,
    int Left, int Top, int Width, int Height, int Style, int ExStyle, bool Visible, bool Enabled, ChatApp App)
{
    [SupportedOSPlatform("windows")]
    public static CaptureWindow? Read(long hwnd)
    {
        var h = (IntPtr)hwnd;
        if (h == IntPtr.Zero || !CaptureNative.IsWindow(h)) return null;
        var cls = CaptureNative.ClassName(h);
        var proc = CaptureNative.ProcessName(h);
        var title = CaptureNative.Title(h);
        CaptureNative.GetWindowRect(h, out var r);
        CaptureNative.GetWindowThreadProcessId(h, out var pid);
        return new CaptureWindow(hwnd, cls, title, proc, (int)pid, r.Left, r.Top, r.Width, r.Height,
            CaptureNative.GetWindowLong(h, CaptureNative.GWL_STYLE), CaptureNative.GetWindowLong(h, CaptureNative.GWL_EXSTYLE),
            CaptureNative.IsWindowVisible(h), CaptureNative.IsWindowEnabled(h), ChatApps.Detect(cls, proc, title));
    }

    public string Describe() => $"""
        Handle:    0x{Hwnd:X8}
        Class:     {ClassName}
        Title:     {Title}
        Rect:      ({Left},{Top}) {Width}x{Height}
        Process:   {ProcessName} (PID {ProcessId})
        Style:     0x{Style:X8} / ex 0x{ExStyle:X8}
        Visible:   {Visible} · Enabled: {Enabled}
        App:       {App.Label}{(App.IsChat ? " (chat)" : "")}
        """;
}

/// <summary>One window in the page's "chat windows" list.</summary>
public sealed record ChatWindowItem(long Hwnd, string Title, string Process, ChatApp App)
{
    public string Label => $"{App.Label} — {Title}";
}

/// <summary>Finding the window to capture: under the picker, or from the list of open chat windows.</summary>
[SupportedOSPlatform("windows")]
public static class CaptureWindowPicker
{
    /// <summary>The top-level window under the pointer, the deepest child there, and the point (screen pixels).</summary>
    public static (long Root, long Child, int X, int Y) UnderCursor()
    {
        var (root, child, pt) = CaptureNative.WindowUnderCursor();
        return ((long)root, (long)child, pt.X, pt.Y);
    }

    /// <summary>Open Teams, Slack and KakaoTalk windows (or every titled window with <paramref name="all"/>).</summary>
    public static IReadOnlyList<ChatWindowItem> List(bool all = false)
    {
        var os = new Agent.Common.Os.WindowsOsControl();
        return os.ListWindows()
            .Select(w => new ChatWindowItem(w.Hwnd, w.Title, w.Process, ChatApps.Detect(w.ClassName, w.Process, w.Title)))
            .Where(w => all || w.App.IsChat)
            .OrderBy(w => w.App.Kind == ChatAppKind.Other ? 1 : 0).ThenBy(w => w.App.Label).ThenBy(w => w.Title)
            .ToList();
    }

    /// <summary>Bring a window to the front (restoring it), with Windows' foreground rules worked around.</summary>
    public static bool BringToFront(long hwnd) => new Agent.Common.Os.WindowsOsControl().Activate(hwnd);
}
