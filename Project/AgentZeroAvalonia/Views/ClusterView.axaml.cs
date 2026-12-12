using AgentZeroAvalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace AgentZeroAvalonia.Views;

public partial class ClusterView : UserControl
{
    public ClusterView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not ClusterViewModel vm) return;
            vm.CopyText = async text =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            };
            // A terminal's screen is read from the bottom: keep the newest line in view.
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ClusterViewModel.ScreenText))
                    Dispatcher.UIThread.Post(() => ScreenScroll.ScrollToEnd(), DispatcherPriority.Background);
            };
        };
    }
}
