using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Security.Cryptography;
using System.Text.Json;
using System.Security.Principal;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookReaderBookmarkServicePersistenceTests
{
    private const string PreviousMigration =
        "20261124234003_D2LibraryMissingReassociationPersistence";
    private const string CascadeBookmarkMigration =
        "20261130154547_P3CEBookBookmarks";
    private const string ReadingProgressMigration =
        "20261130180000_P3CEBookReadingProgress";

    [Fact]
    public async Task Previous_schema_upgrades_and_bookmarks_survive_backup_boundary()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync(PreviousMigration);
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);

        await using (MediaDesktopDbContext context =
                     await fixture.WritableFactory.CreateDbContextAsync(
                         TestContext.Current.CancellationToken))
        {
            Assert.DoesNotContain(
                await context.Database
                    .SqlQueryRaw<string>(
                        "SELECT name AS Value FROM sqlite_master WHERE type = 'table'")
                    .ToListAsync(
                        TestContext.Current.CancellationToken),
                item => item == "ebook_bookmarks");
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        EBookReaderBookmarkAddResult added = await store.AddAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            3,
            10,
            "Page four",
            TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderBookmarkAddStatus.Added, added.Status);
        Assert.NotNull(added.Bookmark);

        (UserDataBackupInspection backup,
            UserDataRestorePreview restore) =
            await fixture.CreateRestoreAsync(
                TestContext.Current.CancellationToken);
        Assert.Contains(
            "ebook_bookmarks",
            backup.Database.TableNames);
        Assert.Contains(
            backup.Database.AppliedMigrations,
            item => item.EndsWith(
                "_P3CEBookBookmarks",
                StringComparison.Ordinal));

        var targetFactory = SqliteFixture.CreateFactory(
            restore.StagedDatabasePath);
        var reopenedStore = new EfEBookReaderBookmarkStore(targetFactory);
        IReadOnlyList<EBookReaderBookmark> rows =
            await reopenedStore.ListAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken);
        EBookReaderBookmark bookmark = Assert.Single(rows);
        Assert.Equal(3, bookmark.PositionIndex0);
        Assert.Equal(10, bookmark.PositionCount);
        Assert.Equal("Page four", bookmark.Label);
        Assert.Equal(
            EBookReaderBookmarkDeleteStatus.Deleted,
            (await reopenedStore.DeleteWithSelectionAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                bookmark.Id,
                bookmark.PositionIndex0,
                bookmark.PositionCount,
                bookmark.Selection,
                bookmark.Label,
                TestContext.Current.CancellationToken)).Status);
        Assert.Empty(await reopenedStore.ListAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Single(await store.ListAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Conditional_delete_rejects_label_position_and_selection_drift()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddEpubAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        const string chapterText =
            "Prefix. repeat this exact phrase. suffix.";
        int start = chapterText.IndexOf(
            "repeat this exact phrase",
            StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            chapterText,
            start,
            "repeat this exact phrase".Length,
            out EBookReaderBookmarkSelection? selection));
        Assert.NotNull(selection);

        var store = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        EBookReaderBookmarkAddResult added =
            await store.AddSelectionAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                2,
                12,
                "Selected phrase",
                selection,
                TestContext.Current.CancellationToken);
        EBookReaderBookmark expected = Assert.IsType<
            EBookReaderBookmark>(added.Bookmark);

        Assert.Equal(
            EBookReaderBookmarkDeleteStatus.Conflict,
            (await store.DeleteWithSelectionAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                expected.Id,
                expected.PositionIndex0,
                expected.PositionCount,
                expected.Selection,
                "Different label",
                TestContext.Current.CancellationToken)).Status);
        Assert.Equal(
            EBookReaderBookmarkDeleteStatus.Conflict,
            (await store.DeleteWithSelectionAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                expected.Id,
                expected.PositionIndex0 + 1,
                expected.PositionCount,
                expected.Selection,
                expected.Label,
                TestContext.Current.CancellationToken)).Status);
        Assert.Equal(
            EBookReaderBookmarkDeleteStatus.Conflict,
            (await store.DeleteWithSelectionAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                expected.Id,
                expected.PositionIndex0,
                expected.PositionCount,
                expected.Selection! with
                {
                    Digest = new string('0', 64)
                },
                expected.Label,
                TestContext.Current.CancellationToken)).Status);

        EBookReaderBookmark unchanged = Assert.Single(
            await store.ListAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                TestContext.Current.CancellationToken));
        Assert.Equal(expected.Label, unchanged.Label);
        Assert.Equal(expected.PositionIndex0, unchanged.PositionIndex0);
        Assert.Equal(expected.Selection, unchanged.Selection);

        Assert.Equal(
            EBookReaderBookmarkDeleteStatus.Deleted,
            (await store.DeleteWithSelectionAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                expected.Id,
                expected.PositionIndex0,
                expected.PositionCount,
                expected.Selection,
                expected.Label,
                TestContext.Current.CancellationToken)).Status);
        Assert.Empty(await store.ListAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Selection_bookmark_survives_old_schema_upgrade_and_backup_boundary()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync(ReadingProgressMigration);
        Guid pdfAssetId = Guid.NewGuid();
        Guid epubAssetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            pdfAssetId,
            TestContext.Current.CancellationToken);
        await fixture.AddLegacyBookmarkRowRawAsync(
            pdfAssetId,
            "Legacy chapter bookmark",
            DateTimeOffset.Parse("2026-12-02T10:00:00Z"),
            TestContext.Current.CancellationToken);
        await using (MediaDesktopDbContext context =
                     await fixture.WritableFactory.CreateDbContextAsync(
                         TestContext.Current.CancellationToken))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        await fixture.AddEpubAssetAsync(
            epubAssetId,
            TestContext.Current.CancellationToken);
        const string chapterText =
            "Selection context: repeat this exact phrase. repeat this exact phrase.";
        int second = chapterText.LastIndexOf(
            "repeat this exact phrase",
            StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            chapterText,
            second,
            "repeat this exact phrase".Length,
            out EBookReaderBookmarkSelection? selection));
        Assert.NotNull(selection);

        var store = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        EBookReaderBookmarkAddResult added =
            await store.AddSelectionAsync(
                epubAssetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                2,
                12,
                "Selection",
                selection,
                TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderBookmarkAddStatus.Added, added.Status);
        EBookReaderBookmark saved =
            Assert.IsType<EBookReaderBookmark>(added.Bookmark);
        Assert.Equal(selection, saved.Selection);

        EBookReaderBookmarkRenameResult renamed =
            await store.RenameWithSelectionAsync(
                epubAssetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                saved.Id,
                saved.PositionIndex0,
                saved.PositionCount,
                saved.Selection,
                saved.Label,
                "Selection renamed",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderBookmarkRenameStatus.Renamed,
            renamed.Status);
        Assert.Equal(
            selection,
            renamed.Bookmark?.Selection);

        EBookReaderBookmark chapterBookmark = Assert.Single(
            await store.ListAsync(
                pdfAssetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
        Assert.Null(chapterBookmark.Selection);

        (UserDataBackupInspection backup,
            UserDataRestorePreview restore) =
            await fixture.CreateRestoreAsync(
                TestContext.Current.CancellationToken);
        Assert.Contains(
            backup.Database.AppliedMigrations,
            item => item.EndsWith(
                "_P3CEBookSelectionBookmarks",
                StringComparison.Ordinal));

        var targetFactory = SqliteFixture.CreateFactory(
            restore.StagedDatabasePath);
        var reopenedStore = new EfEBookReaderBookmarkStore(targetFactory);
        EBookReaderBookmark restored = Assert.Single(
            await reopenedStore.ListAsync(
                epubAssetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                TestContext.Current.CancellationToken));
        Assert.Equal(selection, restored.Selection);
        Assert.Equal("Selection renamed", restored.Label);

        Assert.Equal(
            EBookReaderBookmarkDeleteStatus.Deleted,
            (await reopenedStore.DeleteWithSelectionAsync(
                epubAssetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                restored.Id,
                restored.PositionIndex0,
                restored.PositionCount,
                restored.Selection,
                restored.Label,
                TestContext.Current.CancellationToken)).Status);
        Assert.Single(await store.ListAsync(
            epubAssetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rename_updates_only_label_and_preserves_row_identity_and_order()
    {
        await using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        var firstStore = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        EBookReaderBookmarkAddResult first = await firstStore.AddAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            2,
            10,
            "First",
            TestContext.Current.CancellationToken);
        EBookReaderBookmarkAddResult second = await firstStore.AddAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            7,
            10,
            "Second",
            TestContext.Current.CancellationToken);
        Assert.NotNull(first.Bookmark);
        Assert.NotNull(second.Bookmark);

        EBookReaderBookmarkRenameResult renamed =
            await firstStore.RenameAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                first.Bookmark.Id,
                first.Bookmark.PositionIndex0,
                first.Bookmark.PositionCount,
                first.Bookmark.Label,
                "  First renamed  ",
                TestContext.Current.CancellationToken);

        Assert.Equal(
            EBookReaderBookmarkRenameStatus.Renamed,
            renamed.Status);
        EBookReaderBookmark renamedBookmark =
            Assert.IsType<EBookReaderBookmark>(renamed.Bookmark);
        Assert.Equal(first.Bookmark.Id, renamedBookmark.Id);
        Assert.Equal(
            first.Bookmark.PositionIndex0,
            renamedBookmark.PositionIndex0);
        Assert.Equal(
            first.Bookmark.PositionCount,
            renamedBookmark.PositionCount);
        Assert.Equal(
            first.Bookmark.CreatedAtUtc,
            renamedBookmark.CreatedAtUtc);
        Assert.Equal("First renamed", renamedBookmark.Label);

        IReadOnlyList<EBookReaderBookmark> rows =
            await firstStore.ListAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            new[] { first.Bookmark.Id, second.Bookmark.Id },
            rows.Select(item => item.Id));
        Assert.Equal(
            new[] { "First renamed", "Second" },
            rows.Select(item => item.Label));

        var reopenedStore = new EfEBookReaderBookmarkStore(
            SqliteFixture.CreateFactory(fixture.DatabasePath));
        IReadOnlyList<EBookReaderBookmark> reopened =
            await reopenedStore.ListAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            renamedBookmark,
            reopened.Single(item =>
                item.Id == renamedBookmark.Id));
    }

    [Fact]
    public async Task Rename_uses_old_label_and_selection_cas_across_stores()
    {
        await using SqliteFixture fixture = await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        var firstStore = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        var secondStore = new EfEBookReaderBookmarkStore(
            SqliteFixture.CreateFactory(fixture.DatabasePath));
        EBookReaderBookmarkAddResult added = await firstStore.AddAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            4,
            12,
            "Original",
            TestContext.Current.CancellationToken);
        EBookReaderBookmark original =
            Assert.IsType<EBookReaderBookmark>(added.Bookmark);

        EBookReaderBookmarkRenameResult firstRename =
            await firstStore.RenameAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                original.Id,
                original.PositionIndex0,
                original.PositionCount,
                original.Label,
                "First writer",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderBookmarkRenameStatus.Renamed,
            firstRename.Status);

        EBookReaderBookmarkRenameResult staleRename =
            await secondStore.RenameAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                original.Id,
                original.PositionIndex0,
                original.PositionCount,
                original.Label,
                "Stale writer",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderBookmarkRenameStatus.Conflict,
            staleRename.Status);
        Assert.Null(staleRename.Bookmark);

        EBookReaderBookmarkRenameResult unchanged =
            await firstStore.RenameAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                original.Id,
                original.PositionIndex0,
                original.PositionCount,
                "First writer",
                "First writer",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderBookmarkRenameStatus.Unchanged,
            unchanged.Status);

        EBookReaderBookmark final = Assert.Single(
            await secondStore.ListAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
        Assert.Equal(original.Id, final.Id);
        Assert.Equal(original.PositionIndex0, final.PositionIndex0);
        Assert.Equal(original.PositionCount, final.PositionCount);
        Assert.Equal(original.CreatedAtUtc, final.CreatedAtUtc);
        Assert.Equal("First writer", final.Label);

        await fixture.SetLifecycleAsync(
            assetId,
            LibraryLifecycleState.Archived,
            TestContext.Current.CancellationToken);
        EBookReaderBookmarkRenameResult archived =
            await firstStore.RenameAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                original.Id,
                original.PositionIndex0,
                original.PositionCount,
                "First writer",
                "Should not apply",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderBookmarkRenameStatus.Unavailable,
            archived.Status);
        await using MediaDesktopDbContext verify =
            await fixture.WritableFactory.CreateDbContextAsync(
                TestContext.Current.CancellationToken);
        Assert.Equal(
            "First writer",
            await verify.EBookBookmarks
                .Where(item => item.Id == original.Id)
                .Select(item => item.Label)
                .SingleAsync(
                    TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cascade_schema_upgrades_to_restrict_and_still_removes_explicitly()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync(CascadeBookmarkMigration);
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        await fixture.AddLegacyBookmarkRowRawAsync(
            assetId,
            "Upgrade bookmark",
            DateTimeOffset.Parse("2026-11-30T12:00:00Z"),
            TestContext.Current.CancellationToken);
        var store = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);

        await using (MediaDesktopDbContext context =
                     await fixture.WritableFactory.CreateDbContextAsync(
                         TestContext.Current.CancellationToken))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            "RESTRICT",
            await fixture.ForeignKeyDeleteActionAsync(
                "ebook_bookmarks",
                TestContext.Current.CancellationToken));
        Assert.Single(await store.ListAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));

        await using (MediaDesktopDbContext context =
                     await fixture.WritableFactory.CreateDbContextAsync(
                         TestContext.Current.CancellationToken))
        {
            MediaAssetRow asset = await context.MediaAssets.SingleAsync(
                item => item.Id == assetId,
                TestContext.Current.CancellationToken);
            context.MediaAssets.Remove(asset);
            await Assert.ThrowsAnyAsync<Exception>(
                () => context.SaveChangesAsync(
                    TestContext.Current.CancellationToken));
        }
        Assert.True(await fixture.AssetExistsAsync(
            assetId,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            1,
            await fixture.CountBookmarksAsync(
                TestContext.Current.CancellationToken));

        string libraryDirectory =
            await fixture.SeedLibrarySettingsAsync(
                TestContext.Current.CancellationToken);
        var removalStore = new EfLibraryMissingRecordStore(
            fixture.WritableFactory,
            new SqliteFixture.ConfirmedMissingProbe());
        LibraryRemoveMissingResult removed =
            await removalStore.RemoveAsync(
                new LibraryRemoveMissingRequest(
                    assetId,
                    ExpectedMetadataVersion: 1,
                    ExpectedLifecycleVersion: 1,
                    ExpectedLibraryDirectory: libraryDirectory,
                    ExpectedRelativePath: "book.pdf"),
                TestContext.Current.CancellationToken);

        Assert.True(removed.Succeeded, removed.ErrorCode);
        Assert.False(await fixture.AssetExistsAsync(
            assetId,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            0,
            await fixture.CountBookmarksAsync(
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Space_store_isolated_add_delete_and_hard_removal_are_bounded()
    {
        await using SqliteFixture first =
            await SqliteFixture.CreateAsync();
        await using SqliteFixture second =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await first.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        await second.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        var firstStore = new EfEBookReaderBookmarkStore(
            first.WritableFactory);
        var secondStore = new EfEBookReaderBookmarkStore(
            second.WritableFactory);
        var firstProgressStore = new EfEBookReaderProgressStore(
            first.WritableFactory);
        var secondProgressStore = new EfEBookReaderProgressStore(
            second.WritableFactory);

        EBookReaderBookmarkAddResult added = await firstStore.AddAsync(
            assetId,
            first.SourceLength,
            first.SourceSha256,
            EBookFormat.Pdf,
            2,
            5,
            "Third page",
            TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderBookmarkAddStatus.Added, added.Status);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await firstProgressStore.SaveAsync(
                assetId,
                first.SourceLength,
                first.SourceSha256,
                EBookFormat.Pdf,
                2,
                5,
                TestContext.Current.CancellationToken)).Status);
        Assert.Single(await firstStore.ListAsync(
            assetId,
            first.SourceLength,
            first.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            2,
            Assert.IsType<EBookReaderProgress>(
                await firstProgressStore.GetAsync(
                    assetId,
                    first.SourceLength,
                    first.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
        Assert.Null(await secondProgressStore.GetAsync(
            assetId,
            second.SourceLength,
            second.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Empty(await secondStore.ListAsync(
            assetId,
            second.SourceLength,
            second.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));

        await first.SetLifecycleAsync(
            assetId,
            LibraryLifecycleState.Archived,
            TestContext.Current.CancellationToken);
        Assert.Empty(await firstStore.ListAsync(
            assetId,
            first.SourceLength,
            first.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        EBookReaderBookmarkAddResult archivedAdd =
            await firstStore.AddAsync(
                assetId,
                first.SourceLength,
                first.SourceSha256,
                EBookFormat.Pdf,
                0,
                5,
                "Archived",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderBookmarkAddStatus.Unavailable,
            archivedAdd.Status);
        Assert.Equal(
            1,
            await first.CountBookmarksAsync(
                TestContext.Current.CancellationToken));

        await first.SetLifecycleAsync(
            assetId,
            LibraryLifecycleState.Active,
            TestContext.Current.CancellationToken);
        string libraryDirectory =
            await first.SeedLibrarySettingsAsync(
                TestContext.Current.CancellationToken);
        await first.InstallBookmarkCascadeGuardAsync(
            TestContext.Current.CancellationToken);
        var removalStore = new EfLibraryMissingRecordStore(
            first.WritableFactory,
            new SqliteFixture.ConfirmedMissingProbe());
        LibraryRemoveMissingResult removal =
            await removalStore.RemoveAsync(
                new LibraryRemoveMissingRequest(
                    assetId,
                    ExpectedMetadataVersion: 1,
                    ExpectedLifecycleVersion: 3,
                    ExpectedLibraryDirectory: libraryDirectory,
                    ExpectedRelativePath: "book.pdf"),
                TestContext.Current.CancellationToken);
        Assert.True(removal.Succeeded, removal.ErrorCode);
        Assert.Empty(await firstStore.ListAsync(
            assetId,
            first.SourceLength,
            first.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            0,
            await first.CountBookmarksAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(
            0,
            await first.CountProgressAsync(
                TestContext.Current.CancellationToken));
        Assert.False(
            await first.AssetExistsAsync(
                assetId,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task List_orders_by_utc_ticks_across_source_offsets()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        await fixture.AddBookmarkRowAsync(
            assetId,
            "Later",
            DateTimeOffset.Parse("2026-11-30T13:00:00+02:00"),
            TestContext.Current.CancellationToken);
        await fixture.AddBookmarkRowAsync(
            assetId,
            "Earlier",
            DateTimeOffset.Parse("2026-11-30T10:00:00+00:00"),
            TestContext.Current.CancellationToken);
        var store = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);

        IReadOnlyList<EBookReaderBookmark> rows =
            await store.ListAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { "Earlier", "Later" },
            rows.Select(item => item.Label));
    }

    [Fact]
    public async Task Progress_round_trips_across_independent_contexts_without_read_writes()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        var firstStore = new EfEBookReaderProgressStore(
            fixture.WritableFactory);

        EBookReaderProgressSaveResult saved = await firstStore.SaveAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            4,
            10,
            TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderProgressSaveStatus.Saved, saved.Status);

        SqliteFixture.ProgressRowSnapshot before =
            Assert.IsType<SqliteFixture.ProgressRowSnapshot>(
            await fixture.ProgressRowSnapshotAsync(
                TestContext.Current.CancellationToken));
        var secondStore = new EfEBookReaderProgressStore(
            SqliteFixture.CreateFactory(fixture.DatabasePath));
        EBookReaderProgress reopened = Assert.IsType<EBookReaderProgress>(
            await secondStore.GetAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
        Assert.Equal(4, reopened.PositionIndex0);
        Assert.Equal(10, reopened.PositionCount);
        Assert.IsType<EBookReaderProgress>(await secondStore.GetAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        SqliteFixture.ProgressRowSnapshot afterReads =
            Assert.IsType<SqliteFixture.ProgressRowSnapshot>(
            await fixture.ProgressRowSnapshotAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(before, afterReads);

        EBookReaderProgressSaveResult unchanged =
            await secondStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                4,
                10,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Unchanged,
            unchanged.Status);
        Assert.Equal(
            before,
            Assert.IsType<SqliteFixture.ProgressRowSnapshot>(
                await fixture.ProgressRowSnapshotAsync(
                    TestContext.Current.CancellationToken)));

        EBookReaderProgressSaveResult changed = await secondStore.SaveAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            7,
            10,
            TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderProgressSaveStatus.Saved, changed.Status);
        SqliteFixture.ProgressRowSnapshot afterChange =
            Assert.IsType<SqliteFixture.ProgressRowSnapshot>(
            await fixture.ProgressRowSnapshotAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(before.Id, afterChange.Id);
        Assert.Equal(7, afterChange.PositionIndex0);
        Assert.Equal(10, afterChange.PositionCount);

        Assert.Null(await secondStore.GetAsync(
            assetId,
            fixture.SourceLength,
            new string('B', 64),
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Null(await secondStore.GetAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            EBookReaderProgressSaveStatus.Unavailable,
            (await secondStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                new string('B', 64),
                EBookFormat.Pdf,
                8,
                10,
                TestContext.Current.CancellationToken)).Status);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Unavailable,
            (await secondStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                0,
                0,
                TestContext.Current.CancellationToken)).Status);

        await fixture.SetLifecycleAsync(
            assetId,
            LibraryLifecycleState.Archived,
            TestContext.Current.CancellationToken);
        Assert.Null(await secondStore.GetAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            EBookReaderProgressSaveStatus.Unavailable,
            (await secondStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                8,
                10,
                TestContext.Current.CancellationToken)).Status);
        Assert.Equal(
            1,
            await fixture.CountProgressAsync(
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Progress_schema_upgrades_an_existing_database_and_starts_empty()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync(CascadeBookmarkMigration);
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);

        await using (MediaDesktopDbContext context =
                     await fixture.WritableFactory.CreateDbContextAsync(
                         TestContext.Current.CancellationToken))
        {
            Assert.DoesNotContain(
                await context.Database
                    .SqlQueryRaw<string>(
                        "SELECT name AS Value FROM sqlite_master WHERE type = 'table'")
                    .ToListAsync(
                        TestContext.Current.CancellationToken),
                item => item == "ebook_reading_progress");
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfEBookReaderProgressStore(
            fixture.WritableFactory);
        Assert.Null(await store.GetAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            "RESTRICT",
            await fixture.ForeignKeyDeleteActionAsync(
                "ebook_reading_progress",
                TestContext.Current.CancellationToken));
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await store.SaveAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                2,
                5,
                TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Progress_backup_target_and_source_remain_independent()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        var sourceStore = new EfEBookReaderProgressStore(
            fixture.WritableFactory);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await sourceStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                3,
                10,
                TestContext.Current.CancellationToken)).Status);

        (UserDataBackupInspection backup,
            UserDataRestorePreview restore) =
            await fixture.CreateRestoreAsync(
                TestContext.Current.CancellationToken);
        Assert.Contains(
            "ebook_reading_progress",
            backup.Database.TableNames);
        Assert.Contains(
            backup.Database.AppliedMigrations,
            item => item.EndsWith(
                "_P3CEBookReadingProgress",
                StringComparison.Ordinal));

        var targetStore = new EfEBookReaderProgressStore(
            SqliteFixture.CreateFactory(
                restore.StagedDatabasePath));
        Assert.Equal(
            3,
            Assert.IsType<EBookReaderProgress>(
                await targetStore.GetAsync(
                    assetId,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await targetStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                6,
                10,
                TestContext.Current.CancellationToken)).Status);
        Assert.Equal(
            6,
            Assert.IsType<EBookReaderProgress>(
                await targetStore.GetAsync(
                    assetId,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
        Assert.Equal(
            3,
            Assert.IsType<EBookReaderProgress>(
                await sourceStore.GetAsync(
                    assetId,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
    }

    [Fact]
    public async Task Production_lifecycle_archive_remove_and_restore_preserve_bookmarks()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        string sourceSha256 =
            await fixture.MaterializeAssetContentAsync(
                TestContext.Current.CancellationToken);
        string libraryDirectory =
            await fixture.SeedLibrarySettingsAsync(
                TestContext.Current.CancellationToken);
        var bookmarkStore = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        var progressStore = new EfEBookReaderProgressStore(
            fixture.WritableFactory);
        EBookReaderBookmarkAddResult added =
            await bookmarkStore.AddAsync(
                assetId,
                fixture.SourceLength,
                sourceSha256,
                EBookFormat.Pdf,
                2,
                10,
                "Lifecycle bookmark",
                TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderBookmarkAddStatus.Added, added.Status);
        EBookReaderProgressSaveResult progressSaved =
            await progressStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                sourceSha256,
                EBookFormat.Pdf,
                2,
                10,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            progressSaved.Status);

        var scope = new LibraryLifecycleHostScope(
            SpaceIdentityState.Assigned,
            new SpaceId(Guid.NewGuid()),
            Guid.NewGuid());
        var grants = new SqliteFixture.LifecycleGrantFactory(
            fixture.DatabasePath,
            fixture.SourceRoot,
            libraryDirectory,
            scope);
        var store = new EfLibraryLifecycleStore(
            grants,
            fixture.WritableFactory,
            new DirectoryComicSourceReader(),
            new SqliteFixture.ReadyLaunchAdmissionGate());
        var service = new LibraryLifecycleService(store);

        async Task<long> TransitionAsync(
            LibraryLifecycleAction action,
            LibraryLifecycleState expectedState,
            long expectedLifecycleVersion)
        {
            LibraryLifecycleResult preview =
                await service.PreviewAsync(
                    new LibraryLifecycleRequest(
                        scope,
                        Guid.NewGuid(),
                        assetId,
                        action,
                        ExpectedMetadataVersion: 1,
                        expectedLifecycleVersion),
                    TestContext.Current.CancellationToken);
            Assert.Equal(LibraryLifecycleStatus.Ready, preview.Status);
            Assert.NotNull(preview.Preview);
            Assert.Equal(
                expectedState,
                preview.Preview.FromState);
            LibraryLifecycleResult committed =
                await service.CommitAsync(
                    preview.Preview,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                LibraryLifecycleStatus.Committed,
                committed.Status);
            return committed.Operation!.ResultBinding.LifecycleVersion;
        }

        long version = await TransitionAsync(
            LibraryLifecycleAction.Archive,
            LibraryLifecycleState.Active,
            1);
        Assert.Empty(await bookmarkStore.ListAsync(
            assetId,
            fixture.SourceLength,
            sourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            1,
            await fixture.CountBookmarksAsync(
                TestContext.Current.CancellationToken));
        Assert.Null(await progressStore.GetAsync(
            assetId,
            fixture.SourceLength,
            sourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            1,
            await fixture.CountProgressAsync(
                TestContext.Current.CancellationToken));

        version = await TransitionAsync(
            LibraryLifecycleAction.Restore,
            LibraryLifecycleState.Archived,
            version);
        Assert.Single(await bookmarkStore.ListAsync(
            assetId,
            fixture.SourceLength,
            sourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            2,
            Assert.IsType<EBookReaderProgress>(
                await progressStore.GetAsync(
                    assetId,
                    fixture.SourceLength,
                    sourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);

        version = await TransitionAsync(
            LibraryLifecycleAction.Remove,
            LibraryLifecycleState.Active,
            version);
        Assert.Empty(await bookmarkStore.ListAsync(
            assetId,
            fixture.SourceLength,
            sourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            1,
            await fixture.CountBookmarksAsync(
                TestContext.Current.CancellationToken));
        Assert.Null(await progressStore.GetAsync(
            assetId,
            fixture.SourceLength,
            sourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            1,
            await fixture.CountProgressAsync(
                TestContext.Current.CancellationToken));

        version = await TransitionAsync(
            LibraryLifecycleAction.Restore,
            LibraryLifecycleState.Removed,
            version);
        EBookReaderBookmark restored = Assert.Single(
            await bookmarkStore.ListAsync(
                assetId,
                fixture.SourceLength,
                sourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
        Assert.Equal(added.Bookmark!.Id, restored.Id);
        Assert.Equal("Lifecycle bookmark", restored.Label);
        Assert.Equal(
            2,
            Assert.IsType<EBookReaderProgress>(
                await progressStore.GetAsync(
                    assetId,
                    fixture.SourceLength,
                    sourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
        Assert.Equal(5, version);
    }

    [Fact]
    public async Task Production_restore_new_space_rebinds_bookmarks_to_fresh_space()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        await fixture.SeedLibrarySettingsAsync(
            TestContext.Current.CancellationToken);
        var sourceStore = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        var sourceProgressStore = new EfEBookReaderProgressStore(
            fixture.WritableFactory);
        EBookReaderBookmarkAddResult added =
            await sourceStore.AddAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                4,
                12,
                "Restored bookmark",
                TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderBookmarkAddStatus.Added, added.Status);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await sourceProgressStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                5,
                12,
                TestContext.Current.CancellationToken)).Status);
        (_, UserDataRestorePreview staged) =
            await fixture.CreateRestoreAsync(
                TestContext.Current.CancellationToken);

        string spacesParent =
            Path.Combine(fixture.Root, "managed-spaces");
        Directory.CreateDirectory(spacesParent);
        string namespaceDirectory =
            Path.Combine(fixture.Root, "managed-namespace");
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value
            ?? throw new InvalidOperationException(
                "test.windows_user_scope_required");
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(namespaceDirectory, sid),
            new Win32RootIdentityResolver(),
            Guid.NewGuid());
        var preparer = new UserDataRestoreNewSpacePreparer(coordinator);
        SpaceDescriptor template = new(
            new SpaceId(fixture.SourceSpaceId),
            "Restored bookmark space");

        UserDataRestorePreparedNewSpace prepared =
            await preparer.PrepareAsync(
                new UserDataRestoreNewSpaceRequest(
                    staged,
                    template,
                    spacesParent,
                    "restored-bookmarks",
                    UserDataRestoreNewSpaceCreationMode
                        .BootstrapNamespaceAndCreate),
                TestContext.Current.CancellationToken);
        UserDataRestoreAppliedNewSpace applied =
            await preparer.ApplyNewAsync(
                prepared,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            UserDataRestoreNewSpaceState.Applied,
            applied.State);
        Assert.NotEqual(fixture.SourceSpaceId, applied.SpaceId.Value);
        SpaceDescriptor targetDescriptor =
            SpaceDescriptorCodec.Deserialize(
                await File.ReadAllBytesAsync(
                    Path.Combine(
                        applied.DataRoot,
                        SpaceDescriptorContract.RelativeFileName),
                    TestContext.Current.CancellationToken));
        Assert.Equal(applied.SpaceId, targetDescriptor.SpaceId);

        var restoredStore = new EfEBookReaderBookmarkStore(
            SqliteFixture.CreateFactory(applied.DatabasePath));
        var restoredProgressStore = new EfEBookReaderProgressStore(
            SqliteFixture.CreateFactory(applied.DatabasePath));
        EBookReaderBookmark restored = Assert.Single(
            await restoredStore.ListAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
        Assert.Equal(added.Bookmark!.Id, restored.Id);
        Assert.Equal(4, restored.PositionIndex0);
        Assert.Equal(12, restored.PositionCount);
        Assert.Equal("Restored bookmark", restored.Label);
        EBookReaderProgress restoredProgress =
            Assert.IsType<EBookReaderProgress>(
                await restoredProgressStore.GetAsync(
                    assetId,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken));
        Assert.Equal(5, restoredProgress.PositionIndex0);
        Assert.Equal(12, restoredProgress.PositionCount);

        Assert.Equal(
            EBookReaderBookmarkDeleteStatus.Deleted,
            (await restoredStore.DeleteWithSelectionAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                restored.Id,
                restored.PositionIndex0,
                restored.PositionCount,
                restored.Selection,
                restored.Label,
                TestContext.Current.CancellationToken)).Status);
        Assert.Empty(await restoredStore.ListAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Single(await sourceStore.ListAsync(
            assetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await restoredProgressStore.SaveAsync(
                assetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                8,
                12,
                TestContext.Current.CancellationToken)).Status);
        Assert.Equal(
            8,
            Assert.IsType<EBookReaderProgress>(
                await restoredProgressStore.GetAsync(
                    assetId,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
        Assert.Equal(
            5,
            Assert.IsType<EBookReaderProgress>(
                await sourceProgressStore.GetAsync(
                    assetId,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
    }

    [Fact]
    public async Task Comic_progress_offset_and_bookmark_survive_production_backup_restore_to_new_space()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        string sourceLibrary = await fixture.SeedLibrarySettingsAsync(
            cancellationToken);
        Guid assetId = Guid.NewGuid();
        Guid sourceVersionId = Guid.NewGuid();
        Guid snapshotId = Guid.NewGuid();
        Guid bookmarkId = Guid.NewGuid();
        string sourceSha256 = fixture.SourceSha256;
        Guid[] pageIds = Enumerable.Range(0, 3)
            .Select(index => ComicPageIdentity.Create(
                sourceSha256,
                index,
                $"page-{index + 1}.png"))
            .ToArray();
        DateTimeOffset created =
            DateTimeOffset.Parse("2026-12-06T00:00:00Z");
        var asset = new MediaAssetRow
        {
            Id = assetId,
            MediaKind = MediaKind.Comic,
            ActualFilename = "restorable.cbz",
            RelativePath = "restorable.cbz",
            NormalizedRelativePath = "RESTORABLE.CBZ",
            DisplayName = "Restorable comic",
            Size = fixture.SourceLength,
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
            OrderVersion = 1,
            HistoryVersion = 1,
            CreatedAtUtc = created
        };
        for (int index = 0; index < pageIds.Length; index++)
        {
            version.Pages.Add(new ComicPageRow
            {
                Id = pageIds[index],
                SourceVersionId = sourceVersionId,
                SourceVersion = version,
                EntryIndex = index,
                EntryName = $"page-{index + 1}.png",
                SourceOrder = index,
                DisplayOrder = index,
                ImageFormat = "png",
                Length = 3,
                CompressedLength = 3,
                Crc32 = (uint)index + 1,
                ArchiveEntryIndex = index,
                ArchiveCompressedLength = 3,
                ArchiveCrc32 = (uint)index + 1,
                Width = 1,
                Height = 1
            });
        }
        var snapshot = new ComicOrderSnapshotRow
        {
            Id = snapshotId,
            SourceVersionId = sourceVersionId,
            SourceVersion = version,
            Sequence = 1,
            DisplayPageIdsJson = JsonSerializer.Serialize(pageIds),
            OrderKind = "natural",
            CreatedAtUtc = created
        };
        var progress = new ComicReadingProgressRow
        {
            SourceVersionId = sourceVersionId,
            SourceVersion = version,
            CurrentPageId = pageIds[1],
            CurrentPage = version.Pages.Single(
                page => page.Id == pageIds[1]),
            PageOffset = 0.72,
            IsCompleted = false,
            ProgressVersion = 1,
            UpdatedAtUtc = created
        };
        var bookmark = new ComicBookmarkRow
        {
            Id = bookmarkId,
            SourceVersionId = sourceVersionId,
            SourceVersion = version,
            PageId = pageIds[0],
            Page = version.Pages.Single(
                page => page.Id == pageIds[0]),
            PageOffset = 0.31,
            Label = "Restored comic bookmark",
            CreatedAtUtc = created,
            UpdatedAtUtc = created
        };
        version.OrderSnapshots.Add(snapshot);
        version.Progress = progress;
        version.Bookmarks.Add(bookmark);
        await using (MediaDesktopDbContext context =
                     await fixture.WritableFactory.CreateDbContextAsync(
                         cancellationToken))
        {
            context.MediaAssets.Add(asset);
            context.ComicVolumes.Add(volume);
            context.ComicSourceVersions.Add(version);
            context.ComicPages.AddRange(version.Pages);
            context.ComicOrderSnapshots.Add(snapshot);
            context.ComicReadingProgress.Add(progress);
            context.ComicBookmarks.Add(bookmark);
            await context.SaveChangesAsync(cancellationToken);
            volume.ActiveSourceVersionId = sourceVersionId;
            version.CurrentOrderSnapshotId = snapshotId;
            await context.SaveChangesAsync(cancellationToken);
        }

        var sourceStore = new EfComicReadingStore(
            fixture.WritableFactory,
            new ComicLibraryBinding(
                fixture.DatabasePath,
                sourceLibrary));
        ComicVolumeState source = Assert.IsType<ComicVolumeState>(
            await sourceStore.LoadAsync(
                assetId,
                cancellationToken));
        Assert.Equal(pageIds[1], source.Progress.CurrentPageId);
        Assert.Equal(0.72, source.Progress.PageOffset);
        ComicBookmark sourceBookmark = Assert.Single(source.Bookmarks);
        Assert.Equal(bookmarkId, sourceBookmark.Id);
        Assert.Equal(pageIds[0], sourceBookmark.PageId);
        Assert.Equal(0.31, sourceBookmark.PageOffset);

        string sourceHashBefore = Convert.ToHexString(
            SHA256.HashData(await File.ReadAllBytesAsync(
                fixture.DatabasePath,
                cancellationToken)));
        (UserDataBackupInspection backup,
            UserDataRestorePreview staged) =
            await fixture.CreateRestoreAsync(cancellationToken);
        Assert.Contains(
            "comic_reading_progress",
            backup.Database.TableNames);
        Assert.Contains(
            "comic_bookmarks",
            backup.Database.TableNames);

        string spacesParent =
            Path.Combine(fixture.Root, "comic-spaces");
        Directory.CreateDirectory(spacesParent);
        string namespaceDirectory =
            Path.Combine(fixture.Root, "comic-namespace");
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value
            ?? throw new InvalidOperationException(
                "test.windows_user_scope_required");
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(namespaceDirectory, sid),
            new Win32RootIdentityResolver(),
            Guid.NewGuid());
        var preparer = new UserDataRestoreNewSpacePreparer(coordinator);
        UserDataRestorePreparedNewSpace prepared =
            await preparer.PrepareAsync(
                new UserDataRestoreNewSpaceRequest(
                    staged,
                    new(
                        new SpaceId(fixture.SourceSpaceId),
                        "Restored comic source"),
                    spacesParent,
                    "comic-restored",
                    UserDataRestoreNewSpaceCreationMode
                        .BootstrapNamespaceAndCreate),
                cancellationToken);
        UserDataRestoreAppliedNewSpace applied =
            await preparer.ApplyNewAsync(
                prepared,
                cancellationToken);
        Assert.Equal(
            UserDataRestoreNewSpaceState.Applied,
            applied.State);
        Assert.NotEqual(fixture.SourceSpaceId, applied.SpaceId.Value);

        IDbContextFactory<MediaDesktopDbContext> restoredFactory =
            SqliteFixture.CreateFactory(applied.DatabasePath);
        string restoredLibrary;
        await using (MediaDesktopDbContext context =
                     await restoredFactory.CreateDbContextAsync(
                         cancellationToken))
        {
            restoredLibrary = await context.AppSettings
                .AsNoTracking()
                .Where(settings => settings.Id == 1)
                .Select(settings => settings.LibraryDirectory)
                .SingleAsync(cancellationToken);
        }
        var restoredStore = new EfComicReadingStore(
            restoredFactory,
            new ComicLibraryBinding(
                applied.DatabasePath,
                restoredLibrary));
        ComicVolumeState restored = Assert.IsType<ComicVolumeState>(
            await restoredStore.LoadAsync(
                assetId,
                cancellationToken));
        Assert.Equal(pageIds[1], restored.Progress.CurrentPageId);
        Assert.Equal(0.72, restored.Progress.PageOffset);
        ComicBookmark restoredBookmark = Assert.Single(
            restored.Bookmarks);
        Assert.Equal(bookmarkId, restoredBookmark.Id);
        Assert.Equal(pageIds[0], restoredBookmark.PageId);
        Assert.Equal(0.31, restoredBookmark.PageOffset);

        string sourceHashAfter = Convert.ToHexString(
            SHA256.HashData(await File.ReadAllBytesAsync(
                fixture.DatabasePath,
                cancellationToken)));
        Assert.Equal(sourceHashBefore, sourceHashAfter);
    }

    [Fact]
    public async Task Backup_restore_read_only_copy_keeps_same_name_books_and_reading_artifacts()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid firstPdf = Guid.NewGuid();
        Guid secondPdf = Guid.NewGuid();
        Guid epub = Guid.NewGuid();
        const string sameDisplayName = "Same visible book";
        await fixture.AddAssetAsync(
            firstPdf,
            TestContext.Current.CancellationToken,
            "first.pdf",
            sameDisplayName);
        await fixture.AddAssetAsync(
            secondPdf,
            TestContext.Current.CancellationToken,
            "second.pdf",
            sameDisplayName);
        await fixture.AddEpubAssetAsync(
            epub,
            TestContext.Current.CancellationToken,
            "third.epub",
            sameDisplayName);
        await fixture.SeedLibrarySettingsAsync(
            TestContext.Current.CancellationToken);

        var sourceBookmarks = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        var sourceProgress = new EfEBookReaderProgressStore(
            fixture.WritableFactory);
        EBookReaderBookmarkAddResult firstAdded =
            await sourceBookmarks.AddAsync(
                firstPdf,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                2,
                10,
                "First same-name bookmark",
                TestContext.Current.CancellationToken);
        EBookReaderBookmarkAddResult secondAdded =
            await sourceBookmarks.AddAsync(
                secondPdf,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                7,
                14,
                "Second same-name bookmark",
                TestContext.Current.CancellationToken);
        const string chapterText =
            "Before. repeat this exact phrase. After. repeat this exact phrase.";
        int secondSelection = chapterText.LastIndexOf(
            "repeat this exact phrase",
            StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            chapterText,
            secondSelection,
            "repeat this exact phrase".Length,
            out EBookReaderBookmarkSelection? selection));
        Assert.NotNull(selection);
        EBookReaderBookmarkAddResult selectionAdded =
            await sourceBookmarks.AddSelectionAsync(
                epub,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                3,
                12,
                "Selection same-name bookmark",
                selection!,
                TestContext.Current.CancellationToken);
        Assert.All(
            new[] { firstAdded, secondAdded, selectionAdded },
            result => Assert.Equal(
                EBookReaderBookmarkAddStatus.Added,
                result.Status));
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await sourceProgress.SaveAsync(
                firstPdf,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                3,
                10,
                TestContext.Current.CancellationToken)).Status);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await sourceProgress.SaveAsync(
                secondPdf,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                8,
                14,
                TestContext.Current.CancellationToken)).Status);
        Assert.Equal(
            EBookReaderProgressSaveStatus.Saved,
            (await sourceProgress.SaveAsync(
                epub,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                4,
                12,
                TestContext.Current.CancellationToken)).Status);

        string sourceHashBefore = Convert.ToHexString(
            SHA256.HashData(await File.ReadAllBytesAsync(
                fixture.DatabasePath,
                TestContext.Current.CancellationToken)));
        (UserDataBackupInspection backup,
            UserDataRestorePreview staged) =
            await fixture.CreateRestoreAsync(
                TestContext.Current.CancellationToken);
        Assert.Contains(
            "ebook_bookmarks",
            backup.Database.TableNames);
        Assert.Contains(
            "ebook_reading_progress",
            backup.Database.TableNames);
        Assert.Contains(
            backup.Database.AppliedMigrations,
            item => item.EndsWith(
                "_P3CEBookSelectionBookmarks",
                StringComparison.Ordinal));

        string spacesParent =
            Path.Combine(fixture.Root, "d1-managed-spaces");
        Directory.CreateDirectory(spacesParent);
        string namespaceDirectory =
            Path.Combine(fixture.Root, "d1-managed-namespace");
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value
            ?? throw new InvalidOperationException(
                "test.windows_user_scope_required");
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(namespaceDirectory, sid),
            new Win32RootIdentityResolver(),
            Guid.NewGuid());
        var preparer =
            new UserDataRestoreNewSpacePreparer(coordinator);
        UserDataRestorePreparedNewSpace prepared =
            await preparer.PrepareAsync(
                new UserDataRestoreNewSpaceRequest(
                    staged,
                    new(
                        new SpaceId(fixture.SourceSpaceId),
                        "D1 restored source"),
                    spacesParent,
                    "d1-restored",
                    UserDataRestoreNewSpaceCreationMode
                        .BootstrapNamespaceAndCreate),
                TestContext.Current.CancellationToken);
        UserDataRestoreAppliedNewSpace applied =
            await preparer.ApplyNewAsync(
                prepared,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            UserDataRestoreNewSpaceState.Applied,
            applied.State);
        Assert.NotEqual(fixture.SourceSpaceId, applied.SpaceId.Value);

        IDbContextFactory<MediaDesktopDbContext> readOnly =
            SqliteFixture.CreateReadOnlyFactory(
                applied.DatabasePath);
        var restoredBookmarks =
            new EfEBookReaderBookmarkStore(readOnly);
        var restoredProgress =
            new EfEBookReaderProgressStore(readOnly);
        EBookReaderBookmark firstRestored = Assert.Single(
            await restoredBookmarks.ListAsync(
                firstPdf,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
        EBookReaderBookmark secondRestored = Assert.Single(
            await restoredBookmarks.ListAsync(
                secondPdf,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
        EBookReaderBookmark selectionRestored = Assert.Single(
            await restoredBookmarks.ListAsync(
                epub,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Epub,
                TestContext.Current.CancellationToken));
        Assert.Equal(2, firstRestored.PositionIndex0);
        Assert.Equal(10, firstRestored.PositionCount);
        Assert.Equal(7, secondRestored.PositionIndex0);
        Assert.Equal(14, secondRestored.PositionCount);
        Assert.Equal(3, selectionRestored.PositionIndex0);
        Assert.Equal(12, selectionRestored.PositionCount);
        Assert.Equal(selection, selectionRestored.Selection);
        Assert.NotEqual(firstRestored.Id, secondRestored.Id);
        Assert.NotEqual(firstRestored.Id, selectionRestored.Id);

        Assert.Equal(
            3,
            Assert.IsType<EBookReaderProgress>(
                await restoredProgress.GetAsync(
                    firstPdf,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
        Assert.Equal(
            8,
            Assert.IsType<EBookReaderProgress>(
                await restoredProgress.GetAsync(
                    secondPdf,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);
        Assert.Equal(
            4,
            Assert.IsType<EBookReaderProgress>(
                await restoredProgress.GetAsync(
                    epub,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Epub,
                    TestContext.Current.CancellationToken))
                .PositionIndex0);

        string sourceHashAfter = Convert.ToHexString(
            SHA256.HashData(await File.ReadAllBytesAsync(
                fixture.DatabasePath,
                TestContext.Current.CancellationToken)));
        Assert.Equal(sourceHashBefore, sourceHashAfter);
    }

    [Fact]
    public async Task Independent_contexts_cannot_exceed_the_database_limit()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken);
        await fixture.AddBookmarkRowsAsync(
            assetId,
            EBookReaderLimits.MaximumBookmarksPerDocument - 1,
            TestContext.Current.CancellationToken);
        var firstStore = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);
        var secondStore = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);

        EBookReaderBookmarkAddResult[] results =
            await Task.WhenAll(
                firstStore.AddAsync(
                    assetId,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    1,
                    10,
                    "Concurrent first",
                    TestContext.Current.CancellationToken),
                secondStore.AddAsync(
                    assetId,
                    fixture.SourceLength,
                    fixture.SourceSha256,
                    EBookFormat.Pdf,
                    2,
                    10,
                    "Concurrent second",
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            1,
            results.Count(item =>
                item.Status == EBookReaderBookmarkAddStatus.Added));
        Assert.Equal(
            1,
            results.Count(item =>
                item.Status
                    == EBookReaderBookmarkAddStatus.LimitReached));
        Assert.Equal(
            EBookReaderLimits.MaximumBookmarksPerDocument,
            await fixture.CountBookmarksAsync(
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Search_spans_active_books_and_preserves_exact_bookmark_identity()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid firstAssetId = Guid.NewGuid();
        Guid secondAssetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            firstAssetId,
            TestContext.Current.CancellationToken,
            filename: "alpha.pdf",
            displayName: "Alpha Notebook");
        await fixture.AddAssetAsync(
            secondAssetId,
            TestContext.Current.CancellationToken,
            filename: "beta.pdf",
            displayName: "Beta Notebook");
        var store = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);

        EBookReaderBookmarkSearchResult empty =
            await store.SearchAsync(
                "shared",
                TestContext.Current.CancellationToken);
        Assert.Empty(empty.Hits);
        Assert.False(empty.Limited);
        Assert.False(empty.HasAvailableBookmarks);

        EBookReaderBookmark first = Assert.IsType<EBookReaderBookmark>(
            (await store.AddAsync(
                firstAssetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                3,
                10,
                "Shared marker",
                TestContext.Current.CancellationToken)).Bookmark);
        EBookReaderBookmark second = Assert.IsType<EBookReaderBookmark>(
            (await store.AddAsync(
                secondAssetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                7,
                10,
                "Shared marker",
                TestContext.Current.CancellationToken)).Bookmark);
        Assert.NotNull((await store.AddAsync(
            firstAssetId,
            fixture.SourceLength,
            fixture.SourceSha256,
            EBookFormat.Pdf,
            4,
            10,
            "100% complete",
            TestContext.Current.CancellationToken)).Bookmark);

        EBookReaderBookmarkSearchResult label =
            await store.SearchAsync(
                "Shared",
                TestContext.Current.CancellationToken);
        Assert.False(label.Limited);
        Assert.True(label.HasAvailableBookmarks);
        Assert.Equal(
            [firstAssetId, secondAssetId],
            label.Hits.Select(item => item.AssetId));
        Assert.Equal(
            [first.Id, second.Id],
            label.Hits.Select(item => item.Bookmark.Id));
        Assert.All(label.Hits, hit =>
        {
            Assert.False(hit.BookTitleMatch);
            Assert.True(hit.BookmarkLabelMatch);
            Assert.Equal(fixture.SourceLength, hit.SourceLength);
            Assert.Equal(fixture.SourceSha256, hit.SourceSha256);
        });
        EBookReaderBookmarkSearchHit exact =
            Assert.IsType<EBookReaderBookmarkSearchHit>(
                await store.FindExactAsync(
                    firstAssetId,
                    first.Id,
                    TestContext.Current.CancellationToken));
        Assert.Equal(first.Id, exact.Bookmark.Id);
        Assert.Null(await store.FindExactAsync(
            firstAssetId,
            second.Id,
            TestContext.Current.CancellationToken));

        EBookReaderBookmarkSearchResult title =
            await store.SearchAsync(
                "Alpha",
                TestContext.Current.CancellationToken);
        Assert.Equal(2, title.Hits.Count);
        Assert.All(title.Hits, titleHit =>
        {
            Assert.Equal(firstAssetId, titleHit.AssetId);
            Assert.Equal("Alpha Notebook", titleHit.BookTitle);
            Assert.True(titleHit.BookTitleMatch);
            Assert.False(titleHit.BookmarkLabelMatch);
        });

        Assert.Single((await store.SearchAsync(
            "%",
            TestContext.Current.CancellationToken)).Hits);
        Assert.Empty((await store.SearchAsync(
            "_",
            TestContext.Current.CancellationToken)).Hits);

        await fixture.SetLifecycleAsync(
            secondAssetId,
            LibraryLifecycleState.Archived,
            TestContext.Current.CancellationToken);
        EBookReaderBookmarkSearchResult afterArchive =
            await store.SearchAsync(
                "Shared",
                TestContext.Current.CancellationToken);
        EBookReaderBookmarkSearchHit remaining =
            Assert.Single(afterArchive.Hits);
        Assert.Equal(firstAssetId, remaining.AssetId);
        Assert.Equal(first.Id, remaining.Bookmark.Id);
        Assert.Null(await store.FindExactAsync(
            secondAssetId,
            second.Id,
            TestContext.Current.CancellationToken));

        Assert.Equal(
            EBookReaderBookmarkDeleteStatus.Deleted,
            (await store.DeleteWithSelectionAsync(
                firstAssetId,
                fixture.SourceLength,
                fixture.SourceSha256,
                EBookFormat.Pdf,
                first.Id,
                first.PositionIndex0,
                first.PositionCount,
                first.Selection,
                first.Label,
                TestContext.Current.CancellationToken)).Status);
        Assert.Empty((await store.SearchAsync(
            "Shared",
            TestContext.Current.CancellationToken)).Hits);
    }

    [Fact]
    public async Task Search_is_bounded_and_reports_limited_results()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken,
            filename: "bulk.pdf",
            displayName: "Bulk book");
        await fixture.AddBookmarkRowsAsync(
            assetId,
            EBookReaderLimits.MaximumBookmarkSearchHits + 1,
            TestContext.Current.CancellationToken,
            labelPrefix: "Bulk marker ");
        var store = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);

        EBookReaderBookmarkSearchResult result =
            await store.SearchAsync(
                "Bulk marker",
                TestContext.Current.CancellationToken);

        Assert.True(result.Limited);
        Assert.Equal(
            EBookReaderLimits.MaximumBookmarkSearchHits,
            result.Hits.Count);
        Assert.True(result.HasAvailableBookmarks);
        Assert.Equal(
            result.Hits.OrderBy(item =>
                item.Bookmark.CreatedAtUtc).ThenBy(item =>
                    item.Bookmark.Id).Select(item =>
                        item.Bookmark.Id),
            result.Hits.Select(item => item.Bookmark.Id));
    }

    [Fact]
    public async Task Search_pages_use_stable_ticks_and_guid_cursor_without_gaps()
    {
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync();
        Guid assetId = Guid.NewGuid();
        await fixture.AddAssetAsync(
            assetId,
            TestContext.Current.CancellationToken,
            filename: "paged.pdf",
            displayName: "Paged book");
        Guid[] seeded = await fixture.AddPagedBookmarkRowsAsync(
            assetId,
            130,
            TestContext.Current.CancellationToken);
        var store = new EfEBookReaderBookmarkStore(
            fixture.WritableFactory);

        EBookReaderBookmarkSearchPage first =
            await store.SearchPageAsync(
                new(
                    "Paged marker",
                    EBookReaderBookmarkSearchDirection.First),
                TestContext.Current.CancellationToken);
        Assert.Equal(64, first.Hits.Count);
        Assert.False(first.HasPrevious);
        Assert.True(first.HasNext);
        Assert.Equal(seeded.Take(64), first.Hits.Select(
            hit => hit.Bookmark.Id));

        EBookReaderBookmarkSearchPage second =
            await store.SearchPageAsync(
                new(
                    "Paged marker",
                    EBookReaderBookmarkSearchDirection.Next,
                    EBookReaderBookmarkSearchCursor.FromHit(
                        first.Hits[^1])),
                TestContext.Current.CancellationToken);
        Assert.Equal(64, second.Hits.Count);
        Assert.True(second.HasPrevious);
        Assert.True(second.HasNext);
        Assert.Equal(seeded.Skip(64).Take(64), second.Hits.Select(
            hit => hit.Bookmark.Id));
        Assert.Equal(seeded[64], second.Hits[0].Bookmark.Id);

        EBookReaderBookmarkSearchPage third =
            await store.SearchPageAsync(
                new(
                    "Paged marker",
                    EBookReaderBookmarkSearchDirection.Next,
                    EBookReaderBookmarkSearchCursor.FromHit(
                        second.Hits[^1])),
                TestContext.Current.CancellationToken);
        Assert.Equal(2, third.Hits.Count);
        Assert.True(third.HasPrevious);
        Assert.False(third.HasNext);
        Assert.Equal(seeded.Skip(128), third.Hits.Select(
            hit => hit.Bookmark.Id));

        EBookReaderBookmarkSearchPage previous =
            await store.SearchPageAsync(
                new(
                    "Paged marker",
                    EBookReaderBookmarkSearchDirection.Previous,
                    EBookReaderBookmarkSearchCursor.FromHit(
                        third.Hits[0])),
                TestContext.Current.CancellationToken);
        Assert.Equal(64, previous.Hits.Count);
        Assert.True(previous.HasPrevious);
        Assert.True(previous.HasNext);
        Assert.Equal(seeded.Skip(64).Take(64), previous.Hits.Select(
            hit => hit.Bookmark.Id));

        EBookReaderBookmarkSearchPage backToFirst =
            await store.SearchPageAsync(
                new(
                    "Paged marker",
                    EBookReaderBookmarkSearchDirection.Previous,
                    EBookReaderBookmarkSearchCursor.FromHit(
                        previous.Hits[0])),
                TestContext.Current.CancellationToken);
        Assert.Equal(64, backToFirst.Hits.Count);
        Assert.False(backToFirst.HasPrevious);
        Assert.True(backToFirst.HasNext);
        Assert.Equal(seeded.Take(64), backToFirst.Hits.Select(
            hit => hit.Bookmark.Id));
    }

    private sealed class SqliteFixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly string _sourceRoot;
        private readonly string _backupParent;
        private readonly string _restoreParent;
        private readonly string _databasePath;

        private SqliteFixture(
            string root,
            string sourceRoot,
            string backupParent,
            string restoreParent,
            string databasePath,
            DbContextOptions<MediaDesktopDbContext> options)
        {
            _root = root;
            _sourceRoot = sourceRoot;
            _backupParent = backupParent;
            _restoreParent = restoreParent;
            _databasePath = databasePath;
            WritableFactory = new ContextFactory(options);
        }

        public long SourceLength => 4096;

        public string SourceSha256 => new('A', 64);

        public Guid SourceSpaceId { get; } =
            Guid.Parse("75555555-5555-4555-8555-555555555555");

        public IDbContextFactory<MediaDesktopDbContext> WritableFactory
        {
            get;
        }

        public string SourceRoot => _sourceRoot;

        public string DatabasePath => _databasePath;

        public string Root => _root;

        public static async Task<SqliteFixture> CreateAsync(
            string? targetMigration = null)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                $"tracefold-ebook-bookmarks-{Guid.NewGuid():N}");
            string sourceRoot = Path.Combine(root, "source");
            string backupParent = Path.Combine(root, "backups");
            string restoreParent = Path.Combine(root, "restore");
            string databaseDirectory = Path.Combine(
                sourceRoot,
                SpaceDescriptorContract.DatabaseDirectory);
            Directory.CreateDirectory(databaseDirectory);
            Directory.CreateDirectory(backupParent);
            Directory.CreateDirectory(restoreParent);
            string databasePath = Path.Combine(
                databaseDirectory,
                Path.GetFileName(
                    SpaceDescriptorContract.DatabaseRelativePath));
            DbContextOptions<MediaDesktopDbContext> options =
                Options(databasePath);
            var fixture = new SqliteFixture(
                root,
                sourceRoot,
                backupParent,
                restoreParent,
                databasePath,
                options);
            await File.WriteAllBytesAsync(
                Path.Combine(
                    sourceRoot,
                    SpaceDescriptorContract.RelativeFileName),
                SpaceDescriptorCodec.Serialize(
                    new SpaceDescriptor(
                        new SpaceId(fixture.SourceSpaceId),
                        "Bookmark source")),
                cancellationToken: default);
            await using MediaDesktopDbContext context =
                await fixture.WritableFactory.CreateDbContextAsync();
            if (targetMigration is null)
                await context.Database.MigrateAsync();
            else
                await context.Database.GetService<IMigrator>()
                    .MigrateAsync(targetMigration);
            return fixture;
        }

        public async Task<(
            UserDataBackupInspection Backup,
            UserDataRestorePreview Restore)> CreateRestoreAsync(
            CancellationToken cancellationToken)
        {
            var service = new SqliteUserDataBackupService();
            UserDataBackupCreationResult created =
                await service.CreateAsync(
                    new UserDataBackupCreateRequest(
                        _databasePath,
                        _sourceRoot,
                        _backupParent,
                        "bookmark-backup",
                        UserDataBackupSourceSpaceState.Assigned,
                        SourceSpaceId.ToString("D"),
                        "test",
                        Array.Empty<UserDataBackupRootReference>(),
                        IncludeOriginals: false,
                        OriginalSelections: []),
                    cancellationToken);
            UserDataBackupInspection inspection =
                await service.InspectAsync(
                created.ManifestPath,
                cancellationToken);
            var stager = new UserDataRestoreStager(service);
            UserDataRestorePreview restore = await stager.StageAsync(
                new UserDataRestoreStageRequest(
                    created.ManifestPath,
                    _restoreParent,
                    "restore-01"),
                cancellationToken);
            return (inspection, restore);
        }

        public static IDbContextFactory<MediaDesktopDbContext> CreateFactory(
            string databasePath) =>
            new ContextFactory(Options(databasePath));

        public async Task AddAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken,
            string filename = "book.pdf",
            string displayName = "Book")
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            DateTimeOffset now =
                DateTimeOffset.Parse("2026-11-30T12:00:00Z");
            context.MediaAssets.Add(new MediaAssetRow
            {
                Id = assetId,
                MediaKind = MediaKind.EBook,
                ActualFilename = filename,
                RelativePath = filename,
                NormalizedRelativePath = filename.ToUpperInvariant(),
                StorageRoot = LibraryStorageRoot.Library,
                DisplayName = displayName,
                Size = SourceLength,
                Sha256 = SourceSha256,
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            await context.SaveChangesAsync(cancellationToken);
        }

        public async Task AddEpubAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken,
            string filename = "selection.epub",
            string displayName = "Selection book")
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            DateTimeOffset now =
                DateTimeOffset.Parse("2026-12-02T10:00:00Z");
            context.MediaAssets.Add(new MediaAssetRow
            {
                Id = assetId,
                MediaKind = MediaKind.EBook,
                ActualFilename = filename,
                RelativePath = filename,
                NormalizedRelativePath = filename.ToUpperInvariant(),
                StorageRoot = LibraryStorageRoot.Library,
                DisplayName = displayName,
                Size = SourceLength,
                Sha256 = SourceSha256,
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            await context.SaveChangesAsync(cancellationToken);
        }

        public async Task SetLifecycleAsync(
            Guid assetId,
            LibraryLifecycleState state,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            MediaAssetRow asset = await context.MediaAssets.SingleAsync(
                item => item.Id == assetId,
                cancellationToken);
            asset.LifecycleState = state;
            asset.LifecycleVersion += 1;
            asset.UpdatedAtUtc =
                DateTimeOffset.Parse("2026-11-30T12:01:00Z");
            await context.SaveChangesAsync(cancellationToken);
        }

        public async Task<string> MaterializeAssetContentAsync(
            CancellationToken cancellationToken)
        {
            string libraryDirectory =
                Path.Combine(_sourceRoot, "library");
            Directory.CreateDirectory(libraryDirectory);
            byte[] bytes = Enumerable.Range(0, (int)SourceLength)
                .Select(index => (byte)(index % 251))
                .ToArray();
            await File.WriteAllBytesAsync(
                Path.Combine(libraryDirectory, "book.pdf"),
                bytes,
                cancellationToken);
            string sha256 = Convert.ToHexString(
                SHA256.HashData(bytes));
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            MediaAssetRow asset = await context.MediaAssets.SingleAsync(
                item => item.MediaKind == MediaKind.EBook,
                cancellationToken);
            asset.Sha256 = sha256;
            await context.SaveChangesAsync(cancellationToken);
            return sha256;
        }

        public async Task AddBookmarkRowAsync(
            Guid assetId,
            string label,
            DateTimeOffset createdAtUtc,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            context.EBookBookmarks.Add(new EBookBookmarkRow
            {
                Id = Guid.NewGuid(),
                AssetId = assetId,
                SourceLength = SourceLength,
                SourceSha256 = SourceSha256,
                Format = EBookFormat.Pdf,
                PositionIndex0 = 0,
                PositionCount = 10,
                Label = label,
                CreatedAtUtc = createdAtUtc,
                CreatedAtUtcTicks = createdAtUtc.UtcTicks
            });
            await context.SaveChangesAsync(cancellationToken);
        }

        public async Task AddLegacyBookmarkRowRawAsync(
            Guid assetId,
            string label,
            DateTimeOffset createdAtUtc,
            CancellationToken cancellationToken)
        {
            await using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = _databasePath,
                    Pooling = false
                }.ToString());
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO "ebook_bookmarks" (
                    "id",
                    "asset_id",
                    "source_length",
                    "source_sha256",
                    "format",
                    "position_index0",
                    "position_count",
                    "label",
                    "created_at_utc",
                    "created_at_utc_ticks")
                VALUES (
                    $id,
                    $assetId,
                    $sourceLength,
                    $sourceSha256,
                    'pdf',
                    0,
                    10,
                    $label,
                    $createdAt,
                    $createdAtTicks);
                """;
            command.Parameters.AddWithValue("$id", Guid.NewGuid());
            command.Parameters.AddWithValue("$assetId", assetId);
            command.Parameters.AddWithValue("$sourceLength", SourceLength);
            command.Parameters.AddWithValue("$sourceSha256", SourceSha256);
            command.Parameters.AddWithValue("$label", label);
            command.Parameters.AddWithValue(
                "$createdAt",
                createdAtUtc.ToString("o"));
            command.Parameters.AddWithValue(
                "$createdAtTicks",
                createdAtUtc.UtcTicks);
            Assert.Equal(
                1,
                await command.ExecuteNonQueryAsync(cancellationToken));
        }

        public async Task AddBookmarkRowsAsync(
            Guid assetId,
            int count,
            CancellationToken cancellationToken,
            string labelPrefix = "Seed ")
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            DateTimeOffset createdAtUtc =
                DateTimeOffset.Parse("2026-11-30T10:00:00Z");
            for (int index = 0; index < count; index += 1)
            {
                context.EBookBookmarks.Add(new EBookBookmarkRow
                {
                    Id = Guid.NewGuid(),
                    AssetId = assetId,
                    SourceLength = SourceLength,
                    SourceSha256 = SourceSha256,
                    Format = EBookFormat.Pdf,
                    PositionIndex0 = index % 10,
                    PositionCount = 10,
                    Label = $"{labelPrefix}{index + 1}",
                    CreatedAtUtc = createdAtUtc.AddTicks(index),
                    CreatedAtUtcTicks =
                        createdAtUtc.UtcTicks + index
                });
            }
            await context.SaveChangesAsync(cancellationToken);
        }

        public async Task<Guid[]> AddPagedBookmarkRowsAsync(
            Guid assetId,
            int count,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            DateTimeOffset createdAtUtc =
                DateTimeOffset.Parse("2026-11-30T10:00:00Z");
            Guid[] ids = new Guid[count];
            for (int index = 0; index < count; index += 1)
            {
                Guid id = Guid.Parse(
                    $"00000000-0000-0000-0000-{index + 1:D12}");
                ids[index] = id;
                long tickOffset = index < 3
                    ? 0
                    : index - 2;
                context.EBookBookmarks.Add(new EBookBookmarkRow
                {
                    Id = id,
                    AssetId = assetId,
                    SourceLength = SourceLength,
                    SourceSha256 = SourceSha256,
                    Format = EBookFormat.Pdf,
                    PositionIndex0 = index % 10,
                    PositionCount = 10,
                    Label = $"Paged marker {index + 1}",
                    CreatedAtUtc =
                        createdAtUtc.AddTicks(tickOffset),
                    CreatedAtUtcTicks =
                        createdAtUtc.UtcTicks + tickOffset
                });
            }
            await context.SaveChangesAsync(cancellationToken);
            return ids;
        }

        public async Task<string> SeedLibrarySettingsAsync(
            CancellationToken cancellationToken)
        {
            string libraryDirectory =
                Path.Combine(_sourceRoot, "library");
            string inboxDirectory =
                Path.Combine(_sourceRoot, "inbox");
            string workDirectory =
                Path.Combine(_sourceRoot, "work");
            Directory.CreateDirectory(libraryDirectory);
            Directory.CreateDirectory(inboxDirectory);
            Directory.CreateDirectory(workDirectory);
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            context.AppSettings.Add(new AppSettingsRow
            {
                Id = 1,
                InboxDirectory = inboxDirectory,
                LibraryDirectory = libraryDirectory,
                WorkDirectory = workDirectory,
                AutoScanEnabled = false,
                PageRefreshEnabled = false,
                AutoScanIntervalSeconds =
                    RefreshSchedule.DefaultIntervalSeconds,
                PageRefreshIntervalSeconds =
                    RefreshSchedule.DefaultIntervalSeconds,
                UpdatedAtUtc =
                    DateTimeOffset.Parse("2026-11-30T12:00:00Z")
            });
            await context.SaveChangesAsync(cancellationToken);
            return libraryDirectory;
        }

        public async Task InstallBookmarkCascadeGuardAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            await context.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER fixture_block_silent_bookmark_cascade
                BEFORE DELETE ON media_assets
                WHEN EXISTS (
                    SELECT 1
                    FROM ebook_bookmarks
                    WHERE asset_id = OLD.id
                )
                OR EXISTS (
                    SELECT 1
                    FROM ebook_reading_progress
                    WHERE asset_id = OLD.id
                )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'fixture ebook user data cascade must be explicit');
                END;
                """,
                cancellationToken);
        }

        public async Task<bool> AssetExistsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            return await context.MediaAssets.AnyAsync(
                item => item.Id == assetId,
                cancellationToken);
        }

        public async Task<string> ForeignKeyDeleteActionAsync(
            string table,
            CancellationToken cancellationToken)
        {
            await using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = _databasePath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false
                }.ToString());
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "SELECT \"on_delete\" "
                + "FROM pragma_foreign_key_list($table) "
                + "WHERE \"table\" = 'media_assets'";
            command.Parameters.AddWithValue("$table", table);
            return (string)(await command.ExecuteScalarAsync(
                cancellationToken)
                ?? throw new InvalidOperationException(
                    "test.foreign_key_missing"));
        }

        public async Task<long> CountBookmarksAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            return await context.EBookBookmarks.LongCountAsync(
                cancellationToken);
        }

        public async Task<long> CountProgressAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            return await context.EBookReaderProgress.LongCountAsync(
                cancellationToken);
        }

        public async Task<ProgressRowSnapshot?> ProgressRowSnapshotAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await WritableFactory.CreateDbContextAsync(
                    cancellationToken);
            EBookReaderProgressRow? row =
                await context.EBookReaderProgress
                    .AsNoTracking()
                    .SingleOrDefaultAsync(cancellationToken);
            return row is null
                ? null
                : new ProgressRowSnapshot(
                    row.Id,
                    row.AssetId,
                    row.SourceLength,
                    row.SourceSha256,
                    row.Format,
                    row.PositionIndex0,
                    row.PositionCount,
                    row.UpdatedAtUtc,
                    row.UpdatedAtUtcTicks);
        }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
            return ValueTask.CompletedTask;
        }

        public static IDbContextFactory<MediaDesktopDbContext>
            CreateReadOnlyFactory(string databasePath) =>
            new ContextFactory(
                Options(databasePath, readOnly: true));

        private static DbContextOptions<MediaDesktopDbContext> Options(
            string databasePath,
            bool readOnly = false) =>
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Mode = readOnly
                        ? SqliteOpenMode.ReadOnly
                        : SqliteOpenMode.ReadWriteCreate,
                    Pooling = false
                }.ToString())
                .Options;

        private sealed class ContextFactory(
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

        internal sealed class ConfirmedMissingProbe
            : ILibraryAvailabilityProbe
        {
            public ValueTask<IReadOnlyList<LibraryAssetAvailability>>
                ProbeAsync(
                    string libraryDirectory,
                    IReadOnlyList<string> relativePaths,
                    CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult<
                    IReadOnlyList<LibraryAssetAvailability>>(
                    relativePaths
                        .Select(_ => LibraryAssetAvailability.ConfirmedMissing)
                        .ToArray());
            }
        }

        internal sealed record ProgressRowSnapshot(
            Guid Id,
            Guid AssetId,
            long SourceLength,
            string SourceSha256,
            EBookFormat Format,
            int PositionIndex0,
            int PositionCount,
            DateTimeOffset UpdatedAtUtc,
            long UpdatedAtUtcTicks);

        internal sealed class LifecycleGrantFactory(
            string databasePath,
            string dataRoot,
            string libraryRoot,
            LibraryLifecycleHostScope scope)
            : ILibraryLifecycleHostGrantFactory
        {
            private readonly RootIdentitySnapshot _dataRoot =
                Snapshot(dataRoot);
            private readonly RootIdentitySnapshot _libraryRoot =
                Snapshot(libraryRoot);

            public ValueTask<ILibraryLifecycleHostGrant> AcquireAsync(
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult<ILibraryLifecycleHostGrant>(
                    new LifecycleGrant(
                        scope,
                        databasePath,
                        _dataRoot,
                        _libraryRoot));
            }

            private static RootIdentitySnapshot Snapshot(string path) =>
                new(
                    new RootIdentity(
                        1,
                        Guid.NewGuid().ToString("N")),
                    Path.GetFullPath(path),
                    [],
                    ancestryVerified: true);
        }

        private sealed class LifecycleGrant(
            LibraryLifecycleHostScope scope,
            string databasePath,
            RootIdentitySnapshot dataRoot,
            RootIdentitySnapshot libraryRoot)
            : ILibraryLifecycleHostGrant
        {
            private int _disposed;

            public LibraryLifecycleHostScope Scope { get; } = scope;
            public RootIdentitySnapshot DataRoot { get; } = dataRoot;
            public RootIdentitySnapshot? LibraryRoot { get; } =
                libraryRoot;
            public string DatabasePath { get; } = databasePath;

            public void EnsureActive()
            {
                ObjectDisposedException.ThrowIf(
                    Volatile.Read(ref _disposed) != 0,
                    this);
            }

            public ValueTask<LibraryLifecycleMutationUseResult>
                TryAcquireMutationAsync(
                    Guid assetId,
                    string normalizedRelativePath,
                    CancellationToken cancellationToken)
            {
                EnsureActive();
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(
                    new LibraryLifecycleMutationUseResult(
                        LibraryLifecycleStatus.Ready,
                        new LifecycleMutationUse(
                            Scope,
                            assetId,
                            normalizedRelativePath),
                        []));
            }

            public ValueTask<LibraryLifecycleReassociationMutationUseResult>
                TryAcquireReassociationMutationAsync(
                    Guid assetId,
                    string normalizedSourceRelativePath,
                    string normalizedTargetRelativePath,
                    CancellationToken cancellationToken)
            {
                EnsureActive();
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(
                    new LibraryLifecycleReassociationMutationUseResult(
                        LibraryLifecycleStatus.Pending,
                        null,
                        [
                            new LibraryLifecycleIssue(
                                LibraryLifecycleCode.AccessUnknown)
                        ]));
            }

            public ValueTask DisposeAsync()
            {
                Interlocked.Exchange(ref _disposed, 1);
                return ValueTask.CompletedTask;
            }
        }

        private sealed class LifecycleMutationUse(
            LibraryLifecycleHostScope scope,
            Guid assetId,
            string normalizedRelativePath)
            : ILibraryLifecycleMutationUse
        {
            private int _disposed;

            public LibraryLifecycleHostScope Scope { get; } = scope;
            public Guid AssetId { get; } = assetId;
            public string NormalizedRelativePath { get; } =
                normalizedRelativePath;

            public void EnsureActive()
            {
                ObjectDisposedException.ThrowIf(
                    Volatile.Read(ref _disposed) != 0,
                    this);
            }

            public ValueTask DisposeAsync()
            {
                Interlocked.Exchange(ref _disposed, 1);
                return ValueTask.CompletedTask;
            }
        }

        internal sealed class ReadyLaunchAdmissionGate
            : ISoftwareLaunchAdmissionGate
        {
            public ISoftwareLaunchStartupAdmissionLease BeginStartup(
                SoftwareLaunchAdmissionRequest request,
                CancellationToken cancellationToken) =>
                throw new NotSupportedException();

            public ISoftwareLaunchAdmissionLease BeginAttempt(
                SoftwareLaunchLedgerIntent intent,
                CancellationToken cancellationToken) =>
                throw new NotSupportedException();

            public Task<ISoftwareLaunchMaintenanceLease>
                SealForMaintenanceAsync(
                    CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult<ISoftwareLaunchMaintenanceLease>(
                    new MaintenanceLease());
            }

            public Task<SoftwareLaunchAdmissionSealObservation>
                SealForShutdownAsync(
                    CancellationToken cancellationToken) =>
                throw new NotSupportedException();

            private sealed class MaintenanceLease
                : ISoftwareLaunchMaintenanceLease
            {
                public SoftwareLaunchAdmissionSealObservation
                    Observation { get; } = new(
                        SoftwareLaunchAdmissionState.Ready,
                        new SoftwareLaunchLedgerBlockerProjection(
                            SoftwareLaunchLedgerActivityState.Clear,
                            []));

                public ValueTask DisposeAsync() =>
                    ValueTask.CompletedTask;
            }
        }
    }
}
