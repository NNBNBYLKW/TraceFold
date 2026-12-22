using System.Collections.Concurrent;

namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Narrow application facade and strong owner registry. Construction is inert;
/// no root, Host, database or process call occurs before StartAsync.
/// </summary>
public sealed class SoftwareLaunchService(
    ISoftwareLaunchServiceBackend backend) : ISoftwareLaunchService
{
    private readonly ISoftwareLaunchServiceBackend _backend = backend
        ?? throw new ArgumentNullException(nameof(backend));
    private readonly ConcurrentDictionary<Guid, SoftwareLaunchRunOwner>
        _owners = new();
    private readonly ConcurrentDictionary<Guid, ObservationEntry>
        _observations = new();
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private volatile bool _disposed;

    public async ValueTask<SoftwareLaunchServiceResult> StartAsync(
        SoftwareLaunchServiceRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed)
                throw new ObjectDisposedException(
                    nameof(SoftwareLaunchService));
            SoftwareLaunchServiceResult? existing =
                TryExistingResult(request);
            if (existing is not null)
                return existing;

            SoftwareLaunchProducerResult produced;
            try
            {
                produced = await _backend.StartAsync(
                    request.ToProducerRequest(), cancellationToken);
            }
            catch (SoftwareLaunchProducerException error)
            {
                SoftwareLaunchRunOwner? failedOwner = CreateOwner(
                    request.LaunchId, error.Record, error.Run,
                    error.RetainedResource);
                if (failedOwner is not null)
                {
                    AddOwner(failedOwner);
                    StartObservation(failedOwner);
                }
                if (failedOwner is
                    { BindingFailure: { } failedBinding })
                    return new(SoftwareLaunchProducerStatus.Unknown,
                        request.LaunchId,
                        error.Record ?? failedOwner.Current, failedOwner,
                        "software.launch.service.owner_binding_unknown",
                        new AggregateException(error, failedBinding));
                if (error.Status == SoftwareLaunchProducerStatus.Started
                    && failedOwner is null)
                    return new(SoftwareLaunchProducerStatus.Unknown,
                        request.LaunchId, error.Record, null,
                        "software.launch.service.owner_missing", error);
                return new(error.Status, request.LaunchId,
                    error.Record ?? failedOwner?.Current,
                    failedOwner, error.Code, error);
            }

            SoftwareLaunchRunOwner? owner = CreateOwner(request.LaunchId,
                produced.Record, produced.Run, produced.RetainedResource);
            if (owner is not null)
            {
                AddOwner(owner);
                StartObservation(owner);
            }
            if (owner is { BindingFailure: { } bindingFailure })
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, produced.Record ?? owner.Current, owner,
                    "software.launch.service.owner_binding_unknown",
                    bindingFailure);
            if (produced.Status == SoftwareLaunchProducerStatus.Started
                && owner is null)
            {
                var failure = new InvalidOperationException(
                    "software.launch.service.owner_missing");
                return new(SoftwareLaunchProducerStatus.Unknown,
                    request.LaunchId, produced.Record, null,
                    failure.Message, failure);
            }
            return new(produced.Status, request.LaunchId,
                produced.Record ?? owner?.Current,
                owner, produced.ErrorCode, produced.PrimaryFailure);
        }
        finally
        {
            _startGate.Release();
        }
    }

    public bool TryGetRunOwner(Guid launchId,
        out SoftwareLaunchRunOwner? owner)
    {
        if (_owners.TryGetValue(launchId, out SoftwareLaunchRunOwner? found))
        {
            if (!found.IsReleased)
            {
                owner = found;
                return true;
            }
            RemoveOwner(launchId, found);
        }
        owner = null;
        return false;
    }

    public bool TryGetObservationStatus(Guid launchId,
        out SoftwareLaunchServiceObservation? observation)
    {
        if (_observations.TryGetValue(launchId, out ObservationEntry? entry))
        {
            observation = entry.Snapshot();
            return true;
        }
        observation = null;
        return false;
    }

    public async ValueTask<SoftwareLaunchServiceObservation>
        RetryObservationAsync(Guid launchId,
            CancellationToken cancellationToken)
    {
        ObservationEntry entry;
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            if (!_owners.TryGetValue(launchId,
                    out SoftwareLaunchRunOwner? owner))
            {
                if (_observations.TryGetValue(launchId,
                        out ObservationEntry? completed))
                    return completed.Snapshot();
                throw new SoftwareLaunchProducerException(
                    "software.launch.service.observation_missing",
                    SoftwareLaunchProducerStatus.Unknown);
            }
            if (!owner.HasRun)
                throw new SoftwareLaunchProducerException(
                    "software.launch.service.observation_no_run",
                    SoftwareLaunchProducerStatus.Unknown, owner.Current, null);
            if (!_observations.TryGetValue(launchId,
                    out ObservationEntry? previous))
            {
                entry = new ObservationEntry(owner);
                owner.SetObservationFailureSink(entry.RecordFailure);
                _observations[launchId] = entry;
                entry.Start();
            }
            else
            {
                entry = previous;
                if (entry.Task.IsCompleted)
                    entry.Restart();
            }
        }
        finally
        {
            _startGate.Release();
        }
        await entry.Task.WaitAsync(cancellationToken);
        return entry.Snapshot();
    }

    public async ValueTask DisposeAsync()
    {
        SoftwareLaunchServiceCloseObservation observation =
            await CloseAsync(CancellationToken.None);
        if (observation.AllOwnersReleased)
            return;
        throw new SoftwareLaunchProducerException(
            "software.launch.service.close_unknown",
            SoftwareLaunchProducerStatus.Unknown,
            innerException: observation.Failures.Count == 0
                ? null
                : new AggregateException(observation.Failures),
            retainedResource:
                new SoftwareLaunchOwnerGroup(observation.ActiveOwners));
    }

    public async ValueTask<SoftwareLaunchServiceCloseObservation> CloseAsync(
        CancellationToken cancellationToken)
    {
        _disposed = true;
        await _startGate.WaitAsync(cancellationToken);
        var joinFailures = new List<Exception>();
        try
        {
            Task observationTasks = Task.WhenAll(
                _observations.Values.Select(entry => entry.Task));
            try
            {
                await observationTasks.WaitAsync(cancellationToken);
            }
            catch (Exception error)
            {
                joinFailures.Add(error);
            }
            SoftwareLaunchRunOwner[] owners =
                _owners.Values.ToArray();
            var group = new SoftwareLaunchOwnerGroup(owners);
            SoftwareLaunchServiceCloseObservation observation =
                await group.DrainAsync(cancellationToken);
            foreach (ObservationEntry entry in _observations.Values)
                entry.ReconcileCapturedOwner();
            var activeOwners = new List<SoftwareLaunchRunOwner>();
            foreach (SoftwareLaunchRunOwner owner in _owners.Values)
            {
                if (owner.IsReleased)
                    RemoveOwner(owner.LaunchId, owner);
                else
                    activeOwners.Add(owner);
            }
            SoftwareLaunchRunOwner[] active = activeOwners.ToArray();
            Exception[] knownFailures = joinFailures
                .Concat(_observations.Values.SelectMany(entry =>
                    entry.CurrentFailures()))
                .Concat(observation.Failures)
                .Distinct<Exception>(ReferenceEqualityComparer.Instance)
                .ToArray();
            return new(active.Length == 0, Array.AsReadOnly(active),
                Array.AsReadOnly(knownFailures));
        }
        finally
        {
            _startGate.Release();
        }
    }

    private SoftwareLaunchServiceResult? TryExistingResult(
        SoftwareLaunchServiceRequest request)
    {
        while (_owners.TryGetValue(request.LaunchId, out var owner))
        {
            if (owner.IsReleased)
            {
                RemoveOwner(request.LaunchId, owner);
                continue;
            }
            SoftwareLaunchLedgerRecord? current = owner.Current;
            if (current is null
                || current.Intent.PackageId != request.AssetId
                || current.Intent.MediaAssetId != request.AssetId
                || current.Intent.MetadataVersion
                    != request.ExpectedMetadataVersion
                || current.Intent.LifecycleVersion
                    != request.ExpectedLifecycleVersion
                || current.Intent.LaunchOrdinal != request.LaunchOrdinal)
            {
                return new(SoftwareLaunchProducerStatus.Blocked,
                    request.LaunchId, current, null,
                    "software.launch.service.launch_id_conflict");
            }
            if (owner.HasRun
                && !_observations.ContainsKey(request.LaunchId))
                StartObservation(owner);
            return new(SoftwareLaunchProducerStatus.Existing,
                request.LaunchId, current, owner);
        }
        return null;
    }

    private SoftwareLaunchRunOwner? CreateOwner(Guid launchId,
        SoftwareLaunchLedgerRecord? record,
        ISoftwareLaunchRun? run,
        IAsyncDisposable? retainedResource)
    {
        if (run is null && retainedResource is null)
            return null;
        return new SoftwareLaunchRunOwner(launchId, record, run,
            retainedResource, Detach);
    }

    private void StartObservation(SoftwareLaunchRunOwner owner)
    {
        if (!owner.HasRun)
            return;
        var entry = new ObservationEntry(owner);
        owner.SetObservationFailureSink(entry.RecordFailure);
        _observations[owner.LaunchId] = entry;
        entry.Start();
    }

    private void AddOwner(SoftwareLaunchRunOwner owner)
    {
        if (!_owners.TryAdd(owner.LaunchId, owner))
            throw new InvalidOperationException(
                "software.launch.service.owner_conflict");
    }

    private void Detach(SoftwareLaunchRunOwner owner)
    {
        if (_observations.TryGetValue(owner.LaunchId,
                out ObservationEntry? observation)
            && observation.IsOwnedBy(owner))
            observation.Reconcile(owner);
        RemoveOwner(owner.LaunchId, owner);
    }

    private bool RemoveOwner(Guid launchId, SoftwareLaunchRunOwner owner) =>
        ((ICollection<KeyValuePair<Guid, SoftwareLaunchRunOwner>>)_owners)
            .Remove(new(launchId, owner));

    private static void Validate(SoftwareLaunchServiceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.LaunchId == Guid.Empty
            || request.AssetId == Guid.Empty
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion <= 0
            || request.LaunchOrdinal < 0)
            throw new ArgumentException(
                "software.launch.service_request_invalid");
    }

    private sealed class ObservationEntry(
        SoftwareLaunchRunOwner owner)
    {
        private readonly object _sync = new();
        private readonly List<Exception> _failureHistory = [];
        private readonly List<Exception> _cleanupFailures = [];
        private readonly List<Exception> _currentFailures = [];
        private SoftwareLaunchServiceObservationState _state =
            SoftwareLaunchServiceObservationState.Observing;
        private SoftwareLaunchLedgerRecord? _record = owner.Current;
        private Exception? _currentFailure;
        private Exception? _primaryFailure;
        private Task _task = Task.CompletedTask;

        public Task Task
        {
            get { lock (_sync) return _task; }
        }

        public SoftwareLaunchServiceObservation Snapshot()
        {
            lock (_sync)
            {
                ReconcileReleasedOwnerLocked();
                return new(owner.LaunchId, _state, _record, _currentFailure,
                    Array.AsReadOnly(_failureHistory.ToArray()),
                    _primaryFailure,
                    Array.AsReadOnly(_cleanupFailures.ToArray()));
            }
        }

        public bool IsOwnedBy(SoftwareLaunchRunOwner candidate) =>
            ReferenceEquals(owner, candidate);

        public void Start() => Restart();

        public IReadOnlyList<Exception> CurrentFailures()
        {
            lock (_sync)
            {
                ReconcileReleasedOwnerLocked();
                return Array.AsReadOnly(_currentFailures.ToArray());
            }
        }

        public bool Restart()
        {
            lock (_sync)
            {
                if (!_task.IsCompleted)
                    return false;
                _state = SoftwareLaunchServiceObservationState.Observing;
                _record = owner.Current;
                _currentFailure = null;
                _currentFailures.Clear();
            }
            Task task = ObserveAsync();
            lock (_sync)
                _task = task;
            return true;
        }

        public void RecordFailure(Exception error)
        {
            lock (_sync)
            {
                if (!_failureHistory.Any(item =>
                        ReferenceEquals(item, error)))
                    _failureHistory.Add(error);
                if (!_currentFailures.Any(item =>
                        ReferenceEquals(item, error)))
                    _currentFailures.Add(error);
                _currentFailure ??= error;
                ClassifyFailure(error);
                if (!TryReconcileReleasedOwnerLocked())
                {
                    _state = SoftwareLaunchServiceObservationState.Faulted;
                    _record = owner.Current;
                }
            }
        }

        public void Reconcile(SoftwareLaunchRunOwner currentOwner)
        {
            lock (_sync)
            {
                if (ReferenceEquals(owner, currentOwner))
                    ReconcileReleasedOwnerLocked();
            }
        }

        public void ReconcileCapturedOwner() => Reconcile(owner);

        private async Task ObserveAsync()
        {
            try
            {
                SoftwareLaunchLedgerRecord record =
                    await owner.WaitForExitAsync(CancellationToken.None);
                lock (_sync)
                {
                    if (!TryReconcileReleasedOwnerLocked())
                    {
                        _state =
                            SoftwareLaunchServiceObservationState.Unknown;
                        _record = record;
                        _currentFailure = null;
                        _currentFailures.Clear();
                    }
                }
            }
            catch (Exception error)
            {
                RecordFailure(error);
            }
        }

        private bool TryReconcileReleasedOwnerLocked()
        {
            if (!owner.IsReleased)
                return false;
            _state = SoftwareLaunchServiceObservationState.Completed;
            _record = owner.Current;
            _currentFailure = null;
            _currentFailures.Clear();
            return true;
        }

        private void ReconcileReleasedOwnerLocked() =>
            _ = TryReconcileReleasedOwnerLocked();

        private void ClassifyFailure(Exception error)
        {
            if (IsKnownCleanupFailure(error))
            {
                if (!_cleanupFailures.Any(item =>
                        ReferenceEquals(item, error)))
                    _cleanupFailures.Add(error);
                return;
            }
            if (error is AggregateException aggregate)
            {
                foreach (Exception child in aggregate.InnerExceptions)
                    ClassifyFailure(child);
                return;
            }
            _primaryFailure ??= error;
        }

        private static bool IsKnownCleanupFailure(Exception error) =>
            error is SoftwareLaunchProducerException exception
            && exception.Code is
                "software.launch.owner_child_cleanup_unknown"
                or "software.launch.owner_parent_cleanup_unknown"
                or "software.launch.run_cleanup_unknown"
                or "software.launch.parent_cleanup_unknown"
                or "software.launch.resources.close_unknown"
                or "software.launch.host_cleanup_unknown"
                or "software.launch.native_owner_cleanup"
                or "software.launch.native_handle_cleanup_unknown";
    }
}
