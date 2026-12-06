using System.Runtime.Versioning;
using System.Text;

namespace Agent.Common.Capture.Windows;

/// <summary>One scanned UI Automation tree: how many nodes and the indented text.</summary>
public sealed record UiaTreeScan(int NodeCount, string Text, bool Truncated);

/// <summary>
/// A window's UI Automation tree as indented text — <c>[ListItem] "General" @(x,y) [w x h]</c> per
/// line — which is what the capture page shows for Electron / Flutter windows and what the AI
/// mode's <c>os_element_tree</c> returns: the bounds are screen pixels, so a line found by name
/// gives the point <c>os_mouse_click</c> needs. The WPF host's <c>ElementTreeScanner</c>, over COM.
/// </summary>
[SupportedOSPlatform("windows")]
public static class UiaTreeScanner
{
    public static UiaTreeScan? Scan(long hwnd, int maxDepth = 30, int maxNodes = 20000, CancellationToken ct = default)
    {
        var uia = Uia.Instance;
        var root = uia.FromHandle((IntPtr)hwnd);
        if (root is null) return null;

        // Chromium builds its accessibility tree on the first deep request; ask once first.
        uia.FindAll(root, UiaIds.ScopeChildren);

        var walker = uia.Automation.ControlViewWalker;
        var sb = new StringBuilder();
        var count = 0;
        var truncated = false;
        Walk(root, 0);
        return new UiaTreeScan(count, sb.ToString(), truncated);

        void Walk(IUIAutomationElement e, int depth)
        {
            ct.ThrowIfCancellationRequested();
            if (count >= maxNodes) { truncated = true; return; }
            count++;
            sb.Append(' ', depth * 2).Append(Label(e)).Append('\n');
            if (depth >= maxDepth) return;
            IUIAutomationElement? child;
            try { child = walker.GetFirstChildElement(e); } catch { return; }
            while (child is not null)
            {
                Walk(child, depth + 1);
                try { child = walker.GetNextSiblingElement(child); } catch { break; }
            }
        }
    }

    internal static string Label(IUIAutomationElement e)
    {
        var name = Uia.Name(e).Replace('\n', ' ').Replace('\r', ' ');
        if (name.Length > 80) name = name[..77] + "...";
        var b = Uia.Bounds(e);
        var bounds = b.IsEmpty ? "" : $" @({b.Left},{b.Top}) [{b.Width}x{b.Height}]";
        return $"[{Uia.TypeName(e)}]{(name.Length > 0 ? $" \"{name}\"" : "")}{bounds}";
    }

    /// <summary>The lines of a scan that contain <paramref name="search"/> (case-insensitive), trimmed of indentation.</summary>
    public static string Filter(string treeText, string search)
        => string.Join('\n', treeText.Split('\n')
            .Where(l => l.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Trim()));
}
