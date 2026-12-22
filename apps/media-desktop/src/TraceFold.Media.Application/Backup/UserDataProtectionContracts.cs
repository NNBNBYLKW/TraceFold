using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

public enum UserDataBackupIntent
{
    MetadataOnly,
    SelectedOriginals
}

public static class UserDataBackupOriginalCandidateLimits
{
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 200;
    public const int MaximumSelectedAssets = 10_000;
    public const int MaximumSearchLength = 256;
}

public static class UserDataBackupOriginalRootKey
{
    public const string Library = "library";
}

public sealed record UserDataBackupOriginalCandidateRequest(
    string? SearchText,
    LibraryMediaFilter Media,
    int Offset = 0,
    int PageSize = UserDataBackupOriginalCandidateLimits.DefaultPageSize);

public sealed record UserDataBackupOriginalCandidate(
    Guid AssetId,
    string ActualFilename,
    string DisplayName,
    MediaKind MediaKind,
    long ByteLength,
    long MetadataVersion);

public sealed record UserDataBackupOriginalCandidatePage(
    IReadOnlyList<UserDataBackupOriginalCandidate> Items,
    long TotalCount,
    int? NextOffset);

public sealed record UserDataBackupOriginalSelectionResolution(
    IReadOnlyList<UserDataBackupOriginalSelection> Selections,
    IReadOnlyList<Guid> MissingAssetIds);

public interface IUserDataBackupOriginalCandidateStore
{
    Task<UserDataBackupOriginalCandidatePage> SearchAsync(
        UserDataBackupOriginalCandidateRequest request,
        CancellationToken cancellationToken);

    Task<UserDataBackupOriginalSelectionResolution> ResolveAsync(
        IReadOnlyList<Guid> assetIds,
        CancellationToken cancellationToken);
}

public sealed record UserDataProtectionSourceContext
{
    public UserDataProtectionSourceContext(
        string sourceDataRoot,
        string sourceDatabasePath,
        UserDataBackupSourceSpaceState sourceSpaceState,
        string? sourceSpaceId,
        string productVersion,
        string restoreStagingParentDirectory)
    {
        SourceDataRoot = UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
            sourceDataRoot,
            nameof(sourceDataRoot));
        SourceDatabasePath = UserDataBackupOwnedPathPolicy.RequireContainedFile(
            SourceDataRoot,
            sourceDatabasePath,
            nameof(sourceDatabasePath));
        if (!Enum.IsDefined(sourceSpaceState))
        {
            throw new ArgumentOutOfRangeException(
                nameof(sourceSpaceState),
                sourceSpaceState,
                "The source space state is unknown.");
        }

        Guid? parsedAssignedSpaceId = null;
        if (sourceSpaceState == UserDataBackupSourceSpaceState.LegacyUnassigned)
        {
            if (sourceSpaceId is not null)
            {
                throw new ArgumentException(
                    "A legacy source cannot carry a SpaceId.",
                    nameof(sourceSpaceId));
            }
        }
        else if (!Guid.TryParse(sourceSpaceId, out Guid parsedSpaceId)
                 || parsedSpaceId == Guid.Empty)
        {
            throw new ArgumentException(
                "An assigned source requires a non-empty SpaceId.",
                nameof(sourceSpaceId));
        }
        else
        {
            parsedAssignedSpaceId = parsedSpaceId;
        }

        if (string.IsNullOrWhiteSpace(productVersion))
        {
            throw new ArgumentException(
                "The current product version is required.",
                nameof(productVersion));
        }

        string stagingParent =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                restoreStagingParentDirectory,
                nameof(restoreStagingParentDirectory));
        if (UserDataBackupOwnedPathPolicy.IsWithin(SourceDataRoot, stagingParent))
        {
            throw new ArgumentException(
                "Restore staging must be outside the current source data root.",
                nameof(restoreStagingParentDirectory));
        }

        SourceSpaceState = sourceSpaceState;
        SourceSpaceId = sourceSpaceState == UserDataBackupSourceSpaceState.Assigned
            ? parsedAssignedSpaceId!.Value.ToString("D")
            : null;
        ProductVersion = productVersion;
        RestoreStagingParentDirectory = stagingParent;
    }

    public string SourceDataRoot { get; }

    public string SourceDatabasePath { get; }

    public UserDataBackupSourceSpaceState SourceSpaceState { get; }

    public string? SourceSpaceId { get; }

    public string ProductVersion { get; }

    public string RestoreStagingParentDirectory { get; }

    public static UserDataProtectionSourceContext ForManagedSpace(
        SpaceContext space,
        string productVersion,
        string restoreStagingParentDirectory)
    {
        ArgumentNullException.ThrowIfNull(space);
        string dataRoot = space.DataRoot.CanonicalPath;
        string databasePath = Path.Combine(
            dataRoot,
            SpaceDescriptorContract.DatabaseRelativePath.Replace(
                '/',
                Path.DirectorySeparatorChar));
        return new UserDataProtectionSourceContext(
            dataRoot,
            databasePath,
            UserDataBackupSourceSpaceState.Assigned,
            space.SpaceId.ToString(),
            productVersion,
            restoreStagingParentDirectory);
    }

    public static UserDataProtectionSourceContext ForLegacy(
        AppDataPaths paths,
        string productVersion,
        string restoreStagingParentDirectory)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new UserDataProtectionSourceContext(
            paths.RootDirectory,
            paths.DatabasePath,
            UserDataBackupSourceSpaceState.LegacyUnassigned,
            null,
            productVersion,
            restoreStagingParentDirectory);
    }
}

