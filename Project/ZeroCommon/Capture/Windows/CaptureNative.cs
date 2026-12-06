using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Agent.Common.Capture.Windows;

/// <summary>
/// user32 / kernel32 calls the capture makes: window facts, the pointer and wheel, keys, the
/// clipboard (read with OpenClipboard so no STA thread is needed — the capture runs on the
/// pool) and WM_VSCROLL for old Win32 edit boxes. Classic <c>DllImport</c>: ZeroCommon allows
/// no unsafe code.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class CaptureNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    public const int WHEEL_DELTA = 120;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004, MOUSEEVENTF_WHEEL = 0x0800;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const byte VK_CONTROL = 0x11, VK_A = 0x41, VK_C = 0x43, VK_HOME = 0x24, VK_END = 0x23, VK_PRIOR = 0x21, VK_NEXT = 0x22;
    public const uint WM_VSCROLL = 0x0115, WM_GETTEXT = 0x000D, WM_GETTEXTLENGTH = 0x000E;
    public const int SB_PAGEUP = 2, SB_PAGEDOWN = 3, SB_TOP = 6, SB_BOTTOM = 7;
    public const uint GA_ROOT = 2;
    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    private const uint CF_UNICODETEXT = 13;

    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, int data, IntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] private static extern IntPtr SendMessageText(IntPtr hwnd, uint msg, IntPtr w, StringBuilder l);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr mem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr mem);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr mem);

    public static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    public static string Title(IntPtr hwnd)
    {
        var len = GetWindowTextLength(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string ProcessName(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return ""; }
    }

    /// <summary>The text of a Win32 edit-like control (WM_GETTEXT) — the last-resort strategy.</summary>
    public static string ControlText(IntPtr hwnd)
    {
        var len = (int)SendMessage(hwnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        SendMessageText(hwnd, WM_GETTEXT, (IntPtr)sb.Capacity, sb);
        return sb.ToString();
    }

    public static void VScroll(IntPtr hwnd, int command) => SendMessage(hwnd, WM_VSCROLL, (IntPtr)command, IntPtr.Zero);

    /// <summary>The top-level window under the pointer and the deepest child at that point.</summary>
    public static (IntPtr Root, IntPtr Child, POINT Point) WindowUnderCursor()
    {
        GetCursorPos(out var pt);
        var child = WindowFromPoint(pt);
        var root = child == IntPtr.Zero ? IntPtr.Zero : GetAncestor(child, GA_ROOT);
        return (root == IntPtr.Zero ? child : root, child, pt);
    }

    public static void ClickAt(int x, int y)
    {
        SetCursorPos(x, y);
        Thread.Sleep(50);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, IntPtr.Zero);
        Thread.Sleep(30);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero);
    }

    public static void Wheel(int delta) => mouse_event(MOUSEEVENTF_WHEEL, 0, 0, delta, IntPtr.Zero);

    public static void Key(byte vk)
    {
        keybd_event(vk, 0, 0, IntPtr.Zero);
        Thread.Sleep(20);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, IntPtr.Zero);
    }

    public static void CtrlKey(byte vk)
    {
        keybd_event(VK_CONTROL, 0, 0, IntPtr.Zero);
        Thread.Sleep(20);
        keybd_event(vk, 0, 0, IntPtr.Zero);
        Thread.Sleep(20);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, IntPtr.Zero);
        keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, IntPtr.Zero);
    }

    /// <summary>Ctrl+A then Ctrl+C in the focused window, and what landed on the clipboard.</summary>
    public static string? SelectAllCopy()
    {
        CtrlKey(VK_A);
        Thread.Sleep(200);
        CtrlKey(VK_C);
        Thread.Sleep(300);
        return ReadClipboardText();
    }

    /// <summary>The clipboard's Unicode text, or null. Retries briefly: the copying app may still hold it.</summary>
    public static string? ReadClipboardText()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    var handle = GetClipboardData(CF_UNICODETEXT);
                    if (handle == IntPtr.Zero) return null;
                    var ptr = GlobalLock(handle);
                    if (ptr == IntPtr.Zero) return null;
                    try { return Marshal.PtrToStringUni(ptr); }
                    finally { GlobalUnlock(handle); }
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(40);
        }
        return null;
    }

    /// <summary>Put text back on the clipboard (the person's own copy, after a capture borrowed it).</summary>
    public static void WriteClipboardText(string text)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero)) { Thread.Sleep(40); continue; }
            try
            {
                EmptyClipboard();
                var bytes = (text.Length + 1) * 2;
                var mem = GlobalAlloc(0x0002 /* GMEM_MOVEABLE */, (UIntPtr)bytes);
                if (mem == IntPtr.Zero) return;
                var ptr = GlobalLock(mem);
                if (ptr == IntPtr.Zero) { GlobalFree(mem); return; }
                try
                {
                    var chars = (text + "\0").ToCharArray();
                    Marshal.Copy(chars, 0, ptr, chars.Length);
                }
                finally { GlobalUnlock(mem); }
                if (SetClipboardData(CF_UNICODETEXT, mem) == IntPtr.Zero) GlobalFree(mem);
                return;
            }
            finally { CloseClipboard(); }
        }
    }
}
