using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

[Trait("Effects", "OwnedNativeFilesystemSqlite")]
public sealed class ComicOrderNoOpSQLiteTests
{
    [Fact]
    public async Task No_effect_order_does_not_append_history_or_replace_undo_target()
    {
        string root = Directory.CreateTempSubdirectory(
            "tf-comic-order-noop-").FullName;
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
                await context.Database.MigrateAsync(token);
            }
            await new EfDirectorySettingsStore(factory).SaveAsync(
                new LibraryFolders(inbox, library, work),
                token);

            DateTimeOffset created =
                DateTimeOffset.Parse("2026-12-06T00:00:00Z");
            Guid assetId = Guid.NewGuid();
            Guid sourceVersionId = Guid.NewGuid();
            string sourceSha256 = new string('A', 64);
            Guid[] sourceIds = Enumerable.Range(0, 3)
                .Select(index => ComicPageIdentity.Create(
                    sourceSha256,
                    index,
                    "same-name.png"))
                .ToArray();
            Guid[] currentOrder =
                [sourceIds[1], sourceIds[0], sourceIds[2]];
            Guid baselineSnapshotId = Guid.NewGuid();
            Guid currentSnapshotId = Guid.NewGuid();

            var asset = new MediaAssetRow
            {
                Id = assetId,
                MediaKind = MediaKind.Comic,
                ActualFilename = "same-name.cbz",
                RelativePath = "same-name.cbz",
                NormalizedRelativePath = "same-name.cbz",
                Size = 9,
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
            var version = new ComicSourceVersionRow
            {
                Id = sourceVersionId,
                ComicAssetId = assetId,
                ComicVolume = volume,
                SourceSha256 = sourceSha256,
                SourceLength = asset.Size,
                SourceKind = nameof(ComicSourceKind.CbzArchive),
                ManifestVersion = 1,
                OrderVersion = 2,
                HistoryVersion = 2,
                CreatedAtUtc = created
            };
            for (int index = 0; index < sourceIds.Length; index++)
            {
                int displayOrder = Array.IndexOf(
                    currentOrder,
                    sourceIds[index]);
                var page = new ComicPageRow
                {
                    Id = sourceIds[index],
                    SourceVersionId = sourceVersionId,
                    SourceVersion = version,
                    EntryIndex = index,
                    EntryName = "same-name.png",
                    SourceOrder = index,
                    DisplayOrder = displayOrder,
                    ImageFormat = "png",
                    Length = 3,
                    CompressedLength = 3,
                    Crc32 = (uint)index + 1,
                    ArchiveEntryIndex = index,
                    ArchiveCompressedLength = 3,
                    ArchiveCrc32 = (uint)index + 1,
                    Width = 1,
                    Height = 1
                };
                version.Pages.Add(page);
            }
            var baseline = new ComicOrderSnapshotRow
            {
                Id = baselineSnapshotId,
                SourceVersionId = sourceVersionId,
                SourceVersion = version,
                Sequence = 1,
                DisplayPageIdsJson = JsonSerializer.Serialize(sourceIds),
                OrderKind = "natural",
                CreatedAtUtc = created
            };
            var current = new ComicOrderSnapshotRow
            {
                Id = currentSnapshotId,
                SourceVersionId = sourceVersionId,
                SourceVersion = version,
                Sequence = 2,
                DisplayPageIdsJson = JsonSerializer.Serialize(currentOrder),
                OrderKind = "custom",
                CreatedAtUtc = created.AddMinutes(1)
            };
            version.OrderSnapshots.Add(baseline);
            version.OrderSnapshots.Add(current);
            var progress = new ComicReadingProgressRow
            {
                SourceVersionId = sourceVersionId,
                SourceVersion = version,
                CurrentPageId = sourceIds[0],
                CurrentPage = version.Pages.Single(
                    page => page.Id == sourceIds[0]),
                PageOffset = 0,
                IsCompleted = false,
                ProgressVersion = 1,
                UpdatedAtUtc = created
            };
            version.Progress = progress;

            await using (MediaDesktopDbContext context =
                await factory.CreateDbContextAsync(token))
            {
                context.MediaAssets.Add(asset);
                context.ComicVolumes.Add(volume);
                context.ComicSourceVersions.Add(version);
                context.ComicPages.AddRange(version.Pages);
                context.ComicOrderSnapshots.AddRange(baseline, current);
                context.ComicReadingProgress.Add(progress);
                await context.SaveChangesAsync(token);
                volume.ActiveSourceVersionId = sourceVersionId;
                version.CurrentOrderSnapshotId = currentSnapshotId;
                await context.SaveChangesAsync(token);
            }

            var store = new EfComicReadingStore(
                factory,
                new ComicLibraryBinding(database, library));
            ComicVolumeState initial =
                Assert.IsType<ComicVolumeState>(
                    await store.LoadAsync(assetId, token));
            Assert.Equal(currentOrder, initial.DisplayPageIds);

            ComicWriteResult wrongSource = await store.SetOrderAsync(
                assetId,
                Guid.NewGuid(),
                sourceSha256,
                initial.OrderVersion,
                ComicOrderKind.Custom,
                currentOrder,
                token);
            Assert.Equal(ComicWriteStatus.SourceChanged, wrongSource.Status);

            ComicWriteResult stale = await store.SetOrderAsync(
                assetId,
                sourceVersionId,
                sourceSha256,
                initial.OrderVersion + 1,
                ComicOrderKind.Custom,
                currentOrder,
                token);
            Assert.Equal(ComicWriteStatus.VersionConflict, stale.Status);

            ComicWriteResult noOp = await store.SetOrderAsync(
                assetId,
                sourceVersionId,
                sourceSha256,
                initial.OrderVersion,
                ComicOrderKind.Custom,
                currentOrder,
                token);
            Assert.Equal(ComicWriteStatus.Applied, noOp.Status);
            Assert.Equal(initial.OrderVersion, noOp.State!.OrderVersion);
            Assert.Equal(initial.HistoryVersion, noOp.State.HistoryVersion);
            Assert.Equal(currentOrder, noOp.State.DisplayPageIds);

            await using (MediaDesktopDbContext readback =
                await factory.CreateDbContextAsync(token))
            {
                Assert.Equal(
                    2,
                    await readback.ComicOrderSnapshots.CountAsync(
                        item => item.SourceVersionId == sourceVersionId,
                        token));
                ComicSourceVersionRow stored =
                    await readback.ComicSourceVersions
                        .AsNoTracking()
                        .SingleAsync(
                            item => item.Id == sourceVersionId,
                            token);
                Assert.Equal(initial.OrderVersion, stored.OrderVersion);
                Assert.Equal(
                    initial.HistoryVersion,
                    stored.HistoryVersion);
            }

            ComicWriteResult changed = await store.SetOrderAsync(
                assetId,
                sourceVersionId,
                sourceSha256,
                initial.OrderVersion,
                ComicOrderKind.Custom,
                sourceIds,
                token);
            Assert.Equal(ComicWriteStatus.Applied, changed.Status);
            Assert.Equal(sourceIds, changed.State!.DisplayPageIds);
            Assert.Equal(initial.OrderVersion + 1, changed.State.OrderVersion);
            Assert.Equal(initial.HistoryVersion + 1, changed.State.HistoryVersion);

            ComicWriteResult changedNoOp = await store.SetOrderAsync(
                assetId,
                sourceVersionId,
                sourceSha256,
                changed.State.OrderVersion,
                ComicOrderKind.Custom,
                sourceIds,
                token);
            Assert.Equal(ComicWriteStatus.Applied, changedNoOp.Status);
            Assert.Equal(
                changed.State.OrderVersion,
                changedNoOp.State!.OrderVersion);
            Assert.Equal(
                changed.State.HistoryVersion,
                changedNoOp.State.HistoryVersion);

            await using (MediaDesktopDbContext readback =
                await factory.CreateDbContextAsync(token))
            {
                Assert.Equal(
                    3,
                    await readback.ComicOrderSnapshots.CountAsync(
                        item => item.SourceVersionId == sourceVersionId,
                        token));
            }

            var reopened = new EfComicReadingStore(
                factory,
                new ComicLibraryBinding(database, library));
            ComicVolumeState beforeUndo =
                Assert.IsType<ComicVolumeState>(
                    await reopened.LoadAsync(assetId, token));
            ComicWriteResult undone = await reopened.MoveHistoryAsync(
                assetId,
                sourceVersionId,
                sourceSha256,
                beforeUndo.OrderVersion,
                beforeUndo.HistoryVersion,
                redo: false,
                cancellationToken: token);
            Assert.Equal(ComicWriteStatus.Applied, undone.Status);
            Assert.Equal(currentOrder, undone.State!.DisplayPageIds);
            Assert.Equal(
                beforeUndo.OrderVersion + 1,
                undone.State.OrderVersion);

            ComicWriteResult redone = await reopened.MoveHistoryAsync(
                assetId,
                sourceVersionId,
                sourceSha256,
                undone.State.OrderVersion,
                undone.State.HistoryVersion,
                redo: true,
                cancellationToken: token);
            Assert.Equal(ComicWriteStatus.Applied, redone.Status);
            Assert.Equal(sourceIds, redone.State!.DisplayPageIds);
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
