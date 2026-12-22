using System.ComponentModel;
using Serilog;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Audio;

internal sealed class AudioLibraryNavigationCoordinator(
    ShellViewModel shell,
    ILibraryAssetNavigationAdapter navigation)
{
    private readonly object _sync = new();
    private ActiveNavigation? _active;

    public async Task<SearchNavigationResult> OpenAsync(
        AudioPlayerViewModel viewModel,
        AudioLibraryNavigationRequest request)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(request);
        var active = new ActiveNavigation(viewModel, request);
        ActiveNavigation? prior = null;
        bool accepted = false;
        lock (_sync)
        {
            bool newerRequestAlreadyActive =
                _active is { } current
                && ReferenceEquals(current.ViewModel, viewModel)
                && current.Request.RequestVersion
                    > request.RequestVersion;
            if (!newerRequestAlreadyActive
                && viewModel.IsAudioLibraryNavigationRequestCurrent(
                    request))
            {
                prior = _active;
                _active = active;
                accepted = true;
            }
        }
        if (!accepted)
        {
            active.Dispose();
            var superseded = new SearchNavigationResult(
                SearchNavigationOutcome.Superseded,
                "desktop.audio.library_navigation_superseded");
            viewModel.ReportAudioLibraryNavigation(
                request,
                superseded);
            return superseded;
        }
        prior?.Cancellation.Cancel();

        void OnPageNavigationStarted(long version)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_active, active))
                {
                    return;
                }
                if (active.NavigationVersion is null)
                {
                    active.NavigationVersion = version;
                }
                else if (active.NavigationVersion != version)
                {
                    active.Cancellation.Cancel();
                }
            }
        }

        void OnViewModelPropertyChanged(
            object? sender,
            PropertyChangedEventArgs args)
        {
            _ = sender;
            if (args.PropertyName is not (
                nameof(AudioPlayerViewModel.CurrentEntryId)
                or nameof(AudioPlayerViewModel.CurrentAssetId)
                or nameof(AudioPlayerViewModel.HasCurrentTrack)))
            {
                return;
            }
            if (viewModel.IsAudioLibraryNavigationRequestCurrent(
                    request))
            {
                return;
            }
            lock (_sync)
            {
                if (ReferenceEquals(_active, active))
                    active.Cancellation.Cancel();
            }
        }

        void OnSessionStateChanged()
        {
            if (viewModel.IsAudioLibraryNavigationRequestCurrent(
                    request))
            {
                return;
            }
            lock (_sync)
            {
                if (ReferenceEquals(_active, active))
                    active.Cancellation.Cancel();
            }
        }

        bool pageNavigationSubscribed = false;
        bool viewModelSubscribed = false;
        bool sessionSubscribed = false;
        SearchNavigationResult result;
        try
        {
            shell.PageNavigationStarted += OnPageNavigationStarted;
            pageNavigationSubscribed = true;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            viewModelSubscribed = true;
            request.Session.StateChanged += OnSessionStateChanged;
            sessionSubscribed = true;
            if (!viewModel.IsAudioLibraryNavigationRequestCurrent(
                    request))
            {
                result = new SearchNavigationResult(
                    SearchNavigationOutcome.Superseded,
                    "desktop.audio.library_navigation_superseded");
            }
            else
            {
                result = await navigation.OpenLibraryAssetAsync(
                    request.AssetId,
                    active.Cancellation.Token);
            }
        }
        catch (OperationCanceledException)
            when (active.Cancellation.IsCancellationRequested)
        {
            result = new SearchNavigationResult(
                SearchNavigationOutcome.Superseded,
                "desktop.audio.library_navigation_superseded");
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "AudioCurrentTrackLibraryNavigationFailed");
            result = new SearchNavigationResult(
                SearchNavigationOutcome.Failed,
                "desktop.audio.library_navigation_failed");
        }
        finally
        {
            if (pageNavigationSubscribed)
            {
                shell.PageNavigationStarted -=
                    OnPageNavigationStarted;
            }
            if (viewModelSubscribed)
            {
                viewModel.PropertyChanged -=
                    OnViewModelPropertyChanged;
            }
            if (sessionSubscribed)
            {
                request.Session.StateChanged -=
                    OnSessionStateChanged;
            }
            lock (_sync)
            {
                if (ReferenceEquals(_active, active))
                    _active = null;
            }
            active.Dispose();
        }

        viewModel.ReportAudioLibraryNavigation(
            request,
            result);
        return result;
    }

    public void CancelActive()
    {
        ActiveNavigation? active;
        lock (_sync)
        {
            active = _active;
        }
        active?.Cancellation.Cancel();
    }

    private sealed class ActiveNavigation(
        AudioPlayerViewModel viewModel,
        AudioLibraryNavigationRequest request)
        : IDisposable
    {
        public AudioPlayerViewModel ViewModel { get; } = viewModel;
        public AudioLibraryNavigationRequest Request { get; } =
            request;
        public CancellationTokenSource Cancellation { get; } = new();
        public long? NavigationVersion { get; set; }

        public void Dispose() => Cancellation.Dispose();
    }
}
