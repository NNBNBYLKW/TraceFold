using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class UserDataRestoreNewSpacePreparer(
    IManagedSpaceCreator creator,
    SqliteStagedBackupValidator? validator = null,
    IUserDataRestorePathRebaser? pathRebaser = null,
    IRootIdentityProbe? rootIdentityProbe = null)
    : IUserDataRestoreNewSpacePreparer
{
    private const string RegistrationCommitted = "committed";
    private const string RegistrationNotCommitted = "not-committed";
    private const string RegistrationUnknown = "unknown";

    private readonly IManagedSpaceCreator _creator = creator
        ?? throw new ArgumentNullException(nameof(creator));
    private readonly SqliteStagedBackupValidator _validator =
        validator ?? new SqliteStagedBackupValidator();
    private readonly IUserDataRestorePathRebaser _pathRebaser =
        pathRebaser ?? new SqliteUserDataRestorePathRebaser();
    private readonly IRootIdentityProbe _rootIdentityProbe =
        rootIdentityProbe ?? new Win32RootIdentityResolver();

    public async Task<UserDataRestorePreparedNewSpace> PrepareAsync(
        UserDataRestoreNewSpaceRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Preview);
        ArgumentNullException.ThrowIfNull(request.DescriptorTemplate);
        cancellationToken.ThrowIfCancellationRequested();

        string parent = RequireParent(request.ParentDirectory);
        RequireLeaf(request.DirectoryName);
        RequireCreationMode(request.CreationMode);
        RequirePreview(request.Preview);
        RequireDestinationBoundary(
            request.Preview.StagingDirectory,
            parent,
            request.DirectoryName,
            UserDataRestoreNewSpaceErrorCode.DestinationInvalid);

        VerifyDescriptorTemplate(request.DescriptorTemplate);

        string stagedDatabasePath = RequireStagedFile(
            request.Preview.StagingDirectory,
            request.Preview.StagedDatabasePath,
            request.Preview.StagedDatabaseByteLength,
            request.Preview.StagedDatabaseSha256);
        await VerifyFileHashAsync(
            stagedDatabasePath,
            request.Preview.StagedDatabaseByteLength,
            request.Preview.StagedDatabaseSha256,
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
            cancellationToken);
        await _pathRebaser.ValidateAsync(
            stagedDatabasePath,
            cancellationToken);
        VerifyManifestBytes(
            request.Preview.StagingDirectory,
            request.Preview.StagedManifestPath,
            request.Preview.Manifest);

        UserDataRestoreSourceDescriptorProvenance? sourceDescriptor =
            await CaptureSourceDescriptorAsync(
                request.Preview,
                cancellationToken);
        UserDataRestoreRawPreferencesCopy? preferences =
            await CaptureUiPreferencesAsync(
                request.Preview,
                cancellationToken);
        UserDataRestoreOriginalCopy[] originals =
            await CaptureOriginalsAsync(
                request.Preview,
                cancellationToken);
        UserDataRestorePriorRoot[] priorRoots =
            CapturePriorRoots(request.Preview.Manifest);

        return new UserDataRestorePreparedNewSpace(
            UserDataRestoreNewSpaceState.Prepared,
            request.Preview,
            request.DescriptorTemplate,
            parent,
            request.DirectoryName,
            request.CreationMode,
            stagedDatabasePath,
            request.Preview.StagedDatabaseSha256.ToUpperInvariant(),
            request.Preview.StagedDatabaseByteLength,
            sourceDescriptor,
            preferences,
            originals,
            (request.Preview.Manifest.OriginalIssues ?? []).ToArray(),
            OriginalCompleteness(request.Preview.Manifest),
            priorRoots,
            request.Preview.Sanitization.RequiresReconfirmation.ToArray());
    }

    public async Task<UserDataRestoreAppliedNewSpace> ApplyNewAsync(
        UserDataRestorePreparedNewSpace prepared,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(prepared.Preview);
        ArgumentNullException.ThrowIfNull(prepared.DescriptorTemplate);
        cancellationToken.ThrowIfCancellationRequested();
        if (!StringComparer.Ordinal.Equals(
                prepared.State,
                UserDataRestoreNewSpaceState.Prepared))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                "The restore new-space plan is not in prepared state.");
        }

        RequirePreview(prepared.Preview);
        VerifyDescriptorTemplate(prepared.DescriptorTemplate);
        try
        {
            await VerifyPreparedBindingAsync(
                prepared,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw Failure(
                exception is UserDataBackupException backup
                    ? backup.Code
                    : UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                "pre-source-validation",
                RegistrationNotCommitted,
                null,
                [],
                exception);
        }

        var knownOwnedPaths = new List<string>();
        IRootClaimLease? lease = null;
        UserDataRestoreAppliedNewSpace? applied = null;
        Exception? primaryFailure = null;
        Exception? cleanupFailure = null;
        string phase = "create-or-register";
        try
        {
            lease = prepared.CreationMode switch
            {
                UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace =>
                    await _creator.CreateManagedAsync(
                        prepared.DescriptorTemplate,
                        prepared.ParentDirectory,
                        prepared.DirectoryName,
                        RootWriterBoundary.CooperatingManagedWritersOnly,
                        cancellationToken),
                UserDataRestoreNewSpaceCreationMode.BootstrapNamespaceAndCreate =>
                    await _creator.BootstrapAndCreateManagedAsync(
                        prepared.DescriptorTemplate,
                        prepared.ParentDirectory,
                        prepared.DirectoryName,
                        RootWriterBoundary.CooperatingManagedWritersOnly,
                        cancellationToken),
                _ => throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
                    "The new managed-space creation mode is unsupported.")
            };

            string targetRoot = lease.Context.DataRoot.CanonicalPath;
            knownOwnedPaths.Add(targetRoot);
            knownOwnedPaths.Add(
                Path.Combine(
                    targetRoot,
                    SpaceDescriptorContract.RelativeFileName));
            knownOwnedPaths.Add(
                Path.Combine(
                    targetRoot,
                    "space.initialization"));
            phase = "target-identity";
            VerifyCreatedTarget(
                lease,
                prepared.DescriptorTemplate,
                prepared.SourceDescriptor,
                prepared.Preview.StagingDirectory,
                prepared.ParentDirectory,
                prepared.DirectoryName);

            UserDataRestoreManagedRoot[] managedRoots =
                CreateManagedRoots(prepared.PriorRoots, targetRoot);
            string databasePath = RequireTargetPath(
                targetRoot,
                SpaceDescriptorContract.DatabaseRelativePath);
            phase = "database-copy";
            knownOwnedPaths.Add(databasePath);
            await CopyVerifiedAsync(
                prepared.StagedDatabasePath,
                databasePath,
                prepared.StagedDatabaseByteLength,
                prepared.StagedDatabaseSha256,
                cancellationToken);

            if (prepared.UiPreferences is not null)
            {
                phase = "preferences-copy";
                string preferencesTarget = RequireTargetPath(
                    targetRoot,
                    prepared.UiPreferences.TargetRelativePath);
                knownOwnedPaths.Add(preferencesTarget);
                await CopyVerifiedAsync(
                    prepared.UiPreferences.SourcePath,
                    preferencesTarget,
                    prepared.UiPreferences.ByteLength,
                    prepared.UiPreferences.Sha256,
                    cancellationToken);
            }

            phase = "originals-copy";
            foreach (UserDataRestoreOriginalCopy original in prepared.Originals)
            {
                string target = RequireTargetPath(
                    targetRoot,
                    original.TargetRelativePath);
                knownOwnedPaths.Add(target);
                string? parent = Path.GetDirectoryName(target);
                if (parent is not null)
                {
                    EnsureTargetDirectories(
                        targetRoot,
                        parent,
                        knownOwnedPaths);
                }

                await CopyVerifiedAsync(
                    original.SourcePath,
                    target,
                    original.ByteLength,
                    original.Sha256,
                    cancellationToken);
            }

            phase = "database-rebase";
            UserDataRestorePathRebaseResult rebase =
                await _pathRebaser.RebaseAsync(
                    databasePath,
                    managedRoots,
                    prepared.Originals
                        .Select(original =>
                            $"{ManagedRole(original.RootKey)}\u001f"
                            + UserDataBackupOriginalSelectionPolicy
                                .NormalizeRelativePath(
                                    original.RelativePath))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase),
                    cancellationToken);

            phase = "database-validate";
            StagedBackupValidation validation =
                await _validator.ValidateAsync(
                    databasePath,
                    cancellationToken);
            RejectDatabaseSidecars(databasePath);
            if (!validation.IntegrityCheck.Passed
                || !validation.ForeignKeyCheck.Passed)
            {
                throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                    "The restored database did not pass final validation.");
            }

            phase = "final-identity";
            await VerifyFinalDatabaseAsync(
                databasePath,
                targetRoot,
                prepared.Reconfirmations,
                cancellationToken);
            phase = "audio-restore-rebind";
            await AudioRestoreTargetRebinder.RebindIfPresentAsync(
                lease,
                databasePath,
                prepared.SourceDescriptor?.SourceSpaceId,
                cancellationToken);
            string databaseSha256 = await ComputeSha256Async(
                databasePath,
                cancellationToken);
            long databaseByteLength = new FileInfo(databasePath).Length;

            UserDataRestoreAppliedNewSpace candidateApplied =
                new(
                UserDataRestoreNewSpaceState.Applied,
                prepared.Preview.Manifest.BackupId,
                lease.Context.SpaceId,
                targetRoot,
                lease.Context.DescriptorSha256,
                databasePath,
                databaseSha256,
                databaseByteLength,
                managedRoots,
                rebase,
                prepared.SourceDescriptor,
                prepared.UiPreferences,
                prepared.Originals.ToArray(),
                prepared.OriginalIssues.ToArray(),
                prepared.OriginalCompleteness,
                prepared.Reconfirmations.ToArray());
            phase = "complete-initialization";
            await _creator.CompleteInitializationAsync(
                lease,
                cancellationToken);
            applied = candidateApplied;
        }
        catch (ManagedSpaceCreationException exception)
        {
            UserDataRestoreNewSpaceApplyException failure = Failure(
                UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                exception.Stage,
                RegistrationState(exception.RegistrationCommitted),
                null,
                exception.KnownOwnedPaths,
                exception,
                failureFacts: SpacesFailureFacts.TryRead(
                    exception,
                    out SpacesFailureFacts? known)
                    ? known
                    : SpacesFailureFacts.Unknown(exception));
            primaryFailure = failure;
            throw failure;
        }
        catch (OperationCanceledException exception)
        {
            primaryFailure = exception;
            UserDataProtectionRestoreCancellation.AttachFailure(
                exception,
                new UserDataProtectionRestoreFailure(
                    UserDataProtectionRestoreErrorCode.Cancelled,
                    phase,
                    exception.Message,
                    prepared.Preview.Manifest.BackupId,
                    prepared.Preview.StagingDirectory,
                    lease is null
                        ? RegistrationNotCommitted
                        : RegistrationCommitted,
                    lease?.Context.SpaceId,
                    knownOwnedPaths.ToArray(),
                    prepared.Preview,
                    SpacesFailureFacts: SpacesFailureFacts.TryRead(
                        exception,
                        out SpacesFailureFacts? facts)
                        ? facts
                        : null));
            throw;
        }
        catch (Exception exception)
        {
            UserDataRestoreNewSpaceApplyException failure = Failure(
                StringComparer.Ordinal.Equals(
                    phase,
                    "complete-initialization")
                    ? UserDataRestoreNewSpaceErrorCode
                        .CompleteInitializationFailed
                    : UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                phase,
                lease is null
                    ? RegistrationUnknown
                    : RegistrationCommitted,
                lease?.Context.SpaceId,
                knownOwnedPaths,
                exception,
                applied);
            primaryFailure = failure;
            throw failure;
        }
        finally
        {
            if (lease is not null)
            {
                try
                {
                    await lease.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure = exception;
                    if (primaryFailure is not null)
                    {
                        if (primaryFailure
                            is OperationCanceledException canceled)
                        {
                            UserDataProtectionRestoreCancellation.TryGetFailure(
                                canceled,
                                out UserDataProtectionRestoreFailure? failure);
                            UserDataProtectionRestoreCancellation.AttachFailure(
                                canceled,
                                (failure
                                    ?? new UserDataProtectionRestoreFailure(
                                        UserDataProtectionRestoreErrorCode.Cancelled,
                                        phase,
                                        canceled.Message,
                                        prepared.Preview.Manifest.BackupId,
                                        prepared.Preview.StagingDirectory,
                                        lease is null
                                            ? RegistrationNotCommitted
                                            : RegistrationCommitted,
                                        lease?.Context.SpaceId,
                                        knownOwnedPaths.ToArray(),
                                        prepared.Preview))
                                with
                                {
                                    CleanupFailure = CreateCleanupFailure(
                                        cleanupFailure)
                                });
                        }
                        else
                        {
                            UserDataRestoreNewSpaceApplyException combined =
                                PreserveCleanupFailure(
                                    primaryFailure,
                                    cleanupFailure,
                                    applied,
                                    knownOwnedPaths);
                            ExceptionDispatchInfo.Capture(combined).Throw();
                        }
                    }
                }
            }
        }

        if (cleanupFailure is not null)
        {
            throw Failure(
                UserDataRestoreNewSpaceErrorCode.CleanupFailed,
                "release-lease",
                applied is null
                    ? RegistrationUnknown
                    : RegistrationCommitted,
                applied?.SpaceId ?? lease?.Context.SpaceId,
                knownOwnedPaths,
                cleanupFailure,
                applied,
                cleanupFailure);
        }

        return applied ?? throw Failure(
            UserDataRestoreNewSpaceErrorCode.ApplyFailed,
            phase,
            RegistrationUnknown,
            lease?.Context.SpaceId,
            knownOwnedPaths,
            new InvalidOperationException(
                "The restore apply completed without an applied identity."));
    }

    private static void RequirePreview(UserDataRestorePreview preview)
    {
        bool hasReconfirmations =
            preview.Sanitization?.RequiresReconfirmation is { Length: > 0 };
        bool sanitizationStateMatches =
            preview.Sanitization is not null
            && StringComparer.Ordinal.Equals(
                preview.Sanitization.State,
                preview.SanitizationState)
            && (hasReconfirmations
                ? StringComparer.Ordinal.Equals(
                    preview.SanitizationState,
                    UserDataRestoreSanitizationState
                        .SanitizedNeedsReconfirmation)
                : StringComparer.Ordinal.Equals(
                    preview.SanitizationState,
                    UserDataRestoreSanitizationState.Sanitized));
        if (!StringComparer.Ordinal.Equals(
                preview.State,
                UserDataRestoreStageState.PreviewReady)
            || preview.RequiresSanitization
            || !sanitizationStateMatches
            || preview.RequiresReconfirmation != hasReconfirmations
            || preview.Manifest is null
            || preview.DurableMembers is null
            || preview.Sanitization is null
            || preview.Sanitization.RequiresReconfirmation is null)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                "The restore preview is not ready for new-space preparation.");
        }

        IReadOnlyList<string> errors =
            UserDataBackupManifestValidator.Validate(preview.Manifest);
        if (errors.Count != 0)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                "The restore manifest is invalid: "
                    + string.Join(',', errors));
        }

        VerifyDurableMemberBindings(preview);
    }

    private static void VerifyDurableMemberBindings(
        UserDataRestorePreview preview)
    {
        UserDataBackupDurableMember[] manifestMembers =
            preview.Manifest.DurableMembers ?? [];
        if (preview.DurableMembers.Length != manifestMembers.Length)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                "The restore durable-member projection does not match its manifest.");
        }

        var projectedRoles = new HashSet<string>(StringComparer.Ordinal);
        foreach (UserDataRestoreDurableMember member
                 in preview.DurableMembers)
        {
            if (member is null)
            {
                throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                    "A restore durable member is missing.");
            }

            UserDataBackupDurableMember? expected =
                manifestMembers.SingleOrDefault(candidate =>
                    candidate is not null
                    && StringComparer.Ordinal.Equals(
                        candidate.Role,
                        member.Role));
            if (expected is null
                || !projectedRoles.Add(member.Role)
                || !StringComparer.Ordinal.Equals(
                    member.StoredRelativePath,
                    expected.StoredRelativePath)
                || !StringComparer.Ordinal.Equals(
                    member.RestoreRelativePath,
                    expected.RestoreRelativePath)
                || member.ByteLength != expected.ByteLength
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    member.Sha256,
                    expected.Sha256))
            {
                throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                    "A restore durable member is not bound to its manifest role.");
            }
        }

        if (manifestMembers.Any(expected =>
                !projectedRoles.Contains(expected.Role)))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                "A manifest durable-member role has no exact restore projection.");
        }
    }

    private static string RequireParent(string value)
    {
        try
        {
            string parent =
                UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                    value,
                    nameof(value));
            if (!Directory.Exists(parent))
            {
                throw new ArgumentException(
                    "The destination parent does not exist.");
            }

            return parent;
        }
        catch (ArgumentException exception)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
                "The destination parent is invalid.",
                exception);
        }
    }

    private static void RequireLeaf(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 128
            || value is "." or ".."
            || value.EndsWith(' ')
            || value.EndsWith('.')
            || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || value.IndexOfAny(['/', '\\']) >= 0
            || !StringComparer.Ordinal.Equals(
                Path.GetFileName(value),
                value)
            || IsReservedDeviceName(value))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
                "The destination leaf is invalid.");
        }
    }

    private static void RequireCreationMode(
        UserDataRestoreNewSpaceCreationMode mode)
    {
        if (mode is not
            (UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace
                or UserDataRestoreNewSpaceCreationMode
                    .BootstrapNamespaceAndCreate))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
                "The new managed-space creation mode is unsupported.");
        }
    }

    private static void VerifyDescriptorTemplate(
        SpaceDescriptor descriptor)
    {
        if (!descriptor.SpaceId.IsAssigned)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DescriptorInvalid,
                "The descriptor template has no placeholder SpaceId.");
        }

    }

    private static string RequireStagedFile(
        string stagingDirectory,
        string path,
        long expectedByteLength,
        string expectedSha256)
    {
        string stagedRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                stagingDirectory,
                nameof(stagingDirectory));
        string file = RequireStagingFile(
            stagedRoot,
            path,
            nameof(path),
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
        VerifyFileIdentity(
            file,
            expectedByteLength,
            expectedSha256,
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
        return file;
    }

    private static void VerifyManifestBytes(
        string stagingDirectory,
        string manifestPath,
        UserDataBackupManifest manifest)
    {
        string stagedRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                stagingDirectory,
                nameof(stagingDirectory));
        string file = RequireStagingFile(
            stagedRoot,
            manifestPath,
            nameof(manifestPath),
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
        if (!File.Exists(file))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
                "The staged manifest is missing.");
        }

        UserDataBackupManifest staged;
        try
        {
            staged = UserDataBackupManifestJson.Deserialize(
                File.ReadAllBytes(file));
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
                "The staged manifest cannot be read.",
                exception);
        }

        if (staged.BackupId != manifest.BackupId
            || staged.SchemaVersion != manifest.SchemaVersion)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
                "The staged manifest identity changed.");
        }
    }

    private static async Task<UserDataRestoreSourceDescriptorProvenance?>
        CaptureSourceDescriptorAsync(
            UserDataRestorePreview preview,
            CancellationToken cancellationToken)
    {
        UserDataRestoreDurableMember? member = preview.DurableMembers
            .SingleOrDefault(item =>
                item is not null
                && item.Role == UserDataBackupDurableRole.SpaceDescriptor);
        if (member is null)
        {
            if (StringComparer.Ordinal.Equals(
                    preview.Manifest.SourceSpaceState,
                    "assigned"))
            {
                throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode
                        .SourceDescriptorInvalid,
                    "An assigned source is missing its descriptor provenance.");
            }

            return null;
        }

        string path = RequireDurablePath(
            preview.StagingDirectory,
            member);
        byte[] bytes = await File.ReadAllBytesAsync(
            path,
            cancellationToken);
        if (bytes.LongLength != member.ByteLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                SpaceDescriptorCodec.ComputeRawSha256(bytes),
                member.Sha256))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode
                    .SourceDescriptorInvalid,
                "The staged source descriptor changed.");
        }

        SpaceDescriptor descriptor;
        try
        {
            descriptor = SpaceDescriptorCodec.Deserialize(bytes);
        }
        catch (InvalidDataException exception)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode
                    .SourceDescriptorInvalid,
                "The staged source descriptor is invalid.",
                exception);
        }

        if (preview.Manifest.SourceSpaceId is null
            || !SpaceId.TryParse(
                preview.Manifest.SourceSpaceId,
                out SpaceId sourceId)
            || descriptor.SpaceId != sourceId)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode
                    .SourceDescriptorInvalid,
                "The staged source descriptor identity is inconsistent.");
        }

        return new UserDataRestoreSourceDescriptorProvenance(
            path,
            bytes.LongLength,
            member.Sha256,
            sourceId.ToString());
    }

    private static async Task<UserDataRestoreRawPreferencesCopy?>
        CaptureUiPreferencesAsync(
            UserDataRestorePreview preview,
            CancellationToken cancellationToken)
    {
        UserDataBackupUiPreferencesManifest? manifest =
            preview.Manifest.UiPreferences;
        if (manifest is null
            || manifest.State != UserDataBackupUiPreferencesState.Included)
        {
            return null;
        }

        UserDataRestoreDurableMember? member = preview.DurableMembers
            .SingleOrDefault(item =>
                item is not null
                && item.Role == UserDataBackupDurableRole.UiPreferences);
        if (member is null
            || manifest.ByteLength is null
            || manifest.Sha256 is null)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
                "Included UI preferences have no durable member.");
        }

        string path = RequireDurablePath(
            preview.StagingDirectory,
            member);
        VerifyFileIdentity(
            path,
            manifest.ByteLength.Value,
            manifest.Sha256,
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
        await VerifyFileHashAsync(
            path,
            manifest.ByteLength.Value,
            manifest.Sha256,
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
            cancellationToken);
        return new UserDataRestoreRawPreferencesCopy(
            path,
            UiPreferencesContract.RelativeFileName,
            manifest.ByteLength.Value,
            manifest.Sha256,
            manifest.State,
            manifest.Validity);
    }

    private static async Task<UserDataRestoreOriginalCopy[]>
        CaptureOriginalsAsync(
            UserDataRestorePreview preview,
            CancellationToken cancellationToken)
    {
        var copies = new List<UserDataRestoreOriginalCopy>();
        foreach (UserDataBackupOriginalMember original
                 in preview.Manifest.Originals)
        {
            string role = ManagedRole(original.RootKey);
            string storedRelative =
                UserDataBackupOriginalSelectionPolicy.BuildStoredRelativePath(
                    original.RootKey,
                    original.RelativePath);
            string sourcePath = RequireStagingFile(
                    preview.StagingDirectory,
                    Path.Combine(
                        preview.StagingDirectory,
                        storedRelative.Replace(
                            '/',
                            Path.DirectorySeparatorChar)),
                    nameof(original.RelativePath),
                    UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
            VerifyFileIdentity(
                sourcePath,
                original.ByteLength,
                original.Sha256,
                UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
            await VerifyFileHashAsync(
                sourcePath,
                original.ByteLength,
                original.Sha256,
                UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
                cancellationToken);
            copies.Add(new UserDataRestoreOriginalCopy(
                original.RootKey,
                original.RelativePath,
                sourcePath,
                $"{role}/{original.RelativePath.Replace('\\', '/')}",
                original.ByteLength,
                original.Sha256));
        }

        return copies.ToArray();
    }

    private static UserDataRestorePriorRoot[] CapturePriorRoots(
        UserDataBackupManifest manifest)
    {
        var roots = new List<UserDataRestorePriorRoot>(3);
        foreach (string role in ManagedRoles)
        {
            UserDataBackupRootMapping mapping = manifest.RootMappings
                .SingleOrDefault(root =>
                    StringComparer.OrdinalIgnoreCase.Equals(
                        root.RootKey,
                        role))
                ?? throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
                    $"The restore manifest has no {role} root mapping.");
            roots.Add(new UserDataRestorePriorRoot(
                role,
                mapping.NormalizedPath));
        }

        return roots.ToArray();
    }

    private static string OriginalCompleteness(
        UserDataBackupManifest manifest)
    {
        if (!manifest.OriginalsIncluded)
        {
            return "not-included";
        }

        if ((manifest.OriginalIssues?.Length ?? 0) != 0
            || manifest.Originals.Length == 0
            || StringComparer.Ordinal.Equals(
                manifest.Completeness,
                UserDataBackupCompleteness.PartialWithOriginals))
        {
            return UserDataBackupCompleteness.PartialWithOriginals;
        }

        return UserDataBackupCompleteness.CompleteWithOriginals;
    }

    private static string RequireDurablePath(
        string stagingDirectory,
        UserDataRestoreDurableMember member)
    {
        string stagingRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                stagingDirectory,
                nameof(stagingDirectory));
        string path = RequireStagingFile(
            stagingRoot,
            member.StagedPath,
            nameof(member.StagedPath),
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
        string expectedPath = RequireStagingFile(
            stagingRoot,
            Path.Combine(
                stagingRoot,
                "restore",
                member.RestoreRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)),
            nameof(member.RestoreRelativePath),
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
        if (!SameNormalizedPath(path, expectedPath))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
                "A durable member is not at its manifest restore path.");
        }

        VerifyFileIdentity(
            path,
            member.ByteLength,
            member.Sha256,
            UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid);
        return path;
    }

    private static bool SameNormalizedPath(string left, string right) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)));

    private static string RequireStagingFile(
        string stagingRoot,
        string path,
        string parameterName,
        string errorCode)
    {
        try
        {
            return UserDataBackupOwnedPathPolicy.RequireContainedFile(
                stagingRoot,
                path,
                parameterName);
        }
        catch (ArgumentException exception)
        {
            throw new UserDataBackupException(
                errorCode,
                "A restore source path is invalid.",
                exception);
        }
    }

    private void VerifyCreatedTarget(
        IRootClaimLease lease,
        SpaceDescriptor descriptorTemplate,
        UserDataRestoreSourceDescriptorProvenance? sourceDescriptor,
        string stagingDirectory,
        string parentDirectory,
        string directoryName)
    {
        string root = UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
            lease.Context.DataRoot.CanonicalPath,
            nameof(lease.Context));
        SpaceDescriptor targetDescriptor = lease.Context.Descriptor;
        if (!lease.Context.DataRoot.AncestryVerified
            || !targetDescriptor.SpaceId.IsAssigned
            || targetDescriptor.SpaceId == descriptorTemplate.SpaceId
            || !StringComparer.Ordinal.Equals(
                targetDescriptor.DisplayName,
                descriptorTemplate.DisplayName)
            || !Directory.Exists(root))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DescriptorInvalid,
                "The managed-space creator returned a different target.");
        }

        VerifyPhysicalDestinationBoundary(
            stagingDirectory,
            parentDirectory,
            directoryName,
            root,
            UserDataRestoreNewSpaceErrorCode.DestinationInvalid);

        if (sourceDescriptor is not null
            && SpaceId.TryParse(
                sourceDescriptor.SourceSpaceId,
                out SpaceId sourceSpaceId)
            && targetDescriptor.SpaceId == sourceSpaceId)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DescriptorInvalid,
                "The managed-space creator reused the source SpaceId.");
        }

        string descriptorPath = RequireTargetPath(
            root,
            SpaceDescriptorContract.RelativeFileName);
        byte[] expected = SpaceDescriptorCodec.Serialize(targetDescriptor);
        byte[] actual = File.ReadAllBytes(descriptorPath);
        if (!actual.AsSpan().SequenceEqual(expected)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                lease.Context.DescriptorSha256,
                SpaceDescriptorCodec.ComputeRawSha256(actual)))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DescriptorInvalid,
                "The created managed-space descriptor is inconsistent.");
        }
    }

    private static UserDataRestoreManagedRoot[] CreateManagedRoots(
        IReadOnlyList<UserDataRestorePriorRoot> prior,
        string targetRoot)
    {
        UserDataRestoreManagedRoot[] roots = ManagedRoles
            .Select(role =>
            {
                UserDataRestorePriorRoot priorRoot = prior.Single(root =>
                    StringComparer.Ordinal.Equals(root.Role, role));
                return new UserDataRestoreManagedRoot(
                    role,
                    priorRoot.PriorPath,
                    RequireTargetPath(targetRoot, role));
            })
            .ToArray();
        if (roots.Length != 3)
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.SourceMemberInvalid,
                "The managed restore roots are incomplete.");
        }

        return roots;
    }

    private static string RequireTargetPath(
        string root,
        string relativePath)
    {
        if (!UserDataBackupOwnedPathPolicy.IsSafeRelativePath(relativePath))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
                "A managed restore path is unsafe.");
        }

        foreach (string segment in relativePath.Split(
                     ['/', '\\'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment.EndsWith(' ')
                || segment.EndsWith('.')
                || IsReservedDeviceName(segment))
            {
                throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
                    "A managed restore path contains an unsafe segment.");
            }
        }

        string target = UserDataBackupOwnedPathPolicy.RequireContainedFile(
            root,
            Path.Combine(
                root,
                relativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)),
            nameof(relativePath));
        return target;
    }

    private static void EnsureTargetDirectories(
        string targetRoot,
        string directory,
        ICollection<string> knownOwnedPaths)
    {
        string relative = Path.GetRelativePath(
            targetRoot,
            directory);
        if (!UserDataBackupOwnedPathPolicy.IsSafeRelativePath(relative))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.DestinationInvalid,
                "A managed target directory escapes its root.");
        }

        string current = targetRoot;
        foreach (string segment in relative.Split(
                     Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            RejectReparseAncestors(
                current,
                UserDataRestoreNewSpaceErrorCode.DestinationInvalid);
            if (!Directory.Exists(current))
            {
                knownOwnedPaths.Add(current);
                Directory.CreateDirectory(current);
            }
        }
    }

    private static string ManagedRole(string rootKey)
    {
        string? role = ManagedRoles.SingleOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item, rootKey));
        return role ?? throw new UserDataBackupException(
            UserDataRestoreNewSpaceErrorCode.OriginalRootUnsupported,
            $"Original root {rootKey} has no managed role.");
    }

    private static readonly string[] ManagedRoles =
    [
        SpaceDescriptorContract.InboxDirectory,
        SpaceDescriptorContract.LibraryDirectory,
        SpaceDescriptorContract.WorkDirectory
    ];

    private async Task VerifyPreparedBindingAsync(
        UserDataRestorePreparedNewSpace prepared,
        CancellationToken cancellationToken)
    {
        string parent = RequireParent(prepared.ParentDirectory);
        RequireLeaf(prepared.DirectoryName);
        RequireCreationMode(prepared.CreationMode);
        RequirePreview(prepared.Preview);
        VerifyDescriptorTemplate(prepared.DescriptorTemplate);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                parent,
                prepared.ParentDirectory))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                "The prepared destination parent changed.");
        }

        RequireDestinationBoundary(
            prepared.Preview.StagingDirectory,
            parent,
            prepared.DirectoryName,
            UserDataRestoreNewSpaceErrorCode.PreviewInvalid);

        string stagedDatabasePath = RequireStagedFile(
            prepared.Preview.StagingDirectory,
            prepared.StagedDatabasePath,
            prepared.StagedDatabaseByteLength,
            prepared.StagedDatabaseSha256);
        await VerifyFileHashAsync(
            stagedDatabasePath,
            prepared.StagedDatabaseByteLength,
            prepared.StagedDatabaseSha256,
            UserDataRestoreNewSpaceErrorCode.SourceChanged,
            cancellationToken);
        await _pathRebaser.ValidateAsync(
            stagedDatabasePath,
            cancellationToken);

        UserDataRestoreSourceDescriptorProvenance? sourceDescriptor =
            await CaptureSourceDescriptorAsync(
                prepared.Preview,
                cancellationToken);
        UserDataRestoreRawPreferencesCopy? preferences =
            await CaptureUiPreferencesAsync(
                prepared.Preview,
                cancellationToken);
        UserDataRestoreOriginalCopy[] originals =
            await CaptureOriginalsAsync(
                prepared.Preview,
                cancellationToken);
        UserDataRestorePriorRoot[] priorRoots =
            CapturePriorRoots(prepared.Preview.Manifest);
        UserDataRestoreReconfirmation[] reconfirmations =
            prepared.Preview.Sanitization.RequiresReconfirmation.ToArray();
        if (sourceDescriptor != prepared.SourceDescriptor
            || preferences != prepared.UiPreferences
            || !originals.SequenceEqual(prepared.Originals)
            || !(prepared.Preview.Manifest.OriginalIssues
                    ?? Array.Empty<UserDataBackupOriginalIssue>())
                .SequenceEqual(prepared.OriginalIssues)
            || !StringComparer.Ordinal.Equals(
                OriginalCompleteness(prepared.Preview.Manifest),
                prepared.OriginalCompleteness)
            || !priorRoots.SequenceEqual(prepared.PriorRoots)
            || !reconfirmations.SequenceEqual(
                prepared.Reconfirmations))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.PreviewInvalid,
                "The prepared new-space plan no longer matches its preview.");
        }

    }

    private static void VerifyFileIdentity(
        string path,
        long expectedByteLength,
        string expectedSha256,
        string errorCode)
    {
        var file = new FileInfo(path);
        if (!file.Exists
            || file.Length != expectedByteLength
            || !UserDataBackupOriginalSelectionPolicy.IsSha256(
                expectedSha256))
        {
            throw new UserDataBackupException(
                errorCode,
                "A restore source member has an invalid identity.");
        }
    }

    private static async Task CopyVerifiedAsync(
        string sourcePath,
        string destinationPath,
        long expectedByteLength,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        VerifyFileIdentity(
            sourcePath,
            expectedByteLength,
            expectedSha256,
            UserDataRestoreNewSpaceErrorCode.SourceChanged);
        await VerifyFileHashAsync(
            sourcePath,
            expectedByteLength,
            expectedSha256,
            UserDataRestoreNewSpaceErrorCode.SourceChanged,
            cancellationToken);
        RejectReparseAncestors(
            destinationPath,
            UserDataRestoreNewSpaceErrorCode.DestinationInvalid);
        await using (var source = new FileStream(
            sourcePath,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            }))
        await using (var destination = new FileStream(
            destinationPath,
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            }))
        {
            await source.CopyToAsync(destination, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }

        string copiedSha256 = await ComputeSha256Async(
            destinationPath,
            cancellationToken);
        var copied = new FileInfo(destinationPath);
        if (copied.Length != expectedByteLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                copiedSha256,
                expectedSha256))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                "A copied restore member does not match its source identity.");
        }
    }

    private static async Task VerifyFinalDatabaseAsync(
        string databasePath,
        string targetRoot,
        IReadOnlyList<UserDataRestoreReconfirmation> reconfirmations,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT normalized_path, active_path_key, is_present
                FROM source_files
                WHERE active_path_key IS NOT NULL
                """;
            await using SqliteDataReader reader =
                await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!IsWithinManagedRole(targetRoot, reader.GetString(0))
                    || !IsWithinManagedRole(
                        targetRoot,
                        reader.GetString(1))
                    || reader.GetInt64(2) == 0
                    || !File.Exists(reader.GetString(1)))
                {
                    throw new UserDataBackupException(
                        UserDataRestorePathRebaseErrorCode
                            .ActiveSourceUnmapped,
                        "An active source escaped the restored managed roots.");
                }
            }
        }

        await RestoreDatabaseFinalStatePolicy.RequireAsync(
            connection,
            null,
            targetRoot,
            reconfirmations,
            UserDataRestorePathRebaseErrorCode.SettingsInvalid,
            UserDataRestoreNewSpaceErrorCode.ApplyFailed,
            UserDataRestoreNewSpaceErrorCode.ApplyFailed,
            cancellationToken);

        foreach (UserDataRestoreReconfirmation record in reconfirmations)
        {
            string sql = record.Kind switch
            {
                UserDataRestoreReconfirmationKind.ProcessingItem => """
                    SELECT COUNT(*) FROM inbox_items AS item
                    WHERE item.id = $id
                        AND lower(item.state) = 'processinginterrupted'
                        AND item.error_code = $marker
                        AND item.is_retryable = 0
                        AND NOT EXISTS (
                            SELECT 1 FROM processing_jobs AS job
                            WHERE job.inbox_item_id = item.id
                                AND (job.active_inbox_item_id IS NOT NULL
                                    OR lower(job.status) IN
                                        ('queued', 'running'))
                        )
                    """,
                UserDataRestoreReconfirmationKind.IngestOperation => """
                    SELECT COUNT(*) FROM ingest_operations
                    WHERE id = $id
                        AND lower(stage) = 'recoveryblocked'
                        AND active_inbox_item_id IS NULL
                        AND next_cleanup_attempt_at_utc IS NULL
                        AND error_code = $marker
                        AND ($priorBlocked IS NULL
                            OR recovery_blocked_from_stage = $priorBlocked)
                        AND EXISTS (
                            SELECT 1 FROM inbox_items AS item
                            WHERE item.id = ingest_operations.inbox_item_id
                                AND lower(item.state) = 'recoveryblocked'
                                AND item.error_code = $marker
                                AND item.is_retryable = 0
                        )
                    """,
                UserDataRestoreReconfirmationKind.ConflictCase => """
                    SELECT COUNT(*) FROM conflict_cases
                    WHERE id = $id
                        AND lower(status) = 'invalidated'
                        AND active_inbox_item_id IS NULL
                        AND invalidation_reason = $marker
                        AND EXISTS (
                            SELECT 1 FROM inbox_items AS item
                            WHERE item.id = conflict_cases.inbox_item_id
                                AND lower(item.state) = 'recoveryblocked'
                                AND item.error_code = $marker
                                AND item.is_retryable = 0
                        )
                    """,
                _ => throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                    "The restore receipt has an unknown entity kind.")
            };
            string marker = record.Kind switch
            {
                UserDataRestoreReconfirmationKind.ProcessingItem =>
                    UserDataRestoreReconfirmationMarker.Processing,
                UserDataRestoreReconfirmationKind.IngestOperation =>
                    UserDataRestoreReconfirmationMarker.Ingest,
                UserDataRestoreReconfirmationKind.ConflictCase =>
                    UserDataRestoreReconfirmationMarker.Conflict,
                _ => throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                    "The restore receipt has an unknown entity kind.")
            };
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$id", record.EntityId);
            command.Parameters.AddWithValue("$marker", marker);
            command.Parameters.AddWithValue(
                "$priorBlocked",
                (object?)record.PriorRecoveryBlockedFromStage
                    ?? DBNull.Value);
            long count = Convert.ToInt64(
                await command.ExecuteScalarAsync(cancellationToken),
                CultureInfo.InvariantCulture);
            if (count != 1)
            {
                throw new UserDataBackupException(
                    UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                    "Restore reconfirmation evidence changed before completion.");
            }
        }
    }

    private static bool IsWithinManagedRole(
        string root,
        string path) =>
        ManagedRoles.Any(role =>
            UserDataBackupOwnedPathPolicy.IsWithin(
                Path.Combine(root, role),
                path));

    private static bool PathsOverlap(
        string rootDirectory,
        string candidatePath)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(rootDirectory));
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(candidatePath));
        return StringComparer.OrdinalIgnoreCase.Equals(
                normalizedRoot,
                normalizedCandidate)
            || UserDataBackupOwnedPathPolicy.IsWithin(
                normalizedRoot,
                normalizedCandidate)
            || UserDataBackupOwnedPathPolicy.IsWithin(
                normalizedCandidate,
                normalizedRoot);
    }

    private void RequireDestinationBoundary(
        string stagingDirectory,
        string parentDirectory,
        string directoryName,
        string errorCode)
    {
        string staging;
        try
        {
            staging =
                UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                    stagingDirectory,
                    nameof(stagingDirectory));
        }
        catch (ArgumentException exception)
        {
            throw new UserDataBackupException(
                errorCode,
                "The restore staging directory is invalid.",
                exception);
        }

        string target = Path.Combine(parentDirectory, directoryName);
        if (PathsOverlap(staging, target))
        {
            throw new UserDataBackupException(
                errorCode,
                "A new managed space cannot overlap restore staging.");
        }

        VerifyPhysicalDestinationBoundary(
            staging,
            parentDirectory,
            directoryName,
            actualRoot: null,
            errorCode);
    }

    private void VerifyPhysicalDestinationBoundary(
        string stagingDirectory,
        string parentDirectory,
        string directoryName,
        string? actualRoot,
        string errorCode)
    {
        using RootIdentityProbeResult stagingProbe =
            RequireVerifiedDirectory(stagingDirectory, errorCode);
        using RootIdentityProbeResult parentProbe =
            RequireVerifiedDirectory(parentDirectory, errorCode);
        RootIdentitySnapshot staging = stagingProbe.Handle!.Snapshot;
        RootIdentitySnapshot parent = parentProbe.Handle!.Snapshot;
        string physicalTarget = Path.Combine(
            parent.CanonicalPath,
            directoryName);

        if (actualRoot is not null)
        {
            using RootIdentityProbeResult targetProbe =
                RequireVerifiedDirectory(actualRoot, errorCode);
            RootIdentitySnapshot target = targetProbe.Handle!.Snapshot;
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(
                        target.CanonicalPath),
                    Path.TrimEndingDirectorySeparator(physicalTarget)))
            {
                throw new UserDataBackupException(
                    errorCode,
                    "The managed-space creator returned a different physical target.");
            }

            physicalTarget = target.CanonicalPath;
        }

        if (PathsOverlap(staging.CanonicalPath, physicalTarget))
        {
            throw new UserDataBackupException(
                errorCode,
                "The destination overlaps restore staging by physical identity.");
        }
    }

    private RootIdentityProbeResult RequireVerifiedDirectory(
        string path,
        string errorCode)
    {
        RootIdentityProbeResult probe = _rootIdentityProbe.Probe(path);
        if (probe.State == RootIdentityProbeState.VerifiedExistingDirectory
            && probe.Handle is { Snapshot.AncestryVerified: true })
        {
            return probe;
        }

        Exception? error = probe.Error;
        RootIdentityProbeState state = probe.State;
        probe.Dispose();
        throw new UserDataBackupException(
            errorCode,
            state == RootIdentityProbeState.NotFound
                ? "The destination directory does not exist."
                : "The destination physical identity is unknown.",
            error ?? new InvalidOperationException(
                "space.identity_probe_missing_evidence"));
    }

    private static string RegistrationState(bool? registrationCommitted) =>
        registrationCommitted switch
        {
            true => RegistrationCommitted,
            false => RegistrationNotCommitted,
            _ => RegistrationUnknown
        };

    private static async Task<string> ComputeSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            });
        return Convert.ToHexString(
            await SHA256.HashDataAsync(
                stream,
                cancellationToken));
    }

    private static async Task VerifyFileHashAsync(
        string path,
        long expectedByteLength,
        string expectedSha256,
        string errorCode,
        CancellationToken cancellationToken)
    {
        VerifyFileIdentity(
            path,
            expectedByteLength,
            expectedSha256,
            errorCode);
        RejectReparseAncestors(path, errorCode);
        string actual = await ComputeSha256Async(
            path,
            cancellationToken);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                actual,
                expectedSha256))
        {
            throw new UserDataBackupException(
                errorCode,
                "A restore source member changed identity.");
        }
    }

    private static bool IsReservedDeviceName(string value)
    {
        string stem = value.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4
                && (stem.StartsWith("COM", StringComparison.Ordinal)
                    || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] is >= '1' and <= '9');
    }

    private static void RejectDatabaseSidecars(string databasePath)
    {
        if (File.Exists(databasePath + "-wal")
            || File.Exists(databasePath + "-shm")
            || File.Exists(databasePath + "-journal"))
        {
            throw new UserDataBackupException(
                UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                "The restored database has a journal sidecar.");
        }
    }

    private static void RejectReparseAncestors(
        string path,
        string errorCode)
    {
        string fullPath = Path.GetFullPath(path);
        string? volumeRoot = Path.GetPathRoot(fullPath);
        string? current = fullPath;
        while (current is not null)
        {
            if ((File.Exists(current) || Directory.Exists(current))
                && File.GetAttributes(current)
                    .HasFlag(FileAttributes.ReparsePoint))
            {
                throw new UserDataBackupException(
                    errorCode,
                    "A managed restore path has a reparse-point ancestor.");
            }

            if (volumeRoot is not null
                && StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(current),
                    Path.TrimEndingDirectorySeparator(volumeRoot)))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }
    }

    private static UserDataRestoreNewSpaceApplyException Failure(
        string code,
        string phase,
        string registrationState,
        SpaceId? spaceId,
        IEnumerable<string> knownOwnedPaths,
        Exception innerException,
        UserDataRestoreAppliedNewSpace? applied = null,
        Exception? cleanupException = null,
        SpacesFailureFacts? failureFacts = null) =>
        new(
            code,
            phase,
            registrationState,
            spaceId,
            knownOwnedPaths,
            innerException,
            applied,
            cleanupException,
            failureFacts);

    private static UserDataRestoreNewSpaceApplyException PreserveCleanupFailure(
        Exception primaryFailure,
        Exception cleanupFailure,
        UserDataRestoreAppliedNewSpace? applied,
        IReadOnlyList<string> knownOwnedPaths)
    {
        if (primaryFailure
            is not UserDataRestoreNewSpaceApplyException applyFailure)
        {
            return Failure(
                UserDataRestoreNewSpaceErrorCode.CleanupFailed,
                "release-lease",
                applied is null
                    ? RegistrationUnknown
                    : RegistrationCommitted,
                applied?.SpaceId,
                knownOwnedPaths,
                new AggregateException(primaryFailure, cleanupFailure),
                applied);
        }

        Exception primaryCause =
            applyFailure.InnerException ?? applyFailure;
        Exception aggregate = primaryCause is AggregateException aggregateCause
            ? new AggregateException(
                aggregateCause.InnerExceptions.Append(cleanupFailure))
            : new AggregateException(primaryCause, cleanupFailure);
        return new UserDataRestoreNewSpaceApplyException(
            applyFailure.Code,
            applyFailure.Phase,
            applyFailure.RegistrationState,
            applyFailure.SpaceId,
            applyFailure.KnownOwnedPaths,
            aggregate,
            applyFailure.Applied ?? applied,
            applyFailure.CleanupException ?? cleanupFailure,
            applyFailure.FailureFacts);
    }

    private static UserDataProtectionRestoreCleanupFailure CreateCleanupFailure(
        Exception exception) =>
        new(
            UserDataRestoreNewSpaceErrorCode.CleanupFailed,
            "release-lease",
            exception.Message,
            exception.GetType().FullName ?? exception.GetType().Name);
}
