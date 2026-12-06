using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Agent.Common.Os;

/// <summary>One Windows virtual desktop: 1-based position in Task View, its id, the name shown there.</summary>
public sealed record VirtualDesktopInfo(int Number, Guid Id, string Name, bool IsCurrent);

/// <summary>
/// Windows virtual desktops ("Task View" desktops) — list them and put one of <b>this process's</b>
/// windows on one. Made for the single-monitor test loop: the app under test runs on a "test"
/// desktop while the person and the coding agent stay on their own, and the agent still drives it
/// over <c>-cli</c> and sees it through <see cref="WindowsOsControl.Capture"/> (a window on another
/// desktop is cloaked, so it is captured with PrintWindow, not from the screen).
///
/// <para>Two facts measured on Windows 11 build 26300: the documented
/// <c>IVirtualDesktopManager.MoveWindowToDesktop</c> works for the caller's own windows only
/// (moving another process's window needs the undocumented, per-build interfaces — not used here);
/// and the list of desktops, their order and their names are read from the registry
/// (<c>Explorer\VirtualDesktops</c>), which the documented interface does not expose at all.</para>
/// </summary>
public static class VirtualDesktops
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    /// <summary>The desktops in Task View order. Empty off Windows, or when there is only the one desktop Windows never recorded.</summary>
    public static IReadOnlyList<VirtualDesktopInfo> List()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try { return ListWindows(); }
        catch { return []; }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<VirtualDesktopInfo> ListWindows()
    {
        using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
        if (root?.GetValue("VirtualDesktopIDs") is not byte[] raw) return [];
        var ids = ParseIds(raw);
        var current = root.GetValue("CurrentVirtualDesktop") is byte[] cur && cur.Length == 16 ? new Guid(cur) : (Guid?)null;
        var names = new Dictionary<Guid, string>();
        foreach (var id in ids)
        {
            using var k = root.OpenSubKey($@"Desktops\{{{id}}}");
            if (k?.GetValue("Name") is string n && n.Trim().Length > 0) names[id] = n.Trim();
        }
        return Describe(ids, names, current);
    }

    /// <summary><c>VirtualDesktopIDs</c> is the GUIDs back to back, 16 bytes each, in Task View order.</summary>
    public static IReadOnlyList<Guid> ParseIds(byte[] raw)
    {
        var ids = new List<Guid>(raw.Length / 16);
        for (var i = 0; i + 16 <= raw.Length; i += 16) ids.Add(new Guid(raw.AsSpan(i, 16)));
        return ids;
    }

    /// <summary>Numbers and names the desktops; one never renamed is "Desktop N", as Task View shows it.</summary>
    public static IReadOnlyList<VirtualDesktopInfo> Describe(IReadOnlyList<Guid> ids, IReadOnlyDictionary<Guid, string> names, Guid? current)
        => ids.Select((id, i) => new VirtualDesktopInfo(i + 1, id,
            names.TryGetValue(id, out var n) ? n : $"Desktop {i + 1}", current == id)).ToList();

    /// <summary>A desktop by name (case and surrounding spaces ignored), by 1-based number, or by id.</summary>
    public static VirtualDesktopInfo? Find(IReadOnlyList<VirtualDesktopInfo> desktops, string query)
    {
        query = query.Trim();
        if (query.Length == 0) return null;
        return desktops.FirstOrDefault(d => string.Equals(d.Name, query, StringComparison.OrdinalIgnoreCase))
               ?? (int.TryParse(query, out var n) ? desktops.FirstOrDefault(d => d.Number == n) : null)
               ?? (Guid.TryParse(query.Trim('{', '}'), out var g) ? desktops.FirstOrDefault(d => d.Id == g) : null);
    }

    /// <summary>Puts one of this process's windows on a desktop. Null on success, else why not.</summary>
    public static string? MoveWindow(long hwnd, Guid desktop)
    {
        if (!OperatingSystem.IsWindows()) return "virtual desktops are a Windows feature";
        try
        {
            var hr = Manager().MoveWindowToDesktop(new IntPtr(hwnd), ref desktop);
            // E_ACCESSDENIED: not this process's window — the documented interface refuses those.
            return hr == 0 ? null : $"MoveWindowToDesktop failed (0x{hr:X8})";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>The desktop a window is on, and whether that is the one on screen now; null when unknown.</summary>
    public static (Guid Desktop, bool OnCurrent)? Where(long hwnd)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var m = Manager();
            if (m.GetWindowDesktopId(new IntPtr(hwnd), out var id) != 0) return null;
            if (m.IsWindowOnCurrentVirtualDesktop(new IntPtr(hwnd), out var on) != 0) return null;
            return (id, on);
        }
        catch { return null; }
    }

    private static IVirtualDesktopManager Manager() => (IVirtualDesktopManager)new VirtualDesktopManagerClass();

    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }

    [ComImport, Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")]
    private class VirtualDesktopManagerClass;
}
