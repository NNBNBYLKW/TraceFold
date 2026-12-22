using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Ingest;
using Xunit;

namespace TraceFold.Media.Application.Tests.Ingest;

public sealed class IngestCleanupServiceTests
{
    [Theory]
    [InlineData(IngestCleanupKind.InboxSource)]
    [InlineData(IngestCleanupKind.ProcessingOutput)]
    [InlineData(IngestCleanupKind.ReplacementBackup)]
    public async Task Locked_cleanup_kind_schedules_the_exact_first_retry(
        IngestCleanupKind kind)
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-08-24T09:00:00Z");
        IngestOperationRecord operation = Operation();
        var store = new CleanupStore(
            [Entry(operation.Id, kind, "C:/controlled/locked.bin")]);
        var signal = new CleanupSignal();
        var cleanup = new IngestCleanupService(
            store,
            new ThrowingCleanupStorage(new IOException("locked")),
            workStore: store,
            timeProvider: new FixedTimeProvider(now),
            signal: signal);

        CleanupResult result = await cleanup.CleanupAsync(
            operation,
            new LibraryFolders("C:/inbox", "C:/library", "C:/work"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Completed);
        Assert.Equal(1, store.ScheduledFailureCount);
        Assert.Equal(now.AddSeconds(30), store.ScheduledAtUtc);
        Assert.Equal("ingest.cleanup_failed", store.ScheduledErrorCode);
        Assert.Equal(1, signal.Count);
    }

    [Fact]
    public async Task Entry_cleanup_exception_logs_only_safe_fields_and_stays_pending()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-08-24T09:00:00Z");
        IngestOperationRecord operation = Operation();
        const string pathSentinel = "C:/controlled/private-source.bin";
        const string messageSentinel = "PRIVATE_EXCEPTION_MESSAGE";
        IngestCleanupEntryRecord entry = Entry(
            operation.Id,
            IngestCleanupKind.InboxSource,
            pathSentinel);
        var store = new CleanupStore([entry]);
        var logger = new RecordingLogger<IngestCleanupService>();
        var error = new IOException(messageSentinel);
        var signal = new CleanupSignal();
        var cleanup = new IngestCleanupService(
            store,
            new ThrowingCleanupStorage(error),
            logger,
            workStore: store,
            timeProvider: new FixedTimeProvider(now),
            signal: signal);

