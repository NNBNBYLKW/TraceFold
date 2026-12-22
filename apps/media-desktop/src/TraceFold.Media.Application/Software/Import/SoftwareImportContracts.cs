using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Software.Import;

public enum SoftwareImportState { Prepared, StagingAssociated, PublicationTargetBound, Committed, Blocked }
public enum SoftwareImportCommitKnowledge { NotAttempted, Unknown, Confirmed }
public enum SoftwareImportPhase { ReadOperation, Prepare, AssociateStaging, Stage, BindPublicationTarget, Publish, Commit, Cleanup, AcquireUse }
public enum SoftwareSourceCleanupState { Kept, Declined, Completed, Failed, Unknown }

public static class SoftwareImportCode
{
    public const string InvalidRequest = "software.import.invalid_request";
    public const string OperationConflict = "software.import.operation_conflict";
    public const string Unsupported = "software.import.unsupported";
    public const string StoreContract = "software.import.store_contract";
    public const string RecoveryRequired = "software.import.recovery_required";
    public const string Failed = "software.import.failed";
    public const string Cancelled = "software.import.cancelled";
    public const string CleanupUnknown = "software.import.cleanup_unknown";
}

/// <summary>Explicit configuration only. Empty entries means no launcher; never infer an executable.</summary>
public sealed record SoftwareLaunchEntry(string RelativeFile, IReadOnlyList<string> Arguments,
    string RelativeWorkingDirectory = "");

public sealed record SoftwarePackageImportRequest(Guid ImportOperationId, SoftwarePackagePreview Source,
    string DisplayName, IReadOnlyList<SoftwareLaunchEntry> LaunchEntries);

/// <summary>Raw ordinal/path are persisted as observed; a collision key is never the stored path.</summary>
public sealed record SoftwareImportEntry(int RawOrdinal, string RelativePath, SoftwareEntryKind Kind,
    long Length, string? Sha256);

/// <summary>
/// Before move: the container was observed, the staged payload identity is EXPECTED
/// at the planned target. No target payload has yet been observed. All paths are
/// Software-root-relative provenance, not creation/move/deletion authority.
/// </summary>
public sealed record SoftwarePublicationTargetBinding(Guid StageOperationId, Guid PublicationId,
    RootIdentity ObservedContainerIdentity, RootIdentity ExpectedPayloadIdentity,
    string ContainerRelativePath, string PlannedPayloadRelativePath, string PayloadSha256,
    DateTimeOffset ObservedAtUtc, int PayloadVersion = 1);

/// <summary>Produced only after A's physical postcheck, before the DB callback; still not a grant.</summary>
public sealed record SoftwarePublishedBinding(SoftwarePublicationTargetBinding Target,
    RootIdentity ObservedTargetPayloadIdentity, string ObservedPayloadRelativePath, DateTimeOffset VerifiedAtUtc);

public sealed record SoftwarePackageSnapshot(Guid PackageId, Guid ImportOperationId, Guid PublicationId,
    string RelativePayloadPath, string PayloadSha256, int PayloadVersion, long TotalFileBytes,
    int FileCount, int DirectoryCount, long MetadataVersion, long LifecycleVersion);

/// <summary>
/// A historical observation. PackageId is the actual persisted AssetId, independent
/// of ImportOperationId, StageOperationId and PublicationId. Never restore live capabilities from this row.
/// </summary>
public sealed record SoftwareImportReceipt(Guid ImportOperationId, Guid PackageId, string IntentFingerprint,
    SoftwareImportState State, SoftwareStagingAssociation? Staging = null,
    SoftwarePublicationTargetBinding? PublicationTarget = null, SoftwarePublishedBinding? Published = null,
    SoftwarePackageSnapshot? Package = null);

public sealed record PreparedImportReceipt(SoftwareImportReceipt Operation, SoftwareImportIntent Intent,
    SoftwareImportCommitKnowledge CommitKnowledge);
public sealed record StagingAssociationReceipt(SoftwareImportReceipt Operation,
    SoftwareImportCommitKnowledge CommitKnowledge);
public sealed record PublicationTargetReceipt(SoftwareImportReceipt Operation,
    SoftwareImportCommitKnowledge CommitKnowledge);

/// <summary>Cleanup is separately requested AFTER verified publish and committed registration. Default Keep.</summary>
public sealed record SoftwareSourceCleanupReceipt(Guid ImportOperationId, SoftwareSourceCleanupState State,
    string? ErrorCode = null);

public interface ISoftwareImportStore
{
    // A DB failure throws; null means only a confirmed not-found. Never open a second/current-global DB.
    Task<SoftwareImportReceipt?> GetImportAsync(Guid importOperationId, CancellationToken cancellationToken);

