using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Storage;

namespace TraceFold.Media.Application.Ingest;

public sealed class IngestCleanupService(
    IIngestStore store,
    IControlledMediaStorage storage,
    ILogger<IngestCleanupService>? logger = null,
    IIngestFaultInjector? faultInjector = null,
    IIngestCleanupWorkStore? workStore = null,
    TimeProvider? timeProvider = null,
    IIngestCleanupSignal? signal = null,
    IInboxActivityNotifier? activity = null) : IIngestCleanupService
{
    private readonly IIngestFaultInjector faultInjector =
        faultInjector ?? new NoOpIngestFaultInjector();

    public async Task<CleanupResult> CleanupAsync(
        IngestOperationRecord operation,
        LibraryFolders folders,
        CancellationToken cancellationToken)
    {
        try
        {
            return await CleanupCoreAsync(operation, folders, cancellationToken);
        }
        finally
        {
            activity?.Publish(InboxActivityKind.ItemChanged);
        }
    }

    private async Task<CleanupResult> CleanupCoreAsync(
        IngestOperationRecord operation,
        LibraryFolders folders,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<IngestCleanupEntryRecord> persisted =
            await store.LoadCleanupEntriesAsync(
                operation.Id,
                cancellationToken);
        bool typedDirectory =
            operation.ExpectedComicSourceManifest?.Kind
                == ComicSourceKind.ImageDirectory;
        IReadOnlyList<IngestCleanupEntryRecord> entries =
            persisted.Count == 0 && !typedDirectory
                ? [LegacyEntry(operation)]
                : persisted;
        foreach (IngestCleanupEntryRecord entry in entries.Where(item =>
                     !item.Completed
                     && item.RetainedForReconciliationId is null))
        {
            SourceDeleteResult result;
            try
            {
                result = await storage.DeleteCleanupFileIfMatchesAsync(
                    folders,
                    entry.File,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                TryLogBestEffort(() =>
                    logger?.LogError(
                        "IngestCleanupEntryFailed OperationId={OperationId} EntryId={EntryId} Phase={Phase} CleanupKind={CleanupKind} ErrorCode={ErrorCode} ExceptionType={ExceptionType} HResult={HResult}",
                        operation.Id,
                        entry.Id,
                        "delete-cleanup-entry",
                        entry.File.Kind,
                        "ingest.cleanup_failed",
                        exception.GetType().FullName ?? "Unknown",
                        exception.HResult));
                return await PendingAsync(
                    operation,
                    "ingest.cleanup_failed",
                    cancellationToken);
            }

            if (result.Outcome == SourceDeleteOutcome.SourceChanged)
            {
                return await PendingAsync(
                    operation,
                    "ingest.cleanup_source_changed",
                    cancellationToken);
            }

            if (entry.Id != Guid.Empty)
            {
                await store.MarkCleanupEntryCompletedAsync(
                    operation.Id,
                    entry.Id,
                    cancellationToken);
                await faultInjector.ReachAsync(
                    IngestFaultPoint.AfterCleanupEntry,
                    operation.Id,
                    cancellationToken);
            }
        }

        try
        {
            if (typedDirectory)
            {
                await storage.CleanupComicSourceStagingAsync(
                    folders,
                    operation,
                    cancellationToken);
            }
            else
            {
                await storage.CleanupTemporaryFilesAsync(
                    operation.Id,
                    folders,
                    cancellationToken);
            }
            await store.CompleteAsync(operation.Id, cancellationToken);
            return new CleanupResult(true, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            string phase = typedDirectory
                ? "comic-source-staging"
                : "temporary-files";
            TryLogBestEffort(() =>
                logger?.LogError(
                    "IngestTemporaryCleanupFailed OperationId={OperationId} Phase={Phase} ErrorCode={ErrorCode} ExceptionType={ExceptionType} HResult={HResult}",
                    operation.Id,
                    phase,
                    "ingest.cleanup_failed",
                    exception.GetType().FullName ?? "Unknown",
                    exception.HResult));
            return await PendingAsync(
                operation,
                "ingest.cleanup_failed",
                cancellationToken);
        }
    }

    private async Task<CleanupResult> PendingAsync(
        IngestOperationRecord operation,
        string errorCode,
        CancellationToken cancellationToken)
    {
        if (workStore is null)
        {
            await store.MarkCleanupPendingAsync(
                operation.Id,
                errorCode,
                cancellationToken);
        }
        else
        {
            int failureCount = checked(operation.CleanupAttemptCount + 1);
            TimeSpan? delay = CleanupRetrySchedule.DelayAfterFailure(failureCount);
            DateTimeOffset? nextAttemptAtUtc = delay is null
                ? null
                : (timeProvider ?? TimeProvider.System).GetUtcNow() + delay.Value;
            await workStore.ScheduleCleanupRetryAsync(
                operation.Id,
                errorCode,
                failureCount,
                nextAttemptAtUtc,
                cancellationToken);
            signal?.Signal();
        }

        return new CleanupResult(false, errorCode);
    }

    private static void TryLogBestEffort(Action write)
    {
        try
        {
            write();
        }
        catch
        {
            // Logging must not alter cleanup state or retry scheduling.
        }
    }

    private static IngestCleanupEntryRecord LegacyEntry(
        IngestOperationRecord operation) =>
        new(
            Guid.Empty,
            operation.Id,
            new IngestCleanupFile(
                IngestCleanupKind.InboxSource,
                operation.SourcePath,
                operation.SourceSize,
                operation.SourceSha256),
            false);
}
