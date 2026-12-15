using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using Agent.Common;
using Agent.Common.Agents;
using Agent.Common.Data;
using Agent.Common.Data.Entities;
using Agent.Common.Module;
using Agent.Common.Services;
using Agent.Common.Wearable;
using AgentZeroAvalonia.Layout;
using AgentZeroAvalonia.Services;
using AgentZeroAvalonia.Terminal;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>Which full-area page is showing — the WPF host's activity-bar pages, minus what is out of scope.</summary>
public enum AppPage
{
    Terminals,
    Settings,
    Wearable,
    Plugins,
    Remote,
    Capture,
    ChatGateway,
    Cluster,
    /// <summary>A cluster client's terminal, opened from REMOTESPACE (<c>MainWindowViewModel.RemoteSpace.cs</c>).</summary>
    RemoteTerminal,
}

/// <summary>
/// The shell (M0034) plus the workspace/terminal model (M0035) and the split/tab
/// commands (M0036): workspaces, their tabs and panes, which one is active, the CLI
/// definitions this OS can launch, the hotkey table, and the persistence that keeps all
/// of it in the same rows the WPF host reads. The view owns the renderers and listens
/// to <see cref="ActiveTerminalChanged"/> / <see cref="TabClosed"/>.
/// </summary>
public partial class MainWindowViewModel : ObservableObject
{
    [ObservableProperty] private AppPage _page = AppPage.Terminals;
    [ObservableProperty] private bool _sidebarExpanded = true;
    [ObservableProperty] private bool _botVisible;
    [ObservableProperty] private string _botStatus = "Bot: not started";

    /// <summary>
    /// Whether the bot sits in the shell or in its own window (M0041). Persisted in the
    /// shared <c>AppWindowState.IsBotDocked</c> column, so the WPF host comes up the same way.
    /// </summary>
    [ObservableProperty] private bool _botDocked = true;

    /// <summary>
    /// Height of the docked pane, remembered across a maximize/restore. 280 is the WPF
    /// host's <c>_botDockNormalHeight</c>.
    /// </summary>
    [ObservableProperty] private double _botPaneHeight = 280;

    [ObservableProperty] private bool _botMaximized;
    [ObservableProperty] private string _statusText = "Ready";
    [ObservableProperty] private WorkspaceViewModel? _activeWorkspace;

    public string VersionLabel { get; }

    public ObservableCollection<WorkspaceViewModel> Workspaces { get; } = new();

    /// <summary>The definitions this OS can launch, in the settings' sort order.</summary>
    public ObservableCollection<CliDefinition> CliDefinitions { get; } = new();

    /// <summary>The chords both the renderer and the window answer to.</summary>
    public IReadOnlyList<HotkeyBinding> Hotkeys { get; private set; }

    /// <summary>Settings → Shortcuts saved: the table was rebuilt; open renderers need it too.</summary>
    public event Action? HotkeysChanged;

    /// <summary>Re-read shortcut-settings.json and rebuild the table (live, no restart).</summary>
    public void ReloadHotkeys()
    {
        ShortcutSettings? shortcuts = null;
        try { shortcuts = ShortcutSettingsStore.Load(); } catch { }
        Hotkeys = HotkeyTable.Build(shortcuts, OperatingSystem.IsMacOS());
        AppLogger.Log($"[Hotkey] table rebuilt | {Hotkeys.Count} chord(s)");
        HotkeysChanged?.Invoke();
    }

    /// <summary>The AgentBot pane (M0037), fed the active terminal and the workspace list.</summary>
    public AgentBotViewModel Bot { get; }

    /// <summary>The settings page (M0038).</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>Terminal appearance was saved — the view re-posts the config to every open renderer.</summary>
    public event Action? TerminalAppearanceChanged;

    /// <summary>The active tab, the active workspace, or the split layout changed — the view re-lays the renderers out.</summary>
    public event Action? ActiveTerminalChanged;

    /// <summary>A tab left its workspace — the view kills its child.</summary>
    public event Action<WorkspaceViewModel, TerminalTabViewModel>? TabClosed;

    /// <summary>A workspace was removed — the view tears its tabs down.</summary>
    public event Action<WorkspaceViewModel>? WorkspaceRemoved;

    /// <summary>Move focus to the pane in a direction — needs the view's rectangles.</summary>
    public event Action<FocusDirection>? FocusPaneRequested;

    /// <summary>Open the find bar in the active terminal (Ctrl+Shift+F from outside it, or the palette).</summary>
    public event Action<TerminalTabViewModel>? FindRequested;

    /// <summary>Relaunch one tab's process (context menu / CLI).</summary>
    public event Action<WorkspaceViewModel, TerminalTabViewModel>? RestartRequested;

    /// <summary>Detach a tab into its own window (true) or dock it back (false) — the view owns the windows.</summary>
    public event Action<WorkspaceViewModel, TerminalTabViewModel, bool>? FloatRequested;

    private readonly DispatcherTimer _persistTimer;
    private bool _persistPending;

