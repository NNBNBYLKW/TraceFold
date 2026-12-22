using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

public sealed class DesktopManagedSpaceMigrationRecoveryHost(
    DesktopManagedSpaceMaintenanceLifetime lifetime,
    Func<IRootClaimLease, CancellationToken, Task> activateSource,
    Func<IRootClaimLease, CancellationToken, Task> activateTarget,
    Func<
        ManagedSpaceMaintenanceOwnership,
        CancellationToken,
        Task> closeUnconfirmedHost)
    : IManagedSpaceMigrationRecoveryHost
{
    private readonly object _sync = new();
    private IRootClaimLease? _sourceLease;
    private IRootClaimLease? _targetLease;
    private Task? _sourceActivation;
    private Task? _targetActivation;
    private Task? _unconfirmedClose;
    private ManagedSpaceMaintenanceOwnership? _unconfirmedOwnership;

    public void EnsureRecoveryLifetimeActive() =>
        lifetime.EnsureActive();

    public Task ActivateRecoveredSourceAsync(
        IRootClaimLease actualSourceLease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actualSourceLease);
        cancellationToken.ThrowIfCancellationRequested();
        lifetime.EnsureActive();
        return ActivateOnce(
            actualSourceLease,
            isSource: true,
            activateSource,
            cancellationToken);
    }

    public Task ActivateRecoveredTargetAsync(
        IRootClaimLease actualTargetLease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actualTargetLease);
        cancellationToken.ThrowIfCancellationRequested();
        lifetime.EnsureActive();
        return ActivateOnce(
            actualTargetLease,
            isSource: false,
            activateTarget,
            cancellationToken);
    }

    public Task CloseUnconfirmedRecoveredHostAsync(
        ManagedSpaceMaintenanceOwnership ownership,
        CancellationToken cancellationToken)
    {
        if (ownership is not (
                ManagedSpaceMaintenanceOwnership.Old
                or ManagedSpaceMaintenanceOwnership.New))
        {
            throw new InvalidOperationException(
                "space.migration.recovery.unconfirmed_owner_invalid");
        }
        cancellationToken.ThrowIfCancellationRequested();
        lifetime.EnsureActive();

        Task closeTask;
        lock (_sync)
        {
            Task? activation = ownership
                == ManagedSpaceMaintenanceOwnership.Old
                    ? _sourceActivation
                    : _targetActivation;
            IRootClaimLease? acceptedLease = ownership
                == ManagedSpaceMaintenanceOwnership.Old
                    ? _sourceLease
                    : _targetLease;
            ActivationState state =
                ClassifyActivation(activation, acceptedLease);
            if (state == ActivationState.Ready)
            {
                throw new InvalidOperationException(
                    "space.migration.recovery.activated_host_cannot_rollback");
            }
            if (state == ActivationState.Unknown)
            {
                throw new InvalidOperationException(
                    "space.migration.recovery.activation_cannot_rollback_unknown");
            }
            if (state == ActivationState.InProgress)
            {
                throw new InvalidOperationException(
                    "space.migration.recovery.activation_cannot_rollback_in_progress");
            }
            if (_unconfirmedClose is not null)
            {
                if (_unconfirmedOwnership != ownership)
                {
                    throw new InvalidOperationException(
                        "space.migration.recovery.unconfirmed_owner_mismatch");
                }
                closeTask = _unconfirmedClose;
            }
            else
            {
                _unconfirmedOwnership = ownership;
                closeTask = _unconfirmedClose =
                    closeUnconfirmedHost(
                        ownership,
                        CancellationToken.None);
            }
        }

        return closeTask;
    }

    private Task ActivateOnce(
        IRootClaimLease actualLease,
        bool isSource,
        Func<IRootClaimLease, CancellationToken, Task> activate,
        CancellationToken cancellationToken)
    {
        Task activation;
        lock (_sync)
        {
            IRootClaimLease? accepted = isSource
                ? _sourceLease
                : _targetLease;
            Task? existing = isSource
                ? _sourceActivation
                : _targetActivation;
            if (accepted is not null)
            {
                if (!ReferenceEquals(accepted, actualLease))
                {
                    throw new InvalidOperationException(
                        "space.migration.recovery.activation_lease_mismatch");
                }
                activation = existing!;
            }
            else
            {
                if (isSource)
                {
                    _sourceLease = actualLease;
                    _sourceActivation = activation =
                        activate(actualLease, CancellationToken.None);
                }
                else
                {
                    _targetLease = actualLease;
                    _targetActivation = activation =
                        activate(actualLease, CancellationToken.None);
                }
            }
        }

        return activation;
    }

    private static ActivationState ClassifyActivation(
        Task? activation,
        IRootClaimLease? acceptedLease)
    {
        if (activation is null || acceptedLease is null)
            return ActivationState.NotReady;
        if (activation.IsCompletedSuccessfully)
            return ActivationState.Ready;
        if (!activation.IsCompleted)
            return ActivationState.InProgress;
        if (!activation.IsFaulted
            || activation.Exception is not { } aggregate)
        {
            return ActivationState.NotReady;
        }

        ManagedSpaceMigrationHostReadyException? ready =
            aggregate.Flatten().InnerExceptions
                .OfType<ManagedSpaceMigrationHostReadyException>()
                .FirstOrDefault();
        if (ready is null)
            return ActivationState.NotReady;
        return ReferenceEquals(ready.ReadyLease, acceptedLease)
            ? ActivationState.Ready
            : ActivationState.Unknown;
    }

    private enum ActivationState
    {
        NotReady,
        InProgress,
        Ready,
        Unknown
    }
}
