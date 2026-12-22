using TraceFold.Media.Application.Audio;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Audio;

/// <summary>
/// Bridges one manually configured SMTC instance to one Host and main window.
/// Requests retain the session-issued ticket captured before UI dispatch.
/// </summary>
public sealed class AudioTransportController
{
    private const int MaximumQueuedRequests = 8;

    private readonly IAudioTransportSource _viewModel;
    private readonly ISystemMediaTransportAdapter _adapter;
    private readonly Func<nint> _getWindowHandle;
    private readonly IUiDispatcher _dispatcher;
    private readonly IUiStringProvider _strings;
    private readonly object _sync = new();
    private readonly Queue<QueuedRequest> _requests = [];
    private readonly HashSet<AudioTransportAdmission> _admissions = [];
    private Task<bool>? _startTask;
    private Task? _workerTask;
    private Task? _publicationTask;
    private Task? _adapterCleanupTask;
    private Task<Exception?>? _closeTask;
    private bool _workerRunning;
    private bool _publicationRunning;
    private int _publicationPending;
    private bool _startRequested;
    private bool _startFailed;
    private bool _started;
    private bool _sealed;
    private bool _disposed;
    private bool _viewModelSubscribed;
    private AudioTransportTicket? _lastPublishedTicket;
    private Exception? _sealFailure;

