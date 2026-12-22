using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software;

namespace TraceFold.Media.Application.Activity;

public enum RecentSoftwareImportResultState
{
    CommittedConfirmed,
    NonTerminal,
    Blocked,
    Unconfirmed
}

public static class RecentSoftwareImportConstants
{
    public const int MaximumRows = 20;

    public const int MaximumLookupRows = 1;

    public const string InvalidOperationIdentity =
        "activity.software_import.invalid_operation_identity";
    public const string InvalidCreatedAt =
        "activity.software_import.invalid_created_at";
    public const string InvalidCommittedAt =
        "activity.software_import.invalid_committed_at";
    public const string InvalidState =
        "activity.software_import.invalid_state";
    public const string InvalidCommitKnowledge =
        "activity.software_import.invalid_commit_knowledge";
}

/// <summary>
/// A read-time observation of one persisted software import attempt. This is
/// not a retry, cleanup or publication grant. Missing media_assets data keeps
/// the row with an unknown registered name. NavigableLibraryAssetId is
/// populated only when the exact operation, package and currently active
/// Software asset chain is present; it is still revalidated before navigation.
/// </summary>
public sealed record RecentSoftwareImportRow(
    string StoredImportOperationId,
    Guid? ImportOperationId,
    Guid? PackageId,
    DateTimeOffset? CreatedAtUtc,
    DateTimeOffset? CommittedAtUtc,
    SoftwareImportState? State,
    SoftwareImportCommitKnowledge? CommitKnowledge,
    RecentSoftwareImportResultState ResultState,
    string? ErrorCode,
    IReadOnlyList<string> IssueCodes,
    string? RegisteredDisplayName,
    Guid? NavigableLibraryAssetId)
{
    /// <summary>
    /// Desktop-only additive projection. It is intentionally not part of the
    /// positional DTO contract and is not emitted by the P4 v1 wire projection.
    /// </summary>
    public SoftwareSourceCleanupState? SourceCleanupState { get; init; }

    /// <summary>
    /// The source kind recorded on the matching software package row, when one
    /// exists. This does not read intent JSON or inspect the source path.
    /// </summary>
    public SoftwarePackageSourceKind? SourceKind { get; init; }
}

/// <summary>
/// A bounded read-only projection ordered by CreatedAtUtc descending and then
/// ImportOperationId ascending. HasMore is a plus-one observation, not an
/// aggregate count or a claim that the newest 20 rows form an atomic snapshot.
/// </summary>
public sealed record RecentSoftwareImportSnapshot(
    IReadOnlyList<RecentSoftwareImportRow> Rows,
    bool HasMore);

/// <summary>
/// The exact stored sort position of the last row returned on a recent-import
/// page. The stored operation text is retained because it is the SQLite
/// BINARY tie-breaker; parsing and formatting a Guid would lose the persisted
/// casing used by historical rows.
/// </summary>
public sealed record RecentSoftwareImportPageCursor(
    long? NormalizedCreatedAtUtcTicks,
    string StoredImportOperationId);

/// <summary>
/// One bounded read-only page ordered by the existing complete sort tuple.
/// NextCursor is derived from the last returned row and is present only when
/// the plus-one lookahead observed another row. This is not an atomic snapshot.
/// </summary>
public sealed record RecentSoftwareImportPage(
    IReadOnlyList<RecentSoftwareImportRow> Rows,
    bool HasMore,
    RecentSoftwareImportPageCursor? NextCursor);

/// <summary>
/// Explicit read-only access to the current Host's persisted software import
/// ledger. Implementations must not read intent JSON, source paths or files.
/// </summary>
public interface IRecentSoftwareImportService
{
    Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// Rechecks that one recent-import row still has the exact persisted
    /// operation-to-package-to-active-Software-asset chain before navigation.
    /// This is read-only and is not a launch, retry, restore or lifecycle grant.
    /// </summary>
    Task<bool> ValidateLibraryNavigationAsync(
        Guid importOperationId,
        Guid assetId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Additive paged read capability. It leaves the existing recent-import and
/// P4 v1 surfaces unchanged.
/// </summary>
public interface IRecentSoftwareImportPageService
{
    Task<RecentSoftwareImportPage> ReadPageAsync(
        RecentSoftwareImportPageCursor? after,
        CancellationToken cancellationToken);
}

/// <summary>
/// An additional read-only lookup surface implemented by the current-Host
/// software-import service where exact operation history is available.
/// </summary>
public interface IRecentSoftwareImportLookupService
{
    /// <summary>
    /// Reads one exact persisted import operation in the current Host.
    /// The filter is applied before the one-row limit. A missing operation is
    /// null; a provider failure remains a thrown failure and is not absence.
    /// </summary>
    Task<RecentSoftwareImportRow?> ReadByOperationIdAsync(
        Guid importOperationId,
        CancellationToken cancellationToken);
}
