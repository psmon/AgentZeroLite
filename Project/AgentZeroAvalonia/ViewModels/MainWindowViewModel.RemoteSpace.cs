namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// REMOTESPACE: a cluster server's clients in the Terminals sidebar (under WORKSPACES) and in ACTIVE SESSIONS, and the
/// remote terminal view that opens in place of the local terminals. Compiled in every edition so the window's
/// bindings always resolve; it stays empty until <c>MainWindowViewModel.Cluster.cs</c> attaches a node.
/// </summary>
public partial class MainWindowViewModel
{
    private RemoteSpaceViewModel? _remoteSpace;
    private RemoteTerminalViewModel? _remoteTerminal;

    public RemoteSpaceViewModel RemoteSpace => _remoteSpace ??= CreateRemoteSpace();

    public RemoteTerminalViewModel RemoteTerminal => _remoteTerminal ??= new RemoteTerminalViewModel(RemoteSpace);

    public bool IsRemoteTerminalPage => Page == AppPage.RemoteTerminal;

    private RemoteSpaceViewModel CreateRemoteSpace()
    {
        var space = new RemoteSpaceViewModel();
        space.OpenRequested += tab =>
        {
            RemoteTerminal.Show(tab);
            Page = AppPage.RemoteTerminal;
        };
        space.RenameRequested += tab =>
        {
            RemoteTerminal.ShowRename(tab);
            Page = AppPage.RemoteTerminal;
        };
        space.NewTerminalRequested += node =>
        {
            RemoteTerminal.ShowNew(node);
            Page = AppPage.RemoteTerminal;
        };
        return space;
    }

    /// <summary>The page changed: the remote view reads only while shown, and a local page clears its mark.</summary>
    private void RemotePageChanged(AppPage page)
    {
        OnPropertyChanged(nameof(IsRemoteTerminalPage));
        if (_remoteTerminal is null) return;
        _remoteTerminal.PageShown(page == AppPage.RemoteTerminal);
        if (page != AppPage.RemoteTerminal) RemoteSpace.Current = null;
        else if (_remoteTerminal.Tab is { } tab) RemoteSpace.Current = tab;
    }
}
