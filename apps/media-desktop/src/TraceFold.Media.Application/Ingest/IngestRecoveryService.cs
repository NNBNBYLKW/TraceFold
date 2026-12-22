using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Ingest;

namespace TraceFold.Media.Application.Ingest;

public sealed class IngestRecoveryService(
    IIngestStore store,
    IDirectorySettingsStore settingsStore,
    IControlledMediaStorage storage,
    IIngestExecutionService executor,
    ILogger<IngestRecoveryService> logger,
    IIngestCleanupService? cleanup = null,
    IIngestCleanupWorkStore? cleanupWorkStore = null,
    IIngestCleanupSignal? cleanupSignal = null,
    IInboxActivityNotifier? activity = null,
    IMediaTool? mediaTool = null) : IIngestRecoveryService
{
    private readonly IIngestCleanupService cleanupService =
        cleanup ?? new IngestCleanupService(store, storage);

    public async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        LibraryFolders? folders = await settingsStore.LoadAsync(cancellationToken);
        if (folders is null)
        {
            return;
        }

        IReadOnlyList<IngestOperationRecord> incomplete =
            await store.LoadIncompleteAsync(cancellationToken);
        foreach (IngestOperationRecord operation in incomplete)
        {
            if (UserDataRestoreReconfirmationMarker.IsIngest(
                    operation.ErrorCode)
                || operation.Stage is
                IngestOperationStage.RecoveryBlocked
                or IngestOperationStage.CleanupPending)
            {
                continue;
            }

            try
            {
                await ReconcileOneAsync(
                    operation,
                    folders,
                    allowBlockedRetry: false,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                logger.LogError(
                    "IngestRecoveryFailed OperationId={OperationId} Stage={Stage} ErrorCode={ErrorCode}",
                    operation.Id,
                    operation.Stage,
                    "recovery.unexpected_failure");
                IngestOperationRecord? current = await store.FindActiveAsync(
                    operation.InboxItemId,
                    cancellationToken);
                if (current is not null
                    && current.Stage is not
                        (IngestOperationStage.Completed
                            or IngestOperationStage.Failed
                            or IngestOperationStage.RecoveryBlocked))
                {
                    await store.MarkRecoveryBlockedAsync(
                        current.Id,
                        "recovery.unexpected_failure",
                        cancellationToken);
                }
            }
        }

        activity?.Publish(InboxActivityKind.ItemChanged);
    }

    public async Task<RecoveryResult> RetryAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        IngestOperationRecord? operation = await store.FindActiveAsync(
            inboxItemId,
            cancellationToken);
        if (operation is null)
        {
            return new RecoveryResult(
                false,
                "recovery.not_retryable",
                RecoveryResultKind.NotRetryable);
        }

        if (UserDataRestoreReconfirmationMarker.IsIngest(operation.ErrorCode))
        {
            return new RecoveryResult(
                false,
                UserDataRestoreReconfirmationMarker.RecoveryRetryRejected,
                RecoveryResultKind.NotRetryable);
        }

        LibraryFolders? folders = await settingsStore.LoadAsync(cancellationToken);
        if (folders is null
            || operation.Stage is
                IngestOperationStage.Completed
                or IngestOperationStage.Failed
                or IngestOperationStage.CleanupPending)
        {
            return new RecoveryResult(
                false,
                "recovery.not_retryable",
                RecoveryResultKind.NotRetryable);
        }

        bool progressed = await ReconcileOneAsync(
            operation,
            folders,
            allowBlockedRetry: true,
            cancellationToken);
        RecoveryResult result = progressed
            ? new RecoveryResult(
                true,
                "recovery.reconciled",
                RecoveryResultKind.Completed)
            : new RecoveryResult(
                false,
                "recovery.identity_ambiguous",
                RecoveryResultKind.Unknown);
        activity?.Publish(InboxActivityKind.ItemChanged);
        return result;
    }

    public async Task<RecoveryResult> RetryCleanupAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        IngestOperationRecord? operation = await store.FindActiveAsync(
            inboxItemId,
            cancellationToken);
        if (operation is null)
        {
            return new RecoveryResult(
                false,
                "recovery.cleanup_not_retryable",
                RecoveryResultKind.NotRetryable);
        }

        if (UserDataRestoreReconfirmationMarker.IsIngest(operation.ErrorCode))
        {
            return new RecoveryResult(
                false,
                UserDataRestoreReconfirmationMarker.RecoveryRetryRejected,
                RecoveryResultKind.NotRetryable);
        }

        LibraryFolders? folders = await settingsStore.LoadAsync(cancellationToken);
        if (folders is null
            || operation.Stage != IngestOperationStage.CleanupPending)
        {
            return new RecoveryResult(
                false,
                "recovery.cleanup_not_retryable",
                RecoveryResultKind.NotRetryable);
        }

        if (cleanupWorkStore is not null)
        {
            await cleanupWorkStore.ResetCleanupRetryAsync(
                operation.Id,
                cancellationToken);
        }

        CleanupResult cleanupResult = await cleanupService.CleanupAsync(
            operation with { NextCleanupAttemptAtUtc = null },
            folders,
            cancellationToken);
        cleanupSignal?.Signal();
        activity?.Publish(InboxActivityKind.ItemChanged);
        return cleanupResult.Completed
            ? new RecoveryResult(
                true,
                "recovery.cleanup_retried",
                RecoveryResultKind.Completed)
            : new RecoveryResult(
                false,
                cleanupResult.ErrorCode ?? "recovery.cleanup_pending",
                RecoveryResultKind.StillPending);
    }

    private async Task<bool> ReconcileOneAsync(
        IngestOperationRecord initial,
        LibraryFolders folders,
        bool allowBlockedRetry,
        CancellationToken cancellationToken)
    {
        IngestOperationRecord current = initial;
        for (int transition = 0; transition < 4; transition++)
        {
            if (UserDataRestoreReconfirmationMarker.IsIngest(current.ErrorCode))
            {
                return false;
            }

            if (current.Stage is
                IngestOperationStage.Completed or IngestOperationStage.Failed)
            {
                return true;
            }

            bool wasBlocked = current.Stage == IngestOperationStage.RecoveryBlocked;
            if (wasBlocked && !allowBlockedRetry)
            {
                return false;
            }

            IngestOperationRecord effective = wasBlocked
                ? current with
                {
                    Stage = current.RecoveryBlockedFromStage
                        ?? throw new InvalidOperationException(
                            "A blocked recovery has no persisted prior stage.")
                }
                : current;
            if (effective.Stage is
                    IngestOperationStage.DatabaseCommitted
                    or IngestOperationStage.CleanupPending
                && effective.AssetId is null)
            {
                if (!wasBlocked)
                {
                    await store.MarkRecoveryBlockedAsync(
                        effective.Id,
                        "recovery.asset_identity_missing",
                        cancellationToken);
                }

                return false;
            }

            bool typedDirectory =
                effective.ExpectedComicSourceManifest?.Kind
                    == ComicSourceKind.ImageDirectory;
            if (typedDirectory
                && (effective.Stage is
                    IngestOperationStage.Created
                    or IngestOperationStage.Staged)
                && (effective.ExpectedComicSourceStageOperationId
                        is null
                    || effective.PreCopyRegistration is null))
            {
                if (!wasBlocked)
                {
                    await store.MarkRecoveryBlockedAsync(
                        effective.Id,
                        "recovery.directory_stage_identity_missing",
                        cancellationToken);
                }
                return false;
            }

            IngestStorageEvidence storageEvidence =
                await storage.InspectOperationAsync(
                    folders,
                    effective,
                    cancellationToken);
            bool databaseHasNewVersion =
                await store.OperationDatabaseHasNewVersionAsync(
                    effective.Id,
                    cancellationToken);
            var evidence = new IngestRecoveryEvidence(
                effective.Stage,
                effective.Disposition,
                storageEvidence.Source,
                storageEvidence.Staged,
                storageEvidence.Target,
                storageEvidence.Backup,
                effective.BackupState,
                databaseHasNewVersion);
            IngestRecoveryAction action = IngestRecoveryDecision.Decide(evidence);
            if (action == IngestRecoveryAction.Block)
            {
                if (!wasBlocked)
                {
                    await store.MarkRecoveryBlockedAsync(
                        effective.Id,
                        "recovery.identity_ambiguous",
                        cancellationToken);
                }

                return false;
            }

            if (typedDirectory
                && action == IngestRecoveryAction.ResumeExecution)
            {
                if (!wasBlocked)
                {
                    await store.MarkRecoveryBlockedAsync(
                        effective.Id,
                        "recovery.directory_stage_capability_unavailable",
                        cancellationToken);
                }
                return false;
            }

            if (wasBlocked)
            {
                await store.ResumeRecoveryAsync(
                    effective.Id,
                    cancellationToken);
                current = await ReloadAsync(effective, cancellationToken);
            }
            else
            {
                current = effective;
            }

            switch (action)
            {
                case IngestRecoveryAction.ResumeExecution:
                    await executor.ResumeAsync(
                        current,
                        folders,
                        cancellationToken);
                    return true;

                case IngestRecoveryAction.RestoreBackup:
                    await RestoreAndAbandonAsync(
                        current,
                        folders,
                        cancellationToken);
                    return true;

                case IngestRecoveryAction.CommitDatabase:
                    if (typedDirectory)
                    {
                        await store.CommitComicSourceAsync(
                            current.Id,
                            ToCommittedComicSource(
                                current,
                                storageEvidence.Target),
                            cancellationToken);
                    }
                    else
                    {
                        var committed = ToCommitted(
                            current,
                            folders);
                        AudioTechnicalMetadata? audioMetadata = null;
                        if (mediaTool is not null)
                        {
                            IngestCandidate? candidate =
                                await store.LoadCandidateAsync(
                                    current.InboxItemId,
                                    cancellationToken);
                            if (candidate is not null)
                            {
                                audioMetadata =
                                    await AudioIngestMetadataProbe
                                        .TryReadAsync(
                                            candidate.MediaKind,
                                            committed,
                                            folders,
                                            storage,
                                            mediaTool,
                                            error => logger.LogWarning(
                                                "AudioTechnicalMetadataRecoveryProbeUnknown OperationId={OperationId} ErrorCode={ErrorCode} ExceptionType={ExceptionType}",
                                                current.Id,
                                                "audio.ingest_recovery_probe_unknown",
                                                error.GetType().FullName),
                                            cancellationToken);
                            }
                        }
                        await store.CommitAssetWithAudioMetadataAsync(
                            current.Id,
                            committed,
                            audioMetadata,
                            cancellationToken);
                    }
                    current = await ReloadAsync(current, cancellationToken);
                    continue;

                case IngestRecoveryAction.Cleanup:
                    await cleanupService.CleanupAsync(
                        current,
                        folders,
                        cancellationToken);
                    return true;

                case IngestRecoveryAction.AbandonForRetry:
                    if (typedDirectory)
                    {
                        await storage.CleanupComicSourceStagingAsync(
                            folders,
                            current,
                            cancellationToken);
                    }
                    else
                    {
                        await storage.CleanupTemporaryFilesAsync(
                            current.Id,
                            folders,
                            cancellationToken);
                    }
                    await store.AbandonForRetryAsync(
                        current.Id,
                        cancellationToken);
                    return true;

                default:
                    throw new InvalidOperationException(
                        $"Unsupported recovery action {action}.");
            }
        }

        throw new InvalidOperationException(
            "Ingest recovery exceeded its finite transition limit.");
    }

    private async Task RestoreAndAbandonAsync(
        IngestOperationRecord operation,
        LibraryFolders folders,
        CancellationToken cancellationToken)
    {
        LibraryFileSnapshot target = ToTarget(operation, folders);
        ReplacementBackup backup = ToBackup(operation, folders);
        await storage.RestoreBackupAsync(
            operation.Id,
            folders,
            target,
            backup,
            cancellationToken);
        await store.MarkBackupRestoredAsync(
            operation.Id,
            cancellationToken);
        await storage.CleanupTemporaryFilesAsync(
            operation.Id,
            folders,
            cancellationToken);
        await store.AbandonForRetryAsync(
            operation.Id,
            cancellationToken);
    }

    private async Task<IngestOperationRecord> ReloadAsync(
        IngestOperationRecord operation,
        CancellationToken cancellationToken) =>
        await store.FindActiveAsync(operation.InboxItemId, cancellationToken)
            ?? throw new InvalidOperationException(
                "The active ingest operation disappeared during recovery.");

    private static CommittedFile ToCommitted(
        IngestOperationRecord operation,
        LibraryFolders folders) =>
        new(
            Path.Combine(folders.LibraryDirectory, operation.TargetFilename),
            operation.TargetFilename,
            operation.SourceSize,
            operation.SourceSha256);

    private static CommittedComicSource
        ToCommittedComicSource(
            IngestOperationRecord operation,
            ObservedFileIdentity target)
    {
        ComicSourceManifest manifest =
            operation.ExpectedComicSourceManifest
            ?? throw new InvalidOperationException(
                "A typed comic recovery has no expected manifest.");
        Guid stageOperationId =
            operation.ExpectedComicSourceStageOperationId
            ?? throw new InvalidOperationException(
                "A typed comic recovery has no staging operation id.");
        string fullPath =
            target.FullPath
            ?? throw new InvalidOperationException(
                "A typed comic recovery target has no path.");
        return new CommittedComicSource(
            stageOperationId,
            fullPath,
            operation.TargetFilename,
            manifest);
    }

    private static LibraryFileSnapshot ToTarget(
        IngestOperationRecord operation,
        LibraryFolders folders)
    {
        string relativePath = operation.ExpectedTargetRelativePath
            ?? throw new InvalidOperationException(
                "A replacement recovery has no target path.");
        return new LibraryFileSnapshot(
            Path.Combine(folders.LibraryDirectory, relativePath),
            relativePath,
            operation.ExpectedTargetSize
                ?? throw new InvalidOperationException(
                    "A replacement recovery has no target size."),
            operation.ExpectedTargetLastWriteTimeUtc
                ?? throw new InvalidOperationException(
                    "A replacement recovery has no target timestamp."),
            operation.ExpectedTargetSha256
                ?? throw new InvalidOperationException(
                    "A replacement recovery has no target hash."));
    }

    private static ReplacementBackup ToBackup(
        IngestOperationRecord operation,
        LibraryFolders folders)
    {
        string relativePath = operation.BackupRelativePath
            ?? throw new InvalidOperationException(
                "A replacement recovery has no backup path.");
        return new ReplacementBackup(
            Path.Combine(folders.LibraryDirectory, relativePath),
            relativePath,
            operation.BackupSize
                ?? throw new InvalidOperationException(
                    "A replacement recovery has no backup size."),
            operation.BackupSha256
                ?? throw new InvalidOperationException(
                    "A replacement recovery has no backup hash."));
    }
}