public interface IUserDataProtectionContextAccessor
{
    UserDataProtectionSourceContext GetRequiredContext();
}

public sealed record UserDataProtectionBackupRequest(
    string DestinationParentDirectory,
    string BackupDirectoryName,
    UserDataBackupIntent Intent = UserDataBackupIntent.MetadataOnly,
    IReadOnlyList<Guid>? SelectedAssetIds = null);

public static class UserDataProtectionRestoreErrorCode
{
    public const string ConfirmationRequired =
        "restore.confirmation_required";
    public const string ReviewIdentityMismatch =
        "restore.review_identity_mismatch";
    public const string TargetConfirmationMismatch =
        "restore.target_confirmation_mismatch";
    public const string CurrentContextChanged =
        "restore.current_context_changed";
    public const string ReviewedSourceChanged =
        "restore.reviewed_source_changed";
    public const string AppliedStateInvalid =
        "restore.applied_state_invalid";
    public const string OperationSessionUnavailable =
        "restore.operation_session_unavailable";
    public const string OperationCreateFailed =
        "restore.operation_create_failed";
    public const string OperationTicketConsumed =
        "restore.operation_ticket_consumed";
    public const string OperationCleanupFailed =
        "restore.operation_cleanup_failed";
    public const string Cancelled =
        "restore.cancelled";
}

public sealed record UserDataProtectionRestorePreviewRequest(
    string BackupManifestPath,
    string TargetParentDirectory,
    string TargetDirectoryName,
    string NewSpaceDisplayName,
    UserDataRestoreNewSpaceCreationMode CreationMode);

public sealed record UserDataProtectionRestoreTarget(
    string ParentDirectory,
    string DirectoryName,
    string NewSpaceDisplayName,
    UserDataRestoreNewSpaceCreationMode CreationMode);

public sealed record UserDataProtectionRestoreSourceIdentity(
    string SourceDataRoot,
    string SourceDatabasePath,
    UserDataBackupSourceSpaceState SourceSpaceState,
    string? SourceSpaceId,
    string ProductVersion,
    string BindingSha256);

public sealed record UserDataProtectionRestoreStageIdentity(
    Guid BackupId,
    string SourceManifestSha256,
    string ManifestBindingSha256,
    string StagingDirectory,
    string StagedDatabaseSha256,
    long StagedDatabaseByteLength,
    string SanitizationState,
    bool RequiresReconfirmation,
    string BindingSha256);

public sealed record UserDataProtectionRestoreWarning(
    string Code,
    string Severity,
    string Message);

public sealed record UserDataProtectionRestoreCleanupFailure(
    string Code,
    string Phase,
    string Message,
    string ExceptionType);

public static class UserDataProtectionRestoreCancellation
{
    private const string FailureDataKey =
        "TraceFold.Media.UserDataProtection.RestoreFailure";

    public static bool TryGetFailure(
        OperationCanceledException exception,
        out UserDataProtectionRestoreFailure? failure)
    {
        ArgumentNullException.ThrowIfNull(exception);
        failure = exception.Data[FailureDataKey]
            as UserDataProtectionRestoreFailure;
        return failure is not null;
    }

    public static void AttachFailure(
        OperationCanceledException exception,
        UserDataProtectionRestoreFailure failure)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(failure);
        exception.Data[FailureDataKey] = failure;
    }
}

public sealed record UserDataProtectionRestoreConfirmation(
    string ReviewId,
    string ReviewFingerprint,
    UserDataProtectionRestoreTarget Target,
    bool ConfirmRestore);

public sealed class UserDataProtectionRestoreReview
{
    internal UserDataProtectionRestoreReview(
        string reviewId,
        string reviewFingerprint,
        UserDataBackupInspection inspection,
        UserDataRestorePreparedNewSpace prepared,
        UserDataProtectionSourceContext sourceContext,
        UserDataProtectionRestoreSourceIdentity source,
        UserDataProtectionRestoreStageIdentity stage,
        UserDataProtectionRestoreTarget target,
        UserDataProtectionRestoreWarning[] warnings,
        IUserDataProtectionRestoreOperation operation)
    {
        ReviewId = reviewId;
        ReviewFingerprint = reviewFingerprint;
        Inspection = inspection;
        Prepared = prepared;
        SourceContext = sourceContext;
        Source = source;
        Stage = stage;
        Target = target;
        Warnings = warnings;
        Operation = operation;
    }

