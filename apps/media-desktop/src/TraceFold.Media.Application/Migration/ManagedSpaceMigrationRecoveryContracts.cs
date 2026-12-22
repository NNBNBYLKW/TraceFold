using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Migration;

/// <summary>
/// Selection from the current canonical namespace, not admission evidence.
/// No namespace, source/target root or database path can be supplied here.
/// </summary>
public sealed record ManagedSpaceMigrationRecoveryRequest(Guid MigrationId,
    Guid MaintenanceEpoch, string RegistrySha256);

public enum ManagedSpaceMigrationRecoveryDecision { Unknown, ResumeTarget, ReopenSource }
public enum ManagedSpaceMigrationRecoveryOutcome { TargetActivated, SourceActivated }
public enum ManagedSpaceMigrationRecoveryPhase
{
    Discover, ValidateRequest, AdmitRecovery, Revalidate, Review, ResumeOld, ResumeNew,
    CreateWriter, Activate, ConfirmActivation, Finalize, ReleaseRecovery, Completed,
    PrepareTarget, ValidateTarget, CopyFiles, RebindDatabase, VerifyTarget, ReleaseTarget, ReviewTarget, PublishOwnership
}

/// <summary>
/// Fresh checked checkpoint facts for an independent recovery UI. The binding
/// is sealed review data, not a capability to reopen roots or replay old work.
/// </summary>
public sealed record ManagedSpaceMigrationRecoveryReview(Guid MigrationId,
    SpaceContext? SourceContext, SpaceContext? TargetContext, ManagedSpaceMigrationReview? Binding,
    ManagedSpaceMaintenanceOwnership Ownership, string Checkpoint, Guid RecoveryEpoch,
    bool? SourceHostClosed, bool PublicationUnknown);

public sealed record ManagedSpaceMigrationRecoveryReceipt(ManagedSpaceMigrationReceipt Migration,
    Guid? RecoveryEpoch, bool? CheckpointValidated, bool? RecoveryReleased, bool? SourceActivated);

public sealed record ManagedSpaceMigrationRecoveryResult(ManagedSpaceMigrationRecoveryOutcome Outcome,
    ManagedSpaceMigrationRecoveryReview Review, ManagedSpaceMigrationRecoveryReceipt Receipt);

public static class ManagedSpaceMigrationRecoveryErrorCode
{
    public const string InvalidRequest = "space.migration.recovery_invalid_request";
    public const string DiscoveryFailed = "space.migration.recovery_discovery_failed";
    public const string AdmissionUnconfirmed = "space.migration.recovery_admission_unconfirmed";
    public const string CheckpointUnconfirmed = "space.migration.recovery_checkpoint_unconfirmed";
    public const string DecisionInvalid = "space.migration.recovery_decision_invalid";
    public const string OwnershipUnconfirmed = "space.migration.recovery_ownership_unconfirmed";
    public const string Incomplete = "space.migration.recovery_incomplete";
    public const string Cancelled = "space.migration.recovery_cancelled";
    public const string Failed = "space.migration.recovery_failed";
}

public sealed class ManagedSpaceMigrationRecoveryException : InvalidOperationException
{
    public ManagedSpaceMigrationRecoveryException(string code, ManagedSpaceMigrationRecoveryPhase phase,
        ManagedSpaceMigrationRecoveryReceipt receipt, Exception primaryFailure, IEnumerable<Exception> cleanupFailures,
        ManagedSpaceMigrationHostReadyException? hostReadyFailure = null)
        : base(code, primaryFailure)
    {
        Code = code;
        Phase = phase;
        Receipt = receipt;
        CleanupFailures = Array.AsReadOnly(cleanupFailures.ToArray());
        HostReadyFailure = hostReadyFailure;
    }
    public string Code { get; }
    public ManagedSpaceMigrationRecoveryPhase Phase { get; }
    public ManagedSpaceMigrationRecoveryReceipt Receipt { get; }
    public Exception PrimaryFailure => InnerException!;
    public IReadOnlyList<Exception> CleanupFailures { get; }
    public ManagedSpaceMigrationHostReadyException? HostReadyFailure { get; }
}

/// <summary>
/// Independent App-root recovery controller. There is deliberately no admitted
/// SourceLease prerequisite. Activation accepts only the writer lease freshly
/// minted by the admitted recovery capability, without old task/audio replay.
/// </summary>
public interface IManagedSpaceMigrationRecoveryHost
{
    void EnsureRecoveryLifetimeActive();
    Task ActivateRecoveredSourceAsync(IRootClaimLease actualSourceLease, CancellationToken cancellationToken);
    Task ActivateRecoveredTargetAsync(IRootClaimLease actualTargetLease, CancellationToken cancellationToken);
    Task CloseUnconfirmedRecoveredHostAsync(ManagedSpaceMaintenanceOwnership ownership, CancellationToken cancellationToken);
}

public interface IManagedSpaceMigrationRecoveryService
{
    /// <summary>Read-only current canonical-namespace discovery; entries select a transaction but never grant recovery authority.</summary>
    Task<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>> ListAsync(CancellationToken cancellationToken);

    /// <summary>One live recovery capability across fresh revalidation, independent UI and activation; never ordinary Acquire.</summary>
    Task<ManagedSpaceMigrationRecoveryResult> RecoverAsync(ManagedSpaceMigrationRecoveryRequest request,
        Func<ManagedSpaceMigrationRecoveryReview, CancellationToken, Task<ManagedSpaceMigrationRecoveryDecision>> confirmReviewAsync,
        CancellationToken cancellationToken);
}
