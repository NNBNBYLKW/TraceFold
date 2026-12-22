using CommunityToolkit.Mvvm.ComponentModel;
using TraceFold.Media.Application.Startup;

namespace TraceFold.Media.Desktop.Shell;

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly IStartupCoordinator _startupCoordinator;
    private long _pageNavigationVersion;
    private long _hostBindingGeneration;

    public ShellViewModel(IStartupCoordinator startupCoordinator)
    {
        _startupCoordinator = startupCoordinator;
        _startupCoordinator.StatusChanged += OnStatusChanged;
        ApplyStatus(_startupCoordinator.Current);
    }

    [ObservableProperty]
    public partial string SelectedPageKey { get; set; } = "inbox";

    [ObservableProperty]
    public partial StartupState StartupState { get; set; }

    [ObservableProperty]
    public partial string StartupMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsStartupInfoBarOpen { get; set; }

    internal event Action<long>? PageNavigationStarted;

    internal void InvalidatePageNavigation()
    {
        long version = Interlocked.Increment(
            ref _pageNavigationVersion);
        RaisePageNavigationStarted(version);
    }

    internal long BeginPageNavigation()
    {
        long version = Interlocked.Increment(
            ref _pageNavigationVersion);
        RaisePageNavigationStarted(version);
        return version;
    }

    internal bool TryCommitPageNavigation(long version, string pageKey)
    {
        if (!IsPageNavigationCurrent(version))
            return false;

        SelectedPageKey = pageKey;
        return true;
    }

    internal bool IsPageNavigationCurrent(long version) =>
        version == Volatile.Read(ref _pageNavigationVersion);

    internal long CurrentPageNavigationVersion =>
        Volatile.Read(ref _pageNavigationVersion);

    internal long HostBindingGeneration =>
        Volatile.Read(ref _hostBindingGeneration);

    private void RaisePageNavigationStarted(long version)
    {
        Action<long>? handlers = PageNavigationStarted;
        if (handlers is null)
            return;
        foreach (Action<long> handler in handlers
            .GetInvocationList()
            .Cast<Action<long>>())
        {
            try
            {
                handler(version);
            }
            catch
            {
                // Observers cannot block a shell navigation transition.
            }
        }
    }

    private void OnStatusChanged(object? sender, StartupStatus status) =>
        ApplyStatus(status);

    private void ApplyStatus(StartupStatus status)
    {
        if (StartupState != status.State)
            Interlocked.Increment(ref _hostBindingGeneration);
        StartupState = status.State;
        StartupMessage = status.Message;
        IsStartupInfoBarOpen = status.State != Application.Startup.StartupState.Ready;
        if (status.State == Application.Startup.StartupState.SetupRequired)
        {
            SelectedPageKey = "settings";
        }
    }
}
