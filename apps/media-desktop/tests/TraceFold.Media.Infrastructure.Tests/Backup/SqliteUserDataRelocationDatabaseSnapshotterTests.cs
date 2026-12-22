using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class SqliteUserDataRelocationDatabaseSnapshotterTests
{
    private static readonly Guid MigrationId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly SpaceId SpaceId =
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"));

    [Fact]
    public async Task Capture_uses_consistent_standalone_target_and_preserves_source()
    {
        using TestDirectory directory = TestDirectory.Create();
        Fixture fixture = await CreateFixtureAsync(directory.Path);
        var snapshotter = new SqliteUserDataRelocationDatabaseSnapshotter(
            new SqliteStagedBackupValidator());

        ManagedSpaceRelocationDatabaseFacts result =
            await snapshotter.CaptureAsync(
                new FakeMaintenanceUse(),
                fixture.Target,
                TestContext.Current.CancellationToken);

        Assert.True(result.SourceDatabaseLength > 0);
        Assert.True(result.TargetDatabaseLength > 0);
        Assert.Equal(64, result.SourceDatabaseSha256.Length);
        Assert.Equal(64, result.TargetDatabaseSha256.Length);
        Assert.NotEmpty(result.AppliedMigrations);
        Assert.True(File.Exists(fixture.SourceDatabase));
        Assert.True(File.Exists(fixture.TargetDatabase));
        Assert.False(File.Exists(fixture.TargetDatabase + "-wal"));
        Assert.False(File.Exists(fixture.TargetDatabase + "-shm"));
        Assert.False(File.Exists(fixture.TargetDatabase + "-journal"));
    }

    [Fact]
    public async Task Existing_target_is_not_overwritten()
    {
        using TestDirectory directory = TestDirectory.Create();
        Fixture fixture = await CreateFixtureAsync(directory.Path);
        await File.WriteAllBytesAsync(
            fixture.TargetDatabase,
            [1, 2, 3],
            TestContext.Current.CancellationToken);
        var snapshotter = new SqliteUserDataRelocationDatabaseSnapshotter(
            new SqliteStagedBackupValidator());

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(
                () => snapshotter.CaptureAsync(
                    new FakeMaintenanceUse(),
                    fixture.Target,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "relocation.snapshot.destination_exists",
            exception.Code);
        Assert.Equal(
            new byte[] { 1, 2, 3 },
            await File.ReadAllBytesAsync(
                fixture.TargetDatabase,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Consistent_relocation_snapshot_preserves_saved_view_identity_and_raw_definition()
    {
        using TestDirectory directory = TestDirectory.Create();
        Fixture fixture = await CreateFixtureAsync(directory.Path);
        Guid viewId = Guid.NewGuid();
        const string raw =
            "{\"media\":\"Comic\",\"seriesId\":\"33333333-3333-3333-3333-333333333333\",\"sortDirection\":\"Descending\"}";
        await ExecuteAsync(
            fixture.SourceDatabase,
            """
            INSERT INTO saved_views
                (id, name, version, definition_version, definition_json)
            VALUES
                ($id, 'Snapshot retention', 9, 1, $json)
            """,
            TestContext.Current.CancellationToken,
            ("$id", viewId),
            ("$json", raw));
        var snapshotter = new SqliteUserDataRelocationDatabaseSnapshotter(
            new SqliteStagedBackupValidator());

        await snapshotter.CaptureAsync(
            new FakeMaintenanceUse(),
            fixture.Target,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            (
                viewId,
                "Snapshot retention",
                9L,
                1,
                raw
            ),
            await ReadSavedViewAsync(
                fixture.TargetDatabase,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Observe_final_replaces_target_identity_without_rebacking_up_source()
    {
        using TestDirectory directory = TestDirectory.Create();
        Fixture fixture = await CreateFixtureAsync(directory.Path);
        var snapshotter = new SqliteUserDataRelocationDatabaseSnapshotter(
            new SqliteStagedBackupValidator());
        var use = new FakeMaintenanceUse();

        ManagedSpaceRelocationDatabaseFacts captured =
            await snapshotter.CaptureAsync(
                use,
                fixture.Target,
                TestContext.Current.CancellationToken);
        await ExecuteAsync(
            fixture.TargetDatabase,
            "PRAGMA user_version = 7",
            TestContext.Current.CancellationToken);

        ManagedSpaceRelocationDatabaseFacts final =
            await snapshotter.ObserveFinalAsync(
                use,
                fixture.Target,
                captured,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            captured.SourceDatabaseLength,
            final.SourceDatabaseLength);
        Assert.Equal(
            captured.SourceDatabaseSha256,
            final.SourceDatabaseSha256);
        Assert.NotEqual(
            captured.TargetDatabaseSha256,
            final.TargetDatabaseSha256);
        Assert.False(File.Exists(fixture.TargetDatabase + "-journal"));
    }

    private static async Task<Fixture> CreateFixtureAsync(string directory)
    {
        string sourceRoot = Path.Combine(directory, "source");
        string targetRoot = Path.Combine(directory, "target");
        string sourceDatabase = Path.Combine(
            sourceRoot,
            "database",
            "space.db");
        string targetDatabase = Path.Combine(
            targetRoot,
            "database",
            "space.db");
        Directory.CreateDirectory(Path.GetDirectoryName(sourceDatabase)!);
        Directory.CreateDirectory(Path.GetDirectoryName(targetDatabase)!);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = sourceDatabase,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString())
            .Options;
        await using (var context = new MediaDesktopDbContext(options))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        SpaceContext source = Context(
            sourceRoot,
            volumeSerialNumber: 1,
            new string('1', 32));
        SpaceContext target = Context(
            targetRoot,
            volumeSerialNumber: 2,
            new string('2', 32));
        return new Fixture(
            sourceDatabase,
            targetDatabase,
            new FakeTarget(
                source,
                target,
                sourceDatabase,
                targetDatabase));
    }

    private static SpaceContext Context(
        string root,
        ulong volumeSerialNumber,
        string fileId)
    {
        var descriptor = new SpaceDescriptor(SpaceId, "Relocation");
        return new SpaceContext(
            descriptor,
            new RootIdentitySnapshot(
                new RootIdentity(volumeSerialNumber, fileId),
                root,
                ancestorIdentities: [],
                ancestryVerified: false),
            new string('A', 64));
    }

    private static async Task ExecuteAsync(
        string databasePath,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<(
        Guid Id,
        string Name,
        long Version,
        int DefinitionVersion,
        string DefinitionJson)> ReadSavedViewAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id,
                   name,
                   version,
                   definition_version,
                   definition_json
            FROM saved_views
            """;
        await using SqliteDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        var result = (
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetInt64(2),
            reader.GetInt32(3),
            reader.GetString(4));
        Assert.False(await reader.ReadAsync(cancellationToken));
        return result;
    }

    private sealed record Fixture(
        string SourceDatabase,
        string TargetDatabase,
        FakeTarget Target);

    private sealed class FakeMaintenanceUse : IManagedSpaceMaintenanceUse
    {
        public Guid MigrationId =>
            SqliteUserDataRelocationDatabaseSnapshotterTests.MigrationId;

        public void EnsureActive() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeTarget(
        SpaceContext source,
        SpaceContext target,
        string sourceDatabase,
        string targetDatabase) : IManagedSpaceRelocationTarget
    {
        public Guid MigrationId =>
            SqliteUserDataRelocationDatabaseSnapshotterTests.MigrationId;
        public SpaceId SpaceId =>
            SqliteUserDataRelocationDatabaseSnapshotterTests.SpaceId;
        public SpaceContext SourceContext { get; } = source;
        public SpaceContext TargetContext { get; } = target;
        public string SourceDatabasePath { get; } = sourceDatabase;
        public string OwnedStagedDatabasePath { get; } = targetDatabase;

        public IManagedSpaceMaintenanceUse RetainUse() =>
            new FakeMaintenanceUse();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
