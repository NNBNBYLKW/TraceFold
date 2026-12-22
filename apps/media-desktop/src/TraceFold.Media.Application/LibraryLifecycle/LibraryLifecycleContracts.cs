using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;

namespace TraceFold.Media.Application.LibraryLifecycle;

public enum LibraryLifecycleState { Active, Archived, Removed }
public enum LibraryLifecycleAction { Archive, Remove, Restore }
public enum LibraryLifecycleAccess { Unknown, Permitted, Denied }
public enum LibraryLifecycleContentState { Unknown, Matches, Missing, Changed }
public enum LibraryLifecyclePathState { Unknown, ReservedForAsset, OccupiedByAnother, MissingReservation }
public enum LibraryLifecycleBlockerKind { Conflict, Ingest, Cleanup, ReaderUse, PlayerUse }
public enum LibraryLifecycleStatus { Ready, Committed, Blocked, Pending, NotFound, VersionConflict, OperationConflict }
public enum LibraryLifecyclePhase { Scope, Inspect, ReadOperation, Commit }
public enum LibraryLifecycleCommitKnowledge { NotAttempted, Unknown, Committed }

/// <summary>
/// Per-Host/store observation, compared by reference. Values are not a grant.
/// Only a producer holding the real admitted root/session and immutable DB
/// binding can supply a production store. Never deserialize this as authority.
/// </summary>
public sealed class LibraryLifecycleHostScope
{
    public LibraryLifecycleHostScope(SpaceIdentityState identityState, SpaceId spaceId, Guid sessionEpoch)
    {
        if (!Enum.IsDefined(identityState) || sessionEpoch == Guid.Empty
            || (identityState == SpaceIdentityState.Assigned) != spaceId.IsAssigned)
            throw new ArgumentException("library.lifecycle.invalid_scope");
        IdentityState = identityState;
        SpaceId = spaceId;
        SessionEpoch = sessionEpoch;
    }
    public SpaceIdentityState IdentityState { get; }
    public SpaceId SpaceId { get; }
    public Guid SessionEpoch { get; }
}

public sealed record LibraryLifecycleRequest(LibraryLifecycleHostScope ExpectedScope, Guid OperationId, Guid AssetId,
    LibraryLifecycleAction Action, long ExpectedMetadataVersion, long ExpectedLifecycleVersion);

/// <summary>
/// Real content identity, not a synthetic generation counter. File length/hash
/// identify file bytes; ImageDirectory length/hash identify the complete source
/// inventory (ComicSourceManifest.SourceLength/SourceSha256), not page/ZIP sizes.
/// SourceVersionId is the real active Comic source row ID; it is absent for
/// non-Comic files. A producer with no real identity reports null/Unknown.
/// </summary>
public sealed record LibraryLifecycleContentIdentity(MediaKind MediaKind, LibraryAssetEntryKind EntryKind,
    string Sha256, long Length, Guid? SourceVersionId = null);

/// <summary>
/// Observations from one admitted store, never filesystem access/deletion
/// authority. Only actual asset MetadataVersion and LifecycleVersion are CAS
/// counters; there are no graph/content/path synthetic versions.
/// </summary>
public sealed record LibraryLifecycleBinding(LibraryLifecycleHostScope Scope, Guid AssetId,
    long MetadataVersion, long LifecycleVersion, LibraryLifecycleContentIdentity? Content,
    string NormalizedRelativePath, LibraryStorageRoot StorageRoot = LibraryStorageRoot.Library);

/// <summary>Real active-use association. Unbound work must be Unknown, not assigned an invented asset/path.</summary>
public sealed record LibraryLifecycleBlocker(LibraryLifecycleBlockerKind Kind, Guid Id,
    Guid? AssetId, string? NormalizedRelativePath, LibraryStorageRoot StorageRoot = LibraryStorageRoot.Library);

/// <summary>
/// Blockers describe concrete currently active work, not reference counts.
/// Content/availability are not lifecycle state; lifecycle never changes them.
/// Path facts cover the whole asset table, including Archived and Removed.
/// </summary>
public sealed record LibraryLifecycleSnapshot(LibraryLifecycleBinding Binding, LibraryLifecycleState State,
    LibraryLifecycleAccess Access, LibraryLifecycleContentState ContentState,
    LibraryLifecyclePathState PathState, Guid? PathOwnerAssetId,
    bool BlockersKnown, IReadOnlyList<LibraryLifecycleBlocker> Blockers, bool SoftwarePackageSupported = false);

