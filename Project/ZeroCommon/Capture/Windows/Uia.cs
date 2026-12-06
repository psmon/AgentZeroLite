using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Agent.Common.Capture.Windows;

// =====================================================================================
//  UI Automation client (UIAutomationCore.dll) over classic COM interop.
//
//  The WPF host reads other windows through System.Windows.Automation, which ships with
//  WPF and so cannot be referenced from plain net10.0. These are the COM interfaces that
//  managed wrapper sits on, declared by hand in vtable order from UIAutomationClient.idl.
//  Methods this code never calls are placeholders (_n) that only hold their slot: the
//  order is the contract, and a missing slot would call the wrong method.
//
//  Classic COM interop needs BuiltInComInteropSupport (on in the Avalonia host's csproj)
//  and is Windows-only; every type here is fenced with SupportedOSPlatform("windows").
// =====================================================================================

[SupportedOSPlatform("windows")]
internal static class UiaIds
{
    // Patterns
    public const int ValuePattern = 10002;
    public const int ScrollPattern = 10004;
    public const int TextPattern = 10014;

    // Properties
    public const int ControlTypeProperty = 30003;
    public const int IsScrollPatternAvailableProperty = 30034;

    // Control types
    public const int Edit = 50004;
    public const int Document = 50030;

    // TreeScope
    public const int ScopeChildren = 2;
    public const int ScopeDescendants = 4;

    // ScrollAmount
    public const int LargeDecrement = 0;
    public const int NoAmount = 2;
    public const int LargeIncrement = 3;

    public const double NoScroll = -1;

    private static readonly string[] ControlTypeNames =
    [
        "Button", "Calendar", "CheckBox", "ComboBox", "Edit", "Hyperlink", "Image", "ListItem", "List", "Menu",
        "MenuBar", "MenuItem", "ProgressBar", "RadioButton", "ScrollBar", "Slider", "Spinner", "StatusBar", "Tab", "TabItem",
        "Text", "ToolBar", "ToolTip", "Tree", "TreeItem", "Custom", "Group", "Thumb", "DataGrid", "DataItem",
        "Document", "SplitButton", "Window", "Pane", "Header", "HeaderItem", "Table", "TitleBar", "Separator", "SemanticZoom",
        "AppBar",
    ];

    /// <summary>"Button", "ListItem" … for a control type id (50000 + n), the names WPF's ProgrammaticName ends with.</summary>
    public static string ControlTypeName(int id)
        => id >= 50000 && id - 50000 < ControlTypeNames.Length ? ControlTypeNames[id - 50000] : $"#{id}";
}

