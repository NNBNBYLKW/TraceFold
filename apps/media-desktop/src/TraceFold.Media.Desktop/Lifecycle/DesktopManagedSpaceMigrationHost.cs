using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

public interface IDesktopManagedSpaceMigrationHostOperations
{
    Task SealSourceAdmissionAsync(CancellationToken cancellationToken);

    Task<ManagedSpaceMigrationQuiescence> DrainSourceAsync(
        CancellationToken cancellationToken);

    Task AcknowledgeSourceHandoffAsync(
        IRootClaimLease sourceLease,
        CancellationToken cancellationToken);

    Task CloseSourceAsync(CancellationToken cancellationToken);

    Task ActivateTargetAsync(
        IRootClaimLease targetLease,
        CancellationToken cancellationToken);

    Task CloseUnconfirmedTargetAsync(
        CancellationToken cancellationToken);
}

public sealed class DesktopManagedSpaceMigrationHostOperations(
    ManagedSpaceLaunchSession sourceSession,
    Func<CancellationToken, Task> sealSourceAdmission,
    Func<CancellationToken, Task<ManagedSpaceMigrationQuiescence>>
        drainSource,
    Func<CancellationToken, Task> closeSource,
    Func<IRootClaimLease, CancellationToken, Task> activateTarget,
    Func<CancellationToken, Task> closeUnconfirmedTarget)
    : IDesktopManagedSpaceMigrationHostOperations
{
    private Task? _closeSourceTask;

    public Task SealSourceAdmissionAsync(
        CancellationToken cancellationToken) =>
        sealSourceAdmission(cancellationToken);

    public Task<ManagedSpaceMigrationQuiescence> DrainSourceAsync(
        CancellationToken cancellationToken) =>
        drainSource(cancellationToken);

    public Task AcknowledgeSourceHandoffAsync(
        IRootClaimLease sourceLease,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = sourceSession.DetachLease(sourceLease);
        return Task.CompletedTask;
    }

    public Task CloseSourceAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _closeSourceTask ??=
            closeSource(CancellationToken.None);
    }

    public Task ActivateTargetAsync(
        IRootClaimLease targetLease,
        CancellationToken cancellationToken) =>
        activateTarget(targetLease, cancellationToken);

    public Task CloseUnconfirmedTargetAsync(
        CancellationToken cancellationToken) =>
        closeUnconfirmedTarget(cancellationToken);
}

public sealed class DesktopManagedSpaceMigrationHost(
    IRootClaimLease sourceLease,
    DesktopManagedSpaceMaintenanceLifetime? lifetime = null)
    : IManagedSpaceMigrationHost
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DesktopManagedSpaceMaintenanceLifetime _lifetime =
        lifetime ?? new DesktopManagedSpaceMaintenanceLifetime();
    private IRootClaimLease? _sourceLease =
        sourceLease ?? throw new ArgumentNullException(nameof(sourceLease));
    private IDesktopManagedSpaceMigrationHostOperations? _operations;
    private bool _sealed;
    private bool _drained;
    private bool _handoffAcknowledged;
    private IRootClaimLease? _acknowledgedSourceLease;
    private Task? _sourceCloseTask;
    private bool _closed;
    private bool _targetActivated;
    private bool _targetReadyUnknown;
    private bool _unconfirmedTargetClosed;

    public IRootClaimLease SourceLease =>
        _sourceLease
        ?? throw new InvalidOperationException(
            "space.migration.source_lease_unavailable");

    public void EnsureMaintenanceLifetimeActive() =>
        _lifetime.EnsureActive();

    public void Attach(
        IDesktopManagedSpaceMigrationHostOperations operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (Interlocked.CompareExchange(
                ref _operations,
                operations,
                null) is not null)
        {
            throw new InvalidOperationException(
                "space.migration.host_operations_already_attached");
        }
    }

    public async Task SealSourceAdmissionAsync(
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_sealed)
                return;
            await Operations.SealSourceAdmissionAsync(cancellationToken);
            _sealed = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ManagedSpaceMigrationQuiescence> DrainSourceAsync(
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_sealed)
            {
                throw new InvalidOperationException(
                    "space.migration.source_not_sealed");
            }
            if (_drained && _sourceLease is not null)
            {
                return new(
                    _sourceLease.Reference,
                    ManagedSpaceMigrationQuiescenceState.Confirmed,
                    []);
            }

            ManagedSpaceMigrationQuiescence result =
                await Operations.DrainSourceAsync(cancellationToken);
            if (result.SourceLease != SourceLease.Reference)
            {
                throw new InvalidOperationException(
                    "space.migration.source_lease_mismatch");
            }
            _drained =
                result.State == ManagedSpaceMigrationQuiescenceState.Confirmed;
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AcknowledgeSourceHandoffAsync(
        IRootClaimLease actualSourceLease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actualSourceLease);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_handoffAcknowledged)
            {
                if (ReferenceEquals(
                        actualSourceLease,
                        _acknowledgedSourceLease))
                {
                    return;
                }
                throw new InvalidOperationException(
                    "space.migration.source_lease_mismatch");
            }

            IRootClaimLease sourceLease = SourceLease;
            if (!ReferenceEquals(actualSourceLease, sourceLease))
            {
                throw new InvalidOperationException(
                    "space.migration.source_lease_mismatch");
            }

            await Operations.AcknowledgeSourceHandoffAsync(
                actualSourceLease,
                cancellationToken);
            _handoffAcknowledged = true;
            _acknowledgedSourceLease = actualSourceLease;
            _sourceLease = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CloseSourceAsync(
        CancellationToken cancellationToken)
    {
        Task? joined = Volatile.Read(ref _sourceCloseTask);
        if (joined is not null)
        {
            await joined;
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Task closeTask;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_drained || !_handoffAcknowledged)
            {
                throw new InvalidOperationException(
                    "space.migration.source_close_precondition");
            }

            closeTask = _sourceCloseTask ??= CloseSourceCoreAsync();
        }
        finally
        {
            _gate.Release();
        }

        await closeTask;
    }

    private async Task CloseSourceCoreAsync()
    {
        await Operations.CloseSourceAsync(CancellationToken.None);
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            _closed = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ActivateTargetAsync(
        IRootClaimLease targetLease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targetLease);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_closed)
            {
                throw new InvalidOperationException(
                    "space.migration.source_not_closed");
            }
            if (_targetActivated)
                return;

            try
            {
                await Operations.ActivateTargetAsync(
                    targetLease,
                    cancellationToken);
            }
            catch (ManagedSpaceMigrationHostReadyException ready)
            {
                if (ReferenceEquals(ready.ReadyLease, targetLease))
                    _targetActivated = true;
                else
                    _targetReadyUnknown = true;
                throw;
            }
            _targetActivated = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CloseUnconfirmedTargetAsync(
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_targetActivated)
            {
                throw new InvalidOperationException(
                    "space.migration.activated_target_cannot_rollback");
            }
            if (_targetReadyUnknown)
            {
                throw new InvalidOperationException(
                    "space.migration.target_ready_state_unknown_cannot_rollback");
            }
            if (_unconfirmedTargetClosed)
                return;

            await Operations.CloseUnconfirmedTargetAsync(
                cancellationToken);
            _unconfirmedTargetClosed = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private IDesktopManagedSpaceMigrationHostOperations Operations =>
        Volatile.Read(ref _operations)
        ?? throw new InvalidOperationException(
            "space.migration.host_operations_unavailable");
}