    // Durable draft ONLY, no media_assets/package/entries yet. CreateNew by ImportId;
    // same business fingerprint returns the ORIGINAL actual PackageId, even if a
    // concurrent/retrying caller proposed another ID. Different payload is a typed conflict.
    Task<PreparedImportReceipt> PrepareImportAsync(SoftwareImportIntent intent, CancellationToken cancellationToken);

    // Prepared -> StagingAssociated: exact real operation/payload facts BEFORE copy.
    // Only Confirmed acknowledgement permits the stager to proceed. Unknown must not return as success.
    Task<StagingAssociationReceipt> RecordStagingAssociationAsync(Guid importOperationId,
        SoftwareStagingAssociation association, CancellationToken cancellationToken);

    // StagingAssociated -> PublicationTargetBound BEFORE move. Atomically reserve
    // (Software, normalized payload relative path), including other pending ledgers.
    // Same facts are idempotent; mismatch conflicts. Keep the reservation after commit.
    Task<PublicationTargetReceipt> RecordPublicationTargetAsync(Guid importOperationId,
        SoftwarePublicationTargetBinding target, CancellationToken cancellationToken);

    // Exact target/stage CAS. ONE transaction writes base AssetId=PackageId,
    // MediaKind.Software/SoftwarePackage/Software root, package, ordered inventory,
    // explicit ordered launch configs, and Committed receipt. No disk operation.
    // An uncertain acknowledgement throws Unknown; caller queries SAME ImportId.
    Task<SoftwareImportReceipt> CommitPublishedAsync(Guid importOperationId, SoftwarePublishedBinding published,
        CancellationToken cancellationToken);
}

public interface ISoftwarePackageImportService
{
    Task<SoftwareImportReceipt?> GetImportAsync(Guid importOperationId, CancellationToken cancellationToken);
    Task<SoftwareImportReceipt> ImportAsync(SoftwarePackageImportRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The production adapter retains the SAME actual staged operation and A's private
/// publication use/window. It mints a fresh container, awaits beforeMove durable
/// target acknowledgement, moves non-replacing, lets A postcheck, THEN invokes
/// commitAfterVerified. Do not implement as one callback that commits before A verifies.
/// No DTO, hash or callback is authority. Constructors/registration are inert.
/// </summary>
public interface ISoftwareImportPublisher
{
    /// <summary>Retain the genuine same-parent use BEFORE any business DB or production IO.</summary>
    ValueTask<ISoftwareImportPublicationSession> AcquireAsync(IRootClaimLease managedLease,
        CancellationToken cancellationToken);

    /// <summary>Production import path: attach this SAME resources-only owner to A before returning.</summary>
    ValueTask<ISoftwareImportPublicationSession> AcquireAsync(IRootClaimLease managedLease,
        IAsyncDisposable actualOwnedResourcesOnly, CancellationToken cancellationToken);
}

/// <summary>
/// Actual implementation keeps A's private use. Attach only the real stage/IO
/// resources, never this session/use or the App outer chain (which would recurse).
/// Unknown child close must retain this session's parent pin for retry.
/// </summary>
public interface ISoftwareImportPublicationSession : IAsyncDisposable
{
    void EnsureActive();
    void AttachStaging(IAsyncDisposable actualOwnedChain);
    void AttachStaging(IAsyncDisposable actualStage, IAsyncDisposable sameOwnedResourcesOnly);
    ValueTask<SoftwareImportReceipt> PublishAsync(ISoftwareStagedPackage staged,
        Func<SoftwarePublicationTargetBinding, CancellationToken, ValueTask> beforeMove,
        Func<SoftwarePublishedBinding, CancellationToken, ValueTask<SoftwareImportReceipt>> commitAfterVerified,
        CancellationToken cancellationToken);
}

/// <summary>Preserves original primary/receipt and actual retained close resources; not a rollback assertion.</summary>
public sealed class SoftwareImportException : Exception
{
    public SoftwareImportException(string code, SoftwareImportPhase phase, SoftwareImportCommitKnowledge commitKnowledge,
        Exception? primary = null, SoftwareImportReceipt? operation = null,
        IReadOnlyList<Exception>? cleanupFailures = null, IAsyncDisposable? retainedResource = null)
        : base(code, primary)
    {
        Code = code; Phase = phase; CommitKnowledge = commitKnowledge; Operation = operation;
        CleanupFailures = Array.AsReadOnly((cleanupFailures ?? []).ToArray());
        RetainedResource = retainedResource;
    }
    public string Code { get; }
    public SoftwareImportPhase Phase { get; }
    public SoftwareImportCommitKnowledge CommitKnowledge { get; }
    public SoftwareImportReceipt? Operation { get; }
    public IReadOnlyList<Exception> CleanupFailures { get; }
    public IAsyncDisposable? RetainedResource { get; }
}
