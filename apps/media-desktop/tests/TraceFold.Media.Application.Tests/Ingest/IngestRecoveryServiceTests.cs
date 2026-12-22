using Microsoft.Extensions.Logging.Abstractions;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Ingest;
using Xunit;

namespace TraceFold.Media.Application.Tests.Ingest;

public sealed class IngestRecoveryServiceTests
{
    private static readonly LibraryFolders Folders = new(
        "C:/inbox",
        "C:/library",
        "C:/work");

    [Fact]
    public async Task File_committed_with_verified_target_commits_once_and_reconciles_idempotently()
    {
        IngestOperationRecord operation = Operation(IngestOperationStage.FileCommitted);
        var fixture = new RecoveryFixture(
            operation,
            Evidence(
                source: FileIdentityKind.ExpectedSource,
                staged: FileIdentityKind.ExpectedStaged,
                target: FileIdentityKind.ExpectedNew));

        await fixture.Service.ReconcileAsync(TestContext.Current.CancellationToken);
        Guid firstAssetId = fixture.Store.Saved.AssetId!.Value;
        await fixture.Service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(IngestOperationStage.Completed, fixture.Store.Saved.Stage);
        Assert.Equal(firstAssetId, fixture.Store.Saved.AssetId);
        Assert.Equal(1, fixture.Store.AssetCommitCount);
        Assert.Equal(1, fixture.Cleanup.Calls);
    }

