using Agent.Common;
using Agent.Common.Browser;
using AgentZeroAvalonia.Services.Plugins;
using AgentZeroAvalonia.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AgentZeroAvalonia.Views;

/// <summary>
/// Hosts the plugin web views. <b>One docked plugin is loaded at a time</b> (operator, 2026-12-09:
/// ten plugins looked at must not be ten pages running): opening another plugin closes the docked
/// one — its <see cref="NativeWebView"/> and bridge are disposed, so its polling, its timers and
/// what it asked the host for (Agent Stage's monitor counters) stop. A plugin that should keep
/// running beside the terminals is detached into its own window, and runs until that window's close
/// box. (The WPF WebDev page, and this one before, kept every opened view and flipped visibility.)
/// All views share one <see cref="PluginBrowserCore"/> (one chat session, one MP3 scan job), one
/// loopback server and one browser profile, so plugins see consistent state. Nothing is created
/// until the page is first shown.
/// </summary>
public partial class PluginsView : UserControl
{
    private sealed record Slot(NativeWebView View, PluginBridge Bridge)
    {
        /// <summary>Completes on the first finished navigation — what <c>plugin open</c> waits for.</summary>
        public TaskCompletionSource<bool> Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The page's view, for the <c>-cli plugin</c> verbs (one main window, one page).</summary>
    internal static PluginsView? Current { get; private set; }

    private readonly Dictionary<string, Slot> _slots = new();
    /// <summary>Plugins detached into their own window, by id; their view lives there, not in <c>ViewHost</c>.</summary>
    private readonly Dictionary<string, PluginWindow> _floating = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Plugins closed by the user while selected — shown as "closed" until opened again.</summary>
    private readonly HashSet<string> _closed = new(StringComparer.OrdinalIgnoreCase);
    private PluginsViewModel? _vm;
    private PluginBrowserCore? _core;
    private Slot? _active;
    private bool _shown;
    private Window? _window;

    public PluginsView()
    {
        InitializeComponent();
        ReloadButton.Click += (_, _) => ReloadActive();
        DetachButton.Click += (_, _) =>
        {
            if (_vm?.Selected is not { } s) return;
            if (_floating.ContainsKey(s.Id)) Dock(s.Id);
            else Detach(s.Id);
        };
        ShowWindowButton.Click += (_, _) =>
        {
            if (_vm?.Selected is { } s && _floating.TryGetValue(s.Id, out var w)) Services.DesktopPin.Activate(w);
        };
        DockBackButton.Click += (_, _) => { if (_vm?.Selected is { } s) Dock(s.Id); };
        OpenClosedButton.Click += (_, _) =>
        {
            if (_vm?.Selected is not { } s) return;
            _closed.Remove(s.Id);
            ShowSelected();
        };
        DataContextChanged += (_, _) => Bind(DataContext as PluginsViewModel);
        Current = this;
    }

