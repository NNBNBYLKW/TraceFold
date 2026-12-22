using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

public enum AudioRelocationTargetBindingState
{
    NoState,
    Rebound,
    AlreadyBound,
    PreservedUnknown
}

public sealed record AudioRelocationTargetBindingResult(
    AudioRelocationTargetBindingState State,
    long? PreviousRevision,
    long? CommittedRevision,
    int BlockedEntryCount);

/// <summary>
/// Relocation-only Audio binding seam. It consumes a live maintenance use and
/// its opaque target capability; a persisted Audio key, path or DTO is never an
/// access grant. Raw unknown state is retained and never fabricated as rebound.
/// </summary>
public interface IAudioRelocationTargetBinder
{
    Task<AudioRelocationTargetBindingResult> RebindIfPresentAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        CancellationToken cancellationToken);
}
