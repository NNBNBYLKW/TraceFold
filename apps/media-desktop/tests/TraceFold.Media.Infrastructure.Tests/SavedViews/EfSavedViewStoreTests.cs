using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.SavedViews;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.SavedViews;

public sealed class EfSavedViewStoreTests
{
    [Fact]
    public async Task Saved_views_migration_preserves_existing_current_host_data()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAtMigrationAsync(
                "20261028110000_P3BAudioMetadata");
        Assert.DoesNotContain(
            "saved_views",
            await database.ReadTableNamesAsync());
        await database.ExecuteSqlAsync(
            """
            INSERT INTO app_settings
                (Id, InboxDirectory, LibraryDirectory, WorkDirectory,
                 UpdatedAtUtc)
            VALUES
                (1, 'T:\pre-existing\inbox',
                 'T:\pre-existing\library', 'T:\pre-existing\work',
                 '2026-10-29T12:00:00+00:00')
            """);

        await database.MigrateAsync();

        Assert.Contains(
            "saved_views",
            await database.ReadTableNamesAsync());
        Assert.Equal(
            @"T:\pre-existing\library",
            await database.ScalarAsync<string>(
                "SELECT LibraryDirectory FROM app_settings WHERE Id = 1"));
        var store = new EfSavedViewStore(
            database.CreateContextFactory());
        Assert.Empty(await store.ListAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Create_update_rename_and_delete_use_stable_id_and_exact_cas()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfSavedViewStore(
            database.CreateContextFactory());

        SavedLibraryView created = await store.CreateAsync(
            "  Current filters  ",
            SavedViewLimits.DefinitionVersion,
            """{"definition":"v1"}""",
            TestContext.Current.CancellationToken);
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal(1, created.Version);
        Assert.Equal("Current filters", created.Name);

        SavedViewWriteResult updated =
            await store.TryUpdateDefinitionAsync(
                created.Id,
                1,
                2,
                """{"definition":"v2"}""",
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewWriteStatus.Saved, updated.Status);
        Assert.Equal(created.Id, updated.View!.Id);
        Assert.Equal(2, updated.View.Version);
        Assert.Equal(2, updated.View.DefinitionVersion);

        SavedViewWriteResult stale =
            await store.TryRenameAsync(
                created.Id,
                1,
                "stale",
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewWriteStatus.VersionConflict, stale.Status);
        Assert.Null(stale.View);
        SavedLibraryView afterStale = Assert.IsType<SavedLibraryView>(
            await store.FindAsync(
                created.Id,
                TestContext.Current.CancellationToken));
        Assert.Equal(2, afterStale.Version);
        Assert.Equal(created.Name, afterStale.Name);

        SavedViewWriteResult renamed =
            await store.TryRenameAsync(
                created.Id,
                2,
                "Renamed",
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewWriteStatus.Saved, renamed.Status);
        Assert.Equal(created.Id, renamed.View!.Id);
        Assert.Equal(3, renamed.View.Version);
        Assert.Equal("""{"definition":"v2"}""", renamed.View.DefinitionJson);
        Assert.Equal(2, renamed.View.DefinitionVersion);

        SavedViewWriteResult deleted =
            await store.TryDeleteAsync(
                created.Id,
                3,
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewWriteStatus.Saved, deleted.Status);
        Assert.Null(deleted.View);
        Assert.Null(await store.FindAsync(
            created.Id,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unknown_definition_version_and_raw_payload_survive_rename()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfSavedViewStore(
            database.CreateContextFactory());
        const string raw = "{ \"future\": [ 1, 2 ], \"opaque\": true }";
        SavedLibraryView created = await store.CreateAsync(
            "Future",
            99,
            raw,
            TestContext.Current.CancellationToken);

        SavedViewWriteResult renamed =
            await store.TryRenameAsync(
                created.Id,
                created.Version,
                "Renamed future",
                TestContext.Current.CancellationToken);

        Assert.Equal(SavedViewWriteStatus.Saved, renamed.Status);
        SavedLibraryView renamedView =
            Assert.IsType<SavedLibraryView>(renamed.View);
        Assert.Equal(created.Id, renamedView.Id);
        Assert.Equal(created.Version + 1, renamedView.Version);
        Assert.Equal(99, renamedView.DefinitionVersion);
        Assert.Equal(raw, renamedView.DefinitionJson);
        SavedLibraryView loaded = Assert.IsType<SavedLibraryView>(
            await store.FindAsync(
                created.Id,
                TestContext.Current.CancellationToken));
        Assert.Equal(created.Id, loaded.Id);
        Assert.Equal(renamedView.Version, loaded.Version);
        Assert.Equal(99, loaded.DefinitionVersion);
        Assert.Equal(raw, loaded.DefinitionJson);
    }

    [Fact]
    public async Task Same_id_in_two_host_databases_resolves_only_in_its_own_host()
    {
        await using TestMediaDatabase first =
            await TestMediaDatabase.CreateAsync();
        await using TestMediaDatabase second =
            await TestMediaDatabase.CreateAsync();
        await first.MigrateAsync();
        await second.MigrateAsync();
        Guid id = Guid.NewGuid();
        await InsertAsync(
            first.DatabasePath,
            id,
            "First",
            """{"host":"first"}""");
        await InsertAsync(
            second.DatabasePath,
            id,
            "Second",
            """{"host":"second"}""");
        var firstStore = new EfSavedViewStore(
            first.CreateContextFactory());
        var secondStore = new EfSavedViewStore(
            second.CreateContextFactory());

        SavedLibraryView firstView = Assert.IsType<SavedLibraryView>(
            await firstStore.FindAsync(
                id,
                TestContext.Current.CancellationToken));
        SavedLibraryView secondView = Assert.IsType<SavedLibraryView>(
            await secondStore.FindAsync(
                id,
                TestContext.Current.CancellationToken));

        Assert.Equal("""{"host":"first"}""", firstView.DefinitionJson);
        Assert.Equal("""{"host":"second"}""", secondView.DefinitionJson);
        Assert.Equal(id, firstView.Id);
        Assert.Equal(id, secondView.Id);
    }

    [Fact]
    public async Task Oversized_corrupt_payload_fails_closed_before_rows_are_returned()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid id = Guid.NewGuid();
        await ExecuteAsync(
            database.DatabasePath,
            """
            PRAGMA ignore_check_constraints = ON;
            INSERT INTO saved_views
                (id, name, version, definition_version, definition_json)
            VALUES
                ($id, 'Oversized', 1, 1, $payload);
            """,
            ("$id", id.ToString()),
            ("$payload", new string(
                'x',
                SavedViewLimits.MaximumDefinitionBytes + 1)));
        var store = new EfSavedViewStore(
            database.CreateContextFactory());

        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.ListAsync(
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            SavedViewIssueCode.DefinitionTooLarge,
            exception.Message);
    }

    [Fact]
    public async Task Definition_utf8_budget_is_enforced_on_write()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfSavedViewStore(
            database.CreateContextFactory());
        string exact = new(
            'x',
            SavedViewLimits.MaximumDefinitionBytes);

        SavedLibraryView created = await store.CreateAsync(
            "Exact budget",
            1,
            exact,
            TestContext.Current.CancellationToken);
        Assert.Equal(exact, created.DefinitionJson);

        ArgumentException exception =
            await Assert.ThrowsAsync<ArgumentException>(
                () => store.CreateAsync(
                    "Over budget",
                    1,
                    exact + "x",
                    TestContext.Current.CancellationToken));
        Assert.Equal("definitionJson", exception.ParamName);
        Assert.StartsWith(
            SavedViewIssueCode.DefinitionTooLarge,
            exception.Message,
            StringComparison.Ordinal);
        Assert.Single(await store.ListAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rename_with_oversized_persisted_definition_fails_without_mutation()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfSavedViewStore(
            database.CreateContextFactory());
        SavedLibraryView created = await store.CreateAsync(
            "Before",
            1,
            """{"definition":"bounded"}""",
            TestContext.Current.CancellationToken);
        string oversized = new(
            'x',
            SavedViewLimits.MaximumDefinitionBytes + 1);
        await ExecuteAsync(
            database.DatabasePath,
            """
            PRAGMA ignore_check_constraints = ON;
            UPDATE saved_views
            SET definition_json = $payload
            WHERE upper(id) = upper($id);
            """,
            ("$id", created.Id.ToString()),
            ("$payload", oversized));
        RawSavedViewState before =
            await ReadSavedViewStateAsync(
                database.DatabasePath,
                created.Id);

        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.TryRenameAsync(
                    created.Id,
                    created.Version,
                    "After",
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            SavedViewIssueCode.DefinitionTooLarge,
            exception.Message);
        RawSavedViewState after =
            await ReadSavedViewStateAsync(
                database.DatabasePath,
                created.Id);
        Assert.Equal(before.Name, after.Name);
        Assert.Equal(before.Version, after.Version);
        Assert.True(
            before.DefinitionBytes.AsSpan().SequenceEqual(
                after.DefinitionBytes));
    }

    [Fact]
    public async Task Rename_with_invalid_utf8_definition_fails_without_mutation()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfSavedViewStore(
            database.CreateContextFactory());
        SavedLibraryView created = await store.CreateAsync(
            "Before",
            1,
            """{"definition":"bounded"}""",
            TestContext.Current.CancellationToken);
        byte[] invalidUtf8 = [0x80];
        await ExecuteAsync(
            database.DatabasePath,
            """
            UPDATE saved_views
            SET definition_json = $payload
            WHERE upper(id) = upper($id);
            """,
            ("$id", created.Id.ToString()),
            ("$payload", invalidUtf8));
        RawSavedViewState before =
            await ReadSavedViewStateAsync(
                database.DatabasePath,
                created.Id);

        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.TryRenameAsync(
                    created.Id,
                    created.Version,
                    "After",
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            SavedViewIssueCode.StoreFailed,
            exception.Message);
        Assert.IsType<DecoderFallbackException>(
            exception.InnerException);
        RawSavedViewState after =
            await ReadSavedViewStateAsync(
                database.DatabasePath,
                created.Id);
        Assert.Equal(before.Name, after.Name);
        Assert.Equal(before.Version, after.Version);
        Assert.True(
            before.DefinitionBytes.AsSpan().SequenceEqual(
                after.DefinitionBytes));
    }