[StructLayout(LayoutKind.Sequential)]
internal struct UiaRect
{
    public int Left, Top, Right, Bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
    public readonly bool IsEmpty => Width <= 0 || Height <= 0;
    public readonly bool Contains(int x, int y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
}

[SupportedOSPlatform("windows")]
[ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
internal class CUIAutomation { }

[SupportedOSPlatform("windows")]
[ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    void _CompareElements();
    void _CompareRuntimeIds();
    IUIAutomationElement GetRootElement();
    IUIAutomationElement ElementFromHandle(IntPtr hwnd);
    void _ElementFromPoint();
    void _GetFocusedElement();
    void _GetRootElementBuildCache();
    void _ElementFromHandleBuildCache();
    void _ElementFromPointBuildCache();
    void _GetFocusedElementBuildCache();
    void _CreateTreeWalker();
    IUIAutomationTreeWalker ControlViewWalker { get; }
    IUIAutomationTreeWalker ContentViewWalker { get; }
    IUIAutomationTreeWalker RawViewWalker { get; }
    void _RawViewCondition();
    void _ControlViewCondition();
    void _ContentViewCondition();
    void _CreateCacheRequest();
    IUIAutomationCondition CreateTrueCondition();
    void _CreateFalseCondition();
    IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
}

[SupportedOSPlatform("windows")]
[ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCondition { }

[SupportedOSPlatform("windows")]
[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void SetFocus();
    void _GetRuntimeId();
    IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);
    IUIAutomationElementArray? FindAll(int scope, IUIAutomationCondition condition);
    void _FindFirstBuildCache();
    void _FindAllBuildCache();
    void _BuildUpdatedCache();
    void _GetCurrentPropertyValue();
    void _GetCurrentPropertyValueEx();
    void _GetCachedPropertyValue();
    void _GetCachedPropertyValueEx();
    void _GetCurrentPatternAs();
    void _GetCachedPatternAs();
    [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCurrentPattern(int patternId);
    void _GetCachedPattern();
    void _GetCachedParent();
    void _GetCachedChildren();
    int CurrentProcessId { get; }
    int CurrentControlType { get; }
    string CurrentLocalizedControlType { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CurrentName { [return: MarshalAs(UnmanagedType.BStr)] get; }
    void _CurrentAcceleratorKey();
    void _CurrentAccessKey();
    void _CurrentHasKeyboardFocus();
    void _CurrentIsKeyboardFocusable();
    void _CurrentIsEnabled();
    void _CurrentAutomationId();
    string CurrentClassName { [return: MarshalAs(UnmanagedType.BStr)] get; }
    void _CurrentHelpText();
    void _CurrentCulture();
    void _CurrentIsControlElement();
    void _CurrentIsContentElement();
    void _CurrentIsPassword();
    IntPtr CurrentNativeWindowHandle { get; }
    void _CurrentItemType();
    void _CurrentIsOffscreen();
    void _CurrentOrientation();
    void _CurrentFrameworkId();
    void _CurrentIsRequiredForForm();
    void _CurrentItemStatus();
    UiaRect CurrentBoundingRectangle { get; }
}

[SupportedOSPlatform("windows")]
[ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElementArray
{
    int Length { get; }
    IUIAutomationElement GetElement(int index);
}

[SupportedOSPlatform("windows")]
[ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTreeWalker
{
    void _GetParentElement();
    IUIAutomationElement? GetFirstChildElement(IUIAutomationElement element);
    void _GetLastChildElement();
    IUIAutomationElement? GetNextSiblingElement(IUIAutomationElement element);
}

[SupportedOSPlatform("windows")]
[ComImport, Guid("88f4d42a-e881-459d-a77c-73bbbb7e02dc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationScrollPattern
{
    void Scroll(int horizontalAmount, int verticalAmount);
    void SetScrollPercent(double horizontalPercent, double verticalPercent);
    double CurrentHorizontalScrollPercent { get; }
    double CurrentVerticalScrollPercent { get; }
    double CurrentHorizontalViewSize { get; }
    double CurrentVerticalViewSize { get; }
    int CurrentHorizontallyScrollable { get; }
    int CurrentVerticallyScrollable { get; }
}

[SupportedOSPlatform("windows")]
[ComImport, Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationValuePattern
{
    void _SetValue();
    string CurrentValue { [return: MarshalAs(UnmanagedType.BStr)] get; }
}

[SupportedOSPlatform("windows")]
[ComImport, Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextPattern
{
    void _RangeFromPoint();
    void _RangeFromChild();
    void _GetSelection();
    void _GetVisibleRanges();
    IUIAutomationTextRange DocumentRange { get; }
}

[SupportedOSPlatform("windows")]
[ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextRange
{
    void _Clone();
    void _Compare();
    void _CompareEndpoints();
    void _ExpandToEnclosingUnit();
    void _FindAttribute();
    void _FindText();
    void _GetAttributeValue();
    void _GetBoundingRectangles();
    void _GetEnclosingElement();
    [return: MarshalAs(UnmanagedType.BStr)] string GetText(int maxLength);
}

/// <summary>
/// The small surface the capture uses, with the COM details kept here: an element's name,
/// type and bounds read without throwing (UIA throws for elements that vanish mid-walk), and
/// patterns fetched as their interfaces.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Uia
{
    private static readonly Lazy<Uia> Shared = new(() => new Uia());

    /// <summary>One CUIAutomation per process — creating it is the expensive part.</summary>
    public static Uia Instance => Shared.Value;

    public IUIAutomation Automation { get; }
    public IUIAutomationCondition True { get; }

    private Uia()
    {
        Automation = (IUIAutomation)new CUIAutomation();
        True = Automation.CreateTrueCondition();
    }

    public IUIAutomationElement? FromHandle(IntPtr hwnd)
    {
        try { return Automation.ElementFromHandle(hwnd); }
        catch (COMException) { return null; }
    }

    public IUIAutomationCondition PropertyEquals(int propertyId, object value)
        => Automation.CreatePropertyCondition(propertyId, value);

    public static string Name(IUIAutomationElement e)
    {
        try { return e.CurrentName ?? ""; } catch { return ""; }
    }

    public static string TypeName(IUIAutomationElement e)
    {
        try { return UiaIds.ControlTypeName(e.CurrentControlType); } catch { return "?"; }
    }

    public static UiaRect Bounds(IUIAutomationElement e)
    {
        try { return e.CurrentBoundingRectangle; } catch { return default; }
    }

    public static T? Pattern<T>(IUIAutomationElement e, int patternId) where T : class
    {
        try { return e.GetCurrentPattern(patternId) as T; } catch { return null; }
    }

    public static string? Value(IUIAutomationElement e)
    {
        try { return Pattern<IUIAutomationValuePattern>(e, UiaIds.ValuePattern)?.CurrentValue; } catch { return null; }
    }

    public static string? DocumentText(IUIAutomationElement e)
    {
        try { return Pattern<IUIAutomationTextPattern>(e, UiaIds.TextPattern)?.DocumentRange.GetText(-1); } catch { return null; }
    }

    public static IReadOnlyList<IUIAutomationElement> ToList(IUIAutomationElementArray? array)
    {
        if (array is null) return [];
        int n;
        try { n = array.Length; } catch { return []; }
        var list = new List<IUIAutomationElement>(n);
        for (var i = 0; i < n; i++)
        {
            try { list.Add(array.GetElement(i)); } catch { /* vanished */ }
        }
        return list;
    }

    public IReadOnlyList<IUIAutomationElement> FindAll(IUIAutomationElement root, int scope, IUIAutomationCondition? condition = null)
    {
        try { return ToList(root.FindAll(scope, condition ?? True)); } catch { return []; }
    }

    public IUIAutomationElement? FindFirst(IUIAutomationElement root, int scope, IUIAutomationCondition condition)
    {
        try { return root.FindFirst(scope, condition); } catch { return null; }
    }
}
