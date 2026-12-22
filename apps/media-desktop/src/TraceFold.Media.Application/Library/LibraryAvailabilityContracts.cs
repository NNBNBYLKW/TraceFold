using TraceFold.Media.Application.Intake;

namespace TraceFold.Media.Application.Library;

public enum LibraryAssetAvailability
{
    Available,
    ConfirmedMissing,
    RootMissing,
    VolumeNotReady,
    AccessDenied,
    IoUnavailable,
    InvalidPath,
    Unknown
}

public sealed record LibraryMissingRecordQuery(string? SearchText)
{
    public string? NormalizedSearchText { get; } =
        string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
}

public sealed record LibraryMissingRecordDto(
    Guid AssetId,
    string ActualFilename,
    string DisplayName,
    string RelativePath,
    long ExpectedMetadataVersion,
    DateTimeOffset CreatedAtUtc,
    long? ExpectedLifecycleVersion = null,
    LibraryAssetEntryKind EntryKind = LibraryAssetEntryKind.File);

public sealed record LibraryAvailabilityEntry(
    string RelativePath,
    LibraryAssetEntryKind Kind,
    LibraryStorageRoot StorageRoot = LibraryStorageRoot.Library,
    Guid? AssetId = null);

/// <summary>Bound current-Host role lookup; returned paths are observations, never grants.</summary>
public interface ILibraryStorageRootProvider
{
    ValueTask<string?> GetRootDirectoryAsync(LibraryStorageRoot root, CancellationToken cancellationToken);
}

public sealed record LibraryMissingRecordListDto(
    string? ExpectedLibraryDirectory,
    int TotalCount,
    IReadOnlyList<LibraryMissingRecordDto> Items);

/// <summary>All expected values must be captured before confirmation; never renew an old approval from current row values.</summary>
public sealed record LibraryRemoveMissingRequest(
    Guid AssetId,
    long ExpectedMetadataVersion,
    string ExpectedLibraryDirectory,
    string ExpectedRelativePath,
    long ExpectedLifecycleVersion,
    LibraryStorageRoot ExpectedStorageRoot = LibraryStorageRoot.Library);

public sealed record LibraryRemoveMissingResult(
    bool Succeeded,
    string? ErrorCode);

public enum LibraryMissingCandidateComparisonStatus
{
    Match,
    Mismatch,
    Unverifiable
}

public sealed record LibraryMissingRecordComparisonRequest(
    Guid AssetId,
    string ExpectedActualFilename,
    string ExpectedDisplayName,
    string ExpectedRelativePath,
    long ExpectedMetadataVersion,
    DateTimeOffset ExpectedCreatedAtUtc,
    long ExpectedLifecycleVersion,
    string ExpectedLibraryDirectory,
    string CandidatePath);

public sealed record LibraryMissingRecordComparisonResult(
    LibraryMissingCandidateComparisonStatus Status,
    Guid AssetId,
    long? ExpectedSize,
    string? ExpectedSha256,
    long? CandidateSize,
    string? CandidateSha256,
    string? CandidatePath,
    string? ErrorCode,
    string? CandidateRelativePath = null,
    bool ReassociationEligible = false,
    string? ReassociationErrorCode = null);

public static class LibraryMissingCandidateComparisonErrorCodes
{
    public const string InvalidRequest =
        "library.missing.candidate.invalid_request";
    public const string RecordChanged =
        "library.missing.candidate.record_changed";
    public const string NotConfirmedMissing =
        "library.missing.candidate.not_confirmed_missing";
    public const string UnsupportedRecord =
        "library.missing.candidate.unsupported_record";
    public const string RecordUnverifiable =
        "library.missing.candidate.record_unverifiable";
    public const string CandidateUnavailable =
        "library.missing.candidate.unavailable";
    public const string CandidateChanged =
        "library.missing.candidate.changed";
}

