using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// App-root owner, independent of the old Host's DI disposal. Construction does no I/O.
/// The selected coordinator and its namespace/sandbox lifetime must outlive the operation.
/// </summary>
public sealed class ManagedSpaceRelocationMaintenanceFactory(JsonRootClaimCoordinator coordinator)
    : IManagedSpaceRelocationMaintenanceFactory
{
    private readonly JsonRootClaimCoordinator _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
    private readonly object _sync = new();
    private readonly Dictionary<IRootClaimLease, (ManagedSpaceRelocationIntent Intent, IManagedSpaceRelocationMaintenance Operation)> _held
        = new(ReferenceEqualityComparer.Instance);

    public IManagedSpaceRelocationMaintenance Create(IRootClaimLease actualSource, ManagedSpaceRelocationIntent intent)
    {
        ArgumentNullException.ThrowIfNull(actualSource);
        ArgumentNullException.ThrowIfNull(intent);
        lock (_sync)
        {
            if (_held.TryGetValue(actualSource, out var pending))
            {
                if (pending.Intent != intent) throw new SpaceClaimException("migration.pending_intent_conflict");
                return pending.Operation;
            }
            IManagedSpaceRelocationMaintenance operation = _coordinator.CreateRelocationMaintenance(actualSource, intent,
                () => { lock (_sync) _held.Remove(actualSource); });
            _held.Add(actualSource, (intent, operation));
            return operation;
        }
    }
}
