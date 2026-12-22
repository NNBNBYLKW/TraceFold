using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

public static class UserDataProtectionBackupErrorCode
{
    public const string OperationSessionUnavailable =
        "backup.operation_session_unavailable";
    public const string OperationCreateFailed =
        "backup.operation_create_failed";
    public const string OperationReleaseFailed =
        "backup.operation_release_failed";
    public const string Cancelled = "backup.cancelled";
    public const string WorkflowUnhandled = "backup.workflow_unhandled";
}

/// <summary>
/// Acquires a fresh backup destination root from the current live managed or
/// legacy writer session. The selected parent is only an admission input and is
/// never adopted as an owned root.
/// </summary>
public interface IUserDataProtectionBackupOperationFactory
{
    ValueTask<IUserDataProtectionBackupOperation> AcquireAsync(
        string existingDestinationParent,
        CancellationToken cancellationToken);
}

/// <summary>
/// Retains the session-owned outer backup root through partial creation,
/// validation and publication. Closing releases the writer use but never
/// deletes the outer root or its successful/failure contents. Production
/// factories also retain the admitted parent and both physical snapshots so the
/// service can verify a direct child without comparing drive-letter and
/// volume-GUID aliases as text.
/// </summary>
public interface IUserDataProtectionBackupOperation : IDisposable
{
    Guid OperationId { get; }

    string OuterRootDirectory { get; }

    string? SelectedParentDirectory => null;

    RootIdentitySnapshot? SelectedParentIdentity => null;

    RootIdentitySnapshot? OuterRootIdentity => null;

    UserDataProtectionBackupCleanupFailure? Close();
}

public sealed record UserDataProtectionBackupCleanupFailure(
    string Code,
    string Phase,
    string Message,
    string ExceptionType,
    Exception? PrimaryFailure = null);

public sealed record UserDataBackupWriteFailure(
    string Phase,
    Guid BackupId,
    string OuterRootDirectory,
    string StagingDirectory,
    string FinalDirectory,
    bool StagingDirectoryCreated,
    bool FinalPublished);

public static class UserDataBackupWriteFailureData
{
    private const string FailureDataKey =
        "TraceFold.Media.UserDataBackup.WriteFailure";

    public static bool TryGet(
        Exception exception,
        out UserDataBackupWriteFailure? failure)
    {
        ArgumentNullException.ThrowIfNull(exception);
        failure = exception.Data[FailureDataKey]
            as UserDataBackupWriteFailure;
        return failure is not null;
    }

    public static void Attach(
        Exception exception,
        UserDataBackupWriteFailure failure)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(failure);
        exception.Data[FailureDataKey] = failure;
    }
}

public sealed record UserDataProtectionBackupFailure(
    string Code,
    string Phase,
    string Message,
    Guid? OperationId,
    string? OuterRootDirectory,
    bool? ReservationCommitted,
    bool? PromotionCommitted,
    bool? OperationReleased,
    IReadOnlyList<string> KnownOwnedPaths,
    Exception? PrimaryFailure,
    UserDataBackupCreationResult? CreatedBackup = null,
    UserDataBackupWriteFailure? WriteFailure = null,
    UserDataProtectionBackupCleanupFailure? CleanupFailure = null,
    SpacesFailureFacts? SpacesFailureFacts = null);

public sealed class UserDataProtectionBackupException
    : InvalidOperationException
{
    public UserDataProtectionBackupException(
        UserDataProtectionBackupFailure failure,
        Exception? innerException = null)
        : base(
            $"backup.workflow_failed:{failure.Phase}:{failure.Code}",
            innerException)
    {
        Failure = failure
            ?? throw new ArgumentNullException(nameof(failure));
    }

    public UserDataProtectionBackupFailure Failure { get; }
}

public static class UserDataProtectionBackupCancellation
{
    private const string FailureDataKey =
        "TraceFold.Media.UserDataProtection.BackupFailure";

    public static bool TryGetFailure(
        OperationCanceledException exception,
        out UserDataProtectionBackupFailure? failure)
    {
        ArgumentNullException.ThrowIfNull(exception);
        failure = exception.Data[FailureDataKey]
            as UserDataProtectionBackupFailure;
        return failure is not null;
    }

    public static void AttachFailure(
        OperationCanceledException exception,
        UserDataProtectionBackupFailure failure)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(failure);
        exception.Data[FailureDataKey] = failure;
    }
}
