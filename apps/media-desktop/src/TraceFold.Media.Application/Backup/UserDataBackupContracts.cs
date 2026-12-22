namespace TraceFold.Media.Application.Backup;

public static class UserDataBackupSchema
{
    public const string Name = "tracefold-user-data-backup";
    public const int LegacyVersion = 2;
    public const int Version = 3;
}

public static class UserDataBackupCompleteness
{
    public const string CompletePersistentMetadata =
        "complete-persistent-metadata";
    public const string PartialPersistentMetadata =
        "partial-persistent-metadata";
    public const string CompleteWithOriginals = "complete-with-originals";
    public const string PartialWithOriginals = "partial-with-originals";
}

public static class UserDataBackupRootState
{
    public const string Available = "available";
    public const string Missing = "missing";
    public const string Unreadable = "unreadable";
    public const string ReparsePoint = "reparse-point";
    public const string Unknown = "unknown";
    public const string NotConfigured = "not-configured";
}

public enum UserDataBackupSourceSpaceState
{
    LegacyUnassigned,
    Assigned
}

public sealed record UserDataBackupRootReference(
    string RootKey,
    string Path);

public sealed record UserDataBackupCreateRequest(
    string SourceDatabasePath,
    string SourceDataRoot,
    string DestinationParentDirectory,
    string BackupDirectoryName,
    UserDataBackupSourceSpaceState SourceSpaceState,
    string? SourceSpaceId,
    string ProductVersion,
    IReadOnlyList<UserDataBackupRootReference> AdditionalRoots,
    bool IncludeOriginals = false,
    IReadOnlyList<UserDataBackupOriginalSelection>? OriginalSelections = null);

public sealed record UserDataBackupCreationResult(
    string BackupDirectory,
    string ManifestPath,
    string ManifestChecksumPath,
    string ManifestSha256,
    UserDataBackupManifest Manifest);

public sealed record UserDataBackupInspection(
    string BackupDirectory,
    string ManifestPath,
    string ManifestChecksumPath,
    string ManifestSha256,
    UserDataBackupManifest Manifest,
    string DatabasePath,
    UserDataBackupDatabaseManifest Database,
    UserDataBackupCheckResult[] Checks);

public interface IUserDataBackupService
{
    Task<UserDataBackupCreationResult> CreateAsync(
        UserDataBackupCreateRequest request,
        CancellationToken cancellationToken);

    Task<UserDataBackupInspection> InspectAsync(
        string backupManifestPath,
        CancellationToken cancellationToken);
}

public sealed class UserDataBackupException : InvalidOperationException
{
    public UserDataBackupException(string code)
        : base(code)
    {
        Code = code;
    }

    public UserDataBackupException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public UserDataBackupException(
        string code,
        string message,
        Exception innerException)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}
