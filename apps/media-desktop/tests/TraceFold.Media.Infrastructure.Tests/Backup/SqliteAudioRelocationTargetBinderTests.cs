using Microsoft.Data.Sqlite;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class SqliteAudioRelocationTargetBinderTests
{
    private static readonly Guid MigrationId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly SpaceId SpaceId =
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"));

    [Fact]
    public async Task Rebind_preserves_ids_order_and_progress_under_target_key()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid assetId = await database.SeedFormalAssetAsync(
            "track.mp3",
            "Track",
            metadataVersion: 7,
            mediaKind: MediaKind.Audio);
        var source = Context(
            @"T:\old",
            volumeSerialNumber: 1,
            new string('1', 32));
        var target = Context(
            @"T:\relocated",
            volumeSerialNumber: 2,
            new string('2', 32));
        AudioSpaceBinding sourceBinding = Binding(
            source,
            Path.Combine(
                source.DataRoot.CanonicalPath,
                "database",
                "space.db"));
        AudioSpaceBinding targetBinding = Binding(
            target,
            database.DatabasePath);
        Guid entryId = Guid.NewGuid();
        var asset = new AudioAssetReference(assetId, 7);
        var saved = new AudioSavedProgress(
            new AudioSourceVersion(
                assetId,
                7,
                assetId.ToString("N").PadRight(64, 'A'),
                1),
            TimeSpan.FromSeconds(17),
            TimeSpan.FromSeconds(60),
            false);
        var state = new AudioPersistentSnapshot(
            AudioPersistentSnapshot.CurrentSchemaVersion,
            AudioPersistentSpaceKey.FromBinding(sourceBinding),
            [new AudioQueueEntry(entryId, asset)],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>
            {
                [entryId] = saved
            },
            AudioRepeatMode.All,
            false,
            [entryId],
            new Dictionary<Guid, string>());
        string sourcePayload =
            AudioStateCodec.Encode(state, sourceBinding);
        await InsertStateAsync(
            database.DatabasePath,
            sourcePayload,
            revision: 4);
        var use = new FakeMaintenanceUse();
        var relocationTarget = new FakeTarget(
            database.DatabasePath,
            source,
            target);
        var binder = new SqliteAudioRelocationTargetBinder();

        AudioRelocationTargetBindingResult result =
            await binder.RebindIfPresentAsync(
                use,
                relocationTarget,
                TestContext.Current.CancellationToken);

        Assert.Equal(AudioRelocationTargetBindingState.Rebound, result.State);
        Assert.Equal(4L, result.PreviousRevision!.Value);
        Assert.Equal(5L, result.CommittedRevision!.Value);
        Assert.Equal(0, result.BlockedEntryCount);
        string reboundPayload = await ReadPayloadAsync(
            database.DatabasePath);
        AudioPersistentSnapshot rebound = AudioStateCodec.Decode(
            reboundPayload,
            targetBinding);
        AudioQueueEntry entry = Assert.Single(rebound.Entries);
        Assert.Equal(entryId, entry.EntryId);
        Assert.Equal(assetId, entry.Asset.AssetId);
        Assert.Equal(TimeSpan.FromSeconds(17), rebound.Progress[entryId].Position);
        Assert.Equal(new[] { entryId }, rebound.PlaybackOrder);
        Assert.Equal(AudioRepeatMode.All, rebound.RepeatMode);
        Assert.True(use.CheckCount > 0);
    }

    [Fact]
    public async Task Same_space_but_foreign_source_root_is_rejected_without_mutation()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid assetId = await database.SeedFormalAssetAsync(
            "foreign.mp3",
            "Foreign",
            metadataVersion: 2,
            mediaKind: MediaKind.Audio);
        var source = Context(
            @"T:\old",
            volumeSerialNumber: 1,
            new string('1', 32));
        var target = Context(
            @"T:\relocated",
            volumeSerialNumber: 2,
            new string('2', 32));
        var foreign = Context(
            @"T:\foreign",
            volumeSerialNumber: 3,
            new string('3', 32));
        AudioSpaceBinding foreignBinding = Binding(
            foreign,
            Path.Combine(@"T:\foreign", "database", "space.db"));
        Guid entryId = Guid.NewGuid();
        var state = new AudioPersistentSnapshot(
            AudioPersistentSnapshot.CurrentSchemaVersion,
            AudioPersistentSpaceKey.FromBinding(foreignBinding),
            [new AudioQueueEntry(
                entryId,
                new AudioAssetReference(assetId, 2))],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId],
            new Dictionary<Guid, string>());
        string payload = AudioStateCodec.Encode(state, foreignBinding);
        await InsertStateAsync(
            database.DatabasePath,
            payload,
            revision: 1);
        var binder = new SqliteAudioRelocationTargetBinder();

        AudioException exception = await Assert.ThrowsAsync<AudioException>(
            () => binder.RebindIfPresentAsync(
                new FakeMaintenanceUse(),
                new FakeTarget(database.DatabasePath, source, target),
                TestContext.Current.CancellationToken));

        Assert.Equal(AudioErrorCode.ContextMismatch, exception.Code);
        Assert.Equal(payload, await ReadPayloadAsync(database.DatabasePath));
    }

    [Fact]
    public async Task Malformed_payload_is_preserved_as_unknown()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        var source = Context(
            @"T:\old",
            volumeSerialNumber: 1,
            new string('1', 32));
        var target = Context(
            @"T:\relocated",
            volumeSerialNumber: 2,
            new string('2', 32));
        const string malformed = "{\"schemaVersion\":1";
        await InsertStateAsync(
            database.DatabasePath,
            malformed,
            revision: 8);
        var binder = new SqliteAudioRelocationTargetBinder();

        AudioRelocationTargetBindingResult result =
            await binder.RebindIfPresentAsync(
                new FakeMaintenanceUse(),
                new FakeTarget(database.DatabasePath, source, target),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AudioRelocationTargetBindingState.PreservedUnknown,
            result.State);
        Assert.Equal(malformed, await ReadPayloadAsync(database.DatabasePath));
        Assert.Equal(
            8L,
            await ScalarInt64Async(
                database.DatabasePath,
                "SELECT revision FROM audio_session_state WHERE id = 1"));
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

    private static AudioSpaceBinding Binding(
        SpaceContext context,
        string databasePath) =>
        new(
            WriterSessionReference.ForManaged(
                SpaceId,
                MigrationId,
                MigrationId),
            context.DataRoot.Identity,
            databasePath,
            Path.Combine(
                context.DataRoot.CanonicalPath,
                SpaceDescriptorContract.LibraryDirectory));

    private static async Task InsertStateAsync(
        string databasePath,
        string payload,
        long revision)
    {
        await ExecuteAsync(
            databasePath,
            """
            INSERT INTO audio_session_state
                (id, revision, payload_json, updated_at_utc)
            VALUES
                (1, $revision, $payload, $now)
            """,
            ("$revision", revision),
            ("$payload", payload),
            ("$now", DateTimeOffset.UtcNow));
    }

    private static async Task ExecuteAsync(
        string databasePath,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = OpenAsync(databasePath);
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

    private static async Task<string> ReadPayloadAsync(string databasePath)
    {
        await using var connection = OpenAsync(databasePath);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT payload_json FROM audio_session_state WHERE id = 1";
        return Convert.ToString(
            await command.ExecuteScalarAsync(
                TestContext.Current.CancellationToken),
            System.Globalization.CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException("Audio state is missing.");
    }

    private static async Task<long> ScalarInt64Async(
        string databasePath,
        string sql)
    {
        await using var connection = OpenAsync(databasePath);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(
                TestContext.Current.CancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static SqliteConnection OpenAsync(string databasePath) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());

    private sealed class FakeMaintenanceUse : IManagedSpaceMaintenanceUse
    {
        public Guid MigrationId => SqliteAudioRelocationTargetBinderTests.MigrationId;
        public int CheckCount { get; private set; }

        public void EnsureActive() => CheckCount++;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeTarget : IManagedSpaceRelocationTarget
    {
        public FakeTarget(
            string databasePath,
            SpaceContext source,
            SpaceContext target)
        {
            SourceContext = source
                ?? throw new ArgumentNullException(nameof(source));
            TargetContext = target
                ?? throw new ArgumentNullException(nameof(target));
            OwnedStagedDatabasePath = databasePath
                ?? throw new ArgumentNullException(nameof(databasePath));
        }

        public Guid MigrationId => SqliteAudioRelocationTargetBinderTests.MigrationId;
        public SpaceId SpaceId => SqliteAudioRelocationTargetBinderTests.SpaceId;
        public SpaceContext SourceContext { get; }
        public SpaceContext TargetContext { get; }
        public string SourceDatabasePath => Path.Combine(
            SourceContext.DataRoot.CanonicalPath,
            "database",
            "space.db");
        public string OwnedStagedDatabasePath { get; }

        public IManagedSpaceMaintenanceUse RetainUse() =>
            new FakeMaintenanceUse();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
