using AgentZeroAvalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace AgentZeroAvalonia.Views;

public partial class ChatGatewayView : UserControl
{
    public ChatGatewayView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not ChatGatewayViewModel vm) return;
            vm.CopyText = async text =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            };
            vm.OpenUrl = url =>
            {
                try { _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(url)); }
                catch (Exception ex) { Agent.Common.AppLogger.Log($"[Chat] open failed: {ex.Message}"); }
            };
        };
    }
}
