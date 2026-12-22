using System.Collections.Specialized;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using Windows.System;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class ComicReaderViewModelTests
{
    private static readonly Guid AssetId =
        Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid SourceVersionId =
        Guid.Parse("22222222-3333-4444-8555-666666666666");
    private static readonly Guid OtherSourceVersionId =
        Guid.Parse("33333333-4444-4555-8666-777777777777");

    [Fact]
    public void Library_card_and_selection_summary_identify_comic_assets()
    {
        var card = new LibraryCardViewModel(
            new LibraryAssetDto(
                AssetId,
                "volume.cbz",
                "Volume",
                MediaKind.Comic,
                DateTimeOffset.Parse("2026-10-26T00:00:00Z")),
            UiStringTestData.Library());
        LibrarySelectionSummaryViewModel summary =
            LibrarySelectionSummaryViewModel.From([card]);

        Assert.Equal("漫画", card.MediaKindText);
        Assert.Equal(1, summary.ComicCount);
        Assert.Equal(0, summary.ImageCount);
        Assert.Equal(0, summary.VideoCount);
    }

    [Fact]
    public async Task Reading_resumes_progress_and_persists_after_presented_page()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var progressStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.ProgressStarted = progressStarted;
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, pages.OpenCount);
        Assert.Equal(
            volume.Progress.CurrentPageId,
            Assert.Single(pages.OpenedPageIds));
        Assert.Equal(
            volume.Progress.CurrentPageId,
            viewModel.CurrentPageId);
        Assert.Empty(store.ProgressRequests);
        Assert.Equal(
            Visibility.Visible,
            viewModel.NavigationToolsVisibility);
        Assert.Equal(
            Visibility.Visible,
            viewModel.ReadingProgressVisibility);
        Assert.Equal(
            Visibility.Visible,
            viewModel.BookmarkToolsVisibility);
        Assert.True(viewModel.SaveBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.RenameBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.DeleteBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.NextPageCommand.CanExecute(null));

        await viewModel.NextPageCommand.ExecuteAsync(null);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await progressStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        ProgressRequest progress = Assert.Single(store.ProgressRequests);
        Assert.Equal(volume.DisplayPageIds[1], progress.PageId);
        Assert.Equal(volume.SourceVersionId, progress.SourceVersionId);
        Assert.Equal(
            volume.Manifest.SourceSha256,
            progress.SourceSha256);
        Assert.Equal(volume.Progress.Version, progress.ProgressVersion);
        Assert.True(progress.Completed);
        Assert.Equal(volume.DisplayPageIds[1], viewModel.CurrentPageId);
        await viewModel.SetNaturalOrderCommand.ExecuteAsync(null);
        Assert.Empty(store.OrderRequests);

        await viewModel.ResetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, pages.DisposeCount);

        store.ProgressStarted = null;
        var reopenedPages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel reopened = CreateViewModel(
            store,
            reopenedPages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);
        await reopened.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        reopened.NotifyPageImageOpened(reopened.CurrentPageImage);
        await reopened.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await reopened.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(volume.DisplayPageIds[1], reopened.CurrentPageId);
        Assert.Single(store.ProgressRequests);
        Assert.Equal(
            "当前页已是保存位置。",
            reopened.StatusMessage);
        Assert.True(await reopened.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Sqlite_save_nonzero_bookmark_reopens_with_fresh_factory_and_stable_page()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using StableComicSqliteFixture sqlite =
            await StableComicSqliteFixture.CreateAsync(
                cancellationToken);
        IDbContextFactory<MediaDesktopDbContext> factory =
            sqlite.Factory;

        DateTimeOffset created =
            DateTimeOffset.Parse("2026-12-04T00:00:00Z");
        string sourceSha256 = new('D', 64);
        Guid assetId = Guid.Parse(
            "aaaaaaaa-1111-4222-8333-444444444444");
        Guid sourceVersionId = Guid.Parse(
            "bbbbbbbb-1111-4222-8333-444444444444");
        Guid snapshotId = Guid.Parse(
            "cccccccc-1111-4222-8333-444444444444");
        Guid firstPageId = ComicPageIdentity.Create(
            sourceSha256,
            0,
            "left/same.png");
        Guid resumedPageId = ComicPageIdentity.Create(
            sourceSha256,
            1,
            "right/same.png");
        Guid lastPageId = ComicPageIdentity.Create(
            sourceSha256,
            2,
            "tail.png");
        Assert.Equal(
            Path.GetFileName("left/same.png"),
            Path.GetFileName("right/same.png"));
        Assert.NotEqual(firstPageId, resumedPageId);

        var asset = new MediaAssetRow
        {
            Id = assetId,
            MediaKind = MediaKind.Comic,
            ActualFilename = "stable-order.cbz",
            RelativePath = "stable-order.cbz",
            NormalizedRelativePath = "STABLE-ORDER.CBZ",
            DisplayName = "stable-order.cbz",
            Size = 128,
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
        ComicPageRow[] pages =
        [
            SqlitePage(
                firstPageId,
                sourceVersionId,
                0,
                "left/same.png",
                version),
            SqlitePage(
                resumedPageId,
                sourceVersionId,
                1,
                "right/same.png",
                version),
            SqlitePage(
                lastPageId,
                sourceVersionId,
                2,
                "tail.png",
                version)
        ];
        var snapshot = new ComicOrderSnapshotRow
        {
            Id = snapshotId,
            SourceVersionId = sourceVersionId,
            SourceVersion = version,
            Sequence = 1,
            DisplayPageIdsJson = JsonSerializer.Serialize(
                pages.Select(page => page.Id)),
            OrderKind = "natural",
            CreatedAtUtc = created
        };
        var progress = new ComicReadingProgressRow
        {
            SourceVersionId = sourceVersionId,
            SourceVersion = version,
            CurrentPageId = resumedPageId,
            CurrentPage = pages[1],
            PageOffset = 0.6,
            IsCompleted = false,
            ProgressVersion = 1,
            UpdatedAtUtc = created
        };
        foreach (ComicPageRow page in pages)
        {
            version.Pages.Add(page);
        }
        version.OrderSnapshots.Add(snapshot);
        version.Progress = progress;
        volume.SourceVersions.Add(version);

        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken))
        {
            context.MediaAssets.Add(asset);
            context.ComicVolumes.Add(volume);
            context.ComicSourceVersions.Add(version);
            context.ComicPages.AddRange(pages);
            context.ComicOrderSnapshots.Add(snapshot);
            context.ComicReadingProgress.Add(progress);
            await context.SaveChangesAsync(cancellationToken);
            volume.ActiveSourceVersionId = sourceVersionId;
            version.CurrentOrderSnapshotId = snapshotId;
            await context.SaveChangesAsync(cancellationToken);
        }

        ComicLibraryBinding binding = sqlite.Binding;
        var store = new EfComicReadingStore(factory, binding);
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");
        Dictionary<Guid, TestImageSource> images =
            pages.ToDictionary(
                page => page.Id,
                _ => new TestImageSource());

        var readingSource = new RecordingComicPageSource(binding);
        var reader = new ComicReaderViewModel(
            strings,
            new FixedComicReadingServiceFactory(
                new ComicReadingService(store, readingSource)),
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);
        await reader.LoadAsync(assetId, cancellationToken);
        Assert.True(reader.TryGetReadingViewportTarget(
            reader.CurrentReadingPresentationGeneration,
            reader.CurrentPageImage,
            out double initialPageOffset));
        Assert.Equal(0.6, initialPageOffset);
        reader.NotifyPageImageOpened(reader.CurrentPageImage);
        await reader.ConfirmWindowActivatedAsync(cancellationToken);
        const double savedPageOffset = 0.625;
        reader.NotifyReadingPageViewportOffset(
            reader.CurrentReadingPresentationGeneration,
            reader.CurrentPageImage,
            savedPageOffset);
        await reader.WaitForReadingPresentationIdleAsync(
            cancellationToken);

        Assert.True(
            reader.CurrentPageId == resumedPageId,
            reader.StatusMessage);
        Assert.Same(images[resumedPageId], reader.CurrentPageImage);
        reader.NewBookmarkLabel = "Second same-name page";
        Assert.True(reader.SaveBookmarkCommand.CanExecute(null));
        await reader.SaveBookmarkCommand.ExecuteAsync(null);
        Guid savedBookmarkId =
            Assert.Single(reader.Volume!.Bookmarks).Id;
        await reader.ResetAsync(cancellationToken);

        SqliteFactory reopenedFactory = sqlite.CreateFreshFactory();
        var reopenedStore = new EfComicReadingStore(
            reopenedFactory,
            binding);
        ComicVolumeState withBookmark =
            Assert.IsType<ComicVolumeState>(
                await reopenedStore.LoadAsync(assetId, cancellationToken));
        ComicBookmark bookmark = Assert.Single(withBookmark.Bookmarks);
        Assert.Equal(savedBookmarkId, bookmark.Id);
        Assert.Equal(resumedPageId, bookmark.PageId);
        Assert.Equal(savedPageOffset, bookmark.PageOffset);
        Assert.Equal("Second same-name page", bookmark.Label);

        var editorSource = new RecordingComicPageSource(binding);
        var editor = new ComicReaderViewModel(
            strings,
            new FixedComicReadingServiceFactory(
                new ComicReadingService(store, editorSource)),
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Editor,
            isEditorSession: true);
        await editor.LoadAsync(assetId, cancellationToken);

        Assert.Equal(resumedPageId, editor.Volume?.Progress.CurrentPageId);
        int openedBeforeReorder = editorSource.AllOpenedPageIds.Count;
        ComicPageItemViewModel firstItem =
            editor.Pages.Single(page => page.PageId == firstPageId);
        ComicPageItemViewModel lastItem =
            editor.Pages.Single(page => page.PageId == lastPageId);
        editor.SetSelectedPages([firstItem], firstItem);
        editor.MoveTargetPage = lastItem;
        await editor.MovePagesBeforeOrAfterAsync(
            [firstPageId],
            lastPageId,
            insertAfter: true,
            cancellationToken);

        Assert.Equal(
            [resumedPageId, lastPageId, firstPageId],
            editor.Volume!.DisplayPageIds);
        Assert.Equal(
            resumedPageId,
            editor.Volume.Progress.CurrentPageId);
        Assert.Equal(
            openedBeforeReorder,
            editorSource.AllOpenedPageIds.Count);
        await editor.ResetAsync(cancellationToken);

        ComicVolumeState reordered =
            Assert.IsType<ComicVolumeState>(
                await reopenedStore.LoadAsync(assetId, cancellationToken));
        Assert.Equal(
            [resumedPageId, lastPageId, firstPageId],
            reordered.DisplayPageIds);
        Assert.Equal(resumedPageId, reordered.Progress.CurrentPageId);
        Assert.Equal(0.625, reordered.Progress.PageOffset);
        Assert.Equal(2, reordered.Progress.Version);
        Assert.Equal(resumedPageId, Assert.Single(reordered.Bookmarks).PageId);

        var reopenedSource = new RecordingComicPageSource(binding);
        var reopened = new ComicReaderViewModel(
            strings,
            new FixedComicReadingServiceFactory(
                new ComicReadingService(reopenedStore, reopenedSource)),
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);
        await reopened.LoadAsync(assetId, cancellationToken);
        reopened.NotifyPageImageOpened(reopened.CurrentPageImage);
        await reopened.ConfirmWindowActivatedAsync(cancellationToken);
        await reopened.WaitForReadingPresentationIdleAsync(
            cancellationToken);

        Assert.Equal(resumedPageId, reopened.CurrentPageId);
        Assert.Equal(0, reopened.CurrentPageIndex);
        Assert.Same(images[resumedPageId], reopened.CurrentPageImage);
        Assert.Equal(
            "已保存位置：第 1/3 页",
            reopened.SavedReadingPositionText);
        reopened.SelectedBookmark = Assert.Single(reopened.Bookmarks);
        await reopened.GoToBookmarkCommand.ExecuteAsync(null);
        Assert.True(reopened.TryGetReadingViewportTarget(
            reopened.CurrentReadingPresentationGeneration,
            reopened.CurrentPageImage,
            out double samePageTargetOffset));
        Assert.Equal(savedPageOffset, samePageTargetOffset);
        reopened.NotifyPageImageOpened(reopened.CurrentPageImage);
        await reopened.WaitForReadingPresentationIdleAsync(
            cancellationToken);

        reopened.ReadingPageNumberInput = "2";
        await reopened.GoToReadingPageCommand.ExecuteAsync(null);
        Assert.Equal(lastPageId, reopened.CurrentPageId);
        reopened.NotifyPageImageOpened(reopened.CurrentPageImage);
        await reopened.WaitForReadingPresentationIdleAsync(
            cancellationToken);
        reopened.SelectedBookmark = Assert.Single(reopened.Bookmarks);
        await reopened.GoToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(resumedPageId, reopened.CurrentPageId);
        Assert.True(reopened.TryGetReadingViewportTarget(
            reopened.CurrentReadingPresentationGeneration,
            reopened.CurrentPageImage,
            out double crossPageTargetOffset));
        Assert.Equal(savedPageOffset, crossPageTargetOffset);
        long staleGeneration =
            reopened.CurrentReadingPresentationGeneration;
        Microsoft.UI.Xaml.Media.ImageSource? staleImage =
            reopened.CurrentPageImage;
        reopened.ReadingPageNumberInput = "3";
        await reopened.GoToReadingPageCommand.ExecuteAsync(null);
        Assert.False(reopened.TryGetReadingViewportTarget(
            staleGeneration,
            staleImage,
            out _));
        reopened.SelectedBookmark = Assert.Single(reopened.Bookmarks);
        await reopened.GoToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(resumedPageId, reopened.CurrentPageId);
        reopened.NotifyPageImageOpened(reopened.CurrentPageImage);
        await reopened.WaitForReadingPresentationIdleAsync(
            cancellationToken);
        Assert.Same(images[resumedPageId], reopened.CurrentPageImage);
        Assert.True(await reopened.CloseForShutdownAsync(
            cancellationToken));
    }

    [Fact]
    public async Task
        Sqlite_continuous_bookmark_save_persists_nonzero_payload_without_touching_progress_or_existing()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using StableComicSqliteFixture sqlite =
            await StableComicSqliteFixture.CreateAsync(
                cancellationToken);
        IDbContextFactory<MediaDesktopDbContext> factory =
            sqlite.Factory;
        DateTimeOffset created =
            DateTimeOffset.Parse("2026-12-04T00:00:00Z");
        string sourceSha256 = new('E', 64);
        Guid assetId = Guid.Parse(
            "eeeeeeee-1111-4222-8333-444444444444");
        Guid sourceVersionId = Guid.Parse(
            "ffffffff-1111-4222-8333-444444444444");
        Guid snapshotId = Guid.Parse(
            "abababab-1111-4222-8333-444444444444");
        Guid pageId = ComicPageIdentity.Create(
            sourceSha256,
            0,
            "long-page.png");
        var asset = new MediaAssetRow
        {
            Id = assetId,
            MediaKind = MediaKind.Comic,
            ActualFilename = "continuous-save.cbz",
            RelativePath = "continuous-save.cbz",
            NormalizedRelativePath = "CONTINUOUS-SAVE.CBZ",
            DisplayName = "continuous-save.cbz",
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
            HistoryVersion = 2,
            CreatedAtUtc = created
        };
        ComicPageRow page = SqlitePage(
            pageId,
            sourceVersionId,
            0,
            "long-page.png",
            version);
        version.Pages.Add(page);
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
        version.OrderSnapshots.Add(snapshot);
        var progress = new ComicReadingProgressRow
        {
            SourceVersionId = sourceVersionId,
            SourceVersion = version,
            CurrentPageId = pageId,
            CurrentPage = page,
            PageOffset = 0,
            IsCompleted = false,
            ProgressVersion = 1,
            UpdatedAtUtc = created
        };
        version.Progress = progress;
        Guid existingBookmarkId = Guid.Parse(
            "cdcdcdcd-1111-4222-8333-444444444444");
        var existingBookmark = new ComicBookmarkRow
        {
            Id = existingBookmarkId,
            SourceVersionId = sourceVersionId,
            SourceVersion = version,
            PageId = pageId,
            Page = page,
            PageOffset = 0.2,
            Label = "Existing single-page bookmark",
            CreatedAtUtc = created,
            UpdatedAtUtc = created
        };
        version.Bookmarks.Add(existingBookmark);
        volume.SourceVersions.Add(version);

        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken))
        {
            context.MediaAssets.Add(asset);
            context.ComicVolumes.Add(volume);
            context.ComicSourceVersions.Add(version);
            context.ComicPages.Add(page);
            context.ComicOrderSnapshots.Add(snapshot);
            context.ComicReadingProgress.Add(progress);
            context.ComicBookmarks.Add(existingBookmark);
            await context.SaveChangesAsync(cancellationToken);
            volume.ActiveSourceVersionId = sourceVersionId;
            version.CurrentOrderSnapshotId = snapshotId;
            await context.SaveChangesAsync(cancellationToken);
        }

        ComicLibraryBinding binding = sqlite.Binding;
        var store = new EfComicReadingStore(factory, binding);
        var image = new TestImageSource();
        var readingSource = new RecordingComicPageSource(binding);
        var reader = new ComicReaderViewModel(
            UiStringTestData.FromResources("zh-Hans"),
            new FixedComicReadingServiceFactory(
                new ComicReadingService(store, readingSource)),
            decodePage: (_, _) => Task.FromResult<ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);
        await reader.LoadAsync(assetId, cancellationToken);
        reader.IsContinuousPageReading = true;
        await reader.WaitForContinuousPageIdleAsync(cancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);
        _ = reader.CancelLatestContinuousNavigationTarget();
        reader.NotifyPageImageOpened(reader.CurrentPageImage);
        await reader.ConfirmWindowActivatedAsync(cancellationToken);
        await reader.WaitForReadingPresentationIdleAsync(
            cancellationToken);
        const double savedPageOffset = 0.62;
        Assert.True(reader.NotifyContinuousBookmarkViewportOffset(
            reader.CurrentReadingPresentationGeneration,
            pageId,
            reader.CurrentPageImage,
            savedPageOffset));
        reader.NewBookmarkLabel = "Continuous saved position";
        await reader.SaveBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(
            2,
            reader.Volume!.Bookmarks.Count);
        ComicBookmark saved = Assert.Single(
            reader.Volume.Bookmarks,
            item => item.Label == "Continuous saved position");
        Assert.Equal(pageId, saved.PageId);
        Assert.Equal(savedPageOffset, saved.PageOffset, precision: 6);
        Assert.DoesNotContain(reader.Volume.Bookmarks,
            item => item.Id == existingBookmarkId
                && item.PageOffset != 0.2);
        Assert.Equal(0, reader.Volume.Progress.PageOffset);
        Assert.Equal(1, reader.Volume.Progress.Version);
        await reader.ResetAsync(cancellationToken);

        var reopenedStore = new EfComicReadingStore(
            sqlite.CreateFreshFactory(),
            binding);
        ComicVolumeState reopened = Assert.IsType<ComicVolumeState>(
            await reopenedStore.LoadAsync(assetId, cancellationToken));
        Assert.Equal(2, reopened.Bookmarks.Count);
        ComicBookmark continuous = Assert.Single(
            reopened.Bookmarks,
            item => item.Id == saved.Id);
        Assert.Equal(pageId, continuous.PageId);
        Assert.Equal(savedPageOffset, continuous.PageOffset, precision: 6);
        ComicBookmark existing = Assert.Single(
            reopened.Bookmarks,
            item => item.Id == existingBookmarkId);
        Assert.Equal(pageId, existing.PageId);
        Assert.Equal(0.2, existing.PageOffset);
        Assert.Equal("Existing single-page bookmark", existing.Label);
        Assert.Equal(0, reopened.Progress.PageOffset);
        Assert.Equal(1, reopened.Progress.Version);
    }

    [Fact]
    public async Task Reading_direction_is_window_local_and_defaults_to_left_to_right()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel reading = CreateViewModel(
            store,
            pages,
            sessionMode: ComicReaderSessionMode.Reading);
        await reading.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.True(reading.IsLeftToRightReading);
        Assert.False(reading.IsRightToLeftReading);
        Assert.Equal(
            ComicReadingDirection.LeftToRight,
            reading.ReadingDirection);
        Assert.Equal("阅读方向", reading.ReadingDirectionLabel);
        Assert.Equal("从左到右", reading.ReadingDirectionLeftToRightLabel);
        Assert.Equal("从右到左", reading.ReadingDirectionRightToLeftLabel);

        Guid initialPageId = Assert.IsType<Guid>(reading.CurrentPageId);
        reading.IsRightToLeftReading = true;
        Assert.False(reading.IsLeftToRightReading);
        Assert.True(reading.IsRightToLeftReading);
        Assert.Equal(
            ComicReadingDirection.RightToLeft,
            reading.ReadingDirection);
        Assert.Equal(initialPageId, reading.CurrentPageId);
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.ProgressRequests);

        await reading.ResetAsync(TestContext.Current.CancellationToken);
        var reopenedPages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel reopened = CreateViewModel(
            store,
            reopenedPages,
            sessionMode: ComicReaderSessionMode.Reading);
        await reopened.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Assert.True(reopened.IsLeftToRightReading);
        Assert.False(reopened.IsRightToLeftReading);
    }

    [Fact]
    public async Task Double_page_reading_uses_custom_display_order_and_odd_tail()
    {
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png", "p5.png"],
            displayIndexes: [0, 2, 4, 1, 3]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsSinglePageReading);
        Assert.False(viewModel.IsDoublePageReading);
        Assert.Equal(
            Visibility.Visible,
            viewModel.ReadingFitWidthVisibility);
        Assert.Null(viewModel.CompanionPageImage);
        Assert.Equal(volume.DisplayPageIds[0], viewModel.CurrentPageId);

        viewModel.IsDoublePageReading = true;
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsDoublePageReading);
        Assert.Equal(
            Visibility.Visible,
            viewModel.ReadingFitWidthVisibility);
        Assert.Equal(volume.DisplayPageIds[0], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[1], viewModel.CompanionPageId);
        Assert.Same(
            images[volume.DisplayPageIds[1]],
            viewModel.CompanionPageImage);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(volume.DisplayPageIds[2], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CompanionPageId);
        Assert.Same(
            images[volume.DisplayPageIds[3]],
            viewModel.CompanionPageImage);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(volume.DisplayPageIds[4], viewModel.CurrentPageId);
        Assert.Null(viewModel.CompanionPageId);
        Assert.Null(viewModel.CompanionPageImage);
        Assert.False(viewModel.NextPageCommand.CanExecute(null));
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Double_page_reading_persists_only_the_primary_page_and_switch_keeps_anchor()
    {
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png", "p5.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsDoublePageReading = true;
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(volume.DisplayPageIds[2], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CompanionPageId);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(
            volume.DisplayPageIds[2],
            Assert.Single(store.ProgressRequests).PageId);
        Assert.NotEqual(
            volume.DisplayPageIds[3],
            store.ProgressRequests[0].PageId);

        viewModel.IsSinglePageReading = true;
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(volume.DisplayPageIds[2], viewModel.CurrentPageId);
        Assert.Null(viewModel.CompanionPageId);
        Assert.Null(viewModel.CompanionPageImage);
    }

    [Fact]
    public async Task Double_page_number_and_bookmark_navigation_keep_the_primary_page()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png", "p5.png"]);
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[3],
            0.6,
            "bookmark");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png", "p5.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsDoublePageReading = true;
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);

        viewModel.ReadingPageNumberInput = "5";
        await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(volume.DisplayPageIds[4], viewModel.CurrentPageId);
        Assert.Null(viewModel.CompanionPageId);

        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        await viewModel.GoToBookmarkCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[4], viewModel.CompanionPageId);

        viewModel.IsSinglePageReading = true;
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CurrentPageId);
        Assert.Null(viewModel.CompanionPageId);
    }

    [Fact]
    public async Task Reading_bookmark_filter_preserves_identity_and_navigation()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        var first = new ComicBookmark(
            Guid.Parse("11111111-1111-4111-8111-111111111111"),
            baseVolume.DisplayPageIds[0],
            0,
            "Same name");
        var second = new ComicBookmark(
            Guid.Parse("22222222-2222-4222-8222-222222222222"),
            baseVolume.DisplayPageIds[2],
            0,
            "Same name");
        var third = new ComicBookmark(
            Guid.Parse("33333333-3333-4333-8333-333333333333"),
            baseVolume.DisplayPageIds[1],
            0,
            "Other name");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"],
            bookmarks: [first, second, third]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Guid currentPageId = viewModel.CurrentPageId!.Value;

        viewModel.BookmarkFilterText = "same";

        Assert.Equal(3, viewModel.Bookmarks.Count);
        Assert.Collection(
            viewModel.FilteredBookmarks,
            row =>
            {
                Assert.Equal(first.Id, row.Bookmark.Id);
                Assert.Equal(first.PageId, row.Bookmark.PageId);
                Assert.Equal("Page 1 of 4", row.PagePositionText);
            },
            row =>
            {
                Assert.Equal(second.Id, row.Bookmark.Id);
                Assert.Equal(second.PageId, row.Bookmark.PageId);
                Assert.Equal("Page 3 of 4", row.PagePositionText);
            });
        Assert.Equal(currentPageId, viewModel.CurrentPageId);

        viewModel.SelectedBookmark = viewModel.FilteredBookmarks[1];
        Assert.True(viewModel.GoToBookmarkCommand.CanExecute(null));
        await viewModel.GoToBookmarkCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(second.PageId, viewModel.CurrentPageId);
        int writesBeforeFilter =
            store.BookmarkRequests.Count
            + store.RenameBookmarkRequests.Count
            + store.DeletedBookmarkIds.Count
            + store.ProgressRequests.Count;

        viewModel.ClearBookmarkFilterCommand.Execute(null);
        viewModel.SelectedBookmark = viewModel.Bookmarks.Single(
            row => row.Bookmark.Id == third.Id);
        viewModel.BookmarkFilterText = "Same name";
        Assert.Null(viewModel.SelectedBookmark);
        Assert.False(viewModel.GoToBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.DeleteBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.RenameBookmarkCommand.CanExecute(null));

        viewModel.BookmarkFilterText = "no such bookmark";
        Assert.Empty(viewModel.FilteredBookmarks);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.NoMatchingBookmarksVisibility);
        Assert.Equal(
            writesBeforeFilter,
            store.BookmarkRequests.Count
            + store.RenameBookmarkRequests.Count
            + store.DeletedBookmarkIds.Count
            + store.ProgressRequests.Count);

        viewModel.ClearBookmarkFilterCommand.Execute(null);
        Assert.Equal(string.Empty, viewModel.BookmarkFilterText);
        Assert.Equal(3, viewModel.FilteredBookmarks.Count);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.NoMatchingBookmarksVisibility);
    }

    [Fact]
    public async Task Reading_bookmark_navigation_walks_filtered_order_and_exact_targets()
    {
        ReadingBookmarkNavigationFixture fixture =
            CreateReadingBookmarkNavigationFixture();
        var store = new RecordingComicStore(fixture.Volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            fixture.Volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        var selectedTargets = new List<Guid>();
        viewModel.ReadingBookmarkNavigationTargetSelected +=
            (_, target) => selectedTargets.Add(target.Bookmark.Id);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        int pageReadsAfterLoad = pages.AllOpenedPageIds.Count;
        viewModel.BookmarkFilterText = "Arc";

        Assert.Equal(
            [
                fixture.Arc24.Id,
                fixture.Arc12.Id,
                fixture.Arc19.Id,
                fixture.Arc35.Id
            ],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        Assert.Null(viewModel.SelectedBookmark);
        Assert.Equal(
            Visibility.Visible,
            viewModel.ReadingBookmarkNavigationVisibility);
        Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.Equal(string.Empty, viewModel.SelectedBookmarkPositionText);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.SelectedBookmarkPositionVisibility);
        Assert.Empty(selectedTargets);

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);

        ComicBookmarkItemViewModel first =
            viewModel.FilteredBookmarks[0];
        Assert.Same(first, viewModel.SelectedBookmark);
        Assert.Equal(fixture.Arc24.Id, first.Bookmark.Id);
        Assert.Equal(fixture.Arc24.PageId, viewModel.CurrentPageId);
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double firstOffset));
        Assert.Equal(fixture.Arc24.PageOffset, firstOffset, precision: 6);
        Assert.Contains(
            "(1 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);
        Assert.False(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(
            fixture.Arc12.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(fixture.Arc12.PageId, viewModel.CurrentPageId);
        Assert.Contains(
            "(2 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(
            fixture.Arc19.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(fixture.Arc19.PageId, viewModel.CurrentPageId);
        Assert.Contains(
            "(3 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        ComicBookmarkItemViewModel last =
            viewModel.FilteredBookmarks[3];
        Assert.Same(last, viewModel.SelectedBookmark);
        Assert.Equal(fixture.Arc35.Id, last.Bookmark.Id);
        Assert.Equal(fixture.Arc19.PageId, fixture.Arc35.PageId);
        Assert.Equal(fixture.Arc19.PageOffset, fixture.Arc35.PageOffset);
        Assert.NotEqual(fixture.Arc19.Id, fixture.Arc35.Id);
        Assert.Equal(fixture.Arc35.PageId, viewModel.CurrentPageId);
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double lastOffset));
        Assert.Equal(0.504, lastOffset, precision: 6);
        Assert.Contains(
            "(4 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));

        await viewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(
            fixture.Arc19.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(fixture.Arc19.PageId, viewModel.CurrentPageId);
        Assert.Equal(
            [
                fixture.Arc24.Id,
                fixture.Arc12.Id,
                fixture.Arc19.Id,
                fixture.Arc35.Id,
                fixture.Arc19.Id
            ],
            selectedTargets.ToArray());
        Assert.Equal(
            fixture.Volume.Bookmarks.Select(mark => mark.Id).ToArray(),
            viewModel.Bookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        Assert.True(pages.AllOpenedPageIds.Count >= pageReadsAfterLoad + 5);
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.BookmarkRequests);
        Assert.Empty(store.RenameBookmarkRequests);
        Assert.Empty(store.DeletedBookmarkIds);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Reading_bookmark_navigation_rebuilds_current_selection_not_viewport()
    {
        ReadingBookmarkNavigationFixture fixture =
            CreateReadingBookmarkNavigationFixture();
        var store = new RecordingComicStore(fixture.Volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            fixture.Volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        var selectedTargets = new List<Guid>();
        viewModel.ReadingBookmarkNavigationTargetSelected +=
            (_, target) => selectedTargets.Add(target.Bookmark.Id);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "Arc";
        ComicBookmarkItemViewModel oldNineteen =
            viewModel.FilteredBookmarks.Single(
                row => row.Bookmark.Id == fixture.Arc19.Id);
        ComicBookmarkItemViewModel oldThirtyFive =
            viewModel.FilteredBookmarks.Single(
                row => row.Bookmark.Id == fixture.Arc35.Id);
        viewModel.SelectedBookmark = oldNineteen;
        Assert.Equal(
            fixture.Volume.DisplayPageIds[0],
            viewModel.CurrentPageId);

        ComicWriteResult reordered = await store.SetOrderAsync(
            AssetId,
            fixture.Volume.SourceVersionId,
            fixture.Volume.Manifest.SourceSha256,
            fixture.Volume.OrderVersion,
            ComicOrderKind.Natural,
            fixture.Volume.DisplayPageIds,
            TestContext.Current.CancellationToken);
        Assert.True(reordered.Applied);
        viewModel.ReadingPageNumberInput = "3";
        await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        ComicBookmarkItemViewModel currentNineteen =
            viewModel.FilteredBookmarks.Single(
                row => row.Bookmark.Id == fixture.Arc19.Id);
        Assert.Equal(
            fixture.Volume.DisplayPageIds[2],
            viewModel.CurrentPageId);
        Assert.Equal(
            [
                fixture.Arc24.Id,
                fixture.Arc12.Id,
                fixture.Arc19.Id,
                fixture.Arc35.Id
            ],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        Assert.NotSame(oldNineteen, currentNineteen);
        Assert.Same(currentNineteen, viewModel.SelectedBookmark);
        Assert.Empty(selectedTargets);

        viewModel.SelectedBookmark = oldThirtyFive;
        Assert.Same(currentNineteen, viewModel.SelectedBookmark);
        Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);

        ComicBookmarkItemViewModel currentThirtyFive =
            viewModel.FilteredBookmarks.Single(
                row => row.Bookmark.Id == fixture.Arc35.Id);
        Assert.Same(currentThirtyFive, viewModel.SelectedBookmark);
        Assert.Equal([fixture.Arc35.Id], selectedTargets);
        Assert.Equal(fixture.Arc35.PageId, viewModel.CurrentPageId);
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double targetOffset));
        Assert.Equal(0.504, targetOffset, precision: 6);
        Assert.Contains(
            "(4 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));
    }

    [Fact]
    public async Task Reading_bookmark_navigation_recomputes_reordered_visible_position()
    {
        ReadingBookmarkNavigationFixture fixture =
            CreateReadingBookmarkNavigationFixture();
        var store = new RecordingComicStore(fixture.Volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            fixture.Volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        var selectedTargets = new List<Guid>();
        viewModel.ReadingBookmarkNavigationTargetSelected +=
            (_, target) => selectedTargets.Add(target.Bookmark.Id);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "Arc";
        ComicBookmarkItemViewModel oldTwentyFour =
            viewModel.FilteredBookmarks.Single(
                row => row.Bookmark.Id == fixture.Arc24.Id);
        viewModel.SelectedBookmark = oldTwentyFour;
        Assert.Equal(
            fixture.Volume.DisplayPageIds[0],
            viewModel.CurrentPageId);

        Guid[] reorderedPages =
        [
            fixture.Volume.DisplayPageIds[2],
            fixture.Volume.DisplayPageIds[1],
            fixture.Volume.DisplayPageIds[0],
            fixture.Volume.DisplayPageIds[3],
            fixture.Volume.DisplayPageIds[4]
        ];
        ComicWriteResult reordered = await store.SetOrderAsync(
            AssetId,
            fixture.Volume.SourceVersionId,
            fixture.Volume.Manifest.SourceSha256,
            fixture.Volume.OrderVersion,
            ComicOrderKind.Natural,
            reorderedPages,
            TestContext.Current.CancellationToken);
        Assert.True(reordered.Applied);
        viewModel.ReadingPageNumberInput = "3";
        await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                fixture.Arc12.Id,
                fixture.Arc19.Id,
                fixture.Arc35.Id,
                fixture.Arc24.Id
            ],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        ComicBookmarkItemViewModel currentTwentyFour =
            viewModel.FilteredBookmarks[3];
        Assert.NotSame(oldTwentyFour, currentTwentyFour);
        Assert.Same(currentTwentyFour, viewModel.SelectedBookmark);
        Assert.Equal(
            fixture.Volume.DisplayPageIds[2],
            viewModel.CurrentPageId);
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.Empty(selectedTargets);
        Assert.Contains(
            "(4 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);

        await viewModel.PreviousBookmarkCommand.ExecuteAsync(null);

        Assert.Same(
            viewModel.FilteredBookmarks[2],
            viewModel.SelectedBookmark);
        Assert.Equal(
            fixture.Arc35.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(fixture.Arc35.PageId, viewModel.CurrentPageId);
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double targetOffset));
        Assert.Equal(0.504, targetOffset, precision: 6);
        Assert.Equal([fixture.Arc35.Id], selectedTargets);
        Assert.Contains(
            "(3 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reading_bookmark_navigation_clears_with_filter_and_defaults_to_edges()
    {
        ReadingBookmarkNavigationFixture fixture =
            CreateReadingBookmarkNavigationFixture();
        var store = new RecordingComicStore(fixture.Volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            fixture.Volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        var selectedTargets = new List<Guid>();
        viewModel.ReadingBookmarkNavigationTargetSelected +=
            (_, target) => selectedTargets.Add(target.Bookmark.Id);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Guid initialPage = Assert.IsType<Guid>(viewModel.CurrentPageId);
        int initialOpens = pages.OpenCount;

        viewModel.BookmarkFilterText = "Arc";
        viewModel.SelectedBookmark = viewModel.FilteredBookmarks.Single(
            row => row.Bookmark.Id == fixture.Arc19.Id);

        Assert.Equal(initialPage, viewModel.CurrentPageId);
        Assert.Equal(initialOpens, pages.OpenCount);
        Assert.Empty(selectedTargets);
        Assert.Contains(
            "(3 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);

        viewModel.BookmarkFilterText = "Solo";
        Assert.Equal(
            [fixture.Solo17.Id, fixture.Solo41.Id],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        Assert.Null(viewModel.SelectedBookmark);
        Assert.Equal(initialPage, viewModel.CurrentPageId);

        viewModel.BookmarkFilterText = "Arc";
        Assert.Equal(
            [
                fixture.Arc24.Id,
                fixture.Arc12.Id,
                fixture.Arc19.Id,
                fixture.Arc35.Id
            ],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        Assert.Null(viewModel.SelectedBookmark);
        Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(
            fixture.Arc24.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(fixture.Arc24.PageId, viewModel.CurrentPageId);
        Assert.Contains(
            "(1 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);

        viewModel.BookmarkFilterText = "Solo";
        Assert.Null(viewModel.SelectedBookmark);
        viewModel.BookmarkFilterText = "Arc";
        Assert.Null(viewModel.SelectedBookmark);

        await viewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(
            fixture.Arc35.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(fixture.Arc35.PageId, viewModel.CurrentPageId);
        Assert.Contains(
            "(4 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);
        Assert.Equal(
            [fixture.Arc24.Id, fixture.Arc35.Id],
            selectedTargets.ToArray());

        viewModel.BookmarkFilterText = "no matching bookmark";
        Assert.Empty(viewModel.FilteredBookmarks);
        Assert.Null(viewModel.SelectedBookmark);
        Assert.False(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        int opensBeforeEmptyCommands = pages.OpenCount;
        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        await viewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(opensBeforeEmptyCommands, pages.OpenCount);
        Assert.Equal(
            [fixture.Arc24.Id, fixture.Arc35.Id],
            selectedTargets.ToArray());
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.BookmarkRequests);
        Assert.Empty(store.RenameBookmarkRequests);
        Assert.Empty(store.DeletedBookmarkIds);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Reading_bookmark_navigation_blocks_true_rename_draft_without_transfer()
    {
        ReadingBookmarkNavigationFixture fixture =
            CreateReadingBookmarkNavigationFixture();
        var store = new RecordingComicStore(fixture.Volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            fixture.Volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        var selectedTargets = new List<Guid>();
        viewModel.ReadingBookmarkNavigationTargetSelected +=
            (_, target) => selectedTargets.Add(target.Bookmark.Id);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "Arc";
        viewModel.SelectedBookmark = viewModel.FilteredBookmarks.Single(
            row => row.Bookmark.Id == fixture.Arc12.Id);
        Assert.Equal("Arc", viewModel.RenameBookmarkLabel);
        Guid initialPage = Assert.IsType<Guid>(viewModel.CurrentPageId);
        int initialOpens = pages.OpenCount;

        viewModel.RenameBookmarkLabel = "Arc2";

        Assert.False(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Visible,
            viewModel.BookmarkNavigationNoticeVisibility);
        Assert.Contains(
            "saved bookmark name",
            viewModel.BookmarkNavigationNoticeText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "(2 of 4 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);

        Task blockedNext =
            viewModel.NextBookmarkCommand.ExecuteAsync(null);
        Task blockedPrevious =
            viewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        Assert.True(blockedNext.IsCompletedSuccessfully);
        Assert.True(blockedPrevious.IsCompletedSuccessfully);
        Assert.Equal(
            fixture.Arc12.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal("Arc2", viewModel.RenameBookmarkLabel);
        Assert.Equal(initialPage, viewModel.CurrentPageId);
        Assert.Equal(initialOpens, pages.OpenCount);
        Assert.Empty(selectedTargets);
        Assert.Empty(store.RenameBookmarkRequests);
        Assert.Empty(store.BookmarkRequests);
        Assert.Empty(store.DeletedBookmarkIds);

        viewModel.RenameBookmarkLabel = "  Arc  ";
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.BookmarkNavigationNoticeVisibility);
        Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(
            fixture.Arc19.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal("Arc", viewModel.RenameBookmarkLabel);
        Assert.Equal(
            [fixture.Arc19.Id],
            selectedTargets);
        Assert.Equal(fixture.Arc19.PageId, viewModel.CurrentPageId);
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double targetOffset));
        Assert.Equal(0.504, targetOffset, precision: 6);
        Assert.DoesNotContain(
            "Arc2",
            viewModel.RenameBookmarkLabel,
            StringComparison.Ordinal);
        Assert.Empty(store.RenameBookmarkRequests);
        Assert.Empty(store.BookmarkRequests);
        Assert.Empty(store.DeletedBookmarkIds);
    }

    [Fact]
    public async Task Reading_bookmark_projection_sorts_by_current_page_offset_and_id()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["A.png", "B.png", "C.png"]);
        var id11 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000011"),
            baseVolume.DisplayPageIds[0],
            0.504,
            "Arc");
        var id12 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000012"),
            baseVolume.DisplayPageIds[1],
            0,
            "Arc");
        var id13 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000013"),
            baseVolume.DisplayPageIds[0],
            0.501,
            "Arc");
        var id14 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000014"),
            baseVolume.DisplayPageIds[2],
            0.75,
            "Tide");
        var id15 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000015"),
            baseVolume.DisplayPageIds[0],
            0.501,
            "Arc");
        ComicVolumeState volume = Volume(
            names: ["A.png", "B.png", "C.png"],
            displayIndexes: [2, 0, 1],
            bookmarks: [id14, id11, id12, id13, id15]);
        var store = new RecordingComicStore(volume);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            new RecordingComicPageSource(store.Binding),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [id14.Id, id11.Id, id12.Id, id13.Id, id15.Id],
            viewModel.Bookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());

        viewModel.BookmarkFilterText = " Arc ";

        Assert.Collection(
            viewModel.FilteredBookmarks,
            row =>
            {
                Assert.Equal(id13.Id, row.Bookmark.Id);
                Assert.Equal("Page 2 of 3", row.PagePositionText);
                Assert.Equal(
                    PercentageText(0.501),
                    row.PageOffsetText);
            },
            row =>
            {
                Assert.Equal(id15.Id, row.Bookmark.Id);
                Assert.Equal("Page 2 of 3", row.PagePositionText);
                Assert.Equal(
                    PercentageText(0.501),
                    row.PageOffsetText);
            },
            row =>
            {
                Assert.Equal(id11.Id, row.Bookmark.Id);
                Assert.Equal("Page 2 of 3", row.PagePositionText);
                Assert.Equal(
                    PercentageText(0.504),
                    row.PageOffsetText);
            },
            row =>
            {
                Assert.Equal(id12.Id, row.Bookmark.Id);
                Assert.Equal("Page 3 of 3", row.PagePositionText);
                Assert.Equal("Top of page", row.PageOffsetText);
            });
        Assert.Empty(store.BookmarkRequests);
        Assert.Empty(store.RenameBookmarkRequests);
        Assert.Empty(store.DeletedBookmarkIds);
        Assert.Empty(store.ProgressRequests);

        viewModel.IsRightToLeftReading = true;
        Assert.Equal(
            [id13.Id, id15.Id, id11.Id, id12.Id],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
    }

    [Fact]
    public void Reading_bookmark_offset_text_is_precise_bounded_and_reading_only()
    {
        IUiStringProvider strings =
            UiStringTestData.FromResources("en-US");
        Guid pageId = Guid.NewGuid();

        ComicBookmarkItemViewModel top = new(
            new ComicBookmark(Guid.NewGuid(), pageId, 0, "Top"),
            pageNumber: 1,
            pageCount: 3,
            strings,
            showReadingPageOffset: true);
        ComicBookmarkItemViewModel tiny = new(
            new ComicBookmark(Guid.NewGuid(), pageId, 0.0001, "Tiny"),
            pageNumber: 1,
            pageCount: 3,
            strings,
            showReadingPageOffset: true);
        ComicBookmarkItemViewModel firstPrecision = new(
            new ComicBookmark(Guid.NewGuid(), pageId, 0.5011, "First"),
            pageNumber: 1,
            pageCount: 3,
            strings,
            showReadingPageOffset: true);
        ComicBookmarkItemViewModel secondPrecision = new(
            new ComicBookmark(Guid.NewGuid(), pageId, 0.5012, "Second"),
            pageNumber: 1,
            pageCount: 3,
            strings,
            showReadingPageOffset: true);
        ComicBookmarkItemViewModel invalid = new(
            new ComicBookmark(Guid.NewGuid(), Guid.NewGuid(), double.NaN, "Bad"),
            pageNumber: null,
            pageCount: 3,
            strings,
            showReadingPageOffset: true);
        ComicBookmarkItemViewModel editor = new(
            new ComicBookmark(Guid.NewGuid(), pageId, 0.75, "Editor"),
            pageNumber: 1,
            pageCount: 3,
            strings,
            showReadingPageOffset: false);

        Assert.Equal("Top of page", top.PageOffsetText);
        Assert.Equal(PercentageText(0.0001), tiny.PageOffsetText);
        Assert.Equal(firstPrecision.PageOffsetText, secondPrecision.PageOffsetText);
        Assert.Equal(PercentageText(0.5011), firstPrecision.PageOffsetText);
        Assert.Equal(
            "Page position unavailable",
            invalid.PagePositionText);
        Assert.Equal(
            "In-page position unavailable",
            invalid.PageOffsetText);
        Assert.False(invalid.HasValidPageOffset);
        Assert.Equal(
            Visibility.Visible,
            top.ReadingPageOffsetVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            editor.ReadingPageOffsetVisibility);
        Assert.DoesNotContain(
            "into page",
            editor.AccessibleName,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Reading_bookmark_order_keeps_invalid_and_unmapped_rows_at_the_end()
    {
        IUiStringProvider strings =
            UiStringTestData.FromResources("en-US");
        Guid pageId = Guid.NewGuid();
        var zero = new ComicBookmarkItemViewModel(
            new ComicBookmark(Guid.NewGuid(), pageId, 0, "Zero"),
            1,
            3,
            strings,
            showReadingPageOffset: true);
        var later = new ComicBookmarkItemViewModel(
            new ComicBookmark(
                Guid.Parse("00000000-0000-0000-0000-000000000030"),
                pageId,
                0.8,
                "Later"),
            1,
            3,
            strings,
            showReadingPageOffset: true);
        var sameDisplaySecond = new ComicBookmarkItemViewModel(
            new ComicBookmark(
                Guid.Parse("00000000-0000-0000-0000-000000000020"),
                pageId,
                0.5012,
                "Same display second"),
            1,
            3,
            strings,
            showReadingPageOffset: true);
        var sameDisplayFirst = new ComicBookmarkItemViewModel(
            new ComicBookmark(
                Guid.Parse("00000000-0000-0000-0000-000000000021"),
                pageId,
                0.5011,
                "Same display first"),
            1,
            3,
            strings,
            showReadingPageOffset: true);
        var invalid = new ComicBookmarkItemViewModel(
            new ComicBookmark(Guid.NewGuid(), pageId, double.NaN, "Invalid"),
            1,
            3,
            strings,
            showReadingPageOffset: true);
        var unmapped = new ComicBookmarkItemViewModel(
            new ComicBookmark(Guid.NewGuid(), Guid.NewGuid(), 0.25, "Unmapped"),
            null,
            3,
            strings,
            showReadingPageOffset: true);
        MethodInfo orderMethod = typeof(ComicReaderViewModel)
            .GetMethod(
                "BuildReadingBookmarkOrder",
                BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                "Reading bookmark ordering method was not found.");

        ComicBookmarkItemViewModel[] ordered =
            Assert.IsType<ComicBookmarkItemViewModel[]>(
                orderMethod.Invoke(
                    null,
                    new object?[]
                    {
                        new[]
                        {
                            unmapped,
                            invalid,
                            later,
                            sameDisplaySecond,
                            sameDisplayFirst,
                            zero
                        }
                    }));

        Assert.Equal(
            sameDisplayFirst.PageOffsetText,
            sameDisplaySecond.PageOffsetText);
        Assert.Equal(
            [
                zero,
                sameDisplayFirst,
                sameDisplaySecond,
                later,
                invalid,
                unmapped
            ],
            ordered);
    }

    [Fact]
    public async Task Reading_bookmark_projection_republishes_the_same_selected_row()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        var first = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0,
            "Same name");
        var second = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[2],
            0.5,
            "Same name");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"],
            bookmarks: [first, second]);
        var store = new RecordingComicStore(volume);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            new RecordingComicPageSource(store.Binding),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "same";
        ComicBookmarkItemViewModel selected =
            viewModel.FilteredBookmarks[0];
        viewModel.SelectedBookmark = selected;
        int selectedNotifications = 0;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName
                == nameof(ComicReaderViewModel.SelectedBookmark))
            {
                selectedNotifications++;
            }
        };

        viewModel.BookmarkFilterText = "Same";

        Assert.Same(selected, viewModel.SelectedBookmark);
        Assert.True(selectedNotifications > 0);
        Assert.True(viewModel.GoToBookmarkCommand.CanExecute(null));
    }

    [Fact]
    public async Task Reading_bookmark_order_refresh_keeps_the_exact_row_and_draft()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["A.png", "B.png", "C.png"]);
        var id11 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000011"),
            baseVolume.DisplayPageIds[0],
            0.504,
            "Arc");
        var id12 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000012"),
            baseVolume.DisplayPageIds[1],
            0,
            "Arc");
        var id13 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000013"),
            baseVolume.DisplayPageIds[0],
            0.501,
            "Arc");
        var id14 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000014"),
            baseVolume.DisplayPageIds[2],
            0.75,
            "Tide");
        var id15 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000015"),
            baseVolume.DisplayPageIds[0],
            0.501,
            "Arc");
        ComicVolumeState volume = Volume(
            names: ["A.png", "B.png", "C.png"],
            displayIndexes: [2, 0, 1],
            bookmarks: [id14, id11, id12, id13, id15]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "Arc";
        ComicBookmarkItemViewModel oldThirteen =
            viewModel.FilteredBookmarks.Single(
                row => row.Bookmark.Id == id13.Id);
        ComicBookmarkItemViewModel selectedFifteen =
            viewModel.FilteredBookmarks.Single(
                row => row.Bookmark.Id == id15.Id);
        viewModel.SelectedBookmark = selectedFifteen;
        viewModel.RenameBookmarkLabel = "Peak";

        ComicWriteResult reordered = await store.SetOrderAsync(
            AssetId,
            volume.SourceVersionId,
            volume.Manifest.SourceSha256,
            volume.OrderVersion,
            ComicOrderKind.Natural,
            [
                baseVolume.DisplayPageIds[1],
                baseVolume.DisplayPageIds[0],
                baseVolume.DisplayPageIds[2]
            ],
            TestContext.Current.CancellationToken);
        Assert.True(reordered.Applied);

        viewModel.ReadingPageNumberInput = "2";
        await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [id12.Id, id13.Id, id15.Id, id11.Id],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        Assert.Equal(
            id15.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.NotEqual(
            id13.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal("Peak", viewModel.RenameBookmarkLabel);
        ComicBookmarkItemViewModel currentEleven =
            viewModel.FilteredBookmarks.Single(
                row => row.Bookmark.Id == id11.Id);
        viewModel.SelectedBookmark = currentEleven;
        viewModel.SelectedBookmark = oldThirteen;
        Assert.Same(currentEleven, viewModel.SelectedBookmark);

        await viewModel.GoToBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(baseVolume.DisplayPageIds[0], viewModel.CurrentPageId);
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double targetOffset));
        Assert.Equal(0.504, targetOffset, precision: 6);
    }

    [Fact]
    public async Task Reading_bookmark_rename_that_leaves_the_filter_clears_the_target()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["A.png", "B.png"]);
        var selected = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0.501,
            "Arc");
        var retained = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0.504,
            "Arc");
        ComicVolumeState volume = Volume(
            names: ["A.png", "B.png"],
            bookmarks: [selected, retained]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<ImageSource?>(new TestImageSource()),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "Arc";
        viewModel.SelectedBookmark = viewModel.FilteredBookmarks.Single(
            row => row.Bookmark.Id == selected.Id);
        Guid currentPageId = Assert.IsType<Guid>(viewModel.CurrentPageId);
        int progressCount = store.ProgressRequests.Count;

        viewModel.RenameBookmarkLabel = "Tide";
        await viewModel.RenameBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(
            [retained.Id],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        Assert.Null(viewModel.SelectedBookmark);
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Equal(progressCount, store.ProgressRequests.Count);
        Assert.False(viewModel.GoToBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.RenameBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.DeleteBookmarkCommand.CanExecute(null));
        Assert.Contains(
            "Comic bookmark renamed",
            viewModel.BookmarkOperationStatus,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reading_bookmark_refresh_keeps_only_a_true_rename_draft()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["A.png", "B.png"]);
        var original = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0,
            "Arc");
        ComicVolumeState volume = Volume(
            names: ["A.png", "B.png"],
            bookmarks: [original]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        Assert.Equal("Arc", viewModel.RenameBookmarkLabel);

        ComicWriteResult externalRename =
            await store.RenameBookmarkAsync(
                AssetId,
                volume.SourceVersionId,
                volume.Manifest.SourceSha256,
                viewModel.Volume!.HistoryVersion,
                original,
                "Tide",
                TestContext.Current.CancellationToken);
        Assert.True(externalRename.Applied);
        await viewModel.NextPageCommand.ExecuteAsync(null);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal("Tide", viewModel.SelectedBookmark?.Bookmark.Label);
        Assert.Equal("Tide", viewModel.RenameBookmarkLabel);

        viewModel.RenameBookmarkLabel = "Peak";
        ComicBookmark tide = Assert.Single(viewModel.Volume!.Bookmarks);
        ComicWriteResult secondExternalRename =
            await store.RenameBookmarkAsync(
                AssetId,
                volume.SourceVersionId,
                volume.Manifest.SourceSha256,
                viewModel.Volume.HistoryVersion,
                tide,
                "Wave",
                TestContext.Current.CancellationToken);
        Assert.True(secondExternalRename.Applied);
        await viewModel.PreviousPageCommand.ExecuteAsync(null);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal("Wave", viewModel.SelectedBookmark?.Bookmark.Label);
        Assert.Equal("Peak", viewModel.RenameBookmarkLabel);
    }

    [Fact]
    public async Task Reading_bookmark_navigation_keeps_double_page_primary_and_companion_semantics()
    {
        string[] names = ["p1.png", "p2.png", "p3.png", "p4.png", "p5.png"];
        ComicVolumeState baseVolume = Volume(names: names);
        var first = new ComicBookmark(
            Guid.Parse("51000000-0000-4000-8000-000000000001"),
            baseVolume.DisplayPageIds[0],
            0.6,
            "First pair");
        var second = new ComicBookmark(
            Guid.Parse("51000000-0000-4000-8000-000000000002"),
            baseVolume.DisplayPageIds[3],
            0.2,
            "Second pair");
        ComicVolumeState volume = Volume(
            names: names,
            progress: new ComicProgress(
                baseVolume.DisplayPageIds[4],
                0,
                false,
                4),
            bookmarks: [second, first]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        var selectedTargets = new List<Guid>();
        viewModel.ReadingBookmarkNavigationTargetSelected +=
            (_, target) => selectedTargets.Add(target.Bookmark.Id);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsDoublePageReading = true;
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Null(viewModel.SelectedBookmark);
        Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(
            first.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(volume.DisplayPageIds[0], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[1], viewModel.CompanionPageId);
        Assert.False(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(
            second.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[4], viewModel.CompanionPageId);
        Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));

        await viewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(
            first.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(volume.DisplayPageIds[0], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[1], viewModel.CompanionPageId);
        Assert.Equal(
            [first.Id, second.Id, first.Id],
            selectedTargets.ToArray());
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.BookmarkRequests);
        Assert.Empty(store.RenameBookmarkRequests);
        Assert.Empty(store.DeletedBookmarkIds);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Reading_bookmark_navigation_restores_exact_continuous_offset_and_progress()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        Guid bookmarkPageId = baseVolume.DisplayPageIds[2];
        var bookmark = new ComicBookmark(
            Guid.Parse("52000000-0000-4000-8000-000000000001"),
            bookmarkPageId,
            0.6,
            "Continuous adjacent");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            bookmark.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(bookmarkPageId, viewModel.CurrentPageId);
        Assert.Equal(
            bookmarkPageId,
            viewModel.ContinuousNavigationTargetPageId);
        Assert.Equal(
            0.6,
            viewModel.ContinuousNavigationTargetPageOffset,
            precision: 6);
        long requestVersion =
            viewModel.ContinuousScrollRequestVersion;
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double requestedOffset));
        Assert.Equal(0.6, requestedOffset, precision: 6);
        Assert.False(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.Contains(
            "(1 of 1 in the current filtered list)",
            viewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        Assert.True(viewModel.CompleteContinuousNavigationTarget(
            bookmarkPageId,
            requestVersion,
            actualPageOffset: 0.6));
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        ProgressRequest progress =
            Assert.Single(store.ProgressRequests);
        Assert.Equal(bookmarkPageId, progress.PageId);
        Assert.Equal(0.6, progress.PageOffset, precision: 6);
        Assert.False(progress.Completed);
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.BookmarkRequests);
        Assert.Empty(store.RenameBookmarkRequests);
        Assert.Empty(store.DeletedBookmarkIds);
    }

    [Fact]
    public async Task Reading_bookmark_navigation_rejects_busy_and_closed_sessions()
    {
        ReadingBookmarkNavigationFixture fixture =
            CreateReadingBookmarkNavigationFixture();
        var store = new RecordingComicStore(fixture.Volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            fixture.Volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        var decodeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var decodeRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int decodeCalls = 0;
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: async (content, token) =>
            {
                if (Interlocked.Increment(ref decodeCalls) == 2)
                {
                    decodeStarted.TrySetResult(true);
                    await decodeRelease.Task.WaitAsync(token);
                }
                return images[content.PageId];
            },
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        var selectedTargets = new List<Guid>();
        viewModel.ReadingBookmarkNavigationTargetSelected +=
            (_, target) => selectedTargets.Add(target.Bookmark.Id);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "Arc";
        viewModel.SelectedBookmark = viewModel.FilteredBookmarks.Single(
            row => row.Bookmark.Id == fixture.Arc12.Id);
        Guid initialPage = Assert.IsType<Guid>(viewModel.CurrentPageId);

        viewModel.ReadingPageNumberInput = "3";
        Task pageNavigation =
            viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        await decodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        int pageReadsWhileBusy = pages.AllOpenedPageIds.Count;
        Assert.False(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        Task blockedNext =
            viewModel.NextBookmarkCommand.ExecuteAsync(null);
        Task blockedPrevious =
            viewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        Assert.True(blockedNext.IsCompletedSuccessfully);
        Assert.True(blockedPrevious.IsCompletedSuccessfully);
        Assert.Equal(
            fixture.Arc12.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(initialPage, viewModel.CurrentPageId);
        Assert.Equal(pageReadsWhileBusy, pages.AllOpenedPageIds.Count);
        Assert.Empty(selectedTargets);

        decodeRelease.TrySetResult(true);
        await pageNavigation.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.Equal(
            fixture.Volume.DisplayPageIds[2],
            viewModel.CurrentPageId);
        Assert.Equal(
            fixture.Arc12.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));

        int pageReadsBeforeExplicitNext = pages.AllOpenedPageIds.Count;
        await viewModel.NextBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(
            fixture.Arc19.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(
            [fixture.Arc19.Id],
            selectedTargets);
        Assert.Equal(
            pageReadsBeforeExplicitNext + 1,
            pages.AllOpenedPageIds.Count);

        Assert.True(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.False(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.Null(viewModel.SelectedBookmark);
        Assert.Empty(viewModel.FilteredBookmarks);
        int pageReadsAfterClose = pages.AllOpenedPageIds.Count;
        Task closedNext =
            viewModel.NextBookmarkCommand.ExecuteAsync(null);
        Task closedPrevious =
            viewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        Assert.True(closedNext.IsCompletedSuccessfully);
        Assert.True(closedPrevious.IsCompletedSuccessfully);
        Assert.Equal(pageReadsAfterClose, pages.AllOpenedPageIds.Count);
        Assert.Equal(
            [fixture.Arc19.Id],
            selectedTargets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Reading_bookmark_navigation_rechecks_target_after_selection_notification(
        int notificationMode)
    {
        ReadingBookmarkNavigationFixture fixture =
            CreateReadingBookmarkNavigationFixture();
        var store = new RecordingComicStore(fixture.Volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            fixture.Volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "Arc";
        viewModel.SelectedBookmark = viewModel.FilteredBookmarks.Single(
            row => row.Bookmark.Id == fixture.Arc12.Id);
        Guid initialPage = Assert.IsType<Guid>(viewModel.CurrentPageId);
        int pageReads = pages.AllOpenedPageIds.Count;
        Action<ComicReaderViewModel, ComicBookmarkItemViewModel> handler =
            null!;
        int notifications = 0;
        Guid notifiedTarget = Guid.Empty;
        handler = (_, target) =>
        {
            notifications++;
            notifiedTarget = target.Bookmark.Id;
            viewModel.ReadingBookmarkNavigationTargetSelected -= handler;
            if (notificationMode == 0)
            {
                viewModel.BookmarkFilterText = "Solo";
            }
            else
            {
                viewModel.SelectedBookmark =
                    viewModel.FilteredBookmarks.Single(
                        row => row.Bookmark.Id == fixture.Arc35.Id);
                if (notificationMode == 2)
                {
                    viewModel.SelectedBookmark = target;
                }
            }
        };
        viewModel.ReadingBookmarkNavigationTargetSelected += handler;

        await viewModel.NextBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(1, notifications);
        Assert.Equal(fixture.Arc19.Id, notifiedTarget);
        if (notificationMode == 0)
        {
            Assert.Equal(
                [fixture.Solo17.Id, fixture.Solo41.Id],
                viewModel.FilteredBookmarks
                    .Select(row => row.Bookmark.Id)
                    .ToArray());
            Assert.Null(viewModel.SelectedBookmark);
        }
        else if (notificationMode == 1)
        {
            Assert.Equal(
                [
                    fixture.Arc24.Id,
                    fixture.Arc12.Id,
                    fixture.Arc19.Id,
                    fixture.Arc35.Id
                ],
                viewModel.FilteredBookmarks
                    .Select(row => row.Bookmark.Id)
                    .ToArray());
            Assert.Equal(
                fixture.Arc35.Id,
                viewModel.SelectedBookmark?.Bookmark.Id);
            Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
            Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));
        }
        else
        {
            Assert.Equal(
                [
                    fixture.Arc24.Id,
                    fixture.Arc12.Id,
                    fixture.Arc19.Id,
                    fixture.Arc35.Id
                ],
                viewModel.FilteredBookmarks
                    .Select(row => row.Bookmark.Id)
                    .ToArray());
            Assert.Equal(
                fixture.Arc19.Id,
                viewModel.SelectedBookmark?.Bookmark.Id);
            Assert.True(viewModel.NextBookmarkCommand.CanExecute(null));
            Assert.True(viewModel.PreviousBookmarkCommand.CanExecute(null));
        }
        Assert.Equal(initialPage, viewModel.CurrentPageId);
        Assert.Equal(pageReads, pages.AllOpenedPageIds.Count);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Reading_bookmark_navigation_aborts_when_filter_changes_during_decode()
    {
        ReadingBookmarkNavigationFixture fixture =
            CreateReadingBookmarkNavigationFixture();
        var store = new RecordingComicStore(fixture.Volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            fixture.Volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        var decodeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var decodeRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int decodeCalls = 0;
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: async (content, token) =>
            {
                if (Interlocked.Increment(ref decodeCalls) == 2)
                {
                    decodeStarted.TrySetResult(true);
                    await decodeRelease.Task.WaitAsync(token);
                }
                return images[content.PageId];
            },
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        var selectedTargets = new List<Guid>();
        viewModel.ReadingBookmarkNavigationTargetSelected +=
            (_, target) => selectedTargets.Add(target.Bookmark.Id);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.BookmarkFilterText = "Arc";
        viewModel.SelectedBookmark = viewModel.FilteredBookmarks.Single(
            row => row.Bookmark.Id == fixture.Arc12.Id);
        Guid initialPage = Assert.IsType<Guid>(viewModel.CurrentPageId);
        long initialGeneration =
            viewModel.CurrentReadingPresentationGeneration;
        int initialReads = pages.AllOpenedPageIds.Count;

        Task navigation =
            viewModel.NextBookmarkCommand.ExecuteAsync(null);
        await decodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.Equal([fixture.Arc19.Id], selectedTargets);
        Assert.Equal(initialReads + 1, pages.AllOpenedPageIds.Count);

        viewModel.BookmarkFilterText = "Solo";
        decodeRelease.TrySetResult(true);
        await navigation.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(initialPage, viewModel.CurrentPageId);
        Assert.Equal(
            initialGeneration,
            viewModel.CurrentReadingPresentationGeneration);
        Assert.Null(viewModel.SelectedBookmark);
        Assert.Equal(
            [fixture.Solo17.Id, fixture.Solo41.Id],
            viewModel.FilteredBookmarks
                .Select(row => row.Bookmark.Id)
                .ToArray());
        Assert.Empty(store.ProgressRequests);
        Assert.Equal(initialReads + 1, pages.AllOpenedPageIds.Count);
    }

    [Fact]
    public async Task Editor_bookmark_list_remains_complete_without_reading_filter()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"],
            bookmarks:
            [
                new ComicBookmark(
                    Guid.NewGuid(),
                    baseVolume.DisplayPageIds[0],
                    0,
                    "First"),
                new ComicBookmark(
                    Guid.NewGuid(),
                    baseVolume.DisplayPageIds[2],
                    0,
                    "Second")
            ]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.ReadingBookmarkFilterVisibility);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.ReadingBookmarkNavigationVisibility);
        Assert.False(viewModel.PreviousBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.NextBookmarkCommand.CanExecute(null));
        Assert.Equal(string.Empty, viewModel.SelectedBookmarkPositionText);
        Assert.Equal(string.Empty, viewModel.BookmarkNavigationNoticeText);
        int opensAfterLoad = pages.OpenCount;
        await viewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        await viewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(opensAfterLoad, pages.OpenCount);
        Assert.Empty(store.ProgressRequests);
        Assert.Same(viewModel.Bookmarks, viewModel.VisibleBookmarks);
        Assert.Equal(2, viewModel.VisibleBookmarks.Count);
        Assert.All(
            viewModel.VisibleBookmarks,
            row => Assert.Equal(
                Visibility.Collapsed,
                row.ReadingPageOffsetVisibility));
    }

    [Fact]
    public async Task Bookmark_page_position_follows_current_display_order()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0,
            "Stable page");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"],
            displayIndexes: [2, 0, 1],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            new RecordingComicPageSource(store.Binding),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicBookmarkItemViewModel row =
            Assert.Single(viewModel.Bookmarks);
        Assert.Equal(bookmark.PageId, row.Bookmark.PageId);
        Assert.Equal(2, row.PageNumber);
        Assert.Equal("Page 2 of 3", row.PagePositionText);
    }

    [Fact]
    public async Task Reading_legacy_top_bookmark_requests_zero_viewport_offset()
    {
        ComicVolumeState baseVolume = Volume(names: ["1.png", "2.png"]);
        Guid bookmarkPageId = baseVolume.DisplayPageIds[1];
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            bookmarkPageId,
            0,
            "Legacy top");
        ComicVolumeState volume = Volume(
            names: ["1.png", "2.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.Manifest.Pages.ToDictionary(
                page => page.PageId,
                _ => new TestImageSource());
        var viewModel = new ComicReaderViewModel(
            UiStringTestData.FromResources("zh-Hans"),
            new FixedComicReadingServiceFactory(
                new ComicReadingService(store, pages)),
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        await viewModel.GoToBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(bookmarkPageId, viewModel.CurrentPageId);
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double targetOffset));
        Assert.Equal(0, targetOffset);
    }

    [Fact]
    public async Task Reading_bookmark_rename_changes_only_the_label_and_preserves_state()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[1],
            0,
            "Original");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        ComicProgress progress = viewModel.Volume!.Progress;
        long orderVersion = viewModel.Volume.OrderVersion;

        store.RenameBookmarkResult = new ComicWriteResult(
            ComicWriteStatus.VersionConflict,
            viewModel.Volume);
        viewModel.RenameBookmarkLabel = "Changed";
        await viewModel.RenameBookmarkCommand.ExecuteAsync(null);
        Assert.Equal("Original", viewModel.SelectedBookmark?.Label);
        Assert.Equal(progress, viewModel.Volume.Progress);

        store.RenameBookmarkResult = null;
        store.RenameStarted = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.RenameRelease = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task rename = viewModel.RenameBookmarkCommand.ExecuteAsync(null);
        await store.RenameStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        store.RenameBookmarkResult = new ComicWriteResult(
            ComicWriteStatus.VersionConflict,
            viewModel.Volume);
        store.RenameRelease.TrySetResult(true);
        await rename;
        Assert.Equal("Original", viewModel.SelectedBookmark?.Label);

        store.RenameRelease = null;
        store.RenameStarted = null;
        store.RenameBookmarkResult = null;
        viewModel.RenameBookmarkLabel = "Renamed";
        await viewModel.RenameBookmarkCommand.ExecuteAsync(null);

        RenameBookmarkRequest request =
            Assert.Single(store.RenameBookmarkRequests);
        Assert.Equal(bookmark.Id, request.ExpectedBookmark.Id);
        Assert.Equal(bookmark.PageId, request.ExpectedBookmark.PageId);
        Assert.Equal("Original", request.ExpectedBookmark.Label);
        Assert.Equal("Renamed", request.Label);
        Assert.Equal("Renamed", viewModel.SelectedBookmark?.Label);
        Assert.Equal("Renamed", viewModel.RenameBookmarkLabel);
        Assert.Equal(progress, viewModel.Volume.Progress);
        Assert.Equal(orderVersion, viewModel.Volume.OrderVersion);
        Assert.Equal(
            bookmark.PageId,
            viewModel.Volume.Bookmarks.Single().PageId);
        Assert.Equal(
            bookmark.PageOffset,
            viewModel.Volume.Bookmarks.Single().PageOffset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reading_bookmark_rename_result_preserves_a_new_visible_draft(
        bool changeSelection)
    {
        ComicVolumeState baseVolume = Volume(
            names: ["A.png", "B.png"]);
        var submitted = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000015"),
            baseVolume.DisplayPageIds[0],
            0.501,
            "Arc");
        var other = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000013"),
            baseVolume.DisplayPageIds[0],
            0.504,
            "Arc");
        ComicVolumeState volume = Volume(
            names: ["A.png", "B.png"],
            bookmarks: [submitted, other]);
        var store = new RecordingComicStore(volume)
        {
            RenameStarted = new(
                TaskCreationOptions.RunContinuationsAsynchronously),
            RenameRelease = new(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            new RecordingComicPageSource(store.Binding),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = viewModel.Bookmarks.Single(
            row => row.Bookmark.Id == submitted.Id);
        viewModel.RenameBookmarkLabel = "Peak";

        Task rename = viewModel.RenameBookmarkCommand.ExecuteAsync(null);
        await store.RenameStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        if (changeSelection)
        {
            viewModel.SelectedBookmark = viewModel.Bookmarks.Single(
                row => row.Bookmark.Id == other.Id);
            viewModel.RenameBookmarkLabel = "New13";
        }
        else
        {
            viewModel.RenameBookmarkLabel = "New15";
        }

        store.RenameRelease.TrySetResult(true);
        await rename;

        Assert.Equal(
            "Peak",
            viewModel.Volume!.Bookmarks.Single(
                row => row.Id == submitted.Id).Label);
        Assert.Equal(
            changeSelection ? other.Id : submitted.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(
            changeSelection ? "New13" : "New15",
            viewModel.RenameBookmarkLabel);
        Assert.Contains(
            "Comic bookmark renamed",
            viewModel.BookmarkOperationStatus,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reading_bookmark_rename_result_preserves_explicit_old_baseline_input()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["A.png", "B.png"]);
        var submitted = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000015"),
            baseVolume.DisplayPageIds[0],
            0.501,
            "Arc");
        ComicVolumeState volume = Volume(
            names: ["A.png", "B.png"],
            bookmarks: [submitted]);
        var store = new RecordingComicStore(volume)
        {
            RenameStarted = new(
                TaskCreationOptions.RunContinuationsAsynchronously),
            RenameRelease = new(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            new RecordingComicPageSource(store.Binding),
            strings: UiStringTestData.FromResources("en-US"),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        viewModel.RenameBookmarkLabel = "Peak";

        Task rename = viewModel.RenameBookmarkCommand.ExecuteAsync(null);
        await store.RenameStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.RenameBookmarkLabel = "Arc";
        store.RenameRelease.TrySetResult(true);
        await rename;

        Assert.Equal(
            "Peak",
            viewModel.Volume!.Bookmarks.Single().Label);
        Assert.Equal(
            submitted.Id,
            viewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal("Arc", viewModel.RenameBookmarkLabel);
        Assert.Contains(
            "Comic bookmark renamed",
            viewModel.BookmarkOperationStatus,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reading_bookmark_rename_can_name_a_legacy_null_label()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[1],
            0.25,
            null);
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        ComicProgress progress = viewModel.Volume!.Progress;
        long orderVersion = viewModel.Volume.OrderVersion;

        viewModel.RenameBookmarkLabel = "Named legacy bookmark";
        Assert.True(viewModel.RenameBookmarkCommand.CanExecute(null));
        await viewModel.RenameBookmarkCommand.ExecuteAsync(null);

        RenameBookmarkRequest request =
            Assert.Single(store.RenameBookmarkRequests);
        Assert.Null(request.ExpectedBookmark.Label);
        Assert.Equal(bookmark.PageId, request.ExpectedBookmark.PageId);
        Assert.Equal(bookmark.PageOffset, request.ExpectedBookmark.PageOffset);
        Assert.Equal("Named legacy bookmark", request.Label);
        ComicBookmark written = Assert.Single(viewModel.Volume.Bookmarks);
        Assert.Equal(bookmark.Id, written.Id);
        Assert.Equal(bookmark.PageId, written.PageId);
        Assert.Equal(bookmark.PageOffset, written.PageOffset);
        Assert.Equal("Named legacy bookmark", written.Label);
        Assert.Equal(progress, viewModel.Volume.Progress);
        Assert.Equal(orderVersion, viewModel.Volume.OrderVersion);
    }

    [Fact]
    public async Task Reading_bookmark_rename_cancel_preserves_the_row()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png"]);
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0,
            "Original");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume)
        {
            RenameStarted = new(
                TaskCreationOptions.RunContinuationsAsynchronously),
            RenameRelease = new(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) => Task.FromResult<ImageSource?>(
                new TestImageSource()),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        viewModel.RenameBookmarkLabel = "Changed";
        Task rename = viewModel.RenameBookmarkCommand.ExecuteAsync(null);
        await store.RenameStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.RenameBookmarkCommand.Cancel();
        await rename;

        Assert.Equal("Original", viewModel.SelectedBookmark?.Label);
        Assert.Equal("Original", viewModel.Volume!.Bookmarks.Single().Label);
        Assert.Empty(store.RenameBookmarkRequests);
    }

    [Fact]
    public async Task Reading_bookmark_delete_requires_confirmation_and_deletes_only_the_selected_duplicate()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        var first = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0,
            "Same");
        var second = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[2],
            0,
            "Same");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"],
            bookmarks: [first, second]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = viewModel.Bookmarks.Single(
            item => item.Bookmark.Id == second.Id);
        await viewModel.DeleteBookmarkCommand.ExecuteAsync(null);
        Assert.Empty(store.DeletedBookmarkIds);

        ComicReaderBookmarkDeletePrompt prompt =
            Assert.IsType<ComicReaderBookmarkDeletePrompt>(
                viewModel.BeginSelectedReadingBookmarkDelete(
                    "Synthetic volume"));
        Assert.Equal("Same", prompt.BookmarkLabel);
        Assert.Equal(3, prompt.PageNumber);
        Assert.Equal(3, prompt.PageCount);
        Assert.Equal("Synthetic volume", prompt.VolumeDisplayName);
        Assert.Null(
            viewModel.BeginSelectedReadingBookmarkDelete(
                "Synthetic volume"));

        await viewModel
            .CompleteSelectedReadingBookmarkDeleteAsync(
                prompt,
                confirmed: false,
                cancellationToken:
                    TestContext.Current.CancellationToken);

        Assert.Empty(store.DeletedBookmarkIds);
        Assert.Equal(
            2,
            viewModel.Volume!.Bookmarks.Count);

        ComicReaderBookmarkDeletePrompt retry =
            Assert.IsType<ComicReaderBookmarkDeletePrompt>(
                viewModel.BeginSelectedReadingBookmarkDelete(
                    "Synthetic volume"));
        await viewModel
            .CompleteSelectedReadingBookmarkDeleteAsync(
                retry,
                confirmed: true,
                cancellationToken:
                    TestContext.Current.CancellationToken);

        Assert.Equal(
            [second.Id],
            store.DeletedBookmarkIds);
        Assert.Equal(
            first.Id,
            Assert.Single(
                viewModel.Volume!.Bookmarks).Id);

        Assert.True(
            await viewModel.CloseForShutdownAsync(
                TestContext.Current.CancellationToken));
        var reopenedPages =
            new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel reopened = CreateViewModel(
            store,
            reopenedPages,
            decodePage: (_, _) =>
                Task.FromResult<ImageSource?>(
                    new TestImageSource()),
            sessionMode: ComicReaderSessionMode.Reading);
        await reopened.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            first.Id,
            Assert.Single(reopened.Bookmarks).Bookmark.Id);
    }

    [Fact]
    public async Task Reading_bookmark_delete_intent_is_invalid_after_selection_or_close()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        ComicBookmark first = new(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0,
            "Same");
        ComicBookmark second = new(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[1],
            0,
            "Same");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"],
            bookmarks: [first, second]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<ImageSource?>(
                    new TestImageSource()),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        ComicBookmarkItemViewModel firstRow =
            viewModel.Bookmarks.Single(
                item => item.Bookmark.Id == first.Id);
        ComicBookmarkItemViewModel secondRow =
            viewModel.Bookmarks.Single(
                item => item.Bookmark.Id == second.Id);
        viewModel.SelectedBookmark = firstRow;
        ComicReaderBookmarkDeletePrompt prompt =
            Assert.IsType<ComicReaderBookmarkDeletePrompt>(
                viewModel.BeginSelectedReadingBookmarkDelete(
                    "Synthetic volume"));
        viewModel.SelectedBookmark = secondRow;
        viewModel.SelectedBookmark = firstRow;

        await viewModel
            .CompleteSelectedReadingBookmarkDeleteAsync(
                prompt,
                confirmed: true,
                cancellationToken:
                    TestContext.Current.CancellationToken);

        Assert.Empty(store.DeletedBookmarkIds);
        Assert.Contains(
            "未删除任何书签",
            viewModel.BookmarkOperationStatus);

        ComicReaderBookmarkDeletePrompt closingPrompt =
            Assert.IsType<ComicReaderBookmarkDeletePrompt>(
                viewModel.BeginSelectedReadingBookmarkDelete(
                    "Synthetic volume"));
        viewModel.StopAcceptingReadingPresentations();
        await viewModel
            .CompleteSelectedReadingBookmarkDeleteAsync(
                closingPrompt,
                confirmed: true,
                cancellationToken:
                    TestContext.Current.CancellationToken);

        Assert.Empty(store.DeletedBookmarkIds);
    }

    [Fact]
    public async Task Even_tail_companion_does_not_complete_until_final_page_is_primary()
    {
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsDoublePageReading = true;
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(volume.DisplayPageIds[2], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CompanionPageId);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        ProgressRequest primaryProgress =
            Assert.Single(store.ProgressRequests);
        Assert.Equal(volume.DisplayPageIds[2], primaryProgress.PageId);
        Assert.False(primaryProgress.Completed);

        viewModel.ReadingPageNumberInput = "4";
        await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CurrentPageId);
        Assert.Null(viewModel.CompanionPageId);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Collection(
            store.ProgressRequests,
            first =>
            {
                Assert.Equal(volume.DisplayPageIds[2], first.PageId);
                Assert.False(first.Completed);
            },
            last =>
            {
                Assert.Equal(volume.DisplayPageIds[3], last.PageId);
                Assert.True(last.Completed);
            });
    }

    [Fact]
    public async Task Continuous_page_reading_bounds_decode_window_and_records_only_visible_page()
    {
        ComicVolumeState volume = Volume(
            names:
            [
                "p1.png",
                "p2.png",
                "p3.png",
                "p4.png",
                "p5.png",
                "p6.png",
                "p7.png"
            ],
            displayIndexes: [0, 2, 4, 6, 1, 3, 5]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsSinglePageReading);
        Assert.False(viewModel.IsContinuousPageReading);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsContinuousPageReading);
        Assert.False(viewModel.IsDoublePageReading);
        Assert.Null(viewModel.CompanionPageImage);
        Assert.Equal(
            Visibility.Visible,
            viewModel.ContinuousReadingVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.PagedReadingVisibility);
        Assert.True(
            viewModel.Pages.Count(page =>
                page.ReadingImage is not null) <= 3);

        viewModel.SetContinuousVisiblePage(
            volume.DisplayPageIds[0]);
        Guid visiblePageId = volume.DisplayPageIds[4];
        viewModel.SetContinuousVisiblePage(visiblePageId);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.Equal(visiblePageId, viewModel.CurrentPageId);
        Assert.Same(
            images[visiblePageId],
            viewModel.CurrentPageImage);
        Assert.Same(
            images[visiblePageId],
            viewModel.Pages[4].ReadingImage);
        Assert.True(
            viewModel.Pages.Count(page =>
                page.ReadingImage is not null) <= 3);

        viewModel.NotifyContinuousPageImageOpened(
            visiblePageId,
            images[visiblePageId]);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        ProgressRequest progress =
            Assert.Single(store.ProgressRequests);
        Assert.Equal(visiblePageId, progress.PageId);
        Assert.Equal(0, progress.PageOffset);
        Assert.False(progress.Completed);

        viewModel.IsSinglePageReading = true;
        Assert.True(viewModel.IsSinglePageReading);
        Assert.False(viewModel.IsContinuousPageReading);
        Assert.Equal(visiblePageId, viewModel.CurrentPageId);
        Assert.Same(images[visiblePageId], viewModel.CurrentPageImage);
        Assert.DoesNotContain(
            viewModel.Pages,
            page => page.ReadingImage is not null);
    }

    [Fact]
    public async Task Continuous_programmatic_jump_rejects_an_old_visible_page_ticket()
    {
        ComicVolumeState volume = Volume(
            names:
            [
                "p1.png",
                "p2.png",
                "p3.png",
                "p4.png",
                "p5.png",
                "p6.png"
            ]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Guid oldPageId = volume.DisplayPageIds[0];
        Guid targetPageId = volume.DisplayPageIds[5];
        viewModel.ReadingPageNumberInput = "6";
        await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.Equal(targetPageId, viewModel.CurrentPageId);
        Assert.Equal(
            targetPageId,
            viewModel.ContinuousNavigationTargetPageId);

        viewModel.SetContinuousVisiblePage(oldPageId);
        Assert.Equal(targetPageId, viewModel.CurrentPageId);
        Assert.Equal(
            targetPageId,
            viewModel.ContinuousNavigationTargetPageId);

        viewModel.SetContinuousVisiblePage(targetPageId);
        Assert.Equal(targetPageId, viewModel.CurrentPageId);
        Assert.Null(viewModel.ContinuousNavigationTargetPageId);

        Guid manualPageId = volume.DisplayPageIds[1];
        viewModel.SetContinuousVisiblePage(manualPageId);
        Assert.Equal(manualPageId, viewModel.CurrentPageId);
    }

    [Fact]
    public async Task Continuous_reading_bookmark_restores_its_page_local_offset()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        Guid bookmarkPageId = baseVolume.DisplayPageIds[2];
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            bookmarkPageId,
            0.6,
            "Continuous position");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);

        await viewModel.GoToBookmarkCommand.ExecuteAsync(null);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.Equal(bookmarkPageId, viewModel.CurrentPageId);
        Assert.Equal(
            bookmarkPageId,
            viewModel.ContinuousNavigationTargetPageId);
        Assert.Equal(
            0.6,
            viewModel.ContinuousNavigationTargetPageOffset,
            precision: 6);
        long requestVersion =
            viewModel.ContinuousScrollRequestVersion;
        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double requestedOffset));
        Assert.Equal(0.6, requestedOffset, precision: 6);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);

        Assert.True(viewModel.CompleteContinuousNavigationTarget(
            bookmarkPageId,
            requestVersion,
            actualPageOffset: 0.6));
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Null(viewModel.ContinuousNavigationTargetPageId);
        ProgressRequest progress =
            Assert.Single(store.ProgressRequests);
        Assert.Equal(bookmarkPageId, progress.PageId);
        Assert.Equal(0.6, progress.PageOffset, precision: 6);
        Assert.False(progress.Completed);
    }

    [Fact]
    public async Task
        Continuous_bookmark_user_cancel_discards_the_pending_nonzero_restore()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        Guid bookmarkPageId = baseVolume.DisplayPageIds[2];
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            bookmarkPageId,
            0.8,
            "Cancel exact restore");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        await viewModel.GoToBookmarkCommand.ExecuteAsync(null);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.Equal(bookmarkPageId, viewModel.CurrentPageId);
        Assert.Equal(
            bookmarkPageId,
            viewModel.ContinuousNavigationTargetPageId);
        Assert.Equal(
            0.8,
            viewModel.ContinuousNavigationTargetPageOffset,
            precision: 6);
        long cancelledVersion =
            viewModel.ContinuousScrollRequestVersion;
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);

        Assert.True(viewModel.CancelContinuousNavigationTarget(
            bookmarkPageId,
            cancelledVersion));
        Assert.False(viewModel.CompleteContinuousNavigationTarget(
            bookmarkPageId,
            cancelledVersion,
            actualPageOffset: 0.8));
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        ProgressRequest cancelledProgress =
            Assert.Single(store.ProgressRequests);
        Assert.Equal(bookmarkPageId, cancelledProgress.PageId);
        Assert.Equal(0, cancelledProgress.PageOffset);

        Guid nextPageId = volume.DisplayPageIds[3];
        viewModel.ReadingPageNumberInput = "4";
        await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        long nextVersion = viewModel.ContinuousScrollRequestVersion;
        Assert.True(nextVersion > cancelledVersion);
        Assert.Equal(
            nextPageId,
            viewModel.CurrentPageId);
        Assert.True(viewModel.IsContinuousPageReading);
        Assert.False(viewModel.CompleteContinuousNavigationTarget(
            bookmarkPageId,
            cancelledVersion,
            actualPageOffset: 0.8));
    }

    [Fact]
    public async Task
        Keyboard_gesture_cancels_published_target_before_native_pending_exists()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        Guid bookmarkPageId = baseVolume.DisplayPageIds[2];
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            bookmarkPageId,
            0.8,
            "Keyboard cancellation");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);

        VirtualKey[] cancellationKeys =
        [
            VirtualKey.Up,
            VirtualKey.Down,
            VirtualKey.PageUp,
            VirtualKey.PageDown,
            VirtualKey.Home,
            VirtualKey.End,
            VirtualKey.Left,
            VirtualKey.Right
        ];
        foreach (VirtualKey key in cancellationKeys)
        {
            viewModel.ReadingPageNumberInput = "1";
            await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
            await viewModel.WaitForContinuousPageIdleAsync(
                    TestContext.Current.CancellationToken)
                .WaitAsync(
                    TimeSpan.FromSeconds(5),
                    TestContext.Current.CancellationToken);
            Assert.True(
                viewModel.CancelLatestContinuousNavigationTarget());

            await viewModel.GoToBookmarkCommand.ExecuteAsync(null);
            await viewModel.WaitForContinuousPageIdleAsync(
                    TestContext.Current.CancellationToken)
                .WaitAsync(
                    TimeSpan.FromSeconds(5),
                    TestContext.Current.CancellationToken);

            Guid publishedPageId =
                Assert.IsType<Guid>(
                    viewModel.ContinuousNavigationTargetPageId);
            long publishedVersion =
                viewModel.ContinuousScrollRequestVersion;
            Assert.Equal(bookmarkPageId, publishedPageId);
            Assert.Equal(
                0.8,
                viewModel.ContinuousNavigationTargetPageOffset,
                precision: 6);

            // The dispatcher callback that creates the native pending ticket
            // has deliberately not run yet: this is the pre-pending window
            // reported by review.
            Assert.True(
                NativeComicReaderControl
                    .CancelPublishedContinuousNavigationForKeyboardGesture(
                        viewModel,
                        key));
            Assert.False(
                NativeComicReaderControl
                    .TryResolveQueuedContinuousNavigationRestore(
                        viewModel,
                        viewModel,
                        publishedPageId,
                        publishedVersion,
                        out _));
            Assert.False(viewModel.CompleteContinuousNavigationTarget(
                publishedPageId,
                publishedVersion,
                actualPageOffset: 0.8));
            Assert.Null(viewModel.ContinuousNavigationTargetPageId);

            await viewModel.WaitForReadingPresentationIdleAsync(
                TestContext.Current.CancellationToken);
        }

        Assert.DoesNotContain(
            store.ProgressRequests,
            progress => Math.Abs(progress.PageOffset - 0.8) < 0.000001);
    }

    [Fact]
    public async Task
        Continuous_bookmark_save_uses_the_current_page_viewport_without_progress_write()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        Guid bookmarkPageId = baseVolume.DisplayPageIds[2];
        var existing = new ComicBookmark(
            Guid.NewGuid(),
            baseVolume.DisplayPageIds[0],
            0.2,
            "Existing chapter bookmark");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"],
            bookmarks: [existing],
            progress: new ComicProgress(
                bookmarkPageId,
                0,
                false,
                4));
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        _ = viewModel.CancelLatestContinuousNavigationTarget();
        Assert.Equal(bookmarkPageId, viewModel.CurrentPageId);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        int progressBefore = store.ProgressRequests.Count;
        long presentationGeneration =
            viewModel.CurrentReadingPresentationGeneration;
        ImageSource? presentedImage = viewModel.CurrentPageImage;
        Assert.True(
            viewModel.NotifyContinuousBookmarkViewportOffset(
                presentationGeneration,
                bookmarkPageId,
                presentedImage,
                0.62),
            "The current primary page viewport should be accepted.");
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(progressBefore, store.ProgressRequests.Count);

        viewModel.NewBookmarkLabel = "Continuous MIDDLE";
        await viewModel.SaveBookmarkCommand.ExecuteAsync(null);

        BookmarkRequest saved = Assert.Single(store.BookmarkRequests);
        Assert.Equal(bookmarkPageId, saved.Bookmark.PageId);
        Assert.Equal(0.62, saved.Bookmark.PageOffset, precision: 6);
        Assert.Equal("Continuous MIDDLE", saved.Bookmark.Label);

        viewModel = CreateViewModel(
            store,
            new RecordingComicPageSource(store.Binding),
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Assert.Contains(
            viewModel.Bookmarks,
            item => item.Bookmark.Id == existing.Id
                && item.Bookmark.PageOffset == 0.2);
        ComicBookmarkItemViewModel savedItem = Assert.Single(
            viewModel.Bookmarks,
            item => item.Bookmark.Label == "Continuous MIDDLE");
        Assert.Equal(bookmarkPageId, savedItem.Bookmark.PageId);
        Assert.Equal(
            0.62,
            savedItem.Bookmark.PageOffset,
            precision: 6);
    }

    [Fact]
    public async Task
        Continuous_bookmark_save_rejects_missing_stale_and_invalidated_viewports()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        Guid pageId = baseVolume.DisplayPageIds[1];
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"],
            progress: new ComicProgress(
                pageId,
                0,
                false,
                4));
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                id => id,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        _ = viewModel.CancelLatestContinuousNavigationTarget();
        Assert.Equal(pageId, viewModel.CurrentPageId);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        viewModel.NewBookmarkLabel = "Settled retry";
        await viewModel.SaveBookmarkCommand.ExecuteAsync(null);
        Assert.Empty(store.BookmarkRequests);
        Assert.Contains(
            "尚未稳定",
            viewModel.BookmarkOperationStatus,
            StringComparison.Ordinal);

        long presentationGeneration =
            viewModel.CurrentReadingPresentationGeneration;
        ImageSource? presentedImage = viewModel.CurrentPageImage;
        Assert.False(viewModel.NotifyContinuousBookmarkViewportOffset(
            presentationGeneration - 1,
            pageId,
            presentedImage,
            0.45));
        Assert.False(viewModel.NotifyContinuousBookmarkViewportOffset(
            presentationGeneration,
            pageId,
            presentedImage,
            double.NaN));
        Assert.True(
            viewModel.NotifyContinuousBookmarkViewportOffset(
                presentationGeneration,
                pageId,
                presentedImage,
                0.45),
            "A newly settled viewport should be retryable.");
        viewModel.InvalidateContinuousBookmarkViewportOffset();
        await viewModel.SaveBookmarkCommand.ExecuteAsync(null);
        Assert.Empty(store.BookmarkRequests);

        Assert.True(viewModel.NotifyContinuousBookmarkViewportOffset(
            presentationGeneration,
            pageId,
            presentedImage,
            0.45));
        await viewModel.SaveBookmarkCommand.ExecuteAsync(null);
        BookmarkRequest retried = Assert.Single(store.BookmarkRequests);
        Assert.Equal(0.45, retried.Bookmark.PageOffset, precision: 6);
    }

    [Fact]
    public async Task
        Continuous_bookmark_save_accepts_an_observed_short_page_zero()
    {
        ComicVolumeState volume = Volume(
            names: ["short-1.png", "short-2.png"]);
        Guid pageId = volume.DisplayPageIds[0];
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        _ = viewModel.CancelLatestContinuousNavigationTarget();
        viewModel.SetContinuousVisiblePage(pageId);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        _ = viewModel.CancelLatestContinuousNavigationTarget();
        Assert.Equal(pageId, viewModel.CurrentPageId);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.NotifyContinuousBookmarkViewportOffset(
            viewModel.CurrentReadingPresentationGeneration,
            pageId,
            viewModel.CurrentPageImage,
            0));
        viewModel.NewBookmarkLabel = "Short top";
        await viewModel.SaveBookmarkCommand.ExecuteAsync(null);

        BookmarkRequest saved = Assert.Single(store.BookmarkRequests);
        Assert.Equal(pageId, saved.Bookmark.PageId);
        Assert.Equal(0, saved.Bookmark.PageOffset);
    }

    [Fact]
    public async Task Continuous_reading_discards_a_late_old_bookmark_restore()
    {
        ComicVolumeState baseVolume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        Guid bookmarkPageId = baseVolume.DisplayPageIds[0];
        Guid otherPageId = baseVolume.DisplayPageIds[2];
        var bookmark = new ComicBookmark(
            Guid.NewGuid(),
            bookmarkPageId,
            0.7,
            "Late target");
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"],
            bookmarks: [bookmark]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        await viewModel.GoToBookmarkCommand.ExecuteAsync(null);
        long firstVersion = viewModel.ContinuousScrollRequestVersion;
        long firstPresentationGeneration =
            viewModel.CurrentReadingPresentationGeneration;
        ImageSource? firstImage = viewModel.CurrentPageImage;

        viewModel.ReadingPageNumberInput = "3";
        await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        Assert.Equal(otherPageId, viewModel.CurrentPageId);
        long middleVersion =
            viewModel.ContinuousScrollRequestVersion;

        await viewModel.GoToBookmarkCommand.ExecuteAsync(null);
        long currentVersion =
            viewModel.ContinuousScrollRequestVersion;
        Assert.Equal(bookmarkPageId, viewModel.CurrentPageId);
        Assert.True(currentVersion > middleVersion);
        Assert.True(middleVersion > firstVersion);

        Assert.False(viewModel.CompleteContinuousNavigationTarget(
            bookmarkPageId,
            firstVersion,
            actualPageOffset: 0.7));
        Assert.False(viewModel.CompleteContinuousNavigationTarget(
            bookmarkPageId,
            middleVersion,
            actualPageOffset: 0.7));
        viewModel.NotifyReadingPageViewportTargetFailed(
            firstPresentationGeneration,
            firstImage);
        Assert.Equal(
            currentVersion,
            viewModel.ContinuousScrollRequestVersion);
        Assert.Equal(
            bookmarkPageId,
            viewModel.ContinuousNavigationTargetPageId);
        Assert.True(
            viewModel.CancelLatestContinuousNavigationTarget());
        Assert.Null(viewModel.ContinuousNavigationTargetPageId);
        Assert.False(viewModel.CompleteContinuousNavigationTarget(
            bookmarkPageId,
            currentVersion,
            actualPageOffset: 0.7));
    }

    [Fact]
    public async Task Continuous_window_discards_pages_outside_the_previous_neighborhood()
    {
        ComicVolumeState volume = Volume(
            names: Enumerable.Range(1, 20)
                .Select(index => $"p{index}.png")
                .ToArray());
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        viewModel.SetContinuousVisiblePage(
            volume.DisplayPageIds[0]);
        viewModel.SetContinuousVisiblePage(
            volume.DisplayPageIds[10]);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.True(
            viewModel.Pages.Count(page =>
                page.ReadingImage is not null) <= 3);
        Assert.Null(viewModel.Pages[0].ReadingImage);
        Assert.NotNull(viewModel.Pages[10].ReadingImage);

        viewModel.SetContinuousVisiblePage(
            volume.DisplayPageIds[18]);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.True(
            viewModel.Pages.Count(page =>
                page.ReadingImage is not null) <= 3);
        Assert.Null(viewModel.Pages[10].ReadingImage);
        Assert.NotNull(viewModel.Pages[18].ReadingImage);
    }

    [Fact]
    public async Task Continuous_page_late_decode_cannot_replace_a_new_visible_page()
    {
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png", "p5.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var oldPageGate = new TaskCompletionSource<ImageSource?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var oldDecodeStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, cancellationToken) =>
                content.PageId == volume.DisplayPageIds[1]
                    ? StartLateDecode(cancellationToken)
                    : Task.FromResult<ImageSource?>(
                        images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        Task<ImageSource?> StartLateDecode(
            CancellationToken cancellationToken)
        {
            oldDecodeStarted.TrySetResult();
            return oldPageGate.Task.WaitAsync(
                cancellationToken);
        }

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await oldDecodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        viewModel.SetContinuousVisiblePage(
            volume.DisplayPageIds[0]);
        Guid newerPageId = volume.DisplayPageIds[3];
        viewModel.SetContinuousVisiblePage(newerPageId);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        oldPageGate.SetResult(images[volume.DisplayPageIds[1]]);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal(newerPageId, viewModel.CurrentPageId);
        Assert.Same(images[newerPageId], viewModel.CurrentPageImage);
        Assert.DoesNotContain(
            viewModel.Pages,
            page => page.PageId == volume.DisplayPageIds[1]
                && ReferenceEquals(
                    page.ReadingImage,
                    images[volume.DisplayPageIds[1]]));
    }

    [Fact]
    public async Task Closing_cancels_a_pending_continuous_page_before_session_disposal()
    {
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var decodeStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: async (content, cancellationToken) =>
            {
                if (content.PageId == volume.DisplayPageIds[1])
                {
                    decodeStarted.TrySetResult();
                    await Task.Delay(
                        Timeout.InfiniteTimeSpan,
                        cancellationToken);
                }

                return images[content.PageId];
            },
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await decodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(1, pages.DisposeCount);
        Assert.Empty(store.ProgressRequests);
        Assert.DoesNotContain(
            viewModel.Pages,
            page => page.ReadingImage is not null);
    }

    [Fact]
    public async Task Continuous_page_failure_keeps_neighboring_pages_navigable()
    {
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    content.PageId == volume.DisplayPageIds[1]
                        ? null
                        : images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsContinuousPageReading = true;
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        viewModel.SetContinuousVisiblePage(
            volume.DisplayPageIds[0]);
        Guid failedPageId = volume.DisplayPageIds[1];
        viewModel.SetContinuousVisiblePage(failedPageId);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        Assert.Equal(failedPageId, viewModel.CurrentPageId);
        Assert.Null(viewModel.CurrentPageImage);
        Assert.True(
            viewModel.Pages[1].ReadingImageUnavailable);
        Assert.NotNull(viewModel.Pages[2].ReadingImage);

        Guid recoveredPageId = volume.DisplayPageIds[2];
        viewModel.SetContinuousVisiblePage(recoveredPageId);
        await viewModel.WaitForContinuousPageIdleAsync(
                TestContext.Current.CancellationToken)
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        Assert.Equal(recoveredPageId, viewModel.CurrentPageId);
        Assert.Same(
            images[recoveredPageId],
            viewModel.CurrentPageImage);
    }

    [Fact]
    public async Task Companion_page_failure_does_not_remove_or_persist_the_primary_page()
    {
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var primary = new TestImageSource();
        var tail = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    content.PageId == volume.DisplayPageIds[0]
                        ? primary
                        : content.PageId == volume.DisplayPageIds[2]
                            ? tail
                            : null),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsDoublePageReading = true;
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Same(primary, viewModel.CurrentPageImage);
        Assert.Null(viewModel.CompanionPageImage);
        Assert.Equal(volume.DisplayPageIds[0], viewModel.CurrentPageId);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Null(viewModel.CompanionPageId);
        Assert.Same(tail, viewModel.CurrentPageImage);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            volume.DisplayPageIds[2],
            Assert.Single(store.ProgressRequests).PageId);
    }

    [Fact]
    public async Task Late_companion_page_cannot_replace_the_current_spread()
    {
        ComicVolumeState volume = Volume(
            names: ["p1.png", "p2.png", "p3.png", "p4.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var oldCompanionGate = new TaskCompletionSource<ImageSource?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, cancellationToken) =>
                content.PageId == volume.DisplayPageIds[1]
                    ? oldCompanionGate.Task.WaitAsync(cancellationToken)
                    : Task.FromResult<ImageSource?>(
                        images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsDoublePageReading = true;
        await WaitUntilAsync(
            () => pages.AllOpenedPageIds.Contains(
                volume.DisplayPageIds[1]),
            TestContext.Current.CancellationToken);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(volume.DisplayPageIds[2], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CompanionPageId);
        Assert.Same(
            images[volume.DisplayPageIds[3]],
            viewModel.CompanionPageImage);

        oldCompanionGate.SetResult(images[volume.DisplayPageIds[1]]);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal(volume.DisplayPageIds[2], viewModel.CurrentPageId);
        Assert.Equal(volume.DisplayPageIds[3], viewModel.CompanionPageId);
        Assert.Same(
            images[volume.DisplayPageIds[3]],
            viewModel.CompanionPageImage);
    }

    [Fact]
    public async Task Closing_cancels_a_pending_companion_before_session_disposal()
    {
        ComicVolumeState volume = Volume(names: ["p1.png", "p2.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: async (content, cancellationToken) =>
            {
                if (content.PageId == volume.DisplayPageIds[1])
                {
                    await Task.Delay(
                        Timeout.InfiniteTimeSpan,
                        cancellationToken);
                }

                return images[content.PageId];
            },
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsDoublePageReading = true;
        await WaitUntilAsync(
            () => pages.AllOpenedPageIds.Contains(
                volume.DisplayPageIds[1]),
            TestContext.Current.CancellationToken);

        Assert.True(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Null(viewModel.CompanionPageId);
        Assert.Null(viewModel.CompanionPageImage);
        Assert.Equal(1, pages.DisposeCount);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Companion_page_close_failure_keeps_the_session_release_unknown()
    {
        ComicVolumeState volume = Volume(names: ["p1.png", "p2.png"]);
        var store = new RecordingComicStore(volume);
        bool pageCloseFailed = false;
        var pages = new RecordingComicPageSource(
            store.Binding,
            disposeAsync: () => pageCloseFailed
                ? ValueTask.FromException(new IOException(
                    "fixture companion page close unknown"))
                : ValueTask.CompletedTask,
            openPage: (pageId, _) =>
            {
                Stream stream = pageId == volume.DisplayPageIds[1]
                    ? new FailingDisposeReadStream(
                        () => pageCloseFailed = true)
                    : new MemoryStream(
                        new byte[] { 1 },
                        writable: false);
                return Task.FromResult(new ComicPageContent(
                    pageId,
                    ComicImageFormat.Png,
                    1,
                    1,
                    stream));
            });
        Dictionary<Guid, TestImageSource> images =
            volume.DisplayPageIds.ToDictionary(
                pageId => pageId,
                _ => new TestImageSource());
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (content, _) =>
                Task.FromResult<ImageSource?>(
                    images[content.PageId]),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.IsDoublePageReading = true;
        await viewModel.WaitForCompanionPageIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.True(pageCloseFailed);
        Assert.IsType<TestImageSource>(viewModel.CurrentPageImage);
        Assert.False(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);
        Assert.False(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Null(viewModel.CompanionPageId);
        Assert.Null(viewModel.CompanionPageImage);
    }

    [Fact]
    public async Task Page_layout_choice_is_ignored_outside_reading_mode()
    {
        foreach (ComicReaderSessionMode mode in
                 new[]
                 {
                     ComicReaderSessionMode.Preview,
                     ComicReaderSessionMode.Editor
                 })
        {
            ComicVolumeState volume = Volume();
            var store = new RecordingComicStore(volume);
            var pages = new RecordingComicPageSource(store.Binding);
            ComicReaderViewModel viewModel = CreateViewModel(
                store,
                pages,
                sessionMode: mode);

            await viewModel.LoadAsync(
                AssetId,
                TestContext.Current.CancellationToken);
            viewModel.IsDoublePageReading = true;
            viewModel.IsContinuousPageReading = true;

            Assert.True(viewModel.IsSinglePageReading);
            Assert.False(viewModel.IsDoublePageReading);
            Assert.False(viewModel.IsContinuousPageReading);
            Assert.Null(viewModel.CompanionPageImage);
            Assert.Equal(
                Visibility.Collapsed,
                viewModel.ReadingPageToolsVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                viewModel.ReadingFitWidthVisibility);
        }
    }

    [Fact]
    public async Task Reading_persists_only_after_activation_and_image_opened()
    {
        ComicVolumeState volume = Volume(
            progress: new ComicProgress(null, 0, false, 4));
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var progressStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.ProgressStarted = progressStarted;
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Empty(store.ProgressRequests);
        Assert.Equal("正在等待页面显示。", viewModel.StatusMessage);
        Assert.Equal(
            Visibility.Visible,
            viewModel.ReadingStatusVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.NonReadingStatusVisibility);

        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Empty(store.ProgressRequests);
        Assert.Equal(
            "页面已显示，正在保存阅读位置。",
            viewModel.StatusMessage);

        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await progressStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        ProgressRequest progress = Assert.Single(store.ProgressRequests);
        Assert.Equal(volume.DisplayPageIds[0], progress.PageId);
        Assert.False(progress.Completed);
        await WaitUntilAsync(
            () => viewModel.StatusMessage == "漫画阅读位置已保存。",
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Reading_resume_offset_is_not_overwritten_before_viewport_position_is_settled()
    {
        ComicVolumeState initial = Volume();
        Guid resumedPageId = initial.DisplayPageIds[0];
        ComicVolumeState volume = Volume(
            progress: new ComicProgress(
                resumedPageId,
                0.6,
                false,
                4));
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.TryGetReadingViewportTarget(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            out double resumeOffset));
        Assert.Equal(0.6, resumeOffset);

        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyReadingPageViewportOffset(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            0,
            settled: false);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Empty(store.ProgressRequests);
        viewModel.StopAcceptingReadingPresentations();
        Assert.True(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Reading_confirmed_user_top_during_resume_persists_zero()
    {
        ComicVolumeState initial = Volume();
        Guid resumedPageId = initial.DisplayPageIds[0];
        ComicVolumeState volume = Volume(
            progress: new ComicProgress(
                resumedPageId,
                0.6,
                false,
                4));
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        Assert.Empty(store.ProgressRequests);

        viewModel.NotifyReadingPageViewportOffset(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            0);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        ProgressRequest progress = Assert.Single(store.ProgressRequests);
        Assert.Equal(resumedPageId, progress.PageId);
        Assert.Equal(0, progress.PageOffset);
        Assert.False(progress.Completed);
    }

    [Fact]
    public async Task Reading_close_persists_the_last_confirmed_offset_without_scroll_write_churn()
    {
        ComicVolumeState initial = Volume();
        Guid resumedPageId = initial.DisplayPageIds[0];
        ComicVolumeState volume = Volume(
            progress: new ComicProgress(
                resumedPageId,
                0.6,
                false,
                4));
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        viewModel.NotifyReadingPageViewportOffset(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            0.6);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Empty(store.ProgressRequests);

        viewModel.NotifyReadingPageViewportOffset(
            viewModel.CurrentReadingPresentationGeneration,
            viewModel.CurrentPageImage,
            0.8);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Empty(store.ProgressRequests);

        viewModel.StopAcceptingReadingPresentations();
        Assert.True(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));

        ProgressRequest progress = Assert.Single(store.ProgressRequests);
        Assert.Equal(resumedPageId, progress.PageId);
        Assert.Equal(0.8, progress.PageOffset);
        Assert.False(progress.Completed);
    }

    [Fact]
    public async Task Reading_retry_preserves_waiting_for_display_status()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var image = new TestImageSource();
        int decodeCount = 0;
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(
                    decodeCount++ == 0 ? null : image),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Assert.Null(viewModel.CurrentPageImage);
        Assert.True(
            viewModel.RetryCurrentPageCommand.CanExecute(null));

        await viewModel.RetryCurrentPageCommand.ExecuteAsync(null);

        Assert.Same(image, viewModel.CurrentPageImage);
        Assert.Equal("正在等待页面显示。", viewModel.StatusMessage);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Reading_image_failure_rejects_pending_presentation()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Assert.Equal("正在等待页面显示。", viewModel.StatusMessage);
        long presentationGeneration =
            viewModel.CurrentReadingPresentationGeneration;

        viewModel.NotifyPagePresentationFailed(
            presentationGeneration - 1,
            image);
        Assert.Equal("正在等待页面显示。", viewModel.StatusMessage);

        viewModel.NotifyPagePresentationFailed(
            presentationGeneration,
            image);
        viewModel.NotifyPageImageOpened(
            presentationGeneration,
            image);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);

        Assert.Null(viewModel.CurrentPageImage);
        Assert.Equal<Guid?>(
            volume.DisplayPageIds[0],
            viewModel.CurrentPageId);
        Assert.True(
            viewModel.RetryCurrentPageCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Visible,
            viewModel.PageRetryVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReadingStatusVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.NonReadingStatusVisibility);
        Assert.Equal(
            "无法显示当前漫画页面。请重试此页。",
            viewModel.StatusMessage);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Close_intent_keeps_already_submitted_reading_receipt()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var progressStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var progressRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.ProgressStarted = progressStarted;
        store.ProgressRelease = progressRelease;
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await viewModel.NextPageCommand.ExecuteAsync(null);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await progressStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.Equal(
            "页面已显示，正在保存阅读位置。",
            viewModel.StatusMessage);

        viewModel.StopAcceptingReadingPresentations();
        Task<bool> closing = viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken);
        progressRelease.TrySetResult(true);
        Assert.True(await closing);

        ComicVolumeState receipt = Assert.IsType<ComicVolumeState>(
            viewModel.LastCommittedReadingVolume);
        Assert.Equal(
            volume.DisplayPageIds[1],
            receipt.Progress.CurrentPageId);
        Assert.True(receipt.Progress.IsCompleted);
        Assert.Equal(1, pages.DisposeCount);
    }

    [Fact]
    public async Task Late_previous_image_event_cannot_confirm_new_page()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var imageOpened = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.ProgressStarted = imageOpened;
        var imageA = new TestImageSource();
        var imageB = new TestImageSource();
        int decodeCount = 0;
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(
                    decodeCount++ == 0 ? imageA : imageB),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        long firstPresentationGeneration =
            viewModel.CurrentReadingPresentationGeneration;
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        await viewModel.NextPageCommand.ExecuteAsync(null);

        viewModel.NotifyPageImageOpened(imageA);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Empty(store.ProgressRequests);
        Assert.False(imageOpened.Task.IsCompleted);

        viewModel.NotifyPageImageOpened(
            firstPresentationGeneration,
            imageB);
        await viewModel.WaitForReadingPresentationIdleAsync(
            TestContext.Current.CancellationToken);
        Assert.Empty(store.ProgressRequests);

        viewModel.NotifyPageImageOpened(imageB);
        await imageOpened.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.Equal(
            volume.DisplayPageIds[1],
            Assert.Single(store.ProgressRequests).PageId);
    }

    [Fact]
    public async Task Editor_ownership_blocks_inspector_writes_but_preview_can_navigate()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var admission = new ComicReaderWriteAdmission();
        IUiStringProvider strings = new ComicReaderAdmissionStrings(
            UiStringTestData.FromResources("zh-Hans"));
        ComicReaderViewModel inspector = CreateViewModel(
            store,
            pages,
            strings: strings,
            writeAdmission: admission,
            sessionMode: ComicReaderSessionMode.Preview);
        await inspector.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        await using (await admission.AcquireEditorAsync(
            AssetId,
            TestContext.Current.CancellationToken))
        {
            ComicReaderViewModel editor = CreateViewModel(
                store,
                pages,
                strings: strings,
                writeAdmission: admission,
                isEditorSession: true);
            await editor.LoadAsync(
                AssetId,
                TestContext.Current.CancellationToken);

            Guid inspectorPage = Assert.IsType<Guid>(
                inspector.CurrentPageId);
            int openedBeforeInspector = pages.OpenCount;
            await inspector.NextPageCommand.ExecuteAsync(null);
            Assert.NotEqual<Guid?>(
                inspectorPage,
                inspector.CurrentPageId);
            Assert.Equal(
                volume.DisplayPageIds[1],
                inspector.CurrentPageId);
            Assert.Equal(openedBeforeInspector, pages.OpenCount);
            Assert.Contains(
                volume.DisplayPageIds[1],
                pages.AllOpenedPageIds);
            Assert.Empty(store.ProgressRequests);

            int beforeInspector = store.OrderRequests.Count;
            await inspector.SetNaturalOrderCommand.ExecuteAsync(null);
            Assert.Equal(beforeInspector, store.OrderRequests.Count);
            Assert.Equal(
                "The comic editor owns this comic.",
                inspector.StatusMessage);

            inspector.NewBookmarkLabel = "blocked";
            await inspector.SaveBookmarkCommand.ExecuteAsync(null);
            Assert.Empty(store.BookmarkRequests);

            await editor.SetNaturalOrderCommand.ExecuteAsync(null);
            Assert.Equal(beforeInspector + 1, store.OrderRequests.Count);
            await editor.NextPageCommand.ExecuteAsync(null);
            Assert.Empty(store.ProgressRequests);
            Assert.Equal(
                Visibility.Visible,
                editor.EditorToolsVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                editor.ReaderLaunchVisibility);
            Assert.Equal(
                Visibility.Visible,
                editor.NavigationToolsVisibility);
            Assert.Equal(
                Visibility.Visible,
                editor.BookmarkToolsVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.EditorToolsVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.NavigationToolsVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.BookmarkToolsVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                inspector.ReadingProgressVisibility);
            Assert.Equal(
                Visibility.Visible,
                inspector.ReaderLaunchVisibility);
        }
    }

    [Fact]
    public async Task Preview_projects_new_reading_progress_without_moving_cover()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel preview = CreateViewModel(
            store,
            pages,
            sessionMode: ComicReaderSessionMode.Preview);
        await preview.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            Visibility.Collapsed,
            preview.ReadingStatusVisibility);
        Assert.Equal(
            Visibility.Visible,
            preview.NonReadingStatusVisibility);
        Guid coverPageId = volume.DisplayPageIds[0];
        ComicVolumeState reading = Volume(
            progress: new ComicProgress(
                volume.DisplayPageIds[1],
                0,
                true,
                volume.Progress.Version + 1));
        ComicEditorTarget target = ComicEditorTarget.Create(
            store.Binding,
            AssetId,
            reading.SourceKind,
            reading.SourceVersionId,
            reading.SourceManifest.SourceSha256);

        bool applied = preview.TryApplyCompletedReadingProgress(
            target,
            reading);

        Assert.True(applied);
        Assert.Equal(
            volume.DisplayPageIds[1],
            preview.Volume?.Progress.CurrentPageId);
        Assert.Equal(coverPageId, preview.CurrentPageId);
        Assert.Equal("继续阅读", preview.ReadingActionLabel);
        Assert.Equal("已保存位置：第 2/2 页", preview.SavedReadingPositionText);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Preview_uses_first_page_cover_and_separate_saved_position()
    {
        ComicVolumeState baseVolume = Volume();
        ComicVolumeState volume = Volume(
            progress: new ComicProgress(
                baseVolume.DisplayPageIds[1],
                0,
                false,
                4));
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel preview = CreateViewModel(
            store,
            pages,
            sessionMode: ComicReaderSessionMode.Preview);
        await preview.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(volume.DisplayPageIds[0], preview.CurrentPageId);
        Assert.Equal(
            volume.DisplayPageIds[1],
            preview.Volume?.Progress.CurrentPageId);
        Assert.Equal("继续阅读", preview.ReadingActionLabel);
        Assert.Equal("已保存位置：第 2/2 页", preview.SavedReadingPositionText);
        Assert.Equal(
            Visibility.Collapsed,
            preview.NavigationToolsVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            preview.ReadingProgressVisibility);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Stale_decode_cannot_publish_page_or_ready_state()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var decodeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var decodeRelease =
            new TaskCompletionSource<Microsoft.UI.Xaml.Media.ImageSource?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            async (_, _) =>
            {
                decodeStarted.TrySetResult(true);
                return await decodeRelease.Task;
            });
        bool isCurrent = true;

        Task load = viewModel.LoadAsync(
            AssetId,
            CancellationToken.None,
            () => isCurrent);
        await decodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        isCurrent = false;
        decodeRelease.TrySetResult(null);
        await load;

        Assert.Null(viewModel.CurrentPageId);
        Assert.Equal(1, pages.DisposeCount);
        Assert.NotEqual("可以阅读。", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Reset_request_during_decode_prevents_stale_publish()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var decodeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var decodeRelease =
            new TaskCompletionSource<Microsoft.UI.Xaml.Media.ImageSource?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            async (_, _) =>
            {
                decodeStarted.TrySetResult(true);
                return await decodeRelease.Task;
            });

        Task load = viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        await decodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Task reset = viewModel.ResetAsync(
            TestContext.Current.CancellationToken);
        decodeRelease.TrySetResult(null);
        await load;
        await reset;

        Assert.Null(viewModel.CurrentPageId);
        Assert.Equal(1, pages.DisposeCount);
        Assert.NotEqual("可以阅读。", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Failed_session_dispose_remains_observable_and_blocks_reset_success()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(
            store.Binding,
            failDispose: true);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Guid currentPageId = Assert.IsType<Guid>(viewModel.CurrentPageId);

        await viewModel.ResetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Equal(1, pages.DisposeCount);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Equal(1, pages.DisposeCount);
    }

    [Fact]
    public async Task Cleanup_failure_is_sticky_even_if_dispose_would_become_noop_success()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        int disposeAttempts = 0;
        var pages = new RecordingComicPageSource(
            store.Binding,
            disposeAsync: () =>
            {
                disposeAttempts++;
                return disposeAttempts == 1
                    ? ValueTask.FromException(
                        new IOException("first dispose failed"))
                    : ValueTask.CompletedTask;
            });
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Guid currentPageId = Assert.IsType<Guid>(viewModel.CurrentPageId);

        await viewModel.ResetAsync(TestContext.Current.CancellationToken);

        Assert.False(viewModel.SetNaturalOrderCommand.CanExecute(null));
        Assert.False(viewModel.SaveBookmarkCommand.CanExecute(null));
        Assert.False(viewModel.NextPageCommand.CanExecute(null));
        viewModel.NewBookmarkLabel = new string('x', 257);
        await viewModel.SetNaturalOrderCommand.ExecuteAsync(null);
        await viewModel.SaveBookmarkCommand.ExecuteAsync(null);
        await viewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.BookmarkRequests);
        Assert.Empty(store.ProgressRequests);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StateLabel);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);

        bool shutdownClosed = await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.False(shutdownClosed);
        Assert.Equal(1, disposeAttempts);
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);
        Assert.False(viewModel.SetNaturalOrderCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unpublished_session_cleanup_failure_is_sticky_without_retry()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var openStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var openRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int disposeAttempts = 0;
        var pages = new RecordingComicPageSource(
            store.Binding,
            disposeAsync: () =>
            {
                disposeAttempts++;
                return disposeAttempts == 1
                    ? ValueTask.FromException(
                        new IOException("first dispose failed"))
                    : ValueTask.CompletedTask;
            },
            openStarted: openStarted,
            openRelease: openRelease);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        bool isCurrent = true;

        Task load = viewModel.LoadAsync(
            AssetId,
            CancellationToken.None,
            () => isCurrent);
        await openStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        isCurrent = false;
        openRelease.TrySetResult(true);
        await load;

        bool shutdownClosed = await viewModel.CloseForShutdownAsync(
            CancellationToken.None);

        Assert.False(shutdownClosed);
        Assert.Equal(1, disposeAttempts);
        Assert.Null(viewModel.CurrentPageId);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StateLabel);
    }

    [Fact]
    public async Task Reading_source_change_closes_session_before_later_retry()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var progressStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var progressRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.ProgressStarted = progressStarted;
        store.ProgressRelease = progressRelease;
        store.ProgressResult = new ComicWriteResult(
            ComicWriteStatus.SourceChanged,
            null);
        int disposeAttempts = 0;
        var pages = new RecordingComicPageSource(
            store.Binding,
            disposeAsync: () =>
            {
                disposeAttempts++;
                return disposeAttempts == 1
                    ? ValueTask.FromException(
                        new IOException("first dispose failed"))
                    : ValueTask.CompletedTask;
            });
        var image = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        int openedBeforeRetry = pages.OpenCount;
        int pageReadsBeforeRetry = pages.OpenedPageIds.Count;
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await progressStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        progressRelease.TrySetResult(true);
        await WaitUntilAsync(
            () => !viewModel.RetryCurrentPageCommand.CanExecute(null),
            TestContext.Current.CancellationToken);
        await viewModel.RetryCurrentPageCommand.ExecuteAsync(null);

        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans").Get(
                UiTextKey.ComicReaderSessionCleanupFailed),
            viewModel.StatusMessage);
        Assert.Equal(openedBeforeRetry, pages.OpenCount);
        Assert.Equal(pageReadsBeforeRetry, pages.OpenedPageIds.Count);
        Assert.Equal(1, disposeAttempts);
    }

    [Fact]
    public async Task Reconcile_open_cleanup_failure_does_not_publish_applied_status()
    {
        ComicVolumeState active = Volume();
        ComicVolumeState blocked = Volume(
            status: ComicVolumeStatus.NeedsReconcile,
            pendingReconciliation: Reconciliation(active));
        var store = new RecordingComicStore(blocked);
        var decodeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var decodeRelease =
            new TaskCompletionSource<Microsoft.UI.Xaml.Media.ImageSource?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        int disposeAttempts = 0;
        var pages = new RecordingComicPageSource(
            store.Binding,
            disposeAsync: () =>
            {
                disposeAttempts++;
                return disposeAttempts == 1
                    ? ValueTask.FromException(
                        new IOException("first dispose failed"))
                    : ValueTask.CompletedTask;
            });
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            async (_, _) =>
            {
                decodeStarted.TrySetResult(true);
                return await decodeRelease.Task;
            });
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Task resolve =
            viewModel.UseNaturalReconciliationCommand.ExecuteAsync(null);
        await decodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Task<bool> shutdown = viewModel.CloseForShutdownAsync(
            CancellationToken.None);
        decodeRelease.TrySetResult(null);
        await resolve;
        bool shutdownClosed = await shutdown;

        Assert.False(shutdownClosed);
        Assert.Equal(1, disposeAttempts);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StateLabel);
        Assert.DoesNotContain(
            "漫画来源核对结果已应用。",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_awaits_session_dispose_before_completion()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var disposeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var disposeRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pages = new RecordingComicPageSource(
            store.Binding,
            disposeAsync: async () =>
            {
                disposeStarted.TrySetResult(true);
                await disposeRelease.Task;
            });
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Task reset = viewModel.ResetAsync(TestContext.Current.CancellationToken);
        await disposeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.False(reset.IsCompleted);
        disposeRelease.TrySetResult(true);
        await reset;

        Assert.Null(viewModel.CurrentPageId);
        Assert.Equal(1, pages.DisposeCount);
    }

    [Fact]
    public async Task Shutdown_close_returns_success_after_releasing_session()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        bool closed = await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken);

        Assert.True(closed);
        Assert.Null(viewModel.CurrentPageId);
        Assert.Equal(1, pages.DisposeCount);
    }

    [Fact]
    public async Task Orders_history_and_bookmarks_use_current_cas_versions()
    {
        ComicVolumeState volume = Volume(canUndo: true, canRedo: true);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        await viewModel.SetSourceOrderCommand.ExecuteAsync(null);
        OrderRequest source = Assert.Single(store.OrderRequests);
        Assert.Equal(ComicOrderKind.Source, source.Kind);
        Assert.Equal(
            volume.Manifest.Pages.Select(page => page.PageId),
            source.PageIds);
        Assert.Equal(volume.OrderVersion, source.OrderVersion);

        await viewModel.SetNaturalOrderCommand.ExecuteAsync(null);
        OrderRequest natural = store.OrderRequests[^1];
        Assert.Equal(ComicOrderKind.Natural, natural.Kind);
        Assert.Equal(
            volume.Manifest.NaturalPageIds,
            natural.PageIds);

        await viewModel.UndoCommand.ExecuteAsync(null);
        await viewModel.RedoCommand.ExecuteAsync(null);
        Assert.Equal(new[] { false, true },
            store.HistoryRequests.Select(request => request.Redo));

        viewModel.NewBookmarkLabel = "Opening";
        Guid currentPageId = viewModel.CurrentPageId!.Value;
        long currentHistoryVersion = viewModel.Volume!.HistoryVersion;
        await viewModel.SaveBookmarkCommand.ExecuteAsync(null);
        BookmarkRequest saved = Assert.Single(store.BookmarkRequests);
        Assert.Equal(currentPageId, saved.Bookmark.PageId);
        Assert.Equal("Opening", saved.Bookmark.Label);
        Assert.Equal(currentHistoryVersion, saved.HistoryVersion);

        viewModel.SelectedBookmark = Assert.Single(viewModel.Bookmarks);
        await viewModel.DeleteBookmarkCommand.ExecuteAsync(null);
        Assert.Single(store.DeletedBookmarkIds);
    }

    [Fact]
    public async Task Multi_selection_moves_before_after_and_reverses_with_stable_ids()
    {
        ComicVolumeState volume = Volume(
            names: ["1.png", "2.png", "3.png", "4.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        Guid first = items[0].PageId;
        Guid second = items[1].PageId;
        Guid third = items[2].PageId;
        Guid fourth = items[3].PageId;

        viewModel.SetSelectedPages([items[0], items[2]], items[2]);
        Assert.Contains(
            "已选择",
            items[0].AccessibleName,
            StringComparison.Ordinal);
        viewModel.MoveTargetPage = items[3];
        Assert.True(viewModel.MoveAfterPageCommand.CanExecute(null));
        await viewModel.MoveAfterPageCommand.ExecuteAsync(null);

        OrderRequest moved = Assert.Single(store.OrderRequests);
        Assert.Equal(ComicOrderKind.Custom, moved.Kind);
        Assert.Equal(
            new[] { second, fourth, first, third },
            moved.PageIds);
        Assert.Equal(
            new[] { first, second, third, fourth }.ToHashSet(),
            viewModel.Pages.Select(page => page.PageId).ToHashSet());

        viewModel.SetSelectedPages(
            viewModel.Pages.Where(page =>
                page.PageId == first || page.PageId == third),
            viewModel.Pages.Single(page => page.PageId == third));
        Assert.True(
            viewModel.ReverseSelectedPagesCommand.CanExecute(null));
        await viewModel.ReverseSelectedPagesCommand.ExecuteAsync(null);

        OrderRequest reversed = store.OrderRequests[^1];
        Assert.Equal(
            new[] { second, fourth, third, first },
            reversed.PageIds);
        Assert.Equal(
            2,
            viewModel.SelectedPages.Count);
        Assert.Equal(
            "已选择 2 页",
            viewModel.SelectionSummary);
    }

    [Fact]
    public async Task Same_source_reorder_reuses_rows_cache_state_and_selection()
    {
        ComicVolumeState volume = Volume(
            names: ["1.png", "2.png", "3.png", "4.png"],
            canUndo: true,
            canRedo: true);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        ComicPageItemViewModel[] before = viewModel.Pages.ToArray();
        Guid currentPageId = viewModel.CurrentPageId!.Value;
        var changes = new List<NotifyCollectionChangedAction>();
        viewModel.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName == nameof(ComicReaderViewModel.Volume))
            {
                Assert.Equal(currentPageId, viewModel.CurrentPageId);
            }
        };
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ComicReaderViewModel.Volume))
            {
                Assert.Equal(currentPageId, viewModel.CurrentPageId);
            }
        };
        viewModel.Pages.CollectionChanged += (_, args) =>
        {
            Assert.Equal(currentPageId, viewModel.CurrentPageId);
            changes.Add(args.Action);
        };
        before[0].MarkThumbnailUnavailable();
        before[1].SetThumbnailLoading(true);
        viewModel.SetSelectedPages(
            [before[0], before[2]],
            before[2]);
        viewModel.MoveTargetPage = before[3];

        await viewModel.MoveAfterPageCommand.ExecuteAsync(null);

        Assert.Same(
            before[1],
            viewModel.Pages[0]);
        Assert.Same(
            before[3],
            viewModel.Pages[1]);
        Assert.Same(
            before[0],
            viewModel.Pages[2]);
        Assert.Same(
            before[2],
            viewModel.Pages[3]);
        Assert.True(before[0].ThumbnailUnavailable);
        Assert.True(before[1].IsThumbnailLoading);
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Equal(
            new[] { before[0].PageId, before[2].PageId },
            viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Equal(before[2].PageId, viewModel.SelectedPage?.PageId);
        Assert.NotEmpty(changes);
        Assert.All(
            changes,
            action => Assert.Equal(
                NotifyCollectionChangedAction.Move,
                action));

        changes.Clear();
        await viewModel.UndoCommand.ExecuteAsync(null);
        Assert.Same(before[0], viewModel.Pages[0]);
        Assert.Same(before[1], viewModel.Pages[1]);
        Assert.Same(before[2], viewModel.Pages[2]);
        Assert.Same(before[3], viewModel.Pages[3]);
        Assert.True(before[0].ThumbnailUnavailable);
        Assert.True(before[1].IsThumbnailLoading);
        Assert.Equal(before[2].PageId, viewModel.SelectedPage?.PageId);
        Assert.All(
            changes,
            action => Assert.Equal(
                NotifyCollectionChangedAction.Move,
                action));

        changes.Clear();
        await viewModel.RedoCommand.ExecuteAsync(null);
        Assert.Same(before[1], viewModel.Pages[0]);
        Assert.Same(before[3], viewModel.Pages[1]);
        Assert.Same(before[0], viewModel.Pages[2]);
        Assert.Same(before[2], viewModel.Pages[3]);
        Assert.True(before[0].ThumbnailUnavailable);
        Assert.True(before[1].IsThumbnailLoading);
        Assert.Equal(before[2].PageId, viewModel.SelectedPage?.PageId);
        Assert.All(
            changes,
            action => Assert.Equal(
                NotifyCollectionChangedAction.Move,
                action));
    }

    [Fact]
    public async Task Source_identity_change_from_reading_keeps_old_volume_and_closes()
    {
        await AssertSourceIdentityChangeRebuilds(
            Volume(sourceVersionId: OtherSourceVersionId));
        await AssertSourceIdentityChangeRebuilds(
            Volume(sourceSha256: new string('B', 64)));
    }

    private static async Task AssertSourceIdentityChangeRebuilds(
        ComicVolumeState changed)
    {
        var store = new RecordingComicStore(Volume());
        var pages = new RecordingComicPageSource(store.Binding);
        var image = new TestImageSource();
        var progressStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.ProgressStarted = progressStarted;
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(image),
            sessionMode: ComicReaderSessionMode.Reading);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await viewModel.ConfirmWindowActivatedAsync(
            TestContext.Current.CancellationToken);
        ComicPageItemViewModel[] before = viewModel.Pages.ToArray();
        ComicVolumeState beforeVolume = Assert.IsType<ComicVolumeState>(
            viewModel.Volume);
        store.ProgressResult = new ComicWriteResult(
            ComicWriteStatus.Applied,
            changed);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        viewModel.NotifyPageImageOpened(viewModel.CurrentPageImage);
        await progressStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => !viewModel.NextPageCommand.CanExecute(null),
            TestContext.Current.CancellationToken);

        ComicVolumeState retainedVolume =
            Assert.IsType<ComicVolumeState>(viewModel.Volume);
        Assert.Equal(
            beforeVolume.SourceVersionId,
            retainedVolume.SourceVersionId);
        Assert.Equal(
            beforeVolume.SourceManifest.SourceSha256,
            retainedVolume.SourceManifest.SourceSha256);
        Assert.Equal(before, viewModel.Pages.ToArray());
        Assert.Null(viewModel.CurrentPageImage);
        Assert.Equal(
            "漫画来源已变化。阅读前请复核页面映射。",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Selected_page_block_moves_one_slot_without_changing_current_page()
    {
        ComicVolumeState volume = Volume(
            names: ["1.png", "2.png", "3.png", "4.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        Guid first = items[0].PageId;
        Guid second = items[1].PageId;
        Guid third = items[2].PageId;
        Guid fourth = items[3].PageId;
        viewModel.SetSelectedPages([items[1], items[2]], items[2]);

        Assert.True(viewModel.MovePageDownCommand.CanExecute(null));
        await viewModel.MovePageDownCommand.ExecuteAsync(null);
        Assert.Equal(
            new[] { first, fourth, second, third },
            store.OrderRequests[^1].PageIds);
        Assert.Equal(first, viewModel.CurrentPageId);

        viewModel.SetSelectedPages(
            viewModel.Pages.Where(page =>
                page.PageId == second || page.PageId == third),
            viewModel.Pages.Single(page => page.PageId == third));
        Assert.True(viewModel.MovePageUpCommand.CanExecute(null));
        await viewModel.MovePageUpCommand.ExecuteAsync(null);
        Assert.Equal(
            new[] { first, second, third, fourth },
            store.OrderRequests[^1].PageIds);
        Assert.Equal(first, viewModel.CurrentPageId);
    }

    [Fact]
    public async Task Same_anchor_selection_expansion_synchronizes_both_views()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        ComicPageItemViewModel anchor =
            Assert.IsType<ComicPageItemViewModel>(viewModel.SelectedPage);
        ComicPageItemViewModel second =
            viewModel.Pages.Single(page => !ReferenceEquals(page, anchor));
        var sidebar = new List<object> { anchor };
        var expanded = new List<object> { anchor };
        long version = viewModel.SelectionVersion;
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) =>
            changes.Add(args.PropertyName);

        viewModel.SetSelectedPages([anchor, second], anchor);

        Assert.Same(anchor, viewModel.SelectedPage);
        Assert.True(viewModel.SelectionVersion > version);
        Assert.Contains(
            nameof(ComicReaderViewModel.SelectionVersion),
            changes);
        PageSelectionProjection.Apply(sidebar, viewModel.SelectedPages);
        PageSelectionProjection.Apply(expanded, viewModel.SelectedPages);
        Assert.Equal(new object[] { anchor, second }, sidebar);
        Assert.Equal(new object[] { anchor, second }, expanded);
    }

    [Fact]
    public async Task Natural_name_sort_ascending_and_descending_use_entry_names()
    {
        ComicVolumeState volume = Volume(
            names: ["10.png", "2.png", "1.png", "11.png"]);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Dictionary<string, Guid> byName =
            viewModel.Pages.ToDictionary(
                page => page.EntryName,
                page => page.PageId);

        await viewModel.SortByNameAscendingCommand.ExecuteAsync(null);
        Assert.Equal(
            new[]
            {
                byName["1.png"],
                byName["2.png"],
                byName["10.png"],
                byName["11.png"]
            },
            store.OrderRequests[^1].PageIds);

        await viewModel.SortByNameDescendingCommand.ExecuteAsync(null);
        Assert.Equal(
            new[]
            {
                byName["11.png"],
                byName["10.png"],
                byName["2.png"],
                byName["1.png"]
            },
            store.OrderRequests[^1].PageIds);
    }

    [Fact]
    public async Task Time_sort_is_disabled_with_an_honest_explanation()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.False(viewModel.CanSortByTime);
        Assert.False(
            viewModel.SortByTimeAscendingCommand.CanExecute(null));
        Assert.False(
            viewModel.SortByTimeDescendingCommand.CanExecute(null));
        Assert.Contains(
            "可信",
            viewModel.TimeSortExplanation,
            StringComparison.Ordinal);
        Assert.Empty(store.OrderRequests);
    }

    [Fact]
    public async Task Time_sort_uses_zip_wall_times_and_keeps_unknown_last()
    {
        ComicVolumeState unbound = Volume(
            names: ["d.png", "b.png", "a.png", "c.png"]);
        Guid PageId(string name) => unbound.Manifest.Pages
            .Single(page => page.EntryName == name)
            .PageId;
        ComicSourceTimeFacts WallTime(int day) => new(
            ComicSourceTimeOrigin.ZipRecordedLastWrite,
            new DateTime(2020, 1, day, 12, 0, 0, DateTimeKind.Unspecified),
            null,
            ComicSourceTimeQuality.RecordedUnverified,
            ComicTimeZoneConfidence.UnspecifiedWallTime,
            2);
        var pageTimes = new Dictionary<Guid, ComicSourceTimeFacts>
        {
            [PageId("a.png")] = WallTime(3),
            [PageId("b.png")] = WallTime(2),
            [PageId("d.png")] = WallTime(4),
            [PageId("c.png")] = ComicSourceTimeFacts.Unknown
        };
        ComicVolumeState volume = Volume(
            names: ["d.png", "b.png", "a.png", "c.png"],
            pageTimes: pageTimes);
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.CanSortByTime);
        Assert.True(
            viewModel.SortByTimeAscendingCommand.CanExecute(null));
        Assert.True(
            viewModel.SortByTimeDescendingCommand.CanExecute(null));
        Assert.Contains(
            "未知",
            viewModel.TimeSortExplanation,
            StringComparison.Ordinal);
        Assert.Contains(
            "ZIP",
            viewModel.TimeSortExplanation,
            StringComparison.Ordinal);

        await viewModel.SortByTimeAscendingCommand.ExecuteAsync(null);
        Assert.Equal(
            new[]
            {
                PageId("b.png"),
                PageId("a.png"),
                PageId("d.png"),
                PageId("c.png")
            },
            store.OrderRequests[^1].PageIds);

        await viewModel.SortByTimeDescendingCommand.ExecuteAsync(null);
        Assert.Equal(
            new[]
            {
                PageId("d.png"),
                PageId("a.png"),
                PageId("b.png"),
                PageId("c.png")
            },
            store.OrderRequests[^1].PageIds);
    }

    [Fact]
    public async Task Visible_thumbnail_requests_are_bounded_and_serial()
    {
        ComicVolumeState volume = Volume(
            names: Enumerable.Range(1, 24)
                .Select(number => $"{number}.png")
                .ToArray());
        var store = new RecordingComicStore(volume);
        var openStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var openRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int activeDecodes = 0;
        int maximumActiveDecodes = 0;
        int opened = 0;
        int disposedStreams = 0;
        bool thumbnailPhase = false;
        var pages = new RecordingComicPageSource(
            store.Binding,
            openPage: async (pageId, cancellationToken) =>
            {
                if (!thumbnailPhase)
                {
                    return new ComicPageContent(
                        pageId,
                        ComicImageFormat.Png,
                        1,
                        1,
                        new MemoryStream(
                            new byte[] { 1 },
                            writable: false));
                }

                int active = Interlocked.Increment(ref activeDecodes);
                try
                {
                    Interlocked.Increment(ref opened);
                    int observed;
                    do
                    {
                        observed = Volatile.Read(ref maximumActiveDecodes);
                    }
                    while (active > observed
                        && Interlocked.CompareExchange(
                            ref maximumActiveDecodes,
                            active,
                            observed) != observed);

                    openStarted.TrySetResult(true);
                    await openRelease.Task.WaitAsync(cancellationToken);
                    return new ComicPageContent(
                        pageId,
                        ComicImageFormat.Png,
                        1,
                        1,
                        new TrackingReadStream(
                            new byte[] { 1 },
                            () => Interlocked.Increment(
                                ref disposedStreams)));
                }
                finally
                {
                    Interlocked.Decrement(ref activeDecodes);
                }
            });
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodeThumbnail: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(null));
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        int initialOpened = pages.OpenedPageIds.Count;
        thumbnailPhase = true;

        using var cancellation = new CancellationTokenSource();
        Task[] requests = viewModel.Pages
            .Select(page => viewModel.LoadThumbnailAsync(
                page,
                cancellation.Token))
            .ToArray();
        await openStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, maximumActiveDecodes);
        openRelease.TrySetResult(true);
        await Task.WhenAll(requests);

        int thumbnailOpened = opened;
        Assert.InRange(thumbnailOpened, 1, 16);
        Assert.Equal(thumbnailOpened, disposedStreams);
        Assert.Equal(initialOpened + thumbnailOpened, pages.OpenedPageIds.Count);
    }

    [Fact]
    public async Task Cancelled_thumbnail_request_never_opens_a_page()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        int openedBefore = pages.OpenedPageIds.Count;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await viewModel.LoadThumbnailAsync(
            viewModel.Pages[0],
            cancellation.Token);

        Assert.Equal(openedBefore, pages.OpenedPageIds.Count);
    }

    [Fact]
    public async Task Reset_cancels_inflight_thumbnail_before_normal_close()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var thumbnailStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        bool thumbnailPhase = false;
        var pages = new RecordingComicPageSource(
            store.Binding,
            openPage: async (pageId, cancellationToken) =>
            {
                if (!thumbnailPhase)
                {
                    return new ComicPageContent(
                        pageId,
                        ComicImageFormat.Png,
                        1,
                        1,
                        new MemoryStream(
                            new byte[] { 1 },
                            writable: false));
                }

                thumbnailStarted.TrySetResult(true);
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);
                throw new InvalidOperationException(
                    "A cancelled thumbnail read must not complete normally.");
            });
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodeThumbnail: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(null));
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        thumbnailPhase = true;

        Task thumbnail = viewModel.LoadThumbnailAsync(
            viewModel.Pages[0],
            CancellationToken.None);
        await thumbnailStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        await viewModel.ResetAsync(TestContext.Current.CancellationToken);
        await thumbnail;

        Assert.Equal(1, pages.DisposeCount);
        Assert.Null(viewModel.CurrentPageId);
    }

    [Fact]
    public async Task Reset_waits_for_active_thumbnail_decode_to_drain()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var decodeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var decodeRelease =
            new TaskCompletionSource<Microsoft.UI.Xaml.Media.ImageSource?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        bool thumbnailDecodePhase = false;
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(null),
            decodeThumbnail: async (_, _) =>
            {
                if (!thumbnailDecodePhase)
                {
                    return null;
                }

                decodeStarted.TrySetResult(true);
                return await decodeRelease.Task;
            });
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        thumbnailDecodePhase = true;

        Task thumbnail = viewModel.LoadThumbnailAsync(
            viewModel.Pages[0],
            CancellationToken.None);
        await decodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Task reset = viewModel.ResetAsync(
            TestContext.Current.CancellationToken);
        await Task.Yield();

        Assert.False(reset.IsCompleted);
        decodeRelease.TrySetResult(null);
        await thumbnail;
        await reset;

        Assert.Equal(1, pages.DisposeCount);
        Assert.Null(viewModel.CurrentPageId);
    }

    [Fact]
    public async Task Shutdown_cancellation_preempts_an_unfinished_thumbnail_drain()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var decodeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var decodeRelease =
            new TaskCompletionSource<Microsoft.UI.Xaml.Media.ImageSource?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        bool thumbnailDecodePhase = false;
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodePage: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(null),
            decodeThumbnail: async (_, _) =>
            {
                if (!thumbnailDecodePhase)
                {
                    return null;
                }

                decodeStarted.TrySetResult(true);
                return await decodeRelease.Task;
            });
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        thumbnailDecodePhase = true;
        Task thumbnail = viewModel.LoadThumbnailAsync(
            viewModel.Pages[0],
            CancellationToken.None);
        await decodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        using var closeCancellation = new CancellationTokenSource();
        Task<bool> close = viewModel.CloseForShutdownAsync(
            closeCancellation.Token);
        closeCancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
            {
                await close;
            });
        Assert.Equal(0, pages.DisposeCount);
        Assert.NotNull(viewModel.CurrentPageId);

        decodeRelease.TrySetResult(null);
        await thumbnail;
        await viewModel.ResetAsync(CancellationToken.None);
        Assert.Equal(1, pages.DisposeCount);
        Assert.Null(viewModel.CurrentPageId);
    }

    [Fact]
    public async Task Thumbnail_stream_dispose_failure_is_sticky_cleanup_not_bad_image()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        bool thumbnailPhase = false;
        FailingDisposeReadStream? thumbnailStream = null;
        ComicPageContent? thumbnailContent = null;
        var pages = new RecordingComicPageSource(
            store.Binding,
            openPage: (pageId, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Stream stream;
                if (thumbnailPhase)
                {
                    thumbnailStream = new FailingDisposeReadStream();
                    stream = thumbnailStream;
                }
                else
                {
                    stream = new MemoryStream(
                        new byte[] { 1 },
                        writable: false);
                }

                var content = new ComicPageContent(
                    pageId,
                    ComicImageFormat.Png,
                    1,
                    1,
                    stream);
                if (thumbnailPhase)
                {
                    thumbnailContent = content;
                }

                return Task.FromResult(content);
            });
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodeThumbnail: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(null));
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        thumbnailPhase = true;

        await viewModel.LoadThumbnailAsync(
            viewModel.Pages[0],
            TestContext.Current.CancellationToken);

        FailingDisposeReadStream observedStream =
            Assert.IsType<FailingDisposeReadStream>(thumbnailStream);
        ComicPageContent observedContent =
            Assert.IsType<ComicPageContent>(thumbnailContent);
        Assert.Equal(1, observedStream.DisposeAttempts);
        Assert.False(viewModel.Pages[0].ThumbnailUnavailable);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);
        Assert.False(viewModel.SetNaturalOrderCommand.CanExecute(null));
        Assert.False(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(0, pages.DisposeCount);
        Assert.Equal(1, observedStream.DisposeAttempts);

        await observedContent.DisposeAsync();
        Assert.Equal(2, observedStream.DisposeAttempts);
    }

    [Fact]
    public async Task Sticky_thumbnail_cleanup_cancels_already_queued_next_open()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        bool thumbnailPhase = false;
        int secondThumbnailOpens = 0;
        Guid firstPageId = volume.DisplayPageIds[0];
        Guid secondPageId = volume.DisplayPageIds[1];
        var firstDecodeStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDecodeRelease =
            new TaskCompletionSource<Microsoft.UI.Xaml.Media.ImageSource?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var pages = new RecordingComicPageSource(
            store.Binding,
            openPage: (pageId, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!thumbnailPhase)
                {
                    return Task.FromResult(new ComicPageContent(
                        pageId,
                        ComicImageFormat.Png,
                        1,
                        1,
                        new MemoryStream(
                            new byte[] { 1 },
                            writable: false)));
                }

                if (pageId == secondPageId)
                {
                    secondThumbnailOpens++;
                }

                Stream stream = pageId == firstPageId
                    ? new FailingDisposeReadStream()
                    : new MemoryStream(
                        new byte[] { 1 },
                        writable: false);
                return Task.FromResult(new ComicPageContent(
                    pageId,
                    ComicImageFormat.Png,
                    1,
                    1,
                    stream));
            });
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            decodeThumbnail: async (content, _) =>
            {
                if (content.PageId == firstPageId)
                {
                    firstDecodeStarted.TrySetResult(true);
                    return await firstDecodeRelease.Task;
                }

                return null;
            });
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        thumbnailPhase = true;

        Task first = viewModel.LoadThumbnailAsync(
            viewModel.Pages[0],
            CancellationToken.None);
        await firstDecodeStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Task second = viewModel.LoadThumbnailAsync(
            viewModel.Pages[1],
            CancellationToken.None);

        firstDecodeRelease.TrySetResult(null);
        await Task.WhenAll(first, second);
        Assert.False(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));

        Assert.Equal(0, secondThumbnailOpens);
        Assert.Equal(
            "关闭漫画阅读器时发生清理问题。",
            viewModel.StatusMessage);
        Assert.False(viewModel.SetNaturalOrderCommand.CanExecute(null));
    }

    [Fact]
    public async Task Needs_reconcile_blocks_open_and_requires_explicit_resolution()
    {
        ComicVolumeState active = Volume();
        ComicReconciliationFacts reconciliation =
            Reconciliation(active);
        ComicVolumeState blocked = Volume(
            status: ComicVolumeStatus.NeedsReconcile,
            pendingReconciliation: reconciliation);
        var store = new RecordingComicStore(blocked);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            sessionMode: ComicReaderSessionMode.Preview);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, pages.OpenCount);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.ReaderVisibility);
        Assert.Equal(
            Visibility.Visible,
            viewModel.EditorLaunchVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.EditorToolsVisibility);
        Assert.Equal(
            Visibility.Visible,
            viewModel.ReconciliationVisibility);
        Assert.Single(viewModel.ReconciliationMappings);

        await viewModel.UseNaturalReconciliationCommand.ExecuteAsync(null);

        ComicResolveRequest request = Assert.Single(store.ResolveRequests);
        Assert.Equal(ComicResolveMode.UseNaturalOrder, request.Mode);
        Assert.Equal(
            active.SourceVersionId,
            request.CurrentSourceVersionId);
        Assert.Equal(1, pages.OpenCount);
        Assert.Equal(ComicVolumeStatus.Active, viewModel.Volume?.Status);
    }

    [Fact]
    public async Task Prepared_sqlite_package_reaches_production_reconciliation_review()
    {
        string? database = Environment.GetEnvironmentVariable(
            "TRACEFOLD_P3A_RECONCILIATION_DB");
        string? library = Environment.GetEnvironmentVariable(
            "TRACEFOLD_P3A_RECONCILIATION_LIBRARY");
        string? asset = Environment.GetEnvironmentVariable(
            "TRACEFOLD_P3A_RECONCILIATION_ASSET_ID");
        if (string.IsNullOrWhiteSpace(database)
            || string.IsNullOrWhiteSpace(library)
            || string.IsNullOrWhiteSpace(asset))
        {
            Assert.Skip(
                "Requires an isolated prepared reconciliation package.");
        }

        Guid preparedAssetId = Guid.Parse(asset);
        string databasePath = Path.GetFullPath(database);
        string libraryPath = Path.GetFullPath(library);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString())
            .Options;
        var factory = new SqliteFactory(options);
        var binding = new ComicLibraryBinding(
            databasePath,
            libraryPath);
        var pages = new RecordingComicPageSource(binding);
        var service = new ComicReadingService(
            new EfComicReadingStore(factory, binding),
            pages);
        var preview = new ComicReaderViewModel(
            UiStringTestData.FromResources("zh-Hans"),
            new FixedComicReadingServiceFactory(service),
            decodePage: (_, _) =>
                Task.FromResult<ImageSource?>(null),
            decodeThumbnail: (_, _) =>
                Task.FromResult<ImageSource?>(null),
            sessionMode: ComicReaderSessionMode.Preview);

        await preview.LoadAsync(
            preparedAssetId,
            TestContext.Current.CancellationToken);
        try
        {
            Assert.True(
                preview.Volume?.Status == ComicVolumeStatus.NeedsReconcile,
                $"Preview status={(preview.Volume is null
                    ? "null"
                    : preview.Volume.Status.ToString())}; "
                + $"Message={preview.StatusMessage}; "
                + $"AssetId={preview.AssetId?.ToString() ?? "null"}");
            Assert.Equal(0, pages.OpenCount);
            Assert.True(preview.CanRequestIndependentEditor);
            Assert.Equal(
                Visibility.Visible,
                preview.EditorLaunchVisibility);
            Assert.Equal(
                Visibility.Collapsed,
                preview.EditorToolsVisibility);
        }
        finally
        {
            await preview.CloseForShutdownAsync(
                TestContext.Current.CancellationToken);
        }

        var viewModel = new ComicReaderViewModel(
            UiStringTestData.FromResources("zh-Hans"),
            new FixedComicReadingServiceFactory(service),
            decodePage: (_, _) =>
                Task.FromResult<ImageSource?>(null),
            decodeThumbnail: (_, _) =>
                Task.FromResult<ImageSource?>(null),
            sessionMode: ComicReaderSessionMode.Editor);
        await viewModel.LoadAsync(
            preparedAssetId,
            TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal(
                ComicVolumeStatus.NeedsReconcile,
                viewModel.Volume?.Status);
            Assert.Equal(
                Visibility.Visible,
                viewModel.EditorToolsVisibility);
            Assert.Equal(2, viewModel.ReconciliationMappings.Count);

            ComicMappingReviewItemViewModel mapped =
                viewModel.ReconciliationMappings.Single(
                    row => row.Fact.PreviousPageId
                        == Guid.Parse(
                            "ec7ecfa3-db63-9693-9ea8-84de8da72b2f"));
            Assert.Contains(
                "old-folder/same.png",
                mapped.PreviousPageText);
            Assert.Contains("源顺序 1", mapped.PreviousPageText);
            Assert.Contains("阅读页 1", mapped.PreviousPageText);
            Assert.Equal(2, mapped.Candidates.Count);
            Assert.Contains(
                mapped.Candidates,
                candidate =>
                    candidate.Label.Contains(
                        "new-a/same.png",
                        StringComparison.Ordinal)
                    && candidate.Label.Contains(
                        "源顺序 1",
                        StringComparison.Ordinal)
                    && candidate.Label.Contains(
                        "92%",
                        StringComparison.Ordinal));
            Assert.Contains(
                mapped.Candidates,
                candidate =>
                    candidate.Label.Contains(
                        "new-b/same.png",
                        StringComparison.Ordinal)
                    && candidate.Label.Contains(
                        "源顺序 2",
                        StringComparison.Ordinal)
                    && candidate.Label.Contains(
                        "88%",
                        StringComparison.Ordinal));
            Assert.Equal(
                Guid.Parse(
                    "09604c4a-2597-5da1-bd47-a7a1e57121f4"),
                mapped.SelectedPageId);

            ComicMappingReviewItemViewModel unmapped =
                viewModel.ReconciliationMappings.Single(
                    row => row.Fact.PreviousPageId
                        == Guid.Parse(
                            "baad704e-d350-2603-ba0c-e6b17adc37d8"));
            Assert.Contains(
                "old-folder/extra-old.png",
                unmapped.PreviousPageText);
            Assert.Contains("源顺序 3", unmapped.PreviousPageText);
            Assert.Contains("阅读页 3", unmapped.PreviousPageText);
            Assert.Empty(unmapped.Candidates);
        }
        finally
        {
            await viewModel.CloseForShutdownAsync(
                TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Reconciliation_review_shows_readable_old_and_new_page_identity()
    {
        string[] names =
        [
            "new-a/same.png",
            "new-b/same.png",
            "tail.png"
        ];
        ComicVolumeState active = Volume(names: names);
        string previousSha = new string('B', 64);
        var previousPage = new ComicPageManifest(
            ComicPageIdentity.Create(
                previousSha,
                0,
                "old-folder/same.png"),
            0,
            0,
            "old-folder/same.png",
            ComicImageFormat.Png,
            64,
            64,
            0,
            1,
            1);
        string currentSha = active.Manifest.SourceSha256;
        var currentCandidate = active.Manifest.Pages[1];
        ComicSourceVersionState previous =
            ComicSourceVersionState.FromSource(
                Guid.Parse(
                    "33333333-4444-4555-8666-777777777777"),
                ComicSourceManifest.FromArchive(
                    new ComicArchiveManifest(
                        previousSha,
                        128,
                        [previousPage],
                        null)),
                ComicOrderKind.Natural,
                [previousPage.PageId],
                2,
                3,
                new ComicProgress(previousPage.PageId, 0, false, 1),
                [],
                []);
        var known = new ComicPageMappingFact(
            previousPage.PageId,
            currentCandidate.PageId,
            "exact",
            100,
            "proposed",
            [new(currentCandidate.PageId, "exact", 100)],
            1,
            false);
        Guid unknownPrevious = Guid.NewGuid();
        Guid unknownCurrent = Guid.NewGuid();
        var unknown = new ComicPageMappingFact(
            unknownPrevious,
            unknownCurrent,
            "name",
            40,
            "proposed",
            [new(unknownCurrent, "name", 40)],
            1,
            false);
        var reconciliation = new ComicReconciliationFacts(
            Guid.NewGuid(),
            AssetId,
            previous.SourceVersionId,
            active.SourceVersionId,
            "needsreconcile",
            1,
            previous,
            [known, unknown],
            null);
        ComicVolumeState blocked = Volume(
            status: ComicVolumeStatus.NeedsReconcile,
            pendingReconciliation: reconciliation,
            names: names,
            sourceSha256: currentSha);
        var store = new RecordingComicStore(blocked);
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            new RecordingComicPageSource(store.Binding),
            sessionMode: ComicReaderSessionMode.Preview);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicMappingReviewItemViewModel knownRow =
            viewModel.ReconciliationMappings.Single(
                row => row.Fact.PreviousPageId
                    == previousPage.PageId);
        Assert.Contains(
            "old-folder/same.png",
            knownRow.PreviousPageText);
        Assert.Contains("源顺序 1", knownRow.PreviousPageText);
        Assert.Contains("阅读页 1", knownRow.PreviousPageText);
        Assert.Contains(
            previousPage.PageId.ToString("D"),
            knownRow.PreviousPageIdText);
        ComicMappingCandidateViewModel candidate =
            Assert.Single(knownRow.Candidates);
        Assert.Contains("new-b/same.png", candidate.Label);
        Assert.Contains("源顺序 2", candidate.Label);
        Assert.Contains("阅读页 2", candidate.Label);
        Assert.Contains("exact", candidate.Label);
        Assert.Contains("100%", candidate.Label);
        Assert.Contains(
            currentCandidate.PageId.ToString("D"),
            candidate.Label);

        ComicMappingReviewItemViewModel unknownRow =
            viewModel.ReconciliationMappings.Single(
                row => row.Fact.PreviousPageId == unknownPrevious);
        Assert.Contains("旧页清单不可用", unknownRow.PreviousPageText);
        Assert.Contains(
            unknownPrevious.ToString("D"),
            unknownRow.PreviousPageIdText);
        Assert.Contains(
            "新页清单不可用",
            Assert.Single(unknownRow.Candidates).Label);
    }

    [Fact]
    public async Task Session_reload_with_changed_source_does_not_rebind_volume()
    {
        ComicVolumeState first = Volume();
        ComicVolumeState changed = Volume(
            sourceVersionId: OtherSourceVersionId,
            sourceSha256: new string('B', 64));
        var store = new RecordingComicStore(first);
        store.LoadResults.Enqueue(first);
        store.LoadResults.Enqueue(changed);
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            first.SourceVersionId,
            viewModel.Volume?.SourceVersionId);
        Assert.Equal(
            first.SourceManifest.SourceSha256,
            viewModel.Volume?.SourceManifest.SourceSha256);
        Assert.Equal(1, pages.OpenCount);
        Assert.Equal(1, pages.DisposeCount);
        Assert.Equal(
            "漫画来源已变化。阅读前请复核页面映射。",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Host_stop_seal_blocks_queued_reader_load()
    {
        ComicVolumeState volume = Volume();
        var store = new RecordingComicStore(volume);
        var pages = new RecordingComicPageSource(store.Binding);
        var admission = new ComicReaderWriteAdmission();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            writeAdmission: admission);
        admission.SealForHostStop();

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, pages.OpenCount);
        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans").Get(
                UiTextKey.ComicReaderServiceUnavailable),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Truncated_mapping_preview_loads_more_candidates_and_preserves_selection()
    {
        ComicVolumeState active = Volume();
        ComicReconciliationFacts facts = Reconciliation(active);
        ComicPageManifest previous = active.Manifest.Pages[0];
        ComicPageManifest current = active.Manifest.Pages[1];
        ComicMappingCandidate first =
            new(current.PageId, "exact", 100);
        ComicMappingCandidate second =
            new(previous.PageId, "name", 70);
        ComicPageMappingFact mapping = new(
            previous.PageId,
            second.CurrentPageId,
            "name",
            70,
            "proposed",
            [first],
            2,
            true);
        facts = facts with { Mappings = [mapping] };
        ComicVolumeState blocked = Volume(
            status: ComicVolumeStatus.NeedsReconcile,
            pendingReconciliation: facts);
        var store = new RecordingComicStore(blocked);
        store.MappingCandidates[mapping.PreviousPageId] =
            [first, second];
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicMappingReviewItemViewModel row =
            Assert.Single(viewModel.ReconciliationMappings);
        Assert.Single(row.Candidates);
        Assert.True(row.IsAccepted);
        Assert.Equal(second.CurrentPageId, row.SelectedPageId);
        Assert.True(
            viewModel.LoadMoreMappingCandidatesCommand.CanExecute(null));

        await viewModel.LoadMoreMappingCandidatesCommand.ExecuteAsync(null);

        Assert.Equal(2, row.Candidates.Count);
        Assert.Equal(
            second.CurrentPageId,
            row.SelectedCandidate?.Candidate.CurrentPageId);
        Assert.False(
            viewModel.LoadMoreMappingCandidatesCommand.CanExecute(null));
        Assert.Equal(0, pages.OpenCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Load_more_after_user_choice_never_restores_stored_candidate(
        bool storedCandidateArrives)
    {
        ComicVolumeState active = Volume();
        ComicReconciliationFacts facts = Reconciliation(active);
        ComicPageManifest previous = active.Manifest.Pages[0];
        ComicPageManifest previewPage = active.Manifest.Pages[0];
        ComicPageManifest storedPage = active.Manifest.Pages[1];
        ComicMappingCandidate previewChoice =
            new(previewPage.PageId, "preview", 80);
        ComicMappingCandidate storedChoice =
            new(storedPage.PageId, "stored", 90);
        ComicPageMappingFact mapping = new(
            previous.PageId,
            storedChoice.CurrentPageId,
            "stored",
            90,
            "proposed",
            [previewChoice],
            2,
            true);
        facts = facts with { Mappings = [mapping] };
        ComicVolumeState blocked = Volume(
            status: ComicVolumeStatus.NeedsReconcile,
            pendingReconciliation: facts);
        var store = new RecordingComicStore(blocked);
        store.MappingCandidates[mapping.PreviousPageId] =
            storedCandidateArrives
                ? [previewChoice, storedChoice]
                : [previewChoice];
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);

        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicMappingReviewItemViewModel row =
            Assert.Single(viewModel.ReconciliationMappings);
        row.SelectedCandidate = Assert.Single(row.Candidates);
        Assert.Equal(previewChoice.CurrentPageId, row.SelectedPageId);

        await viewModel.LoadMoreMappingCandidatesCommand.ExecuteAsync(null);

        Assert.Equal(
            storedCandidateArrives ? 2 : 1,
            row.Candidates.Count);
        Assert.Equal(previewChoice.CurrentPageId, row.SelectedPageId);
        Assert.Equal(
            previewChoice.CurrentPageId,
            row.SelectedCandidate?.Candidate.CurrentPageId);

        await viewModel.MapPreviousReconciliationCommand.ExecuteAsync(null);

        ComicResolveRequest request = Assert.Single(store.ResolveRequests);
        ComicMappingDecision decision = Assert.Single(request.Decisions);
        Assert.True(decision.Accept);
        Assert.Equal(previewChoice.CurrentPageId, decision.CurrentPageId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Load_more_does_not_restore_after_explicit_clear_or_reject(
        bool clearSelection)
    {
        ComicVolumeState active = Volume();
        ComicReconciliationFacts facts = Reconciliation(active);
        ComicPageManifest previous = active.Manifest.Pages[0];
        ComicPageManifest previewPage = active.Manifest.Pages[0];
        ComicPageManifest storedPage = active.Manifest.Pages[1];
        ComicMappingCandidate previewChoice =
            new(previewPage.PageId, "preview", 80);
        ComicMappingCandidate storedChoice =
            new(storedPage.PageId, "stored", 90);
        ComicPageMappingFact mapping = new(
            previous.PageId,
            storedChoice.CurrentPageId,
            "stored",
            90,
            "proposed",
            [previewChoice],
            2,
            true);
        facts = facts with { Mappings = [mapping] };
        ComicVolumeState blocked = Volume(
            status: ComicVolumeStatus.NeedsReconcile,
            pendingReconciliation: facts);
        var store = new RecordingComicStore(blocked);
        store.MappingCandidates[mapping.PreviousPageId] =
            [previewChoice, storedChoice];
        var pages = new RecordingComicPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        ComicMappingReviewItemViewModel row =
            Assert.Single(viewModel.ReconciliationMappings);
        if (clearSelection)
        {
            row.SelectedCandidate = Assert.Single(row.Candidates);
            row.SelectedCandidate = null;
        }
        else
        {
            row.IsAccepted = false;
        }

        await viewModel.LoadMoreMappingCandidatesCommand.ExecuteAsync(null);

        Assert.Null(row.SelectedCandidate);
        if (clearSelection)
        {
            Assert.Null(row.SelectedPageId);
        }
        else
        {
            Assert.False(row.IsAccepted);
        }

        await viewModel.MapPreviousReconciliationCommand.ExecuteAsync(null);
        Assert.Empty(store.ResolveRequests);
    }

    private static string PercentageText(double pageOffset)
    {
        double percentage = Math.Clamp(
            Math.Ceiling(pageOffset * 1000d) / 10d,
            0.1d,
            100d);
        return string.Format(
            CultureInfo.CurrentCulture,
            "About {0}% into page",
            percentage.ToString(
                "0.#",
                CultureInfo.CurrentCulture));
    }

    private static ComicReaderViewModel CreateViewModel(
        RecordingComicStore store,
        RecordingComicPageSource pages,
        Func<
            ComicPageContent,
            CancellationToken,
            Task<Microsoft.UI.Xaml.Media.ImageSource?>>? decodePage = null,
        Func<
            ComicPageContent,
            CancellationToken,
            Task<Microsoft.UI.Xaml.Media.ImageSource?>>? decodeThumbnail = null,
        IUiStringProvider? strings = null,
        IComicReaderWriteAdmission? writeAdmission = null,
        bool isEditorSession = false,
        ComicReaderSessionMode sessionMode =
            ComicReaderSessionMode.Editor)
    {
        var service = new ComicReadingService(store, pages);
        return new ComicReaderViewModel(
            strings ?? UiStringTestData.FromResources("zh-Hans"),
            new FixedComicReadingServiceFactory(service),
            decodePage: decodePage ?? ((_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(
                    null)),
            decodeThumbnail: decodeThumbnail,
            writeAdmission: writeAdmission,
            isEditorSession: isEditorSession,
            sessionMode: sessionMode);
    }

    private static ComicPageRow SqlitePage(
        Guid pageId,
        Guid sourceVersionId,
        int sourceOrder,
        string entryName,
        ComicSourceVersionRow version) =>
        new()
        {
            Id = pageId,
            SourceVersionId = sourceVersionId,
            SourceVersion = version,
            EntryIndex = sourceOrder,
            EntryName = entryName,
            SourceOrder = sourceOrder,
            DisplayOrder = sourceOrder,
            ImageFormat = "png",
            Length = 3,
            CompressedLength = 3,
            Crc32 = checked((uint)(sourceOrder + 1)),
            ArchiveEntryIndex = sourceOrder,
            ArchiveCompressedLength = 3,
            ArchiveCrc32 = checked((uint)(sourceOrder + 1)),
            Width = 1,
            Height = 1
        };

    private sealed class StableComicSqliteFixture : IAsyncDisposable
    {
        private readonly string _root;

        private StableComicSqliteFixture(
            string root,
            string databasePath,
            string libraryPath,
            SqliteFactory factory)
        {
            _root = root;
            DatabasePath = databasePath;
            LibraryPath = libraryPath;
            Factory = factory;
        }

        public string DatabasePath { get; }

        public string LibraryPath { get; }

        public SqliteFactory Factory { get; }

        public ComicLibraryBinding Binding =>
            new(DatabasePath, LibraryPath);

        public SqliteFactory CreateFreshFactory() =>
            new(
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(new SqliteConnectionStringBuilder
                    {
                        DataSource = DatabasePath,
                        Mode = SqliteOpenMode.ReadWrite,
                        Pooling = false
                    }.ToString())
                    .Options);

        public static async Task<StableComicSqliteFixture>
            CreateAsync(CancellationToken cancellationToken)
        {
            string root = Directory.CreateTempSubdirectory(
                "tf-comic-stable-").FullName;
            string inbox = Directory.CreateDirectory(
                Path.Combine(root, "inbox")).FullName;
            string library = Directory.CreateDirectory(
                Path.Combine(root, "library")).FullName;
            string work = Directory.CreateDirectory(
                Path.Combine(root, "work")).FullName;
            string database = Path.Combine(root, "stable-order.db");
            var factory = new SqliteFactory(
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(new SqliteConnectionStringBuilder
                    {
                        DataSource = database,
                        Mode = SqliteOpenMode.ReadWriteCreate,
                        Pooling = false
                    }.ToString())
                    .Options);
            await using (MediaDesktopDbContext context =
                await factory.CreateDbContextAsync(cancellationToken))
            {
                await context.Database.EnsureCreatedAsync(
                    cancellationToken);
            }
            await new EfDirectorySettingsStore(factory).SaveAsync(
                new LibraryFolders(inbox, library, work),
                cancellationToken);
            return new(
                root,
                Path.GetFullPath(database),
                Path.GetFullPath(library),
                factory);
        }

        public ValueTask DisposeAsync()
        {
            Directory.Delete(_root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SqliteFactory(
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

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await Task.Yield();
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class ComicReaderAdmissionStrings(
        IUiStringProvider inner) : IUiStringProvider
    {
        public string Get(string key) =>
            key == UiTextKey.ComicReaderWriterUnavailable
                ? "The comic editor owns this comic."
                : inner.Get(key);
    }

    private static ReadingBookmarkNavigationFixture
        CreateReadingBookmarkNavigationFixture(
            ComicProgress? progress = null)
    {
        string[] names = ["p1.png", "p2.png", "p3.png", "p4.png", "p5.png"];
        ComicVolumeState baseVolume = Volume(names: names);
        var arc24 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000024"),
            baseVolume.DisplayPageIds[0],
            0.9,
            "Arc");
        var arc12 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000012"),
            baseVolume.DisplayPageIds[1],
            0.501,
            "Arc");
        var arc19 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000019"),
            baseVolume.DisplayPageIds[1],
            0.504,
            "Arc");
        var arc35 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000035"),
            baseVolume.DisplayPageIds[1],
            0.504,
            "Arc");
        var tide14 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000014"),
            baseVolume.DisplayPageIds[2],
            0.75,
            "Tide");
        var solo17 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000017"),
            baseVolume.DisplayPageIds[3],
            0,
            "Solo");
        var solo41 = new ComicBookmark(
            Guid.Parse("00000000-0000-0000-0000-000000000041"),
            baseVolume.DisplayPageIds[4],
            0.25,
            "Solo");
        ComicVolumeState volume = Volume(
            names: names,
            progress: progress,
            bookmarks:
            [
                solo41,
                arc35,
                solo17,
                tide14,
                arc19,
                arc12,
                arc24
            ]);
        return new ReadingBookmarkNavigationFixture(
            volume,
            arc24,
            arc12,
            arc19,
            arc35,
            solo17,
            solo41,
            tide14);
    }

    private sealed record ReadingBookmarkNavigationFixture(
        ComicVolumeState Volume,
        ComicBookmark Arc24,
        ComicBookmark Arc12,
        ComicBookmark Arc19,
        ComicBookmark Arc35,
        ComicBookmark Solo17,
        ComicBookmark Solo41,
        ComicBookmark Tide14);

    private static ComicVolumeState Volume(
        ComicVolumeStatus status = ComicVolumeStatus.Active,
        bool canUndo = false,
        bool canRedo = false,
        ComicReconciliationFacts? pendingReconciliation = null,
        string[]? names = null,
        IReadOnlyDictionary<Guid, ComicSourceTimeFacts>? pageTimes = null,
        Guid? sourceVersionId = null,
        string? sourceSha256 = null,
        ComicProgress? progress = null,
        IReadOnlyList<int>? displayIndexes = null,
        IEnumerable<ComicBookmark>? bookmarks = null)
    {
        string sha = sourceSha256 ?? new('A', 64);
        ComicPageManifest[] pages = (names ?? ["10.png", "2.png"])
            .Select((name, index) => new ComicPageManifest(
                ComicPageIdentity.Create(sha, index, name),
                index,
                index,
                name,
                ComicImageFormat.Png,
                64,
                64,
                0,
                1,
                1))
            .ToArray();
        var manifest = new ComicArchiveManifest(
            sha,
            128,
            pages,
            pageTimes);
        Guid[] displayPageIds = displayIndexes is null
            ? manifest.NaturalPageIds.ToArray()
            : displayIndexes
                .Select(index => manifest.NaturalPageIds[index])
                .ToArray();
        progress ??= new ComicProgress(
            displayPageIds[0],
            0,
            false,
            4);
        return new ComicVolumeState(
            AssetId,
            "book.cbz",
            manifest,
            ComicOrderKind.Natural,
            displayPageIds,
            7,
            progress,
            sourceVersionId ?? SourceVersionId,
            9,
            status,
            bookmarks: bookmarks,
            canUndo: canUndo,
            canRedo: canRedo,
            pendingReconciliation: pendingReconciliation);
    }

    private static ComicReconciliationFacts Reconciliation(
        ComicVolumeState active)
    {
        Guid previousSourceVersionId =
            Guid.Parse("33333333-4444-4555-8666-777777777777");
        ComicPageManifest previousPage = active.Manifest.Pages[0];
        ComicPageManifest currentPage = active.Manifest.Pages[1];
        var previous = new ComicSourceVersionState(
            previousSourceVersionId,
            active.Manifest,
            ComicOrderKind.Natural,
            active.Manifest.NaturalPageIds,
            3,
            4,
            new ComicProgress(previousPage.PageId, 0, false, 1),
            [],
            []);
        var mapping = new ComicPageMappingFact(
            previousPage.PageId,
            currentPage.PageId,
            "exact",
            100,
            "proposed",
            [new ComicMappingCandidate(currentPage.PageId, "exact", 100)],
            1,
            false);
        return new ComicReconciliationFacts(
            Guid.Parse("44444444-5555-4666-8777-888888888888"),
            AssetId,
            previousSourceVersionId,
            active.SourceVersionId,
            "needsreconcile",
            5,
            previous,
            [mapping],
            null);
    }

    private sealed class FixedComicReadingServiceFactory(
        ComicReadingService service) : IComicReadingServiceFactory
    {
        public Task<ComicReadingService> CreateAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(service);
        }
    }

    private sealed class RecordingComicPageSource(
        ComicLibraryBinding binding,
        bool failDispose = false,
        Func<ValueTask>? disposeAsync = null,
        TaskCompletionSource<bool>? openStarted = null,
        TaskCompletionSource<bool>? openRelease = null,
        Func<
            Guid,
            CancellationToken,
            Task<ComicPageContent>>? openPage = null)
        : IComicPageSource
    {
        private RecordingComicPageSession? _session;
        private readonly List<RecordingComicPageSession> _sessions = [];
        public ComicLibraryBinding Binding => binding;
        public int OpenCount { get; private set; }
        public int DisposeCount { get; private set; }
        public IReadOnlyList<Guid> OpenedPageIds =>
            _session?.OpenedPageIds ?? [];
        public IReadOnlyList<Guid> AllOpenedPageIds =>
            _sessions.SelectMany(item => item.OpenedPageIds).ToArray();

        public async Task<IComicPageSession> OpenAsync(
            ComicVolumeState volume,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCount++;
            openStarted?.TrySetResult(true);
            if (openRelease is not null)
            {
                await openRelease.Task;
            }

            _session = new RecordingComicPageSession(
                volume.Manifest,
                () =>
                {
                    DisposeCount++;
                    if (disposeAsync is not null)
                    {
                        return disposeAsync();
                    }

                    if (failDispose)
                    {
                        return ValueTask.FromException(
                            new IOException("fixture dispose failure"));
                    }

                    return ValueTask.CompletedTask;
                },
                openPage);
            _sessions.Add(_session);
            return _session;
        }
    }

    private sealed class RecordingComicPageSession(
        ComicArchiveManifest manifest,
        Func<ValueTask> disposed,
        Func<
            Guid,
            CancellationToken,
            Task<ComicPageContent>>? openPage) : IComicPageSession
    {
        private readonly List<Guid> _openedPageIds = [];
        public ComicArchiveManifest Manifest => manifest;
        public IReadOnlyList<Guid> OpenedPageIds => _openedPageIds;

        public Task<ComicPageContent> OpenPageAsync(
            Guid pageId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _openedPageIds.Add(pageId);
            if (openPage is not null)
            {
                return openPage(pageId, cancellationToken);
            }

            return Task.FromResult(new ComicPageContent(
                pageId,
                ComicImageFormat.Png,
                1,
                1,
                new MemoryStream(new byte[] { 1 }, writable: false)));
        }

        public ValueTask DisposeAsync() => disposed();
    }

    private sealed class RecordingComicStore(ComicVolumeState volume)
        : IComicReadingStore
    {
        private ComicVolumeState? _state = volume;
        public ComicLibraryBinding Binding { get; } = new(
            Path.Combine(AppContext.BaseDirectory, "comic-fixture.db"),
            Path.Combine(AppContext.BaseDirectory, "comic-library"));
        public List<OrderRequest> OrderRequests { get; } = [];
        public List<ProgressRequest> ProgressRequests { get; } = [];
        public List<HistoryRequest> HistoryRequests { get; } = [];
        public List<BookmarkRequest> BookmarkRequests { get; } = [];
        public List<RenameBookmarkRequest> RenameBookmarkRequests { get; } = [];
        public List<Guid> DeletedBookmarkIds { get; } = [];
        public List<ComicResolveRequest> ResolveRequests { get; } = [];
        public Queue<ComicVolumeState?> LoadResults { get; } = [];
        public Dictionary<Guid, IReadOnlyList<ComicMappingCandidate>>
            MappingCandidates { get; } = [];
        public TaskCompletionSource<bool>? ProgressStarted { get; set; }
        public TaskCompletionSource<bool>? ProgressRelease { get; set; }
        public ComicWriteResult? ProgressResult { get; set; }
        public TaskCompletionSource<bool>? RenameStarted { get; set; }
        public TaskCompletionSource<bool>? RenameRelease { get; set; }
        public ComicWriteResult? RenameBookmarkResult { get; set; }
        private readonly List<ComicVolumeState> _orderStates = [];
        private readonly Stack<ComicVolumeState> _redoOrderStates = [];

        public Task<ComicVolumeState?> LoadAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LoadResults.Count > 0)
            {
                return Task.FromResult(LoadResults.Dequeue());
            }

            return Task.FromResult(_state);
        }

        public Task<ComicWriteResult> SetOrderAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedOrderVersion,
            ComicOrderKind kind,
            IReadOnlyList<Guid> pageIds,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OrderRequests.Add(new(
                expectedSourceVersionId,
                expectedSourceSha256,
                expectedOrderVersion,
                kind,
                pageIds.ToArray()));
            _orderStates.Add(_state!);
            _redoOrderStates.Clear();
            _state = Copy(
                orderKind: kind,
                displayPageIds: pageIds,
                orderVersion: expectedOrderVersion + 1,
                historyVersion: _state!.HistoryVersion + 1);
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _state));
        }

        public async Task<ComicWriteResult> SetProgressAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedProgressVersion,
            Guid pageId,
            double pageOffset,
            bool completed,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProgressRequests.Add(new(
                expectedSourceVersionId,
                expectedSourceSha256,
                expectedProgressVersion,
                pageId,
                pageOffset,
                completed));
            ProgressStarted?.TrySetResult(true);
            if (ProgressRelease is not null)
            {
                await ProgressRelease.Task;
            }

            if (ProgressResult is not null)
            {
                return ProgressResult;
            }

            _state = Copy(progress: new ComicProgress(
                pageId,
                pageOffset,
                completed,
                expectedProgressVersion + 1));
            return new ComicWriteResult(
                ComicWriteStatus.Applied,
                _state);
        }

        public Task<ComicWriteResult> MoveHistoryAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedOrderVersion,
            long expectedHistoryVersion,
            bool redo,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HistoryRequests.Add(new(
                expectedSourceVersionId,
                expectedSourceSha256,
                expectedOrderVersion,
                expectedHistoryVersion,
                redo));
            if (redo)
            {
                if (_redoOrderStates.TryPop(out ComicVolumeState? next))
                {
                    _orderStates.Add(_state!);
                    _state = next;
                }
            }
            else if (_orderStates.Count > 0)
            {
                _redoOrderStates.Push(_state!);
                _state = _orderStates[^1];
                _orderStates.RemoveAt(_orderStates.Count - 1);
            }

            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _state));
        }

        public Task<ComicWriteResult> SaveBookmarkAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedHistoryVersion,
            ComicBookmark bookmark,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ComicBookmark saved = bookmark with { Id = Guid.NewGuid() };
            BookmarkRequests.Add(new(
                expectedSourceVersionId,
                expectedSourceSha256,
                expectedHistoryVersion,
                saved));
            _state = Copy(
                bookmarks: _state!.Bookmarks.Append(saved).ToArray());
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _state));
        }

        public Task<ComicWriteResult> DeleteBookmarkAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedHistoryVersion,
            Guid bookmarkId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DeletedBookmarkIds.Add(bookmarkId);
            _state = Copy(bookmarks:
                _state!.Bookmarks.Where(mark => mark.Id != bookmarkId).ToArray(),
                historyVersion: expectedHistoryVersion + 1);
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _state));
        }

        public async Task<ComicWriteResult> RenameBookmarkAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedHistoryVersion,
            ComicBookmark expectedBookmark,
            string label,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RenameStarted?.TrySetResult(true);
            if (RenameRelease is not null)
            {
                await RenameRelease.Task.WaitAsync(cancellationToken);
            }
            if (RenameBookmarkResult is not null)
            {
                return RenameBookmarkResult;
            }
            ComicBookmark? current = _state?.Bookmarks.SingleOrDefault(
                bookmark => bookmark.Id == expectedBookmark.Id);
            if (current is null)
            {
                return new ComicWriteResult(
                    ComicWriteStatus.NotFound,
                    _state);
            }
            if (current != expectedBookmark)
            {
                return new ComicWriteResult(
                    ComicWriteStatus.VersionConflict,
                    _state);
            }

            RenameBookmarkRequests.Add(new(
                expectedSourceVersionId,
                expectedSourceSha256,
                expectedHistoryVersion,
                current,
                label));
            ComicBookmark renamed = current with
            {
                Label = label.Trim()
            };
            _state = Copy(bookmarks: _state!.Bookmarks
                .Select(bookmark =>
                    bookmark.Id == renamed.Id ? renamed : bookmark)
                .ToArray(),
                historyVersion: expectedHistoryVersion + 1);
            return new ComicWriteResult(
                ComicWriteStatus.Applied,
                _state);
        }

        public Task<IReadOnlyList<ComicOrderSnapshot>>
            LoadHistoryAsync(
                Guid assetId,
                Guid sourceVersionId,
                CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ComicOrderSnapshot>>([]);

        public Task<ComicReconciliationFacts?> LoadReconciliationAsync(
            Guid assetId,
            Guid reconciliationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(_state?.PendingReconciliation);

        public Task<ComicCandidatePage> LoadMappingCandidatesAsync(
            Guid assetId,
            Guid reconciliationId,
            Guid previousPageId,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<ComicMappingCandidate> candidates =
                MappingCandidates.GetValueOrDefault(previousPageId)
                ?? _state?.PendingReconciliation?.Mappings
                    .SingleOrDefault(item =>
                        item.PreviousPageId == previousPageId)
                    ?.Candidates
                ?? [];
            return Task.FromResult(new ComicCandidatePage(
                candidates.Skip(offset).Take(count).ToArray(),
                candidates.Count,
                offset));
        }

        public Task<ComicWriteResult> ResolveReconciliationAsync(
            Guid assetId,
            ComicResolveRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolveRequests.Add(request);
            _state = Copy(
                status: ComicVolumeStatus.Active,
                pendingReconciliation: null);
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _state));
        }

        private ComicVolumeState Copy(
            ComicOrderKind? orderKind = null,
            IEnumerable<Guid>? displayPageIds = null,
            long? orderVersion = null,
            ComicProgress? progress = null,
            long? historyVersion = null,
            ComicVolumeStatus? status = null,
            IEnumerable<ComicBookmark>? bookmarks = null,
            ComicReconciliationFacts? pendingReconciliation = null) =>
            new(
                _state!.AssetId,
                _state.LibraryRelativePath,
                _state.Manifest,
                orderKind ?? _state.OrderKind,
                displayPageIds ?? _state.DisplayPageIds,
                orderVersion ?? _state.OrderVersion,
                progress ?? _state.Progress,
                _state.SourceVersionId,
                historyVersion ?? _state.HistoryVersion,
                status ?? _state.Status,
                bookmarks ?? _state.Bookmarks,
                _state.CurrentOrderSnapshotId,
                _state.CanUndo,
                _state.CanRedo,
                pendingReconciliation);
    }

    private sealed record OrderRequest(
        Guid SourceVersionId,
        string SourceSha256,
        long OrderVersion,
        ComicOrderKind Kind,
        IReadOnlyList<Guid> PageIds);

    private sealed record ProgressRequest(
        Guid SourceVersionId,
        string SourceSha256,
        long ProgressVersion,
        Guid PageId,
        double PageOffset,
        bool Completed);

    private sealed record HistoryRequest(
        Guid SourceVersionId,
        string SourceSha256,
        long OrderVersion,
        long HistoryVersion,
        bool Redo);

    private sealed record BookmarkRequest(
        Guid SourceVersionId,
        string SourceSha256,
        long HistoryVersion,
        ComicBookmark Bookmark);

    private sealed record RenameBookmarkRequest(
        Guid SourceVersionId,
        string SourceSha256,
        long HistoryVersion,
        ComicBookmark ExpectedBookmark,
        string Label);

    private sealed class TrackingReadStream(
        byte[] content,
        Action disposed) : MemoryStream(content, writable: false)
    {
        private int _disposed;

        protected override void Dispose(bool disposing)
        {
            if (disposing
                && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                disposed();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                disposed();
            }

            await base.DisposeAsync();
            GC.SuppressFinalize(this);
        }
    }

    private sealed class FailingDisposeReadStream : MemoryStream
    {
        private readonly Action? _failed;
        private int _disposeAttempts;

        public FailingDisposeReadStream(Action? failed = null)
            : base(new byte[] { 1 }, writable: false)
        {
            _failed = failed;
        }

        public int DisposeAttempts =>
            Volatile.Read(ref _disposeAttempts);

        public override ValueTask DisposeAsync()
        {
            int attempt = Interlocked.Increment(ref _disposeAttempts);
            if (attempt == 1)
            {
                _failed?.Invoke();
                return ValueTask.FromException(new IOException(
                    "fixture thumbnail stream dispose failure"));
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestImageSource : ImageSource
    {
        public TestImageSource()
            : base(CreateDerivedComposed())
        {
        }

        private static WinRT.DerivedComposed CreateDerivedComposed() =>
            (WinRT.DerivedComposed)(Activator.CreateInstance(
                typeof(WinRT.DerivedComposed),
                nonPublic: true)
                ?? throw new InvalidOperationException(
                    "Cannot create a managed ImageSource wrapper."));
    }
}
