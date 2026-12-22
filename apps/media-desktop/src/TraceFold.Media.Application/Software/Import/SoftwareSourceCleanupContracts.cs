namespace TraceFold.Media.Application.Software.Import;

public enum SoftwareSourceCleanupEligibility
{
    Eligible,
    Ineligible,
    AlreadyDeclined
}

public static class SoftwareSourceCleanupCode
{
    public const string NotCommitted = "software.source_cleanup.not_committed";
    public const string CommitNotConfirmed = "software.source_cleanup.commit_not_confirmed";
    public const string SourceNotDirectory = "software.source_cleanup.source_not_directory";
    public const string PublicationMissing = "software.source_cleanup.publication_missing";
    public const string RegistrationMismatch = "software.source_cleanup.registration_mismatch";
    public const string AssetMissing = "software.source_cleanup.asset_missing";
    public const string StorageRootMismatch = "software.source_cleanup.storage_root_mismatch";
    public const string LifecycleNotActive = "software.source_cleanup.lifecycle_not_active";
    public const string DecisionCompleted = "software.source_cleanup.decision_completed";
    public const string DecisionFailed = "software.source_cleanup.decision_failed";
    public const string DecisionUnknown = "software.source_cleanup.decision_unknown";
}

/// <summary>
/// A data-only observation. Intent and published identity are provenance for a
/// decision; they do not authorize filesystem access, deletion or process work.
/// </summary>
public sealed record SoftwareSourceCleanupObservation(
    Guid ImportOperationId,
    Guid PackageId,
    SoftwareSourceCleanupState State,
    SoftwareSourceCleanupEligibility Eligibility,
    SoftwareImportCommitKnowledge CommitKnowledge,
    SoftwareImportIntent Intent,
    SoftwarePublishedBinding? Published,
    string? ErrorCode = null,
    string? IneligibilityCode = null);

/// <summary>
/// Explicit keep decision. The initial durable value is Kept; this operation
/// changes only that cleanup decision to Declined after an exact binding check.
/// </summary>
public sealed record SoftwareSourceKeepRequest(
    Guid ImportOperationId,
    Guid PackageId,
    string ExpectedIntentFingerprint,
    SoftwarePublishedBinding ExpectedPublished,
    SoftwareSourceCleanupState ExpectedState);

/// <summary>
/// Cleanup persistence only. Read is side-effect free. Keep is a compare-and-set
/// on the same import identity and never writes import/publication fields.
/// </summary>
public interface ISoftwareSourceCleanupStore
{
    Task<SoftwareSourceCleanupObservation?> ReadAsync(
        Guid importOperationId,
        CancellationToken cancellationToken);

    Task<SoftwareSourceCleanupObservation> KeepAsync(
        SoftwareSourceKeepRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Application facade over the cleanup decision port. Construction performs no
/// store access; this service does not delete, move or recycle source content.
/// </summary>
public interface ISoftwareSourceCleanupService
{
    Task<SoftwareSourceCleanupObservation?> ReadAsync(
        Guid importOperationId,
        CancellationToken cancellationToken);

    Task<SoftwareSourceCleanupObservation> KeepAsync(
        SoftwareSourceKeepRequest request,
        CancellationToken cancellationToken);
}