public interface ILibraryMissingRecordComparisonService
{
    Task<LibraryMissingRecordComparisonResult> CompareAsync(
        LibraryMissingRecordComparisonRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Reads the current comic volume graph for a comparison proposal. The store
/// performs the same physical/database checks again inside its commit transaction.
/// </summary>
public interface ILibraryMissingRecordComicVolumeProbe
{
    Task<bool> IsReassociationEligibleAsync(
        Guid assetId,
        MediaKind mediaKind,
        string actualFilename,
        long size,
        string sha256,
        CancellationToken cancellationToken);
}

public sealed record LibraryPathIdentityResult(
    bool IsDirectChild,
    string? Filename,
    string? ErrorCode,
    string? CanonicalCandidatePath = null);

/// <summary>
/// Compares a candidate's parent to the current managed Library root by
/// physical volume/file identity. A lexical drive-letter versus volume-GUID
/// difference must not reject the same directory.
/// </summary>
public interface ILibraryPathIdentityComparer
{
    ValueTask<LibraryPathIdentityResult> CompareDirectChildAsync(
        string libraryDirectory,
        string candidatePath,
        CancellationToken cancellationToken);
}

public sealed record LibraryMissingRecordReassociationRequest(
    Guid OperationId,
    Guid AssetId,
    string ExpectedActualFilename,
    string ExpectedDisplayName,
    string ExpectedLibraryDirectory,
    string ExpectedRelativePath,
    string TargetRelativePath,
    long ExpectedMetadataVersion,
    long ExpectedLifecycleVersion,
    long ExpectedSize,
    string ExpectedSha256,
    string CandidatePath,
    LibraryStorageRoot ExpectedStorageRoot = LibraryStorageRoot.Library);

public enum LibraryMissingReassociationStatus
{
    Reassociated,
    Rejected,
    CommitUnknown
}

public sealed record LibraryMissingReassociationResult(
    LibraryMissingReassociationStatus Status,
    Guid OperationId,
    Guid AssetId,
    string? OldRelativePath,
    string? NewRelativePath,
    long? NewMetadataVersion,
    bool CleanupComplete,
    string? ErrorCode);

public static class LibraryMissingReassociationErrorCodes
{
    public const string InvalidRequest =
        "library.missing.reassociation.invalid_request";
    public const string AccessUnavailable =
        "library.missing.reassociation.access_unavailable";
    public const string SettingsMissing =
        "library.missing.reassociation.settings_missing";
    public const string RootChanged =
        "library.missing.reassociation.root_changed";
    public const string RecordMissing =
        "library.missing.reassociation.record_missing";
    public const string VersionConflict =
        "library.missing.reassociation.version_conflict";
    public const string PathChanged =
        "library.missing.reassociation.path_changed";
    public const string Reappeared =
        "library.missing.reassociation.reappeared";
    public const string NotConfirmedMissing =
        "library.missing.reassociation.not_confirmed_missing";
    public const string UnsupportedRecord =
        "library.missing.reassociation.unsupported_record";
    public const string TargetOutsideRoot =
        "library.missing.reassociation.target_outside_root";
    public const string TargetNotDirectChild =
        "library.missing.reassociation.target_not_direct_child";
    public const string ExtensionMismatch =
        "library.missing.reassociation.extension_mismatch";
    public const string CandidateUnavailable =
        "library.missing.reassociation.candidate_unavailable";
    public const string CandidateChanged =
        "library.missing.reassociation.candidate_changed";
    public const string ContentMismatch =
        "library.missing.reassociation.content_mismatch";
    public const string TargetOccupied =
        "library.missing.reassociation.target_occupied";
    public const string ActiveOperation =
        "library.missing.reassociation.active_operation";
    public const string OperationConflict =
        "library.missing.reassociation.operation_conflict";
    public const string PersistenceFailed =
        "library.missing.reassociation.persistence_failed";
    public const string CommitOutcomeUnknown =
        "library.missing.reassociation.commit_outcome_unknown";
    public const string CleanupUnconfirmed =
        "library.missing.reassociation.cleanup_unconfirmed";
}

public static class LibraryMissingRemoveErrorCodes
{
    public const string InvalidRequest =
        "library.missing.remove.invalid_request";
    public const string SettingsMissing =
        "library.missing.remove.settings_missing";
    public const string RootChanged =
        "library.missing.remove.root_changed";
    public const string RecordMissing =
        "library.missing.remove.record_missing";
    public const string VersionConflict =
        "library.missing.remove.version_conflict";
    public const string PathChanged =
        "library.missing.remove.path_changed";
    public const string Reappeared =
        "library.missing.remove.reappeared";
    public const string NotConfirmedMissing =
        "library.missing.remove.not_confirmed_missing";
    public const string IngestBound =
        "library.missing.remove.ingest_bound";
    public const string ConflictBound =
        "library.missing.remove.conflict_bound";
    public const string CleanupBound =
        "library.missing.remove.cleanup_bound";
    public const string PersistenceFailed =
        "library.missing.remove.persistence_failed";
    public const string CommitOutcomeUnknown =
        "library.missing.remove.commit_outcome_unknown";
    public const string UnsupportedStorage =
        "library.missing.remove.unsupported_storage";
}

public interface ILibraryAvailabilityProbe
{
    /// <summary>
    /// Software requires a package-aware implementation that verifies its complete
    /// persisted inventory. Old probes must not turn a directory package into a file.
    /// </summary>
    ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeStorageRootAsync(string rootDirectory,
        LibraryStorageRoot root, IReadOnlyList<LibraryAvailabilityEntry> entries, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entries);
        if (root == LibraryStorageRoot.Library && entries.All(entry => entry.StorageRoot == root
            && (entry.Kind is LibraryAssetEntryKind.File or LibraryAssetEntryKind.ImageDirectory)))
            return ProbeAsync(rootDirectory, entries, cancellationToken);
        return ValueTask.FromResult<IReadOnlyList<LibraryAssetAvailability>>(
            entries.Select(_ => LibraryAssetAvailability.Unknown).ToArray());
    }

    ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
        string libraryDirectory,
        IReadOnlyList<string> relativePaths,
        CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<LibraryAssetAvailability>>
        ProbeAsync(
            string libraryDirectory,
            IReadOnlyList<LibraryAvailabilityEntry> entries,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return ProbeAsync(
            libraryDirectory,
            entries
                .Select(entry => entry.RelativePath)
                .ToArray(),
            cancellationToken);
    }
}

public interface ILibraryMissingRecordStore
{
    Task<LibraryRemoveMissingResult> RemoveAsync(
        LibraryRemoveMissingRequest request,
        CancellationToken cancellationToken);
}

public interface ILibraryMissingRecordService
{
    Task<LibraryMissingRecordListDto> SearchAsync(
        LibraryMissingRecordQuery query,
        CancellationToken cancellationToken);

    Task<LibraryRemoveMissingResult> RemoveAsync(
        LibraryRemoveMissingRequest request,
        CancellationToken cancellationToken);
}

public interface ILibraryMissingRecordReassociationStore
{
    Task<LibraryMissingReassociationResult> ReassociateAsync(
        LibraryMissingRecordReassociationRequest request,
        CancellationToken cancellationToken);
}

public interface ILibraryMissingRecordReassociationService
{
    Task<LibraryMissingReassociationResult> ReassociateAsync(
        LibraryMissingRecordReassociationRequest request,
        CancellationToken cancellationToken);
}
