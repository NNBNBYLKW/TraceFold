using System.Globalization;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class SqliteStagedRestoreSanitizer(
    TimeProvider? timeProvider = null) : IUserDataRestoreSanitizer
{
    private const string ProcessingErrorCode =
        UserDataRestoreReconfirmationMarker.Processing;
    private const string IngestErrorCode =
        UserDataRestoreReconfirmationMarker.Ingest;
    private const string ConflictErrorCode =
        UserDataRestoreReconfirmationMarker.Conflict;

    private static readonly IReadOnlyDictionary<string, string[]>
        RequiredSchema = new Dictionary<string, string[]>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["app_settings"] =
            [
                "Id",
                "InboxDirectory",
                "LibraryDirectory",
                "WorkDirectory",
                "AutoScanEnabled",
                "page_refresh_enabled",
                "UpdatedAtUtc"
            ],
            ["inbox_items"] =
            [
                "id",
                "state",
                "required_capability",
                "error_code",
                "is_retryable",
                "updated_at_utc"
            ],
            ["processing_jobs"] =
            [
                "id",
                "inbox_item_id",
                "active_inbox_item_id",
                "status",
                "error_code",
                "is_retryable",
                "finished_at_utc",
                "queued_at_utc",
                "updated_at_utc"
            ],
            ["ingest_operations"] =
            [
                "id",
                "inbox_item_id",
                "active_inbox_item_id",
                "stage",
                "disposition",
                "backup_state",
                "recovery_blocked_from_stage",
                "next_cleanup_attempt_at_utc",
                "error_code",
                "created_at_utc",
                "updated_at_utc"
            ],
            ["ingest_cleanup_entries"] =
            [
                "id",
                "operation_id",
                "controlled_path",
                "completed_at_utc"
            ],
            ["conflict_cases"] =
            [
                "id",
                "inbox_item_id",
                "active_inbox_item_id",
                "status",
                "resolution",
                "selected_match_id",
                "invalidation_reason",
                "resolved_at_utc",
                "created_at_utc",
                "updated_at_utc"
            ],
            ["software_launch_operations"] =
            [
                "launch_id",
                "package_id",
                "media_asset_id",
                "config_fingerprint",
                "import_fingerprint",
                "state",
                "revision",
                "tree_exit_evidence_id",
                "tree_exit_evidence_launch_id",
                "tree_exit_evidence_config_fingerprint",
                "no_process_evidence_id",
                "no_process_evidence_launch_id",
                "no_process_evidence_config_fingerprint",
                "no_process_reason"
            ],
            ["software_launch_transitions"] =
            [
                "transition_id",
                "launch_id",
                "config_fingerprint",
                "previous_state",
                "target_state",
                "expected_revision",
                "result_revision",
                "tree_exit_evidence_id",
                "tree_exit_evidence_launch_id",
                "tree_exit_evidence_config_fingerprint",
                "no_process_evidence_id",
                "no_process_evidence_launch_id",
                "no_process_evidence_config_fingerprint",
                "no_process_reason"
            ]
        };

    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;

    public async Task<UserDataRestoreSanitizationResult> SanitizeAsync(
        string stagedDatabasePath,
        string managedSpaceRoot,
        CancellationToken cancellationToken)
    {
        string databasePath = RequireDatabasePath(stagedDatabasePath);
        string root = RequireManagedRoot(managedSpaceRoot);
        string inboxRoot = RequireManagedChild(
            root,
            SpaceDescriptorContract.InboxDirectory);
        string libraryRoot = RequireManagedChild(
            root,
            SpaceDescriptorContract.LibraryDirectory);
        string workRoot = RequireManagedChild(
            root,
            SpaceDescriptorContract.WorkDirectory);

        try
        {
            await using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Mode = SqliteOpenMode.ReadWrite,
                    Pooling = false
                }.ToString());
            await connection.OpenAsync(cancellationToken);
            await using SqliteTransaction transaction =
                connection.BeginTransaction(deferred: false);

            await RequireSchemaAsync(
                connection,
                transaction,
                cancellationToken);
            await RestoreDatabaseFinalStatePolicy.RequireKnownStatesAsync(
                connection,
                transaction,
                UserDataRestoreSanitizationErrorCode.StateUnknown,
                cancellationToken);

            DateTimeOffset now = _timeProvider.GetUtcNow();
            (string PriorInbox,
                string PriorLibrary,
                string PriorWork,
                bool HasSettings) prior =
                await ReadSettingsAsync(
                    connection,
                    transaction,
                    cancellationToken);

            ExecutableRow[] processingJobs = await ReadExecutableRowsAsync(
                connection,
                transaction,
                """
                SELECT id, status, error_code, NULL
                FROM processing_jobs
                WHERE lower(status) IN ('queued', 'running')
                ORDER BY queued_at_utc, id
                """,
                cancellationToken);
            ProcessingInventoryRow[] processingInventory =
                await ReadProcessingInventoryAsync(
                    connection,
                    transaction,
                    ProcessingErrorCode,
                    cancellationToken);
            ExecutableRow[] ingest = await ReadExecutableRowsAsync(
                connection,
                transaction,
                """
                SELECT id, stage, error_code, recovery_blocked_from_stage
                FROM ingest_operations
                WHERE lower(stage) NOT IN ('completed', 'failed')
                ORDER BY created_at_utc, id
                """,
                cancellationToken);
            ExecutableRow[] conflicts = await ReadExecutableRowsAsync(
                connection,
                transaction,
                """
                SELECT id, status, NULL, NULL
                FROM conflict_cases
                WHERE lower(status) IN ('open', 'chosen')
                    OR (lower(status) = 'invalidated'
                        AND invalidation_reason = $errorCode)
                ORDER BY created_at_utc, id
                """,
                cancellationToken,
                ("$errorCode", ConflictErrorCode));

            await ExecuteAsync(
                connection,
                transaction,
                """
                UPDATE inbox_items
                SET state = 'processinginterrupted',
                    error_code = $errorCode,
                    is_retryable = 0,
                    updated_at_utc = $now
                WHERE id IN (
                    SELECT inbox_item_id
                    FROM processing_jobs
                    WHERE lower(status) IN ('queued', 'running')
                )
                OR error_code = $errorCode
                """,
                cancellationToken,
                ("$errorCode", ProcessingErrorCode),
                ("$now", now));
            await ExecuteAsync(
                connection,
                transaction,
                """
                UPDATE processing_jobs
                SET status = 'interrupted',
                    active_inbox_item_id = NULL,
                    error_code = $errorCode,
                    is_retryable = 0,
                    finished_at_utc = CASE
                        WHEN lower(status) IN ('queued', 'running')
                            THEN $now
                        ELSE finished_at_utc
                    END,
                    updated_at_utc = $now
                WHERE lower(status) IN ('queued', 'running')
                """,
                cancellationToken,
                ("$errorCode", ProcessingErrorCode),
                ("$now", now));

            await ExecuteAsync(
                connection,
                transaction,
                """
                UPDATE ingest_operations
                SET recovery_blocked_from_stage =
                        CASE
                            WHEN lower(stage) = 'recoveryblocked'
                                AND recovery_blocked_from_stage IS NOT NULL
                                THEN recovery_blocked_from_stage
                            ELSE stage
                        END,
                    stage = 'recoveryblocked',
                    active_inbox_item_id = NULL,
                    next_cleanup_attempt_at_utc = NULL,
                    error_code = $errorCode,
                    updated_at_utc = $now
                WHERE lower(stage) NOT IN ('completed', 'failed')
                """,
                cancellationToken,
                ("$errorCode", IngestErrorCode),
                ("$now", now));
            await ExecuteAsync(
                connection,
                transaction,
                """
                UPDATE inbox_items
                SET state = 'recoveryblocked',
                    required_capability = NULL,
                    error_code = $errorCode,
                    is_retryable = 0,
                    updated_at_utc = $now
                WHERE id IN (
                    SELECT inbox_item_id
                    FROM ingest_operations
                    WHERE stage = 'recoveryblocked'
                        AND error_code = $errorCode
                )
                """,
                cancellationToken,
                ("$errorCode", IngestErrorCode),
                ("$now", now));

            await ExecuteAsync(
                connection,
                transaction,
                """
                UPDATE conflict_cases
                SET status = 'invalidated',
                    active_inbox_item_id = NULL,
                    invalidation_reason = $errorCode,
                    resolved_at_utc = CASE
                        WHEN lower(status) IN ('open', 'chosen')
                            THEN $now
                        ELSE resolved_at_utc
                    END,
                    updated_at_utc = $now
                WHERE lower(status) IN ('open', 'chosen')
                    OR (lower(status) = 'invalidated'
                        AND invalidation_reason = $errorCode)
                """,
                cancellationToken,
                ("$errorCode", ConflictErrorCode),
                ("$now", now));
            await ExecuteAsync(
                connection,
                transaction,
                """
                UPDATE inbox_items
                SET state = 'recoveryblocked',
                    required_capability = NULL,
                    error_code = $errorCode,
                    is_retryable = 0,
                    updated_at_utc = $now
                WHERE id IN (
                    SELECT inbox_item_id
                    FROM conflict_cases
                    WHERE status = 'invalidated'
                        AND invalidation_reason = $errorCode
                )
                """,
                cancellationToken,
                ("$errorCode", ConflictErrorCode),
                ("$now", now));

            if (prior.HasSettings)
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    UPDATE app_settings
                    SET InboxDirectory = $inbox,
                        LibraryDirectory = $library,
                        WorkDirectory = $work,
                        AutoScanEnabled = 0,
                        page_refresh_enabled = 0,
                        UpdatedAtUtc = $now
                    WHERE Id = 1
                    """,
                    cancellationToken,
                    ("$inbox", inboxRoot),
                    ("$library", libraryRoot),
                    ("$work", workRoot),
                    ("$now", now));
            }
            else
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    INSERT INTO app_settings
                        (Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                         AutoScanEnabled, page_refresh_enabled, UpdatedAtUtc)
                    VALUES
                        (1, $inbox, $library, $work, 0, 0, $now)
                    """,
                    cancellationToken,
                    ("$inbox", inboxRoot),
                    ("$library", libraryRoot),
                    ("$work", workRoot),
                    ("$now", now));
            }

            UserDataRestoreReconfirmation[] reconfirmations =
            [
                .. processingInventory.Select(row =>
                    new UserDataRestoreReconfirmation(
                        UserDataRestoreReconfirmationKind.ProcessingItem,
                        row.Id,
                        row.PriorState,
                        row.PriorErrorCode,
                        PriorRecoveryBlockedFromStage: null)),
                .. ingest.Select(row =>
                    new UserDataRestoreReconfirmation(
                        UserDataRestoreReconfirmationKind.IngestOperation,
                        row.Id,
                        row.PriorState,
                        row.PriorErrorCode,
                        row.PriorRecoveryBlockedFromStage)),
                .. conflicts.Select(row =>
                    new UserDataRestoreReconfirmation(
                        UserDataRestoreReconfirmationKind.ConflictCase,
                        row.Id,
                        row.PriorState,
                        row.PriorErrorCode,
                        row.PriorRecoveryBlockedFromStage))
            ];
            await RestoreDatabaseFinalStatePolicy.RequireAsync(
                connection,
                transaction,
                root,
                reconfirmations,
                UserDataRestoreSanitizationErrorCode.SettingsInvalid,
                UserDataRestoreSanitizationErrorCode.StateUnknown,
                UserDataRestoreSanitizationErrorCode.Neutralization,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            int suspendedCleanup = ingest.Count(row =>
                StringComparer.OrdinalIgnoreCase.Equals(
                    row.PriorState,
                    "cleanuppending"));
            return new UserDataRestoreSanitizationResult(
                reconfirmations.Length == 0
                    ? UserDataRestoreSanitizationState.Sanitized
                    : UserDataRestoreSanitizationState
                        .SanitizedNeedsReconfirmation,
                ManagedRootsRebased: true,
                AutomaticScanDisabled: true,
                PageRefreshDisabled: true,
                InterruptedProcessingJobCount: processingJobs.Length,
                BlockedIngestOperationCount: ingest.Length,
                SuspendedCleanupCount: suspendedCleanup,
                InvalidatedConflictCaseCount: conflicts.Count(row =>
                    StringComparer.OrdinalIgnoreCase.Equals(
                        row.PriorState,
                        "open")
                    || StringComparer.OrdinalIgnoreCase.Equals(
                        row.PriorState,
                        "chosen")),
                RootRebindings:
                [
                    new UserDataRestoreRootRebinding(
                        SpaceDescriptorContract.InboxDirectory,
                        prior.PriorInbox,
                        inboxRoot),
                    new UserDataRestoreRootRebinding(
                        SpaceDescriptorContract.LibraryDirectory,
                        prior.PriorLibrary,
                        libraryRoot),
                    new UserDataRestoreRootRebinding(
                        SpaceDescriptorContract.WorkDirectory,
                        prior.PriorWork,
                        workRoot)
                ],
                RequiresReconfirmation: reconfirmations);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UserDataBackupException)
        {
            throw;
        }
        catch (SqliteException exception)
        {
            throw new UserDataBackupException(
                UserDataRestoreSanitizationErrorCode.Transaction,
                "The staged restore database could not be sanitized atomically.",
                exception);
        }
    }

    private static string RequireDatabasePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Path.IsPathFullyQualified(value))
        {
            throw new UserDataBackupException(
                UserDataRestoreSanitizationErrorCode.SchemaUnknown,
                "The staged restore database path is not fully qualified.");
        }

        string path = Path.GetFullPath(value);
        if (!File.Exists(path))
        {
            throw new UserDataBackupException(
                UserDataRestoreSanitizationErrorCode.SchemaUnknown,
                "The staged restore database is missing.");
        }

        return path;
    }

    private static string RequireManagedRoot(string value)
    {
        try
        {
            string root =
                UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                    value,
                    nameof(value));
            string? volumeRoot = Path.GetPathRoot(root);
            if (volumeRoot is null
                || StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(root),
                    Path.TrimEndingDirectorySeparator(volumeRoot)))
            {
                throw new ArgumentException(
                    "A filesystem root cannot be a managed restore root.");
            }

            return root;
        }
        catch (ArgumentException exception)
        {
            throw new UserDataBackupException(
                UserDataRestoreSanitizationErrorCode.RootInvalid,
                "The managed restore root is invalid.",
                exception);
        }
    }

    private static string RequireManagedChild(
        string root,
        string childName)
    {
        string path = Path.GetFullPath(Path.Combine(root, childName));
        if (!UserDataBackupOwnedPathPolicy.IsWithin(root, path))
        {
            throw new UserDataBackupException(
                UserDataRestoreSanitizationErrorCode.RootInvalid,
                "A managed restore path escapes its root.");
        }

        return path;
    }

    private static async Task RequireSchemaAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        foreach ((string table, string[] requiredColumns)
                 in RequiredSchema)
        {
            long tableCount = await ScalarInt64Async(
                connection,
                transaction,
                "SELECT COUNT(*) FROM sqlite_master "
                    + "WHERE type = 'table' AND name = $name",
                cancellationToken,
                ("$name", table));
            if (tableCount != 1)
            {
                throw SchemaUnknown($"Required table {table} is missing.");
            }

            HashSet<string> columns = await ReadColumnsAsync(
                connection,
                transaction,
                table,
                cancellationToken);
            foreach (string column in requiredColumns)
            {
                if (!columns.Contains(column))
                {
                    throw SchemaUnknown(
                        $"Required column {table}.{column} is missing.");
                }
            }
        }
    }

    private static async Task<HashSet<string>> ReadColumnsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA table_info(\"{table}\")";
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static async Task<(
        string PriorInbox,
        string PriorLibrary,
        string PriorWork,
        bool HasSettings)> ReadSettingsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Id, InboxDirectory, LibraryDirectory, WorkDirectory
            FROM app_settings
            ORDER BY Id
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return (string.Empty, string.Empty, string.Empty, false);
        }

        long id = reader.GetInt64(0);
        string inbox = reader.GetString(1);
        string library = reader.GetString(2);
        string work = reader.GetString(3);
        if (id != 1 || await reader.ReadAsync(cancellationToken))
        {
            throw new UserDataBackupException(
                UserDataRestoreSanitizationErrorCode.SettingsInvalid,
                "The staged restore database has invalid settings identity.");
        }

        return (inbox, library, work, true);
    }

    private static async Task<ExecutableRow[]> ReadExecutableRowsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object parameterValue) in parameters)
        {
            command.Parameters.AddWithValue(name, parameterValue);
        }

        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<ExecutableRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ExecutableRow(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return rows.ToArray();
    }

    private static async Task<ProcessingInventoryRow[]>
        ReadProcessingInventoryAsync(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string marker,
            CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT item.id, item.state, item.error_code
            FROM inbox_items AS item
            WHERE item.error_code = $marker
                OR EXISTS (
                    SELECT 1
                    FROM processing_jobs AS job
                    WHERE job.inbox_item_id = item.id
                        AND lower(job.status) IN ('queued', 'running')
                )
            ORDER BY item.id
            """;
        command.Parameters.AddWithValue("$marker", marker);
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<ProcessingInventoryRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ProcessingInventoryRow(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows.ToArray();
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object parameterValue) in parameters)
        {
            command.Parameters.AddWithValue(name, parameterValue);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long> ScalarInt64Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object parameterValue) in parameters)
        {
            command.Parameters.AddWithValue(name, parameterValue);
        }

        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static UserDataBackupException SchemaUnknown(
        string message) =>
        new(
            UserDataRestoreSanitizationErrorCode.SchemaUnknown,
            message);

    private sealed record ExecutableRow(
        Guid Id,
        string PriorState,
        string? PriorErrorCode,
        string? PriorRecoveryBlockedFromStage);

    private sealed record ProcessingInventoryRow(
        Guid Id,
        string PriorState,
        string? PriorErrorCode);
}