    public AudioTransportController(
        IAudioTransportSource viewModel,
        ISystemMediaTransportAdapter adapter,
        Func<nint> getWindowHandle,
        IUiDispatcher dispatcher,
        IUiStringProvider strings)
    {
        _viewModel = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));
        _adapter = adapter
            ?? throw new ArgumentNullException(nameof(adapter));
        _getWindowHandle = getWindowHandle
            ?? throw new ArgumentNullException(nameof(getWindowHandle));
        _dispatcher = dispatcher
            ?? throw new ArgumentNullException(nameof(dispatcher));
        _strings = strings
            ?? throw new ArgumentNullException(nameof(strings));
    }

    public bool IsStarted
    {
        get
        {
            lock (_sync)
            {
                return _started && !_sealed;
            }
        }
    }

    public Task<bool> StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TaskCompletionSource<bool>? completion = null;
        lock (_sync)
        {
            if (_disposed || _sealed)
            {
                return Task.FromResult(false);
            }
            _startRequested = true;
            if (!_viewModelSubscribed)
            {
                _viewModel.TransportPresentationChanged +=
                    OnTransportPresentationChanged;
                _viewModelSubscribed = true;
            }
            if (_started)
            {
                return Task.FromResult(true);
            }
            if (_startFailed)
            {
                return Task.FromResult(false);
            }
            if (_startTask is not null)
            {
                return _startTask;
            }

            completion = new(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _startTask = completion.Task;
        }
        _ = RunStartAsync(completion!, cancellationToken);
        return completion!.Task;
    }

    private async Task<bool> RunStartAsync(
        TaskCompletionSource<bool> completion,
        CancellationToken cancellationToken)
    {
        bool readyAttempt = false;
        bool succeeded = false;
        try
        {
            lock (_sync)
            {
                if (_disposed || _sealed)
                {
                    return false;
                }
            }
            AudioTransportPresentation initial =
                _viewModel.GetTransportPresentation();
            if (!initial.IsReady)
            {
                _viewModel.SetTransportStatus(
                    _strings.Get(UiTextKey.AudioSystemControlsUnavailable));
                return false;
            }
            readyAttempt = true;

            await _dispatcher.InvokeAsync(async () =>
            {
                await _adapter.InitializeAsync(
                    _getWindowHandle(),
                    cancellationToken);
            });
            _adapter.ControlRequested += OnControlRequested;
            lock (_sync)
            {
                if (_disposed || _sealed)
                {
                    _adapter.ControlRequested -= OnControlRequested;
                    return false;
                }
                _started = true;
            }

            _viewModel.SetTransportStatus(null);
            Task? initialPublication = RequestPublication();
            if (initialPublication is not null)
            {
                await initialPublication;
            }
            succeeded = true;
            return succeeded;
        }
        catch
        {
            _adapter.ControlRequested -= OnControlRequested;
            lock (_sync)
            {
                if (_viewModelSubscribed)
                {
                    _viewModel.TransportPresentationChanged -=
                        OnTransportPresentationChanged;
                    _viewModelSubscribed = false;
                }
            }
            await SetTransportUnavailableAsync();
            return succeeded;
        }
        finally
        {
            bool retryIfReady;
            completion.TrySetResult(succeeded);
            lock (_sync)
            {
                if (!_started && readyAttempt)
                {
                    _startFailed = true;
                }
                if (ReferenceEquals(_startTask, completion.Task))
                {
                    _startTask = null;
                }
                retryIfReady = !_started
                    && !_startFailed
                    && _startRequested
                    && !_sealed
                    && !_disposed;
            }
            if (retryIfReady
                && _viewModel.GetTransportPresentation().IsReady)
            {
                _ = StartAsync(CancellationToken.None);
            }
        }
    }

    public void SealForShutdown()
    {
        bool first;
        lock (_sync)
        {
            first = !_sealed;
            _sealed = true;
            _requests.Clear();
            foreach (AudioTransportAdmission admission in _admissions)
            {
                admission.TryRevoke();
            }
            _admissions.Clear();
            _lastPublishedTicket = null;
        }
        if (!first)
        {
            return;
        }

        try
        {
            _viewModel.SealTransportPresentation();
        }
        catch (Exception failure)
        {
            _sealFailure ??= failure;
        }
        Interlocked.Exchange(ref _publicationPending, 0);
    }

    public Task<Exception?> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        SealForShutdown();
        TaskCompletionSource<Exception?> completion;
        lock (_sync)
        {
            if (_disposed)
            {
                return Task.FromResult<Exception?>(null);
            }
            if (_closeTask is not null)
            {
                return _closeTask;
            }
            completion = new(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _closeTask = completion.Task;
        }
        _ = RunCloseAsync(completion, cancellationToken);
        return completion.Task;
    }

    private async Task RunCloseAsync(
        TaskCompletionSource<Exception?> completion,
        CancellationToken cancellationToken)
    {
        Exception? failure;
        try
        {
            failure = await CloseCoreAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        lock (_sync)
        {
            if (failure is null)
            {
                _disposed = true;
                _started = false;
            }
            if (ReferenceEquals(_closeTask, completion.Task))
            {
                _closeTask = null;
            }
        }
        completion.TrySetResult(failure);
    }

    private async Task<Exception?> CloseCoreAsync(
        CancellationToken cancellationToken)
    {
        Exception? firstFailure = _sealFailure;
        Task<bool>? start;
        Task? worker;
        Task? publication;
        lock (_sync)
        {
            start = _startTask;
            worker = _workerTask;
            publication = _publicationTask;
        }

        if (start is not null)
        {
            try
            {
                await start.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException failure)
            {
                return failure;
            }
            catch (Exception failure)
            {
                firstFailure ??= failure;
            }
        }
        if (worker is not null)
        {
            try
            {
                await worker.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException failure)
            {
                return failure;
            }
            catch (Exception failure)
            {
                firstFailure ??= failure;
            }
        }
        if (publication is not null)
        {
            try
            {
                await publication.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException failure)
            {
                return failure;
            }
            catch (Exception failure)
            {
                firstFailure ??= failure;
            }
        }
        try
        {
            await _viewModel.DrainTransportPresentationAsync(
                cancellationToken);
        }
        catch (OperationCanceledException failure)
        {
            return failure;
        }
        catch (Exception failure)
        {
            firstFailure ??= failure;
        }

        Task cleanupTask;
        lock (_sync)
        {
            _adapterCleanupTask ??= RunAdapterCleanupAsync();
            cleanupTask = _adapterCleanupTask;
        }
        try
        {
            await cleanupTask.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException failure)
        {
            return failure;
        }
        catch (Exception failure)
        {
            firstFailure ??= failure;
            lock (_sync)
            {
                _adapterCleanupTask = null;
            }
        }
        return firstFailure;
    }

    private async Task RunAdapterCleanupAsync()
    {
        Exception? firstFailure = null;
        await _dispatcher.InvokeAsync(async () =>
        {
            try
            {
                _viewModel.TransportPresentationChanged -=
                    OnTransportPresentationChanged;
                lock (_sync)
                {
                    _viewModelSubscribed = false;
                }
                _adapter.ControlRequested -= OnControlRequested;
            }
            catch (Exception failure)
            {
                firstFailure ??= failure;
            }
            try
            {
                _adapter.Clear();
            }
            catch (Exception failure)
            {
                firstFailure ??= failure;
            }
            try
            {
                await _adapter.DisposeAsync();
            }
            catch (Exception failure)
            {
                firstFailure ??= failure;
            }
        });

        if (firstFailure is not null)
        {
            throw new InvalidOperationException(
                "audio.transport.cleanup_failed",
                firstFailure);
        }
    }

    private void OnControlRequested(AudioTransportRequest request)
    {
        lock (_sync)
        {
            if (!_started || _sealed || _disposed)
            {
                return;
            }
        }
        AudioTransportTicket? ticket = _viewModel.CaptureTransportTicket();
        if (ticket is null)
        {
            return;
        }

        lock (_sync)
        {
            if (!_started || _sealed || _disposed
                || _lastPublishedTicket is null
                || !_lastPublishedTicket.MatchesTarget(ticket)
                || _requests.Count >= MaximumQueuedRequests)
            {
                return;
            }
            var admission = new AudioTransportAdmission(ticket);
            _admissions.Add(admission);
            _requests.Enqueue(new(ticket, admission, request));
            if (!_workerRunning)
            {
                _workerRunning = true;
                _workerTask = ProcessRequestsAsync();
            }
        }
    }

    private async Task ProcessRequestsAsync()
    {
        while (true)
        {
            QueuedRequest? queued;
            lock (_sync)
            {
                if (_sealed || _requests.Count == 0)
                {
                    _workerRunning = false;
                    return;
                }
                queued = _requests.Dequeue();
            }

            try
            {
                await _dispatcher.InvokeAsync(async () =>
                {
                    lock (_sync)
                    {
                        if (_sealed)
                        {
                            return;
                        }
                    }
                    await _viewModel.ExecuteTransportCommandAsync(
                        queued.Ticket,
                        queued.Admission,
                        queued.Request,
                        CancellationToken.None);
                });
                _ = RequestPublication();
            }
            catch
            {
                await SetTransportUnavailableAsync();
            }
            finally
            {
                lock (_sync)
                {
                    _admissions.Remove(queued.Admission);
                }
            }
        }
    }

    private void OnTransportPresentationChanged()
    {
        bool shouldStart;
        lock (_sync)
        {
            if (_sealed || _disposed)
            {
                return;
            }
            if (_started)
            {
                shouldStart = false;
            }
            else
            {
                shouldStart = _startRequested
                    && !_startFailed
                    && _startTask is null;
            }
        }

        if (shouldStart)
        {
            if (_viewModel.GetTransportPresentation().IsReady)
            {
                _ = StartAsync(CancellationToken.None);
            }
            return;
        }
        if (IsStarted)
        {
            RequestPublication();
        }
    }

    private Task? RequestPublication()
    {
        TaskCompletionSource completion;
        lock (_sync)
        {
            if (_sealed || _disposed)
            {
                return null;
            }
            Interlocked.Exchange(ref _publicationPending, 1);
            if (_publicationRunning)
            {
                return _publicationTask;
            }
            _publicationRunning = true;
            completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _publicationTask = completion.Task;
        }
        _ = PublishLatestAsync(completion);
        return completion.Task;
    }

    private async Task PublishLatestAsync(TaskCompletionSource completion)
    {
        try
        {
            while (true)
            {
                lock (_sync)
                {
                    if (_sealed || _disposed
                        || Volatile.Read(ref _publicationPending) == 0)
                    {
                        _publicationRunning = false;
                        return;
                    }
                    Volatile.Write(ref _publicationPending, 0);
                }

                AudioTransportPublication publication =
                    _viewModel.CaptureTransportPublication();
                try
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        lock (_sync)
                        {
                            if (_sealed || _disposed)
                            {
                                return Task.CompletedTask;
                            }
                        }
                        _adapter.Publish(publication.Presentation);
                        return Task.CompletedTask;
                    });
                    lock (_sync)
                    {
                        if (!_sealed && !_disposed)
                        {
                            _lastPublishedTicket = publication.Ticket;
                        }
                    }
                }
                catch
                {
                    lock (_sync)
                    {
                        _lastPublishedTicket = null;
                    }
                    await SetTransportUnavailableAsync();
                }
            }
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_publicationTask, completion.Task))
                {
                    _publicationRunning = false;
                }
            }
            completion.TrySetResult();
        }
    }

    private async Task SetTransportUnavailableAsync()
    {
        lock (_sync)
        {
            _lastPublishedTicket = null;
        }
        try
        {
            await _dispatcher.InvokeAsync(() =>
            {
                try
                {
                    _adapter.Clear();
                }
                catch
                {
                    // Shutdown retries the exact SMTC owner and records failure there.
                }
                _viewModel.SetTransportStatus(
                    _strings.Get(UiTextKey.AudioSystemControlsUnavailable));
                return Task.CompletedTask;
            });
        }
        catch
        {
            // Playback remains available even if status presentation is unavailable.
        }
    }

    private sealed record QueuedRequest(
        AudioTransportTicket Ticket,
        AudioTransportAdmission Admission,
        AudioTransportRequest Request);
}
