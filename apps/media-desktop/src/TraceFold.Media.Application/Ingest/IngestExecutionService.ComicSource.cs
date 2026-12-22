using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Ingest;

namespace TraceFold.Media.Application.Ingest;

public sealed partial class IngestExecutionService
{
    public Task<IngestResult> ExecuteComicSourceAsync(
        IngestPreparation preparation,
        IngestExecutionPlan plan,
        LibraryFolders folders,
        IComicSourceStagingCapability stagedCapability,
        CancellationToken cancellationToken) =>
        ExecuteComicSourceCoreAsync(
            preparation,
            plan,
            folders,
            stagedCapability,
            stageFactory: null,
            cancellationToken);

    public Task<IngestResult> ExecuteComicSourceAsync(
        IngestPreparation preparation,
        IngestExecutionPlan plan,
        LibraryFolders folders,
        Func<
            IngestOperationRecord,
            CancellationToken,
            Task<IComicSourceStagingCapability>> stageFactory,
        CancellationToken cancellationToken) =>
        ExecuteComicSourceCoreAsync(
            preparation,
            plan,
            folders,
            stagedCapability: null,
            stageFactory,
            cancellationToken);

    private async Task<IngestResult> ExecuteComicSourceCoreAsync(
        IngestPreparation preparation,
        IngestExecutionPlan plan,
        LibraryFolders folders,
        IComicSourceStagingCapability? stagedCapability,
        Func<
            IngestOperationRecord,
            CancellationToken,
            Task<IComicSourceStagingCapability>>? stageFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preparation);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(folders);
        if ((stagedCapability is null) == (stageFactory is null))
        {
            throw new ArgumentException(
                "Exactly one staged capability or stage factory is required.");
        }
        ComicSourceManifest expected =
            preparation.ExpectedComicSourceManifest
            ?? throw new InvalidOperationException(
                "An explicit comic source manifest is required.");
        if (preparation.MediaKind != MediaKind.Comic
            || expected.Kind != ComicSourceKind.ImageDirectory)
        {
            throw new InvalidOperationException(
                "The explicit comic source payload is inconsistent.");
        }

        if (plan.Target is not null
            || plan.Disposition is not
                (IngestDisposition.Create
                    or IngestDisposition.KeepBoth))
        {
            throw new NotSupportedException(
                "Directory comic import currently supports create or keep-both targets only.");
        }

        if (preparation.Input.CleanupFiles.Any(
                file => file.Kind == IngestCleanupKind.InboxSource))
        {
            throw new InvalidOperationException(
                "An explicit directory import retains its selected source.");
        }

        if (IsWithin(
                preparation.SourcePath,
                folders.InboxDirectory))
        {
            throw new InvalidOperationException(
                "Select a comic folder that does not contain the configured Inbox directory.");
        }