public sealed record LibraryLifecyclePreview(LibraryLifecycleRequest Request, LibraryLifecycleBinding Binding,
    LibraryLifecycleState FromState, LibraryLifecycleState TargetState);

/// <summary>
/// A durable historical acknowledgement, not a reusable permission or queued
/// deletion task. Only LifecycleVersion advances; other bound data stay exact.
/// Current metadata/reference rows are retained in place, never written back
/// from the preview. Unrelated playback/bookmark changes are not CAS counters.
/// </summary>
public sealed record LibraryLifecycleRecordedOperation(LibraryLifecyclePreview Intent, LibraryLifecycleBinding ResultBinding);
public sealed record LibraryLifecycleHistoryEntry(
    Guid OperationId,
    LibraryLifecycleAction Action,
    LibraryLifecycleState FromState,
    LibraryLifecycleState TargetState,
    long LifecycleVersion,
    DateTimeOffset RecordedAtUtc);
public sealed record LibraryLifecycleHistoryCursor(
    string OperationIdText,
    long? NormalizedRecordedAtUtcTicks);
public sealed record LibraryLifecycleHistoryPage(
    LibraryLifecycleHostScope Scope,
    IReadOnlyList<LibraryLifecycleHistoryEntry> Entries,
    bool HasMore,
    int InvalidReceiptCount,
    LibraryLifecycleHistoryCursor? NextCursor = null);
public sealed record LibraryLifecycleIssue(string Code, LibraryLifecycleBlocker? Blocker = null,
    Guid? SoftwareLaunchId = null);
public sealed record LibraryLifecycleResult(LibraryLifecycleStatus Status, LibraryLifecyclePreview? Preview,
    LibraryLifecycleRecordedOperation? Operation, IReadOnlyList<LibraryLifecycleIssue> Issues);
public sealed record LibraryLifecycleStoreResult(LibraryLifecycleStatus Status,
    LibraryLifecycleRecordedOperation? Operation, IReadOnlyList<LibraryLifecycleIssue> Issues);

public static class LibraryLifecycleCode
{
    public const string InvalidRequest = "library.lifecycle.invalid_request";
    public const string WrongScope = "library.lifecycle.wrong_scope";
    public const string StaleVersion = "library.lifecycle.stale_version";
    public const string NotFound = "library.lifecycle.not_found";
    public const string InvalidTransition = "library.lifecycle.invalid_transition";
    public const string AccessUnknown = "library.lifecycle.access_unknown";
    public const string AccessDenied = "library.lifecycle.access_denied";
    public const string ContentChanged = "library.lifecycle.content_changed";
    public const string ContentUnknown = "library.lifecycle.content_unknown";
    public const string ContentMissing = "library.lifecycle.content_missing";
    public const string PathOccupied = "library.lifecycle.path_occupied";
    public const string PathUnknown = "library.lifecycle.path_unknown";
    public const string PathChanged = "library.lifecycle.path_changed";
    public const string BlockersUnknown = "library.lifecycle.blockers_unknown";
    public const string ActiveWork = "library.lifecycle.active_work";
    public const string OperationConflict = "library.lifecycle.operation_conflict";
    public const string StoreFailed = "library.lifecycle.store_failed";
    public const string StoreContract = "library.lifecycle.store_contract";
    public const string UnsupportedStorage = "library.lifecycle.unsupported_storage";
    public const string SoftwareLaunchActive = "library.lifecycle.software_launch_active";
    public const string SoftwareLaunchUnknown = "library.lifecycle.software_launch_unknown";
}

