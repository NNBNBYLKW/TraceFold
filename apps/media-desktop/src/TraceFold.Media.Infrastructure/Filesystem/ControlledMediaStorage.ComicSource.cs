using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Filesystem;

public sealed partial class ControlledMediaStorage
{
    private readonly IRootIdentityProbe _rootIdentityProbe =
        rootIdentityProbe ?? new Win32RootIdentityResolver();

    public async Task<CommittedComicSource> PublishDirectoryAsync(
        Guid operationId,
        LibraryFolders folders,
        IComicSourceStagingCapability stagedCapability,
        string targetFilename,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(stagedCapability);
        if (operationId == Guid.Empty)
            throw new ArgumentException(
                "An operation id is required.",
                nameof(operationId));
        return await stagedCapability.RunVerifiedPublishAsync(
            operationId,
            (proof, token) => PublishVerifiedDirectoryAsync(
                operationId,
                folders,
                stagedCapability,
                proof,
                targetFilename,
                token),
            cancellationToken);
    }

    private async Task<CommittedComicSource>
        PublishVerifiedDirectoryAsync(
            Guid operationId,
            LibraryFolders folders,
            IComicSourceStagingCapability stagedCapability,
            ComicSourcePublishProof proof,
            string targetFilename,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proof);
        StagedComicSource staged = proof.Staged;
        if (proof.IngestOperationId != operationId
            || !ReferenceEquals(staged, stagedCapability.Staged)
            || proof.StagingKind != stagedCapability.StagingKind
            || !Enum.IsDefined(proof.StagingKind))
            throw new StorageIntegrityException(
                "The staged comic payload capability is invalid.");
        if (staged.ExpectedManifest.Kind
            != ComicSourceKind.ImageDirectory)
            throw new ComicException(ComicErrorCode.ArchiveUnsupported);

