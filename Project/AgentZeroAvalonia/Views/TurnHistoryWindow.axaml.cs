using Avalonia;
using Avalonia.Controls;

namespace AgentZeroAvalonia.Views;

/// <summary>
/// ⏱ Turn history for one workspace (ADE-4). A side window like <see cref="CodeWindow"/>: no owner
/// (an owned window stays above the main window and reads as a dialog), 📌 for always-on-top, and
/// its size and place kept for the rest of the run. The shell keeps one per workspace and closes
/// them with the main window; closing one only stops reading — recording goes on.
/// </summary>
public partial class TurnHistoryWindow : Window
{
    private static PixelPoint? s_position;
    private static Size? s_size;
    private static bool s_topmost;

    public TurnHistoryWindow()
    {
        InitializeComponent();
        if (s_size is { } size)
        {
            Width = size.Width;
            Height = size.Height;
        }
        Topmost = s_topmost;
        PinButton.IsChecked = s_topmost;
        PinButton.IsCheckedChanged += (_, _) => Topmost = s_topmost = PinButton.IsChecked == true;
        Closing += (_, _) => Remember();
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
    }

    /// <summary>Where this run last left a turn window (if still on a screen), else centred over <paramref name="anchor"/>.</summary>
    public void PlaceNear(Window anchor)
    {
        if (s_position is { } p && anchor.Screens.All.Any(s => s.WorkingArea.Contains(p)))
        {
            Position = p;
            return;
        }
        var scale = anchor.DesktopScaling;
        var x = anchor.Position.X + (int)Math.Round((anchor.Bounds.Width - Width) / 2 * scale);
        var y = anchor.Position.Y + (int)Math.Round((anchor.Bounds.Height - Height) / 2 * scale);
        Position = new PixelPoint(Math.Max(anchor.Position.X, x), Math.Max(anchor.Position.Y, y));
    }

    private void Remember()
    {
        if (WindowState != WindowState.Normal) return;
        s_position = Position;
        s_size = ClientSize;
    }
}
