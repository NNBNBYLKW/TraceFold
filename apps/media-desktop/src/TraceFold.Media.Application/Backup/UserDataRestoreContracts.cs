namespace TraceFold.Media.Application.Backup;

public static class UserDataRestoreStageState
{
    public const string PreviewReady = "preview-ready";
}

public sealed record UserDataRestoreStageRequest(
    string BackupManifestPath,
    string StagingParentDirectory,
    string StagingDirectoryName);

public sealed record UserDataRestorePreview(
    string State,
    string StagingDirectory,
    string StagedManifestPath,
    string StagedManifestChecksumPath,
    string StagedDatabasePath,
    string SourceDatabaseSha256,
    long SourceDatabaseByteLength,
    string StagedDatabaseSha256,
    long StagedDatabaseByteLength,
    UserDataBackupManifest Manifest,
    UserDataBackupCheckResult[] Checks,
    bool RequiresSanitization,
    bool ApplyBlocked,
    string SanitizationDetails,
    UserDataRestoreDurableMember[] DurableMembers,
    string ManagedSpaceRoot,
    string SanitizationState,
    bool RequiresReconfirmation,
    UserDataRestoreSanitizationResult Sanitization);

public sealed record UserDataRestoreDurableMember(
    string Role,
    string StoredRelativePath,
    string RestoreRelativePath,
    string StagedPath,
    long ByteLength,
    string Sha256);

public interface IUserDataRestoreStager
{
    Task<UserDataRestorePreview> StageAsync(
        UserDataRestoreStageRequest request,
        CancellationToken cancellationToken);
}
