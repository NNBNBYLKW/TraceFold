using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class SqliteStagedRestoreSanitizerTests
{
    [Fact]
    public async Task Sanitizer_neutralizes_executable_intent_and_preserves_history()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = Path.Combine(directory.Path, "space.db");
        string managedRoot = Path.Combine(directory.Path, "managed-space");
        string previousRoot = Path.Combine(directory.Path, "old-root");
        Directory.CreateDirectory(managedRoot);
        await CreateMigratedDatabaseAsync(databasePath);
        ExecutableFixture fixture = await SeedExecutableStateAsync(
            databasePath,
            previousRoot);
        var sanitizer = new SqliteStagedRestoreSanitizer();

        UserDataRestoreSanitizationResult result =
            await sanitizer.SanitizeAsync(
                databasePath,
                managedRoot,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataRestoreSanitizationState.SanitizedNeedsReconfirmation,
            result.State);
        Assert.True(result.ManagedRootsRebased);
        Assert.True(result.AutomaticScanDisabled);
        Assert.True(result.PageRefreshDisabled);
        Assert.Equal(2, result.InterruptedProcessingJobCount);
        Assert.Equal(3, result.BlockedIngestOperationCount);
        Assert.Equal(1, result.SuspendedCleanupCount);
        Assert.Equal(2, result.InvalidatedConflictCaseCount);
        Assert.Equal(7, result.RequiresReconfirmation.Length);
        UserDataRestoreRootRebinding inboxBinding = Assert.Single(
            result.RootRebindings,
            rebinding => rebinding.RootKey == "inbox");
        Assert.Equal(
            Path.Combine(previousRoot, "inbox"),
            inboxBinding.PriorPath);
        Assert.Equal(
            Path.Combine(managedRoot, "inbox"),
            inboxBinding.RebasedPath);

        Assert.Equal(
            "interrupted",
            await ScalarStringAsync(
                databasePath,
                "SELECT status FROM processing_jobs WHERE id = $id",
                fixture.RunningJobId));
        Assert.Null(await ScalarNullableStringAsync(
            databasePath,
            "SELECT active_inbox_item_id FROM processing_jobs WHERE id = $id",
            fixture.RunningJobId));
        Assert.Equal(
            "restore.reconfirmation_required.processing",
            await ScalarStringAsync(
                databasePath,
                "SELECT error_code FROM processing_jobs WHERE id = $id",
                fixture.RunningJobId));
        Assert.Equal(
            0L,
            await ScalarInt64Async(
                databasePath,
                "SELECT is_retryable FROM processing_jobs WHERE id = $id",
                fixture.RunningJobId));
        Assert.Equal(
            "processinginterrupted",
            await ScalarStringAsync(
                databasePath,
                "SELECT state FROM inbox_items WHERE id = $id",
                fixture.RunningInboxId));
        Assert.Equal(
            0L,
            await ScalarInt64Async(
                databasePath,
                "SELECT is_retryable FROM inbox_items WHERE id = $id",
                fixture.RunningInboxId));

        Assert.Equal(
            "recoveryblocked",
            await ScalarStringAsync(
                databasePath,
                "SELECT stage FROM ingest_operations WHERE id = $id",
                fixture.StagedOperationId));
        Assert.Equal(
            "staged",
            await ScalarStringAsync(
                databasePath,
                "SELECT recovery_blocked_from_stage "
                    + "FROM ingest_operations WHERE id = $id",
                fixture.StagedOperationId));
        Assert.Equal(
            "cleanuppending",
            await ScalarStringAsync(
                databasePath,
                "SELECT recovery_blocked_from_stage "
                    + "FROM ingest_operations WHERE id = $id",
                fixture.CleanupOperationId));
        Assert.Null(await ScalarNullableStringAsync(
            databasePath,
            "SELECT next_cleanup_attempt_at_utc "
                + "FROM ingest_operations WHERE id = $id",
            fixture.CleanupOperationId));
        Assert.Equal(
            "completed",
            await ScalarStringAsync(
                databasePath,
                "SELECT stage FROM ingest_operations WHERE id = $id",
                fixture.CompletedOperationId));
        Assert.Equal(
            "filecommitted",
            await ScalarStringAsync(
                databasePath,
                "SELECT recovery_blocked_from_stage "
                    + "FROM ingest_operations WHERE id = $id",
                fixture.BlockedOperationId));
        Assert.Equal(
            "restore.reconfirmation_required.ingest",
            await ScalarStringAsync(
                databasePath,
                "SELECT error_code FROM ingest_operations WHERE id = $id",
                fixture.BlockedOperationId));
        Assert.Null(await ScalarNullableStringAsync(
            databasePath,
            "SELECT active_inbox_item_id "
                + "FROM ingest_operations WHERE id = $id",
            fixture.BlockedOperationId));
        Assert.Equal(
            0L,
            await ScalarInt64Async(
                databasePath,
                """
                SELECT item.is_retryable
                FROM inbox_items AS item
                JOIN ingest_operations AS operation
                    ON operation.inbox_item_id = item.id
                WHERE operation.id = $id
                """,
                fixture.BlockedOperationId));
        UserDataRestoreReconfirmation blockedReconfirmation =
            Assert.Single(
                result.RequiresReconfirmation,
                item => item.EntityId == fixture.BlockedOperationId);
        Assert.Equal(
            "recoveryblocked",
            blockedReconfirmation.PriorState);
        Assert.Equal(
            "recovery.original_failure",
            blockedReconfirmation.PriorErrorCode);
        Assert.Equal(
            "filecommitted",
            blockedReconfirmation.PriorRecoveryBlockedFromStage);
        Assert.Equal(
            1L,
            await ScalarInt64Async(
                databasePath,
                "SELECT COUNT(*) FROM ingest_cleanup_entries "
                    + "WHERE operation_id = $id",
                fixture.CleanupOperationId));
        Assert.Equal(
            0L,
            await ScalarInt64Async(
                databasePath,
                """
                SELECT COUNT(*)
                FROM sqlite_master
                WHERE type = 'table' AND lower(name) LIKE '%approval%'
                """));
        Assert.Equal(
            "{\"user\":\"preserved\"}",
            await ScalarStringAsync(
                databasePath,
                "SELECT metadata_snapshot_json "
                    + "FROM ingest_operations WHERE id = $id",
                fixture.StagedOperationId));

        Assert.Equal(
            "invalidated",
            await ScalarStringAsync(
                databasePath,
                "SELECT status FROM conflict_cases WHERE id = $id",
                fixture.ChosenConflictId));
        Assert.Equal(
            "replace",
            await ScalarStringAsync(
                databasePath,
                "SELECT resolution FROM conflict_cases WHERE id = $id",
                fixture.ChosenConflictId));
        Assert.Equal(
            "resolved",
            await ScalarStringAsync(
                databasePath,
                "SELECT status FROM conflict_cases WHERE id = $id",
                fixture.ResolvedConflictId));

        Assert.Equal(
            Path.Combine(managedRoot, "inbox"),
            await ScalarStringAsync(
                databasePath,
                "SELECT InboxDirectory FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            Path.Combine(managedRoot, "library"),
            await ScalarStringAsync(
                databasePath,
                "SELECT LibraryDirectory FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            Path.Combine(managedRoot, "work"),
            await ScalarStringAsync(
                databasePath,
                "SELECT WorkDirectory FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            0L,
            await ScalarInt64Async(
                databasePath,
                "SELECT AutoScanEnabled FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            0L,
            await ScalarInt64Async(
                databasePath,
                "SELECT page_refresh_enabled FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            "preserved scan summary",
            await ScalarStringAsync(
                databasePath,
                "SELECT LastScanSummary FROM app_settings WHERE Id = 1"));

        UserDataRestoreSanitizationResult repeat =
            await sanitizer.SanitizeAsync(
                databasePath,
                managedRoot,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            UserDataRestoreSanitizationState.SanitizedNeedsReconfirmation,
            repeat.State);
        Assert.Equal(0, repeat.InterruptedProcessingJobCount);
        Assert.Equal(3, repeat.BlockedIngestOperationCount);
        Assert.Equal(0, repeat.SuspendedCleanupCount);
        Assert.Equal(0, repeat.InvalidatedConflictCaseCount);
        Assert.Equal(7, repeat.RequiresReconfirmation.Length);
    }

    [Fact]
    public async Task Sanitizer_rolls_back_all_rows_when_commit_path_fails()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = Path.Combine(directory.Path, "space.db");
        string managedRoot = Path.Combine(directory.Path, "managed-space");
        Directory.CreateDirectory(managedRoot);
        await CreateMigratedDatabaseAsync(databasePath);
        ExecutableFixture fixture = await SeedExecutableStateAsync(
            databasePath,
            Path.Combine(directory.Path, "old-root"));
        await ExecuteAsync(
            databasePath,
            """
            CREATE TRIGGER fail_settings_update
            BEFORE UPDATE ON app_settings
            BEGIN
                SELECT RAISE(ABORT, 'forced sanitization rollback');
            END
            """);
        var sanitizer = new SqliteStagedRestoreSanitizer();

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                sanitizer.SanitizeAsync(
                    databasePath,
                    managedRoot,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreSanitizationErrorCode.Transaction,
            exception.Code);
        Assert.Equal(
            "running",
            await ScalarStringAsync(
                databasePath,
                "SELECT status FROM processing_jobs WHERE id = $id",
                fixture.RunningJobId));
        Assert.Equal(
            fixture.RunningInboxId,
            Guid.Parse(await ScalarStringAsync(
                databasePath,
                "SELECT active_inbox_item_id "
                    + "FROM processing_jobs WHERE id = $id",
                fixture.RunningJobId)));
        Assert.Equal(
            "processing",
            await ScalarStringAsync(
                databasePath,
                "SELECT state FROM inbox_items WHERE id = $id",
                fixture.RunningInboxId));
    }

    [Fact]
    public async Task Sanitizer_rolls_back_triggered_queued_work_before_success()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = Path.Combine(directory.Path, "space.db");
        string managedRoot = Path.Combine(directory.Path, "managed-space");
        Directory.CreateDirectory(managedRoot);
        await CreateMigratedDatabaseAsync(databasePath);
        ExecutableFixture fixture = await SeedExecutableStateAsync(
            databasePath,
            Path.Combine(directory.Path, "old-root"));
        await ExecuteAsync(
            databasePath,
            $"""
            CREATE TRIGGER requeue_during_settings_update
            AFTER UPDATE ON app_settings
            BEGIN
                UPDATE processing_jobs
                SET status = 'queued'
                WHERE upper(id) = '{fixture.RunningJobId.ToString("D").ToUpperInvariant()}';
                SELECT RAISE(
                    ABORT,
                    'fixture expected the trigger to update exactly one target job')
                WHERE changes() <> 1;
            END
            """);
        var sanitizer = new SqliteStagedRestoreSanitizer();

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                sanitizer.SanitizeAsync(
                    databasePath,
                    managedRoot,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreSanitizationErrorCode.Neutralization,
            exception.Code);
        Assert.Equal(
            "running",
            await ScalarStringAsync(
                databasePath,
                "SELECT status FROM processing_jobs WHERE id = $id",
                fixture.RunningJobId));
        Assert.Equal(
            1L,
            await ScalarInt64Async(
                databasePath,
                "SELECT AutoScanEnabled FROM app_settings WHERE Id = 1"));
    }

    [Fact]
    public async Task Sanitizer_fails_closed_for_unknown_schema()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = Path.Combine(directory.Path, "space.db");
        string managedRoot = Path.Combine(directory.Path, "managed-space");
        Directory.CreateDirectory(managedRoot);
        await CreateMigratedDatabaseAsync(databasePath);
        await ExecuteAsync(
            databasePath,
            "ALTER TABLE processing_jobs RENAME TO processing_jobs_future");
        var sanitizer = new SqliteStagedRestoreSanitizer();

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                sanitizer.SanitizeAsync(
                    databasePath,
                    managedRoot,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreSanitizationErrorCode.SchemaUnknown,
            exception.Code);
    }

    [Fact]
    public async Task Sanitizer_fails_closed_for_unknown_executable_state()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = Path.Combine(directory.Path, "space.db");
        string managedRoot = Path.Combine(directory.Path, "managed-space");
        Directory.CreateDirectory(managedRoot);
        await CreateMigratedDatabaseAsync(databasePath);
        ExecutableFixture fixture = await SeedExecutableStateAsync(
            databasePath,
            Path.Combine(directory.Path, "old-root"));
        await ExecuteAsync(
            databasePath,
            "UPDATE processing_jobs SET status = 'futurestatus' WHERE id = $id",
            fixture.RunningJobId);
        var sanitizer = new SqliteStagedRestoreSanitizer();

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                sanitizer.SanitizeAsync(
                    databasePath,
                    managedRoot,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreSanitizationErrorCode.StateUnknown,
            exception.Code);
        Assert.Equal(
            "futurestatus",
            await ScalarStringAsync(
                databasePath,
                "SELECT status FROM processing_jobs WHERE id = $id",
                fixture.RunningJobId));
        Assert.Equal(
            1L,
            await ScalarInt64Async(
                databasePath,
                "SELECT AutoScanEnabled FROM app_settings WHERE Id = 1"));
    }

    [Fact]
    public async Task Sanitizer_fails_closed_for_unresolved_software_launch()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = Path.Combine(directory.Path, "space.db");
        string managedRoot = Path.Combine(directory.Path, "managed-space");
        Directory.CreateDirectory(managedRoot);
        await CreateMigratedDatabaseAsync(databasePath);
        Guid launchId = Guid.NewGuid();
        await ExecuteAsync(
            databasePath,
            """
            PRAGMA foreign_keys = OFF;
            INSERT INTO software_launch_operations
                (launch_id, package_id, media_asset_id, import_operation_id,
                 publication_id, launch_ordinal, metadata_version,
                 lifecycle_version, config_fingerprint, import_fingerprint,
                 relative_payload_path, payload_sha256, payload_version,
                 relative_executable_path, executable_length,
                 executable_sha256, state, revision, created_at_utc,
                 updated_at_utc)
            VALUES
                ($launchId, $launchId, $launchId, $launchId,
                 $launchId, 0, 0, 1, $configSha, $importSha,
                 $payload, $payloadSha, 1, $executable, 3,
                 $executableSha, 'starting', 0, $now, $now)
            """,
            ("$launchId", launchId),
            ("$configSha", new string('A', 64)),
            ("$importSha", new string('B', 64)),
            ("$payload", "publication/payload"),
            ("$payloadSha", new string('C', 64)),
            ("$executable", "publication/payload/app.exe"),
            ("$executableSha", new string('D', 64)),
            ("$now", DateTimeOffset.Parse(
                "2026-10-30T20:00:00Z")));
        var sanitizer = new SqliteStagedRestoreSanitizer();

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                sanitizer.SanitizeAsync(
                    databasePath,
                    managedRoot,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreSanitizationErrorCode.StateUnknown,
            exception.Code);
        Assert.Equal(
            "starting",
            await ScalarStringAsync(
                databasePath,
                "SELECT state FROM software_launch_operations "
                    + "WHERE launch_id = $id",
                launchId));
    }

    [Fact]
    public async Task Historical_job_marker_without_inbox_gate_is_not_pending()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = Path.Combine(directory.Path, "space.db");
        string managedRoot = Path.Combine(directory.Path, "managed-space");
        Directory.CreateDirectory(managedRoot);
        await CreateMigratedDatabaseAsync(databasePath);
        Guid inboxId = Guid.NewGuid();
        Guid planId = Guid.NewGuid();
        Guid jobId = Guid.NewGuid();
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-25T10:00:00Z");
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ($id, 'readytotag', 'video', 'done.mp4',
                 'direct', 0, $now, $now)
            """,
            ("$id", inboxId),
            ("$now", now));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO processing_plans
                (id, inbox_item_id, processor_key, processor_version,
                 processor_display_name, capability, output_filename,
                 work_directory_relative_path, step_keys_json, created_at_utc)
            VALUES
                ($id, $inboxId, 'test', '1', 'Test', 'test',
                 'done.mp4', 'test-work', '[]', $now)
            """,
            ("$id", planId),
            ("$inboxId", inboxId),
            ("$now", now));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO processing_jobs
                (id, plan_id, inbox_item_id, attempt, status,
                 progress_percent, is_retryable, error_code,
                 correlation_id, queued_at_utc, updated_at_utc)
            VALUES
                ($id, $planId, $inboxId, 1, 'succeeded', 100, 0,
                 $marker, $correlationId, $now, $now)
            """,
            ("$id", jobId),
            ("$planId", planId),
            ("$inboxId", inboxId),
            ("$marker", UserDataRestoreReconfirmationMarker.Processing),
            ("$correlationId", Guid.NewGuid().ToString("N")),
            ("$now", now));
        var sanitizer = new SqliteStagedRestoreSanitizer();

        UserDataRestoreSanitizationResult result =
            await sanitizer.SanitizeAsync(
                databasePath,
                managedRoot,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataRestoreSanitizationState.Sanitized,
            result.State);
        Assert.Empty(result.RequiresReconfirmation);
        Assert.Equal(
            "succeeded",
            await ScalarStringAsync(
                databasePath,
                "SELECT status FROM processing_jobs WHERE id = $id",
                jobId));
    }

    [Fact]
    public async Task Stage_reports_successful_sanitization_before_preview_ready()
    {
        using TestDirectory directory = TestDirectory.Create();
        string sourceRoot = Path.Combine(directory.Path, "source");
        string sourceDatabase = Path.Combine(
            sourceRoot,
            "media-desktop.db");
        string backupParent = Path.Combine(directory.Path, "backups");
        string restoreParent = Path.Combine(directory.Path, "restore-parent");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(backupParent);
        Directory.CreateDirectory(restoreParent);
        await CreateMigratedDatabaseAsync(sourceDatabase);
        await SeedExecutableStateAsync(
            sourceDatabase,
            Path.Combine(directory.Path, "old-root"));
        var backupService = new SqliteUserDataBackupService();
        UserDataBackupCreationResult backup =
            await backupService.CreateAsync(
                new UserDataBackupCreateRequest(
                    sourceDatabase,
                    sourceRoot,
                    backupParent,
                    "sanitized-restore-source",
                    UserDataBackupSourceSpaceState.LegacyUnassigned,
                    SourceSpaceId: null,
                    ProductVersion: "test-product",
                    AdditionalRoots: []),
                TestContext.Current.CancellationToken);
        var stager = new UserDataRestoreStager(backupService);

        UserDataRestorePreview preview = await stager.StageAsync(
            new UserDataRestoreStageRequest(
                backup.ManifestPath,
                restoreParent,
                "sanitized-restore-stage"),
            TestContext.Current.CancellationToken);

        Assert.Equal(UserDataRestoreStageState.PreviewReady, preview.State);
        Assert.False(preview.RequiresSanitization);
        Assert.True(preview.ApplyBlocked);
        Assert.True(preview.RequiresReconfirmation);
        Assert.Equal(
            UserDataRestoreSanitizationState.SanitizedNeedsReconfirmation,
            preview.SanitizationState);
        Assert.Equal(7, preview.Sanitization.RequiresReconfirmation.Length);
        Assert.Equal(
            Path.Combine(preview.StagingDirectory, "restore"),
            preview.ManagedSpaceRoot);
        Assert.Equal(
            "recoveryblocked",
            await ScalarStringAsync(
                preview.StagedDatabasePath,
                "SELECT stage FROM ingest_operations "
                    + "WHERE recovery_blocked_from_stage = 'staged'"));
    }

    private static async Task<ExecutableFixture>
        SeedExecutableStateAsync(
            string databasePath,
            string oldRoot)
    {
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-25T10:00:00Z");
        Directory.CreateDirectory(oldRoot);
        string oldInbox = Path.Combine(oldRoot, "inbox");
        string oldLibrary = Path.Combine(oldRoot, "library");
        string oldWork = Path.Combine(oldRoot, "work");
        Directory.CreateDirectory(oldInbox);
        Directory.CreateDirectory(oldLibrary);
        Directory.CreateDirectory(oldWork);

        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO app_settings
                (Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                 AutoScanEnabled, page_refresh_enabled, LastScanSummary,
                 UpdatedAtUtc)
            VALUES
                (1, $inbox, $library, $work, 1, 1,
                 'preserved scan summary', $now)
            """,
            ("$inbox", oldInbox),
            ("$library", oldLibrary),
            ("$work", oldWork),
            ("$now", now));

        Guid queuedInboxId = Guid.NewGuid();
        Guid queuedPlanId = Guid.NewGuid();
        Guid queuedJobId = Guid.NewGuid();
        await SeedProcessingAsync(
            databasePath,
            queuedInboxId,
            queuedPlanId,
            queuedJobId,
            "queued",
            active: true,
            now);
        Guid runningInboxId = Guid.NewGuid();
        Guid runningPlanId = Guid.NewGuid();
        Guid runningJobId = Guid.NewGuid();
        await SeedProcessingAsync(
            databasePath,
            runningInboxId,
            runningPlanId,
            runningJobId,
            "running",
            active: true,
            now);

        Guid stagedInboxId = Guid.NewGuid();
        Guid stagedOperationId = Guid.NewGuid();
        await SeedIngestAsync(
            databasePath,
            stagedInboxId,
            stagedOperationId,
            "staged",
            active: true,
            cleanupDue: null,
            now);
        Guid cleanupInboxId = Guid.NewGuid();
        Guid cleanupOperationId = Guid.NewGuid();
        await SeedIngestAsync(
            databasePath,
            cleanupInboxId,
            cleanupOperationId,
            "cleanuppending",
            active: true,
            cleanupDue: now,
            now);
        await ExecuteAsync(
            databasePath,
            """
            UPDATE ingest_operations
            SET cleanup_attempt_count = 5
            WHERE id = $id
            """,
            ("$id", cleanupOperationId));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO ingest_cleanup_entries
                (id, operation_id, ordinal, cleanup_kind, controlled_path,
                 size, sha256, completed_at_utc)
            VALUES
                ($id, $operationId, 0, 'source', $path, 1, $sha, NULL)
            """,
            ("$id", Guid.NewGuid()),
            ("$operationId", cleanupOperationId),
            ("$path", Path.Combine(oldRoot, "cleanup.tmp")),
            ("$sha", new string('D', 64)));
        Guid completedInboxId = Guid.NewGuid();
        Guid completedOperationId = Guid.NewGuid();
        await SeedIngestAsync(
            databasePath,
            completedInboxId,
            completedOperationId,
            "completed",
            active: false,
            cleanupDue: null,
            now);
        Guid blockedInboxId = Guid.NewGuid();
        Guid blockedOperationId = Guid.NewGuid();
        await SeedIngestAsync(
            databasePath,
            blockedInboxId,
            blockedOperationId,
            "recoveryblocked",
            active: true,
            cleanupDue: null,
            now,
            errorCode: "recovery.original_failure",
            recoveryBlockedFromStage: "filecommitted");

        Guid openConflictInboxId = Guid.NewGuid();
        Guid openConflictId = Guid.NewGuid();
        await SeedConflictAsync(
            databasePath,
            openConflictInboxId,
            openConflictId,
            "open",
            resolution: null,
            active: true,
            now);
        Guid chosenConflictInboxId = Guid.NewGuid();
        Guid chosenConflictId = Guid.NewGuid();
        await SeedConflictAsync(
            databasePath,
            chosenConflictInboxId,
            chosenConflictId,
            "chosen",
            resolution: "replace",
            active: true,
            now);
        Guid resolvedConflictInboxId = Guid.NewGuid();
        Guid resolvedConflictId = Guid.NewGuid();
        await SeedConflictAsync(
            databasePath,
            resolvedConflictInboxId,
            resolvedConflictId,
            "resolved",
            resolution: "keepboth",
            active: false,
            now);

        return new ExecutableFixture(
            RunningInboxId: runningInboxId,
            RunningJobId: runningJobId,
            StagedOperationId: stagedOperationId,
            CleanupOperationId: cleanupOperationId,
            CompletedOperationId: completedOperationId,
            BlockedOperationId: blockedOperationId,
            ChosenConflictId: chosenConflictId,
            ResolvedConflictId: resolvedConflictId);
    }

    private static async Task SeedProcessingAsync(
        string databasePath,
        Guid inboxId,
        Guid planId,
        Guid jobId,
        string status,
        bool active,
        DateTimeOffset now)
    {
        string filename = $"{inboxId:N}.mp4";
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 required_capability, error_code, is_retryable,
                 created_at_utc, updated_at_utc)
            VALUES
                ($id, $state, 'video', $filename, 'direct',
                 'merge-mp4-m4a', NULL, 0, $now, $now)
            """,
            ("$id", inboxId),
            ("$state", status == "queued" ? "processingqueued" : "processing"),
            ("$filename", filename),
            ("$now", now));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO processing_plans
                (id, inbox_item_id, processor_key, processor_version,
                 processor_display_name, capability, output_filename,
                 work_directory_relative_path, step_keys_json, created_at_utc)
            VALUES
                ($id, $inboxId, 'merge-mp4-m4a', '1', 'Merge',
                 'merge-mp4-m4a', $filename, $workRelative,
                 '[]', $now)
            """,
            ("$id", planId),
            ("$inboxId", inboxId),
            ("$filename", filename),
            ("$workRelative", jobId.ToString("N")),
            ("$now", now));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO processing_jobs
                (id, plan_id, inbox_item_id, active_inbox_item_id, attempt,
                 status, progress_percent, is_retryable, correlation_id,
                 queued_at_utc, started_at_utc, updated_at_utc)
            VALUES
                ($id, $planId, $inboxId, $activeId, 1, $status, 0, 0,
                 $correlationId, $now, $started, $now)
            """,
            ("$id", jobId),
            ("$planId", planId),
            ("$inboxId", inboxId),
            ("$activeId", active ? inboxId : null),
            ("$status", status),
            ("$correlationId", Guid.NewGuid().ToString("N")),
            ("$now", now),
            ("$started", status == "running" ? now : null));
    }

    private static async Task SeedIngestAsync(
        string databasePath,
        Guid inboxId,
        Guid operationId,
        string stage,
        bool active,
        DateTimeOffset? cleanupDue,
        DateTimeOffset now,
        string? errorCode = null,
        string? recoveryBlockedFromStage = null)
    {
        string filename = $"{inboxId:N}.mp4";
        string inboxState = stage switch
        {
            "cleanuppending" => "cleanuppending",
            "completed" => "completed",
            "failed" => "failed",
            "recoveryblocked" => "recoveryblocked",
            _ => "ingesting"
        };
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ($id, $state, 'video', $filename, 'direct', 0, $now, $now)
            """,
            ("$id", inboxId),
            ("$state", inboxState),
            ("$filename", filename),
            ("$now", now));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO ingest_operations
                (id, inbox_item_id, active_inbox_item_id, stage, disposition,
                 source_path, source_size, source_last_write_time_utc,
                 source_sha256, target_filename, backup_state,
                 cleanup_attempt_count, next_cleanup_attempt_at_utc,
                 recovery_blocked_from_stage, error_code,
                 metadata_snapshot_json, created_at_utc, updated_at_utc)
            VALUES
                ($id, $inboxId, $activeId, $stage, 'create', $sourcePath,
                 1, $now, $sha, $filename, 'notrequired', 0, $cleanupDue,
                 $recoveryBlockedFromStage, $errorCode,
                 '{"user":"preserved"}', $now, $now)
            """,
            ("$id", operationId),
            ("$inboxId", inboxId),
            ("$activeId", active ? inboxId : null),
            ("$stage", stage),
            ("$sourcePath", $@"T:\restore-fixture\{filename}"),
            ("$sha", new string('A', 64)),
            ("$filename", filename),
            ("$cleanupDue", cleanupDue),
            ("$recoveryBlockedFromStage", recoveryBlockedFromStage),
            ("$errorCode", errorCode),
            ("$now", now));
    }

    private static async Task SeedConflictAsync(
        string databasePath,
        Guid inboxId,
        Guid conflictId,
        string status,
        string? resolution,
        bool active,
        DateTimeOffset now)
    {
        string filename = $"{inboxId:N}.jpg";
        string inboxState = status is "open" or "chosen"
            ? "conflictblocked"
            : "readytotag";
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ($id, $state, 'image', $filename, 'direct',
                 0, $now, $now)
            """,
            ("$id", inboxId),
            ("$state", inboxState),
            ("$filename", filename),
            ("$now", now));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO conflict_cases
                (id, inbox_item_id, active_inbox_item_id, status, input_path,
                 input_size, input_last_write_time_utc, input_sha256,
                 target_filename, metadata_version, resolution,
                 selected_match_id, operation_id, invalidation_reason,
                 created_at_utc, updated_at_utc, resolved_at_utc)
            VALUES
                ($id, $inboxId, $activeId, $status, $inputPath, 1, $now,
                 $sha, $filename, 1, $resolution, NULL, NULL, NULL,
                 $now, $now, $resolvedAt)
            """,
            ("$id", conflictId),
            ("$inboxId", inboxId),
            ("$activeId", active ? inboxId : null),
            ("$status", status),
            ("$inputPath", $@"T:\restore-fixture\{filename}"),
            ("$now", now),
            ("$sha", new string('B', 64)),
            ("$filename", filename),
            ("$resolution", resolution),
            ("$resolvedAt", status is "resolved" or "invalidated"
                ? now
                : null));
    }

    private static async Task CreateMigratedDatabaseAsync(string databasePath)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString())
            .Options;
        await using var context = new MediaDesktopDbContext(options);
        await context.Database.MigrateAsync(
            TestContext.Current.CancellationToken);
    }

    private static async Task ExecuteAsync(
        string databasePath,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var connection = await OpenConnectionAsync(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync(
            TestContext.Current.CancellationToken);
    }

    private static Task ExecuteAsync(
        string databasePath,
        string sql,
        Guid id) =>
        ExecuteAsync(databasePath, sql, ("$id", id));

    private static async Task<string> ScalarStringAsync(
        string databasePath,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        object? value = await ScalarAsync(databasePath, sql, parameters);
        return value is null or DBNull
            ? throw new InvalidOperationException("A string scalar is missing.")
            : Convert.ToString(
                value,
                System.Globalization.CultureInfo.InvariantCulture)
                ?? throw new InvalidOperationException(
                    "A string scalar is invalid.");
    }

    private static Task<string> ScalarStringAsync(
        string databasePath,
        string sql,
        Guid id) =>
        ScalarStringAsync(databasePath, sql, ("$id", id));

    private static async Task<string?> ScalarNullableStringAsync(
        string databasePath,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        object? value = await ScalarAsync(databasePath, sql, parameters);
        return value is null or DBNull
            ? null
            : Convert.ToString(
                value,
                System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Task<string?> ScalarNullableStringAsync(
        string databasePath,
        string sql,
        Guid id) =>
        ScalarNullableStringAsync(databasePath, sql, ("$id", id));

    private static async Task<long> ScalarInt64Async(
        string databasePath,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        object? value = await ScalarAsync(databasePath, sql, parameters);
        return Convert.ToInt64(
            value,
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Task<long> ScalarInt64Async(
        string databasePath,
        string sql,
        Guid id) =>
        ScalarInt64Async(databasePath, sql, ("$id", id));

    private static async Task<object?> ScalarAsync(
        string databasePath,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var connection = await OpenConnectionAsync(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteScalarAsync(
            TestContext.Current.CancellationToken);
    }

    private static async Task<SqliteConnection> OpenConnectionAsync(
        string databasePath)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    private sealed record ExecutableFixture(
        Guid RunningInboxId,
        Guid RunningJobId,
        Guid StagedOperationId,
        Guid CleanupOperationId,
        Guid CompletedOperationId,
        Guid BlockedOperationId,
        Guid ChosenConflictId,
        Guid ResolvedConflictId);
}
