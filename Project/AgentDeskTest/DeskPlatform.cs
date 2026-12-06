using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;

namespace AgentDeskTest;

/// <summary>
/// What the panel needs from the OS beyond Avalonia: it must never take the focus (the test's keys
/// would go into it) and never catch a click (the test's — or the person's — mouse goes through it).
/// One implementation per OS, picked at start; an OS without one gets <see cref="GenericDeskPlatform"/>.
/// </summary>
public interface IDeskPlatform
{
    string Name { get; }

    /// <summary>Make <paramref name="window"/> a no-focus, click-through overlay. Called once it has a handle.</summary>
    void MakeOverlay(Window window);

    /// <summary>Clicks pass through the panel (while the test runs) or reach it (the finished summary's ✕).</summary>
    void SetClickThrough(Window window, bool through);

    /// <summary>The window in front now (0 when the OS gives none) — recorded at "show".</summary>
    long FrontWindow();

    /// <summary>Bring <paramref name="window"/> back to the front. Null when it is in front; else why not.</summary>
    string? RestoreFocus(long window);

    /// <summary>
    /// The panel process has shown its window. Where the OS activated the panel's process anyway (macOS: the
    /// UI toolkit activates its app at launch), give the focus back to <paramref name="returnWindow"/> now —
    /// from inside the active process, which is the one allowed to hand activation on. True once there is
    /// nothing (more) to do; the panel asks again on its next ticks while it is false (the toolkit may
    /// activate a moment after the window opened).
    /// </summary>
    bool PanelStarted(long returnWindow) => true;

    public static IDeskPlatform Current { get; } =
        OperatingSystem.IsWindows() ? new WindowsDeskPlatform()
        : OperatingSystem.IsMacOS() ? new MacDeskPlatform()
        : new GenericDeskPlatform();
}

/// <summary>
/// Windows: extended styles. <c>WS_EX_NOACTIVATE</c> — never the foreground window, not even when
/// clicked; <c>WS_EX_TRANSPARENT</c> + <c>WS_EX_LAYERED</c> — clicks fall through to the window below
/// (TRANSPARENT alone only does so for windows of the same thread); <c>WS_EX_TOOLWINDOW</c> — no
/// taskbar button, no Alt+Tab entry. A layered window is invisible until it gets its alpha.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsDeskPlatform : IDeskPlatform
{
    public string Name => "windows";

    public void MakeOverlay(Window window)
    {
        if (window.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero) return;
        var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOPMOST;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        SetLayeredWindowAttributes(hwnd, 0, 238, LWA_ALPHA);
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Toggles WS_EX_TRANSPARENT only; the panel stays layered, topmost and NOACTIVATE, so clicking
    /// its ✕ still never takes the focus from the window the person is in.
    /// </summary>
    public void SetClickThrough(Window window, bool through)
    {
        if (window.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero) return;
        var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex = through ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public long FrontWindow() => GetForegroundWindow().ToInt64();

    /// <summary>
    /// Windows hands the foreground only to a process that has the right to take it; after a test
    /// drove another app, this one usually has not. A tapped Alt counts as input and unlocks it — the
    /// same move as AgentZero's OsControl.Activate, measured there. Checked afterwards, never assumed.
    /// </summary>
    public string? RestoreFocus(long window)
    {
        var h = new IntPtr(window);
        if (!IsWindow(h)) return "the window recorded at \"show\" is gone";
        if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return null;
        keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
        keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        SetForegroundWindow(h);
        Thread.Sleep(50);
        return GetForegroundWindow() == h ? null : "Windows kept another window in front";
    }

    private const int SW_RESTORE = 9;
    private const byte VK_MENU = 0x12;
    private const uint KEYEVENTF_KEYUP = 0x2;
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x00000008, WS_EX_TRANSPARENT = 0x00000020, WS_EX_TOOLWINDOW = 0x00000080,
        WS_EX_LAYERED = 0x00080000, WS_EX_NOACTIVATE = 0x08000000;
    private const uint LWA_ALPHA = 0x2;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

/// <summary>
/// Linux (and any OS without its own): Avalonia's topmost, not activated on show, and content that
/// takes no hits. Clicks on the panel itself are not passed through yet — keep the test's pointer
/// away from the lower-right corner there. (X11: an empty input shape is the natural next one.)
/// </summary>
internal sealed class GenericDeskPlatform : IDeskPlatform
{
    public string Name => OperatingSystem.IsMacOS() ? "macos (generic)" : OperatingSystem.IsLinux() ? "linux (generic)" : "generic";

    public void SetClickThrough(Window window, bool through)
    {
        window.IsHitTestVisible = !through;
        if (window.Content is Control c) c.IsHitTestVisible = !through;
    }

    public long FrontWindow() => 0;

    public string? RestoreFocus(long window) => "focus-back is not implemented on this OS yet";

    public void MakeOverlay(Window window)
    {
        window.IsHitTestVisible = false;
        if (window.Content is Control c) c.IsHitTestVisible = false;
    }
}