    [Fact]
    public async Task File_committed_audio_recovery_reprobes_and_passes_metadata_to_asset_commit()
    {
        string targetFilename =
            Guid.NewGuid().ToString("N") + ".mp3";
        IngestOperationRecord operation =
            Operation(IngestOperationStage.FileCommitted) with
            {
                TargetFilename = targetFilename
            };
        AudioTechnicalMetadata metadata = new(
            null,
            null,
            new AudioTagMetadata(
                "Recovered artist",
                AudioMetadataOrigin.FfprobeStreamTags),
            null,
            null,
            null,
            TimeSpan.FromSeconds(2),
            128_000,
            "flac",
            44_100,
            1);
        var tool = new ProbeTool(
            new MediaProbeResult(
                TimeSpan.FromSeconds(2),
                [new MediaStreamInfo(
                    "audio",
                    TimeSpan.FromSeconds(2))],
                metadata));
        var fixture = new RecoveryFixture(
            operation,
            Evidence(target: FileIdentityKind.ExpectedNew),
            tool);
        fixture.Store.Candidate = new IngestCandidate(
            operation.InboxItemId,
            TraceFold.Media.Domain.Inbox.InboxItemState.Ingesting,
            TraceFold.Media.Application.Intake.MediaKind.Audio,
            targetFilename,
            null,
            [],
            TraceFold.Media.Domain.Metadata.MetadataSelection.Create(
                null,
                [],
                null,
                []),
            0);

        await fixture.Service.ReconcileAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, fixture.Store.AssetCommitCount);
        Assert.Equal(1, fixture.Store.AudioMetadataCommitCount);
        Assert.Same(metadata, fixture.Store.AudioMetadata);
        Assert.Equal(
            Path.Combine(Folders.LibraryDirectory, targetFilename),
            Assert.Single(tool.ProbedPaths));
    }

    [Theory]
    [InlineData("before-false")]
    [InlineData("after-false")]
    [InlineData("probe-failure-after-false")]
    public async Task File_committed_audio_identity_failure_blocks_recovery_commit(
        string failureMode)
    {
        string targetFilename =
            Guid.NewGuid().ToString("N") + ".mp3";
        IngestOperationRecord operation =
            Operation(IngestOperationStage.FileCommitted) with
            {
                TargetFilename = targetFilename
            };
        ProbeTool tool = new(
            new MediaProbeResult(
                TimeSpan.FromSeconds(2),
                [new MediaStreamInfo(
                    "audio",
                    TimeSpan.FromSeconds(2))],
                null));
        var fixture = new RecoveryFixture(
            operation,
            Evidence(target: FileIdentityKind.ExpectedNew),
            tool);
        fixture.Store.Candidate = new IngestCandidate(
            operation.InboxItemId,
            TraceFold.Media.Domain.Inbox.InboxItemState.Ingesting,
            TraceFold.Media.Application.Intake.MediaKind.Audio,
            targetFilename,
            null,
            [],
            TraceFold.Media.Domain.Metadata.MetadataSelection.Create(
                null,
                [],
                null,
                []),
            0);
        if (failureMode == "before-false")
        {
            fixture.Storage.QueueVerify(false);
        }
        else
        {
            fixture.Storage.QueueVerify(true, false);
            if (failureMode == "probe-failure-after-false")
            {
                tool.Failure = new MediaToolException(
                    "processing.probe_failed",
                    string.Empty);
            }
        }

        await fixture.Service.ReconcileAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            IngestOperationStage.RecoveryBlocked,
            fixture.Store.Saved.Stage);
        Assert.Equal(0, fixture.Store.AssetCommitCount);
        Assert.Equal(0, fixture.Store.AudioMetadataCommitCount);
    }

    [Fact]
    public async Task File_committed_directory_uses_typed_commit_not_file_commit()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.FileCommitted) with
        {
            ExpectedComicSourceManifest =
                DirectoryManifest(),
            ExpectedComicSourceStageOperationId =
                Guid.NewGuid(),
            ExpectedComicSourceStagingKind =
                ComicSourceStagingKind.TemporaryWork
        };
        var targetIdentity = new ObservedFileIdentity(
            FileIdentityKind.ExpectedNew,
            Path.Combine(Folders.LibraryDirectory, operation.TargetFilename),
            operation.SourceSize,
            operation.SourceSha256);
        var fixture = new RecoveryFixture(
            operation,
            new IngestStorageEvidence(
                Identity(FileIdentityKind.ExpectedSource),
                Identity(FileIdentityKind.ExpectedStaged),
                targetIdentity,
                Identity(FileIdentityKind.Absent)));

        await fixture.Service.ReconcileAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(0, fixture.Store.AssetCommitCount);
        Assert.Equal(1, fixture.Store.ComicCommitCount);
        Assert.Equal(
            IngestOperationStage.Completed,
            fixture.Store.Saved.Stage);
    }

    [Fact]
    public async Task Directory_before_target_commit_is_blocked_without_generic_resume()
    {
        ComicSourcePreCopyRegistration registration =
            StageRegistration();
        IngestOperationRecord operation = Operation(
            IngestOperationStage.Staged) with
        {
            ExpectedComicSourceManifest =
                registration.Manifest,
            ExpectedComicSourceStageOperationId =
                registration.StageOperationId,
            ExpectedComicSourceStagingKind =
                registration.StagingKind,
            PreCopyRegistration =
                registration
        };
        var fixture = new RecoveryFixture(
            operation,
            Evidence(
                source: FileIdentityKind.ExpectedSource,
                staged: FileIdentityKind.ExpectedStaged,
                target: FileIdentityKind.Absent));

        await fixture.Service.ReconcileAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            IngestOperationStage.RecoveryBlocked,
            fixture.Store.Saved.Stage);
        Assert.Equal(
            "recovery.directory_stage_capability_unavailable",
            fixture.Store.Saved.ErrorCode);
        Assert.Equal(0, fixture.Executor.ResumeCalls);
    }

    [Fact]
    public async Task Directory_created_without_stage_identity_is_blocked()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.Created) with
        {
            ExpectedComicSourceManifest =
                DirectoryManifest()
        };
        var fixture = new RecoveryFixture(
            operation,
            Evidence(
                source: FileIdentityKind.ExpectedSource,
                staged: FileIdentityKind.Absent,
                target: FileIdentityKind.Absent));

        await fixture.Service.ReconcileAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            IngestOperationStage.RecoveryBlocked,
            fixture.Store.Saved.Stage);
        Assert.Equal(
            "recovery.directory_stage_identity_missing",
            fixture.Store.Saved.ErrorCode);
        Assert.Equal(0, fixture.Storage.InspectCount);
        Assert.Equal(0, fixture.Executor.ResumeCalls);
    }

    [Fact]
    public async Task Unknown_target_identity_is_blocked_without_storage_mutation()
    {
        IngestOperationRecord operation = Operation(IngestOperationStage.FileCommitted);
        var fixture = new RecoveryFixture(
            operation,
            Evidence(target: FileIdentityKind.Unknown));

        await fixture.Service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(IngestOperationStage.RecoveryBlocked, fixture.Store.Saved.Stage);
        Assert.Equal(
            IngestOperationStage.FileCommitted,
            fixture.Store.Saved.RecoveryBlockedFromStage);
        Assert.Equal("recovery.identity_ambiguous", fixture.Store.Saved.ErrorCode);
        Assert.Equal(0, fixture.Storage.MutationCount);
        Assert.Equal(0, fixture.Store.AssetCommitCount);
    }

    [Fact]
    public async Task Database_committed_without_operation_asset_id_is_blocked()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.DatabaseCommitted) with
        {
            AssetId = null
        };
        var fixture = new RecoveryFixture(
            operation,
            Evidence(target: FileIdentityKind.ExpectedNew));
        fixture.Store.DatabaseHasNewVersion = true;

        await fixture.Service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(IngestOperationStage.RecoveryBlocked, fixture.Store.Saved.Stage);
        Assert.Equal("recovery.asset_identity_missing", fixture.Store.Saved.ErrorCode);
        Assert.Equal(0, fixture.Storage.MutationCount);
        Assert.Equal(0, fixture.Cleanup.Calls);
    }

    [Fact]
    public async Task One_blocked_operation_does_not_prevent_a_safe_resume()
    {
        IngestOperationRecord blocked = Operation(
            IngestOperationStage.FileCommitted,
            Guid.NewGuid());
        IngestOperationRecord resumable = Operation(
            IngestOperationStage.Staged,
            Guid.NewGuid());
        var store = new RecoveryStore([blocked, resumable]);
        var storage = new RecoveryStorage(new Dictionary<Guid, IngestStorageEvidence>
        {
            [blocked.Id] = Evidence(target: FileIdentityKind.Unknown),
            [resumable.Id] = Evidence(
                source: FileIdentityKind.ExpectedSource,
                staged: FileIdentityKind.ExpectedStaged,
                target: FileIdentityKind.Absent)
        });
        var executor = new RecoveryExecutor(store);
        var cleanup = new RecoveryCleanup(store);
        var service = CreateService(store, storage, executor, cleanup);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            IngestOperationStage.RecoveryBlocked,
            store.Get(blocked.Id).Stage);
        Assert.Equal(IngestOperationStage.Completed, store.Get(resumable.Id).Stage);
        Assert.Equal(1, executor.ResumeCalls);
    }

    [Fact]
    public async Task Reconcile_restore_marker_is_not_replayed()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.Staged) with
        {
            ErrorCode = UserDataRestoreReconfirmationMarker.Ingest
        };
        var fixture = new RecoveryFixture(
            operation,
            Evidence(
                source: FileIdentityKind.ExpectedSource,
                staged: FileIdentityKind.ExpectedStaged,
                target: FileIdentityKind.Absent));

        await fixture.Service.ReconcileAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(IngestOperationStage.Staged, fixture.Store.Saved.Stage);
        Assert.Equal(0, fixture.Storage.InspectCount);
        Assert.Equal(0, fixture.Executor.ResumeCalls);
    }

    [Fact]
    public async Task Retry_rechecks_blocked_evidence_before_resuming()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.RecoveryBlocked) with
        {
            RecoveryBlockedFromStage = IngestOperationStage.Staged,
            ErrorCode = "recovery.identity_ambiguous"
        };
        var fixture = new RecoveryFixture(
            operation,
            Evidence(
                source: FileIdentityKind.ExpectedSource,
                staged: FileIdentityKind.ExpectedStaged,
                target: FileIdentityKind.Absent));

        RecoveryResult result = await fixture.Service.RetryAsync(
            operation.InboxItemId,
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(IngestOperationStage.Completed, fixture.Store.Saved.Stage);
        Assert.Equal(1, fixture.Executor.ResumeCalls);
        Assert.Equal(1, fixture.Store.ResumeRecoveryCount);
    }

    [Fact]
    public async Task Recheck_recovery_restore_marker_is_rejected_before_storage()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.RecoveryBlocked) with
        {
            RecoveryBlockedFromStage = IngestOperationStage.Staged,
            ErrorCode = UserDataRestoreReconfirmationMarker.Ingest
        };
        var fixture = new RecoveryFixture(
            operation,
            Evidence(
                source: FileIdentityKind.ExpectedSource,
                staged: FileIdentityKind.ExpectedStaged,
                target: FileIdentityKind.Absent));

        RecoveryResult result = await fixture.Service.RetryAsync(
            operation.InboxItemId,
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(
            UserDataRestoreReconfirmationMarker.RecoveryRetryRejected,
            result.Message);
        Assert.Equal(0, fixture.Storage.InspectCount);
        Assert.Equal(0, fixture.Storage.MutationCount);
        Assert.Equal(0, fixture.Executor.ResumeCalls);
        Assert.Equal(0, fixture.Store.ResumeRecoveryCount);
    }

    [Fact]
    public async Task Manual_cleanup_retry_ignores_future_due_time_and_never_resumes_execution()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.CleanupPending) with
        {
            CleanupAttemptCount = 3,
            NextCleanupAttemptAtUtc = DateTimeOffset.UtcNow.AddHours(1)
        };
        var fixture = new RecoveryFixture(
            operation,
            Evidence(target: FileIdentityKind.ExpectedNew));

        RecoveryResult result = await fixture.Service.RetryCleanupAsync(
            operation.InboxItemId,
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(1, fixture.Store.ResetCleanupCount);
        Assert.Equal(1, fixture.Cleanup.Calls);
        Assert.Equal(0, fixture.Executor.ResumeCalls);
    }

    [Fact]
    public async Task Manual_cleanup_retry_reports_pending_result_with_reason()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.CleanupPending);
        var fixture = new RecoveryFixture(
            operation,
            Evidence(target: FileIdentityKind.ExpectedNew));
        fixture.Cleanup.Result =
            new CleanupResult(false, "ingest.cleanup_source_changed");

        RecoveryResult result = await fixture.Service.RetryCleanupAsync(
            operation.InboxItemId,
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(RecoveryResultKind.StillPending, result.Kind);
        Assert.Equal("ingest.cleanup_source_changed", result.Message);
        Assert.Equal(1, fixture.Store.ResetCleanupCount);
        Assert.Equal(1, fixture.Cleanup.Calls);
        Assert.Equal(
            IngestOperationStage.CleanupPending,
            fixture.Store.Get(operation.Id).Stage);
    }

    [Fact]
    public async Task Manual_cleanup_retry_cancellation_is_not_reported_as_success()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.CleanupPending);
        var fixture = new RecoveryFixture(
            operation,
            Evidence(target: FileIdentityKind.ExpectedNew));
        fixture.Cleanup.Exception =
            new OperationCanceledException("cancelled");

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => fixture.Service.RetryCleanupAsync(
                operation.InboxItemId,
                TestContext.Current.CancellationToken));

        Assert.Equal(1, fixture.Store.ResetCleanupCount);
        Assert.Equal(1, fixture.Cleanup.Calls);
        Assert.Equal(
            IngestOperationStage.CleanupPending,
            fixture.Store.Get(operation.Id).Stage);
    }

    [Fact]
    public async Task Cleanup_retry_restore_marker_is_rejected_before_work()
    {
        IngestOperationRecord operation = Operation(
            IngestOperationStage.CleanupPending) with
        {
            CleanupAttemptCount = 5,
            NextCleanupAttemptAtUtc = DateTimeOffset.UtcNow,
            ErrorCode = UserDataRestoreReconfirmationMarker.Ingest
        };
        var fixture = new RecoveryFixture(
            operation,
            Evidence(target: FileIdentityKind.ExpectedNew));

        RecoveryResult result = await fixture.Service.RetryCleanupAsync(
            operation.InboxItemId,
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(
            UserDataRestoreReconfirmationMarker.RecoveryRetryRejected,
            result.Message);
        Assert.Equal(0, fixture.Store.ResetCleanupCount);
        Assert.Equal(0, fixture.Cleanup.Calls);
        Assert.Equal(0, fixture.Storage.InspectCount);
        Assert.Equal(0, fixture.Executor.ResumeCalls);
    }

    private static IngestRecoveryService CreateService(
        RecoveryStore store,
        RecoveryStorage storage,
        RecoveryExecutor executor,
        RecoveryCleanup cleanup,
        IMediaTool? mediaTool = null) =>
        new(
            store,
            new FixedSettingsStore(),
            storage,
            executor,
            NullLogger<IngestRecoveryService>.Instance,
            cleanup,
            store,
            mediaTool: mediaTool);

    private sealed class RecoveryFixture
    {
        public RecoveryFixture(
            IngestOperationRecord operation,
            IngestStorageEvidence evidence,
            IMediaTool? mediaTool = null)
        {
            Store = new RecoveryStore([operation]);
            Storage = new RecoveryStorage(new Dictionary<Guid, IngestStorageEvidence>
            {
                [operation.Id] = evidence
            });
            Executor = new RecoveryExecutor(Store);
            Cleanup = new RecoveryCleanup(Store);
            Service = CreateService(
                Store,
                Storage,
                Executor,
                Cleanup,
                mediaTool);
        }

        public RecoveryStore Store { get; }
        public RecoveryStorage Storage { get; }
        public RecoveryExecutor Executor { get; }
        public RecoveryCleanup Cleanup { get; }
        public IngestRecoveryService Service { get; }
    }

    private sealed class RecoveryStore(IEnumerable<IngestOperationRecord> supplied)
        : IIngestStore, IIngestCleanupWorkStore
    {
        private readonly Dictionary<Guid, IngestOperationRecord> operations =
            supplied.ToDictionary(operation => operation.Id);

        public IngestOperationRecord Saved => Assert.Single(operations.Values);
        public int AssetCommitCount { get; private set; }
        public int AudioMetadataCommitCount { get; private set; }
        public AudioTechnicalMetadata? AudioMetadata { get; private set; }
        public int ComicCommitCount { get; private set; }
        public int ResumeRecoveryCount { get; private set; }
        public bool DatabaseHasNewVersion { get; set; }
        public int ResetCleanupCount { get; private set; }
        public IngestCandidate? Candidate { get; set; }

        public IngestOperationRecord Get(Guid operationId) => operations[operationId];

        public Task<IReadOnlyList<IngestOperationRecord>> LoadIncompleteAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IngestOperationRecord>>(
                operations.Values
                    .Where(operation => operation.Stage is not
                        (IngestOperationStage.Completed or IngestOperationStage.Failed))
                    .ToArray());

        public Task<IngestOperationRecord?> FindActiveAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IngestOperationRecord?>(operations.Values
                .SingleOrDefault(operation => operation.InboxItemId == inboxItemId));

        public Task<bool> OperationDatabaseHasNewVersionAsync(
            Guid operationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                DatabaseHasNewVersion
                || operations[operationId].Stage is
                    IngestOperationStage.DatabaseCommitted
                    or IngestOperationStage.CleanupPending
                    or IngestOperationStage.Completed);

        public Task<Guid> CommitAssetAsync(
            Guid operationId,
            CommittedFile committed,
            CancellationToken cancellationToken)
        {
            IngestOperationRecord operation = operations[operationId];
            if (operation.AssetId is Guid existing)
            {
                return Task.FromResult(existing);
            }

            Guid assetId = Guid.NewGuid();
            AssetCommitCount++;
            operations[operationId] = operation with
            {
                Stage = IngestOperationStage.DatabaseCommitted,
                AssetId = assetId
            };
            return Task.FromResult(assetId);
        }

        public Task<Guid> CommitAssetWithAudioMetadataAsync(
            Guid operationId,
            CommittedFile committed,
            AudioTechnicalMetadata? audioMetadata,
            CancellationToken cancellationToken)
        {
            AudioMetadataCommitCount++;
            AudioMetadata = audioMetadata;
            return CommitAssetAsync(
                operationId,
                committed,
                cancellationToken);
        }

        public Task<Guid> CommitComicSourceAsync(
            Guid operationId,
            CommittedComicSource committed,
            CancellationToken cancellationToken)
        {
            IngestOperationRecord operation = operations[operationId];
            if (operation.AssetId is Guid existing)
                return Task.FromResult(existing);
            Guid assetId = Guid.NewGuid();
            ComicCommitCount++;
            operations[operationId] = operation with
            {
                Stage = IngestOperationStage.DatabaseCommitted,
                AssetId = assetId
            };
            return Task.FromResult(assetId);
        }

        public Task MarkRecoveryBlockedAsync(
            Guid operationId,
            string errorCode,
            CancellationToken cancellationToken)
        {
            IngestOperationRecord operation = operations[operationId];
            operations[operationId] = operation with
            {
                Stage = IngestOperationStage.RecoveryBlocked,
                RecoveryBlockedFromStage = operation.Stage,
                ErrorCode = errorCode
            };
            return Task.CompletedTask;
        }

        public Task ResumeRecoveryAsync(
            Guid operationId,
            CancellationToken cancellationToken)
        {
            IngestOperationRecord operation = operations[operationId];
            operations[operationId] = operation with
            {
                Stage = operation.RecoveryBlockedFromStage
                    ?? throw new InvalidOperationException(),
                RecoveryBlockedFromStage = null,
                ErrorCode = null
            };
            ResumeRecoveryCount++;
            return Task.CompletedTask;
        }

        public Task MarkBackupRestoredAsync(
            Guid operationId,
            CancellationToken cancellationToken)
        {
            operations[operationId] = operations[operationId] with
            {
                BackupState = IngestBackupState.Restored
            };
            return Task.CompletedTask;
        }

        public Task AbandonForRetryAsync(
            Guid operationId,
            CancellationToken cancellationToken)
        {
            operations[operationId] = operations[operationId] with
            {
                Stage = IngestOperationStage.Failed,
                ErrorCode = "recovery.abandoned_for_retry"
            };
            return Task.CompletedTask;
        }

        public Task CompleteAsync(Guid operationId, CancellationToken cancellationToken)
        {
            operations[operationId] = operations[operationId] with
            {
                Stage = IngestOperationStage.Completed
            };
            return Task.CompletedTask;
        }

        public void CompleteFromResume(Guid operationId) =>
            operations[operationId] = operations[operationId] with
            {
                Stage = IngestOperationStage.Completed,
                AssetId = operations[operationId].AssetId ?? Guid.NewGuid()
            };

        public Task<IngestCandidate?> LoadCandidateAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                Candidate?.InboxItemId == inboxItemId
                    ? Candidate
                    : null);
        public Task<IngestOperationRecord> CreateAsync(IngestPreparation preparation, IngestExecutionPlan plan, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkStagedAsync(Guid operationId, StagedFile staged, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkFileCommittedAsync(Guid operationId, CommittedFile committed, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkCleanupPendingAsync(Guid operationId, string errorCode, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task FailAsync(Guid operationId, string errorCode, bool isRetryable, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<IngestOperationRecord>> LoadDueCleanupAsync(DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DateTimeOffset?> FindNextCleanupDueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ScheduleCleanupRetryAsync(Guid operationId, string errorCode, int failureCount, DateTimeOffset? nextAttemptAtUtc, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ResetCleanupRetryAsync(Guid operationId, CancellationToken cancellationToken)
        {
            operations[operationId] = operations[operationId] with
            {
                NextCleanupAttemptAtUtc = null
            };
            ResetCleanupCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecoveryStorage(
        IReadOnlyDictionary<Guid, IngestStorageEvidence> evidence)
        : IControlledMediaStorage
    {
        private readonly Queue<bool> _verifications = new();

        public int MutationCount { get; private set; }
        public int InspectCount { get; private set; }

        public void QueueVerify(params bool[] results)
        {
            foreach (bool result in results)
            {
                _verifications.Enqueue(result);
            }
        }

        public Task<IngestStorageEvidence> InspectOperationAsync(
            LibraryFolders folders,
            IngestOperationRecord operation,
            CancellationToken cancellationToken)
        {
            InspectCount++;
            return Task.FromResult(evidence[operation.Id]);
        }

        public Task RestoreBackupAsync(Guid operationId, LibraryFolders folders, LibraryFileSnapshot target, ReplacementBackup backup, CancellationToken cancellationToken)
        {
            MutationCount++;
            return Task.CompletedTask;
        }

        public Task<bool> TargetExistsAsync(LibraryFolders folders, string targetFilename, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StagedFile> StageAsync(Guid operationId, LibraryFolders folders, string sourcePath, string expectedSha256, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CommittedFile> CommitAsync(Guid operationId, LibraryFolders folders, StagedFile staged, string targetFilename, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SourceDeleteResult> DeleteSourceIfMatchesAsync(LibraryFolders folders, string sourcePath, long expectedSize, string expectedSha256, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> VerifyCommittedAsync(
            LibraryFolders folders,
            CommittedFile committed,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                _verifications.Count == 0
                || _verifications.Dequeue());
        public Task CleanupTemporaryFilesAsync(Guid operationId, LibraryFolders folders, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecoveryExecutor(RecoveryStore store)
        : IIngestExecutionService
    {
        public int ResumeCalls { get; private set; }

        public Task<IngestResult> ResumeAsync(
            IngestOperationRecord operation,
            LibraryFolders folders,
            CancellationToken cancellationToken)
        {
            ResumeCalls++;
            store.CompleteFromResume(operation.Id);
            return Task.FromResult(new IngestResult(
                IngestOutcome.Completed,
                operation.Id,
                store.Get(operation.Id).AssetId,
                operation.ConflictCaseId,
                "ingest.completed"));
        }

        public Task<IngestResult> ExecuteAsync(IngestPreparation preparation, IngestExecutionPlan plan, LibraryFolders folders, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class RecoveryCleanup(RecoveryStore store) : IIngestCleanupService
    {
        public int Calls { get; private set; }

        public CleanupResult Result { get; set; } = new(true, null);

        public Exception? Exception { get; set; }

        public async Task<CleanupResult> CleanupAsync(
            IngestOperationRecord operation,
            LibraryFolders folders,
            CancellationToken cancellationToken)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            if (Exception is not null)
            {
                throw Exception;
            }
            if (Result.Completed)
            {
                await store.CompleteAsync(operation.Id, cancellationToken);
            }

            return Result;
        }
    }

    private sealed class FixedSettingsStore : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<LibraryFolders?>(Folders);
        public Task SaveAsync(LibraryFolders value, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static IngestOperationRecord Operation(
        IngestOperationStage stage,
        Guid? operationId = null) =>
        new(
            operationId ?? Guid.NewGuid(),
            Guid.NewGuid(),
            stage,
            IngestDisposition.Create,
            null,
            "C:/inbox/photo.jpg",
            3,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            new string('A', 64),
            "photo.jpg",
            "C:/work/.tracefold/ingest/payload",
            stage >= IngestOperationStage.DatabaseCommitted ? Guid.NewGuid() : null,
            null,
            null,
            null,
            null,
            null,
            null,
            IngestBackupState.NotRequired,
            null,
            null,
            null,
            null,
            null,
            0,
            null);

    private static IngestStorageEvidence Evidence(
        FileIdentityKind source = FileIdentityKind.ExpectedSource,
        FileIdentityKind staged = FileIdentityKind.ExpectedStaged,
        FileIdentityKind target = FileIdentityKind.ExpectedNew,
        FileIdentityKind backup = FileIdentityKind.Absent) =>
        new(Identity(source), Identity(staged), Identity(target), Identity(backup));

    private static ObservedFileIdentity Identity(FileIdentityKind kind) =>
        new(kind, null, null, null);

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

    private static ComicSourcePreCopyRegistration
        StageRegistration()
    {
        ComicSourceManifest manifest = DirectoryManifest();
        return new ComicSourcePreCopyRegistration(
            Guid.NewGuid(),
            ComicSourceStagingKind.TemporaryWork,
            @"C:\work\.tracefold-work-0123456789abcdef0123456789abcdef",
            new RootIdentity(1, new string('1', 32)),
            @"C:\work\.tracefold-work-0123456789abcdef0123456789abcdef\directory-payload",
            new RootIdentity(2, new string('2', 32)),
            manifest);
    }

    private sealed class ProbeTool(
        MediaProbeResult result) : IMediaTool
    {
        public Exception? Failure { get; set; }

        public List<string> ProbedPaths { get; } = [];

        public Task<MediaToolAvailability> CheckAvailabilityAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(
                new MediaToolAvailability(
                    true,
                    "fixture",
                    null));

        public Task<MediaProbeResult> ProbeAsync(
            string trustedPath,
            CancellationToken cancellationToken)
        {
            ProbedPaths.Add(trustedPath);
            return Failure is not null
                ? Task.FromException<MediaProbeResult>(Failure)
                : Task.FromResult(result);
        }

        public Task<FfmpegResult> RunFfmpegAsync(
            FfmpegRequest request,
            IProgress<int> progress,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