    private void Bind(PluginsViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.Shown -= OnShown;
        }
        _vm = vm;
        if (vm is null) return;
        vm.PickZip = PickZipAsync;
        vm.ReleaseView = Release;
        vm.PropertyChanged += OnVmPropertyChanged;
        vm.Shown += OnShown;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_window is not null) return;
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Closed += (_, _) => TearDown();
    }

    private void OnShown()
    {
        _shown = true;
        ShowSelected();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PluginsViewModel.Selected)) return;
        // Picking a plugin in the list opens it, closed or not.
        if (_vm?.Selected is { } picked) _closed.Remove(picked.Id);
        if (_shown) ShowSelected();
    }

    private void ShowSelected()
    {
        if (_vm?.Selected is not { } sample) return;

        // A docked plugin is closed when another one is opened (operator, 2026-12-09): its page is
        // unloaded, so what it was doing — Agent Stage's polling and its monitor's counters — stops.
        // A detached one keeps running in its window until that window's close box.
        if (_active is { } previous && !ReferenceEquals(_slots.GetValueOrDefault(sample.Id), previous)
            && IdOf(previous) is { } previousId && !_floating.ContainsKey(previousId))
        {
            Release(previousId);
            AppLogger.Log($"[Plugins] closed '{previousId}' — '{sample.Id}' was opened");
        }

        ClosedNote.IsVisible = _closed.Contains(sample.Id);
        if (ClosedNote.IsVisible)
        {
            ClosedText.Text = $"{sample.DisplayName} is closed";
            DetachedNote.IsVisible = false;
            DetachButton.Content = "⧉ Detach";
            foreach (var (id, s) in _slots)
                if (!_floating.ContainsKey(id)) s.View.IsVisible = false;
            return;
        }

        if (!_slots.TryGetValue(sample.Id, out var slot))
        {
            slot = Mount(sample);
            if (slot is null) return;
        }
        // A detached plugin's view is in its own window: leave it shown there.
        foreach (var (id, s) in _slots)
            if (!_floating.ContainsKey(id)) s.View.IsVisible = ReferenceEquals(s, slot);
        _active = slot;

        var detached = _floating.TryGetValue(sample.Id, out var window);
        DetachedNote.IsVisible = detached;
        DetachedText.Text = $"{sample.DisplayName} is in its own window";
        DetachButton.Content = detached ? "↩ Dock back" : "⧉ Detach";
        if (detached && !window!.IsActive) Services.DesktopPin.Activate(window);
    }

    // ── detach / dock (the WPF host's FloatingWebDevWindow) ──

    /// <summary>
    /// Move the plugin's web view — the same one, so its page keeps running — out of the page
    /// and into a <see cref="PluginWindow"/>. Removing and adding happen in one dispatcher turn,
    /// which hands the native view to the new window instead of tearing it down (the move the
    /// detached terminals make).
    /// </summary>
    internal bool Detach(string id)
    {
        if (_vm is null || _floating.ContainsKey(id)) return false;
        var sample = _vm.Samples.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (sample is null) return false;
        if (!_slots.TryGetValue(sample.Id, out var slot))
        {
            slot = Mount(sample);
            if (slot is null) return false;
        }

        ViewHost.Children.Remove(slot.View);
        slot.View.IsVisible = true;
        var window = new PluginWindow(sample.Id, sample.DisplayName);
        window.Hold(slot.View);
        window.DockRequested += () => Dock(sample.Id);
        window.CloseRequested += () => Close(sample.Id);
        window.ReloadRequested += () =>
        {
            try { slot.View.Refresh(); } catch (Exception ex) { AppLogger.Log($"[Plugins] reload failed: {ex.Message}"); }
        };
        window.PlaceNear(_window);
        _floating[sample.Id] = window;
        // No owner: a side window should stay up when the main window is minimized. Pin
        // (always on top) is the strip's 📌; the main window's Closed closes it (TearDown).
        window.Show();
        AppLogger.Log($"[Plugins] detached '{sample.Id}' into its own window | floating={_floating.Count}");
        if (ReferenceEquals(_vm.Selected, sample)) ShowSelected();
        return true;
    }

    /// <summary>Hand the view back to the page (same turn), close the window.</summary>
    internal bool Dock(string id)
    {
        if (!_floating.Remove(id, out var window)) return false;
        if (window.Release() is { } view)
        {
            ViewHost.Children.Add(view);
            view.IsVisible = false;   // ShowSelected decides
        }
        window.ClosingProgrammatically = true;
        window.Close();
        AppLogger.Log($"[Plugins] docked '{id}' back into the page | floating={_floating.Count}");
        // One docked plugin at a time: the one docked back becomes the page's plugin, and the
        // docked one it replaces is closed (ShowSelected, through the selection change).
        var sample = _vm?.Samples.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (_vm is not null && sample is not null && !ReferenceEquals(_vm.Selected, sample)) _vm.Selected = sample;
        else if (_vm?.Selected is not null) ShowSelected();
        return true;
    }

    internal IEnumerable<string> DetachedIds => _floating.Keys;

    /// <summary>
    /// Close a plugin: its window (if detached) and its page go, and everything it was doing stops.
    /// Its list entry stays selected with "▶ Open"; picking it again opens it afresh.
    /// </summary>
    internal bool Close(string id)
    {
        if (!_slots.ContainsKey(id) && !_floating.ContainsKey(id)) return false;
        Release(id);
        _closed.Add(id);
        AppLogger.Log($"[Plugins] closed '{id}' | open={_slots.Count}");
        if (_vm?.Selected is not null) ShowSelected();
        return true;
    }

    private string? IdOf(Slot slot)
    {
        foreach (var (id, s) in _slots) if (ReferenceEquals(s, slot)) return id;
        return null;
    }

    /// <summary>Close a detached plugin's window without docking (uninstall, shutdown).</summary>
    private void CloseFloating(string id)
    {
        if (!_floating.Remove(id, out var window)) return;
        window.Release();
        window.ClosingProgrammatically = true;
        try { window.Close(); } catch { }
    }

    private Slot? Mount(WebDevSample sample)
    {
        try
        {
            if (_core is null)
            {
                _core = new PluginBrowserCore();
                PluginAssetServer.Shared.CoverLookup = _core.TryGetMp3Cover;
            }

            var view = new NativeWebView();
            view.EnvironmentRequested += OnEnvironmentRequested;
            view.NavigationStarted += (_, _) => { if (ReferenceEquals(_active?.View, view)) LoadingLabel.IsVisible = true; };
            view.NavigationCompleted += (_, e) =>
            {
                if (ReferenceEquals(_active?.View, view)) LoadingLabel.IsVisible = false;
                if (!e.IsSuccess) AppLogger.Log($"[Plugins] navigation FAILED | {sample.Id} | {e.Request}");
            };
            var bridge = new PluginBridge(view, _core, PickFolderAsync);
            var slot = new Slot(view, bridge);
            view.NavigationCompleted += (_, e) => slot.Loaded.TrySetResult(e.IsSuccess);
            _slots[sample.Id] = slot;
            ViewHost.Children.Add(view);

            var url = PluginAssetServer.Shared.UrlFor(sample.Url);
            view.Source = new Uri(url);
            AppLogger.Log($"[Plugins] mount + navigate → {sample.Url}");
            return slot;
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Plugins] mount failed for '{sample.Id}': {ex.GetType().Name}: {ex.Message}");
            if (_vm is not null) _vm.Status = $"Could not open {sample.DisplayName}: {ex.Message}";
            return null;
        }
    }

    private static void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is WindowsWebView2EnvironmentRequestedEventArgs win)
        {
            // One profile for every plugin view, apart from the terminals' — localStorage and
            // IndexedDB persist here between runs (with the remembered server port).
            win.UserDataFolder = Path.Combine(Path.GetTempPath(), "AgentZeroLite_WebDev_Avalonia");
        }
        // Plugin authors need the inspector (the WPF page has a DevTools button): with this
        // on, right-click → Inspect / F12 opens it in the plugin's own view.
        e.EnableDevTools = true;
    }

    private void ReloadActive()
    {
        try { _active?.View.Refresh(); }
        catch (Exception ex) { AppLogger.Log($"[Plugins] reload failed: {ex.Message}"); }
    }

    // ── automation (-cli plugin …) — UI thread ──

    /// <summary>Select a plugin, mount it if needed, and wait for its first page load.</summary>
    internal async Task<(NativeWebView? View, string? Error)> OpenAsync(string id, TimeSpan timeout)
    {
        if (_vm is null) return (null, "the Plugins page is not ready");
        var sample = _vm.Samples.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (sample is null) return (null, $"no plugin '{id}' (see plugin list)");
        var reopen = _closed.Remove(sample.Id) && ReferenceEquals(_vm.Selected, sample);
        _vm.Selected = sample;
        if (!_shown) OnShown();
        else if (reopen) ShowSelected();
        if (!_slots.TryGetValue(sample.Id, out var slot)) return (null, $"could not open '{id}' — see the app log");
        var finished = await Task.WhenAny(slot.Loaded.Task, Task.Delay(timeout));
        if (finished != slot.Loaded.Task) return (slot.View, "timed out waiting for the page to load");
        return slot.Loaded.Task.Result ? (slot.View, null) : (slot.View, "navigation failed");
    }

    internal Task<byte[]?> CaptureAsync(string id)
        => _slots.TryGetValue(id, out var slot) ? slot.Bridge.CaptureFramePngAsync() : Task.FromResult<byte[]?>(null);

    internal IEnumerable<string> OpenIds => _slots.Keys;

    /// <summary>An open plugin's web view (docked or detached), for <c>-cli plugin eval</c>.</summary>
    internal NativeWebView? ViewOf(string id) => _slots.TryGetValue(id, out var slot) ? slot.View : null;

    /// <summary>Reload an open plugin's page where it is (docked or in its own window); false when it is not open.</summary>
    internal bool Reload(string id)
    {
        if (!_slots.TryGetValue(id, out var slot)) return false;
        try { slot.View.Refresh(); return true; }
        catch (Exception ex) { AppLogger.Log($"[Plugins] reload of '{id}' failed: {ex.Message}"); return false; }
    }

    /// <summary>Drop a plugin's view (before uninstall / after reinstall) so its files are let go.</summary>
    private void Release(string sampleId)
    {
        CloseFloating(sampleId);
        if (!_slots.Remove(sampleId, out var slot)) return;
        try { slot.Bridge.Dispose(); } catch { }
        try { ViewHost.Children.Remove(slot.View); } catch { }
        try { (slot.View as IDisposable)?.Dispose(); } catch { }
        if (ReferenceEquals(_active, slot)) _active = null;
    }

    private void TearDown()
    {
        foreach (var id in _slots.Keys.ToArray()) Release(id);
        try { _core?.Dispose(); } catch { }
        _core = null;
    }

    private async Task<string?> PickZipAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return null;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Install WebDev Plugin — pick a .zip",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Plugin package") { Patterns = ["*.zip"] }, FilePickerFileTypes.All],
        });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickFolderAsync(string title, string? initialFolder)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return null;
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(initialFolder))
            options.SuggestedStartLocation = await top.StorageProvider.TryGetFolderFromPathAsync(initialFolder);
        var picked = await top.StorageProvider.OpenFolderPickerAsync(options);
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }
}
