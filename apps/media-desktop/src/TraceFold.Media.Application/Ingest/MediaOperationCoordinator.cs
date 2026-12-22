namespace TraceFold.Media.Application.Ingest;

public sealed class MediaOperationCoordinator
    : IMediaOperationCoordinator, IMediaOperationDrainObserver
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _shutdown = new();
    private bool _accepting = true;
    private bool _cancelRequested;
    private long _revision;
    private int _activeCount;
    private Exception? _cancellationCallbackFailure;
    private TaskCompletionSource _drained = CompletedSource();

    public IMediaOperationLease Begin(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!_accepting)
            {
                throw new MediaOperationRejectedException();
            }

            if (_activeCount == 0)
            {
                _drained = NewSource();
            }

            _activeCount++;
            _revision++;
            CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _shutdown.Token);
            return new Lease(this, linked);
        }
    }

    public async Task StopAcceptingAndDrainAsync(
        CancellationToken cancellationToken)
    {
        MediaOperationDrainObservation observation = StopAccepting();
        OperationCanceledException? waitCancellation = null;
        if (!observation.Drained)
        {
            using CancellationTokenRegistration registration =
                cancellationToken.Register(
                    () => waitCancellation =
                        new OperationCanceledException(cancellationToken));
            await DrainedTask();
            observation = Observe() with
            {
                WaitCancellationFailure = waitCancellation
            };
        }

        if (!observation.CleanlyDrained)
        {
            throw new MediaOperationDrainException(observation);
        }
    }

    public MediaOperationDrainObservation StopAccepting()
    {
        bool cancel;
        lock (_sync)
        {
            if (_accepting)
            {
                _accepting = false;
                _revision++;
            }

            cancel = !_cancelRequested;
            _cancelRequested = true;
        }

        if (cancel)
        {
            try
            {
                _shutdown.Cancel();
            }
            catch (Exception exception)
            {
                lock (_sync)
                {
                    _cancellationCallbackFailure ??= exception;
                    _revision++;
                }
            }
        }

        return Observe();
    }

    public async Task<MediaOperationDrainObservation> DrainObservedAsync(
        CancellationToken cancellationToken)
    {
        Task drained = DrainedTask();

        try
        {
            await drained.WaitAsync(cancellationToken);
            return Observe();
        }
        catch (OperationCanceledException exception)
        {
            return Observe() with
            {
                WaitCancellationFailure = exception
            };
        }
    }

    private Task DrainedTask()
    {
        lock (_sync)
        {
            return _drained.Task;
        }
    }

    public MediaOperationDrainObservation Observe()
    {
        lock (_sync)
        {
            return new MediaOperationDrainObservation(
                _revision,
                _accepting,
                _activeCount,
                _cancelRequested,
                Drained: !_accepting
                    && _cancelRequested
                    && _activeCount == 0,
                _cancellationCallbackFailure,
                WaitCancellationFailure: null);
        }
    }

    private void Release()
    {
        TaskCompletionSource? completed = null;
        lock (_sync)
        {
            if (_activeCount <= 0)
            {
                throw new InvalidOperationException(
                    "The media operation count is already zero.");
            }

            _activeCount--;
            _revision++;
            if (_activeCount == 0)
            {
                completed = _drained;
            }
        }

        completed?.TrySetResult();
    }

    private static TaskCompletionSource NewSource() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource CompletedSource()
    {
        TaskCompletionSource source = NewSource();
        source.SetResult();
        return source;
    }

    private sealed class Lease(
        MediaOperationCoordinator owner,
        CancellationTokenSource linked) : IMediaOperationLease
    {
        private int _disposed;

        public CancellationToken CancellationToken => linked.Token;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try
                {
                    linked.Dispose();
                }
                finally
                {
                    owner.Release();
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