        CleanupResult result = await cleanup.CleanupAsync(
            operation,
            new LibraryFolders("C:/inbox", "C:/library", "C:/work"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Completed);
        Assert.Equal("ingest.cleanup_failed", result.ErrorCode);
        Assert.Equal(1, store.ScheduledFailureCount);
        Assert.Equal(now.AddSeconds(30), store.ScheduledAtUtc);
        Assert.Equal("ingest.cleanup_failed", store.ScheduledErrorCode);
        Assert.Equal(1, signal.Count);
        string message = Assert.Single(logger.Messages);
        Assert.Contains(
            $"OperationId={operation.Id}",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"EntryId={entry.Id}",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "Phase=delete-cleanup-entry",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "CleanupKind=InboxSource",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "ExceptionType=System.IO.IOException",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"HResult={error.HResult}",
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            messageSentinel,
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            pathSentinel,
            message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Null(Assert.Single(logger.Exceptions));
    }

    [Fact]
    public async Task Temporary_cleanup_exception_logs_safe_phase_and_stays_pending()
    {
        IngestOperationRecord operation = Operation();
        const string messageSentinel = "PRIVATE_TEMPORARY_MESSAGE";
        var store = new CleanupStore(
            [Entry(operation.Id, IngestCleanupKind.InboxSource, "C:/inbox/file")]);
        var logger = new RecordingLogger<IngestCleanupService>();
        var error = new IOException(messageSentinel);
        var cleanup = new IngestCleanupService(
            store,
            new TemporaryThrowingCleanupStorage(error),
            logger,
            workStore: store,
            timeProvider: TimeProvider.System);

        CleanupResult result = await cleanup.CleanupAsync(
            operation,
            new LibraryFolders("C:/inbox", "C:/library", "C:/work"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Completed);
        Assert.Equal("ingest.cleanup_failed", result.ErrorCode);
        Assert.Equal(1, store.ScheduledFailureCount);
        Assert.Equal("ingest.cleanup_failed", store.ScheduledErrorCode);
        string message = Assert.Single(logger.Messages);
        Assert.Contains(
            "Phase=temporary-files",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "ExceptionType=System.IO.IOException",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"HResult={error.HResult}",
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            messageSentinel,
            message,
            StringComparison.Ordinal);
        Assert.Null(Assert.Single(logger.Exceptions));
    }

    [Fact]
    public async Task Throwing_logger_does_not_interrupt_pending_or_retry_schedule()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-08-24T09:00:00Z");
        IngestOperationRecord operation = Operation();
        var store = new CleanupStore(
            [Entry(operation.Id, IngestCleanupKind.InboxSource, "C:/inbox/file")]);
        var signal = new CleanupSignal();
        var cleanup = new IngestCleanupService(
            store,
            new ThrowingCleanupStorage(new IOException("locked")),
            new ThrowingLogger<IngestCleanupService>(),
            workStore: store,
            timeProvider: new FixedTimeProvider(now),
            signal: signal);

        CleanupResult result = await cleanup.CleanupAsync(
            operation,
            new LibraryFolders("C:/inbox", "C:/library", "C:/work"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Completed);
        Assert.Equal("ingest.cleanup_failed", result.ErrorCode);
        Assert.Equal(1, store.ScheduledFailureCount);
        Assert.Equal(now.AddSeconds(30), store.ScheduledAtUtc);
        Assert.Equal("ingest.cleanup_failed", store.ScheduledErrorCode);
        Assert.Equal(1, signal.Count);
    }

    [Fact]
    public async Task Missing_source_is_completed_without_scheduling_retry()
    {
        IngestOperationRecord operation = Operation();
        var store = new CleanupStore(
            [Entry(operation.Id, IngestCleanupKind.InboxSource, "C:/inbox/missing")]);
        var cleanup = new IngestCleanupService(
            store,
            new CleanupStorage(SourceDeleteOutcome.SourceMissing),
            workStore: store,
            timeProvider: TimeProvider.System);

        CleanupResult result = await cleanup.CleanupAsync(
            operation,
            new LibraryFolders("C:/inbox", "C:/library", "C:/work"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Completed);
        Assert.Single(store.CompletedCleanupEntryIds);
        Assert.Null(store.ScheduledFailureCount);
    }

    [Fact]
    public async Task Cancellation_is_propagated_without_scheduling_retry()
    {
        IngestOperationRecord operation = Operation();
        var store = new CleanupStore(
            [Entry(operation.Id, IngestCleanupKind.InboxSource, "C:/inbox/file")]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cleanup = new IngestCleanupService(
            store,
            new ThrowingCleanupStorage(
                new OperationCanceledException(cancellation.Token)),
            workStore: store);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cleanup.CleanupAsync(operation, new LibraryFolders(
                "C:/inbox", "C:/library", "C:/work"), cancellation.Token));

        Assert.Null(store.ScheduledFailureCount);
    }

    [Fact]
    public async Task Cleanup_marks_each_entry_only_after_deleted_or_already_missing()
    {
        IngestOperationRecord operation = Operation();
        IngestCleanupEntryRecord[] entries =
        [
            Entry(operation.Id, IngestCleanupKind.InboxSource, "C:/inbox/a.mp4"),
            Entry(operation.Id, IngestCleanupKind.InboxSource, "C:/inbox/a.m4a"),
            Entry(operation.Id, IngestCleanupKind.ProcessingOutput, "C:/work/output.mp4")
        ];
        var store = new CleanupStore(entries);
        var storage = new CleanupStorage(
            SourceDeleteOutcome.Deleted,
            SourceDeleteOutcome.SourceMissing,
            SourceDeleteOutcome.SourceChanged);
        var cleanup = new IngestCleanupService(store, storage);

        CleanupResult result = await cleanup.CleanupAsync(
            operation,
            new LibraryFolders("C:/inbox", "C:/library", "C:/work"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Completed);
        Assert.Equal(2, store.CompletedCleanupEntryIds.Count);
        Assert.Equal("ingest.cleanup_source_changed", result.ErrorCode);
    }

    [Fact]
    public async Task Retained_reconciliation_backup_is_not_deleted_and_cleanup_completes()
    {
        IngestOperationRecord operation = Operation();
        var store = new CleanupStore(
        [
            Entry(
                operation.Id,
                IngestCleanupKind.ReplacementBackup,
                "C:/work/prior.cbz",
                Guid.NewGuid())
        ]);
        var cleanup = new IngestCleanupService(
            store,
            new CleanupStorage(),
            workStore: store);

        CleanupResult result = await cleanup.CleanupAsync(
            operation,
            new LibraryFolders("C:/inbox", "C:/library", "C:/work"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Completed);
        Assert.Empty(store.CompletedCleanupEntryIds);
        Assert.Contains(operation.Id, store.CompletedOperationIds);
    }

    [Fact]
    public async Task Typed_directory_cleanup_uses_owned_staging_not_legacy_source_entry()
    {
        IngestOperationRecord operation = Operation() with
        {
            ExpectedComicSourceManifest =
                DirectoryManifest(),
            ExpectedComicSourceStageOperationId =
                Guid.NewGuid(),
            ExpectedComicSourceStagingKind =
                ComicSourceStagingKind.LibraryIncoming
        };
        var store = new CleanupStore([]);
        var storage = new CleanupStorage();
        var cleanup = new IngestCleanupService(store, storage);

        CleanupResult result = await cleanup.CleanupAsync(
            operation,
            new LibraryFolders(
                "C:/inbox",
                "C:/library",
                "C:/work"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Completed);
        Assert.True(storage.TypedDirectoryCleanup);
        Assert.Empty(store.CompletedCleanupEntryIds);
        Assert.Contains(
            operation.Id,
            store.CompletedOperationIds);
    }

    private static IngestOperationRecord Operation() =>
        new(
            Guid.NewGuid(), Guid.NewGuid(), IngestOperationStage.DatabaseCommitted,
            IngestDisposition.Create, null,
            "C:/work/output.mp4", 3, DateTimeOffset.UtcNow, new string('A', 64),
            "output.mp4", null, Guid.NewGuid(), null, null, null, null, null, null,
            IngestBackupState.NotRequired, null, null, null, null, null, 0, null);

    private static IngestCleanupEntryRecord Entry(
        Guid operationId,
        IngestCleanupKind kind,
        string path,
        Guid? retainedForReconciliationId = null) =>
        new(
            Guid.NewGuid(),
            operationId,
            new IngestCleanupFile(kind, path, 3, new string('A', 64)),
            false,
            retainedForReconciliationId);

    private static ComicSourceManifest DirectoryManifest()
    {
        string hash = new('A', 64);
        return ComicSourceManifest.FromDirectory(
            [new ComicDirectoryFile("1.png", 1, hash)],
            [],
            [
                new ComicContentPage(
                    ComicDirectoryIdentity.PageId("1.png", hash),
                    "1.png",
                    0,
                    ComicImageFormat.Png,
                    1,
                    hash,
                    1,
                    1,
                    null)
            ]);
    }

    private sealed class CleanupStore(IReadOnlyList<IngestCleanupEntryRecord> entries)
        : IIngestStore, IIngestCleanupWorkStore
    {
        public List<Guid> CompletedCleanupEntryIds { get; } = [];

        public List<Guid> CompletedOperationIds { get; } = [];

        public int? ScheduledFailureCount { get; private set; }

        public DateTimeOffset? ScheduledAtUtc { get; private set; }

        public string? ScheduledErrorCode { get; private set; }

        public Task<IReadOnlyList<IngestCleanupEntryRecord>> LoadCleanupEntriesAsync(Guid operationId, CancellationToken cancellationToken) => Task.FromResult(entries);
        public Task MarkCleanupEntryCompletedAsync(Guid operationId, Guid entryId, CancellationToken cancellationToken)
        {
            CompletedCleanupEntryIds.Add(entryId);
            return Task.CompletedTask;
        }
        public Task MarkCleanupPendingAsync(Guid operationId, string errorCode, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CompleteAsync(Guid operationId, CancellationToken cancellationToken)
        {
            CompletedOperationIds.Add(operationId);
            return Task.CompletedTask;
        }
        public Task ScheduleCleanupRetryAsync(Guid operationId, string errorCode, int failureCount, DateTimeOffset? nextAttemptAtUtc, CancellationToken cancellationToken)
        {
            ScheduledErrorCode = errorCode;
            ScheduledFailureCount = failureCount;
            ScheduledAtUtc = nextAttemptAtUtc;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<IngestOperationRecord>> LoadDueCleanupAsync(DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DateTimeOffset?> FindNextCleanupDueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ResetCleanupRetryAsync(Guid operationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IngestCandidate?> LoadCandidateAsync(Guid inboxItemId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IngestOperationRecord?> FindActiveAsync(Guid inboxItemId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IngestOperationRecord> CreateAsync(IngestPreparation preparation, IngestExecutionPlan plan, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkStagedAsync(Guid operationId, StagedFile staged, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AbandonForRetryAsync(Guid operationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkFileCommittedAsync(Guid operationId, CommittedFile committed, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Guid> CommitAssetAsync(Guid operationId, CommittedFile committed, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task FailAsync(Guid operationId, string errorCode, bool isRetryable, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<IngestOperationRecord>> LoadIncompleteAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class CleanupStorage(params SourceDeleteOutcome[] outcomes)
        : IControlledMediaStorage
    {
        private readonly Queue<SourceDeleteOutcome> outcomes = new(outcomes);

        public bool TypedDirectoryCleanup { get; private set; }

        public Task<SourceDeleteResult> DeleteCleanupFileIfMatchesAsync(LibraryFolders folders, IngestCleanupFile cleanupFile, CancellationToken cancellationToken) =>
            Task.FromResult(new SourceDeleteResult(outcomes.Dequeue()));
        public Task CleanupTemporaryFilesAsync(Guid operationId, LibraryFolders folders, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CleanupComicSourceStagingAsync(
            LibraryFolders folders,
            IngestOperationRecord operation,
            CancellationToken cancellationToken)
        {
            TypedDirectoryCleanup = true;
            return Task.CompletedTask;
        }
        public Task<bool> TargetExistsAsync(LibraryFolders folders, string targetFilename, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StagedFile> StageAsync(Guid operationId, LibraryFolders folders, string sourcePath, string expectedSha256, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CommittedFile> CommitAsync(Guid operationId, LibraryFolders folders, StagedFile staged, string targetFilename, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SourceDeleteResult> DeleteSourceIfMatchesAsync(LibraryFolders folders, string sourcePath, long expectedSize, string expectedSha256, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> VerifyCommittedAsync(LibraryFolders folders, CommittedFile committed, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ThrowingCleanupStorage(Exception error)
        : IControlledMediaStorage
    {
        public Task<SourceDeleteResult> DeleteCleanupFileIfMatchesAsync(
            LibraryFolders folders,
            IngestCleanupFile cleanupFile,
            CancellationToken cancellationToken) =>
            Task.FromException<SourceDeleteResult>(error);

        public Task<bool> TargetExistsAsync(LibraryFolders folders, string targetFilename, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StagedFile> StageAsync(Guid operationId, LibraryFolders folders, string sourcePath, string expectedSha256, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CommittedFile> CommitAsync(Guid operationId, LibraryFolders folders, StagedFile staged, string targetFilename, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SourceDeleteResult> DeleteSourceIfMatchesAsync(LibraryFolders folders, string sourcePath, long expectedSize, string expectedSha256, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> VerifyCommittedAsync(LibraryFolders folders, CommittedFile committed, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CleanupTemporaryFilesAsync(Guid operationId, LibraryFolders folders, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TemporaryThrowingCleanupStorage(Exception error)
        : IControlledMediaStorage
    {
        public Task<SourceDeleteResult> DeleteCleanupFileIfMatchesAsync(
            LibraryFolders folders,
            IngestCleanupFile cleanupFile,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SourceDeleteResult(SourceDeleteOutcome.Deleted));

        public Task<bool> TargetExistsAsync(LibraryFolders folders, string targetFilename, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StagedFile> StageAsync(Guid operationId, LibraryFolders folders, string sourcePath, string expectedSha256, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CommittedFile> CommitAsync(Guid operationId, LibraryFolders folders, StagedFile staged, string targetFilename, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SourceDeleteResult> DeleteSourceIfMatchesAsync(LibraryFolders folders, string sourcePath, long expectedSize, string expectedSha256, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> VerifyCommittedAsync(LibraryFolders folders, CommittedFile committed, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CleanupTemporaryFilesAsync(Guid operationId, LibraryFolders folders, CancellationToken cancellationToken) => Task.FromException(error);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public List<Exception?> Exceptions { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            Exceptions.Add(exception);
        }
    }

    private sealed class ThrowingLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            throw new InvalidOperationException("logger failure");
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CleanupSignal : IIngestCleanupSignal
    {
        public int Count { get; private set; }

        public void Signal() => Count++;

        public Task WaitAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
