using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class ReadingProgressLibraryFilterSQLiteTests
{
    [Fact]
    public async Task EBook_search_filters_sql_before_paging_and_escapes_like_wildcards()
    {
        await using var connection =
            new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        DateTimeOffset baseTime =
            new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var assets = new List<MediaAssetRow>(65);
        var progresses = new List<EBookReaderProgressRow>(65);
        await using (MediaDesktopDbContext context =
            factory.CreateDbContext())
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            for (int index = 0; index < 65; index++)
            {
                MediaAssetRow asset = Asset(
                    Guid.NewGuid(),
                    $"filler-{index:D2}.epub",
                    MediaKind.EBook,
                    baseTime);
                asset.DisplayName = index == 60
                    ? "100% _needle"
                    : $"Filler {index:D2}";
                assets.Add(asset);
                EBookReaderProgressRow progress = EbookProgress(
                    asset,
                    EBookFormat.Epub,
                    1,
                    3);
                DateTimeOffset saved = index == 60
                    ? baseTime
                    : baseTime.AddMinutes(index + 1);
                progress.UpdatedAtUtc = saved;
                progress.UpdatedAtUtcTicks = saved.UtcTicks;
                progresses.Add(progress);
            }
            context.MediaAssets.AddRange(assets);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
            context.EBookReaderProgress.AddRange(progresses);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var query = new EfEBookReadingProgressQuery(factory);
        EBookReadingProgressListPage byDisplayPart =
            await query.QueryAsync(
                0,
                20,
                "100",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            assets[60].Id,
            Assert.Single(byDisplayPart.Items).AssetId);
        EBookReadingProgressListPage literal =
            await query.QueryAsync(
                0,
                20,
                "% _",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            assets[60].Id,
            Assert.Single(literal.Items).AssetId);
        Assert.False(literal.HasMore);

        EBookReadingProgressListPage byFile =
            await query.QueryAsync(
                0,
                20,
                "filler-60.epub",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            assets[60].Id,
            Assert.Single(byFile.Items).AssetId);
        Assert.Empty((await query.QueryAsync(
            0,
            20,
            "not present",
            TestContext.Current.CancellationToken)).Items);
    }

    [Fact]
    public async Task Comic_search_matches_display_or_file_and_escapes_wildcards()
    {
        await using var connection =
            new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        SeedFixture fixture = await SeedAsync(
            factory,
            TestContext.Current.CancellationToken);
        await using (MediaDesktopDbContext context =
            factory.CreateDbContext())
        {
            MediaAssetRow comic = await context.MediaAssets.SingleAsync(
                item => item.Id == fixture.Comic,
                TestContext.Current.CancellationToken);
            comic.DisplayName = "100% _comic";
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var query = new EfComicReadingProgressQuery(factory);
        ComicReadingProgressListPage byDisplay =
            await query.QueryAsync(
                0,
                20,
                "100",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            fixture.Comic,
            Assert.Single(byDisplay.Items).AssetId);
        ComicReadingProgressListPage literal =
            await query.QueryAsync(
                0,
                20,
                "% _",
                TestContext.Current.CancellationToken);
        ComicReadingProgressListItem literalItem =
            Assert.Single(literal.Items);
        Assert.Equal(fixture.Comic, literalItem.AssetId);
        Assert.Equal(1, literalItem.PageNumber);
        Assert.Equal(1, literalItem.PageCount);
        ComicReadingProgressListPage byFile =
            await query.QueryAsync(
                0,
                20,
                "comic.cbz",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            fixture.Comic,
            Assert.Single(byFile.Items).AssetId);
        Assert.Empty((await query.QueryAsync(
            0,
            20,
            "not present",
            TestContext.Current.CancellationToken)).Items);
    }

    [Fact]
    public async Task InProgress_remains_comic_only_while_HasSavedPosition_includes_ebooks()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        SeedFixture fixture = await SeedAsync(
            factory,
            TestContext.Current.CancellationToken);
        var store = new EfLibraryQueryStore(factory);
        LibraryQuery legacyQuery = LibraryQuery.Default with
        {
            ReadingProgress = LibraryReadingProgressFilter.InProgress
        };
        LibraryQuery resumeQuery = LibraryQuery.Default with
        {
            ReadingProgress =
                LibraryReadingProgressFilter.HasSavedPosition
        };

        IReadOnlyList<LibraryAssetDto> legacy = await store.SearchAsync(
            legacyQuery,
            TestContext.Current.CancellationToken);
        IReadOnlyList<LibraryAssetDto> resume = await store.SearchAsync(
            resumeQuery,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [fixture.Comic],
            legacy.Select(item => item.Id));
        Assert.Equal(
            fixture.ExpectedHasSavedPosition.Order(),
            resume.Select(item => item.Id).Order());
        Assert.All(
            resume,
            item => Assert.Contains(
                item.MediaKind,
                new[] { MediaKind.Comic, MediaKind.EBook }));

        LibraryQuery ebookOnly = resumeQuery with
        {
            Media = LibraryMediaFilter.EBook
        };
        LibraryQueryBatch first = await store.SearchBatchAsync(
            ebookOnly,
            0,
            1,
            TestContext.Current.CancellationToken);
        LibraryQueryBatch second = await store.SearchBatchAsync(
            ebookOnly,
            1,
            1,
            TestContext.Current.CancellationToken);

        Assert.Single(first.Items);
        Assert.True(first.HasMore);
        Assert.Single(second.Items);
        Assert.False(second.HasMore);
        Assert.NotEqual(first.Items[0].Id, second.Items[0].Id);
        Assert.All(
            first.Items.Concat(second.Items),
            item => Assert.Contains(
                item.Id,
                new[] { fixture.Pdf, fixture.Epub }));

        string encoded = SavedViewDefinitionCodec.Encode(ebookOnly);
        SavedViewDefinitionResult decoded = SavedViewDefinitionCodec.Decode(
            SavedViewLimits.DefinitionVersion,
            encoded);
        Assert.Equal(SavedViewDefinitionState.Supported, decoded.State);
        LibraryQuery roundTrip = Assert.IsType<LibraryQuery>(decoded.Query);
        Assert.Equal(LibraryMediaFilter.EBook, roundTrip.Media);
        Assert.Equal(
            LibraryReadingProgressFilter.HasSavedPosition,
            roundTrip.ReadingProgress);
        Assert.Equal(LibraryLifecycleState.Active, roundTrip.LifecycleState);
    }

    [Fact]
    public async Task EBook_progress_query_orders_by_saved_time_and_pages_only_valid_bound_rows()
    {
        await using var connection =
            new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        SeedFixture fixture = await SeedAsync(
            factory,
            TestContext.Current.CancellationToken);

        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            MediaAssetRow pdf = await context.MediaAssets.SingleAsync(
                item => item.Id == fixture.Pdf,
                TestContext.Current.CancellationToken);
            MediaAssetRow epub = await context.MediaAssets.SingleAsync(
                item => item.Id == fixture.Epub,
                TestContext.Current.CancellationToken);
            pdf.DisplayName = "Shared book title";
            epub.DisplayName = "Shared book title";
            EBookReaderProgressRow pdfProgress =
                await context.EBookReaderProgress.SingleAsync(
                    item => item.AssetId == fixture.Pdf,
                    TestContext.Current.CancellationToken);
            EBookReaderProgressRow epubProgress =
                await context.EBookReaderProgress.SingleAsync(
                    item => item.AssetId == fixture.Epub,
                    TestContext.Current.CancellationToken);
            DateTimeOffset newer = DateTimeOffset.Parse(
                "2026-12-03T10:00:00Z");
            DateTimeOffset older = newer.AddHours(-1);
            pdfProgress.UpdatedAtUtc = newer;
            pdfProgress.UpdatedAtUtcTicks = newer.UtcTicks;
            epubProgress.UpdatedAtUtc = older;
            epubProgress.UpdatedAtUtcTicks = older.UtcTicks;
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var query = new EfEBookReadingProgressQuery(factory);
        EBookReadingProgressListPage first =
            await query.QueryAsync(
                0,
                1,
                searchText: null,
                TestContext.Current.CancellationToken);
        EBookReadingProgressListPage second =
            await query.QueryAsync(
                1,
                1,
                searchText: null,
                TestContext.Current.CancellationToken);

        EBookReadingProgressListItem newest =
            Assert.Single(first.Items);
        EBookReadingProgressListItem oldest =
            Assert.Single(second.Items);
        Assert.Equal(fixture.Pdf, newest.AssetId);
        Assert.Equal(EBookFormat.Pdf, newest.Format);
        Assert.Equal(1, newest.PositionIndex0 + 1);
        Assert.Equal(3, newest.PositionCount);
        Assert.Equal(fixture.Epub, oldest.AssetId);
        Assert.Equal(EBookFormat.Epub, oldest.Format);
        Assert.Equal("Shared book title", newest.DisplayName);
        Assert.Equal("Shared book title", oldest.DisplayName);
        Assert.True(first.HasMore);
        Assert.False(second.HasMore);
        EBookReadingProgressListItem? currentPdf =
            await query.FindCurrentAsync(
                fixture.Pdf,
                TestContext.Current.CancellationToken);
        EBookReadingProgressListItem? currentEpub =
            await query.FindCurrentAsync(
                fixture.Epub,
                TestContext.Current.CancellationToken);
        Assert.NotNull(currentPdf);
        Assert.Equal("book.pdf", currentPdf.FileName);
        Assert.Equal(EBookFormat.Pdf, currentPdf.Format);
        Assert.Equal(newest.PositionIndex0, currentPdf.PositionIndex0);
        Assert.NotNull(currentEpub);
        Assert.Equal("book.epub", currentEpub.FileName);
        Assert.Equal(EBookFormat.Epub, currentEpub.Format);
        Assert.Equal(oldest.PositionIndex0, currentEpub.PositionIndex0);
        Assert.Null(await query.FindCurrentAsync(
            NewId(fixture.SeedBase, 6),
            TestContext.Current.CancellationToken));
        Assert.Null(await query.FindCurrentAsync(
            NewId(fixture.SeedBase, 8),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Same_asset_and_progress_identity_in_another_sqlite_space_is_not_visible()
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
        SeedFixture first = await SeedAsync(
            firstFactory,
            TestContext.Current.CancellationToken);
        _ = await SeedAsync(
            secondFactory,
            TestContext.Current.CancellationToken,
            first.SeedBase);
        var store = new EfLibraryQueryStore(firstFactory);

        IReadOnlyList<LibraryAssetDto> result = await store.SearchAsync(
            LibraryQuery.Default with
            {
                ReadingProgress =
                    LibraryReadingProgressFilter.HasSavedPosition
            },
            TestContext.Current.CancellationToken);

        Assert.Contains(result, item => item.Id == first.Comic);
        Assert.Single(
            result,
            item => item.Id == first.Comic);
    }

    private static async Task<SeedFixture> SeedAsync(
        IDbContextFactory<MediaDesktopDbContext> factory,
        CancellationToken cancellationToken,
        Guid? fixedAssetId = null)
    {
        await using MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken);
        await context.Database.EnsureCreatedAsync(cancellationToken);
        DateTimeOffset created = DateTimeOffset.Parse(
            "2026-12-02T00:00:00Z");
        Guid sharedAssetId = fixedAssetId ?? Guid.NewGuid();
        Guid comic = NewId(sharedAssetId, 1);
        Guid completedComic = NewId(sharedAssetId, 2);
        Guid pdf = NewId(sharedAssetId, 3);
        Guid epub = NewId(sharedAssetId, 4);
        Guid bookmarkOnly = NewId(sharedAssetId, 5);
        Guid staleLength = NewId(sharedAssetId, 6);
        Guid staleSha = NewId(sharedAssetId, 7);
        Guid inactive = NewId(sharedAssetId, 8);
        Guid wrongFormat = NewId(sharedAssetId, 9);
        Guid invalidPosition = NewId(sharedAssetId, 10);
        Guid imageWithProgress = NewId(sharedAssetId, 11);

        MediaAssetRow[] assets =
        [
            Asset(comic, "comic.cbz", MediaKind.Comic, created),
            Asset(completedComic, "completed.cbz", MediaKind.Comic, created),
            Asset(pdf, "book.pdf", MediaKind.EBook, created),
            Asset(epub, "book.epub", MediaKind.EBook, created),
            Asset(bookmarkOnly, "bookmark.pdf", MediaKind.EBook, created),
            Asset(staleLength, "stale-length.pdf", MediaKind.EBook, created),
            Asset(staleSha, "stale-sha.pdf", MediaKind.EBook, created),
            Asset(
                inactive,
                "archived.pdf",
                MediaKind.EBook,
                created,
                lifecycleState: LibraryLifecycleState.Archived,
                lifecycleVersion: 2),
            Asset(wrongFormat, "wrong.pdf", MediaKind.EBook, created),
            Asset(
                invalidPosition,
                "invalid.pdf",
                MediaKind.EBook,
                created),
            Asset(
                imageWithProgress,
                "image.jpg",
                MediaKind.Image,
                created)
        ];
        context.MediaAssets.AddRange(assets);
        await context.SaveChangesAsync(cancellationToken);

        await AddComicProgressAsync(
            context,
            assets[0],
            created,
            isCompleted: false);
        await AddComicProgressAsync(
            context,
            assets[1],
            created,
            isCompleted: true);
        context.EBookReaderProgress.AddRange(
            // First and last E-book positions remain resumable; neither
            // position is interpreted as completion.
            EbookProgress(assets[2], EBookFormat.Pdf, 0, 3),
            EbookProgress(assets[3], EBookFormat.Epub, 2, 3),
            EbookProgress(
                assets[5],
                EBookFormat.Pdf,
                0,
                3,
                sourceLength: assets[5].Size - 1),
            EbookProgress(
                assets[6],
                EBookFormat.Pdf,
                0,
                3,
                sourceSha256: new string('B', 64)),
            EbookProgress(assets[7], EBookFormat.Pdf, 0, 3),
            EbookProgress(assets[8], EBookFormat.Epub, 0, 3),
            EbookProgress(assets[9], EBookFormat.Pdf, 0, 3),
            EbookProgress(assets[10], EBookFormat.Pdf, 0, 3));
        context.EBookBookmarks.Add(new EBookBookmarkRow
        {
            Id = Guid.NewGuid(),
            AssetId = bookmarkOnly,
            SourceLength = assets[4].Size,
            SourceSha256 = assets[4].Sha256,
            Format = EBookFormat.Pdf,
            PositionIndex0 = 1,
            PositionCount = 3,
            Label = "Bookmark only",
            CreatedAtUtc = created,
            CreatedAtUtcTicks = created.UtcTicks
        });
        await context.SaveChangesAsync(cancellationToken);

        await context.Database.ExecuteSqlRawAsync(
            "PRAGMA ignore_check_constraints = ON;",
            cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
             UPDATE ebook_reading_progress
             SET position_count = 0, position_index0 = 0
             WHERE asset_id = {invalidPosition}
             """,
            cancellationToken);
        await context.Database.ExecuteSqlRawAsync(
            "PRAGMA ignore_check_constraints = OFF;",
            cancellationToken);

        return new SeedFixture(
            sharedAssetId,
            comic,
            pdf,
            epub,
            [comic, pdf, epub]);
    }

    private static async Task AddComicProgressAsync(
        MediaDesktopDbContext context,
        MediaAssetRow asset,
        DateTimeOffset created,
        bool isCompleted)
    {
        Guid versionId = Guid.NewGuid();
        Guid pageId = Guid.NewGuid();
        Guid snapshotId = Guid.NewGuid();
        var volume = new ComicVolumeRow
        {
            AssetId = asset.Id,
            Asset = asset,
            VolumeState = "active",
            CreatedAtUtc = created,
            UpdatedAtUtc = created
        };
        context.ComicVolumes.Add(volume);
        await context.SaveChangesAsync();
        var page = new ComicPageRow
        {
            Id = pageId,
            SourceVersionId = versionId,
            EntryName = "1.png",
            SourceOrder = 0,
            DisplayOrder = 0,
            ImageFormat = "Png",
            Length = 3,
            CompressedLength = 3,
            Crc32 = 1,
            Width = 1,
            Height = 1,
            ContentSha256 = new string('C', 64)
        };
        var version = new ComicSourceVersionRow
        {
            Id = versionId,
            ComicAssetId = asset.Id,
            ComicVolume = volume,
            SourceSha256 = asset.Sha256,
            SourceLength = asset.Size,
            SourceKind = "CbzArchive",
            ManifestVersion = 1,
            OrderVersion = 1,
            HistoryVersion = 1,
            CreatedAtUtc = created,
            CurrentOrderSnapshotId = snapshotId,
            Progress = new ComicReadingProgressRow
            {
                SourceVersionId = versionId,
                CurrentPageId = pageId,
                CurrentPage = page,
                PageOffset = 0.25,
                IsCompleted = isCompleted,
                ProgressVersion = 1,
                UpdatedAtUtc = created
            }
        };
        var snapshot = new ComicOrderSnapshotRow
        {
            Id = snapshotId,
            SourceVersionId = versionId,
            SourceVersion = version,
            Sequence = 1,
            DisplayPageIdsJson = JsonSerializer.Serialize(
                new[] { pageId }),
            OrderKind = "source",
            CreatedAtUtc = created
        };
        page.SourceVersion = version;
        version.Progress.SourceVersion = version;
        volume.ActiveSourceVersion = version;
        volume.SourceVersions.Add(version);
        version.OrderSnapshots.Add(snapshot);
        version.Pages.Add(page);
        context.ComicSourceVersions.Add(version);
        context.ComicPages.Add(page);
        context.ComicReadingProgress.Add(version.Progress);
        context.ComicOrderSnapshots.Add(snapshot);
        await context.SaveChangesAsync();
        volume.ActiveSourceVersionId = versionId;
        await context.SaveChangesAsync();
    }

    private static EBookReaderProgressRow EbookProgress(
        MediaAssetRow asset,
        EBookFormat format,
        int index,
        int count,
        long? sourceLength = null,
        string? sourceSha256 = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            AssetId = asset.Id,
            SourceLength = sourceLength ?? asset.Size,
            SourceSha256 = sourceSha256 ?? asset.Sha256,
            Format = format,
            PositionIndex0 = index,
            PositionCount = count,
            UpdatedAtUtc = DateTimeOffset.Parse(
                "2026-12-02T00:00:00Z"),
            UpdatedAtUtcTicks = DateTimeOffset.Parse(
                "2026-12-02T00:00:00Z").UtcTicks
        };

    private static MediaAssetRow Asset(
        Guid id,
        string filename,
        MediaKind kind,
        DateTimeOffset created,
        LibraryLifecycleState lifecycleState =
            LibraryLifecycleState.Active,
        long lifecycleVersion = 1) =>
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
            LifecycleState = lifecycleState,
            LifecycleVersion = lifecycleVersion,
            CreatedAtUtc = created,
            UpdatedAtUtc = created
        };

    private static Guid NewId(Guid seed, int ordinal)
    {
        byte[] bytes = seed.ToByteArray();
        BitConverter.GetBytes(ordinal).CopyTo(bytes, 0);
        bytes[15] ^= 0x5A;
        return new Guid(bytes);
    }

    private sealed record SeedFixture(
        Guid SeedBase,
        Guid Comic,
        Guid Pdf,
        Guid Epub,
        IReadOnlyList<Guid> ExpectedHasSavedPosition);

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
            return Task.FromResult(new MediaDesktopDbContext(options));
        }
    }
}
