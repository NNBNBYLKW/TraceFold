using System.Collections.ObjectModel;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

public static class UserDataRestoreNewSpaceState
{
    public const string Prepared = "prepared";
    public const string Applied = "applied";
}

public enum UserDataRestoreNewSpaceCreationMode
{
    CreateInExistingNamespace,
    BootstrapNamespaceAndCreate
}

public static class UserDataRestoreNewSpaceErrorCode
{
    public const string PreviewInvalid =
        "restore.newspace_preview_invalid";
    public const string DestinationInvalid =
        "restore.newspace_destination_invalid";
    public const string DescriptorInvalid =
        "restore.newspace_descriptor_invalid";
    public const string SourceDescriptorInvalid =
        "restore.newspace_source_descriptor_invalid";
    public const string SourceMemberInvalid =
        "restore.newspace_source_member_invalid";
    public const string OriginalRootUnsupported =
        "restore.newspace_original_root_unsupported";
    public const string SourceChanged =
        "restore.newspace_source_changed";
    public const string ApplyFailed =
        "restore.newspace_apply_failed";
    public const string CompleteInitializationFailed =
        "restore.newspace_complete_initialization_failed";
    public const string CleanupFailed =
        "restore.newspace_cleanup_failed";
}

/// <summary>
/// DescriptorTemplate supplies only validated descriptor format and display name.
/// The managed-space creator mints the target SpaceId and returns authoritative
/// target identity through the initializer lease.
/// </summary>
public sealed record UserDataRestoreNewSpaceRequest(
    UserDataRestorePreview Preview,
    SpaceDescriptor DescriptorTemplate,
    string ParentDirectory,
    string DirectoryName,
    UserDataRestoreNewSpaceCreationMode CreationMode);

public sealed record UserDataRestoreSourceDescriptorProvenance(
    string StagedPath,
    long ByteLength,
    string Sha256,
    string SourceSpaceId);

public sealed record UserDataRestoreRawPreferencesCopy(
    string SourcePath,
    string TargetRelativePath,
    long ByteLength,
    string Sha256,
    string ManifestState,
    string ManifestValidity);

public sealed record UserDataRestoreOriginalCopy(
    string RootKey,
    string RelativePath,
    string SourcePath,
    string TargetRelativePath,
    long ByteLength,
    string Sha256);

public sealed record UserDataRestorePriorRoot(
    string Role,
    string? PriorPath);

public sealed record UserDataRestorePreparedNewSpace(
    string State,
    UserDataRestorePreview Preview,
    SpaceDescriptor DescriptorTemplate,
    string ParentDirectory,
    string DirectoryName,
    UserDataRestoreNewSpaceCreationMode CreationMode,
    string StagedDatabasePath,
    string StagedDatabaseSha256,
    long StagedDatabaseByteLength,
    UserDataRestoreSourceDescriptorProvenance? SourceDescriptor,
    UserDataRestoreRawPreferencesCopy? UiPreferences,
    UserDataRestoreOriginalCopy[] Originals,
    UserDataBackupOriginalIssue[] OriginalIssues,
    string OriginalCompleteness,
    UserDataRestorePriorRoot[] PriorRoots,
    UserDataRestoreReconfirmation[] Reconfirmations);

public sealed record UserDataRestoreAppliedNewSpace(
    string State,
    Guid BackupId,
    SpaceId SpaceId,
    string DataRoot,
    string DescriptorSha256,
    string DatabasePath,
    string DatabaseSha256,
    long DatabaseByteLength,
    UserDataRestoreManagedRoot[] ManagedRoots,
    UserDataRestorePathRebaseResult PathRebase,
    UserDataRestoreSourceDescriptorProvenance? SourceDescriptor,
    UserDataRestoreRawPreferencesCopy? UiPreferences,
    UserDataRestoreOriginalCopy[] Originals,
    UserDataBackupOriginalIssue[] OriginalIssues,
    string OriginalCompleteness,
    UserDataRestoreReconfirmation[] Reconfirmations)
{
    public int OriginalCopyCount => Originals.Length;
}

public interface IUserDataRestoreNewSpacePreparer
{
    Task<UserDataRestorePreparedNewSpace> PrepareAsync(
        UserDataRestoreNewSpaceRequest request,
        CancellationToken cancellationToken);

    Task<UserDataRestoreAppliedNewSpace> ApplyNewAsync(
        UserDataRestorePreparedNewSpace prepared,
        CancellationToken cancellationToken);
}

public sealed class UserDataRestoreNewSpaceApplyException(
    string code,
    string phase,
    string registrationState,
    SpaceId? spaceId,
    IEnumerable<string> knownOwnedPaths,
    Exception innerException,
    UserDataRestoreAppliedNewSpace? applied = null,
    Exception? cleanupException = null,
    SpacesFailureFacts? failureFacts = null)
    : InvalidOperationException(
        $"{code}:{phase}",
        innerException), ISpacesFailureFacts
{
    public string Code { get; } = code;

    public string Phase { get; } = phase;

    public string RegistrationState { get; } = registrationState;

    public SpaceId? SpaceId { get; } = spaceId;

    public ReadOnlyCollection<string> KnownOwnedPaths { get; } =
        Array.AsReadOnly(knownOwnedPaths.ToArray());

    public UserDataRestoreAppliedNewSpace? Applied { get; } = applied;

    public Exception? CleanupException { get; } = cleanupException;

    public SpacesFailureFacts FailureFacts { get; } =
        failureFacts
        ?? (SpacesFailureFacts.TryRead(
                innerException,
                out SpacesFailureFacts? known)
            ? known
            : SpacesFailureFacts.Unknown(innerException));
}