/// <summary>
/// The Infrastructure implementation must be bound to one real admitted
/// Host/session, physical root and immutable DB.
/// Scope is only an observation; every call enforces the producer's real grant.
///
/// TryCommit must atomically: check active scope/epochs, operation-id payload,
/// every expected binding, complete blockers/content/access and all-table path
/// reservation; then change ONLY lifecycle state/version and record the receipt.
/// The same-asset/path reader/player/ingest use gate must cover that transaction;
/// a drained count is not a mutex. Unrelated asset activity must not block it.
/// Preserve the original asset row/ID and the CURRENT metadata/content/ref graph
/// at commit, including author/tag/series links, versions, bookmarks/progress
/// and every other reference. Never write a preview row/graph back or recreate
/// rows. The only asset columns written are lifecycle state/LifecycleVersion.
/// Reserved NormalizedRelativePath remains occupied in ALL lifecycle states.
/// LifecycleVersion increases on every real state transition, so Active ->
/// Archived -> Active cannot revalidate an old destructive confirmation even
/// when MetadataVersion/path/content are unchanged. Existing destructive callers
/// must carry and atomically compare this actual version too; no default 0/1.
/// No delete, rename, move, file creation, purge or retention cleanup is allowed.
///
/// Duplicate same-payload operation IDs return their original acknowledgement;
/// a different payload is OperationConflict. Result cancellation after commit
/// cannot turn Committed into a rollback. An uncertain commit throws; if commit
/// is positively known despite cleanup failure, throw the typed service failure
/// with Committed knowledge and that exact recorded operation/cleanup facts.
/// D1 retains durable state/graph/history, never live scopes or old capabilities.
/// </summary>
public interface ILibraryLifecycleStore
{
    Task<LibraryLifecycleHostScope> GetScopeAsync(CancellationToken cancellationToken);
    Task<LibraryLifecycleSnapshot?> InspectAsync(Guid assetId, CancellationToken cancellationToken);
    Task<LibraryLifecycleRecordedOperation?> FindOperationAsync(Guid operationId, CancellationToken cancellationToken);
    Task<LibraryLifecycleStoreResult> TryCommitAsync(LibraryLifecyclePreview expected, CancellationToken cancellationToken);
}

public interface ILibraryLifecycleHistoryStore
{
    Task<LibraryLifecycleHistoryPage> ReadHistoryAsync(
        Guid assetId,
        int limit,
        CancellationToken cancellationToken);

    Task<LibraryLifecycleHistoryPage> ReadHistoryAsync(
        Guid assetId,
        int limit,
        LibraryLifecycleHistoryCursor? after,
        CancellationToken cancellationToken) =>
        ReadHistoryAsync(assetId, limit, cancellationToken);
}

public interface ILibraryLifecycleHistoryService
{
    Task<LibraryLifecycleHistoryPage> GetHistoryAsync(
        Guid assetId,
        int limit,
        CancellationToken cancellationToken);

    Task<LibraryLifecycleHistoryPage> GetHistoryAsync(
        Guid assetId,
        int limit,
        LibraryLifecycleHistoryCursor? after,
        CancellationToken cancellationToken) =>
        GetHistoryAsync(assetId, limit, cancellationToken);
}

/// <summary>
/// Inert factory bound to the current Host's actual admitted managed lease or
/// legacy session and immutable DB binding. Acquire only RETAINS their real
/// resources; it never admits a namespace/root from a path, snapshot or marker.
/// </summary>
public interface ILibraryLifecycleHostGrantFactory
{
    ValueTask<ILibraryLifecycleHostGrant> AcquireAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Private-producer Host resources held across each store call. Paths/snapshots
/// are observations of this live grant, not caller-supplied permissions. The
/// producer must bind the real physical data/library roots and fixed Host DB,
/// without default/env path recomputation. EnsureActive checks the actual
/// retained use and live parent epoch, not merely the cached snapshot.
/// </summary>
public interface ILibraryLifecycleHostGrant : IAsyncDisposable
{
    LibraryLifecycleHostScope Scope { get; }
    RootIdentitySnapshot DataRoot { get; }
    RootIdentitySnapshot? LibraryRoot { get; }
    string DatabasePath { get; }
    void EnsureActive();

    /// <summary>
    /// Asset/path are selection data from the current DB, not a new root grant.
    /// Ready requires an actual exclusive same-asset/path use spanning final
    /// reinspection, transaction and closed DB/source resources. Unwired reader,
    /// player or ingest admission returns Pending/Use=null; a count of zero or
    /// a test token cannot stand in for a production mutex. Unrelated assets
    /// are independent. Blocked carries concrete relevant active-use facts.
    /// </summary>
    ValueTask<LibraryLifecycleMutationUseResult> TryAcquireMutationAsync(Guid assetId,
        string normalizedRelativePath, CancellationToken cancellationToken);

