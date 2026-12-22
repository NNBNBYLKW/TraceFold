using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;

namespace TraceFold.Media.Infrastructure.Backup;

internal static class RestoreDatabaseFinalStatePolicy
{
    public static async Task RequireAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string targetRoot,
        IReadOnlyList<UserDataRestoreReconfirmation> reconfirmations,
        string settingsErrorCode,
        string unknownStateErrorCode,
        string violationErrorCode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(reconfirmations);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsErrorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(unknownStateErrorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(violationErrorCode);

        string root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(targetRoot));
        await RequireSettingsAsync(
            connection,
            transaction,
            root,
            settingsErrorCode,
            cancellationToken);
        await RequireKnownStatesAsync(
            connection,
            transaction,
            unknownStateErrorCode,
            cancellationToken);
        await RequireNoExecutableIntentAsync(
            connection,
            transaction,
            violationErrorCode,
            cancellationToken);
        await RequireReconfirmationInventoryAsync(
            connection,
            transaction,
            reconfirmations,
            violationErrorCode,
            cancellationToken);
    }

    private static async Task RequireSettingsAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string targetRoot,
        string errorCode,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction);
        command.CommandText = """
            SELECT Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                   AutoScanEnabled, page_refresh_enabled
            FROM app_settings
            ORDER BY Id
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new UserDataBackupException(
                errorCode,
                "The restored settings row is missing.");
        }

        bool valid =
            reader.GetInt64(0) == 1
            && SamePath(reader.GetString(1), targetRoot, "inbox")
            && SamePath(reader.GetString(2), targetRoot, "library")
            && SamePath(reader.GetString(3), targetRoot, "work")
            && reader.GetInt64(4) == 0
            && reader.GetInt64(5) == 0
            && !await reader.ReadAsync(cancellationToken);
        if (!valid)
        {
            throw new UserDataBackupException(
                errorCode,
                "The restored settings do not bind to the managed root or re-enable scanning.");
        }
    }

    internal static async Task RequireKnownStatesAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string errorCode,
        CancellationToken cancellationToken)
    {
        await RequireNoRowsAsync(
            connection,
            transaction,
            """
            SELECT 1
            FROM inbox_items
            WHERE state IS NULL
                OR is_retryable IS NULL
                OR lower(state) NOT IN
                    ('waitingforstability', 'analyzing', 'readytotag',
                     'requiresprocessing', 'ingesting', 'conflictblocked',
                     'cleanuppending', 'completed', 'failed',
                     'sourcemissing', 'processingqueued', 'processing',
                     'processinginterrupted', 'recoveryblocked')
            LIMIT 1
            """,
            "inbox_items.state",
            errorCode,
            cancellationToken);
        await RequireNoRowsAsync(
            connection,
            transaction,
            """
            SELECT 1
            FROM processing_jobs
            WHERE status IS NULL
                OR is_retryable IS NULL
                OR lower(status) NOT IN
                    ('queued', 'running', 'succeeded', 'cancelled',
                     'interrupted', 'failed')
            LIMIT 1
            """,
            "processing_jobs.status",
            errorCode,
            cancellationToken);
        await RequireNoRowsAsync(
            connection,
            transaction,
            """
            SELECT 1
            FROM ingest_operations
            WHERE stage IS NULL
                OR lower(stage) NOT IN
                    ('created', 'staged', 'filecommitted',
                     'databasecommitted', 'cleanuppending', 'completed',
                     'failed', 'recoveryblocked')
                OR disposition IS NULL
                OR lower(disposition) NOT IN
                    ('create', 'keepboth', 'replaceregistered',
                     'replaceunregistered')
                OR backup_state IS NULL
                OR lower(backup_state) NOT IN
                    ('notrequired', 'pending', 'created', 'restored',
                     'deleted')
                OR (recovery_blocked_from_stage IS NOT NULL
                    AND lower(recovery_blocked_from_stage) NOT IN
                        ('created', 'staged', 'filecommitted',
                         'databasecommitted', 'cleanuppending',
                         'completed', 'failed', 'recoveryblocked'))
            LIMIT 1
            """,
            "ingest_operations executable state",
            errorCode,
            cancellationToken);
        await RequireNoRowsAsync(
            connection,
            transaction,
            """
            SELECT 1
            FROM conflict_cases
            WHERE status IS NULL
                OR lower(status) NOT IN
                    ('open', 'chosen', 'resolved', 'invalidated', 'skipped')
                OR (resolution IS NOT NULL
                    AND lower(resolution) NOT IN
                        ('skip', 'keepboth', 'replace'))
            LIMIT 1
            """,
            "conflict_cases executable state",
            errorCode,
            cancellationToken);
        if (await SoftwareLaunchLedgerDatabasePolicy
                .HasUnresolvedStateAsync(
                    connection,
                    transaction,
                    cancellationToken))
        {
            throw new UserDataBackupException(
                errorCode,
                "The restored database retains nonterminal software launch"
                + " state or malformed terminal evidence.");
        }
    }

    private static async Task RequireNoExecutableIntentAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string errorCode,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction);
        command.CommandText = """
            SELECT 1
            WHERE
                EXISTS (
                    SELECT 1
                    FROM inbox_items
                    WHERE (error_code = $processingMarker
                            AND (state IS NULL
                                OR lower(state) <> 'processinginterrupted'
                                OR is_retryable IS NULL
                                OR is_retryable <> 0))
                        OR (error_code = $ingestMarker
                            AND (state IS NULL
                                OR lower(state) <> 'recoveryblocked'
                                OR is_retryable IS NULL
                                OR is_retryable <> 0))
                        OR (error_code = $conflictMarker
                            AND (state IS NULL
                                OR lower(state) <> 'recoveryblocked'
                                OR is_retryable IS NULL
                                OR is_retryable <> 0))
                        OR (error_code = $ingestMarker
                            AND NOT EXISTS (
                                SELECT 1
                                FROM ingest_operations AS operation
                                WHERE operation.inbox_item_id = inbox_items.id
                                    AND lower(operation.stage) = 'recoveryblocked'
                                    AND operation.error_code = $ingestMarker
                            ))
                        OR (error_code = $conflictMarker
                            AND NOT EXISTS (
                                SELECT 1
                                FROM conflict_cases AS conflict
                                WHERE conflict.inbox_item_id = inbox_items.id
                                    AND lower(conflict.status) = 'invalidated'
                                    AND conflict.invalidation_reason =
                                        $conflictMarker
                            ))
                )
                OR EXISTS (
                    SELECT 1
                    FROM processing_jobs
                    WHERE active_inbox_item_id IS NOT NULL
                        OR lower(status) IN ('queued', 'running')
                )
                OR EXISTS (
                    SELECT 1
                    FROM ingest_operations
                    WHERE active_inbox_item_id IS NOT NULL
                        OR lower(stage) NOT IN
                            ('completed', 'failed', 'recoveryblocked')
                        OR (lower(stage) = 'recoveryblocked'
                            AND (error_code IS NULL
                                OR error_code <> $ingestMarker
                                OR next_cleanup_attempt_at_utc IS NOT NULL
                                OR NOT EXISTS (
                                    SELECT 1
                                    FROM inbox_items AS item
                                    WHERE item.id = ingest_operations.inbox_item_id
                                        AND lower(item.state) =
                                            'recoveryblocked'
                                        AND item.error_code = $ingestMarker
                                        AND item.is_retryable = 0
                                )))
                        OR (error_code = $ingestMarker
                            AND lower(stage) <> 'recoveryblocked')
                )
                OR EXISTS (
                    SELECT 1
                    FROM conflict_cases
                    WHERE active_inbox_item_id IS NOT NULL
                        OR lower(status) IN ('open', 'chosen')
                        OR (lower(status) = 'invalidated'
                            AND invalidation_reason = $conflictMarker
                            AND NOT EXISTS (
                                SELECT 1
                                FROM inbox_items AS item
                                WHERE item.id = conflict_cases.inbox_item_id
                                    AND lower(item.state) = 'recoveryblocked'
                                    AND item.error_code = $conflictMarker
                                    AND item.is_retryable = 0
                            ))
                        OR (invalidation_reason = $conflictMarker
                            AND lower(status) <> 'invalidated')
                )
            """;
        command.Parameters.AddWithValue(
            "$processingMarker",
            UserDataRestoreReconfirmationMarker.Processing);
        command.Parameters.AddWithValue(
            "$ingestMarker",
            UserDataRestoreReconfirmationMarker.Ingest);
        command.Parameters.AddWithValue(
            "$conflictMarker",
            UserDataRestoreReconfirmationMarker.Conflict);
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        if (value is not null)
        {
            throw new UserDataBackupException(
                errorCode,
                "The restored database retains executable intent or inconsistent reconfirmation state.");
        }
    }

    private static async Task RequireReconfirmationInventoryAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        IReadOnlyList<UserDataRestoreReconfirmation> reconfirmations,
        string errorCode,
        CancellationToken cancellationToken)
    {
        var expected = new HashSet<(string Kind, Guid EntityId)>();
        foreach (UserDataRestoreReconfirmation record in reconfirmations)
        {
            if (record is null
                || !IsKnownReconfirmationKind(record.Kind)
                || record.EntityId == Guid.Empty
                || !expected.Add((record.Kind, record.EntityId)))
            {
                throw new UserDataBackupException(
                    errorCode,
                    "The prepared reconfirmation inventory is invalid or duplicated.");
            }
        }

        var actual = new HashSet<(string Kind, Guid EntityId)>();
        await using var command = CreateCommand(connection, transaction);
        command.CommandText = """
            SELECT $processingKind, id
            FROM inbox_items
            WHERE error_code = $processingMarker
            UNION ALL
            SELECT $ingestKind, id
            FROM ingest_operations
            WHERE error_code = $ingestMarker
            UNION ALL
            SELECT $conflictKind, id
            FROM conflict_cases
            WHERE invalidation_reason = $conflictMarker
            """;
        command.Parameters.AddWithValue(
            "$processingKind",
            UserDataRestoreReconfirmationKind.ProcessingItem);
        command.Parameters.AddWithValue(
            "$ingestKind",
            UserDataRestoreReconfirmationKind.IngestOperation);
        command.Parameters.AddWithValue(
            "$conflictKind",
            UserDataRestoreReconfirmationKind.ConflictCase);
        command.Parameters.AddWithValue(
            "$processingMarker",
            UserDataRestoreReconfirmationMarker.Processing);
        command.Parameters.AddWithValue(
            "$ingestMarker",
            UserDataRestoreReconfirmationMarker.Ingest);
        command.Parameters.AddWithValue(
            "$conflictMarker",
            UserDataRestoreReconfirmationMarker.Conflict);
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string kind = reader.GetString(0);
            if (!IsKnownReconfirmationKind(kind)
                || !Guid.TryParse(reader.GetString(1), out Guid entityId)
                || entityId == Guid.Empty
                || !actual.Add((kind, entityId)))
            {
                throw new UserDataBackupException(
                    errorCode,
                    "The final reconfirmation inventory is invalid or duplicated.");
            }
        }

        if (!expected.SetEquals(actual))
        {
            throw new UserDataBackupException(
                errorCode,
                "The prepared reconfirmation inventory does not match the final database.");
        }
    }

    private static async Task RequireNoRowsAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        string state,
        string errorCode,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction);
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        if (value is not null)
        {
            throw new UserDataBackupException(
                errorCode,
                $"The restored database has an unknown {state}.");
        }
    }

    private static SqliteCommand CreateCommand(
        SqliteConnection connection,
        SqliteTransaction? transaction)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        return command;
    }

    private static bool SamePath(
        string actual,
        string root,
        string role) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(actual)),
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(Path.Combine(root, role))));

    private static bool IsKnownReconfirmationKind(string kind) =>
        kind is
            UserDataRestoreReconfirmationKind.ProcessingItem
            or UserDataRestoreReconfirmationKind.IngestOperation
            or UserDataRestoreReconfirmationKind.ConflictCase;
}
