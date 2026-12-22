using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class ComicReaderPageRangeSelectionTests
{
    private static readonly Guid AssetId =
        Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid OtherAssetId =
        Guid.Parse("22222222-3333-4444-8555-666666666666");
    private static readonly Guid SourceVersionId =
        Guid.Parse("33333333-4444-4555-8666-777777777777");
    private static readonly Guid OtherSourceVersionId =
        Guid.Parse("44444444-5555-4666-8777-888888888888");

    [Theory]
    [InlineData("1", "1", 5, 1, 1)]
    [InlineData("2", "4", 5, 2, 4)]
    [InlineData("002", "003", 5, 2, 3)]
    [InlineData(" 0003 ", "3", 5, 3, 3)]
    public void Range_parser_accepts_decimal_pages_and_leading_zeroes(
        string start,
        string end,
        int pageCount,
        int expectedStart,
        int expectedEnd)
    {
        Assert.True(ComicReaderViewModel.TryParsePageRangeSelection(
            start,
            end,
            pageCount,
            out int startPage,
            out int endPage));
        Assert.Equal(expectedStart, startPage);
        Assert.Equal(expectedEnd, endPage);
    }

    [Theory]
    [InlineData("", "2", 5)]
    [InlineData("   ", "2", 5)]
    [InlineData(null, "2", 5)]
    [InlineData("0", "2", 5)]
    [InlineData("000", "00", 5)]
    [InlineData("1", "000", 5)]
    [InlineData("-1", "2", 5)]
    [InlineData("+1", "2", 5)]
    [InlineData("1.0", "2", 5)]
    [InlineData("１", "２", 5)]
    [InlineData("1", "2e0", 5)]
    [InlineData("1 2", "3", 5)]
    [InlineData("3", "2", 5)]
    [InlineData("0", "5", 5)]
    [InlineData("1", "6", 5)]
    [InlineData("6", "6", 5)]
    [InlineData(
        "999999999999999999999999999999",
        "999999999999999999999999999999",
        5)]
    [InlineData("1", "2", 0)]
    public void Range_parser_rejects_invalid_or_incomplete_values_as_one_unit(
        string? start,
        string? end,
        int pageCount)
    {
        Assert.False(ComicReaderViewModel.TryParsePageRangeSelection(
            start,
            end,
            pageCount,
            out int startPage,
            out int endPage));
        Assert.Equal(0, startPage);
        Assert.Equal(0, endPage);
    }

    [Fact]
    public async Task Applying_range_replaces_only_selection_and_uses_start_as_primary()
    {
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            ["same.png", "same.png", "same.png", "same.png", "same.png"]);
        var store = new RangeComicStore(volume);
        var pages = new RecordingPageSource(store.Binding);
        var previewImage = new TestImageSource();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            pageImage: previewImage);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        Assert.Same(previewImage, viewModel.CurrentPageImage);

        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        viewModel.SetSelectedPages([items[1], items[4]], items[4]);
        viewModel.MoveTargetPage = items[0];
        long selectionVersion = viewModel.SelectionVersion;
        Guid? currentPageId = viewModel.CurrentPageId;
        ComicProgress progress = viewModel.Volume!.Progress;
        int openedPages = pages.OpenedPageIds.Count;

        viewModel.PageRangeStartInput = "002";
        viewModel.PageRangeEndInput = "003";

        Assert.Equal(new[] { items[1], items[4] }, viewModel.SelectedPages);
        Assert.Same(items[4], viewModel.SelectedPage);
        Assert.Equal("起页", viewModel.PageRangeStartLabel);
        Assert.Equal("止页", viewModel.PageRangeEndLabel);
        Assert.Equal("应用范围", viewModel.PageRangeApplyLabel);

        Assert.True(viewModel.TryApplyPageRangeSelection());

        Assert.Equal(new[] { items[1], items[2] }, viewModel.SelectedPages);
        Assert.Same(items[1], viewModel.SelectedPage);
        Assert.Equal(
            new[] { false, true, true, false, false },
            items.Select(item => item.IsSelected));
        Assert.Equal("已选择 2 页", viewModel.SelectionSummary);
        Assert.True(viewModel.SelectionVersion > selectionVersion);
        Assert.Same(items[0], viewModel.MoveTargetPage);
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Same(progress, viewModel.Volume.Progress);
        Assert.Same(previewImage, viewModel.CurrentPageImage);
        Assert.Equal(openedPages, pages.OpenedPageIds.Count);
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.ProgressRequests);
        Assert.Empty(store.HistoryRequests);
        Assert.Equal(0, store.BookmarkWriteCount);
        Assert.Equal(string.Empty, viewModel.PageRangeSelectionError);

        viewModel.PageRangeStartInput = "4";
        viewModel.PageRangeEndInput = "0004";
        Assert.True(viewModel.TryApplyPageRangeSelection());
        Assert.Equal(new[] { items[3] }, viewModel.SelectedPages);
        Assert.Same(items[3], viewModel.SelectedPage);
    }

    [Theory]
    [InlineData("", "2")]
    [InlineData("0", "2")]
    [InlineData("-1", "2")]
    [InlineData("+1", "2")]
    [InlineData("1.0", "2")]
    [InlineData("4", "3")]
    [InlineData("1", "6")]
    [InlineData("999999999999999999999999999999", "2")]
    public async Task Invalid_application_preserves_manual_selection_and_reports_error(
        string start,
        string end)
    {
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            ["1.png", "2.png", "3.png", "4.png", "5.png"]);
        var store = new RangeComicStore(volume);
        var pages = new RecordingPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        viewModel.SetSelectedPages([items[0], items[3]], items[3]);
        viewModel.MoveTargetPage = items[1];
        Guid[] selectedIds = viewModel.SelectedPages
            .Select(page => page.PageId)
            .ToArray();
        Guid primaryId = viewModel.SelectedPage!.PageId;
        Guid moveTargetId = viewModel.MoveTargetPage!.PageId;
        long selectionVersion = viewModel.SelectionVersion;
        Guid? currentPageId = viewModel.CurrentPageId;

        viewModel.PageRangeStartInput = start;
        viewModel.PageRangeEndInput = end;

        Assert.False(viewModel.TryApplyPageRangeSelection());

        Assert.Equal(
            "请输入有效的起页和止页（1 到 5，且起页不大于止页）。",
            viewModel.PageRangeSelectionError);
        Assert.Equal(
            Visibility.Visible,
            viewModel.PageRangeSelectionErrorVisibility);
        Assert.Equal(selectedIds, viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Equal(primaryId, viewModel.SelectedPage?.PageId);
        Assert.Equal(moveTargetId, viewModel.MoveTargetPage?.PageId);
        Assert.Equal(selectionVersion, viewModel.SelectionVersion);
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.ProgressRequests);
        Assert.Empty(store.HistoryRequests);
        Assert.Equal(0, store.BookmarkWriteCount);

        viewModel.PageRangeStartInput = "2";
        Assert.Equal(string.Empty, viewModel.PageRangeSelectionError);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.PageRangeSelectionErrorVisibility);
        Assert.Equal(selectedIds, viewModel.SelectedPages.Select(page => page.PageId));
    }

    [Fact]
    public async Task Range_after_reorder_uses_current_order_and_original_undo_still_works()
    {
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            ["1.png", "2.png", "3.png", "4.png", "5.png"]);
        var store = new RangeComicStore(volume);
        var pages = new RecordingPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicPageItemViewModel[] original = viewModel.Pages.ToArray();
        Guid[] originalIds = original.Select(page => page.PageId).ToArray();
        Guid? currentPageId = viewModel.CurrentPageId;
        viewModel.PageRangeStartInput = "2";
        viewModel.PageRangeEndInput = "4";
        viewModel.SetSelectedPages([original[1], original[2]], original[2]);
        viewModel.MoveTargetPage = original[4];
        await viewModel.MoveAfterPageCommand.ExecuteAsync(null);

        Assert.Equal("2", viewModel.PageRangeStartInput);
        Assert.Equal("4", viewModel.PageRangeEndInput);
        Guid[] reorderedIds = viewModel.Pages
            .Select(page => page.PageId)
            .ToArray();
        Assert.Equal(
            new[]
            {
                originalIds[0],
                originalIds[3],
                originalIds[4],
                originalIds[1],
                originalIds[2]
            },
            reorderedIds);

        Assert.True(viewModel.TryApplyPageRangeSelection());

        Assert.Equal(
            new[]
            {
                originalIds[3],
                originalIds[4],
                originalIds[1]
            },
            viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Equal(originalIds[3], viewModel.SelectedPage?.PageId);
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Single(store.OrderRequests);
        Assert.Empty(store.ProgressRequests);
        Assert.Empty(store.HistoryRequests);

        Assert.True(viewModel.UndoCommand.CanExecute(null));
        await viewModel.UndoCommand.ExecuteAsync(null);

        Assert.Equal(
            originalIds,
            viewModel.Volume!.DisplayPageIds);
        Assert.Equal(originalIds, viewModel.Pages.Select(page => page.PageId));
        Assert.Equal(currentPageId, viewModel.CurrentPageId);
        Assert.Equal("2", viewModel.PageRangeStartInput);
        Assert.Equal("4", viewModel.PageRangeEndInput);
        Assert.Equal(originalIds[3], viewModel.SelectedPage?.PageId);
        Assert.Equal(
            new[]
            {
                originalIds[1],
                originalIds[3],
                originalIds[4]
            },
            viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Single(store.HistoryRequests);
        Assert.True(store.HistoryRequests[0].Redo == false);
        Assert.Single(store.OrderRequests);
        Assert.Empty(store.ProgressRequests);
    }

    [Fact]
    public async Task Book_switch_clears_stale_range_input_without_auto_selecting()
    {
        ComicVolumeState first = CreateVolume(
            AssetId,
            SourceVersionId,
            ["a1.png", "a2.png", "a3.png", "a4.png"]);
        ComicVolumeState second = CreateVolume(
            OtherAssetId,
            OtherSourceVersionId,
            ["b1.png", "b2.png", "b3.png", "b4.png", "b5.png", "b6.png", "b7.png"],
            shaCharacter: 'B');
        var store = new RangeComicStore(first, second);
        var pages = new RecordingPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicPageItemViewModel[] firstItems = viewModel.Pages.ToArray();
        viewModel.SetSelectedPages([firstItems[0], firstItems[2]], firstItems[2]);
        viewModel.PageRangeStartInput = "2";
        viewModel.PageRangeEndInput = "4";
        Guid[] firstSelectedIds = viewModel.SelectedPages
            .Select(page => page.PageId)
            .ToArray();

        await viewModel.LoadAsync(
            OtherAssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, viewModel.PageRangeStartInput);
        Assert.Equal(string.Empty, viewModel.PageRangeEndInput);
        Assert.Equal(string.Empty, viewModel.PageRangeSelectionError);
        Assert.Equal(second.AssetId, viewModel.Volume?.AssetId);
        Assert.Equal(
            new[] { second.DisplayPageIds[0] },
            viewModel.SelectedPages.Select(page => page.PageId));
        Assert.DoesNotContain(
            viewModel.SelectedPages.Select(page => page.PageId),
            pageId => firstSelectedIds.Contains(pageId));

        Assert.False(viewModel.TryApplyPageRangeSelection());
        Assert.Equal(
            "请输入有效的起页和止页（1 到 7，且起页不大于止页）。",
            viewModel.PageRangeSelectionError);
        Assert.Equal(
            new[] { second.DisplayPageIds[0] },
            viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.ProgressRequests);
        Assert.Empty(store.HistoryRequests);
        Assert.Equal(0, store.BookmarkWriteCount);
    }

    [Fact]
    public async Task Source_switch_of_same_asset_clears_stale_range_input()
    {
        ComicVolumeState first = CreateVolume(
            AssetId,
            SourceVersionId,
            ["a1.png", "a2.png", "a3.png"]);
        var store = new RangeComicStore(first);
        var pages = new RecordingPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);
        viewModel.PageRangeStartInput = "2";
        viewModel.PageRangeEndInput = "3";

        ComicVolumeState replacement = CreateVolume(
            AssetId,
            OtherSourceVersionId,
            ["a1-new.png", "a2-new.png", "a3-new.png"],
            shaCharacter: 'C');
        store.SetVolume(replacement);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        Assert.Equal(OtherSourceVersionId, viewModel.Volume?.SourceVersionId);
        Assert.Equal(string.Empty, viewModel.PageRangeStartInput);
        Assert.Equal(string.Empty, viewModel.PageRangeEndInput);
        Assert.Equal(
            new[] { replacement.DisplayPageIds[0] },
            viewModel.SelectedPages.Select(page => page.PageId));
        Assert.False(viewModel.TryApplyPageRangeSelection());
        Assert.Empty(store.OrderRequests);
    }

    [Fact]
    public async Task Stale_page_rows_are_rejected_without_changing_selection()
    {
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            ["1.png", "2.png", "3.png", "4.png"]);
        var store = new RangeComicStore(volume);
        var pages = new RecordingPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        viewModel.SetSelectedPages([items[1], items[3]], items[3]);
        Guid[] selectedIds = viewModel.SelectedPages
            .Select(page => page.PageId)
            .ToArray();
        Guid primaryId = viewModel.SelectedPage!.PageId;
        long selectionVersion = viewModel.SelectionVersion;
        viewModel.PageRangeStartInput = "1";
        viewModel.PageRangeEndInput = "2";

        // Simulate a stale control list whose row order no longer matches the
        // VM's authoritative DisplayPageIds order.
        viewModel.Pages.Move(0, 1);
        Assert.False(viewModel.TryApplyPageRangeSelection());

        Assert.Equal(selectedIds, viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Equal(primaryId, viewModel.SelectedPage?.PageId);
        Assert.Equal(selectionVersion, viewModel.SelectionVersion);
        Assert.Empty(store.OrderRequests);
        Assert.Equal(0, store.BookmarkWriteCount);
    }

    [Fact]
    public async Task Busy_editor_rejects_range_until_original_edit_finishes()
    {
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            ["1.png", "2.png", "3.png", "4.png", "5.png"]);
        var store = new RangeComicStore(volume)
        {
            OrderStarted = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously),
            OrderRelease = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var pages = new RecordingPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        viewModel.SetSelectedPages([items[0]], items[0]);
        Task moveTask = viewModel.MovePageDownCommand.ExecuteAsync(null);
        await store.OrderStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsBusy);

        viewModel.PageRangeStartInput = "2";
        viewModel.PageRangeEndInput = "4";
        Assert.False(viewModel.TryApplyPageRangeSelection());
        Assert.Equal(new[] { items[0] }, viewModel.SelectedPages);
        Assert.Same(items[0], viewModel.SelectedPage);

        store.OrderRelease.TrySetResult(true);
        await moveTask;
        Assert.False(viewModel.IsBusy);
        Assert.Single(store.OrderRequests);

        Assert.True(viewModel.TryApplyPageRangeSelection());
        Assert.Equal(
            new[]
            {
                viewModel.Pages[1],
                viewModel.Pages[2],
                viewModel.Pages[3]
            },
            viewModel.SelectedPages);
        Assert.Same(viewModel.Pages[1], viewModel.SelectedPage);
        Assert.Single(store.OrderRequests);
    }

    [Theory]
    [InlineData(ComicReaderSessionMode.Preview)]
    [InlineData(ComicReaderSessionMode.Reading)]
    public async Task Non_editor_sessions_cannot_apply_range_selection(
        ComicReaderSessionMode mode)
    {
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            ["1.png", "2.png", "3.png", "4.png"]);
        var store = new RangeComicStore(volume);
        var pages = new RecordingPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages, mode);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        viewModel.SetSelectedPages([items[1]], items[1]);
        Guid[] selectedIds = viewModel.SelectedPages
            .Select(page => page.PageId)
            .ToArray();
        viewModel.PageRangeStartInput = "2";
        viewModel.PageRangeEndInput = "4";

        Assert.False(viewModel.TryApplyPageRangeSelection());
        Assert.Equal(selectedIds, viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Equal(string.Empty, viewModel.PageRangeSelectionError);
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.ProgressRequests);
        Assert.Empty(store.HistoryRequests);
    }

    [Fact]
    public async Task Host_stop_seal_blocks_range_selection()
    {
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            ["1.png", "2.png", "3.png", "4.png"]);
        var store = new RangeComicStore(volume);
        var pages = new RecordingPageSource(store.Binding);
        var admission = new ComicReaderWriteAdmission();
        ComicReaderViewModel viewModel = CreateViewModel(
            store,
            pages,
            writeAdmission: admission);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        viewModel.SetSelectedPages([items[0], items[2]], items[2]);
        Guid[] selectedIds = viewModel.SelectedPages
            .Select(page => page.PageId)
            .ToArray();
        admission.SealForHostStop();
        viewModel.PageRangeStartInput = "2";
        viewModel.PageRangeEndInput = "3";

        Assert.False(viewModel.TryApplyPageRangeSelection());
        Assert.Equal(selectedIds, viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Empty(store.OrderRequests);
    }

    [Fact]
    public async Task Cleanup_failure_blocks_range_selection()
    {
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            ["1.png", "2.png", "3.png", "4.png"]);
        var store = new RangeComicStore(volume);
        var pages = new RecordingPageSource(store.Binding, failDispose: true);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        ComicPageItemViewModel[] items = viewModel.Pages.ToArray();
        viewModel.SetSelectedPages([items[0], items[1]], items[1]);
        Guid[] selectedIds = viewModel.SelectedPages
            .Select(page => page.PageId)
            .ToArray();
        Assert.False(await viewModel.CloseForShutdownAsync(
            TestContext.Current.CancellationToken));
        viewModel.PageRangeStartInput = "2";
        viewModel.PageRangeEndInput = "3";

        Assert.False(viewModel.TryApplyPageRangeSelection());
        Assert.Equal(selectedIds, viewModel.SelectedPages.Select(page => page.PageId));
        Assert.Empty(store.OrderRequests);
    }

    [Fact]
    public async Task Large_range_uses_one_current_order_slice()
    {
        const int pageCount = 2048;
        ComicVolumeState volume = CreateVolume(
            AssetId,
            SourceVersionId,
            Enumerable.Range(1, pageCount)
                .Select(number => $"{number}.png")
                .ToArray());
        var store = new RangeComicStore(volume);
        var pages = new RecordingPageSource(store.Binding);
        ComicReaderViewModel viewModel = CreateViewModel(store, pages);
        await viewModel.LoadAsync(
            AssetId,
            TestContext.Current.CancellationToken);

        viewModel.SetSelectedPages(
            [viewModel.Pages[0], viewModel.Pages[^1]],
            viewModel.Pages[^1]);
        viewModel.PageRangeStartInput = "0513";
        viewModel.PageRangeEndInput = "1536";

        Assert.True(viewModel.TryApplyPageRangeSelection());
        Assert.Equal(1024, viewModel.SelectedPages.Count);
        Assert.Equal(
            volume.DisplayPageIds[512],
            viewModel.SelectedPages[0].PageId);
        Assert.Equal(
            volume.DisplayPageIds[1535],
            viewModel.SelectedPages[^1].PageId);
        Assert.Same(viewModel.Pages[512], viewModel.SelectedPage);
        Assert.True(viewModel.Pages[512].IsSelected);
        Assert.False(viewModel.Pages[511].IsSelected);
        Assert.False(viewModel.Pages[1536].IsSelected);
        Assert.Empty(store.OrderRequests);
        Assert.Empty(store.ProgressRequests);
        Assert.Empty(store.HistoryRequests);
    }

    private static ComicReaderViewModel CreateViewModel(
        RangeComicStore store,
        RecordingPageSource pages,
        ComicReaderSessionMode mode = ComicReaderSessionMode.Editor,
        IComicReaderWriteAdmission? writeAdmission = null,
        ImageSource? pageImage = null)
    {
        var service = new ComicReadingService(store, pages);
        return new ComicReaderViewModel(
            UiStringTestData.FromResources("zh-Hans"),
            new FixedReadingServiceFactory(service),
            decodePage: (_, _) =>
                Task.FromResult<ImageSource?>(pageImage),
            decodeThumbnail: (_, _) =>
                Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(null),
            writeAdmission: writeAdmission,
            sessionMode: mode);
    }

    private static ComicVolumeState CreateVolume(
        Guid assetId,
        Guid sourceVersionId,
        string[] names,
        char shaCharacter = 'A')
    {
        string sha = new(shaCharacter, 64);
        ComicPageManifest[] pages = names
            .Select((name, index) => new ComicPageManifest(
                ComicPageIdentity.Create(sha, index, name),
                index,
                index,
                name,
                ComicImageFormat.Png,
                64,
                64,
                checked((uint)(index + 1)),
                1,
                1))
            .ToArray();
        var manifest = new ComicArchiveManifest(sha, 128, pages);
        Guid[] displayPageIds = manifest.NaturalPageIds.ToArray();
        return new ComicVolumeState(
            assetId,
            $"{assetId:N}.cbz",
            manifest,
            ComicOrderKind.Natural,
            displayPageIds,
            7,
            new ComicProgress(displayPageIds[0], 0, false, 4),
            sourceVersionId,
            9);
    }

    private sealed class FixedReadingServiceFactory(
        ComicReadingService service) : IComicReadingServiceFactory
    {
        public Task<ComicReadingService> CreateAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(service);
        }
    }

    private sealed class RecordingPageSource(
        ComicLibraryBinding binding,
        bool failDispose = false) : IComicPageSource
    {
        private readonly List<Guid> _openedPageIds = [];
        public ComicLibraryBinding Binding { get; } = binding;
        public IReadOnlyList<Guid> OpenedPageIds => _openedPageIds;

        public Task<IComicPageSession> OpenAsync(
            ComicVolumeState volume,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IComicPageSession>(new RecordingPageSession(
                volume.Manifest,
                _openedPageIds,
                failDispose));
        }
    }

    private sealed class RecordingPageSession(
        ComicArchiveManifest manifest,
        List<Guid> openedPageIds,
        bool failDispose) : IComicPageSession
    {
        public ComicArchiveManifest Manifest { get; } = manifest;

        public Task<ComicPageContent> OpenPageAsync(
            Guid pageId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            openedPageIds.Add(pageId);
            return Task.FromResult(new ComicPageContent(
                pageId,
                ComicImageFormat.Png,
                1,
                1,
                new MemoryStream(new byte[] { 1 }, writable: false)));
        }

        public ValueTask DisposeAsync() =>
            failDispose
                ? ValueTask.FromException(new IOException(
                    "fixture dispose failure"))
                : ValueTask.CompletedTask;
    }

    private sealed class RangeComicStore : IComicReadingStore
    {
        private readonly Dictionary<Guid, ComicVolumeState> _states = [];
        private readonly Dictionary<Guid, Stack<ComicVolumeState>> _undo = [];
        private readonly Dictionary<Guid, Stack<ComicVolumeState>> _redo = [];

        public RangeComicStore(params ComicVolumeState[] volumes)
        {
            foreach (ComicVolumeState volume in volumes)
            {
                _states[volume.AssetId] = volume;
            }
        }

        public ComicLibraryBinding Binding { get; } = new(
            Path.Combine(AppContext.BaseDirectory, "range-fixture.db"),
            Path.Combine(AppContext.BaseDirectory, "range-fixture-library"));
        public List<OrderRequest> OrderRequests { get; } = [];
        public List<Guid> ProgressRequests { get; } = [];
        public List<HistoryRequest> HistoryRequests { get; } = [];
        public int BookmarkWriteCount { get; private set; }
        public TaskCompletionSource<bool>? OrderStarted { get; init; }
        public TaskCompletionSource<bool>? OrderRelease { get; init; }

        public void SetVolume(ComicVolumeState volume)
        {
            _states[volume.AssetId] = volume;
            _undo.Remove(volume.AssetId);
            _redo.Remove(volume.AssetId);
        }

        public Task<ComicVolumeState?> LoadAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_states.GetValueOrDefault(assetId));
        }

        public async Task<ComicWriteResult> SetOrderAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedOrderVersion,
            ComicOrderKind kind,
            IReadOnlyList<Guid> pageIds,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OrderStarted?.TrySetResult(true);
            if (OrderRelease is not null)
            {
                await OrderRelease.Task.WaitAsync(cancellationToken);
            }

            ComicVolumeState current = _states[assetId];
            OrderRequests.Add(new OrderRequest(
                expectedSourceVersionId,
                expectedSourceSha256,
                expectedOrderVersion,
                kind,
                pageIds.ToArray()));
            Push(_undo, assetId, current);
            _redo.Remove(assetId);
            _states[assetId] = Copy(
                current,
                orderKind: kind,
                displayPageIds: pageIds,
                orderVersion: expectedOrderVersion + 1,
                historyVersion: current.HistoryVersion + 1);
            return new ComicWriteResult(
                ComicWriteStatus.Applied,
                _states[assetId]);
        }

        public Task<ComicWriteResult> SetProgressAsync(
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
            ProgressRequests.Add(pageId);
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _states[assetId]));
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
            HistoryRequests.Add(new HistoryRequest(
                expectedSourceVersionId,
                expectedSourceSha256,
                expectedOrderVersion,
                expectedHistoryVersion,
                redo));
            ComicVolumeState current = _states[assetId];
            if (redo)
            {
                if (TryPop(_redo, assetId, out ComicVolumeState? next))
                {
                    Push(_undo, assetId, current);
                    _states[assetId] = Copy(next!);
                }
            }
            else if (TryPop(_undo, assetId, out ComicVolumeState? previous))
            {
                Push(_redo, assetId, current);
                _states[assetId] = Copy(previous!);
            }

            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _states[assetId]));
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
            BookmarkWriteCount++;
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _states[assetId]));
        }

        public Task<ComicWriteResult> RenameBookmarkAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedHistoryVersion,
            ComicBookmark expectedBookmark,
            string label,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BookmarkWriteCount++;
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _states[assetId]));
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
            BookmarkWriteCount++;
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _states[assetId]));
        }

        public Task<IReadOnlyList<ComicOrderSnapshot>> LoadHistoryAsync(
            Guid assetId,
            Guid sourceVersionId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ComicOrderSnapshot>>([]);
        }

        public Task<ComicReconciliationFacts?> LoadReconciliationAsync(
            Guid assetId,
            Guid reconciliationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<ComicReconciliationFacts?>(null);
        }

        public Task<ComicCandidatePage> LoadMappingCandidatesAsync(
            Guid assetId,
            Guid reconciliationId,
            Guid previousPageId,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ComicCandidatePage([], 0, offset));
        }

        public Task<ComicWriteResult> ResolveReconciliationAsync(
            Guid assetId,
            ComicResolveRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ComicWriteResult(
                ComicWriteStatus.Applied,
                _states[assetId]));
        }

        private ComicVolumeState Copy(
            ComicVolumeState current,
            ComicOrderKind? orderKind = null,
            IEnumerable<Guid>? displayPageIds = null,
            long? orderVersion = null,
            ComicProgress? progress = null,
            long? historyVersion = null)
        {
            Stack<ComicVolumeState> undo = StackFor(_undo, current.AssetId);
            Stack<ComicVolumeState> redo = StackFor(_redo, current.AssetId);
            return new ComicVolumeState(
                current.AssetId,
                current.LibraryRelativePath,
                current.SourceManifest,
                orderKind ?? current.OrderKind,
                displayPageIds ?? current.DisplayPageIds,
                orderVersion ?? current.OrderVersion,
                progress ?? current.Progress,
                current.SourceVersionId,
                historyVersion ?? current.HistoryVersion,
                current.Status,
                current.Bookmarks,
                current.CurrentOrderSnapshotId,
                canUndo: undo.Count > 0,
                canRedo: redo.Count > 0);
        }

        private static Stack<ComicVolumeState> StackFor(
            Dictionary<Guid, Stack<ComicVolumeState>> stacks,
            Guid assetId)
        {
            if (!stacks.TryGetValue(assetId, out Stack<ComicVolumeState>? stack))
            {
                stack = new Stack<ComicVolumeState>();
                stacks[assetId] = stack;
            }

            return stack;
        }

        private static void Push(
            Dictionary<Guid, Stack<ComicVolumeState>> stacks,
            Guid assetId,
            ComicVolumeState state)
        {
            StackFor(stacks, assetId).Push(state);
        }

        private static bool TryPop(
            Dictionary<Guid, Stack<ComicVolumeState>> stacks,
            Guid assetId,
            out ComicVolumeState? state)
        {
            state = null;
            return stacks.TryGetValue(assetId, out Stack<ComicVolumeState>? stack)
                && stack.TryPop(out state);
        }
    }

    private sealed record OrderRequest(
        Guid SourceVersionId,
        string SourceSha256,
        long OrderVersion,
        ComicOrderKind Kind,
        IReadOnlyList<Guid> PageIds);

    private sealed record HistoryRequest(
        Guid SourceVersionId,
        string SourceSha256,
        long OrderVersion,
        long HistoryVersion,
        bool Redo);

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