    public MainWindowViewModel()
    {
        var info = Assembly.GetEntryAssembly()?
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = info.IndexOf('+');
        VersionLabel = "v" + (plus >= 0 ? info[..plus] : info);
        WireCodeTabs();
        Workspaces.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasWorkspaces));
            OnPropertyChanged(nameof(HasNoWorkspaces));
            OnPropertyChanged(nameof(EmptyStateHint));
        };

        ShortcutSettings? shortcuts = null;
        try { shortcuts = ShortcutSettingsStore.Load(); } catch { }
        Hotkeys = HotkeyTable.Build(shortcuts, OperatingSystem.IsMacOS());

        _persistTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _persistTimer.Tick += (_, _) => FlushPersist();

        Bot = new AgentBotViewModel
        {
            ActiveSession = () => ActiveWorkspace?.ActiveTab?.Session,
            ActiveSessionLabel = () => ActiveWorkspace?.ActiveTab is { } t ? $"{ActiveWorkspace.DisplayName} / {t.Title}" : null,
            Groups = () => Groups,
            ActiveDirectory = () => ActiveWorkspace?.DirectoryPath,
            Post = a => Dispatcher.UIThread.Post(a),
        };
        Bot.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AgentBotViewModel.Mode) or nameof(AgentBotViewModel.AiBusy))
                BotStatus = $"Bot: {Bot.ModeLabel}" + (Bot.AiBusy ? " · working" : "");
        };

        // M0041 — the bot follows the active terminal: header, session notice and the
        // AgentEventStream that watches for approval prompts and links.
        ActiveTerminalChanged += RefreshBotSession;

        // Where the bot was last left. The column is shared with the WPF host. Written to the
        // backing field so construction neither saves nor asks for a window that has no
        // listener yet — the view reads BotDocked when it subscribes.
        try { _botDocked = CliWorkspacePersistence.LoadWindowState()?.IsBotDocked ?? true; }
        catch (Exception ex) { AppLogger.LogError("[Bot] dock state load failed", ex); }

#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        // Only where the host can actually start: the Store MSIX leaves AgentZeroWearable.exe out
        // (build-msix.ps1 -p:IncludeWearableHost=false), and a page whose Start can only fail
        // is a broken feature to a reviewer.
        if (WearableHostLauncher.Supported && new WearableHostLauncher(configuration).ResolveHostPath() is not null)
            Wearable = new WearableViewModel(configuration);

        Plugins = new PluginsViewModel();
        InitRemote();
        InitCapture();
        InitChatGateway();
        InitCluster();

        Settings = new SettingsViewModel();
        Settings.CliDefinitionsChanged += ReloadCliDefinitions;
        Settings.AppearanceChanged += () => TerminalAppearanceChanged?.Invoke();
        Settings.Notifications.Changed += ReloadAttentionSettings;
        Settings.Notifications.TestRequested += TestAttention;
        Settings.Shortcuts.Saved += ReloadHotkeys;
    }

    // ── Spend chip (Settings → Budget) ───────────────────────────────────────

    private Avalonia.Threading.DispatcherTimer? _costTimer;

    /// <summary>Re-price the month every minute for the status bar (the collectors add records as agents work).</summary>
    public void StartCostMonitor()
    {
        if (_costTimer is not null) return;
        _costTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _costTimer.Tick += (_, _) => _ = Settings.Budget.RefreshInBackgroundAsync();
        _costTimer.Start();
        _ = Settings.Budget.RefreshInBackgroundAsync();
    }

    [RelayCommand]
    private void OpenBudget()
    {
        Settings.Section = SettingsSection.Budget;
        Page = AppPage.Settings;
    }

    /// <summary>Re-read the definitions this OS can launch (after the settings page changed them).</summary>
    public void ReloadCliDefinitions()
    {
        try
        {
            using var db = new AppDbContext();
            var fresh = db.CliDefinitions.AsNoTracking().OrderBy(d => d.SortOrder).ThenBy(d => d.Id).ToList()
                .Where(d => TerminalLaunchPlanner.IsAvailableOnThisOs(d)).ToList();
            CliDefinitions.Clear();
            foreach (var d in fresh) CliDefinitions.Add(d);
            AppLogger.Log($"[Workspaces] CLI definitions reloaded: {CliDefinitions.Count}");
        }
        catch (Exception ex)
        {
            AppLogger.LogError("[Workspaces] reloading CLI definitions failed", ex);
        }
    }

    public bool IsTerminalsPage => Page == AppPage.Terminals;
    public bool IsSettingsPage => Page == AppPage.Settings;
    public bool IsWearablePage => Page == AppPage.Wearable;
    public bool IsPluginsPage => Page == AppPage.Plugins;
    public bool IsRemotePage => Page == AppPage.Remote;
    public bool IsCapturePage => Page == AppPage.Capture;
    public bool IsChatGatewayPage => Page == AppPage.ChatGateway;
    public bool IsClusterPage => Page == AppPage.Cluster;

    /// <summary>
    /// The Discord page (the terminals from a Discord channel) — in every edition but the Mac App Store's
    /// (<c>-p:IncludeChatGateway=false</c>): it listens on nothing, so the Microsoft Store MSIX keeps it.
    /// See <c>MainWindowViewModel.ChatGateway.cs</c>.
    /// </summary>
#if CHAT_GATEWAY
    public bool ChatGatewaySupported => true;
#else
    public bool ChatGatewaySupported => false;
#endif

    /// <summary>Builds the Discord page where it is compiled in (<c>MainWindowViewModel.ChatGateway.cs</c>).</summary>
    partial void InitChatGateway();

    /// <summary>One detection pass's states, for the gateway's own alerts (UI thread).</summary>
    partial void ChatObserve(IReadOnlyList<Agent.Common.Agents.TerminalAgentState> states);

    /// <summary>A program-sent notification, for the gateway (UI thread).</summary>
    partial void ChatNotify(TerminalTabViewModel tab, Agent.Common.Agents.TerminalNotification note);

    /// <summary>
    /// The Chat capture page (Teams / Slack / KakaoTalk → text) exists in the Windows download builds
    /// only: it scrolls and types in other programs' windows, so the Store MSIX compiles it out
    /// (<c>-p:IncludeDesktopControl=false</c>), and it needs UI Automation, which is Windows'.
    /// See <c>MainWindowViewModel.Capture.cs</c>.
    /// </summary>
#if DESKTOP_CONTROL
    public bool CaptureSupported => OperatingSystem.IsWindows();
