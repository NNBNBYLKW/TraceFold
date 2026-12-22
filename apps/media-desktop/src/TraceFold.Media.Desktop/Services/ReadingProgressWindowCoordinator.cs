using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Reading;

namespace TraceFold.Media.Desktop.Services;

public interface IComicReadingWindowRoute
{
    event Action? ReadingProgressCommitted;

    Task<ComicEditorOpenResult> OpenFromProgressAsync(
        ComicEditorTarget target,
        string displayName,
        long minimumProgressVersion,
        Guid expectedPageId,
        CancellationToken cancellationToken);
}

public interface IReadingProgressWindow
{
    bool IsActive { get; }

    bool IsClosed { get; }

    bool IsCloseRequested { get; }

    void InitializePresentation();

    void Activate();

    Task<bool> WaitForActivatedAsync(
        CancellationToken cancellationToken);

    Task<bool> StopOwnerAsync(CancellationToken cancellationToken);

    Task CloseAfterOwnerApprovedAsync();
}

public interface IReadingProgressWindowFactory
{
    IReadingProgressWindow Create(
        ReadingProgressListViewModel viewModel,
        Func<Task<bool>> requestClose);
}

public enum ReadingProgressWindowOpenResult
{
    OpenedOrActivated,
    Cancelled,
    Unavailable,
    Failed,
    CleanupFailed
}

public sealed class ReadingProgressWindowFactory(
    IUiStringProvider strings,
    UiPreferencesRuntime preferences) : IReadingProgressWindowFactory
{
    public IReadingProgressWindow Create(
        ReadingProgressListViewModel viewModel,
        Func<Task<bool>> requestClose) =>
        new ReadingProgressWindow(
            viewModel,
            strings,
            preferences,
            requestClose);
}

public sealed class ReadingProgressWindowCoordinator : IAsyncDisposable
{
    private readonly IUiDispatcher _dispatcher;
    private readonly IComicReadingProgressQuery _query;
    private readonly IEBookReadingProgressQuery _ebookQuery;
    private readonly IComicReadingServiceFactory _readingFactory;
    private readonly IComicReadingWindowRoute _readerWindows;
    private readonly IEBookReadingProgressOpenRoute _ebookWindows;
    private readonly IReadingProgressLibraryNavigationRoute _libraryNavigation;
    private readonly EBookPdfReaderViewModel? _ebookReader;
    private readonly IReadingProgressWindowFactory _windows;
    private readonly IUiStringProvider _strings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private ActiveProgressWindow? _active;
    private int _accepting = 1;

    public ReadingProgressWindowCoordinator(
        IUiDispatcher dispatcher,
        IComicReadingProgressQuery query,
        IEBookReadingProgressQuery ebookQuery,
        IComicReadingServiceFactory readingFactory,
        IComicReadingWindowRoute readerWindows,
        IEBookReadingProgressOpenRoute ebookWindows,
        IReadingProgressLibraryNavigationRoute libraryNavigation,
        IReadingProgressWindowFactory windows,
        IUiStringProvider strings,
        EBookPdfReaderViewModel? ebookReader = null)
    {
        _dispatcher = dispatcher
            ?? throw new ArgumentNullException(nameof(dispatcher));
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _ebookQuery = ebookQuery
            ?? throw new ArgumentNullException(nameof(ebookQuery));
        _readingFactory = readingFactory
            ?? throw new ArgumentNullException(nameof(readingFactory));
        _readerWindows = readerWindows
            ?? throw new ArgumentNullException(nameof(readerWindows));
        _ebookWindows = ebookWindows
            ?? throw new ArgumentNullException(nameof(ebookWindows));
        _libraryNavigation = libraryNavigation
            ?? throw new ArgumentNullException(nameof(libraryNavigation));
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _ebookReader = ebookReader;
        _readerWindows.ReadingProgressCommitted +=
            OnReadingProgressCommitted;
        if (_ebookReader is not null)
        {
            _ebookReader.ReadingPositionConfirmed +=
                OnEBookPositionConfirmed;
        }
    }