        IComicSourceStorage sourceStorage =
            comicSourceStorage
            ?? storage as IComicSourceStorage
            ?? throw new NotSupportedException(
                "The configured storage does not support directory publication.");
        await commitGate.WaitAsync(cancellationToken);
        try
        {
            await using ILibraryLifecycleReadUse lifecycleUse =
                await _lifecycleUseGate.AcquireAsync(
                    plan.ReplacementAssetId,
                    NormalizedTargetPath(plan),
                    cancellationToken);
            lifecycleUse.EnsureActive();
            IngestPreparation operationPreparation =
                preparation with
                {
                    ExpectedComicSourceManifest =
                        expected,
                    ExpectedComicSourceStageOperationId =
                        stagedCapability?.Staged
                            .StageOperationId,
                    ExpectedComicSourceStagingKind =
                        stagedCapability?.StagingKind
                };
            IngestOperationRecord operation = await store.CreateAsync(
                operationPreparation,
                plan,
                cancellationToken);
            await faultInjector.ReachAsync(
                IngestFaultPoint.AfterOperationCreated,
                operation.Id,
                cancellationToken);
            Guid createdOperationId = operation.Id;
            IComicSourceStagingCapability resolvedCapability =
                stagedCapability
                ?? await stageFactory!(
                    operation,
                    cancellationToken);
            StagedComicSource staged =
                resolvedCapability.Staged;
            if (staged.ExpectedManifest.Kind
                    != ComicSourceKind.ImageDirectory
                || !ManifestPayloadsEqual(
                    expected,
                    staged.ExpectedManifest)
                || !Enum.IsDefined(
                    resolvedCapability.StagingKind))
            {
                throw new InvalidOperationException(
                    "The explicit comic source payload is inconsistent.");
            }

            if (stageFactory is null)
            {
                await store.AssignComicSourceStagingAsync(
                    createdOperationId,
                    staged.StageOperationId,
                    resolvedCapability.StagingKind,
                    cancellationToken);
            }

            operation =
                await store.FindActiveAsync(
                    preparation.InboxItemId,
                    cancellationToken)
                ?? throw new StorageIntegrityException(
                    "The created comic ingest operation disappeared.");
            ComicSourcePreCopyRegistration? registration =
                operation.PreCopyRegistration;
            if (operation.Id != createdOperationId
                || operation.ExpectedComicSourceStageOperationId
                    != staged.StageOperationId
                || operation.ExpectedComicSourceStagingKind
                    != resolvedCapability.StagingKind
                || stageFactory is not null
                    && (registration is null
                        || registration.IngestOperationId
                            != createdOperationId
                        || registration.StageOperationId
                            != staged.StageOperationId
                        || registration.StagingKind
                            != resolvedCapability.StagingKind
                        || !ManifestPayloadsEqual(
                            registration.Manifest,
                            expected)))
            {
                throw new StorageIntegrityException(
                    "The comic staging identity is not bound to the created ingest operation before payload copy.");
            }

            await store.MarkStagedAsync(
                operation.Id,
                new StagedFile(
                    staged.FullPath,
                    staged.ExpectedManifest.SourceLength,
                    staged.ExpectedManifest.SourceSha256),
                cancellationToken);
            operation = operation with
            {
                Stage = IngestOperationStage.Staged,
                StagedPath = staged.FullPath
            };
            await faultInjector.ReachAsync(
                IngestFaultPoint.AfterStaged,
                operation.Id,
                cancellationToken);

            CommittedComicSource committed;
            try
            {
                lifecycleUse.EnsureActive();
                committed = await sourceStorage.PublishDirectoryAsync(
                    operation.Id,
                    folders,
                    resolvedCapability,
                    plan.RequestedTargetFilename,
                    cancellationToken);
                try
                {
                    await store.MarkFileCommittedAsync(
                        operation.Id,
                        committed.AsCommittedFile(),
                        cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    await store.MarkFileCommittedAsync(
                        operation.Id,
                        committed.AsCommittedFile(),
                        CancellationToken.None);
                    throw;
                }

                operation = operation with
                {
                    Stage = IngestOperationStage.FileCommitted,
                    TargetFilename = committed.RelativePath
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                return await FailOrdinaryAsync(
                    operation,
                    plan,
                    "ingest.commit_failed",
                    error,
                    cancellationToken);
            }

            await faultInjector.ReachAsync(
                IngestFaultPoint.AfterFileCommitted,
                operation.Id,
                cancellationToken);
            await faultInjector.ReachAsync(
                IngestFaultPoint.BeforeDatabaseCommit,
                operation.Id,
                cancellationToken);

            Guid assetId;
            try
            {
                lifecycleUse.EnsureActive();
                assetId = await store.CommitComicSourceAsync(
                    operation.Id,
                    committed,
                    cancellationToken);
                operation = operation with
                {
                    Stage = IngestOperationStage.DatabaseCommitted,
                    AssetId = assetId
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                logger.LogError(
                    "ComicSourceIngestDatabaseCommitFailed OperationId={OperationId} ErrorCode={ErrorCode}",
                    operation.Id,
                    "ingest.database_failed");
                _ = error;
                return Result(
                    IngestOutcome.Failed,
                    "ingest.database_failed",
                    operation.Id,
                    conflictCaseId: plan.ConflictCaseId);
            }

            await faultInjector.ReachAsync(
                IngestFaultPoint.AfterDatabaseCommit,
                operation.Id,
                cancellationToken);
            await faultInjector.ReachAsync(
                IngestFaultPoint.BeforeCleanup,
                operation.Id,
                cancellationToken);
            lifecycleUse.EnsureActive();
            CleanupResult cleanupResult = await cleanup.CleanupAsync(
                operation,
                folders,
                cancellationToken);
            await faultInjector.ReachAsync(
                IngestFaultPoint.AfterCleanup,
                operation.Id,
                cancellationToken);
            return cleanupResult.Completed
                ? Result(
                    IngestOutcome.Completed,
                    "ingest.completed",
                    operation.Id,
                    assetId,
                    plan.ConflictCaseId)
                : Result(
                    IngestOutcome.CleanupPending,
                    cleanupResult.ErrorCode
                        ?? "ingest.cleanup_failed",
                    operation.Id,
                    assetId,
                    plan.ConflictCaseId);
        }
        finally
        {
            commitGate.Release();
            activity?.Publish(InboxActivityKind.ItemChanged);
        }
    }

    private static bool IsWithin(string root, string candidate)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(root));
        string normalizedCandidate = Path.GetFullPath(candidate);
        string relative = Path.GetRelativePath(
            normalizedRoot,
            normalizedCandidate);
        return relative != ".."
            && !relative.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static bool ManifestPayloadsEqual(
        ComicSourceManifest left,
        ComicSourceManifest right) =>
        left.Kind == right.Kind
        && StringComparer.OrdinalIgnoreCase.Equals(
            left.SourceSha256,
            right.SourceSha256)
        && left.SourceLength == right.SourceLength
        && left.Pages.SequenceEqual(right.Pages)
        && (left.DirectoryFiles is null)
            == (right.DirectoryFiles is null)
        && (left.Directories is null)
            == (right.Directories is null)
        && (left.DirectoryFiles is null
            || left.DirectoryFiles.SequenceEqual(
                right.DirectoryFiles!))
        && (left.Directories is null
            || left.Directories.SequenceEqual(
                right.Directories!))
        && left.PageTimes
            .OrderBy(item => item.Key)
            .SequenceEqual(
                right.PageTimes.OrderBy(item => item.Key));
}