    /// <summary>
    /// Acquires one exclusive use for both paths of a single-asset root-child
    /// reassociation. Implementations that cannot provide the complete
    /// coordination contract return Pending; callers must not degrade this to
    /// two sequential single-path locks.
    /// </summary>
    ValueTask<LibraryLifecycleReassociationMutationUseResult>
        TryAcquireReassociationMutationAsync(
            Guid assetId,
            string normalizedSourceRelativePath,
            string normalizedTargetRelativePath,
            CancellationToken cancellationToken) =>
        ValueTask.FromResult(
            new LibraryLifecycleReassociationMutationUseResult(
                LibraryLifecycleStatus.Pending,
                null,
                [new LibraryLifecycleIssue(
                    LibraryLifecycleCode.AccessUnknown)]));
}

/// <summary>
/// Obtained only through the trusted live Host grant. Callers must not accept a
/// token supplied by UI/DTO or dispose its parent Host/session. EnsureActive
/// verifies both the original Host resources and the still-held exclusive use.
/// Close DB/source resources before disposing this use, then the Host grant;
/// cleanup failure preserves primary/commit knowledge and uncertain resources.
/// </summary>
public interface ILibraryLifecycleMutationUse : IAsyncDisposable
{
    LibraryLifecycleHostScope Scope { get; }
    Guid AssetId { get; }
    string NormalizedRelativePath { get; }
    void EnsureActive();
}

public interface ILibraryLifecycleReassociationMutationUse :
    ILibraryLifecycleMutationUse
{
    string TargetNormalizedRelativePath { get; }
}

/// <summary>
/// View of an actual producer-registered content use. It owns its retained Host
/// resources privately; no disposable parent grant is exposed. Association and
/// paths are observations, not authority. Keep it through all native/file/page
/// consumers and release only after their real close/join. Unknown close must
/// retain the use/blocker, not be converted into a successful Dispose.
/// </summary>
public interface ILibraryLifecycleReadUse : IAsyncDisposable
{
    LibraryLifecycleHostScope Scope { get; }
    Guid? AssetId { get; }
    string? NormalizedRelativePath { get; }
    RootIdentitySnapshot DataRoot { get; }
    RootIdentitySnapshot? LibraryRoot { get; }
    string DatabasePath { get; }
    void EnsureActive();
}

/// <summary>Ready has a live minted Use; Pending/Blocked have no mutation use. This result itself grants nothing.</summary>
public sealed record LibraryLifecycleMutationUseResult(LibraryLifecycleStatus Status,
    ILibraryLifecycleMutationUse? Use, IReadOnlyList<LibraryLifecycleIssue> Issues);

public sealed record LibraryLifecycleReassociationMutationUseResult(
    LibraryLifecycleStatus Status,
    ILibraryLifecycleReassociationMutationUse? Use,
    IReadOnlyList<LibraryLifecycleIssue> Issues);

public interface ILibraryLifecycleService
{
    Task<LibraryLifecycleHostScope> GetScopeAsync(CancellationToken cancellationToken);
    Task<LibraryLifecycleResult> PreviewAsync(LibraryLifecycleRequest request, CancellationToken cancellationToken);
    Task<LibraryLifecycleResult> CommitAsync(LibraryLifecyclePreview preview, CancellationToken cancellationToken);
    Task<LibraryLifecycleResult> GetOperationAsync(LibraryLifecycleHostScope expectedScope, Guid operationId,
        CancellationToken cancellationToken);
}

public sealed class LibraryLifecycleServiceException : InvalidOperationException
{
    public LibraryLifecycleServiceException(string code, LibraryLifecyclePhase phase, Guid operationId,
        LibraryLifecycleCommitKnowledge knowledge, Exception primaryFailure,
        LibraryLifecycleRecordedOperation? operation = null, IReadOnlyList<Exception>? cleanupFailures = null)
        : base(code, primaryFailure)
    {
        Code = code; Phase = phase; OperationId = operationId; CommitKnowledge = knowledge;
        Operation = operation; CleanupFailures = Array.AsReadOnly(cleanupFailures?.ToArray() ?? Array.Empty<Exception>());
    }
    public string Code { get; }
    public LibraryLifecyclePhase Phase { get; }
    public Guid OperationId { get; }
    public LibraryLifecycleCommitKnowledge CommitKnowledge { get; }
    public Exception PrimaryFailure => InnerException!;
    public LibraryLifecycleRecordedOperation? Operation { get; }
    public IReadOnlyList<Exception> CleanupFailures { get; }
}