#else
    public bool CaptureSupported => false;
#endif

    /// <summary>Builds the Chat capture page where it is compiled in (<c>MainWindowViewModel.Capture.cs</c>).</summary>
    partial void InitCapture();

    /// <summary>
    /// The Remote page (browser control of the terminals) exists only in the download builds:
    /// the Store MSIX and the Mac App Store build compile it out (<c>-p:IncludeRemote=false</c>),
    /// so they never open a listening socket. See <c>MainWindowViewModel.Remote.cs</c>.
    /// </summary>
#if REMOTE_CONTROL
    public bool RemoteSupported => true;
#else
    public bool RemoteSupported => false;
#endif

    /// <summary>
    /// AgentZero Cluster (🔗) — server / client on the internal network. Every edition but the Mac App Store's, which
    /// compiles it out (<c>-p:IncludeCluster=false</c>); the Microsoft Store MSIX keeps it. See
    /// <c>MainWindowViewModel.Cluster.cs</c>.
    /// </summary>
#if AGENT_CLUSTER
    public bool ClusterSupported => true;
#else
    public bool ClusterSupported => false;
#endif

    /// <summary>
    /// The client's mini form: admitted by a server (or reconnecting to it), this window is driven from there — only
    /// the terminals and a strip saying so. The view shrinks the window and gives its size back when this goes off.
    /// </summary>
    [ObservableProperty] private bool _clusterMini;

    /// <summary>The mini form's strip: who drives this window, and the last thing done.</summary>
    [ObservableProperty] private string _clusterMiniText = "";

    /// <summary>The full shell (activity bar, sidebar) — everything the mini form hides.</summary>
    public bool ShowFullShell => !ClusterMini;

    partial void OnClusterMiniChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowFullShell));
        if (value)
        {
            Page = AppPage.Terminals;
            BotVisible = false;
            CodeVisible = false;
        }
        RaiseSidebar();
    }

    /// <summary>Builds the Cluster page where it is compiled in (<c>MainWindowViewModel.Cluster.cs</c>).</summary>
    partial void InitCluster();

    /// <summary>The mini strip's ■ Leave: stop joining (the client's own choice — final, not woken).</summary>
    [RelayCommand] private void LeaveCluster() => ClusterLeave();

    partial void ClusterLeave();

    /// <summary>The last thing the server did in this window — the mini strip's second line.</summary>
    [ObservableProperty] private string _clusterMiniActivity = "";

    /// <summary>Tells the Cluster page whether it is on screen (it refreshes the node list only then).</summary>
    partial void ClusterPageShown(bool visible);

    /// <summary>Builds the Remote page where it is compiled in (<c>MainWindowViewModel.Remote.cs</c>).</summary>
    partial void InitRemote();

    /// <summary>Tells the Remote page whether it is on screen (it polls only then).</summary>
    partial void RemotePageShown(bool visible);

    /// <summary>The Plugins page (the WPF host's WebDev page) — web plugins over the shared JS bridge.</summary>
    public PluginsViewModel Plugins { get; }

    /// <summary>The page exists where the watch's host can run: Windows (WinRT BLE) and a build that ships it (not the Store MSIX).</summary>
    public bool WearableSupported => Wearable is not null;

    /// <summary>The Wearable page; null where the host cannot run.</summary>
    public WearableViewModel? Wearable { get; }
    public bool HasWorkspaces => Workspaces.Count > 0;
    public bool HasNoWorkspaces => Workspaces.Count == 0;
    public bool HasActiveWorkspace => ActiveWorkspace is not null;
    public bool HasActiveTab => ActiveWorkspace?.ActiveTab is not null;

    public string EmptyStateHint => Workspaces.Count == 0
        ? "Add a workspace folder from the sidebar to open terminals in it."
        : "No terminal is open in this workspace yet.";

    /// <summary>The CLI catalog's view of the workspaces (terminal-list, the bot's toolbelt).</summary>
    public IReadOnlyList<ICliGroupInfo> Groups => Workspaces;

    partial void OnPageChanged(AppPage value)
    {
        OnPropertyChanged(nameof(IsTerminalsPage));
        OnPropertyChanged(nameof(IsSettingsPage));
        OnPropertyChanged(nameof(IsWearablePage));
        OnPropertyChanged(nameof(IsPluginsPage));
        OnPropertyChanged(nameof(IsRemotePage));
        OnPropertyChanged(nameof(IsCapturePage));
        OnPropertyChanged(nameof(IsChatGatewayPage));
        OnPropertyChanged(nameof(IsClusterPage));
        ClusterPageShown(value == AppPage.Cluster);
        RemotePageChanged(value);
        RemotePageShown(value == AppPage.Remote);
        RaiseSidebar();
        if (value == AppPage.Plugins) Plugins.NotifyShown();
        if (value == AppPage.Settings) Settings.NotifyShown();
    }

    partial void OnActiveWorkspaceChanged(WorkspaceViewModel? oldValue, WorkspaceViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsActive = false;
        if (newValue is not null) newValue.IsActive = true;
        RefreshActiveWorkspaceMarks();
        OnPropertyChanged(nameof(HasActiveWorkspace));
        OnPropertyChanged(nameof(EmptyStateHint));
        // The code view shows the active workspace's files (loaded only while it is open).
        if (CodeVisible) Code.FollowWorkspace(newValue);
        RaiseActiveTerminalChanged();
    }

    /// <summary>
    /// Re-mark which top-level row holds the active workspace when that workspace is a worktree
    /// nested under it — after a switch, and after the worktree lists are rebuilt.
    /// </summary>
    internal void RefreshActiveWorkspaceMarks() => RefreshTreeMarks();

    [RelayCommand] private void ShowTerminals() => Page = AppPage.Terminals;
    [RelayCommand] private void ShowSettings() => Page = Page == AppPage.Settings ? AppPage.Terminals : AppPage.Settings;
    [RelayCommand] private void ShowWearable() => Page = Page == AppPage.Wearable ? AppPage.Terminals : AppPage.Wearable;
    [RelayCommand] private void ShowPlugins() => Page = Page == AppPage.Plugins ? AppPage.Terminals : AppPage.Plugins;
    [RelayCommand] private void ShowCapture() => Page = Page == AppPage.Capture || !CaptureSupported ? AppPage.Terminals : AppPage.Capture;
    [RelayCommand] private void ShowChatGateway() => Page = Page == AppPage.ChatGateway || !ChatGatewaySupported ? AppPage.Terminals : AppPage.ChatGateway;
    [RelayCommand] private void ShowCluster() => Page = Page == AppPage.Cluster || !ClusterSupported || ClusterMini ? AppPage.Terminals : AppPage.Cluster;
    [RelayCommand] private void ShowRemote() => Page = Page == AppPage.Remote || !RemoteSupported ? AppPage.Terminals : AppPage.Remote;
    [RelayCommand] private void ToggleSidebar() => SidebarExpanded = !SidebarExpanded;

    /// <summary>
    /// The workspace sidebar belongs to the Terminals page only. Settings, Wearable and Plugins
    /// are app-wide — nothing on them depends on which workspace is picked — so they take the
    /// whole width right of the activity bar instead of sitting beside a workspace list.
    /// <see cref="SidebarExpanded"/> is the person's choice for the Terminals page and is kept.
    /// </summary>
    public bool WorkspaceSidebarVisible => (IsTerminalsPage || Page == AppPage.RemoteTerminal) && SidebarExpanded && !ClusterMini;

    /// <summary>The slim "›" strip that brings the sidebar back — Terminals page only, like the sidebar.</summary>
    public bool WorkspaceSidebarStripVisible => (IsTerminalsPage || Page == AppPage.RemoteTerminal) && !SidebarExpanded && !ClusterMini;

    partial void OnSidebarExpandedChanged(bool value) => RaiseSidebar();

    private void RaiseSidebar()
    {
        OnPropertyChanged(nameof(WorkspaceSidebarVisible));
        OnPropertyChanged(nameof(WorkspaceSidebarStripVisible));
    }
    [RelayCommand] private void ToggleBot()
    {
        BotVisible = !BotVisible;
        if (BotVisible) Bot.AttachActors();
    }

    // ── M0041: docked pane ↔ floating window ─────────────────────────────────

    /// <summary>True when the bot should be drawn inside the shell right now.</summary>
    public bool BotDockVisible => BotVisible && BotDocked;

    /// <summary>Raised with "should the floating window be open"; the view opens/closes it.</summary>
    public event Action<bool>? BotFloatRequested;

    partial void OnBotVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(BotDockVisible));
        if (value) BottomTab = BottomTab.Bot;   // summoning the bot brings its tab to the front
        RaiseBottomPanel();
        BotFloatRequested?.Invoke(value && !BotDocked);
    }

    partial void OnBotDockedChanged(bool value)
    {
        OnPropertyChanged(nameof(BotDockVisible));
        RaiseBottomPanel();
        BotFloatRequested?.Invoke(BotVisible && !value);
        CliWorkspacePersistence.SaveBotDocked(value);
    }

    /// <summary>Ctrl+Shift+` — move the bot between the shell and its own window.</summary>
    [RelayCommand]
    public void ToggleBotEmbedded()
    {
        if (!BotVisible)
        {
            // Nothing on screen to move: summon the bot first, as the WPF host does.
            BotVisible = true;
            Bot.AttachActors();
            return;
        }
        BotDocked = !BotDocked;
        StatusText = BotDocked ? "BOT EMBEDDED" : "BOT FLOATING";
    }

    [RelayCommand] public void EmbedBot() { if (!BotDocked) ToggleBotEmbedded(); }
    [RelayCommand] public void UndockBot() { if (BotDocked) ToggleBotEmbedded(); }

    [RelayCommand]
    public void ToggleBotMaximized() => BotMaximized = !BotMaximized;

    [RelayCommand]
    public void CloseBot()
    {
        BotVisible = false;
        BotMaximized = false;
    }
    [RelayCommand] private void NewTerminalDefault() => NewTerminal(CliDefinitions.FirstOrDefault());
    [RelayCommand] private void SplitRight() => Split(vertical: false);
    [RelayCommand] private void SplitDown() => Split(vertical: true);

    // ── state ────────────────────────────────────────────────────────────────

    /// <summary>Definitions from the database (filtered to this OS) and the persisted workspaces, tabs and layouts.</summary>
    public void LoadState()
    {
        try
        {
            using var db = new AppDbContext();
            foreach (var def in db.CliDefinitions.AsNoTracking().OrderBy(d => d.SortOrder).ThenBy(d => d.Id).ToList())
            {
                if (TerminalLaunchPlanner.IsAvailableOnThisOs(def)) CliDefinitions.Add(def);
            }
            AppLogger.Log($"[Workspaces] {CliDefinitions.Count} CLI definition(s) available on this OS");
        }
        catch (Exception ex)
        {
            AppLogger.LogError("[Workspaces] loading CLI definitions failed", ex);
        }

        try
        {
            foreach (var snap in CliWorkspacePersistence.LoadCliGroups())
            {
                var ws = CreateWorkspace(snap.DirectoryPath, snap.DisplayName);
                foreach (var t in snap.Tabs)
                {
                    var tab = CreateTab(ws, t.Title, t.CliDefinitionId, FindDefinition(t.CliDefinitionId), t.Uid);
                    tab.AgentSessions = t.AgentSessions;
                    ws.Tabs.Add(tab);
                }
                ws.RestoreLayout(snap.DockLayoutJson);
                Workspaces.Add(ws);
                TerminalActorBinder.RegisterWorkspace(ws);
                if (ws.Tabs.Count > 0)
                    ws.ActiveTab = ws.Tabs[Math.Clamp(snap.ActiveTabIndex, 0, ws.Tabs.Count - 1)];
                if (ws.Layout.PaneCount > 1)
                    AppLogger.Log($"[Workspaces] '{ws.DisplayName}' split restored | panes={ws.Layout.PaneCount} tabs={ws.Tabs.Count}");
            }
            AppLogger.Log($"[Workspaces] restored {Workspaces.Count} workspace(s), {Workspaces.Sum(w => w.Tabs.Count)} tab(s)");
        }
        catch (Exception ex)
        {
            AppLogger.LogError("[Workspaces] restoring workspaces failed", ex);
        }

        ActiveWorkspace = Workspaces.FirstOrDefault();
    }

    public CliDefinition? FindDefinition(int id) => CliDefinitions.FirstOrDefault(d => d.Id == id);

    // ── workspaces ───────────────────────────────────────────────────────────

    /// <param name="preferredName">The name to use instead of the folder's (a Codex worktree's folder is the repository's own name).</param>
    public WorkspaceViewModel AddWorkspace(string path, string? preferredName = null)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var existing = Workspaces.FirstOrDefault(w => string.Equals(w.DirectoryPath, full,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (existing is not null)
        {
            ActiveWorkspace = existing;
            return existing;
        }

        var baseName = string.IsNullOrWhiteSpace(preferredName) ? Path.GetFileName(full) : preferredName.Trim();
        if (string.IsNullOrEmpty(baseName)) baseName = full;
        var name = baseName;
        for (var n = 2; Workspaces.Any(w => w.DisplayName == name); n++) name = $"{baseName}-{n}";

        var ws = CreateWorkspace(full, name);
        Workspaces.Add(ws);
        TerminalActorBinder.RegisterWorkspace(ws);
        ActiveWorkspace = ws;
        Persist();
        AppLogger.Log($"[Workspaces] added '{name}' -> {full}");
        return ws;
    }

    private readonly Agent.Common.Platform.IFolderOpener _folderOpener = Agent.Common.Platform.FolderOpener.Create();

    /// <summary>Sidebar context menu: show a workspace's (or worktree's) folder in Explorer / Finder.</summary>
    public void OpenFolder(string path)
    {
        var error = _folderOpener.Open(path);
        if (error is null)
        {
            StatusText = $"Opened {path}";
            return;
        }
        StatusText = $"Could not open the folder — {error}";
        AppLogger.Log($"[Workspace] open folder failed ({_folderOpener.Platform}) | {error}");
    }

    /// <summary>The window's clipboard; set by MainWindow (the clipboard belongs to a TopLevel).</summary>
    public Func<string, Task>? ClipboardWriter { get; set; }

    /// <summary>Sidebar context menu: a workspace's or worktree's path onto the clipboard.</summary>
    public async void CopyText(string text)
    {
        if (ClipboardWriter is null) return;
        try
        {
            await ClipboardWriter(text);
            StatusText = $"Copied {text}";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not copy — {ex.Message}";
        }
    }

    public void RemoveWorkspace(WorkspaceViewModel ws)
    {
        if (!Workspaces.Remove(ws)) return;
        WorkspaceRemoved?.Invoke(ws);
        TerminalActorBinder.UnregisterWorkspace(ws);
        if (ReferenceEquals(ActiveWorkspace, ws)) ActiveWorkspace = Workspaces.FirstOrDefault();
        Persist();
        AppLogger.Log($"[Workspaces] removed '{ws.DisplayName}'");
    }

    private WorkspaceViewModel CreateWorkspace(string path, string name)
    {
        var ws = new WorkspaceViewModel(path, name)
        {
            ActivateRequested = ActivateWorkspaceRow,
            RemoveRequested = RemoveWorkspace,
            OpenFolderRequested = OpenFolder,
            CopyTextRequested = CopyText,
            OpenTurnsRequested = w => OpenTurnHistory(w),
        };
        ws.PropertyChanged += OnWorkspacePropertyChanged;
        ws.LayoutChanged += () =>
        {
            if (ReferenceEquals(ws, ActiveWorkspace)) RaiseActiveTerminalChanged();
            Persist();
        };
        return ws;
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceViewModel.ActiveTab)) return;
        if (ReferenceEquals(sender, ActiveWorkspace)) RaiseActiveTerminalChanged();
        Persist();
    }

    // ── tabs ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Open a terminal for <paramref name="def"/> in <paramref name="workspace"/> (default: the active one),
    /// in <paramref name="pane"/> or that workspace's active pane. <paramref name="resume"/> answers the
    /// resume question in advance — set before the tab reaches the layout, because a tab added to the
    /// workspace on screen starts at once.
    /// </summary>
    public TerminalTabViewModel? NewTerminal(CliDefinition? def, PaneNode<TerminalTabViewModel>? pane = null,
        WorkspaceViewModel? workspace = null, ResumeChoice? resume = null)
    {
        var ws = workspace ?? ActiveWorkspace;
        if (ws is null)
        {
            StatusText = "Add a workspace folder first.";
            return null;
        }
        if (def is null)
        {
            StatusText = "No CLI definition available on this OS.";
            return null;
        }
        var title = def.Name;
        for (var n = 2; ws.Tabs.Any(t => t.Title == title); n++) title = $"{def.Name}-{n}";

        var tab = CreateTab(ws, title, def.Id, def);
        tab.PresetResume = resume;
        ws.Tabs.Add(tab);
        ws.Layout.AddTab(tab, pane ?? ws.ActivePane);
        ws.ActiveTab = tab;
        Persist();
        return tab;
    }

    /// <summary>
    /// Asks the view to start <paramref name="tab"/>'s process now — also a tab of a workspace that is
    /// not on screen, which otherwise starts only when it is first shown. The control is created
    /// hidden, nothing is focused or brought forward. Raised on the UI thread.
    /// </summary>
    public event Action<WorkspaceViewModel, TerminalTabViewModel>? StartTabRequested;

    /// <summary>
    /// Start a tab that has not started (restored tabs wait until they are shown), answering the resume
    /// question with <paramref name="resume"/> (null = ask on screen as usual). Returns an error, or null.
    /// A tab already running is not an error: nothing happens.
    /// </summary>
    public string? StartTab(TerminalTabViewModel tab, ResumeChoice? resume)
    {
        var ws = Workspaces.FirstOrDefault(w => w.Tabs.Contains(tab));
        if (ws is null) return "the tab is not in any workspace";
        if (tab.IsTerminalStarted) return null;
        if (StartTabRequested is null) return "no terminal view to start it in";
        if (resume is not null) tab.PresetResume = resume;
        StartTabRequested(ws, tab);
        return null;
    }

    /// <summary>The tab whose <see cref="TerminalTabViewModel.Uid"/> is <paramref name="uid"/>, with its workspace.</summary>
    public (WorkspaceViewModel Workspace, TerminalTabViewModel Tab)? FindTab(string uid)
    {
        foreach (var ws in Workspaces)
            foreach (var tab in ws.Tabs)
                if (string.Equals(tab.Uid, uid, StringComparison.OrdinalIgnoreCase)) return (ws, tab);
        return null;
    }

    private TerminalTabViewModel CreateTab(WorkspaceViewModel ws, string title, int definitionId, CliDefinition? def,
        string? uid = null)
        => new(title, definitionId, def, uid)
        {
            ActivateRequested = SelectTab,
            CloseRequested = t => CloseTab(ws, t),
        };

    public void SelectTab(TerminalTabViewModel tab)
    {
        if (Page == AppPage.RemoteTerminal) Page = AppPage.Terminals;   // a local tab leaves the remote view
        var ws = Workspaces.FirstOrDefault(w => w.Tabs.Contains(tab));
        if (ws is null) return;
        if (!ReferenceEquals(ActiveWorkspace, ws)) ActiveWorkspace = ws;
        if (!ReferenceEquals(ws.ActiveTab, tab)) ws.ActiveTab = tab;
        else if (ws.Layout.PaneOf(tab) is { } pane && !ReferenceEquals(pane.ActiveTab, tab))
        {
            pane.ActiveTab = tab;
            RaiseActiveTerminalChanged();
        }
        // Clicking the tab that is already active (every click inside its renderer
        // reports one) changes nothing and must not rebuild the pane tree.
    }

    public void CloseTab(WorkspaceViewModel ws, TerminalTabViewModel tab)
    {
        var idx = ws.Tabs.IndexOf(tab);
        if (idx < 0) return;
        var pane = ws.Layout.PaneOf(tab);
        ws.Tabs.RemoveAt(idx);
        ws.Layout.RemoveTab(tab);
        TabClosed?.Invoke(ws, tab);
        if (ReferenceEquals(ws.ActiveTab, tab))
        {
            // Stay in the same pane if it still has tabs; else fall back to the flat order.
            var next = pane?.ActiveTab ?? (ws.Tabs.Count == 0 ? null : ws.Tabs[Math.Min(idx, ws.Tabs.Count - 1)]);
            ws.ActiveTab = next;
        }
        Persist();
    }

    public void RenameTab(WorkspaceViewModel ws, TerminalTabViewModel tab, string newTitle)
    {
        newTitle = newTitle.Trim();
        if (newTitle.Length == 0 || newTitle == tab.Title) return;
        if (ws.Tabs.Any(t => !ReferenceEquals(t, tab) && t.Title == newTitle))
        {
            StatusText = $"A tab named '{newTitle}' already exists in this workspace.";
            return;
        }
        TerminalActorBinder.Rename(ws, tab, newTitle);
        var old = tab.Title;
        tab.Title = newTitle;
        AppLogger.Log($"[Workspaces] renamed '{ws.DisplayName}/{old}' -> '{newTitle}'");
        Persist();
        // The pane's tab strip is drawn from code with the title of the moment, so it showed the
        // old name until a tab switch rebuilt it (the sidebar, bound to Title, changed at once).
        // Re-lay out now — that also moves the bot's header and ACTIVE SESSIONS to the new name.
        if (ReferenceEquals(ws, ActiveWorkspace)) RaiseActiveTerminalChanged();
        else if (_agentTimer is not null) RefreshActiveSessions();
    }

    public void RestartTab(WorkspaceViewModel ws, TerminalTabViewModel tab) => RestartRequested?.Invoke(ws, tab);

    // ── layout commands (M0036) ──────────────────────────────────────────────

    /// <summary>
    /// The WPF host's split: move the active tab into a fresh pane next to its own. A tab
    /// that is alone in its pane has nothing to leave behind, so that case opens a new
    /// terminal of the same kind in the fresh pane instead of doing nothing.
    /// </summary>
    public void Split(bool vertical)
    {
        var ws = ActiveWorkspace;
        var tab = ws?.ActiveTab;
        if (ws is null || tab is null) return;
        if (RefuseFloating(tab, "split")) return;
        var fresh = ws.Layout.SplitOut(tab, vertical);
        if (fresh is not null)
        {
            AppLogger.Log($"[Layout] split {(vertical ? "down" : "right")} | moved '{tab.Title}' | panes={ws.Layout.PaneCount}");
            return; // Layout.Changed already re-laid out and persisted.
        }
        var pane = ws.Layout.PaneOf(tab) ?? ws.Layout.FirstPane;
        fresh = ws.Layout.SplitEmpty(pane, vertical);
        var def = tab.Definition ?? CliDefinitions.FirstOrDefault();
        var opened = NewTerminal(def, fresh);
        if (opened is null)
        {
            ws.Layout.RemoveTab(tab); // nothing could be opened: collapse the empty pane again
            ws.Layout.AddTab(tab, pane);
        }
        AppLogger.Log($"[Layout] split {(vertical ? "down" : "right")} | new '{opened?.Title}' | panes={ws.Layout.PaneCount}");
    }

    public void CloseActivePane()
    {
        var ws = ActiveWorkspace;
        if (ws is null) return;
        foreach (var tab in ws.ActivePane.Tabs.ToList()) CloseTab(ws, tab);
    }

    public void CycleTab(int delta)
    {
        var ws = ActiveWorkspace;
        if (ws is null) return;
        var pane = ws.ActivePane;
        if (pane.Tabs.Count == 0) return;
        var i = pane.ActiveTab is null ? 0 : pane.Tabs.IndexOf(pane.ActiveTab);
        var next = pane.Tabs[((i + delta) % pane.Tabs.Count + pane.Tabs.Count) % pane.Tabs.Count];
        SelectTab(next);
    }

    public void MoveActiveTabToNextPane()
    {
        var ws = ActiveWorkspace;
        var tab = ws?.ActiveTab;
        if (ws is null || tab is null || ws.Layout.PaneCount < 2) return;
        if (RefuseFloating(tab, "move")) return;
        var target = ws.Layout.NextPane(ws.ActivePane);
        ws.Layout.MoveTab(tab, target);
        SelectTab(tab);
    }

    /// <summary>
    /// A tab dragged along a tab strip, or onto another pane's (also <c>-cli terminal-move</c>): put it at
    /// <paramref name="index"/> of <paramref name="target"/> (counted without it), keep the flat tab list —
    /// what is stored — in the same order (<see cref="TabDrop.FlatIndex{T}"/>), and show it. Null on
    /// success or when nothing had to move; otherwise why not.
    /// </summary>
    public string? MoveTab(WorkspaceViewModel ws, TerminalTabViewModel tab, PaneNode<TerminalTabViewModel> target, int index)
    {
        var source = ws.Layout.PaneOf(tab);
        if (source is null) return $"'{tab.Title}' is not in '{ws.DisplayName}'";
        if (!ReferenceEquals(source, target) && tab.IsFloating)
            return $"'{tab.Title}' is in its own window — dock it back before moving it to another pane";
        if (!ws.Layout.PlaceTab(tab, target, index)) return null;
        var from = ws.Tabs.IndexOf(tab);
        var to = TabDrop.FlatIndex(ws.Tabs, tab, target.Tabs);
        if (from >= 0 && to >= 0 && to != from) ws.Tabs.Move(from, to);
        AppLogger.Log($"[Layout] moved tab '{ws.DisplayName}/{tab.Title}' to {target.Tabs.IndexOf(tab)} of its pane (flat {from} -> {to})");
        SelectTab(tab);
        Persist();
        return null;
    }

    /// <summary>
    /// Smart split: arrange every tab of <paramref name="ws"/> as <paramref name="planId"/> (one of
    /// <see cref="SmartLayout.For"/> for its tab count), <paramref name="main"/> in the main slot and the
    /// rest in reading order. The flat tab list follows that order too (what is stored, and the
    /// <c>-cli</c> tab numbers). Null on success, otherwise why not.
    /// </summary>
    public string? ArrangeTabs(WorkspaceViewModel ws, string planId, TerminalTabViewModel? main = null)
    {
        var order = ws.Layout.ReadingOrder.ToList();
        var plan = SmartLayout.For(order.Count).FirstOrDefault(p => p.Id == planId);
        if (plan is null)
            return order.Count < 2
                ? "smart split needs two terminals or more"
                : $"no layout '{planId}' for {order.Count} terminals — have: {string.Join(", ", SmartLayout.For(order.Count).Select(p => p.Id))}";
        if (main is not null && order.Remove(main)) order.Insert(0, main);
        FollowOrder(ws, order);
        ws.Layout.Arrange(plan.Shape, order);
        AppLogger.Log($"[Layout] smart split '{ws.DisplayName}' as {plan.Id} ({plan.Title}), main '{order[0].Title}'");
        SelectTab(main ?? ws.ActiveTab ?? order[0]);
        Persist();
        return null;
    }

    /// <summary>All tabs of <paramref name="ws"/> back into one pane, in the order they were on screen.</summary>
    public void GatherTabs(WorkspaceViewModel ws)
    {
        var order = ws.Layout.ReadingOrder.ToList();
        if (order.Count == 0) return;
        FollowOrder(ws, order);
        ws.Layout.Gather(order, ws.ActiveTab);
        AppLogger.Log($"[Layout] gathered {order.Count} tab(s) of '{ws.DisplayName}' into one pane");
        if (ws.ActiveTab is { } t) SelectTab(t);
        Persist();
    }

    /// <summary>Make the flat tab list <paramref name="order"/>: an unsplit workspace stores nothing but that order.</summary>
    private static void FollowOrder(WorkspaceViewModel ws, IReadOnlyList<TerminalTabViewModel> order)
    {
        for (var i = 0; i < order.Count; i++)
        {
            var at = ws.Tabs.IndexOf(order[i]);
            if (at >= 0 && at != i) ws.Tabs.Move(at, i);
        }
    }

    // ── detach / dock (the WPF host's Float / Dock) ──────────────────────────

    /// <summary>Tabs currently in their own window, across every workspace.</summary>
    public int FloatingCount => Workspaces.Sum(w => w.Tabs.Count(t => t.IsFloating));

    /// <summary>Detach <paramref name="tab"/> into its own window; it keeps running.</summary>
    public void FloatTab(TerminalTabViewModel tab)
    {
        var ws = Workspaces.FirstOrDefault(w => w.Tabs.Contains(tab));
        if (ws is null || tab.IsFloating) return;
        FloatRequested?.Invoke(ws, tab, true);
    }

    /// <summary>Put a detached tab back in its pane.</summary>
    public void DockTab(TerminalTabViewModel tab)
    {
        var ws = Workspaces.FirstOrDefault(w => w.Tabs.Contains(tab));
        if (ws is null || !tab.IsFloating) return;
        FloatRequested?.Invoke(ws, tab, false);
    }

    /// <summary>The active tab if it is docked, for <see cref="WindowCommandIds.Float"/>.</summary>
    public void FloatActive()
    {
        var tab = ActiveWorkspace?.ActiveTab;
        if (tab is null) { StatusText = "No terminal to detach."; return; }
        if (tab.IsFloating) { StatusText = $"'{tab.Title}' is already in its own window."; return; }
        FloatTab(tab);
    }

    /// <summary>
    /// <see cref="WindowCommandIds.Dock"/>: the active tab if it is detached, else the active
    /// workspace's detached tab when there is exactly one (so the chord works from the main window).
    /// </summary>
    public void DockActive()
    {
        var ws = ActiveWorkspace;
        if (ws is null) return;
        var tab = ws.ActiveTab is { IsFloating: true } active ? active
                : ws.Tabs.Count(t => t.IsFloating) == 1 ? ws.Tabs.First(t => t.IsFloating) : null;
        if (tab is null)
        {
            StatusText = ws.Tabs.Any(t => t.IsFloating)
                ? "Several terminals are detached — select the one to dock, or use its ↩ Dock back."
                : "No detached terminal in this workspace.";
            return;
        }
        DockTab(tab);
    }

    /// <summary>Split and move act on the main window's panes; a detached tab is not in one on screen.</summary>
    private bool RefuseFloating(TerminalTabViewModel tab, string verb)
    {
        if (!tab.IsFloating) return false;
        StatusText = $"Cannot {verb} '{tab.Title}' while it is in its own window — dock it back first.";
        return true;
    }

    /// <summary>A chord, from the renderer (<c>hotkey</c> message) or the window.</summary>
    public void HandleHotkey(string name)
    {
        AppLogger.Log($"[Hotkey] {name}");
        switch (name)
        {
            case WindowCommandIds.SplitRight: Split(false); break;
            case WindowCommandIds.SplitDown: Split(true); break;
            case WindowCommandIds.TerminalAdd: NewTerminalDefault(); break;
            case WindowCommandIds.CloseTab:
                if (ActiveWorkspace?.ActiveTab is { } t) CloseTab(ActiveWorkspace, t);
                break;
            case WindowCommandIds.PanelToggle: ToggleBot(); break;
            case WindowCommandIds.Float: FloatActive(); break;
            case WindowCommandIds.Dock: DockActive(); break;
            case HotkeyTable.BotToggle: ToggleBot(); break;
            case HotkeyTable.BotEmbedToggle: ToggleBotEmbedded(); break;
            case HotkeyTable.CodeToggle: ToggleCode(); break;
            case HotkeyTable.PaletteOpen: OpenPalette(); break;
            case HotkeyTable.TerminalFind:
                if (ActiveWorkspace?.ActiveTab is { } findIn) FindRequested?.Invoke(findIn);
                break;
            case HotkeyTable.NextTab: CycleTab(+1); break;
            case HotkeyTable.PrevTab: CycleTab(-1); break;
            case HotkeyTable.MoveTabNextPane: MoveActiveTabToNextPane(); break;
            case HotkeyTable.ClosePane: CloseActivePane(); break;
            case HotkeyTable.FocusLeft: FocusPaneRequested?.Invoke(FocusDirection.Left); break;
            case HotkeyTable.FocusRight: FocusPaneRequested?.Invoke(FocusDirection.Right); break;
            case HotkeyTable.FocusUp: FocusPaneRequested?.Invoke(FocusDirection.Up); break;
            case HotkeyTable.FocusDown: FocusPaneRequested?.Invoke(FocusDirection.Down); break;
        }
    }

    private void RaiseActiveTerminalChanged()
    {
        OnPropertyChanged(nameof(HasActiveTab));
        ActiveTerminalChanged?.Invoke();
        // Move the ACTIVE SESSIONS highlight now rather than on the next detection tick
        // (only once the monitor runs — construction and LoadState come first).
        if (_agentTimer is not null) RefreshActiveSessions();
    }

    /// <summary>Points the bot at whichever terminal is now active — the WPF <c>RefreshSessionInfo</c>.</summary>
    private void RefreshBotSession()
        => Bot.OnActiveSessionChanged(ActiveWorkspace?.DisplayName, ActiveWorkspace?.ActiveTab?.Title);

    // ── persistence (debounced: a split or a drag can change the layout many times a second) ──

    private void Persist()
    {
        _persistPending = true;
        _persistTimer.Stop();
        _persistTimer.Start();
    }

    /// <summary>Write now — on shutdown, and when the timer fires.</summary>
    public void FlushPersist()
    {
        _persistTimer.Stop();
        if (!_persistPending) return;
        _persistPending = false;
        try { CliWorkspacePersistence.SaveCliGroups(Groups); }
        catch (Exception ex) { AppLogger.LogError("[Workspaces] save failed", ex); }
    }
}
