using AgentZeroAvalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace AgentZeroAvalonia.Views;

public partial class RemoteTerminalView : UserControl
{
    public RemoteTerminalView()
    {
        InitializeComponent();
        // Enter in the line sends it — the remote terminal's own Enter follows the text.
        InputBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || DataContext is not RemoteTerminalViewModel vm) return;
            e.Handled = true;
            vm.SendCommand.Execute(null);
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not RemoteTerminalViewModel vm) return;
            // A terminal is read from the bottom: keep the newest line in view.
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RemoteTerminalViewModel.ScreenText))
                    Dispatcher.UIThread.Post(() => ScreenScroll.ScrollToEnd(), DispatcherPriority.Background);
                // The name box opens ready to type over the old name.
                if (e.PropertyName == nameof(RemoteTerminalViewModel.IsRenameMode) && vm.IsRenameMode)
                    Dispatcher.UIThread.Post(() => { RenameBox.Focus(); RenameBox.SelectAll(); }, DispatcherPriority.Background);
            };
        };
    }
}
