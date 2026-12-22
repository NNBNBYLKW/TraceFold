namespace TraceFold.Media.Application.Backup;

public static class UserDataRestoreSanitizationState
{
    public const string Sanitized = "sanitized";
    public const string SanitizedNeedsReconfirmation =
        "sanitized-needs-reconfirmation";
}

public static class UserDataRestoreSanitizationErrorCode
{
    public const string SchemaUnknown =
        "restore.sanitization_schema_unknown";
    public const string StateUnknown =
        "restore.sanitization_state_unknown";
    public const string SettingsInvalid =
        "restore.sanitization_settings_invalid";
    public const string RootInvalid =
        "restore.sanitization_root_invalid";
    public const string Transaction =
        "restore.sanitization_transaction";
    public const string Neutralization =
        "restore.sanitization_not_neutralized";
}

public static class UserDataRestoreReconfirmationKind
{
    public const string ProcessingItem = "processing-item";
    public const string IngestOperation = "ingest-operation";
    public const string ConflictCase = "conflict-case";
}

public static class UserDataRestoreReconfirmationMarker
{
    public const string Processing =
        "restore.reconfirmation_required.processing";
    public const string Ingest =
        "restore.reconfirmation_required.ingest";
    public const string Conflict =
        "restore.reconfirmation_required.conflict";
    public const string RecoveryRetryRejected =
        "recovery.restore_reconfirmation_required";

    public static bool IsProcessing(string? errorCode) =>
        StringComparer.Ordinal.Equals(errorCode, Processing);

    public static bool IsIngest(string? errorCode) =>
        StringComparer.Ordinal.Equals(errorCode, Ingest);
}

public sealed record UserDataRestoreReconfirmation(
    string Kind,
    Guid EntityId,
    string PriorState,
    string? PriorErrorCode,
    string? PriorRecoveryBlockedFromStage);

public sealed record UserDataRestoreRootRebinding(
    string RootKey,
    string PriorPath,
    string RebasedPath);

public sealed record UserDataRestoreSanitizationResult(
    string State,
    bool ManagedRootsRebased,
    bool AutomaticScanDisabled,
    bool PageRefreshDisabled,
    int InterruptedProcessingJobCount,
    int BlockedIngestOperationCount,
    int SuspendedCleanupCount,
    int InvalidatedConflictCaseCount,
    UserDataRestoreRootRebinding[] RootRebindings,
    UserDataRestoreReconfirmation[] RequiresReconfirmation);

public interface IUserDataRestoreSanitizer
{
    Task<UserDataRestoreSanitizationResult> SanitizeAsync(
        string stagedDatabasePath,
        string managedSpaceRoot,
        CancellationToken cancellationToken);
}
