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
