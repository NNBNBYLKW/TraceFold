namespace TraceFold.Media.Application.Backup;

public static class UserDataRestorePathRebaseErrorCode
{
    public const string SchemaUnknown =
        "restore.rebase_schema_unknown";
    public const string SettingsInvalid =
        "restore.rebase_settings_invalid";
    public const string RootInvalid =
        "restore.rebase_root_invalid";
    public const string ActiveSourceUnmapped =
        "restore.rebase_active_source_unmapped";
    public const string Transaction =
        "restore.rebase_transaction";
}

public sealed record UserDataRestoreManagedRoot(
    string Role,
    string? PriorPath,
    string TargetPath);

public sealed record UserDataRestorePathRebaseResult(
    int RebasedSourceFileCount,
    int RebasedActiveSourceFileCount,
    int MissingActiveSourceFileCount,
    int RebasedProcessingPlanInputCount);

public interface IUserDataRestorePathRebaser
{
    Task ValidateAsync(
        string stagedDatabasePath,
        CancellationToken cancellationToken);

    Task<UserDataRestorePathRebaseResult> RebaseAsync(
        string stagedDatabasePath,
        IReadOnlyList<UserDataRestoreManagedRoot> roots,
        IReadOnlySet<string> availableOriginalIdentities,
        CancellationToken cancellationToken);
}
