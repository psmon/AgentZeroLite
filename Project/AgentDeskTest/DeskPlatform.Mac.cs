using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;

namespace AgentDeskTest;

/// <summary>
/// macOS, over the Objective-C runtime (no binding package). What the generic platform got wrong, measured
/// on macOS 15.6 with the panel started by a terminal's test script:
/// <list type="bullet">
/// <item>the panel became the frontmost app at "show" — the test's keys would have gone into it. The panel
///   process now runs as an accessory app (no Dock icon, never activated on launch: <see cref="Program"/>
///   sets <c>ShowInDock = false</c>), and its window ignores the mouse while the test runs;</item>
/// <item>nothing was recorded at "show", so "done" could not hand the focus back. The front window is the
///   frontmost <i>application</i> here (its pid): macOS activates apps, and an app brings its own key
///   window forward.</item>
/// </list>
/// Handing the focus back is an <c>activate</c> Apple Event rather than <c>NSRunningApplication.activate</c>:
/// since macOS 14 a process that is not active itself may not activate another (cooperative activation), and
/// a test script's process never is. The result is checked, not assumed.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacDeskPlatform : IDeskPlatform
{
    public string Name => "macos";

    public void MakeOverlay(Window window)
    {
        if (NsWindow(window) is not { } w) return;
        // Above ordinary windows (NSFloatingWindowLevel = 3; Avalonia's Topmost uses the same), on every
        // Space, and not part of the window cycle (Cmd+`).
        Msg(w, "setLevel:", (nint)3);
        Msg(w, "setCollectionBehavior:", (nint)(1 | 16 | 64)); // canJoinAllSpaces | stationary | ignoresCycle
        Msg(w, "setHidesOnDeactivate:", false);
        Msg(w, "setAlphaValue:", 0.94);
    }

    public void SetClickThrough(Window window, bool through)
    {
        if (NsWindow(window) is { } w) Msg(w, "setIgnoresMouseEvents:", through);
    }

    /// <summary>
    /// Avalonia activates its app when it starts, accessory or not (measured: the panel was frontmost after
    /// every "show"). The panel process is the active one at this point, so it may activate the recorded app
    /// directly;
    /// </summary>
    public bool PanelStarted(long returnWindow)
    {
        // Ask the app itself: NSWorkspace's frontmost application is updated by notifications on this
        // process's run loop and read the terminal here a moment before the panel became active.
        // (Measured dead ends: deactivating alone left the panel frontmost; a prohibited activation policy
        // set before the run loop made the system report the Dock as frontmost.)
        var nsApp = Msg(Class("NSApplication"), "sharedApplication");
        if (nsApp == 0 || !MsgBool(nsApp, "isActive")) return false;   // keep watching until the deadline
        var app = MsgPtrInt(Class("NSRunningApplication"), "runningApplicationWithProcessIdentifier:", (int)returnWindow);
        if (app == 0) return true;
        if (RespondsTo(nsApp, "yieldActivationToApplication:")) MsgVoidPtr(nsApp, "yieldActivationToApplication:", app);
        var ok = MsgBoolUInt(app, "activateWithOptions:", 2); // NSApplicationActivateIgnoringOtherApps
        Log($"handed back to {returnWindow}: activate={ok}");
        return true;   // done: the launch activation happens once
    }

    public long FrontWindow()
    {
        var app = FrontmostApplication();
        return app == 0 ? 0 : (long)MsgInt(app, "processIdentifier");
    }

    public string? RestoreFocus(long window)
    {
        if (window <= 0) return "no application was recorded";
        if (FrontWindow() == window) return null;
        var app = MsgPtrInt(Class("NSRunningApplication"), "runningApplicationWithProcessIdentifier:", (int)window);
        if (app == 0) return $"the application (pid {window}) is no longer running";
        var bundleId = NsString(Msg(app, "bundleIdentifier"));
        var script = bundleId is { Length: > 0 }
            ? $"tell application id \"{bundleId}\" to activate"
            : $"tell application \"System Events\" to set frontmost of (first process whose unix id is {window}) to true";
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/osascript", new[] { "-e", script })
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            });
            p?.WaitForExit(5000);
        }
        catch (Exception e) { return $"osascript failed: {e.Message}"; }
        for (var i = 0; i < 60; i++)
        {
            if (FrontWindow() == window) return null;
            Thread.Sleep(50);
        }
        return $"the application (pid {window}) did not come to the front";
    }

    // ── Objective-C runtime ──

    private static bool _appKit;
    /// <summary>Set in the panel process: its run loop is Avalonia's, and nested turns of it are not ours to take.</summary>
    internal static bool _inPanel;
    private static readonly Lazy<nint> kCFRunLoopDefaultMode = new(() =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CF), "kCFRunLoopDefaultMode")));

    private static nint FrontmostApplication()
    {
        EnsureAppKit();
        // NSWorkspace keeps frontmostApplication current through notifications delivered on the calling
        // thread's run loop. A command-line call has no running loop, so without a turn of it the value
        // stays what it was at the first read — measured: "done" handed the focus back and then reported
        // that it had not, while the terminal was in front. One short turn makes the read current.
        if (Thread.CurrentThread.ManagedThreadId == 1 && !_inPanel) CFRunLoopRunInMode(kCFRunLoopDefaultMode.Value, 0.02, false);
        var ws = Msg(Class("NSWorkspace"), "sharedWorkspace");
        return ws == 0 ? 0 : Msg(ws, "frontmostApplication");
    }

    /// <summary>The NSWindow behind an Avalonia window (Avalonia hands out the NSWindow or its NSView).</summary>
    private static nint? NsWindow(Window window)
    {
        if (window.TryGetPlatformHandle() is not { Handle: var h } handle || h == 0) return null;
        if (string.Equals(handle.HandleDescriptor, "NSView", StringComparison.Ordinal)) h = Msg(h, "window");
        return h == 0 ? null : h;
    }

    private static void EnsureAppKit()
    {
        if (_appKit) return;
        NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        _appKit = true;
    }

    private static string? NsString(nint s) => s == 0 ? null : Marshal.PtrToStringUTF8(Msg(s, "UTF8String"));

    private static nint Class(string name) { EnsureAppKit(); return objc_getClass(name); }

    private static nint Msg(nint target, string sel) => objc_msgSend(target, sel_registerName(sel));
    private static int MsgInt(nint target, string sel) => objc_msgSend_int(target, sel_registerName(sel));
    private static nint MsgPtrInt(nint target, string sel, int arg) => objc_msgSend_ptr_int(target, sel_registerName(sel), arg);
    private static bool RespondsTo(nint target, string sel) => objc_msgSend_bool_ptr(target, sel_registerName("respondsToSelector:"), sel_registerName(sel));
    private static void MsgVoidPtr(nint target, string sel, nint arg) => objc_msgSend_void_ptr(target, sel_registerName(sel), arg);
    private static bool MsgBool(nint target, string sel) => objc_msgSend_bool(target, sel_registerName(sel));
    private static void Log(string line)
    {
        if (Environment.GetEnvironmentVariable("AGENT_DESK_TEST_DEBUG") is not { Length: > 0 }) return;
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "agent-desk-test-mac.log"), $"{DateTime.Now:HH:mm:ss.fff} {line}\n"); } catch { }
    }
    private static bool MsgBoolInt(nint target, string sel, nint arg) => objc_msgSend_bool_nint(target, sel_registerName(sel), arg);
    private static bool MsgBoolUInt(nint target, string sel, nuint arg) => objc_msgSend_bool_uint(target, sel_registerName(sel), arg);
    private static void Msg(nint target, string sel, nint arg) => objc_msgSend_void_ptr(target, sel_registerName(sel), arg);
    private static void Msg(nint target, string sel, bool arg) => objc_msgSend_void_bool(target, sel_registerName(sel), arg);
    private static void Msg(nint target, string sel, double arg) => objc_msgSend_void_double(target, sel_registerName(sel), arg);

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(CF)] private static extern int CFRunLoopRunInMode(nint mode, double seconds, [MarshalAs(UnmanagedType.I1)] bool returnAfterSourceHandled);
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC)] private static extern nint objc_msgSend(nint target, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern int objc_msgSend_int(nint target, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint objc_msgSend_ptr_int(nint target, nint sel, int arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool objc_msgSend_bool_nint(nint target, nint sel, nint arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool objc_msgSend_bool(nint target, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool objc_msgSend_bool_ptr(nint target, nint sel, nint arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool objc_msgSend_bool_uint(nint target, nint sel, nuint arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void objc_msgSend_void_ptr(nint target, nint sel, nint arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void objc_msgSend_void_bool(nint target, nint sel, [MarshalAs(UnmanagedType.I1)] bool arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void objc_msgSend_void_double(nint target, nint sel, double arg);
}