    public string ReviewId { get; }

    public string ReviewFingerprint { get; }

    public UserDataBackupInspection Inspection { get; }

    public UserDataRestorePreview Preview => Prepared.Preview;

    public UserDataProtectionRestoreSourceIdentity Source { get; }

    public UserDataProtectionRestoreStageIdentity Stage { get; }

    public UserDataProtectionRestoreTarget Target { get; }

    public UserDataProtectionRestoreWarning[] Warnings { get; }

    public int ReconfirmationCount => Prepared.Reconfirmations.Length;

    public int OriginalIssueCount => Prepared.OriginalIssues.Length;

    public string OriginalCompleteness => Prepared.OriginalCompleteness;

    internal UserDataRestorePreparedNewSpace Prepared { get; }

    internal UserDataProtectionSourceContext SourceContext { get; }

    internal IUserDataProtectionRestoreOperation Operation { get; }

    public UserDataProtectionRestoreConfirmation CreateConfirmation(
        bool confirmRestore) =>
        new(
            ReviewId,
            ReviewFingerprint,
            Target,
            confirmRestore);
}

public sealed record UserDataProtectionRestoreResult(
    UserDataProtectionRestoreReview Review,
    UserDataBackupInspection Inspection,
    UserDataRestorePreview Preview,
    UserDataRestoreAppliedNewSpace Applied,
    UserDataProtectionRestoreWarning[] Warnings)
{
    public string State => Applied.State;

    public SpaceId SpaceId => Applied.SpaceId;
}

public sealed record UserDataProtectionRestoreFailure(
    string Code,
    string Phase,
    string Message,
    Guid? BackupId,
    string? StagingDirectory,
    string? RegistrationState,
    SpaceId? SpaceId,
    IReadOnlyList<string> KnownOwnedPaths,
    UserDataRestorePreview? Preview,
    UserDataProtectionRestoreReview? Review = null,
    UserDataRestoreAppliedNewSpace? Applied = null,
    UserDataProtectionRestoreCleanupFailure? CleanupFailure = null,
    SpacesFailureFacts? SpacesFailureFacts = null);

public sealed class UserDataProtectionRestoreException : InvalidOperationException
{
    public UserDataProtectionRestoreException(
        UserDataProtectionRestoreFailure failure,
        Exception innerException)
        : base(
            $"restore.workflow_failed:{failure.Phase}:{failure.Code}",
            innerException)
    {
        Failure = failure;
    }

    public UserDataProtectionRestoreFailure Failure { get; }
}

public sealed class UserDataProtectionRestoreOperationException(
    string code,
    string phase,
    bool? reservationCommitted,
    bool? promotionCommitted,
    IEnumerable<string> knownOwnedPaths,
    Exception innerException,
    SpacesFailureFacts? failureFacts = null)
    : InvalidOperationException($"{code}:{phase}", innerException)
{
    public string Code { get; } = code;

    public string Phase { get; } = phase;

    public bool? ReservationCommitted { get; } = reservationCommitted;

    public bool? PromotionCommitted { get; } = promotionCommitted;

    public IReadOnlyList<string> KnownOwnedPaths { get; } =
        Array.AsReadOnly(knownOwnedPaths.ToArray());

    public SpacesFailureFacts FailureFacts { get; } =
        failureFacts ?? SpacesFailureFacts.Unknown(innerException);
}

public interface IUserDataProtectionService
{
    Task<UserDataBackupOriginalCandidatePage> SearchOriginalCandidatesAsync(
        UserDataBackupOriginalCandidateRequest request,
        CancellationToken cancellationToken);

    Task<UserDataBackupCreationResult> CreateBackupAsync(
        UserDataProtectionBackupRequest request,
        CancellationToken cancellationToken);

    Task<UserDataBackupInspection> InspectBackupAsync(
        string backupManifestPath,
        CancellationToken cancellationToken);

    Task<UserDataProtectionRestoreReview> PrepareRestoreToNewSpaceAsync(
        UserDataProtectionRestorePreviewRequest request,
        CancellationToken cancellationToken);

    Task<UserDataProtectionRestoreResult> ApplyReviewedRestoreToNewSpaceAsync(
        UserDataProtectionRestoreReview review,
        UserDataProtectionRestoreConfirmation confirmation,
        CancellationToken cancellationToken);

    Task<UserDataProtectionRestoreCleanupFailure?>
        CancelRestoreToNewSpaceAsync(
            UserDataProtectionRestoreReview review,
            CancellationToken cancellationToken);
}

