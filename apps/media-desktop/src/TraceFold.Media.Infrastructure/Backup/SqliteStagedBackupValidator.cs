using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed record StagedBackupValidation(
    long ByteLength,
    string Sha256,
    string[] TableNames,
    string[] AppliedMigrations,
    UserDataBackupRootReference[] SettingsRoots,
    UserDataBackupTaskStateSummary[] TaskStateSummary,
    UserDataBackupCheckResult IntegrityCheck,
    UserDataBackupCheckResult ForeignKeyCheck);

public sealed class SqliteStagedBackupValidator
{
    public async Task<StagedBackupValidation> ValidateAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(databasePath)
            || !Path.IsPathFullyQualified(databasePath))
        {
            throw new UserDataBackupException(
                "backup.staged_database_path",
                "The staged database path must be fully qualified.");
        }

        string canonicalPath = Path.GetFullPath(databasePath);
        if (!File.Exists(canonicalPath))
        {
            throw new UserDataBackupException(
                "backup.staged_database_missing",
                "The staged database does not exist.");
        }

        long byteLength = new FileInfo(canonicalPath).Length;
        string sha256 = await ComputeSha256Async(canonicalPath, cancellationToken);

        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = canonicalPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 30
            }.ToString());
        await connection.OpenAsync(cancellationToken);

        UserDataBackupCheckResult integrity =
            await CheckIntegrityAsync(connection, cancellationToken);
        UserDataBackupCheckResult foreignKeys =
            await CheckForeignKeysAsync(connection, cancellationToken);
        string[] tableNames = await ReadTableNamesAsync(
            connection,
            cancellationToken);
        string[] appliedMigrations = await ReadAppliedMigrationsAsync(
            connection,
            tableNames,
            cancellationToken);
        UserDataBackupRootReference[] settingsRoots =
            await ReadSettingsRootsAsync(connection, tableNames, cancellationToken);
        UserDataBackupTaskStateSummary[] taskSummary =
            await ReadTaskSummaryAsync(connection, tableNames, cancellationToken);

        if (!integrity.Passed)
        {
            throw new UserDataBackupException(
                "backup.integrity_check_failed",
                integrity.Details);
        }

        if (!foreignKeys.Passed)
        {
            throw new UserDataBackupException(
                "backup.foreign_key_check_failed",
                foreignKeys.Details);
        }

        return new StagedBackupValidation(
            byteLength,
            sha256,
            tableNames,
            appliedMigrations,
            settingsRoots,
            taskSummary,
            integrity,
            foreignKeys);
    }

    private static async Task<UserDataBackupCheckResult> CheckIntegrityAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var results = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(reader.GetString(0));
        }

        bool passed = results.Count == 1
            && StringComparer.OrdinalIgnoreCase.Equals(results[0], "ok");
        return new UserDataBackupCheckResult(
            "integrity_check",
            passed,
            passed ? "ok" : string.Join(" | ", results));
    }

    private static async Task<UserDataBackupCheckResult> CheckForeignKeysAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check";
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string table = reader.GetString(0);
            long rowId = reader.GetInt64(1);
            string parent = reader.GetString(2);
            failures.Add($"{table}:{rowId}->{parent}");
        }

        return new UserDataBackupCheckResult(
            "foreign_key_check",
            failures.Count == 0,
            failures.Count == 0
                ? "ok"
                : string.Join(" | ", failures.Take(20)));
    }

    private static async Task<string[]> ReadTableNamesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var tables = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name
            FROM sqlite_master
            WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
            ORDER BY name COLLATE NOCASE
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(reader.GetString(0));
        }

        return tables.ToArray();
    }

    private static async Task<string[]> ReadAppliedMigrationsAsync(
        SqliteConnection connection,
        IReadOnlyCollection<string> tableNames,
        CancellationToken cancellationToken)
    {
        if (!tableNames.Contains(
                "__EFMigrationsHistory",
                StringComparer.OrdinalIgnoreCase))
        {
            return [];
        }

        var migrations = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MigrationId
            FROM "__EFMigrationsHistory"
            ORDER BY MigrationId COLLATE NOCASE
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            migrations.Add(reader.GetString(0));
        }

        return migrations.ToArray();
    }

    private static async Task<UserDataBackupRootReference[]> ReadSettingsRootsAsync(
        SqliteConnection connection,
        IReadOnlyCollection<string> tableNames,
        CancellationToken cancellationToken)
    {
        if (!tableNames.Contains("app_settings", StringComparer.OrdinalIgnoreCase))
        {
            return [];
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT InboxDirectory, LibraryDirectory, WorkDirectory
            FROM app_settings
            WHERE Id = 1
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return [];
        }

        return
        [
            new UserDataBackupRootReference("inbox", reader.GetString(0)),
            new UserDataBackupRootReference("library", reader.GetString(1)),
            new UserDataBackupRootReference("work", reader.GetString(2))
        ];
    }

    private static async Task<UserDataBackupTaskStateSummary[]>
        ReadTaskSummaryAsync(
            SqliteConnection connection,
            IReadOnlyCollection<string> tableNames,
            CancellationToken cancellationToken)
    {
        var summary = new List<UserDataBackupTaskStateSummary>();
        await AddGroupedCountsAsync(
            connection,
            tableNames,
            "processing_jobs",
            "status",
            "processing",
            summary,
            cancellationToken);
        await AddGroupedCountsAsync(
            connection,
            tableNames,
            "ingest_operations",
            "stage",
            "ingest",
            summary,
            cancellationToken);
        await AddGroupedCountsAsync(
            connection,
            tableNames,
            "conflict_cases",
            "status",
            "conflict",
            summary,
            cancellationToken);

        if (tableNames.Contains(
                "ingest_cleanup_entries",
                StringComparer.OrdinalIgnoreCase))
        {
            long count = await ReadScalarInt64Async(
                connection,
                "SELECT COUNT(*) FROM \"ingest_cleanup_entries\"",
                cancellationToken);
            summary.Add(new UserDataBackupTaskStateSummary(
                "cleanup",
                "recorded",
                count));
        }

        return summary
            .OrderBy(item => item.Area, StringComparer.Ordinal)
            .ThenBy(item => item.State, StringComparer.Ordinal)
            .ToArray();
    }

    private static async Task AddGroupedCountsAsync(
        SqliteConnection connection,
        IReadOnlyCollection<string> tableNames,
        string tableName,
        string columnName,
        string area,
        ICollection<UserDataBackupTaskStateSummary> target,
        CancellationToken cancellationToken)
    {
        if (!tableNames.Contains(tableName, StringComparer.OrdinalIgnoreCase)
            || !await ColumnExistsAsync(
                connection,
                tableName,
                columnName,
                cancellationToken))
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT "{columnName}", COUNT(*)
            FROM "{tableName}"
            GROUP BY "{columnName}"
            ORDER BY "{columnName}" COLLATE NOCASE
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            target.Add(new UserDataBackupTaskStateSummary(
                area,
                reader.IsDBNull(0) ? "unknown" : reader.GetString(0),
                reader.GetInt64(1)));
        }
    }

    private static async Task<bool> ColumnExistsAsync(
        SqliteConnection connection,
        string tableName,
        string columnName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{tableName}\")";
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(
                    reader.GetString(1),
                    columnName))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<long> ReadScalarInt64Async(
        SqliteConnection connection,
        string commandText,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = commandText;
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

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
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            });
        byte[] hash = await System.Security.Cryptography.SHA256.HashDataAsync(
            stream,
            cancellationToken);
        return Convert.ToHexString(hash);
    }
}
