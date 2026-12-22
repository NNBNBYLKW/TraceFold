using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Backup;

/// <summary>
/// Same-Space relocation adapter. It reuses only D1's validated path-rebase
/// mechanics for settings, source_files and processing_plan_inputs. Operational
/// rows are checked for a truly drained state and retained as provenance; no
/// staged, temporary or cleanup path is promoted into target authority.
/// </summary>
public sealed class SqliteUserDataRelocationDatabaseRebinder(
    IUserDataRestorePathRebaser rebaser)
    : IUserDataRelocationDatabaseRebinder
{
    private readonly IUserDataRestorePathRebaser _rebaser =
        rebaser ?? throw new ArgumentNullException(nameof(rebaser));

    public async Task ValidateAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        UserDataRelocationDatabaseRebindRequest request,
        CancellationToken cancellationToken)
    {
        RequireMaintenanceTarget(maintenanceUse, target);
        ValidateRequest(request);
        string databasePath = RequireStandaloneDatabase(
            target.OwnedStagedDatabasePath);

        try
        {
            await RequireKnownCurrentMigrationsAsync(
                databasePath,
                cancellationToken);
            await RequireDrainedOperationalStateAsync(
                databasePath,
                cancellationToken);
            await _rebaser.ValidateAsync(databasePath, cancellationToken);
        }
        catch (UserDataRelocationDatabaseException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UserDataBackupException exception)
            when (exception.Code
                == UserDataRestorePathRebaseErrorCode.ActiveSourceUnmapped)
        {
            throw Blocked(
                UserDataRelocationDatabaseErrorCode.ActiveSourceUnmapped,
                "An active source path cannot be proved within the relocation inventory.",
                UserDataRelocationDatabaseBlockKind.UnmappedActiveSource,
                "source_files",
                affectedCount: 1,
                exception);
        }
        catch (UserDataBackupException exception)
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.SchemaUnknown,
                "The relocation database schema is not recognized.",
                innerException: exception);
        }
        catch (SqliteException exception)
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.Transaction,
                "The relocation database could not be validated.",
                innerException: exception);
        }
    }

    public async Task<UserDataRelocationDatabaseRebindResult> RebindAsync(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target,
        UserDataRelocationDatabaseRebindRequest request,
        CancellationToken cancellationToken)
    {
        await ValidateAsync(
            maintenanceUse,
            target,
            request,
            cancellationToken);
        maintenanceUse.EnsureActive();
        string databasePath = RequireStandaloneDatabase(
            target.OwnedStagedDatabasePath);
        IReadOnlyList<UserDataRestoreManagedRoot> roots =
            RelocationRoots(target);

        try
        {
            UserDataRestorePathRebaseResult rebased =
                await _rebaser.RebaseAsync(
                    databasePath,
                    roots,
                    request.AvailableOriginalIdentities,
                    cancellationToken);
            RequireNoSidecars(databasePath);

            // Recheck after the mutation so an unexpected concurrent operational
            // row or journal sidecar cannot pass into review.
            await RequireDrainedOperationalStateAsync(
                databasePath,
                cancellationToken);
            RequireNoSidecars(databasePath);
            (long databaseLength, string databaseSha256) =
                await DatabaseIdentityAsync(
                    databasePath,
                    cancellationToken);
            string[] appliedMigrations =
                await ReadAppliedMigrationsAsync(
                    databasePath,
                    cancellationToken);

            return new UserDataRelocationDatabaseRebindResult(
                rebased.RebasedSourceFileCount,
                rebased.RebasedActiveSourceFileCount,
                rebased.MissingActiveSourceFileCount,
                rebased.RebasedProcessingPlanInputCount,
                await CountRowsAsync(
                    databasePath,
                    "conflict_cases",
                    cancellationToken),
                await CountRowsAsync(
                    databasePath,
                    "ingest_operations",
                    cancellationToken),
                await CountRowsAsync(
                    databasePath,
                    "ingest_cleanup_entries",
                    cancellationToken),
                databaseLength,
                databaseSha256,
                appliedMigrations);
        }
        catch (UserDataRelocationDatabaseException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UserDataBackupException exception)
            when (exception.Code
                == UserDataRestorePathRebaseErrorCode.ActiveSourceUnmapped)
        {
            throw Blocked(
                UserDataRelocationDatabaseErrorCode.ActiveSourceUnmapped,
                "An active source path cannot be proved within the relocation inventory.",
                UserDataRelocationDatabaseBlockKind.UnmappedActiveSource,
                "source_files",
                affectedCount: 1,
                exception);
        }
        catch (UserDataBackupException exception)
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.Transaction,
                "The relocation database paths could not be rebound.",
                innerException: exception);
        }
        catch (SqliteException exception)
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.Transaction,
                "The relocation database paths could not be rebound.",
                innerException: exception);
        }
    }

    private static void ValidateRequest(
        UserDataRelocationDatabaseRebindRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(
            request.AvailableOriginalIdentities);
        if (request.AvailableOriginalIdentities.Any(identity =>
                string.IsNullOrWhiteSpace(identity)
                || identity.IndexOf('\u001f') <= 0
                || identity.LastIndexOf('\u001f')
                    == identity.Length - 1))
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.InventoryInvalid,
                "The verified copy inventory contains an invalid identity.");
        }
    }

    private static void RequireMaintenanceTarget(
        IManagedSpaceMaintenanceUse maintenanceUse,
        IManagedSpaceRelocationTarget target)
    {
        ArgumentNullException.ThrowIfNull(maintenanceUse);
        ArgumentNullException.ThrowIfNull(target);
        maintenanceUse.EnsureActive();
        if (maintenanceUse.MigrationId == Guid.Empty
            || maintenanceUse.MigrationId != target.MigrationId
            || !target.SpaceId.IsAssigned
            || target.SourceContext is null
            || target.TargetContext is null
            || target.SourceContext.SpaceId != target.SpaceId
            || target.TargetContext.SpaceId != target.SpaceId
            || target.SourceContext.DataRoot.Identity
                == target.TargetContext.DataRoot.Identity
            || !Path.IsPathFullyQualified(
                target.SourceDatabasePath)
            || !Path.IsPathFullyQualified(
                target.OwnedStagedDatabasePath))
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.SchemaUnknown,
                "The maintenance target capability is invalid or inactive.");
        }
    }

    private static IReadOnlyList<UserDataRestoreManagedRoot>
        RelocationRoots(
        IManagedSpaceRelocationTarget target)
    {
        string sourceRoot =
            target.SourceContext.DataRoot.CanonicalPath;
        string targetRoot =
            target.TargetContext.DataRoot.CanonicalPath;
        return
        [
            Root(
                SpaceDescriptorContract.InboxDirectory,
                sourceRoot,
                targetRoot),
            Root(
                SpaceDescriptorContract.LibraryDirectory,
                sourceRoot,
                targetRoot),
            Root(
                SpaceDescriptorContract.WorkDirectory,
                sourceRoot,
                targetRoot)
        ];

        static UserDataRestoreManagedRoot Root(
            string role,
            string source,
            string target) =>
            new(
                role,
                Path.Combine(source, role),
                Path.Combine(target, role));
    }

    private static string RequireStandaloneDatabase(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Path.IsPathFullyQualified(value)
            || !File.Exists(value))
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.SchemaUnknown,
                "The relocation database path is missing or invalid.");
        }

        string path = Path.GetFullPath(value);
        RequireNoSidecars(path);
        return path;
    }

    private static void RequireNoSidecars(string databasePath)
    {
        if (File.Exists(databasePath + "-wal")
            || File.Exists(databasePath + "-shm")
            || File.Exists(databasePath + "-journal"))
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.SidecarPresent,
                "A relocation database sidecar must be resolved before review.");
        }
    }

    private static async Task RequireKnownCurrentMigrationsAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString())
            .Options;
        await using var context = new MediaDesktopDbContext(options);

        string[] available = [.. context.Database.GetMigrations()];
        string[] applied =
            [.. await context.Database.GetAppliedMigrationsAsync(
                cancellationToken)];
        if (available.Length == 0
            || !available.ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(applied))
        {
            throw new UserDataRelocationDatabaseException(
                UserDataRelocationDatabaseErrorCode.MigrationsUnknown,
                "The staged database is not at the exact known migration set.");
        }
    }

    private static async Task RequireDrainedOperationalStateAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        await using var connection = OpenReadOnly(databasePath);
        await connection.OpenAsync(cancellationToken);
        await using SqliteTransaction transaction =
            connection.BeginTransaction(deferred: true);

        await RequireSchemaAsync(
            connection,
            transaction,
            cancellationToken);
        if (await SoftwareLaunchLedgerDatabasePolicy
                .HasUnresolvedStateAsync(
                    connection,
                    transaction,
                    cancellationToken))
        {
            throw new UserDataRelocationDatabaseException(
                SoftwareLaunchLedgerDatabasePolicy
                    .RelocationNonterminalCode,
                "Nonterminal software launch state or malformed terminal"
                + " evidence must be resolved before relocation review.");
        }

        long activeConflicts = await ScalarCountAsync(
            connection,
            transaction,
            """
            SELECT COUNT(*)
            FROM conflict_cases
            WHERE lower(status) NOT IN
                ('open', 'chosen', 'resolved', 'invalidated', 'skipped')
                OR lower(status) IN ('open', 'chosen')
            """,
            cancellationToken);
        if (activeConflicts > 0)
        {
            throw Blocked(
                UserDataRelocationDatabaseErrorCode.ActiveConflicts,
                "Open conflict cases require old-owner completion or explicit reconfirmation.",
                UserDataRelocationDatabaseBlockKind.ActiveConflict,
                "conflict_cases",
                activeConflicts);
        }

        long nonterminalIngest = await ScalarCountAsync(
            connection,
            transaction,
            """
            SELECT COUNT(*)
            FROM ingest_operations
            WHERE stage IS NULL
                OR lower(stage) NOT IN
                    ('created', 'staged', 'filecommitted',
                     'databasecommitted', 'cleanuppending', 'completed',
                     'failed', 'recoveryblocked')
                OR lower(stage) NOT IN ('completed', 'failed')
            """,
            cancellationToken);
        if (nonterminalIngest > 0)
        {
            throw Blocked(
                UserDataRelocationDatabaseErrorCode.NonterminalIngest,
                "Every ingest operation must be terminally drained before relocation review.",
                UserDataRelocationDatabaseBlockKind.NonterminalIngest,
                "ingest_operations",
                nonterminalIngest);
        }

        long pendingCleanup = await ScalarCountAsync(
            connection,
            transaction,
            """
            SELECT COUNT(*)
            FROM ingest_cleanup_entries
            WHERE completed_at_utc IS NULL
                AND retained_for_reconciliation_id IS NULL
                AND retained_at_utc IS NULL
            """,
            cancellationToken);
        if (pendingCleanup > 0)
        {
            throw Blocked(
                UserDataRelocationDatabaseErrorCode.PendingCleanup,
                "Pending cleanup identities must be resolved by their old owner.",
                UserDataRelocationDatabaseBlockKind.PendingCleanup,
                "ingest_cleanup_entries",
                pendingCleanup);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task RequireSchemaAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string[]> required =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["app_settings"] =
                [
                    "Id",
                    "InboxDirectory",
                    "LibraryDirectory",
                    "WorkDirectory"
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
                ],
                ["conflict_cases"] =
                [
                    "id",
                    "status",
                    "input_path"
                ],
                ["ingest_operations"] =
                [
                    "id",
                    "stage",
                    "source_path",
                    "staged_path",
                    "target_temporary_path"
                ],
                ["ingest_cleanup_entries"] =
                [
                    "id",
                    "operation_id",
                    "controlled_path",
                    "completed_at_utc",
                    "retained_for_reconciliation_id",
                    "retained_at_utc"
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

        foreach ((string table, string[] columns) in required)
        {
            await using var tableCommand = connection.CreateCommand();
            tableCommand.Transaction = transaction;
            tableCommand.CommandText =
                """
                SELECT COUNT(*)
                FROM sqlite_master
                WHERE type = 'table' AND name = $name
                """;
            tableCommand.Parameters.AddWithValue("$name", table);
            long exists = Convert.ToInt64(
                await tableCommand.ExecuteScalarAsync(cancellationToken),
                CultureInfo.InvariantCulture);
            if (exists != 1)
            {
                throw SchemaUnknown($"Required table {table} is missing.");
            }

            HashSet<string> actual = await ReadColumnsAsync(
                connection,
                transaction,
                table,
                cancellationToken);
            foreach (string column in columns)
            {
                if (!actual.Contains(column))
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
        string trustedTable = table switch
        {
            "app_settings" => "app_settings",
            "source_files" => "source_files",
            "processing_plan_inputs" => "processing_plan_inputs",
            "conflict_cases" => "conflict_cases",
            "ingest_operations" => "ingest_operations",
            "ingest_cleanup_entries" => "ingest_cleanup_entries",
            "software_launch_operations" =>
                "software_launch_operations",
            "software_launch_transitions" =>
                "software_launch_transitions",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA table_info({trustedTable})";
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static async Task<long> ScalarCountAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string trustedSql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = trustedSql;
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken),
            CultureInfo.InvariantCulture);
    }

    private static async Task<long> CountRowsAsync(
        string databasePath,
        string table,
        CancellationToken cancellationToken)
    {
        string trustedTable = table switch
        {
            "conflict_cases" => "conflict_cases",
            "ingest_operations" => "ingest_operations",
            "ingest_cleanup_entries" => "ingest_cleanup_entries",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
        await using var connection = OpenReadOnly(databasePath);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {trustedTable}";
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken),
            CultureInfo.InvariantCulture);
    }

    private static async Task<(long Length, string Sha256)>
        DatabaseIdentityAsync(
            string databasePath,
            CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous
                | FileOptions.SequentialScan
        };
        await using FileStream stream =
            new(databasePath, options);
        byte[] hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken);
        return (stream.Length, Convert.ToHexString(hash));
    }

    private static async Task<string[]> ReadAppliedMigrationsAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString())
            .Options;
        await using var context = new MediaDesktopDbContext(options);
        return
        [
            .. await context.Database.GetAppliedMigrationsAsync(
                cancellationToken)
        ];
    }

    private static SqliteConnection OpenReadOnly(string databasePath) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());

    private static UserDataRelocationDatabaseException SchemaUnknown(
        string message) =>
        new(
            UserDataRelocationDatabaseErrorCode.SchemaUnknown,
            message);

    private static UserDataRelocationDatabaseException Blocked(
        string code,
        string message,
        UserDataRelocationDatabaseBlockKind kind,
        string table,
        long affectedCount,
        Exception? innerException = null) =>
        new(
            code,
            message,
            [
                new UserDataRelocationDatabaseBlock(
                    kind,
                    table,
                    affectedCount)
            ],
            innerException);
}
