using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class ComicSourcePersistenceMigrationTests
{
    private const string CbzSourceHash =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FirstPageHash =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string SecondPageHash =
        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
    private const string NoteHash =
        "DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD";

    [Fact]
    public async Task Directory_pages_with_null_zip_roundtrip_full_inventory_and_times()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid assetId = await SeedComicAssetAsync(database, "folder-source", token);
        DateTime firstUtc = DateTime.SpecifyKind(
            new DateTime(2026, 10, 20, 10, 11, 12),
            DateTimeKind.Utc);
        DateTime secondUtc = DateTime.SpecifyKind(
            new DateTime(2026, 10, 20, 13, 14, 15),
            DateTimeKind.Utc);
        Guid firstPageId =
            ComicDirectoryIdentity.PageId("pages/2.png", FirstPageHash);
        Guid secondPageId =
            ComicDirectoryIdentity.PageId("pages/1.png", SecondPageHash);
        ComicContentPage[] sourcePages =
        [
            DirectoryPage(firstPageId, "pages/2.png", 0, 100, FirstPageHash),
            DirectoryPage(secondPageId, "pages/1.png", 1, 120, SecondPageHash)
        ];
        ComicSourceManifest expected = ComicSourceManifest.FromDirectory(
            [
                new ComicDirectoryFile("notes.txt", 9, NoteHash),
                new ComicDirectoryFile(
                    "pages/1.png",
                    120,
                    SecondPageHash),
                new ComicDirectoryFile(
                    "pages/2.png",
                    100,
                    FirstPageHash)
            ],
            ["empty", "pages"],
            sourcePages,
            new Dictionary<Guid, ComicSourceTimeFacts>
            {
                [firstPageId] =
                    ComicSourceTimeFacts.FromOriginalDirectoryUtc(firstUtc),
                [secondPageId] =
                    ComicSourceTimeFacts.FromOriginalDirectoryUtc(secondUtc)
            });

        await SaveComicAsync(
            database,
            assetId,
            expected,
            [firstPageId, secondPageId],
            ComicProgressAt(firstPageId),
            token);

        Assert.Equal(1L, await database.ScalarAsync<long>(
            """
            SELECT COUNT(*)
            FROM pragma_index_list('comic_pages')
            WHERE name = 'IX_comic_pages_source_version_id_archive_entry_index'
                AND "unique" = 1
            """));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            """
            SELECT COUNT(*)
            FROM pragma_index_list('comic_pages')
            WHERE name = 'IX_comic_pages_source_version_id_entry_index'
                AND "unique" = 1
            """));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            """
            SELECT COUNT(*)
            FROM pragma_index_list('comic_source_versions')
            WHERE name =
                'IX_comic_source_versions_comic_asset_id_source_kind_source_sha256_source_length_manifest_version'
                AND "unique" = 1
            """));

        await using MediaDesktopDbContext reopened =
            await database.CreateContextFactory()
                .CreateDbContextAsync(token);
        ComicSourceVersionRow version = await LoadVersionAsync(
            reopened,
            assetId,
            token);
        ComicSourceVersionState state = ComicReadingStateMapper.MapVersion(
            version,
            version.OrderSnapshots.Single(
                snapshot => snapshot.Id
                    == version.CurrentOrderSnapshotId));

        ComicSourceManifest actual =
            Assert.IsType<ComicSourceManifest>(state.SourceManifest);
        Assert.Empty(state.Issues);
        Assert.Equal(ComicSourceKind.ImageDirectory, actual.Kind);
        Assert.Equal(expected.SourceSha256, actual.SourceSha256);
        Assert.Equal(expected.SourceLength, actual.SourceLength);
        Assert.Equal(
            expected.DirectoryFiles!.Select(file => (
                file.RelativePath,
                file.ContentLength,
                file.ContentSha256)),
            actual.DirectoryFiles!.Select(file => (
                file.RelativePath,
                file.ContentLength,
                file.ContentSha256)));
        Assert.Equal(expected.Directories, actual.Directories);
        Assert.All(actual.Pages, page => Assert.Null(page.Zip));
        Assert.Equal(
            ComicSourceTimeFacts.FromOriginalDirectoryUtc(firstUtc),
            actual.GetPageTime(firstPageId));
        Assert.Equal(
            ComicSourceTimeFacts.FromOriginalDirectoryUtc(secondUtc),
            actual.GetPageTime(secondPageId));
        Assert.Equal([firstPageId, secondPageId], state.DisplayPageIds);
        Assert.Equal(ComicOrderKind.Natural, state.OrderKind);
        Assert.Equal(0.4, state.Progress!.PageOffset);
    }

    [Fact]
    public async Task Cbz_v1_page_identity_order_and_progress_survive_reopen()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAtMigrationAsync(
                "20261025234500_P2P3AComicManifest");
        Guid assetId = await SeedComicAssetAsync(database, "legacy-book.cbz", token);
        Guid firstPageId =
            ComicPageIdentity.Create(CbzSourceHash, 3, "2.png");
        Guid secondPageId =
            ComicPageIdentity.Create(CbzSourceHash, 7, "1.png");
        Guid sourceVersionId = await SeedLegacyCbzAsync(
            database,
            assetId,
            [secondPageId, firstPageId],
            firstPageId,
            token);

        await database.MigrateAsync();

        await using MediaDesktopDbContext reopened =
            await database.CreateContextFactory()
                .CreateDbContextAsync(token);
        ComicSourceVersionRow version = await LoadVersionAsync(
            reopened,
            assetId,
            token);
        ComicSourceVersionState state = ComicReadingStateMapper.MapVersion(
            version,
            version.OrderSnapshots.Single(
                snapshot => snapshot.Id
                    == version.CurrentOrderSnapshotId));

        Assert.Empty(state.Issues);
        Assert.Equal(sourceVersionId, state.SourceVersionId);
        Assert.Equal(ComicSourceKind.CbzArchive, state.SourceKind);
        ComicSourceManifest manifest =
            Assert.IsType<ComicSourceManifest>(state.SourceManifest);
        Assert.Equal([firstPageId, secondPageId], manifest.Pages
            .Select(page => page.PageId));
        Assert.Equal([secondPageId, firstPageId], state.DisplayPageIds);
        Assert.Equal(ComicOrderKind.Natural, state.OrderKind);
        Assert.Equal(firstPageId, state.Progress!.CurrentPageId);
        Assert.Equal(0.4, state.Progress.PageOffset);
        Assert.Equal(
            ComicSourceTimeFacts.Unknown,
            manifest.GetPageTime(firstPageId));
        ComicZipEntryDetails zip =
            Assert.IsType<ComicZipEntryDetails>(
                manifest.Pages[0].Zip);
        Assert.Equal(
            (3, 50L, (uint)3),
            (
                zip.EntryIndex,
                zip.CompressedLength,
                zip.Crc32));
    }

    [Fact]
    public async Task Directory_missing_inventory_fails_closed_after_reopen()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid assetId = await SeedComicAssetAsync(database, "missing-inventory", token);
        Guid pageId =
            ComicDirectoryIdentity.PageId("1.png", FirstPageHash);
        ComicSourceManifest source = ComicSourceManifest.FromDirectory(
            [
                new ComicDirectoryFile("1.png", 100, FirstPageHash)
            ],
            [],
            [DirectoryPage(pageId, "1.png", 0, 100, FirstPageHash)]);
        await SaveComicAsync(
            database,
            assetId,
            source,
            [pageId],
            ComicProgressAt(pageId),
            token,
            persistInventory: false);

        await using MediaDesktopDbContext reopened =
            await database.CreateContextFactory()
                .CreateDbContextAsync(token);
        ComicSourceVersionRow version = await LoadVersionAsync(
            reopened,
            assetId,
            token);
        ComicSourceVersionState state = ComicReadingStateMapper.MapVersion(
            version,
            version.OrderSnapshots.Single(
                snapshot => snapshot.Id
                    == version.CurrentOrderSnapshotId));

        Assert.Null(state.SourceManifest);
        Assert.Contains("comics.history_manifest_invalid", state.Issues);
    }

    [Fact]
    public async Task Unknown_persisted_source_kind_fails_closed_after_reopen()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid assetId = await SeedComicAssetAsync(
            database,
            "unknown-kind",
            token);
        Guid pageId =
            ComicDirectoryIdentity.PageId("1.png", FirstPageHash);
        ComicSourceManifest source = ComicSourceManifest.FromDirectory(
            [new ComicDirectoryFile("1.png", 100, FirstPageHash)],
            [],
            [DirectoryPage(pageId, "1.png", 0, 100, FirstPageHash)]);
        await SaveComicAsync(
            database,
            assetId,
            source,
            [pageId],
            ComicProgressAt(pageId),
            token);

        await using (MediaDesktopDbContext update =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(token))
        {
            await update.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE comic_source_versions
                SET source_kind = {"FutureSourceKind"}
                WHERE comic_asset_id = {assetId}
                """, token);
        }

        await using MediaDesktopDbContext reopened =
            await database.CreateContextFactory()
                .CreateDbContextAsync(token);
        ComicSourceVersionRow version = await LoadVersionAsync(
            reopened,
            assetId,
            token);
        ComicSourceVersionState state = ComicReadingStateMapper.MapVersion(
            version,
            version.OrderSnapshots.Single(
                snapshot => snapshot.Id
                    == version.CurrentOrderSnapshotId));

        Assert.Equal("FutureSourceKind", version.SourceKind);
        Assert.Null(state.SourceManifest);
        Assert.Contains("comics.history_manifest_invalid", state.Issues);
        Assert.Equal(ComicSourceKind.Unknown, state.SourceKind);
    }

    private static async Task<Guid> SeedComicAssetAsync(
        TestMediaDatabase database,
        string relativePath,
        CancellationToken token) =>
        await database.SeedFormalAssetAsync(
            relativePath,
            displayName: relativePath,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic,
            relativePath: relativePath);

    private static async Task<Guid> SeedLegacyCbzAsync(
        TestMediaDatabase database,
        Guid assetId,
        Guid[] displayPageIds,
        Guid currentPageId,
        CancellationToken token)
    {
        Guid sourceVersionId = Guid.NewGuid();
        Guid snapshotId = Guid.NewGuid();
        Guid firstPageId =
            ComicPageIdentity.Create(CbzSourceHash, 3, "2.png");
        Guid secondPageId =
            ComicPageIdentity.Create(CbzSourceHash, 7, "1.png");
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-26T00:00:00Z");
        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(token);
        await using var transaction =
            await context.Database.BeginTransactionAsync(token);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_volumes
                (asset_id, active_source_version_id, volume_state,
                 created_at_utc, updated_at_utc)
            VALUES
                ({assetId}, {(Guid?)null}, {"active"}, {now}, {now})
            """, token);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_source_versions
                (id, comic_asset_id, source_sha256, source_length,
                 manifest_version, order_version, history_version,
                 current_order_snapshot_id, created_at_utc, retired_at_utc)
            VALUES
                ({sourceVersionId}, {assetId}, {CbzSourceHash}, {4096},
                 {1}, {0}, {0}, {(Guid?)null}, {now}, {(DateTimeOffset?)null})
            """, token);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_pages
                (source_version_id, id, entry_index, entry_name, source_order,
                 display_order, image_format, length, compressed_length, crc32,
                 width, height, content_sha256)
            VALUES
                ({sourceVersionId}, {firstPageId}, {3}, {"2.png"}, {0},
                 {(displayPageIds[0] == firstPageId ? 0 : 1)}, {"png"},
                 {100}, {50}, {3}, {20}, {30}, {(string?)null}),
                ({sourceVersionId}, {secondPageId}, {7}, {"1.png"}, {1},
                 {(displayPageIds[0] == secondPageId ? 0 : 1)}, {"png"},
                 {120}, {60}, {4}, {20}, {30}, {(string?)null})
            """, token);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_order_snapshots
                (id, source_version_id, sequence, display_page_ids_json,
                 order_kind, created_at_utc, superseded_at_utc)
            VALUES
                ({snapshotId}, {sourceVersionId}, {0},
                 {JsonSerializer.Serialize(displayPageIds)}, {"natural"},
                 {now}, {(DateTimeOffset?)null})
            """, token);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_reading_progress
                (source_version_id, current_page_id, page_offset, is_completed,
                 progress_version, updated_at_utc)
            VALUES
                ({sourceVersionId}, {currentPageId}, {0.4}, {false}, {2}, {now})
            """, token);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE comic_source_versions
            SET current_order_snapshot_id = {snapshotId}
            WHERE id = {sourceVersionId}
            """, token);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE comic_volumes
            SET active_source_version_id = {sourceVersionId}
            WHERE asset_id = {assetId}
            """, token);
        await transaction.CommitAsync(token);
        return sourceVersionId;
    }

    private static async Task SaveComicAsync(
        TestMediaDatabase database,
        Guid assetId,
        ComicSourceManifest source,
        Guid[] displayPageIds,
        ComicProgress progress,
        CancellationToken token,
        bool persistInventory = true)
    {
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-26T00:00:00Z");
        Guid versionId = Guid.NewGuid();
        Guid snapshotId = Guid.NewGuid();
        var volume = new ComicVolumeRow
        {
            AssetId = assetId,
            VolumeState = "active",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var version = new ComicSourceVersionRow
        {
            Id = versionId,
            ComicAssetId = assetId,
            ComicVolume = volume,
            SourceSha256 = source.SourceSha256,
            SourceLength = source.SourceLength,
            SourceKind = source.Kind.ToString(),
            ManifestVersion = 1,
            OrderVersion = 0,
            HistoryVersion = 0,
            CreatedAtUtc = now
        };
        foreach (ComicContentPage page in source.Pages)
            version.Pages.Add(PageRow(
                version,
                page,
                source.GetPageTime(page.PageId)));
        for (int displayOrder = 0; displayOrder < displayPageIds.Length; displayOrder++)
            version.Pages.Single(
                page => page.Id == displayPageIds[displayOrder])
                .DisplayOrder = displayOrder;
        if (persistInventory)
        {
            foreach (ComicDirectoryFile file in source.DirectoryFiles ?? [])
                version.SourceFiles.Add(new ComicSourceFileRow
                {
                    SourceVersionId = versionId,
                    SourceVersion = version,
                    RelativePath = file.RelativePath,
                    Length = file.ContentLength,
                    Sha256 = file.ContentSha256
                });
            foreach (string directory in source.Directories ?? [])
                version.SourceDirectories.Add(
                    new ComicSourceDirectoryRow
                    {
                        SourceVersionId = versionId,
                        SourceVersion = version,
                        RelativePath = directory
                    });
        }
        version.OrderSnapshots.Add(new ComicOrderSnapshotRow
        {
            Id = snapshotId,
            SourceVersionId = versionId,
            SourceVersion = version,
            Sequence = 0,
            DisplayPageIdsJson =
                JsonSerializer.Serialize(displayPageIds),
            OrderKind = "natural",
            CreatedAtUtc = now
        });
        version.Progress = new ComicReadingProgressRow
        {
            SourceVersionId = versionId,
            SourceVersion = version,
            CurrentPageId = progress.CurrentPageId,
            PageOffset = progress.PageOffset,
            IsCompleted = progress.IsCompleted,
            ProgressVersion = progress.Version,
            UpdatedAtUtc = now
        };

        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(token);
        await using var transaction =
            await context.Database.BeginTransactionAsync(token);
        context.ComicVolumes.Add(volume);
        await context.SaveChangesAsync(token);
        context.ComicSourceVersions.Add(version);
        context.ComicPages.AddRange(version.Pages);
        context.ComicSourceFiles.AddRange(version.SourceFiles);
        context.ComicSourceDirectories.AddRange(version.SourceDirectories);
        context.ComicOrderSnapshots.AddRange(version.OrderSnapshots);
        context.ComicReadingProgress.Add(version.Progress);
        await context.SaveChangesAsync(token);
        version.CurrentOrderSnapshotId = snapshotId;
        volume.ActiveSourceVersionId = versionId;
        volume.ActiveSourceVersion = version;
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private static ComicPageRow PageRow(
        ComicSourceVersionRow version,
        ComicContentPage page,
        ComicSourceTimeFacts time)
    {
        var row = new ComicPageRow
        {
            Id = page.PageId,
            SourceVersionId = version.Id,
            SourceVersion = version,
            EntryIndex = page.Zip?.EntryIndex ?? 0,
            EntryName = page.RelativePath,
            SourceOrder = page.SourceOrder,
            DisplayOrder = page.SourceOrder,
            ImageFormat = page.Format.ToString().ToLowerInvariant(),
            Length = page.ContentLength,
            CompressedLength = page.Zip?.CompressedLength ?? 0,
            Crc32 = page.Zip?.Crc32 ?? 0,
            ArchiveEntryIndex = page.Zip?.EntryIndex,
            ArchiveCompressedLength = page.Zip?.CompressedLength,
            ArchiveCrc32 = page.Zip?.Crc32,
            Width = page.Width,
            Height = page.Height,
            ContentSha256 = page.ContentSha256
        };
        if (!time.Equals(ComicSourceTimeFacts.Unknown))
        {
            row.SourceTimeOrigin = time.Origin.ToString();
            row.SourceWallTime = time.WallTime;
            row.SourceUtcInstant = time.UtcInstant;
            row.SourceTimeQuality = time.Quality.ToString();
            row.SourceTimeZoneConfidence = time.ZoneConfidence.ToString();
            row.SourceTimeResolutionSeconds = time.ResolutionSeconds;
        }
        return row;
    }

    private static async Task<ComicSourceVersionRow> LoadVersionAsync(
        MediaDesktopDbContext context,
        Guid assetId,
        CancellationToken token) =>
        await context.ComicSourceVersions
            .AsNoTracking()
            .AsSplitQuery()
            .Include(version => version.Pages)
            .Include(version => version.SourceFiles)
            .Include(version => version.SourceDirectories)
            .Include(version => version.Progress)
            .Include(version => version.Bookmarks)
            .Include(version => version.OrderSnapshots)
            .SingleAsync(
                version => version.ComicAssetId == assetId,
                token);

    private static ComicProgress ComicProgressAt(Guid pageId) =>
        new(pageId, 0.4, false, 2);

    private static ComicContentPage DirectoryPage(
        Guid pageId,
        string relativePath,
        int sourceOrder,
        long length,
        string sha256) =>
        new(
            pageId,
            relativePath,
            sourceOrder,
            ComicImageFormat.Png,
            length,
            sha256,
            Width: 20,
            Height: 30,
            Zip: null);
}
