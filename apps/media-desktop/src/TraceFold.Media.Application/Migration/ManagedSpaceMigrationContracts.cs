using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Migration;

public enum ManagedSpaceMigrationDecision { Unknown, Confirm, Decline }
public enum ManagedSpaceMigrationOutcome { Completed, Declined }
public enum ManagedSpaceMigrationPhase
{
    ValidateRequest, SealAdmission, BeginMaintenance, DrainSource, HandoffSource,
    CloseSource, FreezeInventory, CreateTarget, CaptureDatabase, CopyFiles,
    RebindDatabase, VerifyTarget, Review, TransferOwnership, ActivateTarget,
    Complete, ReleaseOperation, Completed
}

/// <summary>No source SpaceId, database path or migration ID input; source comes from the admitted Host.</summary>
public sealed record ManagedSpaceMigrationRequest(string DestinationParentDirectory, string DirectoryName);

/// <summary>
/// Immutable review facts, not maintenance authority. Target identity exists
/// only after exclusive creation/promotion. The owning maintenance transaction
/// must revalidate every binding under its short registry lock before transfer.
/// </summary>
public sealed record ManagedSpaceMigrationReview(Guid MigrationId, SpaceId SpaceId,
    RootIdentitySnapshot SourceRoot, RootIdentitySnapshot TargetRoot,
    string SourceDescriptorSha256, string TargetDescriptorSha256,
    long RegistryGeneration, string RegistrySha256, string InventorySha256,
    long SourceDatabaseLength, string SourceDatabaseSha256,
    long TargetDatabaseLength, string TargetDatabaseSha256,
    IReadOnlyList<string> AppliedMigrations, Guid MaintenanceEpoch);

/// <summary>
/// Observed facts only. Unknown/null must not be rewritten to "not committed".
/// Paths and identities are diagnostic evidence, never a cleanup or writer grant.
/// Source retention is not Undo; no automatic source deletion is performed.
/// </summary>
public sealed record ManagedSpaceMigrationReceipt(Guid? MigrationId, SpaceId? SpaceId,
    ManagedSpaceMaintenanceOwnership Ownership,
    SpaceContext? SourceContext, SpaceContext? TargetContext,
    bool? SourceDrained, bool? SourceLeaseReleased, bool? TargetWritersClosed,
    bool? TargetActivated, bool? MaintenanceReleased, bool? JournalFinalized,
    IReadOnlyList<string> KnownOwnedPaths,
    bool? OwnershipTransferred = null,
    bool? SourceHostClosed = null);

public sealed record ManagedSpaceMigrationResult(ManagedSpaceMigrationOutcome Outcome,
    ManagedSpaceMigrationReview Review, ManagedSpaceMigrationReceipt Receipt);

public static class ManagedSpaceMigrationErrorCode
{
    public const string InvalidRequest = "space.migration.invalid_request";
    public const string SourceUnavailable = "space.migration.source_unavailable";
    public const string QuiescenceUnconfirmed = "space.migration.quiescence_unconfirmed";
    public const string AudioBindingUnconfirmed = "space.migration.audio_binding_unconfirmed";
    public const string InvalidReview = "space.migration.invalid_review";
    public const string DecisionInvalid = "space.migration.decision_invalid";
    public const string OwnershipUnconfirmed = "space.migration.ownership_unconfirmed";
    public const string Incomplete = "space.migration.incomplete";
    public const string Cancelled = "space.migration.cancelled";
    public const string MaintenanceInProgress = "space.migration.maintenance_in_progress";
    public const string OtherWriterPresent = "space.migration.other_writer_present";
    public const string SourceWriterUnavailable = "space.migration.source_writer_unavailable";
    public const string PreflightUnavailable = "space.migration.preflight_unavailable";
    public const string Failed = "space.migration.failed";

    public static string ForBeginEligibility(
        ManagedSpaceRelocationBeginEligibility eligibility) =>
        eligibility switch
        {
            ManagedSpaceRelocationBeginEligibility.ActiveRelocation =>
                MaintenanceInProgress,
            ManagedSpaceRelocationBeginEligibility.OtherWriterPresent =>
                OtherWriterPresent,
            ManagedSpaceRelocationBeginEligibility.SourceWriterUnavailable =>
                SourceWriterUnavailable,
            _ => throw new ArgumentOutOfRangeException(
                nameof(eligibility),
                eligibility,
                "space.migration.begin_ready_has_no_failure_code")
        };

    public static ManagedSpaceMigrationServiceException BeginPreflightFailure(
        ManagedSpaceRelocationBeginEligibility eligibility)
    {
        string code = ForBeginEligibility(eligibility);
        return new ManagedSpaceMigrationServiceException(
            code,
            ManagedSpaceMigrationPhase.ValidateRequest,
            EmptyBeginPreflightReceipt(),
            new ManagedSpaceRelocationBeginConflictException(eligibility),
            []);
    }

    public static ManagedSpaceMigrationServiceException BeginProbeFailure(
        Exception primary)
    {
        ArgumentNullException.ThrowIfNull(primary);
        if (primary is ManagedSpaceMigrationServiceException operation)
            return operation;
        return new ManagedSpaceMigrationServiceException(
            primary is OperationCanceledException
                ? Cancelled
                : PreflightUnavailable,
            ManagedSpaceMigrationPhase.ValidateRequest,
            EmptyBeginPreflightReceipt(),
            primary,
            []);
    }

    private static ManagedSpaceMigrationReceipt
        EmptyBeginPreflightReceipt() =>
        new(
            null,
            null,
            ManagedSpaceMaintenanceOwnership.Unknown,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            Array.Empty<string>());
}

/// <summary>Retains original typed primary receipts and separate cleanup errors; cancellation is primary-cause based.</summary>
public sealed class ManagedSpaceMigrationServiceException : InvalidOperationException
{
    public ManagedSpaceMigrationServiceException(string code, ManagedSpaceMigrationPhase phase,
        ManagedSpaceMigrationReceipt receipt, Exception primaryFailure, IEnumerable<Exception> cleanupFailures,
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
    public ManagedSpaceMigrationPhase Phase { get; }
    public ManagedSpaceMigrationReceipt Receipt { get; }
    public Exception PrimaryFailure => InnerException!;
    public IReadOnlyList<Exception> CleanupFailures { get; }
    public ManagedSpaceMigrationHostReadyException? HostReadyFailure { get; }
}

public interface IManagedSpaceMigrationService
{
    /// <summary>
    /// One controlled lifetime holds the genuine maintenance operation across
    /// review. Confirmation is not a grant. The caller must retain this service
    /// independently of the old Host and await closure before releasing it.
    /// </summary>
    Task<ManagedSpaceMigrationResult> RelocateAsync(ManagedSpaceMigrationRequest request,
        Func<ManagedSpaceMigrationReview, CancellationToken, Task<ManagedSpaceMigrationDecision>> confirmReviewAsync,
        CancellationToken cancellationToken);
}
