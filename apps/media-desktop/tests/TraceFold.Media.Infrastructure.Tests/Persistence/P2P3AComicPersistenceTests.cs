using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class P2P3AComicPersistenceTests
{
    private const string ComicHash =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ChangedComicHash =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string PageContentHash =
        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";

    [Fact]
    public void Runtime_model_matches_snapshot_and_latest_migration_target()
    {
        using MediaDesktopDbContext context =
            new DesignTimeDbContextFactory().CreateDbContext([]);
        IModel runtimeModel =
            context.GetService<IDesignTimeModel>().Model;
        IMigrationsAssembly assembly =
            context.GetService<IMigrationsAssembly>();
        ModelSnapshot snapshot =
            Assert.IsAssignableFrom<ModelSnapshot>(assembly.ModelSnapshot);
        Assert.NotEmpty(assembly.Migrations);

        string latestMigrationId = assembly.Migrations.Keys
            .OrderBy(item => item, StringComparer.Ordinal)
            .Last();
        Migration latestMigration = assembly.CreateMigration(
            assembly.Migrations[latestMigrationId],
            Assert.IsType<string>(context.Database.ProviderName));
        IModelRuntimeInitializer modelInitializer =
            context.GetService<IModelRuntimeInitializer>();
        IMigrationsModelDiffer modelDiffer =
            context.GetService<IMigrationsModelDiffer>();
        IModel finalizedSnapshot =
            modelInitializer.Initialize(snapshot.Model);
        IModel finalizedTarget =
            modelInitializer.Initialize(latestMigration.TargetModel);

        AssertNoModelDifferences(
            "current design-time model vs finalized ModelSnapshot",
            modelDiffer.GetDifferences(
                finalizedSnapshot.GetRelationalModel(),
                runtimeModel.GetRelationalModel()));
        AssertNoModelDifferences(
            "current design-time model vs finalized latest migration TargetModel",
            modelDiffer.GetDifferences(
                finalizedTarget.GetRelationalModel(),
                runtimeModel.GetRelationalModel()));
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Migration_creates_versioned_comic_graph_without_old_asset_changes()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAtMigrationAsync(
                "20261025120000_StageU1RefreshSchedule");
        Guid preserved = await database.SeedFormalAssetAsync(
            "preserved.jpg",
            "Preserved",
            7);

        await database.MigrateAsync();

        IReadOnlySet<string> tables = await database.ReadTableNamesAsync();
        string[] expectedTables =
        [
            "comic_volumes",
            "comic_source_versions",
            "comic_source_files",
            "comic_source_directories",
            "comic_pages",
            "comic_order_snapshots",
            "comic_reading_progress",
            "comic_bookmarks",
            "comic_reconciliations",
            "comic_page_mappings",
            "comic_page_mapping_candidates"
        ];
        foreach (string table in expectedTables)
        {
            Assert.Contains(table, tables);
        }
        Assert.Contains(
            "entry_index",
            await database.ReadColumnNamesAsync("comic_pages"));
        Assert.Contains(
            "source_order",
            await database.ReadColumnNamesAsync("comic_pages"));
        Assert.Contains(
            "content_sha256",
            await database.ReadColumnNamesAsync("comic_pages"));
        Assert.Contains(
            "archive_entry_index",
            await database.ReadColumnNamesAsync("comic_pages"));
        Assert.Contains(
            "source_time_origin",
            await database.ReadColumnNamesAsync("comic_pages"));
        Assert.Contains(
            "history_version",
            await database.ReadColumnNamesAsync("comic_source_versions"));
        Assert.Contains(
            "source_kind",
            await database.ReadColumnNamesAsync("comic_source_versions"));
        Assert.Contains(
            "candidates_truncated",
            await database.ReadColumnNamesAsync("comic_page_mappings"));
        Assert.Contains(
            "page_offset",
            await database.ReadColumnNamesAsync("comic_reading_progress"));
        Assert.Contains(
            "retained_for_reconciliation_id",
            await database.ReadColumnNamesAsync("ingest_cleanup_entries"));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets WHERE upper(id) = upper($id)",
            [("$id", preserved.ToString("D"))]));
        Assert.Equal(10L, await database.ScalarAsync<long>(
            """
            SELECT COUNT(*)
            FROM sqlite_master
            WHERE type = 'trigger'
                AND name IN (
                    'TR_comic_volumes_active_source_same_asset_insert',
                    'TR_comic_volumes_active_source_same_asset_update',
                    'TR_comic_source_versions_current_order_same_version_insert',
                    'TR_comic_source_versions_current_order_same_version_update',
                    'TR_comic_reconciliations_same_asset_insert',
                    'TR_comic_reconciliations_same_asset_update',
                    'TR_comic_page_mappings_reconcile_versions_insert',
                    'TR_comic_page_mappings_reconcile_versions_update',
                    'TR_comic_page_mapping_candidates_reconcile_versions_insert',
                    'TR_comic_page_mapping_candidates_reconcile_versions_update')
            """));
        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken);
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Reorder_and_bookmarks_keep_stable_pages_and_progress()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicFixture comic = await SeedComicAsync(
            database,
            "book.cbz",
            ["first.png", "second.png"],
            cancellationToken,
            addBookmark: true);

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicSourceVersionRow source = await context.ComicSourceVersions
                .Include(item => item.Pages)
                .Include(item => item.OrderSnapshots)
                .SingleAsync(
                    item => item.Id == comic.SourceVersionId,
                    cancellationToken);
            ComicPageRow first = source.Pages.Single(
                item => item.Id == comic.PageIds[0]);
            ComicPageRow second = source.Pages.Single(
                item => item.Id == comic.PageIds[1]);
            first.DisplayOrder = 1;
            second.DisplayOrder = 0;
            source.OrderVersion = 1;
            source.HistoryVersion = 1;
            Guid[] displayOrder = [second.Id, first.Id];
            var snapshot = new ComicOrderSnapshotRow
            {
                Id = Guid.NewGuid(),
                SourceVersionId = source.Id,
                SourceVersion = source,
                Sequence = 1,
                DisplayPageIdsJson = JsonSerializer.Serialize(displayOrder),
                OrderKind = "custom",
                CreatedAtUtc = DateTimeOffset.Parse("2026-10-26T00:01:00Z")
            };
            source.OrderSnapshots.Add(snapshot);
            context.ComicOrderSnapshots.Add(snapshot);
            await context.SaveChangesAsync(cancellationToken);
            source.CurrentOrderSnapshotId = snapshot.Id;
            await context.SaveChangesAsync(cancellationToken);
        }

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicSourceVersionRow source = await context.ComicSourceVersions
                .AsNoTracking()
                .Include(item => item.Pages)
                .Include(item => item.Progress)
                .Include(item => item.Bookmarks)
                .Include(item => item.OrderSnapshots)
                .SingleAsync(
                    item => item.Id == comic.SourceVersionId,
                    cancellationToken);
            Assert.Equal(1, source.OrderVersion);
            Assert.Equal(1, source.HistoryVersion);
            Assert.Equal(
                comic.PageIds[1],
                source.Pages.Single(item => item.DisplayOrder == 0).Id);
            Assert.Equal(
                comic.PageIds[0],
                source.Pages.Single(item => item.DisplayOrder == 1).Id);
            Assert.Equal(
                0,
                source.Pages.Single(item => item.SourceOrder == 0).SourceOrder);
            Assert.Equal(
                1,
                source.Pages.Single(item => item.SourceOrder == 1).SourceOrder);
            Assert.Equal(2, source.OrderSnapshots.Count);
            Assert.Equal(
                source.OrderSnapshots.Max(item => item.Sequence),
                source.OrderSnapshots.Single(
                    item => item.Id == source.CurrentOrderSnapshotId).Sequence);
            Assert.Equal(comic.PageIds[0], source.Progress?.CurrentPageId);
            Assert.Equal(0, source.Progress?.ProgressVersion);
            ComicBookmarkRow bookmark = Assert.Single(source.Bookmarks);
            Assert.Equal(comic.PageIds[0], bookmark.PageId);
            Assert.Equal(0.25, bookmark.PageOffset);
        }

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicSourceVersionRow source = await context.ComicSourceVersions
                .Include(item => item.Pages)
                .Include(item => item.OrderSnapshots)
                .SingleAsync(
                    item => item.Id == comic.SourceVersionId,
                    cancellationToken);
            ComicPageRow[] sourceOrder = source.Pages
                .OrderBy(page => page.SourceOrder)
                .ToArray();
            for (int index = 0; index < sourceOrder.Length; index++)
            {
                sourceOrder[index].DisplayOrder = index;
            }
            source.HistoryVersion = 2;
            var sourceSnapshot = new ComicOrderSnapshotRow
            {
                Id = Guid.NewGuid(),
                SourceVersionId = source.Id,
                SourceVersion = source,
                Sequence = 2,
                DisplayPageIdsJson = JsonSerializer.Serialize(
                    sourceOrder.Select(page => page.Id).ToArray()),
                OrderKind = "source",
                CreatedAtUtc = DateTimeOffset.Parse("2026-10-26T00:02:00Z")
            };
            source.OrderSnapshots.Add(sourceSnapshot);
            context.ComicOrderSnapshots.Add(sourceSnapshot);
            await context.SaveChangesAsync(cancellationToken);
            source.CurrentOrderSnapshotId = sourceSnapshot.Id;
            await context.SaveChangesAsync(cancellationToken);
        }

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicSourceVersionRow source = await context.ComicSourceVersions
                .AsNoTracking()
                .Include(item => item.Pages)
                .Include(item => item.OrderSnapshots)
                .SingleAsync(
                    item => item.Id == comic.SourceVersionId,
                    cancellationToken);
            Assert.Equal(2, source.HistoryVersion);
            Assert.Equal(3, source.OrderSnapshots.Count);
            Assert.Contains(
                source.OrderSnapshots,
                item => item.OrderKind == "custom");
            Assert.Equal(
                "source",
                source.OrderSnapshots.Single(
                    item => item.Id == source.CurrentOrderSnapshotId).OrderKind);
            Assert.Equal(
                comic.PageIds,
                source.Pages
                    .OrderBy(page => page.DisplayOrder)
                    .Select(page => page.Id)
                    .ToArray());
        }
    }

    [Fact]
    public async Task Duplicate_archive_page_ids_are_scoped_to_source_version()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid[] pageIds = [Guid.NewGuid(), Guid.NewGuid()];
        ComicFixture first = await SeedComicAsync(
            database,
            "first-copy.cbz",
            ["one.png", "two.png"],
            cancellationToken,
            pageIds: pageIds);
        ComicFixture second = await SeedComicAsync(
            database,
            "second-copy.cbz",
            ["one.png", "two.png"],
            cancellationToken,
            pageIds: pageIds);

        Assert.NotEqual(first.AssetId, second.AssetId);
        Assert.NotEqual(first.SourceVersionId, second.SourceVersionId);
        Assert.Equal(first.PageIds, second.PageIds);
        Assert.Equal(2L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_pages WHERE upper(id) = upper($pageId)",
            [("$pageId", pageIds[0].ToString("D"))]));
    }

    [Fact]
    public async Task Progress_cannot_reference_a_page_from_another_source_version()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicFixture left = await SeedComicAsync(
            database,
            "left.cbz",
            ["left.png"],
            cancellationToken);
        ComicFixture right = await SeedComicAsync(
            database,
            "right.cbz",
            ["right.png"],
            cancellationToken);

        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        SqliteException error = await Assert.ThrowsAsync<SqliteException>(
            () => context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE comic_reading_progress
                SET current_page_id = {right.PageIds[0]}
                WHERE source_version_id = {left.SourceVersionId}
                """,
                cancellationToken));

        Assert.Contains(
            "FOREIGN KEY",
            error.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await database.ScalarAsync<long>(
            """
            SELECT COUNT(*)
            FROM comic_reading_progress
            WHERE upper(source_version_id) = upper($sourceVersionId)
                AND upper(current_page_id) = upper($pageId)
            """,
            [
                ("$sourceVersionId", left.SourceVersionId.ToString("D")),
                ("$pageId", left.PageIds[0].ToString("D"))
            ]));
    }

    [Fact]
    public async Task Comic_source_links_reject_cross_asset_and_same_version_reconciliation()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicFixture left = await SeedComicAsync(
            database,
            "left.cbz",
            ["left.png"],
            cancellationToken);
        ComicFixture right = await SeedComicAsync(
            database,
            "right.cbz",
            ["right.png"],
            cancellationToken);

        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        SqliteException crossAsset = await Assert.ThrowsAsync<SqliteException>(
            () => context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE comic_volumes
                SET active_source_version_id = {right.SourceVersionId}
                WHERE asset_id = {left.AssetId}
                """,
                cancellationToken));
        Assert.Contains(
            "another asset",
            crossAsset.Message,
            StringComparison.OrdinalIgnoreCase);

        Guid? leftOrderSnapshotIdValue = await context.ComicSourceVersions
            .Where(item => item.Id == left.SourceVersionId)
            .Select(item => item.CurrentOrderSnapshotId)
            .SingleAsync(cancellationToken);
        Guid? rightOrderSnapshotIdValue = await context.ComicSourceVersions
            .Where(item => item.Id == right.SourceVersionId)
            .Select(item => item.CurrentOrderSnapshotId)
            .SingleAsync(cancellationToken);
        Guid leftOrderSnapshotId = leftOrderSnapshotIdValue
            ?? throw new InvalidOperationException(
                "The left comic has no current order snapshot.");
        Guid rightOrderSnapshotId = rightOrderSnapshotIdValue
            ?? throw new InvalidOperationException(
                "The right comic has no current order snapshot.");
        SqliteException crossOrder = await Assert.ThrowsAsync<SqliteException>(
            () => context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE comic_source_versions
                SET current_order_snapshot_id = {rightOrderSnapshotId}
                WHERE id = {left.SourceVersionId}
                """,
                cancellationToken));
        Assert.Contains(
            "another source version",
            crossOrder.Message,
            StringComparison.OrdinalIgnoreCase);

        Guid reconciliationId = Guid.NewGuid();
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-26T00:03:00Z");
        SqliteException sameVersion = await Assert.ThrowsAsync<SqliteException>(
            () => context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO comic_reconciliations
                    (id, comic_asset_id, previous_source_version_id,
                     current_source_version_id, state, decision_version,
                     created_at_utc, updated_at_utc)
                VALUES
                    ({reconciliationId}, {left.AssetId},
                     {left.SourceVersionId}, {left.SourceVersionId},
                     {"needsreconcile"}, {0}, {now}, {now})
                """,
                cancellationToken));
        Assert.Contains(
            "must differ",
            sameVersion.Message,
            StringComparison.OrdinalIgnoreCase);

        string activeSourceVersionId = await database.ScalarAsync<string>(
            """
            SELECT active_source_version_id
            FROM comic_volumes
            WHERE upper(asset_id) = upper($assetId)
            """,
            [("$assetId", left.AssetId.ToString("D"))]);
        Assert.Equal(
            left.SourceVersionId.ToString("D"),
            activeSourceVersionId,
            ignoreCase: true);
        Assert.Equal<Guid?>(
            leftOrderSnapshotId,
            await context.ComicSourceVersions
                .Where(item => item.Id == left.SourceVersionId)
                .Select(item => item.CurrentOrderSnapshotId)
                .SingleAsync(cancellationToken));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_reconciliations"));
    }

    [Fact]
    public async Task Mapping_candidate_rejects_a_different_reconciliation_source_version()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicFixture left = await SeedComicAsync(
            database,
            "left.cbz",
            ["left.png"],
            cancellationToken);
        ComicFixture right = await SeedComicAsync(
            database,
            "right.cbz",
            ["right.png"],
            cancellationToken);
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-26T00:04:00Z");
        Guid currentSourceId = Guid.NewGuid();
        Guid currentPageId = Guid.NewGuid();
        Guid reconciliationId = Guid.NewGuid();
        string currentHash = new('D', 64);

        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        await using (var transaction =
                     await context.Database.BeginTransactionAsync(
                         cancellationToken))
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO comic_source_versions
                    (id, comic_asset_id, source_sha256, source_length,
                     manifest_version, order_version, history_version,
                     created_at_utc)
                VALUES
                    ({currentSourceId}, {left.AssetId}, {currentHash}, {4097},
                     {1}, {0}, {0}, {now})
                """,
                cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO comic_pages
                    (source_version_id, id, entry_index, entry_name,
                     source_order, display_order, image_format, length,
                     compressed_length, crc32, width, height, content_sha256)
                VALUES
                    ({currentSourceId}, {currentPageId}, {1}, {"left.png"},
                     {0}, {0}, {"png"}, {1024}, {512}, {1}, {1200}, {1800},
                     {(string?)null})
                """,
                cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO comic_reconciliations
                    (id, comic_asset_id, previous_source_version_id,
                     current_source_version_id, state, decision_version,
                     created_at_utc, updated_at_utc)
                VALUES
                    ({reconciliationId}, {left.AssetId},
                     {left.SourceVersionId}, {currentSourceId},
                     {"needsreconcile"}, {0}, {now}, {now})
                """,
                cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO comic_page_mappings
                    (reconciliation_id, previous_page_id,
                     previous_source_version_id, selected_current_page_id,
                     current_source_version_id, match_kind, confidence,
                     review_state)
                VALUES
                    ({reconciliationId}, {left.PageIds[0]},
                     {left.SourceVersionId}, {currentPageId},
                     {currentSourceId}, {"name"}, {30}, {"proposed"})
                """,
                cancellationToken);

            SqliteException mismatch =
                await Assert.ThrowsAsync<SqliteException>(() =>
                    context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO comic_page_mapping_candidates
                            (reconciliation_id, previous_page_id,
                             current_page_id, current_source_version_id,
                             rank, match_kind, confidence)
                        VALUES
                            ({reconciliationId}, {left.PageIds[0]},
                             {right.PageIds[0]}, {right.SourceVersionId},
                             {0}, {"name"}, {30})
                        """,
                        cancellationToken));
            Assert.Contains(
                "reconciliation source version",
                mismatch.Message,
                StringComparison.OrdinalIgnoreCase);
            await transaction.RollbackAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task Source_change_preserves_old_order_progress_and_bookmark()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicFixture old = await SeedComicAsync(
            database,
            "book.cbz",
            ["one.png", "two.png"],
            cancellationToken,
            addBookmark: true);
        DateTimeOffset changedAt =
            DateTimeOffset.Parse("2026-10-26T00:02:00Z");

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicVolumeRow volume = await context.ComicVolumes
                .Include(item => item.SourceVersions)
                    .ThenInclude(item => item.Pages)
                .SingleAsync(
                    item => item.AssetId == old.AssetId,
                    cancellationToken);
            ComicSourceVersionRow previous = volume.SourceVersions.Single(
                item => item.Id == old.SourceVersionId);
            ComicPageRow[] previousOrder = previous.Pages
                .OrderBy(page => page.SourceOrder)
                .ToArray();
            for (int index = 0; index < previousOrder.Length; index++)
            {
                previousOrder[index].DisplayOrder =
                    previousOrder.Length - index - 1;
            }
            previous.OrderVersion = 1;
            previous.HistoryVersion = 1;
            var previousCustomSnapshot = new ComicOrderSnapshotRow
            {
                Id = Guid.NewGuid(),
                SourceVersionId = previous.Id,
                SourceVersion = previous,
                Sequence = 1,
                DisplayPageIdsJson = JsonSerializer.Serialize(
                    previousOrder
                        .OrderBy(page => page.DisplayOrder)
                        .Select(page => page.Id)
                        .ToArray()),
                OrderKind = "custom",
                CreatedAtUtc =
                    DateTimeOffset.Parse("2026-10-26T00:01:00Z")
            };
            previous.OrderSnapshots.Add(previousCustomSnapshot);
            context.ComicOrderSnapshots.Add(previousCustomSnapshot);
            await context.SaveChangesAsync(cancellationToken);
            previous.CurrentOrderSnapshotId = previousCustomSnapshot.Id;
            await context.SaveChangesAsync(cancellationToken);

            Guid newSourceId = Guid.NewGuid();
            Guid newPageId = Guid.NewGuid();
            var newSource = new ComicSourceVersionRow
            {
                Id = newSourceId,
                ComicAssetId = old.AssetId,
                ComicVolume = volume,
                SourceSha256 = ChangedComicHash,
                SourceLength = 4097,
                ManifestVersion = 1,
                OrderVersion = 0,
                HistoryVersion = 0,
                CreatedAtUtc = changedAt
            };
            var newPage = new ComicPageRow
            {
                Id = newPageId,
                SourceVersionId = newSourceId,
                SourceVersion = newSource,
                EntryIndex = 1,
                EntryName = "one.png",
                SourceOrder = 0,
                DisplayOrder = 0,
                ImageFormat = "png",
                Length = 1024,
                CompressedLength = 512,
                Crc32 = 1,
                Width = 1200,
                Height = 1800,
                ContentSha256 = PageContentHash
            };
            newSource.Pages.Add(newPage);
            var newSnapshot = new ComicOrderSnapshotRow
            {
                Id = Guid.NewGuid(),
                SourceVersionId = newSourceId,
                SourceVersion = newSource,
                Sequence = 0,
                DisplayPageIdsJson = JsonSerializer.Serialize(
                    new[] { newPageId }),
                OrderKind = "natural",
                CreatedAtUtc = changedAt
            };
            newSource.OrderSnapshots.Add(newSnapshot);
            newSource.Progress = new ComicReadingProgressRow
            {
                SourceVersionId = newSourceId,
                SourceVersion = newSource,
                CurrentPageId = null,
                PageOffset = 0,
                IsCompleted = false,
                ProgressVersion = 0,
                UpdatedAtUtc = changedAt
            };
            var reconciliation = new ComicReconciliationRow
            {
                Id = Guid.NewGuid(),
                ComicAssetId = old.AssetId,
                ComicVolume = volume,
                PreviousSourceVersionId = previous.Id,
                PreviousSourceVersion = previous,
                CurrentSourceVersionId = newSourceId,
                CurrentSourceVersion = newSource,
                State = "needsreconcile",
                DecisionVersion = 0,
                CreatedAtUtc = changedAt,
                UpdatedAtUtc = changedAt
            };
            var mapping = new ComicPageMappingRow
            {
                ReconciliationId = reconciliation.Id,
                Reconciliation = reconciliation,
                PreviousPageId = old.PageIds[0],
                PreviousSourceVersionId = previous.Id,
                PreviousPage = previous.Pages.Single(
                    page => page.Id == old.PageIds[0]),
                SelectedCurrentPageId = newPageId,
                CurrentSourceVersionId = newSourceId,
                SelectedCurrentPage = newPage,
                MatchKind = "exact",
                Confidence = 100,
                ReviewState = "proposed"
            };
            mapping.Candidates.Add(new ComicPageMappingCandidateRow
            {
                ReconciliationId = reconciliation.Id,
                PreviousPageId = old.PageIds[0],
                CurrentPageId = newPageId,
                CurrentSourceVersionId = newSourceId,
                CurrentPage = newPage,
                Rank = 0,
                MatchKind = "exact",
                Confidence = 100
            });
            reconciliation.PageMappings.Add(mapping);
            previous.RetiredAtUtc = changedAt;
            volume.ActiveSourceVersionId = newSourceId;
            volume.ActiveSourceVersion = newSource;
            volume.VolumeState = "needsreconcile";
            volume.UpdatedAtUtc = changedAt;
            context.ComicSourceVersions.Add(newSource);
            context.ComicPages.Add(newPage);
            context.ComicOrderSnapshots.Add(newSnapshot);
            context.ComicReadingProgress.Add(newSource.Progress);
            context.ComicReconciliations.Add(reconciliation);
            context.ComicPageMappings.Add(mapping);
            context.ComicPageMappingCandidates.AddRange(mapping.Candidates);
            await context.SaveChangesAsync(cancellationToken);
            newSource.CurrentOrderSnapshotId = newSnapshot.Id;
            await context.SaveChangesAsync(cancellationToken);
        }

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicSourceVersionRow oldSource =
                await context.ComicSourceVersions
                    .AsNoTracking()
                    .Include(item => item.Pages)
                    .Include(item => item.Progress)
                    .Include(item => item.Bookmarks)
                    .Include(item => item.OrderSnapshots)
                    .SingleAsync(
                        item => item.Id == old.SourceVersionId,
                        cancellationToken);
            Assert.NotNull(oldSource.RetiredAtUtc);
            Assert.Equal(2, oldSource.Pages.Count);
            Assert.Equal(2, oldSource.OrderSnapshots.Count);
            Assert.Equal(old.PageIds[0], oldSource.Progress?.CurrentPageId);
            Assert.Single(oldSource.Bookmarks);
            Assert.Equal(1L, await database.ScalarAsync<long>(
                """
                SELECT COUNT(*)
                FROM comic_reconciliations
                WHERE upper(comic_asset_id) = upper($assetId)
                    AND state = 'needsreconcile'
                """,
                [("$assetId", old.AssetId.ToString("D"))]));
            Assert.Equal(1L, await database.ScalarAsync<long>(
                "SELECT COUNT(*) FROM comic_page_mappings"));
            Assert.Equal(1L, await database.ScalarAsync<long>(
                "SELECT COUNT(*) FROM comic_page_mapping_candidates"));
        }
    }

    [Theory]
    [InlineData("progress")]
    [InlineData("order")]
    public async Task Existing_source_missing_metadata_is_not_silently_repaired(
        string missingMetadata)
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicFixture comic = await SeedComicAsync(
            database,
            "metadata.cbz",
            ["one.png", "two.png"],
            cancellationToken,
            addBookmark: true);

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicSourceVersionRow source =
                await context.ComicSourceVersions
                    .Include(item => item.Progress)
                    .Include(item => item.OrderSnapshots)
                    .SingleAsync(
                        item => item.Id == comic.SourceVersionId,
                        cancellationToken);
            if (missingMetadata == "progress")
            {
                context.ComicReadingProgress.Remove(source.Progress!);
            }
            else
            {
                source.CurrentOrderSnapshotId = null;
                context.ComicOrderSnapshots.RemoveRange(
                    source.OrderSnapshots);
            }

            await context.SaveChangesAsync(cancellationToken);
        }

        ComicReplacement replacement =
            await CommitComicReplacementAsync(
                database,
                comic.AssetId,
                CreateManifest(["one.png", "two.png"]),
                cancellationToken);

        Assert.Equal(comic.AssetId, replacement.AssetId);
        await using MediaDesktopDbContext verification =
            await database.CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        ComicVolumeRow volume = await verification.ComicVolumes
            .AsNoTracking()
            .SingleAsync(
                item => item.AssetId == comic.AssetId,
                cancellationToken);
        Assert.Equal("metadataunavailable", volume.VolumeState);
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_source_versions"));
        Assert.Equal(2L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_pages"));
        Assert.Equal(
            missingMetadata == "progress" ? 1L : 0L,
            await database.ScalarAsync<long>(
                "SELECT COUNT(*) FROM comic_order_snapshots"));
        Assert.Equal(
            missingMetadata == "progress" ? 0L : 1L,
            await database.ScalarAsync<long>(
                "SELECT COUNT(*) FROM comic_reading_progress"));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_bookmarks"));
        IngestOperationRecord? operation =
            await replacement.Store.FindActiveAsync(
                replacement.InboxItemId,
                cancellationToken);
        Assert.NotNull(operation);
        Assert.Equal(
            IngestOperationStage.DatabaseCommitted,
            operation.Stage);
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("dismissed")]
    public async Task New_transition_after_existing_decision_creates_fresh_reconciliation(
        string priorDecision)
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicFixture original = await SeedComicAsync(
            database,
            "decision.cbz",
            ["one.png", "two.png"],
            cancellationToken);
        Guid replacementSourceId = await AddPendingReplacementAsync(
            database,
            original,
            cancellationToken);

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicVolumeRow volume = await context.ComicVolumes
                .Include(item => item.SourceVersions)
                .SingleAsync(
                    item => item.AssetId == original.AssetId,
                    cancellationToken);
            ComicSourceVersionRow previous =
                volume.SourceVersions.Single(
                    item => item.Id == original.SourceVersionId);
            ComicSourceVersionRow replacement =
                volume.SourceVersions.Single(
                    item => item.Id == replacementSourceId);
            previous.RetiredAtUtc = null;
            replacement.RetiredAtUtc =
                DateTimeOffset.Parse("2026-10-26T00:08:00Z");
            volume.ActiveSourceVersionId = previous.Id;
            volume.ActiveSourceVersion = previous;
            volume.VolumeState = "active";
            ComicReconciliationRow prior =
                await context.ComicReconciliations.SingleAsync(
                    item => item.ComicAssetId == original.AssetId,
                    cancellationToken);
            prior.State = priorDecision;
            prior.ResolvedAtUtc =
                DateTimeOffset.Parse("2026-10-26T00:09:00Z");
            await context.SaveChangesAsync(cancellationToken);
        }

        ComicArchiveManifest replacementManifest = CreateManifest(
            ["one.png", "two.png"],
            ChangedComicHash,
            4097);
        ComicReplacement replay =
            await CommitComicReplacementAsync(
                database,
                original.AssetId,
                replacementManifest,
                cancellationToken);

        Assert.Equal(original.AssetId, replay.AssetId);
        await using MediaDesktopDbContext verification =
            await database.CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        ComicVolumeRow currentVolume = await verification.ComicVolumes
            .AsNoTracking()
            .SingleAsync(
                item => item.AssetId == original.AssetId,
                cancellationToken);
        Assert.Equal("needsreconcile", currentVolume.VolumeState);
        ComicReconciliationRow[] decisions =
            await verification.ComicReconciliations
                .AsNoTracking()
                .Where(item =>
                    item.ComicAssetId == original.AssetId
                    && item.PreviousSourceVersionId ==
                        original.SourceVersionId
                    && item.CurrentSourceVersionId ==
                        replacementSourceId)
                .ToArrayAsync(cancellationToken);
        Assert.Equal(2, decisions.Length);
        Assert.Contains(
            decisions,
            item => item.State == priorDecision);
        Assert.Contains(
            decisions,
            item =>
                item.State == "needsreconcile"
                && item.IngestOperationId == replay.Operation.Id);
        Assert.Equal(4L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_page_mappings"));
    }

    [Fact]
    public async Task Missing_record_removal_rolls_back_then_cascades_versioned_graph()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        await database.InsertStage1SettingsAsync(
            Path.Combine(root.Path, "inbox"),
            library,
            Path.Combine(root.Path, "work"));
        ComicFixture comic = await SeedComicAsync(
            database,
            "missing.cbz",
            ["one.png", "two.png"],
            cancellationToken,
            addBookmark: true);
        Guid unrelated = await database.SeedFormalAssetAsync(
            "kept.jpg",
            "Kept",
            0);
        var store = new EfLibraryMissingRecordStore(
            database.CreateContextFactory(),
            new FixedProbe(LibraryAssetAvailability.ConfirmedMissing));
        long lifecycleVersion = await database.ScalarAsync<long>(
            "SELECT lifecycle_version FROM media_assets WHERE id = $id",
            ("$id", comic.AssetId));
        var request = new LibraryRemoveMissingRequest(
            AssetId: comic.AssetId,
            ExpectedMetadataVersion: 0,
            ExpectedLifecycleVersion: lifecycleVersion,
            ExpectedLibraryDirectory: library,
            ExpectedRelativePath: "missing.cbz");

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            await context.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER "TEST_abort_comic_page_delete"
                BEFORE DELETE ON "comic_pages"
                BEGIN
                    SELECT RAISE(ABORT, 'forced comic page delete failure');
                END;
                """,
                cancellationToken);
        }

        LibraryRemoveMissingResult failed = await store.RemoveAsync(
            request,
            cancellationToken);

        Assert.False(failed.Succeeded);
        Assert.Equal(
            LibraryMissingRemoveErrorCodes.PersistenceFailed,
            failed.ErrorCode);
        Assert.Equal(2L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets"));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_source_versions"));
        Assert.Equal(2L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_pages"));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_reading_progress"));
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_bookmarks"));

        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            await context.Database.ExecuteSqlRawAsync(
                "DROP TRIGGER \"TEST_abort_comic_page_delete\";",
                cancellationToken);
        }

        LibraryRemoveMissingResult removed = await store.RemoveAsync(
            request,
            cancellationToken);

        Assert.True(removed.Succeeded, removed.ErrorCode);
        Assert.Equal(1L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets WHERE upper(id) = upper($id)",
            [("$id", unrelated.ToString("D"))]));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_volumes"));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_source_versions"));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_pages"));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_order_snapshots"));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_reading_progress"));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_bookmarks"));
    }

    [Fact]
    public async Task D1_sanitize_and_path_rebase_preserve_versioned_state()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        using TestDirectory root = TestDirectory.Create();
        string priorBase = Path.Combine(root.Path, "prior");
        string targetBase = Path.Combine(root.Path, "target");
        string[] childNames = ["inbox", "library", "work"];
        foreach (string basePath in new[] { priorBase, targetBase })
        {
            Directory.CreateDirectory(basePath);
            foreach (string childName in childNames)
            {
                Directory.CreateDirectory(Path.Combine(basePath, childName));
            }
        }

        await database.InsertStage1SettingsAsync(
            Path.Combine(priorBase, "inbox"),
            Path.Combine(priorBase, "library"),
            Path.Combine(priorBase, "work"));
        ComicFixture comic = await SeedComicAsync(
            database,
            "book.cbz",
            ["a.png", "b.png", "c.png"],
            cancellationToken,
            addBookmark: true);
        await AddPendingReplacementAsync(
            database,
            comic,
            cancellationToken);
        string staged = Path.Combine(root.Path, "staged-restore.db");
        await CopyDatabaseAsync(
            database.DatabasePath,
            staged,
            cancellationToken);
        var rebaser = new SqliteUserDataRestorePathRebaser();
        UserDataRestoreManagedRoot[] roots =
        [
            new(
                SpaceDescriptorContract.InboxDirectory,
                Path.Combine(priorBase, "inbox"),
                Path.Combine(targetBase, "inbox")),
            new(
                SpaceDescriptorContract.LibraryDirectory,
                Path.Combine(priorBase, "library"),
                Path.Combine(targetBase, "library")),
            new(
                SpaceDescriptorContract.WorkDirectory,
                Path.Combine(priorBase, "work"),
                Path.Combine(targetBase, "work"))
        ];

        await rebaser.ValidateAsync(staged, cancellationToken);
        await new SqliteStagedRestoreSanitizer().SanitizeAsync(
            staged,
            targetBase,
            cancellationToken);
        await rebaser.RebaseAsync(
            staged,
            roots,
            new HashSet<string>(StringComparer.Ordinal),
            cancellationToken);

        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = staged,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await connection.OpenAsync(cancellationToken);
        Assert.Equal(2L, await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM comic_source_versions",
            cancellationToken));
        Assert.Equal(6L, await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM comic_pages",
            cancellationToken));
        Assert.Equal(2L, await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM comic_order_snapshots",
            cancellationToken));
        Assert.Equal(2L, await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM comic_reading_progress",
            cancellationToken));
        Assert.Equal(1L, await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM comic_bookmarks",
            cancellationToken));
        Assert.Equal(1L, await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM comic_reconciliations",
            cancellationToken));
        Assert.Equal(3L, await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM comic_page_mappings",
            cancellationToken));
        Assert.Equal(3L, await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM comic_page_mapping_candidates",
            cancellationToken));
        Assert.Equal(1L, await ScalarAsync(
            connection,
            $"""
            SELECT COUNT(*)
            FROM comic_reconciliations
            WHERE state = 'needsreconcile'
                AND retained_backup_size = 4096
                AND retained_backup_sha256 = '{ComicHash}'
            """,
            cancellationToken));
    }

    [Fact]
    public async Task Ef_ingest_commits_asset_and_initial_comic_graph_together()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicArchiveManifest manifest = CreateManifest(
            ["page10.png", "page2.png"]);
        var reader = new FixedArchiveReader(manifest);
        var store = new EfIngestStore(
            database.CreateContextFactory(),
            reader);
        Guid inboxItemId = await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic,
            displayName: "Book");
        IngestCandidate candidate = (await store.LoadCandidateAsync(
            inboxItemId,
            cancellationToken))!;
        var input = new PreparedIngestInput(
            IngestCleanupKind.InboxSource,
            Path.Combine(Path.GetTempPath(), $"{inboxItemId:N}.cbz"),
            manifest.SourceLength,
            DateTimeOffset.Parse("2026-10-25T22:00:00Z"),
            manifest.SourceSha256,
            []);
        IngestOperationRecord operation = await store.CreateAsync(
            IngestPreparation.From(candidate, input),
            IngestExecutionPlan.Create(candidate.ActualFilename),
            cancellationToken);
        var staged = new StagedFile(
            Path.Combine(Path.GetTempPath(), $"{operation.Id:N}.staged"),
            manifest.SourceLength,
            manifest.SourceSha256);
        await store.MarkStagedAsync(
            operation.Id,
            staged,
            cancellationToken);
        var committed = new CommittedFile(
            Path.Combine(Path.GetTempPath(), candidate.ActualFilename),
            candidate.ActualFilename,
            manifest.SourceLength,
            manifest.SourceSha256);
        await store.MarkFileCommittedAsync(
            operation.Id,
            committed,
            cancellationToken);

        Guid assetId = await store.CommitAssetAsync(
            operation.Id,
            committed,
            cancellationToken);

        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        MediaAssetRow asset = await context.MediaAssets
            .SingleAsync(item => item.Id == assetId, cancellationToken);
        ComicVolumeRow volume = await context.ComicVolumes
            .SingleAsync(item => item.AssetId == assetId, cancellationToken);
        ComicSourceVersionRow source = await context.ComicSourceVersions
            .Include(item => item.Pages)
            .Include(item => item.Progress)
            .Include(item => item.OrderSnapshots)
            .SingleAsync(
                item => item.Id == volume.ActiveSourceVersionId,
                cancellationToken);
        Assert.Equal(MediaKind.Comic, asset.MediaKind);
        Assert.Equal("active", volume.VolumeState);
        Assert.Equal(manifest.SourceSha256, source.SourceSha256);
        Assert.Equal(manifest.SourceLength, source.SourceLength);
        Assert.Equal(0, source.OrderVersion);
        Assert.Equal(0, source.HistoryVersion);
        Assert.NotNull(source.Progress);
        Assert.Null(source.Progress.CurrentPageId);
        Assert.Equal(0, source.Progress.ProgressVersion);
        ComicOrderSnapshotRow snapshot = Assert.Single(source.OrderSnapshots);
        Assert.Equal("natural", snapshot.OrderKind);
        Assert.Equal(0, snapshot.Sequence);
        Assert.Equal(
            manifest.NaturalPageIds,
            JsonSerializer.Deserialize<Guid[]>(
                snapshot.DisplayPageIdsJson));
        Assert.Equal(
            manifest.NaturalPageIds,
            source.Pages
                .OrderBy(page => page.DisplayOrder)
                .Select(page => page.Id)
                .ToArray());
        Assert.Equal(
            manifest.Pages.Select(page => page.PageId),
            source.Pages
                .OrderBy(page => page.SourceOrder)
                .Select(page => page.Id)
                .ToArray());
        Assert.Equal(committed.FullPath, reader.IndexedPath);
        Assert.Equal(manifest.SourceSha256, reader.ExpectedSha256);
        Assert.Equal(manifest.SourceLength, reader.ExpectedLength);
    }

    [Fact]
    public async Task Ef_ingest_source_change_commits_reconciliation_and_preserves_user_state()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicArchiveManifest oldManifest = CreateManifest(
            ["page10.png", "page2.png"],
            ComicHash,
            4096);
        ComicArchiveManifest newManifest = CreateManifest(
            ["page10.png", "page2.png"],
            ChangedComicHash,
            4097);
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-26T00:05:00Z");

        Guid initialInboxId = await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic,
            displayName: "Book");
        var initialStore = new EfIngestStore(
            database.CreateContextFactory(),
            new FixedArchiveReader(oldManifest));
        IngestCandidate initialCandidate =
            (await initialStore.LoadCandidateAsync(
                initialInboxId,
                cancellationToken))!;
        IngestOperationRecord initialOperation =
            await initialStore.CreateAsync(
                IngestPreparation.From(
                    initialCandidate,
                    PreparedComicInput(
                        initialInboxId,
                        oldManifest)),
                IngestExecutionPlan.Create(
                    initialCandidate.ActualFilename),
                cancellationToken);
        await initialStore.MarkStagedAsync(
            initialOperation.Id,
            new StagedFile(
                Path.Combine(
                    Path.GetTempPath(),
                    $"{initialOperation.Id:N}.staged.cbz"),
                oldManifest.SourceLength,
                oldManifest.SourceSha256),
            cancellationToken);
        var initialCommitted = new CommittedFile(
            Path.Combine(
                Path.GetTempPath(),
                initialCandidate.ActualFilename),
            initialCandidate.ActualFilename,
            oldManifest.SourceLength,
            oldManifest.SourceSha256);
        await initialStore.MarkFileCommittedAsync(
            initialOperation.Id,
            initialCommitted,
            cancellationToken);
        Guid assetId = await initialStore.CommitAssetAsync(
            initialOperation.Id,
            initialCommitted,
            cancellationToken);

        Guid oldSourceVersionId;
        Guid oldCurrentPageId;
        Guid oldBookmarkPageId;
        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicVolumeRow volume = await context.ComicVolumes
                .Include(item => item.SourceVersions)
                    .ThenInclude(item => item.Pages)
                .Include(item => item.SourceVersions)
                    .ThenInclude(item => item.Progress)
                .Include(item => item.SourceVersions)
                    .ThenInclude(item => item.OrderSnapshots)
                .SingleAsync(
                    item => item.AssetId == assetId,
                    cancellationToken);
            ComicSourceVersionRow source = volume.SourceVersions.Single(
                item => item.Id == volume.ActiveSourceVersionId);
            ComicPageRow[] sourceOrder = source.Pages
                .OrderBy(page => page.SourceOrder)
                .ToArray();
            for (int index = 0; index < sourceOrder.Length; index++)
            {
                sourceOrder[index].DisplayOrder =
                    sourceOrder.Length - index - 1;
            }

            source.OrderVersion = 4;
            source.HistoryVersion = 3;
            var custom = new ComicOrderSnapshotRow
            {
                Id = Guid.NewGuid(),
                SourceVersionId = source.Id,
                SourceVersion = source,
                Sequence = 1,
                DisplayPageIdsJson = JsonSerializer.Serialize(
                    sourceOrder
                        .OrderBy(page => page.DisplayOrder)
                        .Select(page => page.Id)
                        .ToArray()),
                OrderKind = "custom",
                CreatedAtUtc = now
            };
            source.OrderSnapshots.Add(custom);
            source.Progress!.CurrentPageId = sourceOrder[1].Id;
            source.Progress.CurrentPage = sourceOrder[1];
            source.Progress.PageOffset = 0.4;
            source.Progress.ProgressVersion = 2;
            source.Progress.UpdatedAtUtc = now;
            var bookmark = new ComicBookmarkRow
            {
                Id = Guid.NewGuid(),
                SourceVersionId = source.Id,
                SourceVersion = source,
                PageId = sourceOrder[1].Id,
                Page = sourceOrder[1],
                PageOffset = 0.4,
                Label = "before replacement",
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            source.Bookmarks.Add(bookmark);
            context.ComicBookmarks.Add(bookmark);
            oldSourceVersionId = source.Id;
            oldCurrentPageId = sourceOrder[1].Id;
            oldBookmarkPageId = sourceOrder[1].Id;
            context.ComicOrderSnapshots.Add(custom);
            await SaveChangesWithConcurrencyDetailsAsync(
                context,
                cancellationToken);
            source.CurrentOrderSnapshotId = custom.Id;
            await context.SaveChangesAsync(cancellationToken);
        }

        MediaAssetRow oldAsset;
        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            oldAsset = await context.MediaAssets
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == assetId,
                    cancellationToken);
        }

        Guid replacementInboxId = await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic,
            displayName: "Book replacement");
        var replacementStore = new EfIngestStore(
            database.CreateContextFactory(),
            new FixedArchiveReader(newManifest));
        IngestCandidate replacementCandidate =
            (await replacementStore.LoadCandidateAsync(
                replacementInboxId,
                cancellationToken))!;
        ConflictCaseRecord conflict = await OpenComicConflictAsync(
            database,
            replacementInboxId,
            oldAsset,
            newManifest,
            now,
            cancellationToken);
        var target = new LibraryFileSnapshot(
            Path.Combine(
                Path.GetTempPath(),
                oldAsset.ActualFilename),
            oldAsset.RelativePath,
            oldAsset.Size,
            now,
            oldAsset.Sha256);
        IngestOperationRecord replacementOperation =
            await replacementStore.CreateAsync(
                IngestPreparation.From(
                    replacementCandidate,
                    PreparedComicInput(
                        replacementInboxId,
                        newManifest)),
                IngestExecutionPlan.ReplaceRegistered(
                    conflict.Id,
                    assetId,
                    oldAsset.MetadataVersion,
                    1,
                    target),
                cancellationToken);
        await replacementStore.MarkStagedAsync(
            replacementOperation.Id,
            new StagedFile(
                Path.Combine(
                    Path.GetTempPath(),
                    $"{replacementOperation.Id:N}.staged.cbz"),
                newManifest.SourceLength,
                newManifest.SourceSha256),
            cancellationToken);
        var backup = new ReplacementBackup(
            Path.Combine(
                Path.GetTempPath(),
                $"{replacementOperation.Id:N}.backup.cbz"),
            $".tracefold/recovery/{replacementOperation.Id:N}/original.cbz",
            oldManifest.SourceLength,
            oldManifest.SourceSha256);
        await replacementStore.MarkBackupCreatedAsync(
            replacementOperation.Id,
            backup,
            cancellationToken);
        var replacementCommitted = new CommittedFile(
            Path.Combine(
                Path.GetTempPath(),
                oldAsset.ActualFilename),
            oldAsset.RelativePath,
            newManifest.SourceLength,
            newManifest.SourceSha256);
        await replacementStore.MarkFileCommittedAsync(
            replacementOperation.Id,
            replacementCommitted,
            cancellationToken);

        Guid committedAssetId = await replacementStore.CommitAssetAsync(
            replacementOperation.Id,
            replacementCommitted,
            cancellationToken);
        Guid replayedAssetId = await replacementStore.CommitAssetAsync(
            replacementOperation.Id,
            replacementCommitted,
            cancellationToken);

        Assert.Equal(assetId, committedAssetId);
        Assert.Equal(assetId, replayedAssetId);
        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            ComicVolumeRow volume = await context.ComicVolumes
                .AsNoTracking()
                .Include(item => item.SourceVersions)
                    .ThenInclude(item => item.Pages)
                .Include(item => item.SourceVersions)
                    .ThenInclude(item => item.Progress)
                .Include(item => item.SourceVersions)
                    .ThenInclude(item => item.Bookmarks)
                .Include(item => item.SourceVersions)
                    .ThenInclude(item => item.OrderSnapshots)
                .SingleAsync(
                    item => item.AssetId == assetId,
                    cancellationToken);
            Assert.Equal("needsreconcile", volume.VolumeState);
            Assert.Equal(2, volume.SourceVersions.Count);
            ComicSourceVersionRow oldSource = volume.SourceVersions.Single(
                item => item.Id == oldSourceVersionId);
            ComicSourceVersionRow current = volume.SourceVersions.Single(
                item => item.Id == volume.ActiveSourceVersionId);
            Assert.NotNull(oldSource.RetiredAtUtc);
            Assert.Equal(4, oldSource.OrderVersion);
            Assert.Equal(3, oldSource.HistoryVersion);
            Assert.Equal(oldCurrentPageId, oldSource.Progress?.CurrentPageId);
            Assert.Single(oldSource.Bookmarks);
            Assert.Equal(
                oldBookmarkPageId,
                Assert.Single(oldSource.Bookmarks).PageId);
            Assert.Contains(
                oldSource.OrderSnapshots,
                item => item.Id == oldSource.CurrentOrderSnapshotId
                    && item.OrderKind == "custom");
            Assert.Equal(newManifest.SourceSha256, current.SourceSha256);
            Assert.Equal(0, current.OrderVersion);
            Assert.Equal(0, current.HistoryVersion);
            Assert.Null(current.Progress?.CurrentPageId);
            Assert.Empty(current.Bookmarks);
            Assert.Equal(
                "natural",
                current.OrderSnapshots.Single(
                    item => item.Id == current.CurrentOrderSnapshotId)
                    .OrderKind);
            ComicPageMappingRow[] mappings = await context.ComicPageMappings
                .AsNoTracking()
                .ToArrayAsync(cancellationToken);
            Assert.Equal(2, mappings.Length);
            Assert.All(mappings, mapping =>
            {
                Assert.Null(mapping.SelectedCurrentPageId);
                Assert.Equal("nameweak", mapping.MatchKind);
                Assert.Equal(70, mapping.Confidence);
                Assert.Equal("proposed", mapping.ReviewState);
                Assert.False(mapping.CandidatesTruncated);
            });
        }

        Assert.Equal(1L, await database.ScalarAsync<long>(
            """
            SELECT COUNT(*)
            FROM comic_reconciliations
            WHERE upper(comic_asset_id) = upper($assetId)
                AND upper(previous_source_version_id) = upper($oldSourceId)
                AND upper(current_source_version_id) = upper((
                    SELECT active_source_version_id
                    FROM comic_volumes
                    WHERE upper(asset_id) = upper($assetId)))
                AND state = 'needsreconcile'
            """,
            [
                ("$assetId", assetId.ToString("D")),
                ("$oldSourceId", oldSourceVersionId.ToString("D"))
            ]));
        Assert.Equal(2L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_page_mappings"));
        Assert.True(await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_page_mapping_candidates") > 0);
        IngestOperationRecord? reloaded =
            await replacementStore.FindActiveAsync(
                replacementInboxId,
                cancellationToken);
        Assert.NotNull(reloaded);
        Assert.Equal(
            IngestOperationStage.DatabaseCommitted,
            reloaded.Stage);
        IReadOnlyList<IngestCleanupEntryRecord> cleanup =
            await replacementStore.LoadCleanupEntriesAsync(
                replacementOperation.Id,
                cancellationToken);
        IngestCleanupEntryRecord retained = Assert.Single(
            cleanup,
            entry =>
                entry.File.Kind == IngestCleanupKind.ReplacementBackup);
        Assert.False(retained.Completed);
        Assert.NotNull(retained.RetainedForReconciliationId);
    }

    [Fact]
    public async Task Comic_graph_insert_failure_rolls_back_asset_and_database_stage()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        ComicArchiveManifest manifest = CreateManifest(["page.png"]);
        var store = new EfIngestStore(
            database.CreateContextFactory(),
            new FixedArchiveReader(manifest));
        Guid inboxItemId = await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic);
        IngestCandidate candidate = (await store.LoadCandidateAsync(
            inboxItemId,
            cancellationToken))!;
        IngestOperationRecord operation = await store.CreateAsync(
            IngestPreparation.From(
                candidate,
                new PreparedIngestInput(
                    IngestCleanupKind.InboxSource,
                    Path.Combine(Path.GetTempPath(), $"{inboxItemId:N}.cbz"),
                    manifest.SourceLength,
                    DateTimeOffset.Parse("2026-10-25T22:00:00Z"),
                    manifest.SourceSha256,
                    [])),
            IngestExecutionPlan.Create(candidate.ActualFilename),
            cancellationToken);
        var staged = new StagedFile(
            Path.Combine(Path.GetTempPath(), $"{operation.Id:N}.staged"),
            manifest.SourceLength,
            manifest.SourceSha256);
        await store.MarkStagedAsync(
            operation.Id,
            staged,
            cancellationToken);
        var committed = new CommittedFile(
            Path.Combine(Path.GetTempPath(), candidate.ActualFilename),
            candidate.ActualFilename,
            manifest.SourceLength,
            manifest.SourceSha256);
        await store.MarkFileCommittedAsync(
            operation.Id,
            committed,
            cancellationToken);
        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            await context.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER "TEST_abort_comic_page_insert"
                BEFORE INSERT ON "comic_pages"
                BEGIN
                    SELECT RAISE(ABORT, 'forced comic page insert failure');
                END;
                """,
                cancellationToken);
        }

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            store.CommitAssetAsync(
                operation.Id,
                committed,
                cancellationToken));

        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM media_assets"));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_volumes"));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_source_versions"));
        Assert.Equal(0L, await database.ScalarAsync<long>(
            "SELECT COUNT(*) FROM comic_pages"));
        IngestOperationRecord? reloaded = await store.FindActiveAsync(
            inboxItemId,
            cancellationToken);
        Assert.NotNull(reloaded);
        Assert.Equal(IngestOperationStage.FileCommitted, reloaded.Stage);
        Assert.Null(reloaded.AssetId);
    }

    private static void AssertNoModelDifferences(
        string comparison,
        IReadOnlyList<MigrationOperation> differences)
    {
        Assert.True(
            differences.Count == 0,
            $"{comparison}: {differences.Count} migration operation(s)."
            + Environment.NewLine
            + string.Join(
                Environment.NewLine,
                differences.Select(DescribeMigrationOperation)));
    }

    private static string DescribeMigrationOperation(
        MigrationOperation operation)
    {
        string[] values = operation.GetType()
            .GetProperties(
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public)
            .Where(property =>
                property.GetIndexParameters().Length == 0
                && (property.PropertyType.IsPrimitive
                    || property.PropertyType.IsEnum
                    || property.PropertyType == typeof(string)
                    || property.PropertyType == typeof(Guid)
                    || property.PropertyType == typeof(decimal)))
            .Select(property =>
            {
                object? value = property.GetValue(operation);
                return $"{property.Name}={value ?? "<null>"}";
            })
            .ToArray();
        return $"{operation.GetType().Name}({string.Join(", ", values)})";
    }

    private static async Task SaveChangesWithConcurrencyDetailsAsync(
        MediaDesktopDbContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException error)
        {
            string entries = string.Join(
                "; ",
                error.Entries.Select(entry =>
                {
                    string key = string.Join(
                        ",",
                        entry.Metadata.FindPrimaryKey()!.Properties.Select(
                            property =>
                                $"{property.Name}="
                                + entry.Property(property.Name).CurrentValue));
                    return $"{entry.Metadata.ClrType.Name}"
                        + $"[{key}] State={entry.State}";
                }));
            throw new InvalidOperationException(
                $"Comic graph save affected an unexpected row count. {entries}",
                error);
        }
    }

    private static async Task<long> ScalarAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task<Guid> AddPendingReplacementAsync(
        TestMediaDatabase database,
        ComicFixture original,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-26T00:06:00Z");
        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        ComicVolumeRow volume = await context.ComicVolumes
            .Include(item => item.SourceVersions)
                .ThenInclude(item => item.Pages)
            .SingleAsync(
                item => item.AssetId == original.AssetId,
                cancellationToken);
        ComicSourceVersionRow previous = volume.SourceVersions.Single(
            item => item.Id == original.SourceVersionId);
        Guid currentSourceId = Guid.NewGuid();
        var current = new ComicSourceVersionRow
        {
            Id = currentSourceId,
            ComicAssetId = original.AssetId,
            ComicVolume = volume,
            SourceSha256 = ChangedComicHash,
            SourceLength = 4097,
            ManifestVersion = 1,
            OrderVersion = 0,
            HistoryVersion = 0,
            CreatedAtUtc = now
        };
        foreach (ComicPageRow previousPage in previous.Pages
                     .OrderBy(page => page.SourceOrder))
        {
            current.Pages.Add(new ComicPageRow
            {
                Id = ComicPageIdentity.Create(
                    ChangedComicHash,
                    previousPage.EntryIndex,
                    previousPage.EntryName),
                SourceVersionId = currentSourceId,
                SourceVersion = current,
                EntryIndex = previousPage.EntryIndex,
                EntryName = previousPage.EntryName,
                SourceOrder = previousPage.SourceOrder,
                DisplayOrder = previousPage.SourceOrder,
                ImageFormat = previousPage.ImageFormat,
                Length = previousPage.Length,
                CompressedLength = previousPage.CompressedLength,
                Crc32 = previousPage.Crc32,
                Width = previousPage.Width,
                Height = previousPage.Height,
                ContentSha256 = null
            });
        }

        ComicPageRow[] naturalPages = current.Pages
            .OrderBy(
                page => page.EntryName.Normalize(),
                ComicNaturalOrder.Instance)
            .ThenBy(page => page.EntryIndex)
            .ToArray();
        for (int index = 0; index < naturalPages.Length; index++)
        {
            naturalPages[index].DisplayOrder = index;
        }

        var snapshot = new ComicOrderSnapshotRow
        {
            Id = Guid.NewGuid(),
            SourceVersionId = currentSourceId,
            SourceVersion = current,
            Sequence = 0,
            DisplayPageIdsJson = JsonSerializer.Serialize(
                naturalPages.Select(page => page.Id).ToArray()),
            OrderKind = "natural",
            CreatedAtUtc = now
        };
        current.OrderSnapshots.Add(snapshot);
        current.Progress = new ComicReadingProgressRow
        {
            SourceVersionId = currentSourceId,
            SourceVersion = current,
            CurrentPageId = null,
            PageOffset = 0,
            IsCompleted = false,
            ProgressVersion = 0,
            UpdatedAtUtc = now
        };
        context.ComicSourceVersions.Add(current);
        context.ComicPages.AddRange(current.Pages);
        context.ComicOrderSnapshots.Add(snapshot);
        context.ComicReadingProgress.Add(current.Progress);
        await context.SaveChangesAsync(cancellationToken);
        current.CurrentOrderSnapshotId = snapshot.Id;
        await context.SaveChangesAsync(cancellationToken);

        var reconciliation = new ComicReconciliationRow
        {
            Id = Guid.NewGuid(),
            ComicAssetId = original.AssetId,
            ComicVolume = volume,
            PreviousSourceVersionId = previous.Id,
            PreviousSourceVersion = previous,
            CurrentSourceVersionId = current.Id,
            CurrentSourceVersion = current,
            State = "needsreconcile",
            DecisionVersion = 0,
            RetainedBackupRelativePath =
                ".tracefold/recovery/pending.cbz",
            RetainedBackupSize = 4096,
            RetainedBackupSha256 = ComicHash,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        foreach (ComicPageRow previousPage in previous.Pages
                     .OrderBy(page => page.SourceOrder))
        {
            ComicPageRow currentPage = current.Pages.Single(page =>
                StringComparer.OrdinalIgnoreCase.Equals(
                    page.EntryName,
                    previousPage.EntryName));
            var mapping = new ComicPageMappingRow
            {
                ReconciliationId = reconciliation.Id,
                Reconciliation = reconciliation,
                PreviousPageId = previousPage.Id,
                PreviousSourceVersionId = previous.Id,
                PreviousPage = previousPage,
                SelectedCurrentPageId = null,
                CurrentSourceVersionId = current.Id,
                SelectedCurrentPage = null,
                MatchKind = "nameweak",
                Confidence = 70,
                ReviewState = "proposed"
            };
            mapping.Candidates.Add(new ComicPageMappingCandidateRow
            {
                ReconciliationId = reconciliation.Id,
                PreviousPageId = previousPage.Id,
                CurrentPageId = currentPage.Id,
                CurrentSourceVersionId = current.Id,
                CurrentPage = currentPage,
                Rank = 0,
                MatchKind = "nameweak",
                Confidence = 70
            });
            reconciliation.PageMappings.Add(mapping);
        }

        previous.RetiredAtUtc = now;
        volume.ActiveSourceVersionId = current.Id;
        volume.ActiveSourceVersion = current;
        volume.VolumeState = "needsreconcile";
        volume.UpdatedAtUtc = now;
        context.ComicReconciliations.Add(reconciliation);
        context.ComicPageMappings.AddRange(reconciliation.PageMappings);
        context.ComicPageMappingCandidates.AddRange(
            reconciliation.PageMappings.SelectMany(
                mapping => mapping.Candidates));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return current.Id;
    }

    private static async Task<ComicReplacement> CommitComicReplacementAsync(
        TestMediaDatabase database,
        Guid assetId,
        ComicArchiveManifest manifest,
        CancellationToken cancellationToken)
    {
        MediaAssetRow oldAsset;
        await using (MediaDesktopDbContext context =
                     await database.CreateContextFactory()
                         .CreateDbContextAsync(cancellationToken))
        {
            oldAsset = await context.MediaAssets
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == assetId,
                    cancellationToken);
        }

        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-26T00:07:00Z");
        Guid inboxItemId = await database.SeedInboxItemAsync(
            InboxItemState.ReadyToTag,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic,
            displayName: "Replacement");
        var store = new EfIngestStore(
            database.CreateContextFactory(),
            new FixedArchiveReader(manifest));
        IngestCandidate candidate =
            (await store.LoadCandidateAsync(
                inboxItemId,
                cancellationToken))!;
        ConflictCaseRecord conflict = await OpenComicConflictAsync(
            database,
            inboxItemId,
            oldAsset,
            manifest,
            now,
            cancellationToken);
        var target = new LibraryFileSnapshot(
            Path.Combine(
                Path.GetTempPath(),
                oldAsset.ActualFilename),
            oldAsset.RelativePath,
            oldAsset.Size,
            now,
            oldAsset.Sha256);
        IngestOperationRecord operation = await store.CreateAsync(
            IngestPreparation.From(
                candidate,
                PreparedComicInput(inboxItemId, manifest)),
            IngestExecutionPlan.ReplaceRegistered(
                conflict.Id,
                assetId,
                oldAsset.MetadataVersion,
                1,
                target),
            cancellationToken);
        await store.MarkStagedAsync(
            operation.Id,
            new StagedFile(
                Path.Combine(
                    Path.GetTempPath(),
                    $"{operation.Id:N}.staged.cbz"),
                manifest.SourceLength,
                manifest.SourceSha256),
            cancellationToken);
        await store.MarkBackupCreatedAsync(
            operation.Id,
            new ReplacementBackup(
                Path.Combine(
                    Path.GetTempPath(),
                    $"{operation.Id:N}.backup.cbz"),
                $".tracefold/recovery/{operation.Id:N}/original.cbz",
                oldAsset.Size,
                oldAsset.Sha256),
            cancellationToken);
        var committed = new CommittedFile(
            Path.Combine(
                Path.GetTempPath(),
                oldAsset.ActualFilename),
            oldAsset.RelativePath,
            manifest.SourceLength,
            manifest.SourceSha256);
        await store.MarkFileCommittedAsync(
            operation.Id,
            committed,
            cancellationToken);
        Guid committedAssetId = await store.CommitAssetAsync(
            operation.Id,
            committed,
            cancellationToken);
        return new ComicReplacement(
            committedAssetId,
            inboxItemId,
            operation,
            store);
    }

    private static PreparedIngestInput PreparedComicInput(
        Guid inboxItemId,
        ComicArchiveManifest manifest)
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"{inboxItemId:N}.cbz");
        DateTimeOffset lastWriteTimeUtc =
            DateTimeOffset.Parse("2026-10-25T22:00:00Z");
        return new PreparedIngestInput(
            IngestCleanupKind.InboxSource,
            path,
            manifest.SourceLength,
            lastWriteTimeUtc,
            manifest.SourceSha256,
            [
                new IngestCleanupFile(
                    IngestCleanupKind.InboxSource,
                    path,
                    manifest.SourceLength,
                    manifest.SourceSha256)
            ]);
    }

    private static async Task<ConflictCaseRecord> OpenComicConflictAsync(
        TestMediaDatabase database,
        Guid inboxItemId,
        MediaAssetRow oldAsset,
        ComicArchiveManifest incomingManifest,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Guid matchId = Guid.NewGuid();
        var match = new ConflictMatchRecord(
            matchId,
            ConflictReason.Name,
            true,
            oldAsset.Id,
            oldAsset.MetadataVersion,
            oldAsset.RelativePath,
            oldAsset.ActualFilename,
            oldAsset.DisplayName,
            MediaKind.Comic,
            oldAsset.Size,
            now,
            oldAsset.Sha256,
            new ConflictMetadataSnapshot(null, [], null, []),
            new ConflictTechnicalMetadata("cbz", null, null, null),
            oldAsset.LifecycleVersion);
        var cases = new EfConflictCaseStore(
            database.CreateContextFactory(),
            TimeProvider.System);
        ConflictCaseRecord conflict = await cases.ReplaceOpenAsync(
            inboxItemId,
            new ConflictInputSnapshot(
                Path.Combine(
                    Path.GetTempPath(),
                    $"{inboxItemId:N}.incoming.cbz"),
                Size: incomingManifest.SourceLength,
                LastWriteTimeUtc: now,
                Sha256: incomingManifest.SourceSha256,
                TargetFilename: oldAsset.RelativePath,
                MetadataVersion: 0),
            [match],
            cancellationToken);
        await cases.ChooseAsync(
            conflict.Id,
            ConflictResolution.Replace,
            matchId,
            cancellationToken);
        return (await cases.LoadAsync(
            conflict.Id,
            cancellationToken))!;
    }

    private static ComicArchiveManifest CreateManifest(
        IReadOnlyList<string> entryNames,
        string sourceHash = ComicHash,
        long sourceLength = 4096)
    {
        ComicPageManifest[] pages = entryNames
            .Select((entryName, sourceOrder) => new ComicPageManifest(
                ComicPageIdentity.Create(
                    sourceHash,
                    sourceOrder * 2 + 1,
                    entryName),
                sourceOrder * 2 + 1,
                sourceOrder,
                entryName,
                ComicImageFormat.Png,
                Length: 1000 + sourceOrder,
                CompressedLength: 500 + sourceOrder,
                Crc32: (uint)(sourceOrder + 1),
                Width: 1200,
                Height: 1800))
            .ToArray();
        return new ComicArchiveManifest(sourceHash, sourceLength, pages);
    }

    private static async Task<ComicFixture> SeedComicAsync(
        TestMediaDatabase database,
        string filename,
        IReadOnlyList<string> entryNames,
        CancellationToken cancellationToken,
        IReadOnlyList<Guid>? pageIds = null,
        bool addBookmark = false)
    {
        Guid assetId = await database.SeedFormalAssetAsync(
            filename,
            displayName: filename,
            metadataVersion: 0,
            mediaKind: MediaKind.Comic,
            relativePath: filename);
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-10-25T22:00:00Z");
        ComicArchiveManifest defaultManifest =
            CreateManifest(entryNames);
        Guid[] resolvedPageIds = (
            pageIds ?? defaultManifest.Pages
                .Select(page => page.PageId)
                .ToArray()
        ).ToArray();
        if (resolvedPageIds.Length != entryNames.Count)
        {
            throw new ArgumentException(
                "Each page requires one stable id.",
                nameof(pageIds));
        }

        Guid sourceVersionId = Guid.NewGuid();
        var volume = new ComicVolumeRow
        {
            AssetId = assetId,
            VolumeState = "active",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var sourceVersion = new ComicSourceVersionRow
        {
            Id = sourceVersionId,
            ComicAssetId = assetId,
            ComicVolume = volume,
            SourceSha256 = ComicHash,
            SourceLength = 4096,
            ManifestVersion = 1,
            OrderVersion = 0,
            HistoryVersion = 0,
            CreatedAtUtc = now
        };
        ComicPageRow[] pages = entryNames
            .Select((entryName, index) => new ComicPageRow
            {
                Id = resolvedPageIds[index],
                SourceVersionId = sourceVersionId,
                SourceVersion = sourceVersion,
                EntryIndex = checked(index * 2 + 1),
                EntryName = entryName,
                SourceOrder = index,
                DisplayOrder = index,
                ImageFormat = "png",
                Length = 1000 + index,
                CompressedLength = 500 + index,
                Crc32 = (uint)(index + 1),
                Width = 1200,
                Height = 1800,
                ContentSha256 = PageContentHash
            })
            .ToArray();
        sourceVersion.Pages.Clear();
        foreach (ComicPageRow page in pages)
        {
            sourceVersion.Pages.Add(page);
        }
        var snapshot = new ComicOrderSnapshotRow
        {
            Id = Guid.NewGuid(),
            SourceVersionId = sourceVersionId,
            SourceVersion = sourceVersion,
            Sequence = 0,
            DisplayPageIdsJson = JsonSerializer.Serialize(resolvedPageIds),
            OrderKind = "natural",
            CreatedAtUtc = now
        };
        sourceVersion.OrderSnapshots.Add(snapshot);
        sourceVersion.Progress = new ComicReadingProgressRow
        {
            SourceVersionId = sourceVersionId,
            SourceVersion = sourceVersion,
            CurrentPageId = resolvedPageIds[0],
            CurrentPage = pages[0],
            PageOffset = 0.25,
            IsCompleted = false,
            ProgressVersion = 0,
            UpdatedAtUtc = now
        };
        ComicBookmarkRow? bookmark = addBookmark
            ? new ComicBookmarkRow
            {
                Id = Guid.NewGuid(),
                SourceVersionId = sourceVersionId,
                SourceVersion = sourceVersion,
                PageId = resolvedPageIds[0],
                Page = pages[0],
                PageOffset = 0.25,
                Label = "bookmark",
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            }
            : null;
        if (bookmark is not null)
        {
            sourceVersion.Bookmarks.Add(bookmark);
        }

        await using MediaDesktopDbContext context =
            await database.CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        context.ComicVolumes.Add(volume);
        await context.SaveChangesAsync(cancellationToken);
        context.ComicSourceVersions.Add(sourceVersion);
        context.ComicPages.AddRange(pages);
        context.ComicOrderSnapshots.Add(snapshot);
        context.ComicReadingProgress.Add(sourceVersion.Progress);
        if (bookmark is not null)
        {
            context.ComicBookmarks.Add(bookmark);
        }
        await context.SaveChangesAsync(cancellationToken);
        sourceVersion.CurrentOrderSnapshotId = snapshot.Id;
        await context.SaveChangesAsync(cancellationToken);
        volume.ActiveSourceVersionId = sourceVersionId;
        volume.ActiveSourceVersion = sourceVersion;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ComicFixture(
            assetId,
            sourceVersionId,
            resolvedPageIds);
    }

    private static async Task CopyDatabaseAsync(
        string sourcePath,
        string targetPath,
        CancellationToken cancellationToken)
    {
        await using var source = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = sourcePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
        await using var target = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = targetPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString());
        await source.OpenAsync(cancellationToken);
        await target.OpenAsync(cancellationToken);
        source.BackupDatabase(target);
    }

    private sealed record ComicFixture(
        Guid AssetId,
        Guid SourceVersionId,
        IReadOnlyList<Guid> PageIds);

    private sealed record ComicReplacement(
        Guid AssetId,
        Guid InboxItemId,
        IngestOperationRecord Operation,
        EfIngestStore Store);

    private sealed class FixedProbe(
        LibraryAssetAvailability availability) : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
            string libraryDirectory,
            IReadOnlyList<string> relativePaths,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<LibraryAssetAvailability>>(
                relativePaths
                    .Select(_ => availability)
                    .ToArray());
    }

    private sealed class FixedArchiveReader(
        ComicArchiveManifest manifest) : ICbzArchiveReader
    {
        public string? IndexedPath { get; private set; }

        public string? ExpectedSha256 { get; private set; }

        public long? ExpectedLength { get; private set; }

        public Task<ComicArchiveManifest> IndexAsync(
            string fullPath,
            string expectedSourceSha256,
            long expectedLength,
            CancellationToken cancellationToken)
        {
            IndexedPath = fullPath;
            ExpectedSha256 = expectedSourceSha256;
            ExpectedLength = expectedLength;
            return Task.FromResult(manifest);
        }

        public Task<IComicPageSession> OpenAsync(
            string fullPath,
            ComicArchiveManifest expectedManifest,
            CancellationToken cancellationToken) =>
            Task.FromException<IComicPageSession>(
                new NotSupportedException());
    }
}
