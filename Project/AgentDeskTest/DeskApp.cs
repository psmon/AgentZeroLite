using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace AgentDeskTest;

/// <summary>The panel process's Avalonia app — code only, one window.</summary>
internal sealed class DeskApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new DeskPanel(IDeskPlatform.Current);
        base.OnFrameworkInitializationCompleted();
    }
}
