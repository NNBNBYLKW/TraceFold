using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class SqliteUserDataRestorePathRebaserTests
{
    private static readonly DateTimeOffset Instant =
        DateTimeOffset.Parse("2026-10-25T10:00:00Z");

    [Fact]
    public async Task Rebase_updates_settings_sources_and_processing_inputs()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedAsync(directory.Path);
        var rebaser = new SqliteUserDataRestorePathRebaser();

        UserDataRestorePathRebaseResult result =
            await rebaser.RebaseAsync(
                databasePath,
                Roots(),
                IncludedPhoto(),
                TestContext.Current.CancellationToken);

        Assert.Equal(1, result.RebasedSourceFileCount);
        Assert.Equal(1, result.RebasedActiveSourceFileCount);
        Assert.Equal(0, result.MissingActiveSourceFileCount);
        Assert.Equal(1, result.RebasedProcessingPlanInputCount);
        Assert.Equal(
            @"T:\managed\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT normalized_path FROM source_files"));
        Assert.Equal(
            @"T:\managed\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT active_path_key FROM source_files"));
        Assert.Equal(
            @"T:\managed\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT full_path FROM processing_plan_inputs"));
        Assert.Equal(
            @"T:\managed\inbox",
            await ScalarStringAsync(
                databasePath,
                "SELECT InboxDirectory FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            @"T:\managed\library",
            await ScalarStringAsync(
                databasePath,
                "SELECT LibraryDirectory FROM app_settings WHERE Id = 1"));
        Assert.Equal(
            @"T:\managed\work",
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
    }

    [Fact]
    public async Task Active_source_outside_manifest_roles_fails_without_updating_settings()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedAsync(directory.Path);
        await ExecuteAsync(
            databasePath,
            """
            UPDATE source_files
            SET normalized_path = 'T:\foreign\photo.jpg',
                active_path_key = 'T:\foreign\photo.jpg'
            """);
        var rebaser = new SqliteUserDataRestorePathRebaser();

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                rebaser.RebaseAsync(
                    databasePath,
                    Roots(),
                    IncludedPhoto(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestorePathRebaseErrorCode.ActiveSourceUnmapped,
            exception.Code);
        Assert.Equal(
            @"T:\old\inbox",
            await ScalarStringAsync(
                databasePath,
                "SELECT InboxDirectory FROM app_settings WHERE Id = 1"));
    }

    [Fact]
    public async Task Non_selected_active_source_is_mapped_but_marked_missing()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedAsync(directory.Path);
        var rebaser = new SqliteUserDataRestorePathRebaser();

        UserDataRestorePathRebaseResult result =
            await rebaser.RebaseAsync(
                databasePath,
                Roots(),
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                TestContext.Current.CancellationToken);

        Assert.Equal(1, result.RebasedSourceFileCount);
        Assert.Equal(0, result.RebasedActiveSourceFileCount);
        Assert.Equal(1, result.MissingActiveSourceFileCount);
        Assert.Equal(
            @"T:\managed\inbox\photo.jpg",
            await ScalarStringAsync(
                databasePath,
                "SELECT normalized_path FROM source_files"));
        Assert.Null(await ScalarNullableStringAsync(
            databasePath,
            "SELECT active_path_key FROM source_files"));
        Assert.Equal(
            0L,
            await ScalarInt64Async(
                databasePath,
                "SELECT is_present FROM source_files"));
    }

    [Fact]
    public async Task Validation_fails_closed_for_unknown_schema()
    {
        using TestDirectory directory = TestDirectory.Create();
        string databasePath = await SeedAsync(directory.Path);
        await ExecuteAsync(
            databasePath,
            "ALTER TABLE processing_plan_inputs "
                + "RENAME TO processing_plan_inputs_future");
        var rebaser = new SqliteUserDataRestorePathRebaser();

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                rebaser.ValidateAsync(
                    databasePath,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestorePathRebaseErrorCode.SchemaUnknown,
            exception.Code);
    }

    private static UserDataRestoreManagedRoot[] Roots() =>
    [
        new(
            "inbox",
            @"T:\old\inbox",
            @"T:\managed\inbox"),
        new(
            "library",
            @"T:\old\library",
            @"T:\managed\library"),
        new(
            "work",
            @"T:\old\work",
            @"T:\managed\work")
    ];

    private static IReadOnlySet<string> IncludedPhoto() =>
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "inbox\u001fphoto.jpg"
        };

    private static async Task<string> SeedAsync(string directory)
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
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO app_settings
                (Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                 AutoScanEnabled, page_refresh_enabled, UpdatedAtUtc)
            VALUES
                (1, $inbox, $library, $work, 1, 1, $now)
            """,
            ("$inbox", @"T:\old\inbox"),
            ("$library", @"T:\old\library"),
            ("$work", @"T:\old\work"),
            ("$now", Instant));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO inbox_items
                (id, state, media_kind, actual_filename, grouping_rule,
                 is_retryable, created_at_utc, updated_at_utc)
            VALUES
                ($id, 'readytotag', 'image', 'photo.jpg',
                 'direct', 0, $now, $now)
            """,
            ("$id", inboxId),
            ("$now", Instant));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO source_files
                (id, inbox_item_id, normalized_path, active_path_key,
                 filename, extension, size, last_write_time_utc,
                 first_observed_at_utc, stable_observation_count, sha256,
                 is_present, is_primary)
            VALUES
                ($id, $inboxId, $path, $path, 'photo.jpg', '.jpg', 3,
                 $now, $now, 1, $sha, 1, 1)
            """,
            ("$id", Guid.NewGuid()),
            ("$inboxId", inboxId),
            ("$path", @"T:\old\inbox\photo.jpg"),
            ("$now", Instant),
            ("$sha", new string('A', 64)));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO processing_plans
                (id, inbox_item_id, processor_key, processor_version,
                 processor_display_name, capability, output_filename,
                 work_directory_relative_path, step_keys_json, created_at_utc)
            VALUES
                ($id, $inboxId, 'test', '1', 'Test', 'test',
                 'output.jpg', 'test-work', '[]', $now)
            """,
            ("$id", planId),
            ("$inboxId", inboxId),
            ("$now", Instant));
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO processing_plan_inputs
                (id, plan_id, source_file_id, role, full_path, filename,
                 size, last_write_time_utc, sha256)
            VALUES
                ($id, $planId, $sourceFileId, 'source',
                 $path, 'photo.jpg', 3, $now, $sha)
            """,
            ("$id", Guid.NewGuid()),
            ("$planId", planId),
            ("$sourceFileId", Guid.NewGuid()),
            ("$path", @"T:\old\inbox\photo.jpg"),
            ("$now", Instant),
            ("$sha", new string('A', 64)));
        return databasePath;
    }

    private static async Task ExecuteAsync(
        string databasePath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenConnectionAsync(databasePath);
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
        await using var connection = await OpenConnectionAsync(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(
            await command.ExecuteScalarAsync(
                TestContext.Current.CancellationToken),
            System.Globalization.CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException(
                "The scalar result is missing.");
    }

    private static async Task<string?> ScalarNullableStringAsync(
        string databasePath,
        string sql)
    {
        await using var connection = await OpenConnectionAsync(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(
            TestContext.Current.CancellationToken);
        return value is null or DBNull
            ? null
            : Convert.ToString(
                value,
                System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<long> ScalarInt64Async(
        string databasePath,
        string sql)
    {
        await using var connection = await OpenConnectionAsync(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(
                TestContext.Current.CancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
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
}
