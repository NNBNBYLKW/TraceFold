using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

/// <summary>
/// Captures the consistent staged database from the live maintenance target's
/// verified source path. The caller cannot supply separate source/destination
/// paths, and no ordinary live-file copy or immutable open is permitted.
/// </summary>
public interface IUserDataRelocationDatabaseSnapshotter
{
    Task<ManagedSpaceRelocationDatabaseFacts> CaptureAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        CancellationToken cancellationToken);

    Task<ManagedSpaceRelocationDatabaseFacts> ObserveFinalAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        ManagedSpaceRelocationDatabaseFacts sourceSnapshot,
        CancellationToken cancellationToken);
}
