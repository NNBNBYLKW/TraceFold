namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// In-process admission join plus durable-ledger verification. Actual protection
/// begins only when the trusted launch caller holds BeginAttempt's lease through
/// the startup critical section and every maintenance/close caller uses the
/// corresponding seal at its real operation boundary.
/// </summary>
public sealed class SoftwareLaunchAdmissionCoordinator(
    ISoftwareLaunchLedgerReader ledger) : ISoftwareLaunchAdmissionGate
{
    private readonly ISoftwareLaunchLedgerReader _ledger = ledger
        ?? throw new ArgumentNullException(nameof(ledger));
    private readonly object _sync = new();
    private readonly HashSet<Guid> _activeLaunchIds = [];
    private TaskCompletionSource _drained = CompletedSource();
    private int _activeCount;
    private bool _maintenanceSealed;
    private bool _shutdownSealed;
    private MaintenanceLease? _maintenanceLease;

    public ISoftwareLaunchAdmissionLease BeginAttempt(
        SoftwareLaunchLedgerIntent intent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SoftwareLaunchLedgerStateMachine.ValidateIntent(intent);
        Reserve(intent.LaunchId, cancellationToken);
        return new AttemptLease(this, intent, cancellationToken);
    }

    public ISoftwareLaunchStartupAdmissionLease BeginStartup(
        SoftwareLaunchAdmissionRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request is null || request.LaunchId == Guid.Empty
            || request.PackageId == Guid.Empty
            || request.MediaAssetId == Guid.Empty
            || request.PackageId != request.MediaAssetId
            || request.LaunchOrdinal < 0)
            throw Failure(SoftwareLaunchAdmissionErrorCode.InvalidRequest);
        Reserve(request.LaunchId, cancellationToken);
        return new StartupLease(this, request, cancellationToken);
    }

    private void Reserve(Guid launchId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_maintenanceSealed || _shutdownSealed)
                throw Failure(SoftwareLaunchAdmissionErrorCode.Rejected);
            if (!_activeLaunchIds.Add(launchId))
                throw Failure(SoftwareLaunchAdmissionErrorCode.DuplicateLaunch);
            if (_activeCount == 0)
                _drained = NewSource();
            _activeCount++;
        }
    }

    public async Task<ISoftwareLaunchMaintenanceLease>
        SealForMaintenanceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task drained;
        lock (_sync)
        {
            if (_maintenanceSealed || _shutdownSealed)
                throw Failure(SoftwareLaunchAdmissionErrorCode.AlreadySealed);
            _maintenanceSealed = true;
            drained = _drained.Task;
        }

        bool retained = false;
        try
        {
            await drained.WaitAsync(cancellationToken);
            SoftwareLaunchAdmissionSealObservation observation =
                await ObserveLedgerAsync(cancellationToken);
            if (!observation.IsReady)
            {
                throw new SoftwareLaunchAdmissionException(
                    observation.State == SoftwareLaunchAdmissionState.Blocked
                        ? SoftwareLaunchAdmissionErrorCode.LedgerBlocked
                        : SoftwareLaunchAdmissionErrorCode.LedgerUnknown,
                    observation);
            }
            var lease = new MaintenanceLease(this, observation);
            lock (_sync)
            {
                _maintenanceLease = lease;
                retained = true;
            }
            return lease;
        }
        finally
        {
            if (!retained)
            {
                lock (_sync)
                {
                    _maintenanceSealed = false;
                    _maintenanceLease = null;
                }
            }
        }
    }

    public async Task<SoftwareLaunchAdmissionSealObservation>
        SealForShutdownAsync(CancellationToken cancellationToken)
    {
        Task drained;
        lock (_sync)
        {
            if (_maintenanceSealed)
                throw Failure(SoftwareLaunchAdmissionErrorCode.AlreadySealed);
            _shutdownSealed = true;
            drained = _drained.Task;
        }
        cancellationToken.ThrowIfCancellationRequested();
        await drained.WaitAsync(cancellationToken);
        return await ObserveLedgerAsync(cancellationToken);
    }

    private async Task<SoftwareLaunchAdmissionSealObservation>
        ObserveLedgerAsync(CancellationToken cancellationToken)
    {
        try
        {
            SoftwareLaunchLedgerActivityObservation observation =
                await _ledger.ReadNonterminalAsync(
                    new SoftwareLaunchLedgerActivityQuery(), cancellationToken);
            SoftwareLaunchLedgerBlockerProjection projection =
                SoftwareLaunchLedgerBlockerProjector.Project(observation);
            return projection.State switch
            {
                SoftwareLaunchLedgerActivityState.Clear =>
                    new(SoftwareLaunchAdmissionState.Ready, projection),
                SoftwareLaunchLedgerActivityState.Blocked =>
                    new(SoftwareLaunchAdmissionState.Blocked, projection,
                        SoftwareLaunchAdmissionErrorCode
                            .LedgerBlocked.ToString()),
                _ => new(SoftwareLaunchAdmissionState.Unknown, projection,
                    SoftwareLaunchAdmissionErrorCode.LedgerUnknown.ToString())
            };
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new(SoftwareLaunchAdmissionState.Unknown,
                new SoftwareLaunchLedgerBlockerProjection(
                    SoftwareLaunchLedgerActivityState.Unknown, []),
                SoftwareLaunchAdmissionErrorCode.LedgerUnknown.ToString());
        }
    }

    private void ReleaseAttempt(Guid launchId)
    {
        TaskCompletionSource? completed = null;
        lock (_sync)
        {
            if (_activeCount <= 0
                || !_activeLaunchIds.Remove(launchId))
                throw new InvalidOperationException(
                    "software.launch.admission_count_invalid");
            _activeCount--;
            if (_activeCount == 0)
                completed = _drained;
        }
        completed?.TrySetResult();
    }

    private void ReleaseMaintenance(MaintenanceLease lease)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_maintenanceLease, lease))
                return;
            _maintenanceLease = null;
            if (!_shutdownSealed)
                _maintenanceSealed = false;
        }
    }

    private static SoftwareLaunchAdmissionException Failure(
        SoftwareLaunchAdmissionErrorCode code) => new(code);

    private static TaskCompletionSource NewSource() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource CompletedSource()
    {
        TaskCompletionSource source = NewSource();
        source.SetResult();
        return source;
    }

    private sealed class AttemptLease(
        SoftwareLaunchAdmissionCoordinator owner,
        SoftwareLaunchLedgerIntent intent,
        CancellationToken cancellationToken)
        : ISoftwareLaunchAdmissionLease
    {
        private int _disposed;

        public SoftwareLaunchLedgerIntent Intent { get; } = intent;
        public CancellationToken CancellationToken { get; } = cancellationToken;

        public void EnsureActive()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(
                    nameof(ISoftwareLaunchAdmissionLease));
            CancellationToken.ThrowIfCancellationRequested();
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.ReleaseAttempt(Intent.LaunchId);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StartupLease(
        SoftwareLaunchAdmissionCoordinator owner,
        SoftwareLaunchAdmissionRequest request,
        CancellationToken cancellationToken)
        : ISoftwareLaunchStartupAdmissionLease
    {
        private int _disposed;

        public SoftwareLaunchAdmissionRequest Request { get; } = request;
        public CancellationToken CancellationToken { get; } = cancellationToken;

        public void EnsureActive()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(
                    nameof(ISoftwareLaunchStartupAdmissionLease));
            CancellationToken.ThrowIfCancellationRequested();
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.ReleaseAttempt(Request.LaunchId);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MaintenanceLease(
        SoftwareLaunchAdmissionCoordinator owner,
        SoftwareLaunchAdmissionSealObservation observation)
        : ISoftwareLaunchMaintenanceLease
    {
        private int _disposed;

        public SoftwareLaunchAdmissionSealObservation Observation { get; } =
            observation;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.ReleaseMaintenance(this);
            return ValueTask.CompletedTask;
        }
    }
}
