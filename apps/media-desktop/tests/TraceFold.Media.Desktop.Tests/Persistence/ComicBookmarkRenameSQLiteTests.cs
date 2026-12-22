using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class ComicBookmarkRenameSQLiteTests
{
    [Fact]
    public async Task Null_legacy_label_is_renamed_without_changing_page_or_progress()
    {
        string root = Directory.CreateTempSubdirectory(
            "tf-comic-rename-").FullName;
        string inbox = Directory.CreateDirectory(
            Path.Combine(root, "inbox")).FullName;
        string library = Directory.CreateDirectory(
            Path.Combine(root, "library")).FullName;
        string work = Directory.CreateDirectory(
            Path.Combine(root, "work")).FullName;
        string database = Path.Combine(root, "comic.db");
        try
        {
            var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = database,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false
                }.ToString())
                .Options;
            IDbContextFactory<MediaDesktopDbContext> factory =
                new Factory(options);
            CancellationToken token =
                TestContext.Current.CancellationToken;
            await using (MediaDesktopDbContext context =
                await factory.CreateDbContextAsync(token))
            {
                await context.Database.EnsureCreatedAsync(token);
            }
            await new EfDirectorySettingsStore(factory).SaveAsync(
                new LibraryFolders(inbox, library, work),
                token);

            DateTimeOffset created =
                DateTimeOffset.Parse("2026-12-04T00:00:00Z");
            Guid assetId = Guid.NewGuid();
            Guid sourceVersionId = Guid.NewGuid();
            string sourceSha256 = new string('A', 64);
            Guid pageId = ComicPageIdentity.Create(
                sourceSha256,
                0,
                "1.png");
            Guid snapshotId = Guid.NewGuid();
            Guid bookmarkId = Guid.NewGuid();
            var asset = new MediaAssetRow
            {
                Id = assetId,
                MediaKind = MediaKind.Comic,
                ActualFilename = "book.cbz",
                RelativePath = "book.cbz",
                NormalizedRelativePath = "book.cbz",
                Size = 3,
                Sha256 = sourceSha256,
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = created,
                UpdatedAtUtc = created
            };
            var volume = new ComicVolumeRow
            {
                AssetId = assetId,
                Asset = asset,
                VolumeState = "active",
                CreatedAtUtc = created,
                UpdatedAtUtc = created
            };
            var page = new ComicPageRow
            {
                Id = pageId,
                SourceVersionId = sourceVersionId,
                EntryIndex = 0,
                EntryName = "1.png",
                SourceOrder = 0,
                DisplayOrder = 0,
                ImageFormat = "png",
                Length = 3,
                CompressedLength = 3,
                Crc32 = 1,
                ArchiveEntryIndex = 0,
                ArchiveCompressedLength = 3,
                ArchiveCrc32 = 1,
                Width = 1,
                Height = 1
            };
            var version = new ComicSourceVersionRow
            {
                Id = sourceVersionId,
                ComicAssetId = assetId,
                ComicVolume = volume,
                SourceSha256 = asset.Sha256,
                SourceLength = asset.Size,
                SourceKind = nameof(ComicSourceKind.CbzArchive),
                ManifestVersion = 1,
                OrderVersion = 1,
                HistoryVersion = 1,
                CreatedAtUtc = created
            };
            var snapshot = new ComicOrderSnapshotRow
            {
                Id = snapshotId,
                SourceVersionId = sourceVersionId,
                SourceVersion = version,
                Sequence = 1,
                DisplayPageIdsJson = JsonSerializer.Serialize(
                    new[] { pageId }),
                OrderKind = "natural",
                CreatedAtUtc = created
            };
            var progress = new ComicReadingProgressRow
            {
                SourceVersionId = sourceVersionId,
                SourceVersion = version,
                CurrentPageId = pageId,
                CurrentPage = page,
                PageOffset = 0.25,
                IsCompleted = false,
                ProgressVersion = 1,
                UpdatedAtUtc = created
            };
            var bookmark = new ComicBookmarkRow
            {
                Id = bookmarkId,
                SourceVersionId = sourceVersionId,
                SourceVersion = version,
                PageId = pageId,
                Page = page,
                PageOffset = 0.25,
                Label = null,
                CreatedAtUtc = created,
                UpdatedAtUtc = created
            };
            page.SourceVersion = version;
            version.Pages.Add(page);
            version.OrderSnapshots.Add(snapshot);
            version.Bookmarks.Add(bookmark);
            version.Progress = progress;

            await using (MediaDesktopDbContext context =
                await factory.CreateDbContextAsync(token))
            {
                context.MediaAssets.Add(asset);
                context.ComicVolumes.Add(volume);
                context.ComicSourceVersions.Add(version);
                context.ComicPages.Add(page);
                context.ComicOrderSnapshots.Add(snapshot);
                context.ComicReadingProgress.Add(progress);
                context.ComicBookmarks.Add(bookmark);
                await context.SaveChangesAsync(token);
                volume.ActiveSourceVersionId = sourceVersionId;
                version.CurrentOrderSnapshotId = snapshotId;
                await context.SaveChangesAsync(token);
            }

            var store = new EfComicReadingStore(
                factory,
                new ComicLibraryBinding(database, library));
            ComicVolumeState before =
                Assert.IsType<ComicVolumeState>(
                    await store.LoadAsync(assetId, token));
            ComicBookmark expected = Assert.Single(before.Bookmarks);
            Assert.Null(expected.Label);

            ComicWriteResult result = await store.RenameBookmarkAsync(
                assetId,
                sourceVersionId,
                asset.Sha256,
                before.HistoryVersion,
                expected,
                "First name",
                token);

            Assert.Equal(ComicWriteStatus.Applied, result.Status);
            ComicVolumeState after = Assert.IsType<ComicVolumeState>(
                result.State);
            ComicBookmark renamed = Assert.Single(after.Bookmarks);
            Assert.Equal(bookmarkId, renamed.Id);
            Assert.Equal(pageId, renamed.PageId);
            Assert.Equal(expected.PageOffset, renamed.PageOffset);
            Assert.Equal("First name", renamed.Label);
            Assert.Equal(before.Progress, after.Progress);
            Assert.Equal(before.OrderVersion, after.OrderVersion);
            Assert.Equal(before.DisplayPageIds, after.DisplayPageIds);

            await using MediaDesktopDbContext readback =
                await factory.CreateDbContextAsync(token);
            ComicBookmarkRow stored = await readback.ComicBookmarks
                .AsNoTracking()
                .SingleAsync(mark => mark.Id == bookmarkId, token);
            Assert.Equal("First name", stored.Label);
            Assert.Equal(pageId, stored.PageId);
            Assert.Equal(expected.PageOffset, stored.PageOffset);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);
    }
}