        cancellationToken.ThrowIfCancellationRequested();
        RootIdentitySnapshot configuredWork =
            ProbeDirectoryIdentity(folders.WorkDirectory);
        RootIdentitySnapshot configuredLibrary =
            ProbeDirectoryIdentity(folders.LibraryDirectory);
        RootIdentitySnapshot stagedObservation =
            ProbeDirectoryIdentity(staged.FullPath);
        RootIdentitySnapshot stagingParent =
            proof.StagingKind == ComicSourceStagingKind.LibraryIncoming
                ? configuredLibrary
                : configuredWork;
        string expectedOperationLeaf =
            proof.StagingKind == ComicSourceStagingKind.LibraryIncoming
                ? $".tracefold-incoming-{staged.StageOperationId:N}"
                : $".tracefold-work-{staged.StageOperationId:N}";
        string stagedRoot = ControlledPathGuard.RequireDescendant(
            stagingParent.CanonicalPath,
            stagedObservation.CanonicalPath);
        string workRoot = Path.GetDirectoryName(stagedRoot)
            ?? throw new StorageIntegrityException(
                "The staged comic operation root is unavailable.");
        workRoot = ControlledPathGuard.RequireDescendant(
            stagingParent.CanonicalPath,
            workRoot);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFileName(stagedRoot),
                "directory-payload")
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFileName(workRoot),
                expectedOperationLeaf)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetDirectoryName(workRoot),
                Path.TrimEndingDirectorySeparator(
                    stagingParent.CanonicalPath)))
            throw new StorageIntegrityException(
                "The staged comic path is not bound to its staging operation.");
        ControlledReparseGuard.RejectPath(
            stagingParent.CanonicalPath,
            workRoot,
            includeCandidate: true);
        ControlledReparseGuard.RejectPath(
            workRoot,
            stagedRoot,
            includeCandidate: true);
        RootIdentitySnapshot workIdentity =
            ProbeDirectoryIdentity(workRoot);
        if (workIdentity.Identity != proof.WorkRootIdentity)
            throw new StorageIntegrityException(
                "The staged comic operation root identity changed.");
        if (!workIdentity.AncestorIdentities.Contains(
                stagingParent.Identity))
            throw new StorageIntegrityException(
                "The staged comic operation root is outside its controlled staging parent.");
        if (stagedObservation.Identity != proof.PayloadIdentity)
            throw new StorageIntegrityException(
                "The staged comic payload identity changed.");
        await VerifyDirectoryManifestAsync(
            stagedRoot,
            staged.ExpectedManifest,
            cancellationToken);
        RootIdentitySnapshot stagedIdentity =
            ProbeDirectoryIdentity(stagedRoot);
        if (stagedIdentity.Identity != proof.PayloadIdentity
            || stagedIdentity.Identity != stagedObservation.Identity)
            throw new StorageIntegrityException(
                "The staged comic payload identity changed.");
        if (stagedIdentity.Identity.VolumeSerialNumber
            != configuredLibrary.Identity.VolumeSerialNumber)
            throw new StorageIntegrityException(
                "Directory comic publication requires the staging and library roots on the same volume; no copy/delete fallback is used.");

        string safeTargetFilename = RequireTargetFilename(targetFilename);
        string target = ControlledPathGuard.RequireDirectChild(
            configuredLibrary.CanonicalPath,
            Path.Combine(
                configuredLibrary.CanonicalPath,
                safeTargetFilename));
        ControlledReparseGuard.RejectPath(
            configuredLibrary.CanonicalPath,
            target,
            includeCandidate: false);
        if (PathEntryExists(target))
            throw new StorageConflictException(
                "The formal comic directory target already exists.");

        bool moveAttempted = false;
        bool moveReturned = false;
        bool moved = false;
        try
        {
            moveAttempted = true;
            Directory.Move(stagedRoot, target);
            moveReturned = true;
            moved = true;
            RootIdentitySnapshot targetIdentity =
                ProbeDirectoryIdentity(target);
            if (targetIdentity.Identity != stagedIdentity.Identity)
                throw new StorageIntegrityException(
                    "The published comic directory root identity changed.");
            await VerifyDirectoryManifestAsync(
                target,
                staged.ExpectedManifest,
                cancellationToken);
            return new CommittedComicSource(
                staged.StageOperationId,
                target,
                safeTargetFilename,
                staged.ExpectedManifest);
        }
        catch (Exception primary)
        {
            bool stagedExists = PathEntryExists(stagedRoot);
            bool targetExists = PathEntryExists(target);
            bool moveObserved = moved
                || !stagedExists && targetExists;
            string moveState = moveReturned
                ? "Returned"
                : !stagedExists && targetExists
                    ? "UnconfirmedAfterException"
                    : stagedExists && !targetExists
                        ? "NotObserved"
                        : "Unknown";
            string rollbackState = moveObserved
                ? "NotAttempted"
                : "NotMoved";
            if (moveObserved)
            {
                try
                {
                    if (PathEntryExists(stagedRoot))
                    {
                        rollbackState = "StagingPathOccupied";
                        throw new IOException(
                            "The staging path is occupied; the target was retained.");
                    }
                    if (!PathEntryExists(target))
                    {
                        rollbackState = "TargetMissing";
                        throw new IOException(
                            "The published target is missing; rollback was not attempted.");
                    }

                    ControlledReparseGuard.RejectPath(
                        configuredLibrary.CanonicalPath,
                        target,
                        includeCandidate: true);
                    RootIdentitySnapshot targetIdentity =
                        ProbeDirectoryIdentity(target);
                    if (targetIdentity.Identity != stagedIdentity.Identity)
                    {
                        rollbackState = "TargetOwnershipUnknown";
                        throw new StorageIntegrityException(
                            "The published target no longer has the staged payload identity.");
                    }

                    try
                    {
                        await VerifyDirectoryManifestAsync(
                            target,
                            staged.ExpectedManifest,
                            CancellationToken.None);
                    }
                    catch (Exception verify)
                    {
                        rollbackState = "TargetPayloadChanged";
                        var failure = new StorageIntegrityException(
                            "The published target payload changed; rollback was not attempted.");
                        failure.Data[
                            "comic.directory_publish_rollback_verification_failure"] =
                            verify;
                        throw failure;
                    }
                    if (PathEntryExists(stagedRoot))
                    {
                        rollbackState = "StagingPathOccupied";
                        throw new IOException(
                            "The staging path became occupied; the target was retained.");
                    }

                    rollbackState = "Attempting";
                    Directory.Move(target, stagedRoot);
                    RootIdentitySnapshot restoredIdentity =
                        ProbeDirectoryIdentity(stagedRoot);
                    if (restoredIdentity.Identity != stagedIdentity.Identity)
                    {
                        rollbackState = "IdentityChangedAfterRollback";
                    }
                    else
                    {
                        try
                        {
                            await VerifyDirectoryManifestAsync(
                                stagedRoot,
                                staged.ExpectedManifest,
                                CancellationToken.None);
                            rollbackState = "Succeeded";
                        }
                        catch (Exception verify)
                        {
                            rollbackState =
                                "PayloadChangedAfterRollback";
                            var failure = new StorageIntegrityException(
                                "The restored staging payload changed after rollback.");
                            failure.Data[
                                "comic.directory_publish_rollback_verification_failure"] =
                                verify;
                            throw failure;
                        }
                    }
                }
                catch (Exception rollback)
                {
                    if (rollbackState is "NotAttempted" or "Attempting")
                        rollbackState = "FailedUnknown";
                    primary.Data[
                        "comic.directory_publish_rollback_failure"] =
                        rollback;
                }
            }

            primary.Data[
                "comic.directory_publish_rollback_state"] =
                rollbackState;
            primary.Data[
                "comic.directory_publish_move_attempted"] =
                moveAttempted;
            primary.Data[
                "comic.directory_publish_move_returned"] =
                moveReturned;
            primary.Data[
                "comic.directory_publish_move_observed"] =
                moveState;
            primary.Data[
                "comic.directory_publish_stage_operation_id"] =
                staged.StageOperationId;
            primary.Data[
                "comic.directory_publish_ingest_operation_id"] =
                operationId;
            primary.Data["comic.directory_publish_staged_path"] =
                stagedRoot;
            primary.Data["comic.directory_publish_target_path"] =
                target;

            throw;
        }
    }

    private RootIdentitySnapshot ProbeDirectoryIdentity(string path)
    {
        using RootIdentityProbeResult result =
            _rootIdentityProbe.Probe(path);
        if (result.State
                != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is not
                { Snapshot.AncestryVerified: true } handle)
            throw new ComicException(
                ComicErrorCode.ContextMismatch,
                result.Error);
        return handle.Snapshot;
    }

    private async Task<IngestStorageEvidence>
        InspectDirectoryOperationAsync(
            LibraryFolders folders,
            IngestOperationRecord operation,
            ComicSourceManifest manifest,
            CancellationToken cancellationToken)
    {
        ObservedFileIdentity source =
            await InspectDirectoryIdentityAsync(
                rootPath: null,
                operation.SourcePath,
                manifest,
                FileIdentityKind.ExpectedSource,
                cancellationToken);

        ObservedFileIdentity staged;
        try
        {
            DirectoryInspectionPath path =
                ResolveDirectoryInspectionStaging(
                    folders,
                    operation);
            staged = await InspectDirectoryIdentityAsync(
                path.RootPath,
                path.PayloadPath,
                manifest,
                FileIdentityKind.ExpectedStaged,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            staged = Unknown(operation.StagedPath);
        }

        ObservedFileIdentity target;
        try
        {
            RootIdentitySnapshot library =
                ProbeDirectoryIdentity(folders.LibraryDirectory);
            string targetPath =
                ControlledPathGuard.RequireDirectChild(
                    library.CanonicalPath,
                    Path.Combine(
                        library.CanonicalPath,
                        RequireTargetFilename(
                            operation.TargetFilename)));
            target = await InspectDirectoryIdentityAsync(
                library.CanonicalPath,
                targetPath,
                manifest,
                FileIdentityKind.ExpectedNew,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            target = Unknown(operation.TargetFilename);
        }
        if (target.Kind == FileIdentityKind.ExpectedNew)
        {
            RootIdentity? expectedPayloadIdentity =
                operation.PreCopyRegistration
                    ?.PayloadIdentity;
            if (expectedPayloadIdentity is null
                || target.PhysicalIdentity is null
                || expectedPayloadIdentity
                    != target.PhysicalIdentity)
            {
                target = Unknown(target.FullPath);
            }
        }

        ObservedFileIdentity backup;
        try
        {
            string backupPath =
                ResolveInspectionBackup(folders, operation);
            backup = PathEntryExists(backupPath)
                ? Unknown(backupPath)
                : new(
                    FileIdentityKind.Absent,
                    backupPath,
                    null,
                    null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            backup = Unknown(null);
        }

        return new IngestStorageEvidence(
            source,
            staged,
            target,
            backup);
    }

    private async Task<ObservedFileIdentity>
        InspectDirectoryIdentityAsync(
            string? rootPath,
            string path,
            ComicSourceManifest expected,
            FileIdentityKind matchedKind,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!PathEntryExists(path))
        {
            return new ObservedFileIdentity(
                FileIdentityKind.Absent,
                path,
                null,
                null);
        }

        if (!Directory.Exists(path))
            return Unknown(path);

        try
        {
            RootIdentitySnapshot observed =
                ProbeDirectoryIdentity(path);
            if (rootPath is not null)
            {
                RootIdentitySnapshot root =
                    ProbeDirectoryIdentity(rootPath);
                ControlledPathGuard.RequireDescendant(
                    root.CanonicalPath,
                    observed.CanonicalPath);
                if (!observed.AncestorIdentities.Contains(
                        root.Identity))
                {
                    return Unknown(observed.CanonicalPath);
                }
                ControlledReparseGuard.RejectPath(
                    root.CanonicalPath,
                    observed.CanonicalPath,
                    includeCandidate: true);
            }

            await VerifyDirectoryManifestAsync(
                observed.CanonicalPath,
                expected,
                cancellationToken);
            return new ObservedFileIdentity(
                matchedKind,
                observed.CanonicalPath,
                expected.SourceLength,
                expected.SourceSha256,
                observed.Identity);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return Unknown(path);
        }
    }

    private DirectoryInspectionPath
        ResolveDirectoryInspectionStaging(
            LibraryFolders folders,
            IngestOperationRecord operation)
    {
        Guid stageOperationId =
            operation.ExpectedComicSourceStageOperationId
            ?? throw new StorageIntegrityException(
                "The typed comic operation has no staging operation id.");
        ComicSourceStagingKind stagingKind =
            operation.ExpectedComicSourceStagingKind
            ?? ComicSourceStagingKind.TemporaryWork;
        string rootPath =
            stagingKind == ComicSourceStagingKind.LibraryIncoming
                ? folders.LibraryDirectory
                : folders.WorkDirectory;
        string operationLeaf =
            stagingKind == ComicSourceStagingKind.LibraryIncoming
                ? $".tracefold-incoming-{stageOperationId:N}"
                : $".tracefold-work-{stageOperationId:N}";
        RootIdentitySnapshot root =
            ProbeDirectoryIdentity(rootPath);
        string payloadPath =
            ControlledPathGuard.RequireDescendant(
                root.CanonicalPath,
                Path.Combine(
                    root.CanonicalPath,
                    operationLeaf,
                    "directory-payload"));
        if (operation.StagedPath is null)
            return new(root.CanonicalPath, payloadPath);

        if (!PathEntryExists(operation.StagedPath))
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetFullPath(operation.StagedPath),
                    payloadPath))
            {
                throw new StorageIntegrityException(
                    "The persisted directory staging path is ambiguous while absent.");
            }
            return new(root.CanonicalPath, payloadPath);
        }

        RootIdentitySnapshot supplied =
            ProbeDirectoryIdentity(operation.StagedPath);
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                supplied.CanonicalPath,
                payloadPath))
        {
            throw new StorageIntegrityException(
                "The persisted directory staging path does not identify the operation payload.");
        }
        return new(root.CanonicalPath, payloadPath);
    }

    public async Task CleanupComicSourceStagingAsync(
        LibraryFolders folders,
        IngestOperationRecord operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        if (operation.ExpectedComicSourceManifest is null)
            throw new StorageIntegrityException(
                "The typed comic cleanup has no expected manifest.");
        DirectoryInspectionPath path =
            ResolveDirectoryInspectionStaging(
                folders,
                operation);
        if (PathEntryExists(path.PayloadPath))
        {
            throw new StorageIntegrityException(
                "The typed comic staging payload still exists; cleanup requires the retained live staging grant.");
        }
        await Task.CompletedTask;
    }

    private static ObservedFileIdentity Unknown(string? path) =>
        new(
            FileIdentityKind.Unknown,
            path,
            null,
            null);

    private sealed record DirectoryInspectionPath(
        string RootPath,
        string PayloadPath);

    private static async Task VerifyDirectoryManifestAsync(
        string root,
        ComicSourceManifest expected,
        CancellationToken cancellationToken)
    {
        var reader = new DirectoryComicSourceReader();
        ComicSourceManifest actual = await reader.IndexAsync(
            root,
            expected.Pages
                .Select(page => page.RelativePath)
                .ToArray(),
            cancellationToken);
        if (actual.Kind != ComicSourceKind.ImageDirectory
            || !StringComparer.OrdinalIgnoreCase.Equals(
                actual.SourceSha256,
                expected.SourceSha256)
            || actual.SourceLength != expected.SourceLength
            || !actual.Pages.SequenceEqual(expected.Pages)
            || actual.DirectoryFiles is null
            || expected.DirectoryFiles is null
            || !actual.DirectoryFiles.SequenceEqual(
                expected.DirectoryFiles)
            || actual.Directories is null
            || expected.Directories is null
            || !actual.Directories.SequenceEqual(
                expected.Directories))
        {
            throw new StorageIntegrityException(
                "The published comic directory differs from its expected manifest.");
        }
    }
}
