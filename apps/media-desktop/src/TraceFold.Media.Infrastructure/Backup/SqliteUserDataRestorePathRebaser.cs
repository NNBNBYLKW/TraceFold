using System.Globalization;
using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class SqliteUserDataRestorePathRebaser(
    TimeProvider? timeProvider = null) : IUserDataRestorePathRebaser
{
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
            ["source_files"] =
            [
                "id",
                "normalized_path",
                "active_path_key",
                "is_present"
            ],
            ["processing_plan_inputs"] =
            [
                "id",
                "full_path"
            ]
        };

    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;

    public async Task ValidateAsync(
        string stagedDatabasePath,
        CancellationToken cancellationToken)
    {
        string databasePath = RequireDatabasePath(stagedDatabasePath);
        try
        {
            await using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false
                }.ToString());
            await connection.OpenAsync(cancellationToken);
            await using SqliteTransaction transaction =
                connection.BeginTransaction(deferred: true);
            await RequireSchemaAsync(
                connection,
                transaction,
                cancellationToken);
            await EnsureSettingsIdentityAsync(
                connection,
                transaction,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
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
                UserDataRestorePathRebaseErrorCode.Transaction,
                "The restored database path schema could not be validated.",
                exception);
        }
    }

    public async Task<UserDataRestorePathRebaseResult> RebaseAsync(
        string stagedDatabasePath,
        IReadOnlyList<UserDataRestoreManagedRoot> roots,
        IReadOnlySet<string> availableOriginalIdentities,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(availableOriginalIdentities);
        string databasePath = RequireDatabasePath(stagedDatabasePath);
        IReadOnlyList<VerifiedRoot> verifiedRoots = VerifyRoots(roots);
        string inboxRoot = RequireTarget(
            verifiedRoots,
            SpaceDescriptorContract.InboxDirectory);
        string libraryRoot = RequireTarget(
            verifiedRoots,
            SpaceDescriptorContract.LibraryDirectory);
        string workRoot = RequireTarget(
            verifiedRoots,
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
            await EnsureSettingsIdentityAsync(
                connection,
                transaction,
                cancellationToken);

            SourceFile[] sources = await ReadSourceFilesAsync(
                connection,
                transaction,
                cancellationToken);
            var sourceUpdates = new List<SourceFileUpdate>();
            foreach (SourceFile source in sources)
            {
                PathMapping? normalized = MapPath(
                    verifiedRoots,
                    source.NormalizedPath);
                PathMapping? active = source.ActivePathKey is null
                    ? null
                    : MapPath(verifiedRoots, source.ActivePathKey);
                if (source.ActivePathKey is not null
                    && (normalized is null || active is null))
                {
                    throw new UserDataBackupException(
                        UserDataRestorePathRebaseErrorCode
                            .ActiveSourceUnmapped,
                        "An active source path is outside the verified manifest roots.");
                }

                if (normalized is null && active is null)
                {
                    continue;
                }

                string? normalizedPath = normalized?.TargetPath
                    ?? source.NormalizedPath;
                string? activePath = null;
                bool isPresent = source.IsPresent;
                if (source.ActivePathKey is not null)
                {
                    string identity = OriginalIdentity(active!);
                    if (source.IsPresent
                        && availableOriginalIdentities.Contains(identity))
                    {
                        activePath = active!.TargetPath;
                    }
                    else
                    {
                        isPresent = false;
                    }
                }

                sourceUpdates.Add(new SourceFileUpdate(
                    source.Id,
                    normalizedPath,
                    activePath,
                    isPresent));
            }

            ProcessingPlanInput[] inputs = await ReadPlanInputsAsync(
                connection,
                transaction,
                cancellationToken);
            var inputUpdates = new List<PlanInputUpdate>();
            foreach (ProcessingPlanInput input in inputs)
            {
                PathMapping? rebased = MapPath(
                    verifiedRoots,
                    input.FullPath);
                if (rebased is not null)
                {
                    inputUpdates.Add(
                        new PlanInputUpdate(
                            input.Id,
                            rebased.TargetPath));
                }
            }

            foreach (SourceFileUpdate update in sourceUpdates)
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    UPDATE source_files
                    SET normalized_path = $normalized,
                        active_path_key = $active,
                        is_present = $present
                    WHERE id = $id
                    """,
                    cancellationToken,
                    ("$normalized", update.NormalizedPath),
                    ("$active", (object?)update.ActivePathKey ?? DBNull.Value),
                    ("$present", update.IsPresent),
                    ("$id", update.Id));
            }

            foreach (PlanInputUpdate update in inputUpdates)
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    UPDATE processing_plan_inputs
                    SET full_path = $path
                    WHERE id = $id
                    """,
                    cancellationToken,
                    ("$path", update.FullPath),
                    ("$id", update.Id));
            }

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
                ("$now", _timeProvider.GetUtcNow()));

            await transaction.CommitAsync(cancellationToken);
            return new UserDataRestorePathRebaseResult(
                RebasedSourceFileCount: sourceUpdates.Count,
                RebasedActiveSourceFileCount: sourceUpdates.Count(update =>
                    update.ActivePathKey is not null),
                MissingActiveSourceFileCount: sources.Count(source =>
                    source.ActivePathKey is not null
                    && !sourceUpdates.Any(update =>
                        update.Id == source.Id
                        && update.ActivePathKey is not null)),
                RebasedProcessingPlanInputCount: inputUpdates.Count);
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
                UserDataRestorePathRebaseErrorCode.Transaction,
                "The restored database paths could not be rebound atomically.",
                exception);
        }
    }

    private static string RequireDatabasePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Path.IsPathFullyQualified(value)
            || !File.Exists(value))
        {
            throw new UserDataBackupException(
                UserDataRestorePathRebaseErrorCode.SchemaUnknown,
                "The restored database is missing.");
        }

        return Path.GetFullPath(value);
    }

    private static IReadOnlyList<VerifiedRoot> VerifyRoots(
        IReadOnlyList<UserDataRestoreManagedRoot> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (roots.Count != 3)
        {
            throw InvalidRoots();
        }

        var verified = new List<VerifiedRoot>(3);
        foreach (UserDataRestoreManagedRoot root in roots)
        {
            if (root is null
                || root.Role is not
                    (SpaceDescriptorContract.InboxDirectory
                        or SpaceDescriptorContract.LibraryDirectory
                        or SpaceDescriptorContract.WorkDirectory)
                || verified.Any(item =>
                    StringComparer.Ordinal.Equals(
                        item.Role,
                        root.Role)))
            {
                throw InvalidRoots();
            }

            string? prior;
            string target;
            try
            {
                prior = root.PriorPath is null
                    ? null
                    : UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                        root.PriorPath,
                        nameof(root.PriorPath));
                target = UserDataBackupOwnedPathPolicy
                    .RequireNormalizedRoot(
                        root.TargetPath,
                        nameof(root.TargetPath));
            }
            catch (ArgumentException exception)
            {
                throw new UserDataBackupException(
                    UserDataRestorePathRebaseErrorCode.RootInvalid,
                    "A managed restore root is invalid.",
                    exception);
            }

            verified.Add(new VerifiedRoot(root.Role, prior, target));
        }

        try
        {
            UserDataBackupOwnedPathPolicy.RequireNonOverlappingRoots(
                verified.Select(root => root.TargetPath),
                nameof(roots));
        }
        catch (ArgumentException exception)
        {
            throw new UserDataBackupException(
                UserDataRestorePathRebaseErrorCode.RootInvalid,
                "The managed restore roots overlap.",
                exception);
        }

        return verified;
    }

    private static string RequireTarget(
        IReadOnlyList<VerifiedRoot> roots,
        string role) =>
        roots.Single(root =>
            StringComparer.Ordinal.Equals(root.Role, role)).TargetPath;

    private static PathMapping? MapPath(
        IReadOnlyList<VerifiedRoot> roots,
        string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        string fullPath = Path.GetFullPath(path);
        VerifiedRoot? match = roots
            .Where(root =>
                root.PriorPath is not null
                && UserDataBackupOwnedPathPolicy.IsWithin(
                    root.PriorPath,
                    fullPath))
            .OrderByDescending(root => root.PriorPath!.Length)
            .FirstOrDefault();
        if (match is null)
        {
            return null;
        }

        string relative = Path.GetRelativePath(
            match.PriorPath!,
            fullPath);
        string rebased = Path.GetFullPath(
            Path.Combine(match.TargetPath, relative));
        if (!UserDataBackupOwnedPathPolicy.IsWithin(
                match.TargetPath,
                rebased))
        {
            throw new UserDataBackupException(
                UserDataRestorePathRebaseErrorCode.Transaction,
                "A rebased path escaped its managed role root.");
        }

        return new PathMapping(
            match.Role,
            relative.Replace('\\', '/'),
            rebased);
    }

    private static string OriginalIdentity(PathMapping mapping) =>
        $"{mapping.Role}\u001f{mapping.RelativePath}";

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

    private static async Task EnsureSettingsIdentityAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id FROM app_settings ORDER BY Id";
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)
            || reader.GetInt64(0) != 1
            || await reader.ReadAsync(cancellationToken))
        {
            throw new UserDataBackupException(
                UserDataRestorePathRebaseErrorCode.SettingsInvalid,
                "The restored database has invalid settings identity.");
        }
    }

    private static async Task<SourceFile[]> ReadSourceFilesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT id, normalized_path, active_path_key, is_present
            FROM source_files
            ORDER BY id
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<SourceFile>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new SourceFile(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt64(3) != 0));
        }

        return rows.ToArray();
    }

    private static async Task<ProcessingPlanInput[]> ReadPlanInputsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT id, full_path
            FROM processing_plan_inputs
            ORDER BY id
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<ProcessingPlanInput>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ProcessingPlanInput(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1)));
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

    private static UserDataBackupException InvalidRoots() =>
        new(
            UserDataRestorePathRebaseErrorCode.RootInvalid,
            "The restore root mapping is incomplete or invalid.");

    private static UserDataBackupException SchemaUnknown(
        string message) =>
        new(
            UserDataRestorePathRebaseErrorCode.SchemaUnknown,
            message);

    private sealed record VerifiedRoot(
        string Role,
        string? PriorPath,
        string TargetPath);

    private sealed record SourceFile(
        Guid Id,
        string NormalizedPath,
        string? ActivePathKey,
        bool IsPresent);

    private sealed record SourceFileUpdate(
        Guid Id,
        string NormalizedPath,
        string? ActivePathKey,
        bool IsPresent);

    private sealed record ProcessingPlanInput(
        Guid Id,
        string FullPath);

    private sealed record PlanInputUpdate(
        Guid Id,
        string FullPath);

    private sealed record PathMapping(
        string Role,
        string RelativePath,
        string TargetPath);
}