    [Fact]
    public async Task D1_restore_sanitization_preserves_identity_cas_and_raw_definition()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var store = new EfSavedViewStore(
            database.CreateContextFactory());
        const string raw = "{\"kind\":\"restore-retention\",\"tagIds\":[\"11111111-1111-1111-1111-111111111111\"]}";
        SavedLibraryView created = await store.CreateAsync(
            "Restore retention",
            1,
            raw,
            TestContext.Current.CancellationToken);
        string restoredDatabasePath = Path.Combine(
            Path.GetDirectoryName(database.DatabasePath)!,
            "staged-restore.db");
        await SqliteDatabaseBackupEngine.CaptureAsync(
            database.DatabasePath,
            restoredDatabasePath,
            TestContext.Current.CancellationToken,
            SqliteOpenMode.ReadOnly);
        var restoredStore = new EfSavedViewStore(
            Factory(restoredDatabasePath));
        SavedLibraryView captured = Assert.IsType<SavedLibraryView>(
            await restoredStore.FindAsync(
                created.Id,
                TestContext.Current.CancellationToken));
        Assert.Equal(raw, captured.DefinitionJson);
        var sanitizer = new SqliteStagedRestoreSanitizer();

        await sanitizer.SanitizeAsync(
            restoredDatabasePath,
            Path.GetDirectoryName(restoredDatabasePath)!,
            TestContext.Current.CancellationToken);