    public async Task<ReadingProgressWindowOpenResult> OpenAsync(
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _accepting) == 0)
        {
            return ReadingProgressWindowOpenResult.Unavailable;
        }

        ReadingProgressWindowOpenResult result =
            ReadingProgressWindowOpenResult.Failed;
        try
        {
            await _dispatcher.InvokeAsync(async () =>
            {
                result = await OpenCoreAsync(cancellationToken);
            });
        }
        catch (OperationCanceledException)
        {
            return cancellationToken.IsCancellationRequested
                ? ReadingProgressWindowOpenResult.Cancelled
                : ReadingProgressWindowOpenResult.Unavailable;
        }
        catch
        {
            return Volatile.Read(ref _accepting) == 0
                || _shutdown.IsCancellationRequested
                    ? ReadingProgressWindowOpenResult.Unavailable
                    : ReadingProgressWindowOpenResult.Failed;
        }

        return result;
    }

    public async Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _accepting, 0);
        try
        {
            _shutdown.Cancel();
        }
        catch
        {
            // Pending work observes both tokens; shutdown still drains below.
        }

        bool closed = false;
        try
        {
            await _dispatcher.InvokeAsync(async () =>
            {
                _active?.ViewModel.StopAccepting();
                closed = await CloseAllOnUiThreadAsync(cancellationToken);
            });
        }
        catch
        {
            return false;
        }

        return closed;
    }

    public async ValueTask DisposeAsync()
    {
        _readerWindows.ReadingProgressCommitted -=
            OnReadingProgressCommitted;
        if (_ebookReader is not null)
        {
            _ebookReader.ReadingPositionConfirmed -=
                OnEBookPositionConfirmed;
        }
        bool closed = await CloseForShutdownAsync(
            CancellationToken.None);
        if (closed)
        {
            _shutdown.Dispose();
        }
    }

    private async Task<ReadingProgressWindowOpenResult> OpenCoreAsync(
        CancellationToken callerToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            callerToken,
            _shutdown.Token);
        await _gate.WaitAsync(linked.Token);
        try
        {
            if (Volatile.Read(ref _accepting) == 0
                || linked.IsCancellationRequested)
            {
                return ReadingProgressWindowOpenResult.Unavailable;
            }

            if (_active is not null
                && (_active.Window.IsClosed
                    || _active.Window.IsCloseRequested))
            {
                if (!await CloseActiveOnUiThreadAsync(
                        _active,
                        CancellationToken.None))
                {
                    return ReadingProgressWindowOpenResult.CleanupFailed;
                }
            }

            if (Volatile.Read(ref _accepting) == 0
                || linked.IsCancellationRequested)
            {
                return ReadingProgressWindowOpenResult.Unavailable;
            }

            if (_active is not null)
            {
                _active.Window.Activate();
                return ReadingProgressWindowOpenResult.OpenedOrActivated;
            }

            ReadingProgressListViewModel viewModel = new(
                _query,
                _ebookQuery,
                _readingFactory,
                _readerWindows,
                _ebookWindows,
                _libraryNavigation,
                _strings);
            ActiveProgressWindow? active = null;
            try
            {
                active = new ActiveProgressWindow(viewModel);
                active.Window = _windows.Create(
                    viewModel,
                    () => RequestCloseAsync(active));
                _active = active;
                active.Window.InitializePresentation();
                active.Window.Activate();
                bool activated = await active.Window.WaitForActivatedAsync(
                    linked.Token);
                if (!activated
                    || active.Window.IsCloseRequested
                    || linked.IsCancellationRequested)
                {
                    bool closed = await CloseActiveOnUiThreadAsync(
                        active,
                        CancellationToken.None);
                    return !closed
                        ? ReadingProgressWindowOpenResult.CleanupFailed
                        : active.Window.IsCloseRequested
                            || linked.IsCancellationRequested
                                ? ReadingProgressWindowOpenResult.Cancelled
                                : ReadingProgressWindowOpenResult.Failed;
                }

                return ReadingProgressWindowOpenResult.OpenedOrActivated;
            }
            catch
            {
                bool cleanupSucceeded = true;
                if (active is not null)
                {
                    try
                    {
                        if (active.Window is null)
                        {
                            await viewModel.DisposeAsync();
                        }
                        else
                        {
                            cleanupSucceeded =
                                await CloseActiveOnUiThreadAsync(
                                    active,
                                    CancellationToken.None);
                        }
                    }
                    catch
                    {
                        cleanupSucceeded = false;
                    }
                }
                else
                {
                    try
                    {
                        await viewModel.DisposeAsync();
                    }
                    catch
                    {
                        cleanupSucceeded = false;
                    }
                }

                if (!cleanupSucceeded)
                {
                    return ReadingProgressWindowOpenResult.CleanupFailed;
                }

                return callerToken.IsCancellationRequested
                    || Volatile.Read(ref _accepting) == 0
                        ? ReadingProgressWindowOpenResult.Unavailable
                        : ReadingProgressWindowOpenResult.Failed;
            }
        }
        catch (OperationCanceledException)
        {
            return ReadingProgressWindowOpenResult.Cancelled;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> RequestCloseAsync(
        ActiveProgressWindow active)
    {
        bool closed = false;
        try
        {
            await _dispatcher.InvokeAsync(async () =>
            {
                await _gate.WaitAsync();
                try
                {
                    closed = await CloseActiveOnUiThreadAsync(
                        active,
                        CancellationToken.None);
                }
                finally
                {
                    _gate.Release();
                }
            });
        }
        catch
        {
            return false;
        }

        return closed;
    }

    private void OnReadingProgressCommitted() =>
        QueueReadingProgressRefresh(ReadingProgressKind.Comics);

    private void OnEBookPositionConfirmed() =>
        QueueReadingProgressRefresh(ReadingProgressKind.EBooks);

    private void QueueReadingProgressRefresh(ReadingProgressKind kind)
    {
        if (Volatile.Read(ref _accepting) == 0
            || _shutdown.IsCancellationRequested)
        {
            return;
        }

        ActiveProgressWindow? active =
            Volatile.Read(ref _active);
        if (active is null)
        {
            return;
        }

        try
        {
            _dispatcher.Enqueue(
                () => ProcessReadingProgressCommitted(active, kind));
        }
        catch
        {
            // The next activation still performs its normal initial load.
        }
    }

    private void ProcessReadingProgressCommitted(
        ActiveProgressWindow active,
        ReadingProgressKind kind)
    {
        if (Volatile.Read(ref _accepting) == 0
            || _shutdown.IsCancellationRequested
            || !ReferenceEquals(
                Volatile.Read(ref _active),
                active))
        {
            return;
        }

        if (active.Window.IsClosed
            || active.Window.IsCloseRequested
            || active.ViewModel.SelectedKind.Kind != kind)
        {
            return;
        }

        active.ViewModel.MarkReadingProgressChanged();
        if (active.Window.IsActive)
        {
            _ = active.ViewModel.RefreshAfterReadingProgressChangedAsync(
                () => ReferenceEquals(
                        Volatile.Read(ref _active),
                        active)
                    && active.Window.IsActive
                    && active.ViewModel.SelectedKind.Kind == kind);
        }
    }

    private async Task<bool> CloseAllOnUiThreadAsync(
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return _active is null
                || await CloseActiveOnUiThreadAsync(
                    _active,
                    cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> CloseActiveOnUiThreadAsync(
        ActiveProgressWindow active,
        CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(_active, active))
        {
            return true;
        }

        if (active.Window is null)
        {
            try
            {
                await active.ViewModel.DisposeAsync();
            }
            catch
            {
                return false;
            }

            _active = null;
            return true;
        }

        if (!await active.Window.StopOwnerAsync(cancellationToken))
        {
            return false;
        }

        try
        {
            await active.Window.CloseAfterOwnerApprovedAsync();
        }
        catch
        {
            return false;
        }

        try
        {
            await active.ViewModel.DisposeAsync();
        }
        catch
        {
            return false;
        }

        _active = null;
        return true;
    }

    private sealed class ActiveProgressWindow(
        ReadingProgressListViewModel viewModel)
    {
        public ReadingProgressListViewModel ViewModel { get; } = viewModel;
        public IReadingProgressWindow Window { get; set; } = null!;
    }
}

/// <summary>
/// Closes the progress-list window before the existing comic reader/editor and
/// inspector composite. A progress-list failure does not skip older cleanup.
/// </summary>
public sealed class ReadingProgressAndComicReaderShutdown(
    ReadingProgressWindowCoordinator progressWindows,
    ComicReaderViewModel inspectorReader,
    ComicEditorWindowCoordinator editorWindows) : IComicReaderShutdown
{
    private readonly CompositeComicReaderShutdown _comicReader = new(
        inspectorReader,
        editorWindows);

    public async Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        bool progressClosed = false;
        bool comicClosed = false;
        Exception? firstFailure = null;

        try
        {
            progressClosed = await progressWindows.CloseForShutdownAsync(
                cancellationToken);
        }
        catch (Exception exception)
        {
            firstFailure = exception;
        }

        try
        {
            comicClosed = await _comicReader.CloseForShutdownAsync(
                cancellationToken);
        }
        catch (Exception exception)
        {
            firstFailure ??= exception;
        }

        if (firstFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(firstFailure)
                .Throw();
        }

        return progressClosed && comicClosed;
    }
}
