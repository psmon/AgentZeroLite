using Agent.Common.Capture.Windows;
using AgentZeroAvalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace AgentZeroAvalonia.Views;

/// <summary>
/// The Chat capture page. The view owns the crosshair drag: pressing it captures the pointer, so
/// moves keep arriving while it is over another program's window (Windows' SetCapture), and each
/// move and the release ask Win32 which window is under the pointer — Avalonia only knows its own.
/// </summary>
public partial class CaptureView : UserControl
{
    private bool _dragging;

    public CaptureView()
    {
        InitializeComponent();
        Crosshair.PointerPressed += OnCrosshairPressed;
        Crosshair.PointerMoved += OnCrosshairMoved;
        Crosshair.PointerReleased += OnCrosshairReleased;
        Crosshair.PointerCaptureLost += (_, _) => _dragging = false;
    }

    private CaptureViewModel? Vm => DataContext as CaptureViewModel;

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (Vm is not { } vm || !OperatingSystem.IsWindows()) return;
        vm.OwnWindow = () => TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.Handle.ToInt64() ?? 0;
        vm.ClipboardWriter = text => TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
        if (vm.Windows.Count == 0) vm.RefreshWindows();
    }

    private void OnCrosshairPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Crosshair).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        e.Pointer.Capture(Crosshair);
        e.Handled = true;
    }

    private void OnCrosshairMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging || Vm is not { } vm || !OperatingSystem.IsWindows()) return;
        vm.Hovered(CaptureWindowPicker.UnderCursor().Root);
    }

    private void OnCrosshairReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (Vm is not { } vm || !OperatingSystem.IsWindows()) return;
        var (root, child, x, y) = CaptureWindowPicker.UnderCursor();
        vm.PickedByDrag(root, child, x, y);
    }
}
