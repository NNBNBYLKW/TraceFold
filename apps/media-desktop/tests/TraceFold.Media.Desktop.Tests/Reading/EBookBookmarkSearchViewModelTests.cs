using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Reading;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookBookmarkSearchViewModelTests
{
    [Fact]
    public async Task Search_lists_same_label_from_two_books_and_distinguishes_match_kind()
    {
        Guid firstAssetId = Guid.NewGuid();
        Guid secondAssetId = Guid.NewGuid();
        EBookReaderBookmarkSearchHit first = Hit(
            firstAssetId,
            "Alpha Notebook",
            "Shared marker",
            positionIndex0: 2,
            positionCount: 10,
            bookTitleMatch: false,
            bookmarkLabelMatch: true);
        EBookReaderBookmarkSearchHit second = Hit(
            secondAssetId,
            "Beta Notebook",
            "Shared marker",
            positionIndex0: 5,
            positionCount: 12,
            bookTitleMatch: false,
            bookmarkLabelMatch: true);
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                [first, second],
                Limited: false,
                HasAvailableBookmarks: true));
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            new UnavailableSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Shared"
        };
        viewModel.Expand();

        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.Equal(1, search.CallCount);
        Assert.Equal(2, viewModel.Results.Count);
        Assert.Equal(
            ["Alpha Notebook", "Beta Notebook"],
            viewModel.Results.Select(item => item.BookTitle));
        Assert.All(
            viewModel.Results,
            item => Assert.Equal(
                "Bookmark name match",
                item.MatchText));
        Assert.Contains(
            "Found 2",
            viewModel.StatusText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typing_does_not_search_and_query_change_cancels_in_flight_results()
    {
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult([], false, false),
            holdNext: true);
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            new UnavailableSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "First"
        };
        viewModel.Expand();
        Assert.Equal(0, search.CallCount);

        Task execute = viewModel.SearchCommand.ExecuteAsync(null);
        await search.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsSearching);

        viewModel.Query = "Second";
        await execute.WaitAsync(TestContext.Current.CancellationToken);

        Assert.False(viewModel.IsSearching);
        Assert.Empty(viewModel.Results);
        Assert.Equal(1, search.CallCount);
    }

    [Fact]
    public async Task Revalidation_rejects_a_deleted_or_replaced_hit()
    {
        EBookReaderBookmarkSearchHit hit = Hit(
            Guid.NewGuid(),
            "Book",
            "Shared",
            1,
            8,
            false,
            true);
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                [hit],
                false,
                true))
        {
            LookupResult = hit
        };
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            new UnavailableSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Shared"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel published =
            Assert.Single(viewModel.Results);

        search.Result = new EBookReaderBookmarkSearchResult(
            [],
            false,
            false);
        search.LookupResult = null;
        Assert.False(await viewModel.RevalidateHitAsync(
            published,
            TestContext.Current.CancellationToken));

        EBookReaderBookmarkSearchHit renamed =
            hit with { Bookmark = hit.Bookmark with { Label = "Renamed" } };
        search.Result = new EBookReaderBookmarkSearchResult(
            [renamed],
            false,
            true);
        search.LookupResult = renamed;
        Assert.False(await viewModel.RevalidateHitAsync(
            published,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, search.CallCount);
        Assert.Equal(2, search.ExactCallCount);
    }

    [Fact]
    public async Task Editing_a_query_and_returning_to_the_same_text_invalidates_the_hit()
    {
        EBookReaderBookmarkSearchHit hit = Hit(
            Guid.NewGuid(),
            "Book",
            "Shared",
            1,
            8,
            false,
            true);
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult([hit], false, true))
        {
            LookupResult = hit
        };
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            new UnavailableSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Shared"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel published =
            Assert.Single(viewModel.Results);

        viewModel.Query = "Other";
        viewModel.Query = "Shared";

        Assert.False(viewModel.IsPublishedHit(published));
        Assert.False(await viewModel.RevalidateHitAsync(
            published,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, search.ExactCallCount);
    }

    [Fact]
    public async Task Reader_open_scope_cancels_a_blocked_open_on_query_or_selection_change()
    {
        using var parent = new CancellationTokenSource();
        using var scope = new EBookBookmarkOpenScope(parent.Token);
        CancellationToken readerToken = scope.BeginReaderOpen();
        Task blocked = Task.Delay(
            Timeout.InfiniteTimeSpan,
            readerToken);

        scope.CancelReaderOpen();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => blocked);
        Assert.False(scope.SearchToken.IsCancellationRequested);

        using var queryScope = new EBookBookmarkOpenScope(
            TestContext.Current.CancellationToken);
        CancellationToken queryReaderToken =
            queryScope.BeginReaderOpen();
        Task queryBlocked = Task.Delay(
            Timeout.InfiniteTimeSpan,
            queryReaderToken);

        queryScope.CancelSearch();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => queryBlocked);
        Assert.True(queryScope.SearchToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Stable_page_navigation_reaches_item_65_and_returns_to_first_page()
    {
        EBookReaderBookmarkSearchHit[] firstPage = Enumerable
            .Range(1, EBookReaderLimits.MaximumBookmarkSearchHits)
            .Select(index => Hit(
                Guid.NewGuid(),
                $"Book {index}",
                "Paged marker",
                index % 10,
                10,
                false,
                true))
            .ToArray();
        EBookReaderBookmarkSearchHit item65 = Hit(
            Guid.NewGuid(),
            "Book 65",
            "Paged marker",
            4,
            10,
            false,
            true);
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                firstPage,
                Limited: true,
                HasAvailableBookmarks: true));
        search.PageHandler = (request, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(request.Direction switch
            {
                EBookReaderBookmarkSearchDirection.First => new
                    EBookReaderBookmarkSearchPage(
                        firstPage,
                        HasPrevious: false,
                        HasNext: true,
                        HasAvailableBookmarks: true),
                EBookReaderBookmarkSearchDirection.Next =>
                    AssertNextCursorAndReturnItem65(
                        request,
                        firstPage[^1],
                        item65),
                EBookReaderBookmarkSearchDirection.Previous =>
                    AssertPreviousCursorAndReturnFirst(
                        request,
                        item65,
                        firstPage),
                _ => throw new InvalidOperationException()
            });
        };
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            new UnavailableSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Paged"
        };
        viewModel.Expand();

        await viewModel.SearchCommand.ExecuteAsync(null);
        Assert.Equal(64, viewModel.Results.Count);
        EBookBookmarkSearchHitViewModel firstPageHit =
            viewModel.Results[0];
        Assert.True(viewModel.HasNextPage);
        Assert.False(viewModel.HasPreviousPage);
        Assert.Equal(1, viewModel.PageOrdinal);
        Assert.Contains("Use Next page", viewModel.StatusText);

        await viewModel.NextPageCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel only =
            Assert.Single(viewModel.Results);
        Assert.Equal("Book 65", only.BookTitle);
        Assert.True(viewModel.HasPreviousPage);
        Assert.False(viewModel.HasNextPage);
        Assert.Equal(2, viewModel.PageOrdinal);
        Assert.False(viewModel.IsPublishedHit(firstPageHit));
        search.LookupResult = firstPageHit.Source;
        Assert.False(await viewModel.RevalidateHitAsync(
            firstPageHit,
            TestContext.Current.CancellationToken));

        await viewModel.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(64, viewModel.Results.Count);
        Assert.Equal("Book 1", viewModel.Results[0].BookTitle);
        Assert.True(viewModel.HasNextPage);
        Assert.False(viewModel.HasPreviousPage);
        Assert.Equal(1, viewModel.PageOrdinal);
        Assert.Equal(
            [
                EBookReaderBookmarkSearchDirection.First,
                EBookReaderBookmarkSearchDirection.Next,
                EBookReaderBookmarkSearchDirection.Previous
            ],
            search.Requests.Select(request => request.Direction));
    }

    [Fact]
    public async Task Failed_next_page_preserves_the_current_page()
    {
        EBookReaderBookmarkSearchHit hit = Hit(
            Guid.NewGuid(),
            "Book",
            "Paged",
            1,
            10,
            false,
            true);
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                [hit],
                Limited: true,
                HasAvailableBookmarks: true))
        {
            PageHandler = (request, _) => request.Direction
                == EBookReaderBookmarkSearchDirection.First
                    ? Task.FromResult(
                        new EBookReaderBookmarkSearchPage(
                            [hit],
                            false,
                            true,
                            true))
                    : Task.FromException<
                        EBookReaderBookmarkSearchPage>(
                        new IOException("fixture page failure"))
        };
        search.LookupResult = hit;
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            new UnavailableSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Paged"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel original =
            Assert.Single(viewModel.Results);

        await viewModel.NextPageCommand.ExecuteAsync(null);

        Assert.Same(original, Assert.Single(viewModel.Results));
        Assert.True(viewModel.IsPublishedHit(original));
        Assert.True(await viewModel.RevalidateHitAsync(
            original,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, viewModel.PageOrdinal);
        Assert.True(viewModel.HasNextPage);
        Assert.Contains(
            "did not complete",
            viewModel.StatusText,
            StringComparison.Ordinal);
        Assert.True(viewModel.NextPageCommand.CanExecute(null));
    }

    [Fact]
    public async Task Query_change_cancels_a_blocked_next_page_result()
    {
        EBookReaderBookmarkSearchHit hit = Hit(
            Guid.NewGuid(),
            "Book",
            "Paged",
            1,
            10,
            false,
            true);
        var nextStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNext = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                [hit],
                Limited: true,
                HasAvailableBookmarks: true))
        {
            PageHandler = async (request, cancellationToken) =>
            {
                if (request.Direction
                    == EBookReaderBookmarkSearchDirection.First)
                {
                    return new EBookReaderBookmarkSearchPage(
                        [hit],
                        false,
                        true,
                        true);
                }
                nextStarted.TrySetResult();
                await releaseNext.Task.WaitAsync(cancellationToken);
                return new EBookReaderBookmarkSearchPage(
                    [Hit(
                        Guid.NewGuid(),
                        "Late book",
                        "Paged",
                        2,
                        10,
                        false,
                        true)],
                    true,
                    false,
                    true);
            }
        };
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            new UnavailableSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Paged"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);

        Task next = viewModel.NextPageCommand.ExecuteAsync(null);
        await nextStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.Query = "Changed";
        releaseNext.TrySetResult();
        await next.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Results);
        Assert.Empty(viewModel.StatusText);
        Assert.False(viewModel.IsSearching);
        Assert.Equal(
            2,
            search.Requests.Count(request => request.Query == "Paged"));
    }

    [Fact]
    public async Task Epub_selection_preview_is_local_and_replaces_the_previous_hit()
    {
        const string firstText = "Alpha prefix. Lantern Alpha. suffix.";
        const string secondText = "Beta prefix. Lantern Beta. suffix.";
        EBookReaderBookmarkSelection firstSelection =
            Selection(firstText, "Lantern Alpha");
        EBookReaderBookmarkSelection secondSelection =
            Selection(secondText, "Lantern Beta");
        EBookReaderBookmarkSearchHit first = Hit(
            Guid.NewGuid(),
            "Alpha Notebook",
            "Shared marker",
            1,
            4,
            false,
            true,
            EBookFormat.Epub,
            firstSelection);
        EBookReaderBookmarkSearchHit second = Hit(
            Guid.NewGuid(),
            "Beta Notebook",
            "Shared marker",
            2,
            5,
            false,
            true,
            EBookFormat.Epub,
            secondSelection);
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                [first, second],
                false,
                true))
        {
            ExactHandler = (assetId, bookmarkId, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EBookReaderBookmarkSearchHit match =
                    assetId == first.AssetId ? first : second;
                return Task.FromResult<
                    EBookReaderBookmarkSearchHit?>(
                    match.Bookmark.Id == bookmarkId ? match : null);
            }
        };
        var preview = new RecordingSelectionPreview
        {
            Handler = (expected, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(
                    new EBookReaderBookmarkSelectionPreview(
                        expected.AssetId == first.AssetId
                            ? "Lantern Alpha"
                            : "Lantern Beta",
                        IsTruncated: false));
            }
        };
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            preview,
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Lantern"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel firstHit = viewModel.Results[0];
        EBookBookmarkSearchHitViewModel secondHit = viewModel.Results[1];

        Assert.True(firstHit.CanPreviewSelection);
        Assert.Equal(Visibility.Visible, firstHit.SelectionPreviewButtonVisibility);
        await viewModel.ToggleSelectionPreviewAsync(
            firstHit,
            TestContext.Current.CancellationToken);

        Assert.True(firstHit.IsSelectionPreviewExpanded);
        Assert.Equal("Lantern Alpha", firstHit.SelectionPreviewText);
        Assert.Equal("Hide selected text", firstHit.SelectionPreviewButtonText);

        await viewModel.ToggleSelectionPreviewAsync(
            secondHit,
            TestContext.Current.CancellationToken);

        Assert.False(firstHit.IsSelectionPreviewExpanded);
        Assert.Empty(firstHit.SelectionPreviewText);
        Assert.True(secondHit.IsSelectionPreviewExpanded);
        Assert.Equal("Lantern Beta", secondHit.SelectionPreviewText);
        Assert.Equal(2, preview.CallCount);
        Assert.Equal(4, search.ExactCallCount);
    }

    [Fact]
    public async Task Late_old_preview_failure_cannot_clear_a_newer_preview()
    {
        EBookReaderBookmarkSearchHit first = Hit(
            Guid.NewGuid(),
            "Alpha Notebook",
            "Shared marker",
            1,
            4,
            false,
            true,
            EBookFormat.Epub,
            Selection("Alpha Lantern", "Lantern"));
        EBookReaderBookmarkSearchHit second = Hit(
            Guid.NewGuid(),
            "Beta Notebook",
            "Shared marker",
            2,
            5,
            false,
            true,
            EBookFormat.Epub,
            Selection("Beta Lantern", "Lantern"));
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                [first, second],
                false,
                true))
        {
            ExactHandler = (assetId, bookmarkId, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EBookReaderBookmarkSearchHit match =
                    assetId == first.AssetId ? first : second;
                return Task.FromResult<
                    EBookReaderBookmarkSearchHit?>(
                    match.Bookmark.Id == bookmarkId ? match : null);
            }
        };
        var oldStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOld = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var preview = new RecordingSelectionPreview
        {
            Handler = async (expected, cancellationToken) =>
            {
                if (expected.AssetId != first.AssetId)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return new EBookReaderBookmarkSelectionPreview(
                        "Beta unique text",
                        IsTruncated: false);
                }

                oldStarted.TrySetResult();
                await releaseOld.Task;
                cancellationToken.ThrowIfCancellationRequested();
                throw new IOException("late alpha preview failure");
            }
        };
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            preview,
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Lantern"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel firstHit = viewModel.Results[0];
        EBookBookmarkSearchHitViewModel secondHit = viewModel.Results[1];

        Task oldPreview = viewModel.ToggleSelectionPreviewAsync(
            firstHit,
            TestContext.Current.CancellationToken);
        await oldStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.ToggleSelectionPreviewAsync(
            secondHit,
            TestContext.Current.CancellationToken);
        Assert.Equal("Beta unique text", secondHit.SelectionPreviewText);

        releaseOld.TrySetResult();
        await oldPreview.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(secondHit.IsSelectionPreviewExpanded);
        Assert.Equal("Beta unique text", secondHit.SelectionPreviewText);
        Assert.False(firstHit.IsSelectionPreviewExpanded);
        Assert.Empty(firstHit.SelectionPreviewStatusText);
    }

    [Fact]
    public async Task Query_change_discards_an_inflight_preview_and_its_late_text()
    {
        EBookReaderBookmarkSearchHit hit = Hit(
            Guid.NewGuid(),
            "Alpha Notebook",
            "Lantern marker",
            1,
            4,
            false,
            true,
            EBookFormat.Epub,
            Selection("Alpha Lantern", "Lantern"));
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult([hit], false, true))
        {
            LookupResult = hit
        };
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var preview = new RecordingSelectionPreview
        {
            Handler = async (_, cancellationToken) =>
            {
                started.TrySetResult();
                await release.Task;
                cancellationToken.ThrowIfCancellationRequested();
                return new EBookReaderBookmarkSelectionPreview(
                    "Late text",
                    IsTruncated: false);
            }
        };
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            preview,
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Lantern"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel published =
            Assert.Single(viewModel.Results);

        Task toggle = viewModel.ToggleSelectionPreviewAsync(
            published,
            TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.Query = "Changed";
        release.TrySetResult();
        await toggle.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Results);
        Assert.False(published.IsSelectionPreviewExpanded);
        Assert.Empty(published.SelectionPreviewText);
        Assert.Empty(published.SelectionPreviewStatusText);
    }

    [Fact]
    public async Task Pdf_or_selectionless_hits_do_not_offer_or_run_preview()
    {
        EBookReaderBookmarkSearchHit pdf = Hit(
            Guid.NewGuid(),
            "PDF book",
            "PDF marker",
            1,
            4,
            false,
            true);
        EBookReaderBookmarkSearchHit chapterOnly = Hit(
            Guid.NewGuid(),
            "EPUB book",
            "Chapter marker",
            1,
            4,
            false,
            true,
            EBookFormat.Epub);
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                [pdf, chapterOnly],
                false,
                true));
        var preview = new RecordingSelectionPreview();
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            preview,
            UiStringTestData.FromResources("en-US"))
        {
            Query = "marker"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.All(
            viewModel.Results,
            hit =>
            {
                Assert.False(hit.CanPreviewSelection);
                Assert.Equal(
                    Visibility.Collapsed,
                    hit.SelectionPreviewButtonVisibility);
            });
        await viewModel.ToggleSelectionPreviewAsync(
            viewModel.Results[0],
            TestContext.Current.CancellationToken);
        await viewModel.ToggleSelectionPreviewAsync(
            viewModel.Results[1],
            TestContext.Current.CancellationToken);
        Assert.Equal(0, preview.CallCount);
    }

    [Fact]
    public async Task Preview_is_not_published_when_the_hit_changes_after_the_read()
    {
        EBookReaderBookmarkSearchHit expected = Hit(
            Guid.NewGuid(),
            "Alpha Notebook",
            "Lantern marker",
            1,
            4,
            false,
            true,
            EBookFormat.Epub,
            Selection("Alpha Lantern", "Lantern"));
        EBookReaderBookmarkSearchHit changed =
            expected with
            {
                Bookmark = expected.Bookmark with
                {
                    Label = "Changed after preview"
                }
            };
        int exactCalls = 0;
        var search = new RecordingSearch(
            new EBookReaderBookmarkSearchResult(
                [expected],
                false,
                true))
        {
            ExactHandler = (_, _, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                exactCalls += 1;
                return Task.FromResult<
                    EBookReaderBookmarkSearchHit?>(
                    exactCalls == 1 ? expected : changed);
            }
        };
        var preview = new RecordingSelectionPreview
        {
            Handler = (_, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(
                    new EBookReaderBookmarkSelectionPreview(
                        "Must not be published",
                        IsTruncated: false));
            }
        };
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            preview,
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Lantern"
        };
        viewModel.Expand();
        await viewModel.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel hit =
            Assert.Single(viewModel.Results);

        await viewModel.ToggleSelectionPreviewAsync(
            hit,
            TestContext.Current.CancellationToken);

        Assert.True(hit.IsSelectionPreviewExpanded);
        Assert.Empty(hit.SelectionPreviewText);
        Assert.Equal(
            "The saved text selection could not be verified.",
            hit.SelectionPreviewStatusText);
        Assert.Equal(2, exactCalls);
    }

    private static EBookReaderBookmarkSelection Selection(
        string text,
        string selectedText)
    {
        int start = text.IndexOf(selectedText, StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            text,
            start,
            selectedText.Length,
            out EBookReaderBookmarkSelection? selection));
        return Assert.IsType<EBookReaderBookmarkSelection>(selection);
    }

    private static EBookReaderBookmarkSearchPage
        AssertNextCursorAndReturnItem65(
            EBookReaderBookmarkSearchPageRequest request,
            EBookReaderBookmarkSearchHit lastOnFirstPage,
            EBookReaderBookmarkSearchHit item65)
    {
        Assert.Equal(
            EBookReaderBookmarkSearchCursor.FromHit(
                lastOnFirstPage),
            request.Cursor);
        return new(
            [item65],
            HasPrevious: true,
            HasNext: false,
            HasAvailableBookmarks: true);
    }

    private static EBookReaderBookmarkSearchPage
        AssertPreviousCursorAndReturnFirst(
            EBookReaderBookmarkSearchPageRequest request,
            EBookReaderBookmarkSearchHit item65,
            IReadOnlyList<EBookReaderBookmarkSearchHit> firstPage)
    {
        Assert.Equal(
            EBookReaderBookmarkSearchCursor.FromHit(item65),
            request.Cursor);
        return new(
            firstPage,
            HasPrevious: false,
            HasNext: true,
            HasAvailableBookmarks: true);
    }

    private static EBookReaderBookmarkSearchHit Hit(
        Guid assetId,
        string bookTitle,
        string label,
        int positionIndex0,
        int positionCount,
        bool bookTitleMatch,
        bool bookmarkLabelMatch,
        EBookFormat format = EBookFormat.Pdf,
        EBookReaderBookmarkSelection? selection = null) =>
        new(
            assetId,
            bookTitle,
            format,
            4096,
            new string('A', 64),
            new EBookReaderBookmark(
                Guid.NewGuid(),
                positionIndex0,
                positionCount,
                label,
                DateTimeOffset.UnixEpoch)
            {
                Selection = selection
            },
            bookTitleMatch,
            bookmarkLabelMatch);

    private sealed class UnavailableSelectionPreview
        : IEBookReaderBookmarkSelectionPreviewService
    {
        public Task<EBookReaderBookmarkSelectionPreview>
            ReadSelectionPreviewAsync(
            EBookReaderBookmarkSearchHit expected,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new EBookReaderException(
                "ebook.bookmark_preview.unavailable");
        }
    }

    private sealed class RecordingSearch(
        EBookReaderBookmarkSearchResult result,
        bool holdNext = false) : IEBookReaderBookmarkSearch
    {
        private readonly TaskCompletionSource<
            EBookReaderBookmarkSearchPage> _held =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public int ExactCallCount { get; private set; }

        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public EBookReaderBookmarkSearchResult Result { get; set; } =
            result;

        public EBookReaderBookmarkSearchHit? LookupResult { get; set; }

        public Func<
            Guid,
            Guid,
            CancellationToken,
            Task<EBookReaderBookmarkSearchHit?>>? ExactHandler
        { get; set; }

        public Func<
            EBookReaderBookmarkSearchPageRequest,
            CancellationToken,
            Task<EBookReaderBookmarkSearchPage>>? PageHandler
        { get; set; }

        public List<EBookReaderBookmarkSearchPageRequest> Requests
        { get; } = [];

        public async Task<EBookReaderBookmarkSearchResult> SearchAsync(
            string query,
            CancellationToken cancellationToken)
        {
            EBookReaderBookmarkSearchPage page = await SearchPageAsync(
                new(
                    query,
                    EBookReaderBookmarkSearchDirection.First),
                cancellationToken);
            return new EBookReaderBookmarkSearchResult(
                page.Hits,
                page.HasNext,
                page.HasAvailableBookmarks);
        }

        public async Task<EBookReaderBookmarkSearchPage> SearchPageAsync(
            EBookReaderBookmarkSearchPageRequest request,
            CancellationToken cancellationToken)
        {
            CallCount += 1;
            Requests.Add(request);
            Started.TrySetResult();
            if (PageHandler is not null)
            {
                return await PageHandler(request, cancellationToken);
            }
            if (holdNext)
            {
                return await _held.Task.WaitAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(
                Result.Hits,
                HasPrevious: false,
                HasNext: Result.Limited,
                Result.HasAvailableBookmarks);
        }

        public Task<EBookReaderBookmarkSearchHit?> FindExactAsync(
            Guid assetId,
            Guid bookmarkId,
            CancellationToken cancellationToken)
        {
            ExactCallCount += 1;
            cancellationToken.ThrowIfCancellationRequested();
            if (ExactHandler is not null)
            {
                return ExactHandler(
                    assetId,
                    bookmarkId,
                    cancellationToken);
            }
            return Task.FromResult(
                LookupResult is { } hit
                    && hit.AssetId == assetId
                    && hit.Bookmark.Id == bookmarkId
                    ? LookupResult
                    : null);
        }

        public TaskCompletionSource<
            EBookReaderBookmarkSearchPage> Held => _held;
    }

    private sealed class RecordingSelectionPreview
        : IEBookReaderBookmarkSelectionPreviewService
    {
        public int CallCount { get; private set; }

        public Func<
            EBookReaderBookmarkSearchHit,
            CancellationToken,
            Task<EBookReaderBookmarkSelectionPreview>>? Handler
        { get; set; }

        public Task<EBookReaderBookmarkSelectionPreview>
            ReadSelectionPreviewAsync(
            EBookReaderBookmarkSearchHit expected,
            CancellationToken cancellationToken)
        {
            CallCount += 1;
            cancellationToken.ThrowIfCancellationRequested();
            return Handler is not null
                ? Handler(expected, cancellationToken)
                : Task.FromResult(
                    new EBookReaderBookmarkSelectionPreview(
                        "Selected text",
                        IsTruncated: false));
        }
    }
}
