using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Agent.Common;
using Agent.Common.Platform;
using AgentZeroAvalonia.Layout;
using AgentZeroAvalonia.Services;
using AgentZeroAvalonia.ViewModels;

namespace AgentZeroAvalonia.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddWorkspaceButton.Click += async (_, _) => await PickWorkspaceFolderAsync();
        // Tunnelling, so a chord is seen before a focused TextBox or button eats it. The
        // renderer never lets a key reach here while it has focus; term.js reports those
        // through the hotkey message instead, against the same table.
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        DataContextChanged += (_, _) =>
        {
            AttachBot(Vm);
            AttachAttention(Vm);
            if (Vm is { } vm)
                vm.ClipboardWriter = text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
#if REMOTE_CONTROL
            // Download builds only — the Store builds compile the page out, so the window
            // names it nowhere in markup.
            RemotePageHost.Children.Clear();
            if (Vm?.Remote is { } remote) RemotePageHost.Children.Add(new RemoteView { DataContext = remote });
#endif
#if CHAT_GATEWAY
            // Every edition but the Mac App Store's, which compiles the page out.
            ChatGatewayPageHost.Children.Clear();
            if (Vm?.ChatGateway is { } chat) ChatGatewayPageHost.Children.Add(new ChatGatewayView { DataContext = chat });
#endif
#if DESKTOP_CONTROL
            // Windows download builds only — the Store MSIX compiles the page out.
            CapturePageHost.Children.Clear();
            if (Vm?.Capture is { } capture) CapturePageHost.Children.Add(new CaptureView { DataContext = capture });
#endif
#if AGENT_CLUSTER
            // Every edition but the Mac App Store's, which compiles the page out.
            ClusterPageHost.Children.Clear();
            if (Vm?.Cluster is { } cluster) ClusterPageHost.Children.Add(new ClusterView { DataContext = cluster });
#endif
            AttachClusterMini(Vm);
        };
        BotSplitter.DragCompleted += (_, _) => RememberBotPaneHeight();
        SidebarSplitter.DragCompleted += (_, _) => RememberSidebarWidth();
        SidebarRowSplitter.DragCompleted += (_, _) => RememberWorkspaceShare();
        ApplyWorkspaceShare();

        // ShutdownMode.OnMainWindowClose closes the floating bot for us on exit. Its own
        // Closing handler would read that as the user re-docking, cancel the close and
        // persist IsBotDocked = true — so quitting while floating would come back docked.
        Closing += (_, _) =>
        {
            if (_botWindow is not null) _botWindow.ClosingProgrammatically = true;
            if (_codeWindow is not null) _codeWindow.ClosingProgrammatically = true;
        };
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    // ── AgentZero Cluster: the client's mini form ────────────────────────────

    private const double MiniWidth = 640;
    private const double MiniHeight = 460;

    private MainWindowViewModel? _miniVm;
    private (WindowState State, double Width, double Height, Avalonia.PixelPoint Position)? _beforeMini;
    private (double Width, double Height) _minBeforeMini;

    private void AttachClusterMini(MainWindowViewModel? vm)
    {
        if (ReferenceEquals(vm, _miniVm)) return;
        if (_miniVm is not null) _miniVm.PropertyChanged -= OnMiniPropertyChanged;
        _miniVm = vm;
        if (vm is null) return;
        vm.PropertyChanged += OnMiniPropertyChanged;
        ApplyClusterMini(vm.ClusterMini);
    }

    private void OnMiniPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ClusterMini) && _miniVm is { } vm) ApplyClusterMini(vm.ClusterMini);
    }

    /// <summary>
    /// Admitted as a cluster client, the window shrinks to the terminals and the strip (the activity bar's column
    /// goes to 0, the sidebar and docks are hidden by the view model); leaving gives back the size, place and state
    /// it had.
    /// </summary>
    private void ApplyClusterMini(bool mini)
    {
        ShellGrid.ColumnDefinitions[0].Width = new GridLength(mini ? 0 : 48);
        if (mini)
        {
            if (_beforeMini is not null) return;
            var (width, height) = (Bounds.Width, Bounds.Height);
            // The real client size, not the Width property: a window sized from outside (a drag, a script) keeps
            // the property it was created with.
            _beforeMini = (WindowState, width, height, Position);
            _minBeforeMini = (MinWidth, MinHeight);
            // The shell's minimum (820×520) is for the full window; measured, it held the mini form at full size.
            MinWidth = 360;
            MinHeight = 280;
            WindowState = WindowState.Normal;
            // Small, but never larger than it was (a test puts the client on half a screen).
            Width = Math.Min(MiniWidth, width > 0 ? width : MiniWidth);
            Height = Math.Min(MiniHeight, height > 0 ? height : MiniHeight);
        }
        else if (_beforeMini is { } before)
        {
            _beforeMini = null;
            (MinWidth, MinHeight) = _minBeforeMini;
            Width = before.Width;
            Height = before.Height;
            Position = before.Position;
            WindowState = before.State;
        }
    }

    // ── M0041: the bot pane and its floating window ──────────────────────────

    /// <summary>Thickness of the bot dock splitter, matching the WPF host.</summary>
    private const double BotSplitterPx = 6;

    /// <summary>Sliver of terminal kept visible when the dock is maximized (WPF's value).</summary>
    private const double BotMaximizedTopPx = 90;

    // A RowDefinition x:Name generates no field in Avalonia, so the rows are reached
    // through the named grid.
    private RowDefinition TopRow => ShellGrid.RowDefinitions[0];
    private RowDefinition BotSplitterRow => ShellGrid.RowDefinitions[1];
    private RowDefinition BotRow => ShellGrid.RowDefinitions[2];

    private MainWindowViewModel? _botVm;
    private AgentBotWindow? _botWindow;

    private void AttachBot(MainWindowViewModel? vm)
    {
        if (ReferenceEquals(_botVm, vm)) return;
        if (_botVm is not null)
        {
            _botVm.BotFloatRequested -= OnBotFloatRequested;
            _botVm.CodeFloatRequested -= OnCodeFloatRequested;
            _botVm.TurnWindowRequested -= OnTurnWindowRequested;
            _botVm.MainWindowRaiseRequested -= RaiseFromTurnWindow;
            _botVm.PropertyChanged -= OnBotVmPropertyChanged;
        }
        _botVm = vm;
        if (_botVm is null) return;

        _botVm.BotFloatRequested += OnBotFloatRequested;
        _botVm.CodeFloatRequested += OnCodeFloatRequested;
        _botVm.TurnWindowRequested += OnTurnWindowRequested;
        _botVm.MainWindowRaiseRequested += RaiseFromTurnWindow;
        _botVm.PropertyChanged += OnBotVmPropertyChanged;
        ApplyBotDockRows();
        ApplySidebarColumn();
        // The stored dock state may already say "floating".
        OnBotFloatRequested(_botVm.BotVisible && !_botVm.BotDocked);
    }

    private CodeWindow? _codeWindow;

    // ── ⏱ Turn history: one window per workspace (ADE-4) ─────────────────────

    private readonly Dictionary<string, TurnHistoryWindow> _turnWindows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Open the workspace's turn window, or bring it forward and apply the new filter.</summary>
    private void OnTurnWindowRequested(TurnWindowRequest request)
    {
        if (_botVm is null) return;
        var key = request.Workspace.DirectoryPath;
        if (_turnWindows.TryGetValue(key, out var open) && open.DataContext is TurnHistoryViewModel known)
        {
            known.Filter(request.TreeFolder, request.TabUid);
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            Services.DesktopPin.Activate(open);
            return;
        }
        var vm = new TurnHistoryViewModel(_botVm.Turns, _botVm, key, request.Workspace.DisplayName);
        var window = new TurnHistoryWindow { DataContext = vm };
        window.Closed += (_, _) => _turnWindows.Remove(key);
        _turnWindows[key] = window;
        vm.Filter(request.TreeFolder, request.TabUid);
        window.PlaceNear(this);
        window.Show();
        AppLogger.Log($"[Turns] window opened for {request.Workspace.DisplayName}");
    }

    private void RaiseFromTurnWindow()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Services.DesktopPin.Activate(this);
    }

    /// <summary>
    /// The code view's own window (⧉ on its tab). Unowned, like a detached terminal or plugin,
    /// so it can sit behind the main window; asked to float while open, it is raised.
    /// </summary>
    private void OnCodeFloatRequested(bool floating)
    {
        if (_botVm is null) return;
        if (!floating)
        {
            if (_codeWindow is not null)
            {
                _codeWindow.ClosingProgrammatically = true;
                _codeWindow.Close();
                _codeWindow = null;
            }
            return;
        }
        if (_codeWindow is not null)
        {
            if (_codeWindow.WindowState == WindowState.Minimized) _codeWindow.WindowState = WindowState.Normal;
            Services.DesktopPin.Activate(_codeWindow);
            return;
        }
        _codeWindow = new CodeWindow { DataContext = _botVm.Code };
        _codeWindow.EmbedRequested += () => _botVm.EmbedCode();
        _codeWindow.PlaceNear(this);
        _codeWindow.Show();
    }

    private void OnBotVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.BotMaximized)
                          or nameof(MainWindowViewModel.BottomDockVisible))
            ApplyBotDockRows();
        else if (e.PropertyName is nameof(MainWindowViewModel.WorkspaceSidebarVisible))
            ApplySidebarColumn();
    }

    // ── The workspace sidebar's width and its list / sessions split ──────────

    private UiLayout _layout = UiLayoutStore.Load();

    private ColumnDefinition SidebarColumn => ShellGrid.ColumnDefinitions[1];

    /// <summary>
    /// The sidebar column is the person's width while the sidebar shows, and Auto otherwise — the
    /// collapsed strip and the pages without a sidebar must not keep a width they do not use.
    /// The bounds go with it: a MinWidth left on an empty column would hold space open.
    /// </summary>
    private void ApplySidebarColumn()
    {
        if (_botVm?.WorkspaceSidebarVisible == true)
        {
            SidebarColumn.MinWidth = UiLayout.MinSidebarWidth;
            SidebarColumn.MaxWidth = UiLayout.MaxSidebarWidth;
            SidebarColumn.Width = new GridLength(_layout.SidebarWidth);
        }
        else
        {
            SidebarColumn.MinWidth = 0;
            SidebarColumn.MaxWidth = double.PositiveInfinity;
            SidebarColumn.Width = GridLength.Auto;
        }
    }

    /// <summary>Written on release only, like the bot pane: the drag itself re-places every terminal renderer.</summary>
    private void RememberSidebarWidth()
    {
        var width = SidebarColumn.Width.IsAbsolute ? SidebarColumn.Width.Value : SidebarColumn.ActualWidth;
        if (width <= 0) return;
        _layout.SidebarWidth = width;
        _layout = _layout.Clamped();
        UiLayoutStore.Save(_layout);
    }

    private void ApplyWorkspaceShare()
    {
        var rows = SidebarSplit.RowDefinitions;
        rows[0].Height = new GridLength(_layout.WorkspaceShare, GridUnitType.Star);
        rows[2].Height = new GridLength(1 - _layout.WorkspaceShare, GridUnitType.Star);
    }

    /// <summary>Kept as a share of the height, not pixels, so the split holds when the window or the bottom dock changes size.</summary>
    private void RememberWorkspaceShare()
    {
        var rows = SidebarSplit.RowDefinitions;
        var top = rows[0].ActualHeight;
        var total = top + rows[2].ActualHeight;
        if (total <= 0) return;
        _layout.WorkspaceShare = top / total;
        _layout = _layout.Clamped();
        UiLayoutStore.Save(_layout);
        ApplyWorkspaceShare();
    }

    /// <summary>
    /// Writes the dragged height back once, on release. Every layout pass re-places the
    /// terminal renderers over their panes, so tracking the drag live would resize the
    /// native web view on every frame.
    /// </summary>
    private void RememberBotPaneHeight()
    {
        if (_botVm is null || _botVm.BotMaximized) return;
        if (BotRow.Height.IsAbsolute) _botVm.BotPaneHeight = BotRow.Height.Value;
    }

    /// <summary>
    /// Sizes the three shell rows. A hidden dock collapses to zero rather than leaving a gap;
    /// a maximized one keeps a sliver of terminal on top, as the WPF host does.
    /// </summary>
    private void ApplyBotDockRows()
    {
        if (_botVm is null) return;

        // The bottom panel: the bot's tab, the code view's, or both.
        if (!_botVm.BottomDockVisible)
        {
            TopRow.Height = new GridLength(1, GridUnitType.Star);
            BotSplitterRow.Height = new GridLength(0);
            BotRow.Height = new GridLength(0);
            return;
        }

        BotSplitterRow.Height = new GridLength(BotSplitterPx);
        if (_botVm.BotMaximized)
        {
            TopRow.Height = new GridLength(BotMaximizedTopPx);
            BotRow.Height = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            TopRow.Height = new GridLength(1, GridUnitType.Star);
            BotRow.Height = new GridLength(_botVm.BotPaneHeight);
        }
    }

    private void OnBotFloatRequested(bool floating)
    {
        if (_botVm is null) return;

        if (!floating)
        {
            if (_botWindow is not null)
            {
                _botWindow.ClosingProgrammatically = true;
                _botWindow.Close();
                _botWindow = null;
            }
            return;
        }

        if (_botWindow is not null) { Services.DesktopPin.Activate(_botWindow); return; }

        _botWindow = new AgentBotWindow { DataContext = _botVm.Bot };
        _botWindow.EmbedRequested += () => _botVm.EmbedBot();
        // No owner: an owned window is minimized with its owner, and the point of floating the bot
        // is to keep it up while the main window is out of the way (the Plugins page's detached
        // windows do the same). CenterOwner needs an owner, so centre it over this window by hand;
        // ShutdownMode.OnMainWindowClose still closes it with the app.
        _botWindow.WindowStartupLocation = WindowStartupLocation.Manual;
        var scale = DesktopScaling;
        _botWindow.Position = new Avalonia.PixelPoint(
            Position.X + (int)Math.Max(0, (Bounds.Width - _botWindow.Width) * scale / 2),
            Position.Y + (int)Math.Max(0, (Bounds.Height - _botWindow.Height) * scale / 2));
        _botWindow.Show();
    }

    // ── Attention: the corner popup and the taskbar flash / Dock bounce ──────

    private MainWindowViewModel? _attentionVm;
    private AttentionPopup? _attentionPopup;

    private void AttachAttention(MainWindowViewModel? vm)
    {
        if (ReferenceEquals(_attentionVm, vm)) return;
        if (_attentionVm is not null)
        {
            _attentionVm.AttentionRaised -= OnAttentionRaised;
            _attentionVm.PaletteRequested -= OpenPalette;
        }
        _attentionVm = vm;
        if (vm is null) return;
        vm.IsAppActive = () => IsActive && WindowState != WindowState.Minimized;
        vm.AttentionRaised += OnAttentionRaised;
        vm.PaletteRequested += OpenPalette;
    }

    private PaletteWindow? _palette;

    /// <summary>Ctrl+Shift+P (Cmd on macOS): a second press while it is open closes it.</summary>
    private void OpenPalette()
    {
        if (_attentionVm is not { } vm) return;
        if (_palette is not null) { _palette.Close(); return; }
        _palette = new PaletteWindow(new PaletteViewModel(vm.BuildPaletteItems()));
        _palette.Closed += (_, _) => _palette = null;
        _palette.ShowOver(this);
    }

    private void OnAttentionRaised(IReadOnlyList<(Agent.Common.Agents.AttentionAlert Alert, string Workspace)> alerts)
    {
        if (_attentionVm is not { } vm) return;
        var settings = vm.AttentionSettings;
        if (settings.FlashWindow && !IsActive) Services.WindowAttention.Request(this);
        if (!settings.Popup) return;

        if (_attentionPopup is null)
        {
            _attentionPopup = new AttentionPopup();
            _attentionPopup.GoRequested += alert =>
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                vm.GoToAlert(alert);
            };
            _attentionPopup.Closed += (_, _) => _attentionPopup = null;
        }
        _attentionPopup.Push(alerts.Select(a => new AttentionPopupItem(a.Alert, a.Workspace)), this, settings.ResolvePopupSeconds());
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is null || e.KeyModifiers == KeyModifiers.None) return;
        var name = HotkeyTable.Match(Vm.Hotkeys, e);
        if (name is null) return;
        e.Handled = true;
        Vm.HandleHotkey(name);
    }

    /// <summary>The OS folder picker -> a new workspace (the WPF host's "+ Add folder").</summary>
    private async Task PickWorkspaceFolderAsync()
    {
        if (Vm is null) return;
        try
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Add workspace folder",
                AllowMultiple = false,
            });
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;
            // Sandboxed (Mac App Store): keep the dialog's grant past this run.
            SandboxFolderAccess.Remember(path);
            Vm.AddWorkspace(path);
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Workspaces] folder picker failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