        SavedLibraryView restored = Assert.IsType<SavedLibraryView>(
            await restoredStore.FindAsync(
                created.Id,
                TestContext.Current.CancellationToken));
        Assert.Equal(created.Id, restored.Id);
        Assert.Equal(created.Version, restored.Version);
        Assert.Equal(created.Name, restored.Name);
        Assert.Equal(created.DefinitionVersion, restored.DefinitionVersion);
        Assert.Equal(raw, restored.DefinitionJson);
        Assert.Equal(
            raw,
            Assert.IsType<SavedLibraryView>(
                await store.FindAsync(
                    created.Id,
                    TestContext.Current.CancellationToken))
                .DefinitionJson);
    }

    private static async Task InsertAsync(
        string databasePath,
        Guid id,
        string name,
        string definitionJson)
    {
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO saved_views
                (id, name, version, definition_version, definition_json)
            VALUES
                ($id, $name, 1, 1, $json);
            """,
            ("$id", id.ToString()),
            ("$name", name),
            ("$json", definitionJson));
    }

    private static async Task ExecuteAsync(
        string databasePath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        await command.ExecuteNonQueryAsync(
            TestContext.Current.CancellationToken);
    }

    private static async Task<RawSavedViewState> ReadSavedViewStateAsync(
        string databasePath,
        Guid id)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT name,
                   version,
                   CAST(definition_json AS BLOB)
            FROM saved_views
            WHERE upper(id) = upper($id)
            """;
        command.Parameters.AddWithValue("$id", id.ToString());
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(
                TestContext.Current.CancellationToken);
        if (!await reader.ReadAsync(
            TestContext.Current.CancellationToken))
        {
            throw new InvalidDataException(
                "Expected saved view row was not found.");
        }
        return new(
            reader.GetString(0),
            reader.GetInt64(1),
            reader.GetFieldValue<byte[]>(2));
    }

    private static IDbContextFactory<MediaDesktopDbContext> Factory(
        string databasePath)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(
                new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Mode = SqliteOpenMode.ReadWrite,
                    Pooling = false
                }.ToString())
            .Options;
        return new ContextFactory(options);
    }

    private sealed class ContextFactory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public ValueTask<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new MediaDesktopDbContext(options));
    }

    private sealed record RawSavedViewState(
        string Name,
        long Version,
        byte[] DefinitionBytes);
}
