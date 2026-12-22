using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class SqliteUserDataRelocationDatabaseRebinderTests
{
    private static readonly DateTimeOffset Instant =
        DateTimeOffset.Parse("2026-10-28T10:00:00Z");

    [Fact]
    public async Task Drained_database_rebases_only_verified_persistent_paths()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedDrainedDatabaseAsync(directory.Path);
        var rebinder = new SqliteUserDataRelocationDatabaseRebinder(
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseRebindResult result =
            await rebinder.RebindAsync(
                new FakeMaintenanceUse(),
                new FakeTarget(databasePath),
                Request(),
                TestContext.Current.CancellationToken);

        Assert.Equal(1, result.RebasedSourceFileCount);
        Assert.Equal(1, result.RebasedProcessingPlanInputCount);
        Assert.Equal(
            @"T:\relocated\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT normalized_path FROM source_files"));
        Assert.Equal(
            @"T:\old\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT input_path FROM conflict_cases"));
        Assert.Equal(
            @"T:\old\work\cleanup.tmp",
            await ScalarStringAsync(
                databasePath,
                "SELECT controlled_path FROM ingest_cleanup_entries"));
    }

    [Fact]
    public async Task Same_space_relocation_preserves_saved_view_identity_and_raw_definition()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedDrainedDatabaseAsync(directory.Path);
        Guid viewId = Guid.NewGuid();
        const string raw =
            "{\"media\":\"Comic\",\"tagIds\":[\"11111111-1111-1111-1111-111111111111\"],\"sortField\":\"ActualFilename\"}";
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO saved_views
                (id, name, version, definition_version, definition_json)
            VALUES
                ($id, 'Relocate retention', 7, 1, $json)
            """,
            ("$id", viewId),
            ("$json", raw));
        var rebinder = new SqliteUserDataRelocationDatabaseRebinder(
            new SqliteUserDataRestorePathRebaser());

        await rebinder.RebindAsync(
            new FakeMaintenanceUse(),
            new FakeTarget(databasePath),
            Request(),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            viewId,
            Guid.Parse(await ScalarStringAsync(
                databasePath,
                "SELECT id FROM saved_views")));
        Assert.Equal(
            "Relocate retention",
            await ScalarStringAsync(
                databasePath,
                "SELECT name FROM saved_views"));
        Assert.Equal(
            7L,
            await ScalarInt64Async(
                databasePath,
                "SELECT version FROM saved_views"));
        Assert.Equal(
            1L,
            await ScalarInt64Async(
                databasePath,
                "SELECT definition_version FROM saved_views"));
        Assert.Equal(
            raw,
            await ScalarStringAsync(
                databasePath,
                "SELECT definition_json FROM saved_views"));
    }

    [Fact]
    public async Task Open_conflict_blocks_before_paths_are_changed()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedDrainedDatabaseAsync(directory.Path);
        await ExecuteAsync(
            databasePath,
            "UPDATE conflict_cases SET status = 'open'");
        var rebinder = new SqliteUserDataRelocationDatabaseRebinder(
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => rebinder.RebindAsync(
                    new FakeMaintenanceUse(),
                    new FakeTarget(databasePath),
                    Request(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRelocationDatabaseErrorCode.ActiveConflicts,
            exception.Code);
        Assert.Equal(
            @"T:\old\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT normalized_path FROM source_files"));
    }

    [Fact]
    public async Task Nonterminal_ingest_and_pending_cleanup_block_relocation()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedDrainedDatabaseAsync(directory.Path);
        await ExecuteAsync(
            databasePath,
            """
            UPDATE ingest_operations SET stage = 'staged';
            UPDATE ingest_cleanup_entries SET completed_at_utc = NULL;
            """);
        var rebinder = new SqliteUserDataRelocationDatabaseRebinder(
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => rebinder.ValidateAsync(
                    new FakeMaintenanceUse(),
                    new FakeTarget(databasePath),
                    Request(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRelocationDatabaseErrorCode.NonterminalIngest,
            exception.Code);
    }

    [Fact]
    public async Task Nonterminal_software_launch_blocks_relocation()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedDrainedDatabaseAsync(directory.Path);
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
                 $payload, $waiverSha, 1, $executable, 3,
                 $executableSha, 'starting', 0, $now, $now)
            """,
            ("$launchId", launchId.ToString("D")),
            ("$configSha", new string('A', 64)),
            ("$importSha", new string('B', 64)),
            ("$payload", "publication/payload"),
            ("$waiverSha", new string('C', 64)),
            ("$executable", "publication/payload/app.exe"),
            ("$executableSha", new string('D', 64)),
            ("$now", Instant));
        await NormalizeStandaloneAsync(databasePath);
        var rebinder = new SqliteUserDataRelocationDatabaseRebinder(
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => rebinder.ValidateAsync(
                    new FakeMaintenanceUse(),
                    new FakeTarget(databasePath),
                    Request(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            SoftwareLaunchLedgerDatabasePolicy.RelocationNonterminalCode,
            exception.Code);
        Assert.Equal(
            @"T:\old\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT normalized_path FROM source_files"));
    }

    [Fact]
    public async Task Unknown_operational_status_fails_closed()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedDrainedDatabaseAsync(directory.Path);
        await ExecuteAsync(
            databasePath,
            "UPDATE ingest_operations SET stage = 'futurestage'");
        var rebinder = new SqliteUserDataRelocationDatabaseRebinder(
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => rebinder.ValidateAsync(
                    new FakeMaintenanceUse(),
                    new FakeTarget(databasePath),
                    Request(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRelocationDatabaseErrorCode.NonterminalIngest,
            exception.Code);
        Assert.Contains(
            exception.Blocks,
            block => block.Kind
                == UserDataRelocationDatabaseBlockKind.NonterminalIngest);
    }

    [Fact]
    public async Task Database_sidecar_is_rejected_without_mutation()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedDrainedDatabaseAsync(directory.Path);
        await File.WriteAllBytesAsync(
            databasePath + "-journal",
            [0],
            TestContext.Current.CancellationToken);
        var rebinder = new SqliteUserDataRelocationDatabaseRebinder(
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => rebinder.RebindAsync(
                    new FakeMaintenanceUse(),
                    new FakeTarget(databasePath),
                    Request(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRelocationDatabaseErrorCode.SidecarPresent,
            exception.Code);
        Assert.Equal(
            @"T:\old\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT normalized_path FROM source_files"));
    }

    [Fact]
    public async Task Unknown_applied_migration_fails_closed()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedDrainedDatabaseAsync(directory.Path);
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ('99999999999999_FutureMigration', '99.0.0')
            """);
        var rebinder = new SqliteUserDataRelocationDatabaseRebinder(
            new SqliteUserDataRestorePathRebaser());

        UserDataRelocationDatabaseException exception =
            await Assert.ThrowsAsync<UserDataRelocationDatabaseException>(
                () => rebinder.ValidateAsync(
                    new FakeMaintenanceUse(),
                    new FakeTarget(databasePath),
                    Request(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRelocationDatabaseErrorCode.MigrationsUnknown,
            exception.Code);
        Assert.Equal(
            @"T:\old\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT normalized_path FROM source_files"));
    }

    private static UserDataRelocationDatabaseRebindRequest Request() =>
        new(
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "inbox\u001fphoto.jpg"
            });

    private static async Task<string> SeedDrainedDatabaseAsync(
        string directory)
    {
        string databasePath = Path.Combine(directory, "space.db");
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString())
            .Options;
        await using (var context = new MediaDesktopDbContext(options))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        Guid inboxId = Guid.NewGuid();
        Guid planId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO app_settings
                (Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                 AutoScanEnabled, page_refresh_enabled, UpdatedAtUtc)
            VALUES
                (1, $inbox, $library, $work, 1, 1, $now);
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ($inboxId, 'completed', 'image', 'photo.jpg',
                 'direct', 0, $now, $now);
            INSERT INTO source_files
                (id, inbox_item_id, normalized_path, active_path_key,
                 filename, extension, size, last_write_time_utc,
                 first_observed_at_utc, stable_observation_count, sha256,
                 is_present, is_primary)
            VALUES
                ($sourceId, $inboxId, $sourcePath, $sourcePath,
                 'photo.jpg', '.jpg', 3, $now, $now, 1, $sha, 1, 1);
            INSERT INTO processing_plans
                (id, inbox_item_id, processor_key, processor_version,
                 processor_display_name, capability, output_filename,
                 work_directory_relative_path, step_keys_json, created_at_utc)
            VALUES
                ($planId, $inboxId, 'test', '1', 'Test', 'test',
                 'output.jpg', 'test-work', '[]', $now);
            INSERT INTO processing_plan_inputs
                (id, plan_id, source_file_id, role, full_path, filename,
                 size, last_write_time_utc, sha256)
            VALUES
                ($inputId, $planId, $sourceId, 'source', $sourcePath,
                 'photo.jpg', 3, $now, $sha);
            INSERT INTO conflict_cases
                (id, inbox_item_id, active_inbox_item_id, status, input_path,
                 input_size, input_last_write_time_utc, input_sha256,
                 target_filename, metadata_version, created_at_utc,
                 updated_at_utc)
            VALUES
                ($conflictId, $inboxId, NULL, 'resolved', $sourcePath,
                 3, $now, $sha, 'photo.jpg', 1, $now, $now);
            INSERT INTO ingest_operations
                (id, inbox_item_id, active_inbox_item_id, stage, disposition,
                 source_path, source_size, source_last_write_time_utc,
                 source_sha256, target_filename, staged_path,
                 target_temporary_path, backup_state, cleanup_attempt_count,
                 metadata_snapshot_json, created_at_utc, updated_at_utc)
            VALUES
                ($operationId, $inboxId, NULL, 'completed', 'create',
                 $sourcePath, 3, $now, $sha, 'photo.jpg',
                 $oldWorkPath, $oldWorkPath, 'notrequired', 0, '{}', $now, $now);
            INSERT INTO ingest_cleanup_entries
                (id, operation_id, ordinal, cleanup_kind, controlled_path,
                 size, sha256, completed_at_utc)
            VALUES
                ($cleanupId, $operationId, 0, 'inboxsource', $oldWorkPath,
                 3, $sha, $now);
            """,
            ("$inbox", @"T:\old\inbox"),
            ("$library", @"T:\old\library"),
            ("$work", @"T:\old\work"),
            ("$now", Instant),
            ("$inboxId", inboxId),
            ("$sourceId", Guid.NewGuid()),
            ("$sourcePath", @"T:\old\inbox\photo.jpg"),
            ("$sha", new string('A', 64)),
            ("$planId", planId),
            ("$inputId", Guid.NewGuid()),
            ("$conflictId", Guid.NewGuid()),
            ("$operationId", operationId),
            ("$oldWorkPath", @"T:\old\work\cleanup.tmp"),
            ("$cleanupId", Guid.NewGuid()));
        await NormalizeStandaloneAsync(databasePath);
        return databasePath;
    }

    private static async Task NormalizeStandaloneAsync(string databasePath)
    {
        string? mode;
        await using (var connection = OpenConnectionAsync(databasePath))
        {
            await connection.OpenAsync(
                TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode = DELETE;";
            mode = Convert.ToString(
                await command.ExecuteScalarAsync(
                    TestContext.Current.CancellationToken),
                System.Globalization.CultureInfo.InvariantCulture);
        }
        if (!StringComparer.OrdinalIgnoreCase.Equals(mode, "delete"))
        {
            throw new InvalidOperationException(
                "The relocation fixture could not be normalized to standalone mode.");
        }
        if (File.Exists(databasePath + "-wal")
            || File.Exists(databasePath + "-shm")
            || File.Exists(databasePath + "-journal"))
        {
            throw new InvalidOperationException(
                "The relocation fixture retained a SQLite sidecar.");
        }
    }

    private static async Task ExecuteAsync(
        string databasePath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = OpenConnectionAsync(databasePath);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(
            TestContext.Current.CancellationToken);
    }

    private static async Task<string> ScalarStringAsync(
        string databasePath,
        string sql)
    {
        await using var connection = OpenConnectionAsync(databasePath);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(
            await command.ExecuteScalarAsync(
                TestContext.Current.CancellationToken),
            System.Globalization.CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException(
                "The scalar result is missing.");
    }

    private static async Task<long> ScalarInt64Async(
        string databasePath,
        string sql)
    {
        await using var connection = OpenConnectionAsync(databasePath);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(
            TestContext.Current.CancellationToken);
        return value is null
            ? throw new InvalidOperationException(
                "The scalar result is missing.")
            : Convert.ToInt64(
                value,
                System.Globalization.CultureInfo.InvariantCulture);
    }

    private static SqliteConnection OpenConnectionAsync(
        string databasePath) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());

    private sealed class FakeMaintenanceUse : IManagedSpaceMaintenanceUse
    {
        private static readonly Guid MigrationIdentifier = Guid.Parse(
            "11111111-1111-1111-1111-111111111111");
        private readonly Guid _migrationId = MigrationIdentifier;

        public Guid MigrationId => _migrationId;
        public void EnsureActive() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeTarget : IManagedSpaceRelocationTarget
    {
        private static readonly SpaceId SpaceIdentifier = new(
            Guid.Parse("22222222-2222-2222-2222-222222222222"));
        private readonly string _databasePath;
        private readonly SpaceContext _source;
        private readonly SpaceContext _target;

        public FakeTarget(string databasePath)
        {
            _databasePath = databasePath;
            _source = Context(@"T:\old");
            _target = Context(@"T:\relocated");
        }

        public Guid MigrationId => Guid.Parse(
            "11111111-1111-1111-1111-111111111111");
        public SpaceId SpaceId => SpaceIdentifier;
        public SpaceContext SourceContext => _source;
        public SpaceContext TargetContext => _target;
        public string SourceDatabasePath => Path.Combine(
            _source.DataRoot.CanonicalPath,
            "database",
            "space.db");
        public string OwnedStagedDatabasePath => _databasePath;

        public IManagedSpaceMaintenanceUse RetainUse() =>
            new FakeMaintenanceUse();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private SpaceContext Context(string root)
        {
            var descriptor = new SpaceDescriptor(
                SpaceIdentifier,
                "Relocation");
            var identity = new RootIdentity(
                volumeSerialNumber: root.EndsWith(
                    "relocated",
                    StringComparison.OrdinalIgnoreCase)
                        ? 2UL
                        : 1UL,
                fileId: root.EndsWith(
                    "relocated",
                    StringComparison.OrdinalIgnoreCase)
                        ? new string('2', 32)
                        : new string('1', 32));
            return new SpaceContext(
                descriptor,
                new RootIdentitySnapshot(
                    identity,
                    root,
                    ancestorIdentities: [],
                    ancestryVerified: false),
                new string('A', 64));
        }
    }
}
