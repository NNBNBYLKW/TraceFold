using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class AlbumTrackOrderSQLiteTests
{
    [Fact]
    public async Task Album_track_order_is_numeric_grouped_and_paging_consistent()
    {
        await using var connection = new SqliteConnection(
            "Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        Fixture fixture = await SeedAsync(
            factory,
            TestContext.Current.CancellationToken);
        var store = new EfLibraryQueryStore(factory);
        LibraryQuery ascending = Query(
            LibrarySortDirection.Ascending);

        IReadOnlyList<LibraryAssetDto> full =
            await store.SearchAsync(
                ascending,
                TestContext.Current.CancellationToken);
        Guid[] expected =
        [
            fixture.AlbumATrack2,
            fixture.AlbumATrack10,
            fixture.AlbumAInvalidTrack,
            fixture.AlbumAInvalidTrackSuffix,
            fixture.AlbumAInvalidTrackSlash,
            fixture.AlbumAZeroTrack,
            fixture.AlbumAOverflowTrack,
            fixture.AlbumADisc2Track1,
            fixture.AlbumBTrack1,
            fixture.AlbumCNoDiscTrack2,
            fixture.AlbumCNoDiscTrack10,
            fixture.OtherAlbumArtistTrack1,
            fixture.UnknownAlbumTrack,
            fixture.UnknownOriginTrack
        ];
        Assert.Equal(expected, full.Select(item => item.Id));

        var paged = new List<Guid>();
        int offset = 0;
        while (true)
        {
            LibraryQueryBatch batch =
                await store.SearchBatchAsync(
                    ascending,
                    offset,
                    2,
                    TestContext.Current.CancellationToken);
            paged.AddRange(batch.Items.Select(item => item.Id));
            if (!batch.HasMore)
            {
                break;
            }

            offset = batch.NextOffset;
        }

        Assert.Equal(expected, paged);

        IReadOnlyList<LibraryAssetDto> exactAlbum =
            await store.GetAudioAlbumTracksAsync(
                new LibraryAudioAlbumQuery("Alpha", "AA"),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            [
                fixture.AlbumATrack2,
                fixture.AlbumATrack10,
                fixture.AlbumAInvalidTrack,
                fixture.AlbumAInvalidTrackSuffix,
                fixture.AlbumAInvalidTrackSlash,
                fixture.AlbumAZeroTrack,
                fixture.AlbumAOverflowTrack,
                fixture.AlbumADisc2Track1
            ],
            exactAlbum.Select(item => item.Id));
        Assert.All(exactAlbum, item =>
        {
            Assert.Equal("Alpha", item.AudioMetadata?.Album?.Value);
            Assert.Equal("AA", item.AudioMetadata?.AlbumArtist?.Value);
        });
        IReadOnlyList<LibraryAssetDto> asciiCaseInsensitive =
            await store.GetAudioAlbumTracksAsync(
                new LibraryAudioAlbumQuery("alpha", "aa"),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            exactAlbum.Select(item => item.Id),
            asciiCaseInsensitive.Select(item => item.Id));

        IReadOnlyList<LibraryAssetDto> descending =
            await store.SearchAsync(
                Query(LibrarySortDirection.Descending),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            [
                fixture.OtherAlbumArtistTrack1,
                fixture.AlbumCNoDiscTrack10,
                fixture.AlbumCNoDiscTrack2,
                fixture.AlbumBTrack1,
                fixture.AlbumADisc2Track1,
                fixture.AlbumATrack10,
                fixture.AlbumATrack2,
                fixture.AlbumAInvalidTrack,
                fixture.AlbumAInvalidTrackSuffix,
                fixture.AlbumAInvalidTrackSlash,
                fixture.AlbumAZeroTrack,
                fixture.AlbumAOverflowTrack,
                fixture.UnknownOriginTrack,
                fixture.UnknownAlbumTrack
            ],
            descending.Select(item => item.Id));
    }

    [Fact]
    public async Task Exact_album_query_keeps_non_ascii_case_distinct()
    {
        await using var connection = new SqliteConnection(
            "Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            DateTimeOffset created = DateTimeOffset.Parse(
                "2026-12-03T00:00:00Z");
            MediaAssetRow composed = Asset(
                Guid.Parse("00000000-0000-0000-0000-000000000101"),
                "composed.wav",
                MediaKind.Audio,
                created);
            MediaAssetRow decomposedUpper = Asset(
                Guid.Parse("00000000-0000-0000-0000-000000000102"),
                "upper.wav",
                MediaKind.Audio,
                created);
            context.MediaAssets.AddRange(composed, decomposedUpper);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            context.AudioMetadata.AddRange(
                Metadata(composed, "AA", "Été", "1", "1"),
                Metadata(decomposedUpper, "AA", "ÉTÉ", "1", "2"));
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);

            var store = new EfLibraryQueryStore(factory);
            IReadOnlyList<LibraryAssetDto> matches =
                await store.GetAudioAlbumTracksAsync(
                    new LibraryAudioAlbumQuery("Été", "AA"),
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                [composed.Id],
                matches.Select(item => item.Id));
        }
    }

    private static LibraryQuery Query(
        LibrarySortDirection direction) =>
        LibraryQuery.Create(
            null,
            LibraryMediaFilter.Audio,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.AlbumTrack,
            direction);

    private static async Task<Fixture> SeedAsync(
        IDbContextFactory<MediaDesktopDbContext> factory,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken);
        await context.Database.EnsureCreatedAsync(cancellationToken);
        DateTimeOffset created = DateTimeOffset.Parse(
            "2026-12-02T00:00:00Z");
        Fixture fixture = new(
            Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Guid.Parse("00000000-0000-0000-0000-000000000002"),
            Guid.Parse("00000000-0000-0000-0000-000000000003"),
            Guid.Parse("00000000-0000-0000-0000-000000000004"),
            Guid.Parse("00000000-0000-0000-0000-000000000005"),
            Guid.Parse("00000000-0000-0000-0000-000000000006"),
            Guid.Parse("00000000-0000-0000-0000-000000000007"),
            Guid.Parse("00000000-0000-0000-0000-000000000008"),
            Guid.Parse("00000000-0000-0000-0000-000000000009"),
            Guid.Parse("00000000-0000-0000-0000-00000000000a"),
            Guid.Parse("00000000-0000-0000-0000-00000000000b"),
            Guid.Parse("00000000-0000-0000-0000-00000000000c"),
            Guid.Parse("00000000-0000-0000-0000-00000000000d"),
            Guid.Parse("00000000-0000-0000-0000-00000000000e"));
        var albumATrack2 = Asset(
            fixture.AlbumATrack2,
            "zz-track-two.wav",
            MediaKind.Audio,
            created);
        var albumATrack10 = Asset(
            fixture.AlbumATrack10,
            "aa-track-ten.wav",
            MediaKind.Audio,
            created);
        var albumAInvalid = Asset(
            fixture.AlbumAInvalidTrack,
            "mm-invalid.wav",
            MediaKind.Audio,
            created);
        var albumAInvalidSuffix = Asset(
            fixture.AlbumAInvalidTrackSuffix,
            "n1-suffix.wav",
            MediaKind.Audio,
            created);
        var albumAInvalidSlash = Asset(
            fixture.AlbumAInvalidTrackSlash,
            "n2-slash.wav",
            MediaKind.Audio,
            created);
        var albumAZero = Asset(
            fixture.AlbumAZeroTrack,
            "n3-zero.wav",
            MediaKind.Audio,
            created);
        var albumAOverflow = Asset(
            fixture.AlbumAOverflowTrack,
            "n4-overflow.wav",
            MediaKind.Audio,
            created);
        var albumADisc2 = Asset(
            fixture.AlbumADisc2Track1,
            "disc-two.wav",
            MediaKind.Audio,
            created);
        var albumB = Asset(
            fixture.AlbumBTrack1,
            "album-b.wav",
            MediaKind.Audio,
            created);
        var albumCNoDiscTrack2 = Asset(
            fixture.AlbumCNoDiscTrack2,
            "single-disc-ten-source.wav",
            MediaKind.Audio,
            created);
        var albumCNoDiscTrack10 = Asset(
            fixture.AlbumCNoDiscTrack10,
            "single-disc-two-source.wav",
            MediaKind.Audio,
            created);
        var otherAlbumArtist = Asset(
            fixture.OtherAlbumArtistTrack1,
            "other-artist.wav",
            MediaKind.Audio,
            created);
        var unknownAlbum = Asset(
            fixture.UnknownAlbumTrack,
            "unknown-album.wav",
            MediaKind.Audio,
            created);
        var unknownOrigin = Asset(
            fixture.UnknownOriginTrack,
            "unknown-origin.wav",
            MediaKind.Audio,
            created);
        context.MediaAssets.AddRange(
            albumATrack2,
            albumATrack10,
            albumAInvalid,
            albumAInvalidSuffix,
            albumAInvalidSlash,
            albumAZero,
            albumAOverflow,
            albumADisc2,
            albumB,
            albumCNoDiscTrack2,
            albumCNoDiscTrack10,
            otherAlbumArtist,
            unknownAlbum,
            unknownOrigin);
        await context.SaveChangesAsync(cancellationToken);
        context.AudioMetadata.AddRange(
            Metadata(albumATrack2, "AA", "Alpha", "1/2", "2/12"),
            Metadata(albumATrack10, "AA", "Alpha", "1/2", "10/12"),
            Metadata(albumAInvalid, "AA", "Alpha", "1/2", "A"),
            Metadata(
                albumAInvalidSuffix,
                "AA",
                "Alpha",
                "1/2",
                "2oops"),
            Metadata(
                albumAInvalidSlash,
                "AA",
                "Alpha",
                "1/2",
                "2/garbage"),
            Metadata(
                albumAZero,
                "AA",
                "Alpha",
                "1/2",
                "0"),
            Metadata(
                albumAOverflow,
                "AA",
                "Alpha",
                "1/2",
                "9223372036854775808"),
            Metadata(albumADisc2, "AA", "Alpha", "2/2", "1/2"),
            Metadata(albumB, "AA", "Beta", "1/2", "1/12"),
            Metadata(
                albumCNoDiscTrack2,
                "AA",
                "Gamma",
                null,
                "2/12"),
            Metadata(
                albumCNoDiscTrack10,
                "AA",
                "Gamma",
                null,
                "10/12"),
            Metadata(otherAlbumArtist, "AB", "Alpha", "1/2", "1/12"),
            Metadata(
                unknownAlbum,
                album: null,
                albumArtist: null,
                disc: "1/2",
                track: "2/12"),
            Metadata(
                unknownOrigin,
                album: "Alpha",
                albumArtist: "AA",
                disc: "1/2",
                track: "1/12",
                albumOrigin: AudioMetadataOrigin.Unknown,
                albumArtistOrigin: AudioMetadataOrigin.Unknown));
        await context.SaveChangesAsync(cancellationToken);
        return fixture;
    }

    private static MediaAssetRow Asset(
        Guid id,
        string filename,
        MediaKind kind,
        DateTimeOffset created) =>
        new()
        {
            Id = id,
            MediaKind = kind,
            ActualFilename = filename,
            RelativePath = filename,
            NormalizedRelativePath = filename.ToUpperInvariant(),
            DisplayName = filename,
            Size = 128,
            Sha256 = new string('A', 64),
            MetadataVersion = 1,
            LifecycleState = LibraryLifecycleState.Active,
            LifecycleVersion = 1,
            CreatedAtUtc = created,
            UpdatedAtUtc = created
        };

    private static AudioMetadataRow Metadata(
        MediaAssetRow asset,
        string? albumArtist,
        string? album,
        string? disc,
        string? track,
        AudioMetadataOrigin albumArtistOrigin =
            AudioMetadataOrigin.FfprobeStreamTags,
        AudioMetadataOrigin albumOrigin =
            AudioMetadataOrigin.FfprobeFormatTags) =>
        new()
        {
            MediaAssetId = asset.Id,
            MediaAsset = asset,
            Album = album,
            AlbumOrigin = albumOrigin,
            AlbumArtist = albumArtist,
            AlbumArtistOrigin = albumArtistOrigin,
            Artist = albumArtist,
            ArtistOrigin = AudioMetadataOrigin.FfprobeStreamTags,
            Disc = disc,
            DiscOrigin = AudioMetadataOrigin.FfprobeStreamTags,
            Track = track,
            TrackOrigin = AudioMetadataOrigin.FfprobeStreamTags
        };

    private sealed record Fixture(
        Guid AlbumATrack2,
        Guid AlbumATrack10,
        Guid AlbumAInvalidTrack,
        Guid AlbumAInvalidTrackSuffix,
        Guid AlbumAInvalidTrackSlash,
        Guid AlbumAZeroTrack,
        Guid AlbumAOverflowTrack,
        Guid AlbumADisc2Track1,
        Guid AlbumBTrack1,
        Guid AlbumCNoDiscTrack2,
        Guid AlbumCNoDiscTrack10,
        Guid OtherAlbumArtistTrack1,
        Guid UnknownAlbumTrack,
        Guid UnknownOriginTrack);

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new MediaDesktopDbContext(options));
        }
    }
}
