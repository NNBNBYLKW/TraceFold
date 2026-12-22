using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class AudioTitlePersistenceSQLiteTests
{
    private const string PreviousMigration =
        "20261202164201_P3CEBookSelectionBookmarks";

    [Fact]
    public async Task Fresh_migrated_and_ensure_created_databases_default_old_inserts_to_unknown()
    {
        foreach (bool useMigrations in new[] { true, false })
        {
            await using SqliteConnection connection =
                new("Data Source=:memory:");
            await connection.OpenAsync(
                TestContext.Current.CancellationToken);
            DbContextOptions<MediaDesktopDbContext> options =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(connection)
                    .Options;
            var factory = new Factory(options);
            await using MediaDesktopDbContext context =
                await factory.CreateDbContextAsync(
                    TestContext.Current.CancellationToken);
            if (useMigrations)
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }
            else
            {
                await context.Database.EnsureCreatedAsync(
                    TestContext.Current.CancellationToken);
            }

            MediaAssetRow asset = Asset(Guid.NewGuid());
            context.MediaAssets.Add(asset);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            await InsertOldColumnMetadataAsync(
                context,
                asset.Id,
                "Legacy Artist",
                "Legacy Album");

            Assert.Equal(
                "unknown",
                await ScalarAsync(
                    context,
                    "SELECT title_origin FROM audio_metadata"));
            Assert.Null(
                await ScalarAsync(
                    context,
                    "SELECT title FROM audio_metadata"));

            AudioTechnicalMetadata? loaded =
                await new EfAudioMetadataStore(factory).LoadAsync(
                    asset.Id,
                    TestContext.Current.CancellationToken);
            Assert.NotNull(loaded);
            Assert.Null(loaded.Title);
            Assert.Equal("Legacy Artist", loaded.Artist?.Value);
            Assert.Equal("Legacy Album", loaded.Album?.Value);
        }
    }

    [Fact]
    public async Task Previous_migration_adds_unknown_title_without_changing_existing_tags()
    {
        string fixtureRoot = Directory
            .CreateTempSubdirectory("tracefold-n18-title-migration-")
            .FullName;
        string databasePath = Path.Combine(fixtureRoot, "media.db");
        try
        {
            var factory = new Factory(
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        new SqliteConnectionStringBuilder
                        {
                            DataSource = databasePath,
                            Pooling = false
                        }.ToString())
                    .Options);
            Guid assetId = Guid.NewGuid();
            await using (MediaDesktopDbContext before =
                await factory.CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
            {
                await before.Database.MigrateAsync(
                    PreviousMigration,
                    TestContext.Current.CancellationToken);
                MediaAssetRow asset = Asset(assetId);
                before.MediaAssets.Add(asset);
                await before.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
                await InsertOldColumnMetadataAsync(
                    before,
                    assetId,
                    "Persisted Artist",
                    "Persisted Album");
            }

            await using (MediaDesktopDbContext after =
                await factory.CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
            {
                await after.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
                Assert.Equal(
                    "unknown",
                    await ScalarAsync(
                        after,
                        "SELECT title_origin FROM audio_metadata"));
                Assert.Null(
                    await ScalarAsync(
                        after,
                        "SELECT title FROM audio_metadata"));
                IReadOnlyList<string> applied =
                    (await after.Database.GetAppliedMigrationsAsync(
                        TestContext.Current.CancellationToken))
                    .ToArray();
                Assert.Contains(
                    applied,
                    migration => migration.EndsWith(
                        "_P3BAudioTitleMetadata",
                        StringComparison.Ordinal));
            }

            AudioTechnicalMetadata? loaded =
                await new EfAudioMetadataStore(factory).LoadAsync(
                    assetId,
                    TestContext.Current.CancellationToken);
            Assert.NotNull(loaded);
            Assert.Null(loaded.Title);
            Assert.Equal("Persisted Artist", loaded.Artist?.Value);
            Assert.Equal("Persisted Album", loaded.Album?.Value);
        }
        finally
        {
            Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(AudioMetadataOrigin.FfprobeStreamTags, "stream-title")]
    [InlineData(AudioMetadataOrigin.FfprobeFormatTags, "format-title")]
    [InlineData(AudioMetadataOrigin.Unknown, null)]
    public async Task Production_metadata_store_round_trips_only_known_nonempty_titles(
        AudioMetadataOrigin origin,
        string? expectedTitle)
    {
        await using SqliteConnection connection =
            new("Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        Guid assetId = Guid.NewGuid();
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
            context.MediaAssets.Add(Asset(assetId));
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        AudioTagMetadata? tag = expectedTitle is null
            ? null
            : new AudioTagMetadata(expectedTitle, origin);
        AudioMetadataSaveStatus status =
            await new EfAudioMetadataStore(factory).SaveAsync(
                assetId,
                1,
                new AudioTechnicalMetadata(
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    tag),
                TestContext.Current.CancellationToken);
        Assert.Equal(AudioMetadataSaveStatus.Saved, status);

        AudioTechnicalMetadata? loaded =
            await new EfAudioMetadataStore(factory).LoadAsync(
                assetId,
                TestContext.Current.CancellationToken);
        Assert.Equal(expectedTitle, loaded?.Title?.Value);
        Assert.Equal(
            tag?.Origin,
            loaded?.Title?.Origin);
    }

    [Fact]
    public async Task Unsupported_raw_title_origin_loads_and_searches_as_unknown_without_hiding_tags()
    {
        await using SqliteConnection connection =
            new("Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        (MediaAssetRow Asset, string Origin)[] rows =
        [
            (Asset(Guid.NewGuid()), "futureknown"),
            (Asset(Guid.NewGuid()), "1"),
            (Asset(Guid.NewGuid()), "FFPROBEFORMATTAGS")
        ];
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
            context.MediaAssets.AddRange(rows.Select(row => row.Asset));
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            foreach ((MediaAssetRow asset, string origin) in rows)
            {
                await InsertMetadataWithRawTitleOriginAsync(
                    context,
                    asset.Id,
                    "Raw unsupported title",
                    origin);
            }
        }

        var metadataStore = new EfAudioMetadataStore(factory);
        var libraryStore = new EfLibraryQueryStore(factory);
        foreach ((MediaAssetRow asset, _) in rows)
        {
            AudioTechnicalMetadata? loaded =
                await metadataStore.LoadAsync(
                    asset.Id,
                    TestContext.Current.CancellationToken);
            Assert.NotNull(loaded);
            Assert.Null(loaded.Title);
            Assert.Equal("Stable Artist", loaded.Artist?.Value);
            Assert.Equal("Stable Album", loaded.Album?.Value);
            Assert.Equal("Stable Band", loaded.AlbumArtist?.Value);

            LibraryAssetDto card = Assert.Single(
                await libraryStore.SearchAsync(
                    LibraryQuery.Create(
                        asset.ActualFilename,
                        LibraryMediaFilter.Audio,
                        [],
                        null,
                        [],
                        false,
                        false,
                        false,
                        LibraryDisplayNameFilter.All,
                        LibrarySortField.ActualFilename,
                        LibrarySortDirection.Ascending),
                    TestContext.Current.CancellationToken));
            Assert.Equal(asset.Id, card.Id);
            Assert.Null(card.AudioMetadata?.Title);
            Assert.Equal(
                "Stable Artist",
                card.AudioMetadata?.Artist?.Value);
            Assert.Equal(
                "Stable Album",
                card.AudioMetadata?.Album?.Value);
            Assert.Equal(
                "Stable Band",
                card.AudioMetadata?.AlbumArtist?.Value);
        }
    }

    private static MediaAssetRow Asset(Guid id)
    {
        DateTimeOffset now = DateTimeOffset.Parse(
            "2026-12-12T00:00:00Z");
        string filename = id.ToString("N") + ".wav";
        return new()
        {
            Id = id,
            MediaKind = MediaKind.Audio,
            ActualFilename = filename,
            RelativePath = filename,
            NormalizedRelativePath = filename.ToUpperInvariant(),
            DisplayName = "Preserved display name",
            Size = 64,
            Sha256 = new string('A', 64),
            MetadataVersion = 1,
            LifecycleState = LibraryLifecycleState.Active,
            LifecycleVersion = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static async Task InsertOldColumnMetadataAsync(
        MediaDesktopDbContext context,
        Guid assetId,
        string artist,
        string album)
    {
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audio_metadata
                (media_asset_id, album, album_origin,
                 album_artist, album_artist_origin,
                 artist, artist_origin, track_origin,
                 disc_origin, year_origin, updated_at_utc)
            VALUES
                ({assetId.ToString("D").ToUpperInvariant()}, {album}, 'ffprobeformattags',
                 'Album Artist', 'ffprobestreamtags',
                 {artist}, 'ffprobestreamtags', 'unknown',
                 'unknown', 'unknown', '2026-12-12T00:00:00+00:00')
            """,
            TestContext.Current.CancellationToken);
    }

    private static async Task InsertMetadataWithRawTitleOriginAsync(
        MediaDesktopDbContext context,
        Guid assetId,
        string title,
        string titleOrigin)
    {
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audio_metadata
                (media_asset_id, album, album_origin,
                 album_artist, album_artist_origin,
                 artist, artist_origin, track_origin,
                 disc_origin, year_origin, title, title_origin,
                 updated_at_utc)
            VALUES
                ({assetId.ToString("D").ToUpperInvariant()},
                 'Stable Album', 'ffprobeformattags',
                 'Stable Band', 'ffprobestreamtags',
                 'Stable Artist', 'ffprobestreamtags',
                 'unknown', 'unknown', 'unknown',
                 {title}, {titleOrigin},
                 '2026-12-12T00:00:00+00:00')
            """,
            TestContext.Current.CancellationToken);
    }

    private static async Task<string?> ScalarAsync(
        MediaDesktopDbContext context,
        string commandText)
    {
        await context.Database.OpenConnectionAsync(
            TestContext.Current.CancellationToken);
        await using System.Data.Common.DbCommand command =
            context.Database.GetDbConnection().CreateCommand();
        command.CommandText = commandText;
        object? value = await command.ExecuteScalarAsync(
            TestContext.Current.CancellationToken);
        return value is null or DBNull
            ? null
            : Convert.ToString(
                value,
                System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
