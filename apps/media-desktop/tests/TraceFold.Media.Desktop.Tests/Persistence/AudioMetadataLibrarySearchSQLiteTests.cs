using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class AudioMetadataLibrarySearchSQLiteTests
{
    [Fact]
    public async Task Music_tag_scope_matches_only_known_audio_tags_and_keeps_paging_consistent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        SearchFixture fixture = await SeedAsync(
            factory,
            TestContext.Current.CancellationToken);
        var store = new EfLibraryQueryStore(factory);

        IReadOnlyList<LibraryAssetDto> names = await store.SearchAsync(
            LibraryQuery.Create(
                "Lantern",
                LibraryMediaFilter.All,
                [],
                null,
                [],
                false,
                false,
                false,
                LibraryDisplayNameFilter.All,
                LibrarySortField.ActualFilename,
                LibrarySortDirection.Ascending),
            TestContext.Current.CancellationToken);
        IReadOnlyList<LibraryAssetDto> music = await store.SearchAsync(
            LibraryQuery.Create(
                "Lantern",
                LibraryMediaFilter.All,
                [],
                null,
                [],
                false,
                false,
                false,
                LibraryDisplayNameFilter.All,
                LibrarySortField.ActualFilename,
                LibrarySortDirection.Ascending,
                searchScope: LibrarySearchScope.NamesAndMusicTags),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { fixture.AudioName, fixture.ImageName }.Order(),
            names.Select(item => item.Id).Order());
        Assert.Equal(
            new[]
            {
                fixture.AudioName,
                fixture.AudioTag,
                fixture.TitleOnly,
                fixture.ImageName
            }.Order(),
            music.Select(item => item.Id).Order());
        Assert.DoesNotContain(
            music,
            item => item.Id == fixture.UnknownOrigin);
        Assert.DoesNotContain(
            music,
            item => item.Id == fixture.UnknownTitleOrigin);

        IReadOnlyList<LibraryAssetDto> audioOnly = await store.SearchAsync(
            LibraryQuery.Create(
                "Lantern",
                LibraryMediaFilter.Audio,
                [],
                null,
                [],
                false,
                false,
                false,
                LibraryDisplayNameFilter.All,
                LibrarySortField.ActualFilename,
                LibrarySortDirection.Ascending,
                searchScope: LibrarySearchScope.NamesAndMusicTags),
            TestContext.Current.CancellationToken);
        Assert.Equal(
            new[]
            {
                fixture.AudioName,
                fixture.AudioTag,
                fixture.TitleOnly
            }.Order(),
            audioOnly.Select(item => item.Id).Order());

        var paged = new List<Guid>();
        int offset = 0;
        while (true)
        {
            LibraryQueryBatch batch = await store.SearchBatchAsync(
                LibraryQuery.Create(
                    "Lantern",
                    LibraryMediaFilter.All,
                    [],
                    null,
                    [],
                    false,
                    false,
                    false,
                    LibraryDisplayNameFilter.All,
                    LibrarySortField.ActualFilename,
                    LibrarySortDirection.Ascending,
                    searchScope: LibrarySearchScope.NamesAndMusicTags),
                offset,
                1,
                TestContext.Current.CancellationToken);
            paged.AddRange(batch.Items.Select(item => item.Id));
            if (!batch.HasMore)
            {
                break;
            }

            offset = batch.NextOffset;
        }

        Assert.Equal(music.Select(item => item.Id), paged);
    }

    [Fact]
    public async Task Music_tag_scope_uses_literal_like_matching_and_current_sqlite_space()
    {
        await using var firstConnection =
            new SqliteConnection("Data Source=:memory:");
        await using var secondConnection =
            new SqliteConnection("Data Source=:memory:");
        await firstConnection.OpenAsync(TestContext.Current.CancellationToken);
        await secondConnection.OpenAsync(TestContext.Current.CancellationToken);
        var firstFactory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(firstConnection)
                .Options);
        var secondFactory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(secondConnection)
                .Options);
        SearchFixture first = await SeedAsync(
            firstFactory,
            TestContext.Current.CancellationToken);
        _ = await SeedAsync(
            secondFactory,
            TestContext.Current.CancellationToken,
            includeExtraSpaceOnlyMatch: true);
        var store = new EfLibraryQueryStore(firstFactory);

        IReadOnlyList<LibraryAssetDto> percent = await store.SearchAsync(
            LibraryQuery.Create(
                "%",
                LibraryMediaFilter.Audio,
                [],
                null,
                [],
                false,
                false,
                false,
                LibraryDisplayNameFilter.All,
                LibrarySortField.ActualFilename,
                LibrarySortDirection.Ascending,
                searchScope: LibrarySearchScope.NamesAndMusicTags),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [first.PercentLiteral],
            percent.Select(item => item.Id));
        Assert.Empty(
            await SearchTitleAsync(
                store,
                "Lantern Space Title"));
    }

    [Fact]
    public async Task Title_scope_rejects_dirty_sources_and_uses_literal_like_matching()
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
            factory.CreateDbContext())
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
            Guid cleanOne = Guid.NewGuid();
            Guid cleanTwo = Guid.NewGuid();
            Guid cleanThree = Guid.NewGuid();
            Guid nul = Guid.NewGuid();
            Guid tooLong = Guid.NewGuid();
            Guid futureOrigin = Guid.NewGuid();
            Guid percent = Guid.NewGuid();
            Guid percentControl = Guid.NewGuid();
            Guid underscore = Guid.NewGuid();
            Guid underscoreControl = Guid.NewGuid();
            Guid backslash = Guid.NewGuid();
            Guid backslashControl = Guid.NewGuid();
            Guid ordinary = Guid.NewGuid();
            MediaAssetRow[] assets =
            [
                Asset(cleanOne, "clean-one.wav", "One", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(cleanTwo, "clean-two.wav", "Two", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(cleanThree, "clean-three.wav", "Three", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(nul, "nul-title.wav", "Four", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(tooLong, "long-title.wav", "Five", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(futureOrigin, "future-title.wav", "Six", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(percent, "percent-title.wav", "Seven", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(percentControl, "percent-control.wav", "Eight", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(underscore, "underscore-title.wav", "Nine", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(underscoreControl, "underscore-control.wav", "Ten", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(backslash, "backslash-title.wav", "Eleven", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(backslashControl, "backslash-control.wav", "Twelve", MediaKind.Audio, DateTimeOffset.UtcNow),
                Asset(ordinary, "ordinary.wav", "Thirteen", MediaKind.Audio, DateTimeOffset.UtcNow)
            ];
            context.MediaAssets.AddRange(assets);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            await InsertTitleAsync(
                context,
                cleanOne,
                "Needle clean one",
                "ffprobeformattags");
            await InsertTitleAsync(
                context,
                cleanTwo,
                "Needle clean two",
                "ffprobestreamtags");
            await InsertTitleAsync(
                context,
                cleanThree,
                "Needle clean three",
                "ffprobeformattags");
            await InsertTitleAsync(
                context,
                nul,
                "Needle\0hidden",
                "ffprobeformattags");
            await InsertTitleAsync(
                context,
                tooLong,
                "Needle" + string.Concat(
                    Enumerable.Repeat("\U0001D11E", 1022)),
                "ffprobeformattags");
            await InsertTitleAsync(
                context,
                futureOrigin,
                "Needle future",
                "futureknown");
            await InsertTitleAsync(
                context,
                percent,
                "Marker 100%",
                "ffprobeformattags");
            await InsertTitleAsync(
                context,
                percentControl,
                "Marker 100X",
                "ffprobeformattags");
            await InsertTitleAsync(
                context,
                underscore,
                "Marker under_score",
                "ffprobestreamtags");
            await InsertTitleAsync(
                context,
                underscoreControl,
                "Marker underXscore",
                "ffprobestreamtags");
            await InsertTitleAsync(
                context,
                backslash,
                "Marker back\\slash",
                "ffprobeformattags");
            await InsertTitleAsync(
                context,
                backslashControl,
                "Marker backXslash",
                "ffprobeformattags");
            await InsertTitleAsync(
                context,
                ordinary,
                null,
                "unknown");
        }

        var store = new EfLibraryQueryStore(factory);
        IReadOnlyList<LibraryAssetDto> needleRows =
            await SearchTitleAsync(store, "Needle");
        Assert.Equal(
            new[]
            {
                "clean-one.wav:Needle clean one",
                "clean-three.wav:Needle clean three",
                "clean-two.wav:Needle clean two"
            },
            needleRows
                .Select(item =>
                    item.ActualFilename
                    + ":"
                    + (item.AudioMetadata?.Title?.Value ?? "<null>"))
                .Order());
        Assert.Equal(
            new[]
            {
                await IdByFilenameAsync(factory, "clean-one.wav"),
                await IdByFilenameAsync(factory, "clean-two.wav"),
                await IdByFilenameAsync(factory, "clean-three.wav")
            }.Order(),
            needleRows
                .Select(item => item.Id)
                .Order());
        Assert.Equal(
            [await IdByFilenameAsync(factory, "percent-title.wav")],
            (await SearchTitleAsync(store, "Marker 100%"))
                .Select(item => item.Id));
        Assert.Equal(
            [await IdByFilenameAsync(factory, "underscore-title.wav")],
            (await SearchTitleAsync(store, "Marker under_score"))
                .Select(item => item.Id));
        Assert.Equal(
            [await IdByFilenameAsync(factory, "backslash-title.wav")],
            (await SearchTitleAsync(store, "Marker back\\slash"))
                .Select(item => item.Id));
    }

    [Fact]
    public async Task First_paged_title_query_registers_function_and_names_needs_none()
    {
        await using var titleConnection = new SqliteConnection(
            "Data Source=:memory:");
        await titleConnection.OpenAsync(
            TestContext.Current.CancellationToken);
        var titleFactory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(titleConnection)
                .Options);
        SearchFixture titleFixture = await SeedAsync(
            titleFactory,
            TestContext.Current.CancellationToken);
        LibraryQueryBatch firstPage =
            await new EfLibraryQueryStore(titleFactory)
                .SearchBatchAsync(
                    LibraryQuery.Create(
                        "Lantern Song",
                        LibraryMediaFilter.Audio,
                        [],
                        null,
                        [],
                        false,
                        false,
                        false,
                        LibraryDisplayNameFilter.All,
                        LibrarySortField.ActualFilename,
                        LibrarySortDirection.Ascending,
                        searchScope:
                            LibrarySearchScope.NamesAndMusicTags),
                    0,
                    20,
                    TestContext.Current.CancellationToken);
        Assert.Equal(
            [titleFixture.TitleOnly],
            firstPage.Items.Select(item => item.Id));

        await using var namesConnection = new SqliteConnection(
            "Data Source=:memory:");
        await namesConnection.OpenAsync(
            TestContext.Current.CancellationToken);
        var namesFactory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(namesConnection)
                .Options);
        _ = await SeedAsync(
            namesFactory,
            TestContext.Current.CancellationToken);
        LibraryQueryBatch namesFirst =
            await new EfLibraryQueryStore(namesFactory)
                .SearchBatchAsync(
                    LibraryQuery.Create(
                        "Lantern Song",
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
                    0,
                    20,
                    TestContext.Current.CancellationToken);
        Assert.Empty(namesFirst.Items);
    }

    [Fact]
    public async Task Music_tag_scope_follows_the_selected_lifecycle()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        SearchFixture fixture = await SeedAsync(
            factory,
            TestContext.Current.CancellationToken);
        var store = new EfLibraryQueryStore(factory);

        IReadOnlyList<LibraryAssetDto> active = await store.SearchAsync(
            LibraryQuery.Create(
                "Lantern",
                LibraryMediaFilter.Audio,
                [],
                null,
                [],
                false,
                false,
                false,
                LibraryDisplayNameFilter.All,
                LibrarySortField.ActualFilename,
                LibrarySortDirection.Ascending,
                searchScope: LibrarySearchScope.NamesAndMusicTags),
            TestContext.Current.CancellationToken);
        IReadOnlyList<LibraryAssetDto> archived = await store.SearchAsync(
            LibraryQuery.Create(
                "Lantern",
                LibraryMediaFilter.Audio,
                [],
                null,
                [],
                false,
                false,
                false,
                LibraryDisplayNameFilter.All,
                LibrarySortField.ActualFilename,
                LibrarySortDirection.Ascending,
                lifecycleState:
                    TraceFold.Media.Application.LibraryLifecycle.LibraryLifecycleState.Archived,
                searchScope: LibrarySearchScope.NamesAndMusicTags),
            TestContext.Current.CancellationToken);

        Assert.DoesNotContain(
            active,
            item => item.Id == fixture.ArchivedAudioTag);
        Assert.Equal(
            [fixture.ArchivedAudioTag],
            archived.Select(item => item.Id));
        Assert.Empty(
            await SearchTitleAsync(
                store,
                "Lantern Archived Title"));
        Assert.Equal(
            [fixture.ArchivedAudioTag],
            (await SearchTitleAsync(
                store,
                "Lantern Archived Title",
                TraceFold.Media.Application.LibraryLifecycle
                    .LibraryLifecycleState.Archived))
            .Select(item => item.Id));
    }

    [Fact]
    public async Task Unified_search_defaults_to_names_and_explicit_scope_returns_a_tag_only_audio_hit()
    {
        await using var connection = new SqliteConnection(
            "Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        SearchFixture fixture = await SeedAsync(
            factory,
            TestContext.Current.CancellationToken);
        var library = new LibraryQueryService(
            new EfLibraryQueryStore(factory),
            new SearchSettings(),
            new AvailableProbe());
        var dependencies = new EmptyUnifiedSearchDependencies();
        var search = new UnifiedSearchService(
            library,
            dependencies,
            dependencies);

        UnifiedSearchResult names = await search.SubmitAsync(
            "Lantern Song",
            TestContext.Current.CancellationToken);
        UnifiedSearchResult tags = await search.SubmitScopedAsync(
            new UnifiedSearchRequest(
                "Lantern Song",
                LibrarySearchScope.NamesAndMusicTags),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibrarySearchScope.Names,
            names.LibrarySearchScope);
        Assert.Empty(
            names.Group(UnifiedSearchGroupKind.Library).Items);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            tags.LibrarySearchScope);
        Assert.Contains(
            tags.Group(UnifiedSearchGroupKind.Library).Items,
            item => item.Id == fixture.TitleOnly
                && item.MusicTitle == "Lantern Song");
        Assert.Single(
            tags.Group(UnifiedSearchGroupKind.Library).Items);
        Assert.DoesNotContain(
            tags.Group(UnifiedSearchGroupKind.Library).Items,
            item => item.Id == fixture.UnknownOrigin);
        Assert.DoesNotContain(
            tags.Group(UnifiedSearchGroupKind.Library).Items,
            item => item.Id == fixture.UnknownTitleOrigin);
    }

    [Fact]
    public async Task Queue_metadata_projection_uses_current_audio_rows_without_paths_or_availability_probe()
    {
        await using var connection = new SqliteConnection(
            "Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        DateTimeOffset created = DateTimeOffset.Parse(
            "2026-12-04T12:00:00Z");
        Guid activeId = Guid.NewGuid();
        Guid archivedId = Guid.NewGuid();
        Guid unknownId = Guid.NewGuid();
        Guid nulId = Guid.NewGuid();
        Guid titleOnlyId = Guid.NewGuid();
        Guid imageId = Guid.NewGuid();
        Guid missingId = Guid.NewGuid();
        MediaAssetRow active = Asset(
            activeId,
            "alpha.m4a",
            "Alpha 2",
            MediaKind.Audio,
            created);
        active.MetadataVersion = 7;
        MediaAssetRow archived = Asset(
            archivedId,
            "alpha-ten.m4a",
            "Alpha 10",
            MediaKind.Audio,
            created,
            TraceFold.Media.Application.LibraryLifecycle.LibraryLifecycleState.Archived);
        MediaAssetRow image = Asset(
            imageId,
            "cover.jpg",
            "Cover",
            MediaKind.Image,
            created);
        MediaAssetRow unknown = Asset(
            unknownId,
            "stale-tags.wav",
            "Stale tags",
            MediaKind.Audio,
            created);
        MediaAssetRow nul = Asset(
            nulId,
            "nul-title.wav",
            "NUL title",
            MediaKind.Audio,
            created);
        MediaAssetRow titleOnly = Asset(
            titleOnlyId,
            "title-only.wav",
            "Title only",
            MediaKind.Audio,
            created);
        await using (MediaDesktopDbContext context =
            factory.CreateDbContext())
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            context.MediaAssets.AddRange(
                active,
                archived,
                image,
                unknown,
                nul,
                titleOnly);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            context.AudioMetadata.AddRange(
                Metadata(
                    active,
                    artist: "Alpha Artist",
                    album: "Rename Album",
                    albumArtist: "Alpha Band",
                    title: "Lantern Song",
                    titleOrigin: AudioMetadataOrigin.FfprobeFormatTags),
                Metadata(
                    archived,
                    artist: "Archived Artist",
                    album: "Archive Album",
                    albumArtist: "Archived Band"),
                Metadata(
                    nul,
                    artist: "NUL Artist",
                    album: "NUL Album",
                    albumArtist: "NUL Band",
                    title: "Lantern\0hidden",
                    titleOrigin: AudioMetadataOrigin.FfprobeFormatTags),
                Metadata(
                    titleOnly,
                    artist: null,
                    album: null,
                    albumArtist: null,
                    title: "Lantern Song",
                    titleOrigin: AudioMetadataOrigin.FfprobeFormatTags),
                new AudioMetadataRow
                {
                    MediaAssetId = unknownId,
                    MediaAsset = unknown,
                    Artist = "Stale Artist",
                    ArtistOrigin = AudioMetadataOrigin.Unknown,
                    Album = "Stale Album",
                    AlbumOrigin = AudioMetadataOrigin.Unknown,
                    AlbumArtist = "Stale Band",
                    AlbumArtistOrigin = AudioMetadataOrigin.Unknown,
                    Title = "Future Title",
                    TitleOrigin = AudioMetadataOrigin.Unknown
                });
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var service = new LibraryQueryService(
            new EfLibraryQueryStore(factory),
            new SearchSettings(),
            new ForbiddenAvailabilityProbe());
        IReadOnlyList<LibraryAudioQueueMetadataDto> rows =
            await service.GetAudioQueueMetadataAsync(
                [activeId, archivedId, unknownId, nulId, titleOnlyId, imageId, missingId, activeId],
                TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { activeId, archivedId, unknownId, nulId, titleOnlyId }.Order(),
            rows.Select(row => row.AssetId).Order());
        LibraryAudioQueueMetadataDto activeRow = rows.Single(
            row => row.AssetId == activeId);
        Assert.Equal(7, activeRow.MetadataVersion);
        Assert.Equal("Alpha 2", activeRow.DisplayName);
        Assert.Equal("Alpha Artist", activeRow.Artist);
        Assert.Equal("Rename Album", activeRow.Album);
        Assert.Equal("Lantern Song", activeRow.SongTitle);
        Assert.True(activeRow.IsAvailable);
        LibraryAudioQueueMetadataDto unknownRow = rows.Single(
            row => row.AssetId == unknownId);
        Assert.Null(unknownRow.Artist);
        Assert.Null(unknownRow.Album);
        Assert.Null(unknownRow.SongTitle);
        Assert.Null(rows.Single(row => row.AssetId == nulId).SongTitle);
        LibraryAudioQueueMetadataDto titleOnlyRow = rows.Single(
            row => row.AssetId == titleOnlyId);
        Assert.Null(titleOnlyRow.Artist);
        Assert.Null(titleOnlyRow.Album);
        Assert.Equal("Lantern Song", titleOnlyRow.SongTitle);
        Assert.False(rows.Single(
            row => row.AssetId == archivedId).IsAvailable);
        Assert.DoesNotContain(rows, row => row.AssetId == imageId);
        Assert.DoesNotContain(rows, row => row.AssetId == missingId);
    }

    private static async Task<SearchFixture> SeedAsync(
        IDbContextFactory<MediaDesktopDbContext> factory,
        CancellationToken cancellationToken,
        bool includeExtraSpaceOnlyMatch = false)
    {
        await using MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken);
        await context.Database.EnsureCreatedAsync(cancellationToken);
        DateTimeOffset created = DateTimeOffset.Parse(
            "2026-12-02T00:00:00Z");
        Guid audioName = Guid.NewGuid();
        Guid audioTag = Guid.NewGuid();
        Guid titleOnly = Guid.NewGuid();
        Guid unknownOrigin = Guid.NewGuid();
        Guid unknownTitleOrigin = Guid.NewGuid();
        Guid imageName = Guid.NewGuid();
        Guid percentLiteral = Guid.NewGuid();
        Guid otherAudio = Guid.NewGuid();
        Guid archivedAudioTag = Guid.NewGuid();

        MediaAssetRow[] assets =
        [
            Asset(audioName, "lantern-track.m4a", "Audio file", MediaKind.Audio, created),
            Asset(audioTag, "tag-only.m4a", "Track two", MediaKind.Audio, created),
            Asset(titleOnly, "mystery.m4a", "Night drive", MediaKind.Audio, created),
            Asset(unknownOrigin, "hidden-source.m4a", "Hidden source", MediaKind.Audio, created),
            Asset(unknownTitleOrigin, "future-source.m4a", "Future source", MediaKind.Audio, created),
            Asset(imageName, "lantern.jpg", "Lantern image", MediaKind.Image, created),
            Asset(percentLiteral, "percent.m4a", "Percent", MediaKind.Audio, created),
            Asset(otherAudio, "other.m4a", "Other audio", MediaKind.Audio, created),
            Asset(
                archivedAudioTag,
                "archived-tag.m4a",
                "Archived tag",
                MediaKind.Audio,
                created,
                TraceFold.Media.Application.LibraryLifecycle.LibraryLifecycleState.Archived)
        ];
        context.MediaAssets.AddRange(assets);
        await context.SaveChangesAsync(cancellationToken);

        context.AudioMetadata.AddRange(
            Metadata(
                assets[0],
                artist: "Lantern Artist",
                album: "Harbor",
                albumArtist: "Lantern Band"),
            Metadata(
                assets[1],
                artist: "Different Artist",
                album: "Lantern Room",
                albumArtist: "Lantern Collective"),
            Metadata(
                assets[2],
                artist: "Quiet Artist",
                album: "City",
                albumArtist: "Quiet Band",
                title: "Lantern Song"),
            Metadata(
                assets[3],
                artist: "Hidden Lantern",
                artistOrigin: AudioMetadataOrigin.Unknown,
                album: null,
                albumArtist: null),
            Metadata(
                assets[4],
                artist: "Future Artist",
                album: "Future",
                albumArtist: "Future Band",
                title: "Lantern Song",
                titleOrigin: AudioMetadataOrigin.Unknown),
            Metadata(
                assets[6],
                artist: "Percent Artist",
                album: "100% Pure",
                albumArtist: "Percent Band"),
            Metadata(
                assets[7],
                artist: "Other Artist",
                album: "Plain",
                albumArtist: "Other Band"),
            Metadata(
                assets[8],
                artist: "Lantern Archive",
                album: "Archive",
                albumArtist: "Lantern Archive Band",
                title: "Lantern Archived Title"));
        if (includeExtraSpaceOnlyMatch)
        {
            Guid extra = Guid.NewGuid();
            MediaAssetRow extraAsset = Asset(
                extra,
                "space-only.m4a",
                "Space only",
                MediaKind.Audio,
                created);
            context.MediaAssets.Add(extraAsset);
            await context.SaveChangesAsync(cancellationToken);
            context.AudioMetadata.Add(Metadata(
                extraAsset,
                artist: "Space Only",
                album: "Lantern Other Space",
                albumArtist: "Other Space",
                title: "Lantern Space Title"));
        }

        await context.SaveChangesAsync(cancellationToken);
        return new(
            audioName,
            audioTag,
            titleOnly,
            unknownOrigin,
            unknownTitleOrigin,
            imageName,
            percentLiteral,
            archivedAudioTag);
    }

    private static MediaAssetRow Asset(
        Guid id,
        string filename,
        string displayName,
        MediaKind kind,
        DateTimeOffset created,
        TraceFold.Media.Application.LibraryLifecycle.LibraryLifecycleState lifecycleState =
            TraceFold.Media.Application.LibraryLifecycle.LibraryLifecycleState.Active) =>
        new()
        {
            Id = id,
            MediaKind = kind,
            ActualFilename = filename,
            RelativePath = filename,
            NormalizedRelativePath = filename.ToUpperInvariant(),
            DisplayName = displayName,
            Size = 128,
            Sha256 = new string('A', 64),
            MetadataVersion = 1,
            LifecycleState = lifecycleState,
            LifecycleVersion = 1,
            CreatedAtUtc = created,
            UpdatedAtUtc = created
        };

    private static AudioMetadataRow Metadata(
        MediaAssetRow asset,
        string? artist,
        string? album,
        string? albumArtist,
        AudioMetadataOrigin artistOrigin =
            AudioMetadataOrigin.FfprobeStreamTags,
        string? title = null,
        AudioMetadataOrigin titleOrigin =
            AudioMetadataOrigin.FfprobeFormatTags) =>
        new()
        {
            MediaAssetId = asset.Id,
            MediaAsset = asset,
            Artist = artist,
            ArtistOrigin = artistOrigin,
            Album = album,
            AlbumOrigin = AudioMetadataOrigin.FfprobeFormatTags,
            AlbumArtist = albumArtist,
            AlbumArtistOrigin = AudioMetadataOrigin.FfprobeStreamTags,
            Title = title,
            TitleOrigin = title is null
                ? AudioMetadataOrigin.Unknown
                : titleOrigin
        };

    private static async Task InsertTitleAsync(
        MediaDesktopDbContext context,
        Guid assetId,
        string? title,
        string titleOrigin)
    {
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audio_metadata
                (media_asset_id, album_origin, album_artist_origin,
                 artist_origin, track_origin, disc_origin,
                 year_origin, title, title_origin, updated_at_utc)
            VALUES
                ({assetId.ToString("D").ToUpperInvariant()},
                 'unknown', 'unknown', 'unknown', 'unknown',
                 'unknown', 'unknown', {title}, {titleOrigin},
                 '2026-12-12T00:00:00+00:00')
            """,
            TestContext.Current.CancellationToken);
    }

    private static async Task<IReadOnlyList<LibraryAssetDto>>
        SearchTitleAsync(
            EfLibraryQueryStore store,
            string query,
            TraceFold.Media.Application.LibraryLifecycle
                .LibraryLifecycleState lifecycleState =
                TraceFold.Media.Application.LibraryLifecycle
                    .LibraryLifecycleState.Active) =>
        await store.SearchAsync(
            LibraryQuery.Create(
                query,
                LibraryMediaFilter.Audio,
                [],
                null,
                [],
                false,
                false,
                false,
                LibraryDisplayNameFilter.All,
                LibrarySortField.ActualFilename,
                LibrarySortDirection.Ascending,
                lifecycleState: lifecycleState,
                searchScope: LibrarySearchScope.NamesAndMusicTags),
            TestContext.Current.CancellationToken);

    private static async Task<Guid> IdByFilenameAsync(
        IDbContextFactory<MediaDesktopDbContext> factory,
        string filename)
    {
        await using MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken);
        return await context.MediaAssets
            .AsNoTracking()
            .Where(asset => asset.ActualFilename == filename)
            .Select(asset => asset.Id)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private sealed record SearchFixture(
        Guid AudioName,
        Guid AudioTag,
        Guid TitleOnly,
        Guid UnknownOrigin,
        Guid UnknownTitleOrigin,
        Guid ImageName,
        Guid PercentLiteral,
        Guid ArchivedAudioTag);

    private sealed class SearchSettings : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryFolders?>(new(
                @"T:\not-created-inbox",
                @"T:\not-created-library",
                @"T:\not-created-work"));

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class AvailableProbe : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
            string root,
            IReadOnlyList<string> paths,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<
                IReadOnlyList<LibraryAssetAvailability>>(
                paths.Select(_ => LibraryAssetAvailability.Available)
                    .ToArray());
    }

    private sealed class ForbiddenAvailabilityProbe
        : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
            string root,
            IReadOnlyList<string> paths,
            CancellationToken cancellationToken)
        {
            _ = root;
            _ = paths;
            _ = cancellationToken;
            throw new InvalidOperationException(
                "Queue labels must not probe media paths.");
        }
    }

    private sealed class EmptyUnifiedSearchDependencies :
        IInboxQueryService,
        ITaxonomySearchService
    {
        public Task<IReadOnlyList<InboxCardDto>> SearchAsync(
            InboxQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<InboxCardDto>>([]);
        }

        public Task<InboxDetailsDto?> GetDetailsAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task ClearMissingAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TaxonomyTermDto>> SearchAsync(
            TaxonomyKind kind,
            string? query,
            CancellationToken cancellationToken)
        {
            _ = kind;
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<
                IReadOnlyList<TaxonomyTermDto>>([]);
        }
    }

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(options);
    }
}
