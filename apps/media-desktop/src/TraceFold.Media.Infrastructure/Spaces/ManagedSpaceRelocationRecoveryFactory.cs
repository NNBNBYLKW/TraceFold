using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>App-root recovery owner. Construction/Create do no SID, filesystem, database or native I/O.</summary>
public sealed class ManagedSpaceRelocationRecoveryFactory(
    JsonRootClaimCoordinator selectedCoordinator,
    IUserDataRelocationRecoveryDatabaseVerifier verifier) : IManagedSpaceRelocationRecoveryFactory
{
    private readonly JsonRootClaimCoordinator _coordinator = selectedCoordinator ?? throw new ArgumentNullException(nameof(selectedCoordinator));
    private readonly IUserDataRelocationRecoveryDatabaseVerifier _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
    private readonly object _sync = new();
    private readonly Dictionary<Guid, (ManagedSpaceRecoverySelector Selector, IManagedSpaceRelocationRecovery Receiver)> _held = [];

    public IManagedSpaceRelocationRecovery Create(ManagedSpaceRecoverySelector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        lock (_sync)
        {
            if (_held.TryGetValue(selector.MigrationId, out var pending))
            {
                if (pending.Selector != selector)
                    throw new ManagedSpaceRelocationRecoveryException(ManagedSpaceRecoveryErrorCode.LiveForeignWriter,
                        selector, null, false, [new(ManagedSpaceRecoveryErrorCode.LiveForeignWriter, "pending_recovery_selection")]);
                return pending.Receiver;
            }
            IManagedSpaceRelocationRecovery receiver = _coordinator.CreateRelocationRecovery(selector, _verifier,
                () => { lock (_sync) _held.Remove(selector.MigrationId); });
            _held.Add(selector.MigrationId, (selector, receiver));
            return receiver;
        }
    }
}
