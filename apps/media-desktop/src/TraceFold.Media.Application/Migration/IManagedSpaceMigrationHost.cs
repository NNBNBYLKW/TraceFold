using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Migration;

public enum ManagedSpaceMigrationQuiescenceState { Unknown, Confirmed, Blocked }

/// <summary>
/// Observations from the genuine source Host controller, not a Spaces grant.
/// Resolver counts, Unloaded, Pause/Source=null or disposal alone cannot confirm
/// all preview/reader/native IO joined. Unprovable work remains Unknown/Blocked.
/// </summary>
public sealed record ManagedSpaceMigrationQuiescence(RootClaimLeaseReference SourceLease,
    ManagedSpaceMigrationQuiescenceState State, IReadOnlyList<string> UnconfirmedResources);

/// <summary>
/// Retained independently of the old Host's DI lifetime. Implementations own
/// actual UI/component shutdown and activation; supplied fakes prove no native
/// quiescence. Source lease ownership is handed off only by Spaces maintenance.
/// </summary>
public interface IManagedSpaceMigrationHost
{
    /// <summary>Checks the real App-root controller/dependency lifetime, independently of the old Host; no DTO assertion substitutes for ownership.</summary>
    void EnsureMaintenanceLifetimeActive();
    IRootClaimLease SourceLease { get; }
    Task SealSourceAdmissionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stops and joins all actual previews, readers, audio, scans, workers and
    /// database work. Do not dispose/reopen the source RootClaimLease here.
    /// Unknown native/control IO must return Unknown/Blocked, never Confirmed.
    /// </summary>
    Task<ManagedSpaceMigrationQuiescence> DrainSourceAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Detaches this exact lease from the old launch/session owner exactly once,
    /// only after Spaces has completed its private handoff. No cloned reference
    /// or source Context can substitute for the original lease object. Repeating
    /// acknowledgement for this same object must observe the completed detach,
    /// not detach a different owner or dispose the transferred resource.
    /// </summary>
    Task AcknowledgeSourceHandoffAsync(IRootClaimLease actualSourceLease, CancellationToken cancellationToken);

    /// <summary>
    /// Only after maintenance has taken the source lease/held guards. Joins the
    /// same closure on repeated calls and returns only after old Host termination.
    /// No caller cancellation or callback failure may abandon in-flight closure.
    /// </summary>
    Task CloseSourceAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Accepts the exact post-transfer target writer lease into a new immutable
    /// Host. Returns only when that Host is ready and owns the lease. Does not
    /// reactivate the old Host or start playback as part of migration.
    /// </summary>
    Task ActivateTargetAsync(IRootClaimLease targetLease, CancellationToken cancellationToken);

    /// <summary>
    /// Closes and joins a failed, unconfirmed target startup before remaining
    /// capability cleanup. Throw if closure is unknown. Never close a target
    /// whose activation already returned ready merely to roll back migration.
    /// </summary>
    Task CloseUnconfirmedTargetAsync(CancellationToken cancellationToken);
}
