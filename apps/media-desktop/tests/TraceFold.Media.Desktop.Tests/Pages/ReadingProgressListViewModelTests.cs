using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class ReadingProgressListViewModelTests
{
    [Fact]
    public async Task EBook_mode_uses_the_exact_row_and_continues_through_its_route()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem item = Item();
        var ebookQuery = new RecordingEBookQuery(item);
        var route = new RecordingEBookRoute();
        await using ReadingProgressListViewModel viewModel = Create(
            ebookQuery,
            route);
        await viewModel.RefreshAsync();

        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);

        ReadingProgressListItemViewModel row =
            Assert.Single(viewModel.Items);
        Assert.Equal("第 2/4 章", row.PageText);
        Assert.Equal("EPUB 电子书", row.SourceKindText);
        viewModel.SelectedItem = row;
        await viewModel.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(item, Assert.Single(route.Requests));
        Assert.Equal(string.Empty, viewModel.StatusMessage);
    }

    [Fact]
    public async Task EBook_continue_rejects_a_row_whose_saved_position_changed()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem item = Item();
        var ebookQuery = new RecordingEBookQuery(item);
        var route = new RecordingEBookRoute();
        await using ReadingProgressListViewModel viewModel = Create(
            ebookQuery,
            route);
        await viewModel.RefreshAsync();
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        viewModel.SelectedItem = viewModel.Items[0];
        ebookQuery.Current = item with
        {
            PositionIndex0 = 3,
            ProgressSavedAtUtc = item.ProgressSavedAtUtc.AddMinutes(1)
        };

        await viewModel.ContinueCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1
                && viewModel.Items[0].EBookItem?.PositionIndex0 == 3,
            token);

        Assert.Empty(route.Requests);
        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans")
                .Get(UiTextKey.ReadingProgressSourceChanged),
            viewModel.StatusMessage);
        Assert.Null(viewModel.SelectedItem);
    }

    [Fact]
    public async Task Comic_real_query_materializes_order_and_continues_with_exact_page_id()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var connection =
            new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(token);
        ComicQueryFixture fixture = await SeedComicAsync(
            connection,
            token);
        var query = new EfComicReadingProgressQuery(fixture.Factory);
        var route = new RecordingComicReaderRoute();
        var service = new ComicReadingService(
            new FixedComicReadingStore(fixture.Volume),
            new UnusedComicPageSource(fixture.StoreBinding));
        await using ReadingProgressListViewModel viewModel = new(
            query,
            new EmptyEBookQuery(),
            new FixedComicReadingServiceFactory(service),
            route,
            new RecordingEBookRoute(),
            new RecordingLibraryNavigationRoute(),
            UiStringTestData.FromResources("zh-Hans"));

        await viewModel.RefreshAsync();
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);

        ReadingProgressListItemViewModel row =
            Assert.Single(viewModel.Items);
        Assert.Equal("第 3/5 页", row.PageText);
        Assert.Equal(
            fixture.CurrentPageId,
            row.Item!.CurrentPageId);
        viewModel.SelectedItem = row;
        await viewModel.ContinueCommand.ExecuteAsync(null);

        ComicRouteRequest request = Assert.Single(route.Requests);
        Assert.Equal(fixture.AssetId, request.Target.AssetId);
        Assert.Equal(fixture.CurrentPageId, request.ExpectedPageId);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
    }

    [Fact]
    public async Task EBook_show_in_library_uses_the_exact_same_name_asset_and_keeps_continue_separate()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem alpha = Item(
            "Same title",
            "alpha.epub");
        EBookReadingProgressListItem beta = Item(
            "Same title",
            "beta.epub");
        var query = new SearchAwareEBookQuery([alpha, beta]);
        var readerRoute = new RecordingEBookRoute();
        var libraryRoute = new RecordingLibraryNavigationRoute();
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            readerRoute,
            libraryRoute);
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 2,
            token);

        ReadingProgressListItemViewModel selected = viewModel.Items[1];
        viewModel.SelectedItem = selected;
        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);

        Assert.Equal(
            beta.AssetId,
            Assert.Single(libraryRoute.Requests));
        Assert.Empty(readerRoute.Requests);
        Assert.Same(selected, viewModel.SelectedItem);
        Assert.Equal(2, viewModel.Items.Count);
        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans")
                .Get(UiTextKey.ReadingProgressShowInLibrarySucceeded),
            viewModel.StatusMessage);

        await viewModel.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(beta, Assert.Single(readerRoute.Requests));
        Assert.Single(libraryRoute.Requests);
    }

    [Fact]
    public async Task Comic_show_in_library_uses_the_real_current_order_identity_without_a_reader()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var connection =
            new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(token);
        ComicQueryFixture fixture = await SeedComicAsync(
            connection,
            token);
        var query = new EfComicReadingProgressQuery(fixture.Factory);
        var libraryRoute = new RecordingLibraryNavigationRoute();
        await using ReadingProgressListViewModel viewModel = new(
            query,
            new EmptyEBookQuery(),
            new UnusedComicReaderFactory(),
            new UnusedComicReaderRoute(),
            new RecordingEBookRoute(),
            libraryRoute,
            UiStringTestData.FromResources("zh-Hans"));
        await viewModel.RefreshAsync();
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        ReadingProgressListItemViewModel row =
            Assert.Single(viewModel.Items);
        Assert.Equal(fixture.CurrentPageId, row.Item!.CurrentPageId);
        viewModel.SelectedItem = row;

        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);

        Assert.Equal(
            fixture.AssetId,
            Assert.Single(libraryRoute.Requests));
        Assert.Same(row, viewModel.SelectedItem);
        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans")
                .Get(UiTextKey.ReadingProgressShowInLibrarySucceeded),
            viewModel.StatusMessage);
    }

    [Theory]
    [InlineData(ComicSourceKind.ImageDirectory)]
    [InlineData(ComicSourceKind.CbzArchive)]
    public async Task Comic_show_in_library_keeps_the_exact_directory_or_archive_asset(
        ComicSourceKind sourceKind)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicReadingProgressListItem item = ComicItem(
            "Comic source",
            sourceKind == ComicSourceKind.ImageDirectory
                ? "comic-folder"
                : "comic.cbz") with
        {
            SourceKind = sourceKind
        };
        var query = new SearchAwareComicQuery([item]);
        var libraryRoute = new RecordingLibraryNavigationRoute();
        await using ReadingProgressListViewModel viewModel = new(
            query,
            new EmptyEBookQuery(),
            new UnusedComicReaderFactory(),
            new UnusedComicReaderRoute(),
            new RecordingEBookRoute(),
            libraryRoute,
            UiStringTestData.FromResources("zh-Hans"));
        await viewModel.RefreshAsync();
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);

        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);

        Assert.Equal(
            item.AssetId,
            Assert.Single(libraryRoute.Requests));
        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans")
                .Get(UiTextKey.ReadingProgressShowInLibrarySucceeded),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Show_in_library_rejects_changed_progress_before_navigation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem item = Item();
        var query = new RecordingEBookQuery(item);
        var libraryRoute = new RecordingLibraryNavigationRoute();
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute(),
            libraryRoute);
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        ReadingProgressListItemViewModel selected =
            Assert.Single(viewModel.Items);
        viewModel.SelectedItem = selected;
        query.Current = item with
        {
            PositionIndex0 = 3,
            ProgressSavedAtUtc = item.ProgressSavedAtUtc.AddMinutes(1)
        };

        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);

        Assert.Empty(libraryRoute.Requests);
        Assert.Same(selected, viewModel.SelectedItem);
        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans")
                .Get(UiTextKey.ReadingProgressShowInLibrarySourceChanged),
            viewModel.StatusMessage);
        Assert.True(viewModel.ShowInLibraryCommand.CanExecute(null));
    }

    [Fact]
    public async Task Show_in_library_late_result_cannot_activate_after_selection_changes()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem first = Item(
            "First title",
            "first.epub");
        EBookReadingProgressListItem second = Item(
            "Second title",
            "second.epub");
        var query = new SearchAwareEBookQuery([first, second]);
        var libraryRoute = new RecordingLibraryNavigationRoute(
            gate: true);
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute(),
            libraryRoute);
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 2,
            token);
        viewModel.SelectedItem = viewModel.Items[0];

        Task show = viewModel.ShowInLibraryCommand.ExecuteAsync(null);
        await libraryRoute.Started.Task.WaitAsync(token);
        Assert.False(viewModel.ShowInLibraryCommand.CanExecute(null));
        viewModel.SelectedItem = viewModel.Items[1];
        libraryRoute.Release.TrySetResult();
        await show.WaitAsync(token);

        Assert.False(libraryRoute.CurrentAtCompletion);
        Assert.Single(libraryRoute.Requests);
        Assert.Same(viewModel.Items[1], viewModel.SelectedItem);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        Assert.True(viewModel.ShowInLibraryCommand.CanExecute(null));
    }

    [Fact]
    public async Task Show_in_library_failure_is_retryable_and_keeps_the_current_page_and_selection()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem item = Item();
        var query = new RecordingEBookQuery(item);
        var libraryRoute = new RecordingLibraryNavigationRoute
        {
            Result = ReadingProgressLibraryNavigationOutcome.Failed
        };
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute(),
            libraryRoute);
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        ReadingProgressListItemViewModel selected =
            Assert.Single(viewModel.Items);
        viewModel.SelectedItem = selected;
        string pageRange = viewModel.PageRangeText;

        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);

        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans")
                .Get(UiTextKey.ReadingProgressShowInLibraryFailed),
            viewModel.StatusMessage);
        Assert.Same(selected, viewModel.SelectedItem);
        Assert.Equal(pageRange, viewModel.PageRangeText);
        Assert.True(viewModel.ShowInLibraryCommand.CanExecute(null));

        libraryRoute.Result =
            ReadingProgressLibraryNavigationOutcome.Opened;
        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);

        Assert.Equal(2, libraryRoute.Requests.Count);
        Assert.Equal(
            UiStringTestData.FromResources("zh-Hans")
                .Get(UiTextKey.ReadingProgressShowInLibrarySucceeded),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Show_in_library_captures_main_window_identity_before_find_current()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem item = Item();
        var query = new GatedFindCurrentEBookQuery(item);
        var libraryRoute = new RecordingLibraryNavigationRoute();
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute(),
            libraryRoute);
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);

        Task show = viewModel.ShowInLibraryCommand.ExecuteAsync(null);
        await query.FindStarted.Task.WaitAsync(token);

        Assert.Equal(1, libraryRoute.CaptureCallCount);
        Assert.Empty(libraryRoute.Requests);

        query.ReleaseFind.TrySetResult();
        await show.WaitAsync(token);

        Assert.Single(libraryRoute.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Continue_search_edit_rejects_a_late_find_and_preserves_an_explicit_retry(bool revertDraft)
    {
        var token = TestContext.Current.CancellationToken;
        var item = Item();
        var query = new GatedFindCurrentEBookQuery(item);
        var reader = new RecordingEBookRoute();
        await using var viewModel = Create(query, reader);
        viewModel.SelectedKind = viewModel.KindOptions.Single(option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(() => !viewModel.IsLoading && viewModel.Items.Count == 1, token);
        var selected = Assert.Single(viewModel.Items);
        viewModel.SelectedItem = selected;

        Task pending = viewModel.ContinueCommand.ExecuteAsync(null);
        try
        {
            await query.FindStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(viewModel.IsOpening);
            Assert.False(viewModel.ShowInLibraryCommand.CanExecute(null));
            viewModel.SearchText = "a different book";
            if (revertDraft)
                viewModel.SearchText = string.Empty;
        }
        finally
        {
            query.ReleaseFind.TrySetResult();
        }
        await pending.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Empty(reader.Requests);
        Assert.Same(selected, viewModel.SelectedItem);
        Assert.Equal(revertDraft ? string.Empty : "a different book", viewModel.SearchText);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        Assert.True(viewModel.ContinueCommand.CanExecute(null));
        await viewModel.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(item, Assert.Single(reader.Requests));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_a_row_from_this_progress_page_can_open_a_book_or_navigate(bool otherWindow)
    {
        var token = TestContext.Current.CancellationToken;
        var item = Item();
        var reader = new RecordingEBookRoute();
        var library = new RecordingLibraryNavigationRoute();
        await using var viewModel = Create(new RecordingEBookQuery(item), reader, library);
        await using var other = Create(new RecordingEBookQuery(item), new RecordingEBookRoute());
        foreach (var window in new[] { viewModel, other })
        {
            window.SelectedKind = window.KindOptions.Single(option => option.Kind == ReadingProgressKind.EBooks);
            await WaitUntilAsync(() => !window.IsLoading && window.Items.Count == 1, token);
        }
        var stale = Assert.Single((otherWindow ? other : viewModel).Items);
        await viewModel.RefreshAsync();
        Assert.NotSame(stale, Assert.Single(viewModel.Items));
        viewModel.SelectedItem = stale;
        await viewModel.ContinueCommand.ExecuteAsync(null);
        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);
        Assert.Empty(reader.Requests);
        Assert.Empty(library.Requests);
        Assert.Equal(0, library.CaptureCallCount);
        Assert.False(viewModel.ContinueCommand.CanExecute(null));
        Assert.False(viewModel.ShowInLibraryCommand.CanExecute(null));

        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);
        Assert.Equal(item.AssetId, Assert.Single(library.Requests));
        await viewModel.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(item, Assert.Single(reader.Requests));
    }

    [Theory]
    [InlineData("refresh")]
    [InlineData("switch")]
    [InlineData("close")]
    public async Task A_progress_page_change_cancels_a_waiting_continue(string action)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new GatedFindCurrentEBookQuery(Item());
        var reader = new RecordingEBookRoute();
        await using var viewModel = Create(query, reader);
        viewModel.SelectedKind = viewModel.KindOptions.Single(option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(() => !viewModel.IsLoading && viewModel.Items.Count == 1, token);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        Task pending = viewModel.ContinueCommand.ExecuteAsync(null);
        Task refresh = Task.CompletedTask;
        try
        {
            await query.FindStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            if (action == "refresh")
                refresh = viewModel.RefreshAsync();
            else if (action == "switch")
                viewModel.SelectedKind = viewModel.KindOptions.Single(option => option.Kind == ReadingProgressKind.Comics);
            else
                viewModel.StopAccepting();
        }
        finally
        {
            query.ReleaseFind.TrySetResult();
        }
        await Task.WhenAll(pending, refresh).WaitAsync(TimeSpan.FromSeconds(5), token);
        await WaitUntilAsync(() => !viewModel.IsLoading && !viewModel.IsOpening, token);
        Assert.Empty(reader.Requests);
        Assert.False(viewModel.ContinueCommand.CanExecute(null));
        if (action == "switch")
            Assert.Empty(viewModel.Items);
        if (action == "close")
            Assert.True(await viewModel.StopAsync(token));
    }

    [Fact]
    public async Task Editing_search_during_comic_progress_verification_never_starts_the_reader()
    {
        var item = ComicItem("Book", "book.cbz");
        var query = new SearchAwareComicQuery([item]);
        var route = new RecordingComicReaderRoute();
        await using var viewModel = new ReadingProgressListViewModel(
            query, new EmptyEBookQuery(), new UnusedComicReaderFactory(), route,
            new RecordingEBookRoute(), new RecordingLibraryNavigationRoute(), UiStringTestData.FromResources("en-US"));
        await viewModel.RefreshAsync();
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        query.DuringFind = () => viewModel.SearchText = "another";
        await viewModel.ContinueCommand.ExecuteAsync(null);

        Assert.Empty(route.Requests);
        Assert.Equal("another", viewModel.SearchText);
        Assert.Single(query.Calls);
        Assert.True(viewModel.ContinueCommand.CanExecute(null));
        Assert.Empty(viewModel.StatusMessage);
    }

    [Fact]
    public async Task Show_in_library_search_edit_cancels_before_navigation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem item = Item();
        var query = new GatedFindCurrentEBookQuery(item);
        var libraryRoute = new RecordingLibraryNavigationRoute();
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute(),
            libraryRoute);
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);

        Task show = viewModel.ShowInLibraryCommand.ExecuteAsync(null);
        await query.FindStarted.Task.WaitAsync(token);
        viewModel.SearchText = "new draft";
        query.ReleaseFind.TrySetResult();
        await show.WaitAsync(token);

        Assert.Empty(libraryRoute.Requests);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        Assert.True(viewModel.ShowInLibraryCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("zh-Hans", "重试第 3 页")]
    [InlineData("en-US", "Retry page 3")]
    public async Task Failed_page_retry_keeps_the_submitted_query_offset_and_new_draft(
        string language, string retryLabel)
    {
        var token = TestContext.Current.CancellationToken;
        var items = Enumerable.Range(1, 51).Select(n => Item($"Book {n}", $"volume-{n}.epub")).ToArray();
        var query = new SearchAwareEBookQuery(items);
        var reader = new RecordingEBookRoute();
        await using var viewModel = Create(query, reader, language: language);
        viewModel.SelectedKind = viewModel.KindOptions.Single(option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(() => !viewModel.IsLoading && viewModel.Items.Count == 25, token);
        Assert.Equal(Visibility.Collapsed, viewModel.RetryPageVisibility);
        viewModel.SearchText = " Book ";
        await viewModel.SearchCommand.ExecuteAsync(null);
        await viewModel.NextPageCommand.ExecuteAsync(null);
        viewModel.SelectedItem = viewModel.Items[0];
        Assert.Equal(items[25].AssetId, viewModel.SelectedItem.AssetId);
        query.PageOverride = () => throw new IOException("private diagnostic");
        await viewModel.NextPageCommand.ExecuteAsync(null);

        Assert.Equal(Visibility.Visible, viewModel.RetryPageVisibility);
        Assert.Equal(retryLabel, viewModel.RetryPageText);
        Assert.Empty(viewModel.Items);
        Assert.Null(viewModel.SelectedItem);
        Assert.False(viewModel.ContinueCommand.CanExecute(null));
        Assert.False(viewModel.ShowInLibraryCommand.CanExecute(null));
        Assert.False(viewModel.NextPageCommand.CanExecute(null));
        Assert.False(viewModel.PreviousPageCommand.CanExecute(null));
        Assert.True(viewModel.RetryPageCommand.CanExecute(null));
        Assert.Equal(Visibility.Collapsed, viewModel.EmptyVisibility);
        Assert.Equal(Visibility.Collapsed, viewModel.PageEmptyVisibility);
        Assert.Contains("Book", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("private diagnostic", viewModel.StatusMessage, StringComparison.Ordinal);

        viewModel.SearchText = "51";
        await viewModel.RetryPageCommand.ExecuteAsync(null);
        Assert.Equal((50, "Book"), query.Calls[^1]);
        Assert.True(viewModel.RetryPageCommand.CanExecute(null));
        query.PageOverride = null;
        await viewModel.RetryPageCommand.ExecuteAsync(null);
        Assert.Equal((50, "Book"), query.Calls[^1]);
        Assert.Equal("51", viewModel.SearchText);
        Assert.Equal(items[50].AssetId, Assert.Single(viewModel.Items).AssetId);
        Assert.True(viewModel.PreviousPageCommand.CanExecute(null));
        Assert.False(viewModel.RetryPageCommand.CanExecute(null));
        Assert.Equal(Visibility.Collapsed, viewModel.RetryPageVisibility);
        Assert.Empty(viewModel.StatusMessage);
        Assert.Empty(reader.Requests);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal((0, "Book"), query.Calls[^1]);
        Assert.Equal(items[0].AssetId, viewModel.Items[0].AssetId);
        await viewModel.SearchCommand.ExecuteAsync(null);
        Assert.Equal((0, "51"), query.Calls[^1]);
        Assert.Equal(items[50].AssetId, Assert.Single(viewModel.Items).AssetId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retrying_an_empty_last_page_can_return_to_previous_or_switch_kind(bool switchKind)
    {
        var token = TestContext.Current.CancellationToken;
        var books = Enumerable.Range(1, 26).Select(n => Item($"Book {n}", $"{n}.epub")).ToArray();
        var query = new SearchAwareEBookQuery(books);
        await using var viewModel = Create(query, new RecordingEBookRoute());
        viewModel.SelectedKind = viewModel.KindOptions.Single(option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(() => !viewModel.IsLoading && viewModel.Items.Count == 25, token);
        query.PageOverride = () => throw new IOException();
        await viewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal("重试第 2 页", viewModel.RetryPageText);
        var delayed = new TaskCompletionSource<EBookReadingProgressListPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        query.PageOverride = () => delayed.Task;
        bool publishedEmpty = false;
        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(viewModel.PageEmptyVisibility)
                && viewModel.PageEmptyVisibility == Visibility.Visible)
                publishedEmpty = true;
        };
        Task retry = viewModel.RetryPageCommand.ExecuteAsync(null);
        try
        {
            Assert.True(viewModel.IsLoading);
            Assert.False(viewModel.RetryPageCommand.CanExecute(null));
            Assert.False(viewModel.SearchCommand.CanExecute(null));
            Assert.False(viewModel.RefreshCommand.CanExecute(null));
            if (switchKind)
                viewModel.SelectedKind = viewModel.KindOptions.Single(option => option.Kind == ReadingProgressKind.Comics);
        }
        finally
        {
            delayed.TrySetResult(new EBookReadingProgressListPage([], HasMore: false));
        }
        await retry.WaitAsync(TimeSpan.FromSeconds(5), token);
        await WaitUntilAsync(() => !viewModel.IsLoading, token);
        Assert.Empty(viewModel.Items);
        Assert.Equal(Visibility.Collapsed, viewModel.RetryPageVisibility);
        Assert.Equal(!switchKind, publishedEmpty);
        Assert.Equal(!switchKind, viewModel.PreviousPageCommand.CanExecute(null));
        if (switchKind)
        {
            Assert.Equal(Visibility.Visible, viewModel.EmptyVisibility);
            Assert.Equal(ReadingProgressKind.Comics, viewModel.SelectedKind.Kind);
            Assert.Empty(viewModel.StatusMessage);
            return;
        }

        Assert.Equal(Visibility.Visible, viewModel.PageEmptyVisibility);
        Assert.DoesNotContain("漫画", viewModel.StatusMessage, StringComparison.Ordinal);
        query.PageOverride = null;
        await viewModel.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(books[0].AssetId, viewModel.Items[0].AssetId);
        Assert.Equal(Visibility.Collapsed, viewModel.PageEmptyVisibility);
    }

    [Fact]
    public async Task A_failed_comic_first_page_retries_in_place_and_cannot_retry_after_close()
    {
        var query = new SearchAwareComicQuery([ComicItem("Book", "one.cbz")]) { FailNextPage = true };
        await using var viewModel = new ReadingProgressListViewModel(
            query, new EmptyEBookQuery(), new UnusedComicReaderFactory(), new UnusedComicReaderRoute(),
            new RecordingEBookRoute(), new RecordingLibraryNavigationRoute(), UiStringTestData.FromResources("en-US"));
        await viewModel.RefreshAsync();
        Assert.Equal("Retry page 1", viewModel.RetryPageText);
        Assert.True(viewModel.RetryPageCommand.CanExecute(null));
        await viewModel.RetryPageCommand.ExecuteAsync(null);
        Assert.Single(viewModel.Items);
        Assert.False(viewModel.RetryPageCommand.CanExecute(null));
        query.FailNextPage = true;
        await viewModel.RefreshCommand.ExecuteAsync(null);
        viewModel.StopAccepting();
        Assert.False(viewModel.RetryPageCommand.CanExecute(null));
        await viewModel.RetryPageCommand.ExecuteAsync(null);
        Assert.Equal(3, query.Calls.Count);
    }

    [Fact]
    public async Task Search_is_submitted_explicitly_and_clear_restores_the_unfiltered_page()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem literal = Item(
            "100% _literal",
            "percent.epub");
        EBookReadingProgressListItem other = Item(
            "Other title",
            "other.epub");
        var query = new SearchAwareEBookQuery([literal, other]);
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute());
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 2,
            token);
        int callsBeforeDraft = query.Calls.Count;

        viewModel.SearchText = "% _";
        Assert.Equal(callsBeforeDraft, query.Calls.Count);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.SearchClearVisibility);

        await viewModel.SearchCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);

        Assert.Equal(0, query.Calls[^1].Offset);
        Assert.Equal("% _", query.Calls[^1].SearchText);
        Assert.Equal(literal.AssetId, Assert.Single(viewModel.Items).AssetId);
        Assert.Contains(
            "1",
            viewModel.StatusMessage,
            StringComparison.Ordinal);

        await viewModel.ClearSearchCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 2,
            token);

        Assert.Equal(0, query.Calls[^1].Offset);
        Assert.True(string.IsNullOrEmpty(query.Calls[^1].SearchText));
        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.SearchClearVisibility);
    }

    [Fact]
    public async Task Search_commands_raise_CanExecuteChanged_for_a_typed_query()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem literal = Item(
            "Search target",
            "search-target.epub");
        EBookReadingProgressListItem other = Item(
            "Other title",
            "other.epub");
        var query = new SearchAwareEBookQuery([literal, other]);
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute());
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 2,
            token);
        int callsBeforeDraft = query.Calls.Count;
        int searchNotifications = 0;
        int clearNotifications = 0;
        viewModel.SearchCommand.CanExecuteChanged +=
            (_, _) => searchNotifications++;
        viewModel.ClearSearchCommand.CanExecuteChanged +=
            (_, _) => clearNotifications++;

        viewModel.SearchText = "Search target";

        Assert.True(viewModel.SearchCommand.CanExecute(null));
        Assert.True(viewModel.ClearSearchCommand.CanExecute(null));
        Assert.True(searchNotifications > 0);
        Assert.True(clearNotifications > 0);
        Assert.Equal(callsBeforeDraft, query.Calls.Count);

        await viewModel.SearchCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        Assert.Equal(literal.AssetId, viewModel.Items[0].AssetId);
    }

    [Fact]
    public async Task Search_command_recovers_after_a_blocked_query_without_losing_the_draft()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        EBookReadingProgressListItem literal = Item(
            "Needle book",
            "needle.epub");
        EBookReadingProgressListItem other = Item(
            "Other book",
            "other.epub");
        var query = new GatedSearchEBookQuery([literal, other]);
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute());
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 2,
            token);
        int searchNotifications = 0;
        viewModel.SearchCommand.CanExecuteChanged +=
            (_, _) => searchNotifications++;

        viewModel.SearchText = "Needle";
        Task search = viewModel.SearchCommand.ExecuteAsync(null);
        await query.SearchStarted.Task.WaitAsync(token);
        await WaitUntilAsync(() => viewModel.IsLoading, token);
        Assert.False(viewModel.SearchCommand.CanExecute(null));
        int busyNotifications = searchNotifications;
        Assert.True(busyNotifications > 0);

        query.ReleaseSearch.SetResult(true);
        await search.WaitAsync(token);
        await WaitUntilAsync(
            () => !viewModel.IsLoading && viewModel.Items.Count == 1,
            token);

        Assert.Equal("Needle", viewModel.SearchText);
        Assert.True(viewModel.SearchCommand.CanExecute(null));
        Assert.True(searchNotifications > busyNotifications);
        Assert.Equal(literal.AssetId, viewModel.Items[0].AssetId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Kind_switch_discards_the_old_completion_and_keeps_loading_continuous(
        bool oldComicFails)
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        ComicReadingProgressListItem comic =
            ComicItem("Old comic", "old-comic.cbz");
        EBookReadingProgressListItem ebook =
            Item("New ebook", "new-ebook.epub");
        var comicQuery = new GatedComicQuery(
            comic,
            oldComicFails);
        var ebookQuery = new GatedEBookQuery(ebook);
        await using ReadingProgressListViewModel viewModel = new(
            comicQuery,
            ebookQuery,
            new UnusedComicReaderFactory(),
            new UnusedComicReaderRoute(),
            new RecordingEBookRoute(),
            new RecordingLibraryNavigationRoute(),
            UiStringTestData.FromResources("zh-Hans"));
        var observations =
            new List<ReadingProgressPropertyObservation>();
        var observationSync = new object();
        long sequence = 0;
        int phase = 0;
        viewModel.PropertyChanged += (_, args) =>
        {
            lock (observationSync)
            {
                observations.Add(new(
                    Interlocked.Increment(ref sequence),
                    Volatile.Read(ref phase),
                    args.PropertyName ?? string.Empty,
                    viewModel.SelectedKind.Kind,
                    viewModel.IsLoading,
                    viewModel.StatusMessage));
            }
        };
        Task? initialLoad = null;
        try
        {
            initialLoad = viewModel.RefreshAsync();
            await comicQuery.QueryStarted.Task.WaitAsync(token);
            await WaitUntilAsync(
                () => viewModel.IsLoading,
                token);

            Volatile.Write(ref phase, 1);
            viewModel.SelectedKind = Assert.Single(
                viewModel.KindOptions,
                option =>
                    option.Kind == ReadingProgressKind.EBooks);
            comicQuery.ReleaseQuery.TrySetResult(true);
            await initialLoad.WaitAsync(token);
            await ebookQuery.QueryStarted.Task.WaitAsync(token);
            Volatile.Write(ref phase, 2);

            Assert.True(viewModel.IsLoading);
            Assert.Equal(string.Empty, viewModel.StatusMessage);
            Assert.Null(viewModel.SelectedItem);
            Assert.Empty(viewModel.Items);

            ebookQuery.ReleaseQuery.TrySetResult(true);
            await WaitUntilAsync(
                () => !viewModel.IsLoading
                    && viewModel.Items.Count == 1,
                token);
            Volatile.Write(ref phase, 3);
        }
        finally
        {
            comicQuery.ReleaseQuery.TrySetResult(true);
            ebookQuery.ReleaseQuery.TrySetResult(true);
            if (initialLoad is not null)
            {
                await initialLoad.WaitAsync(token);
            }
        }

        ReadingProgressListItemViewModel row =
            Assert.Single(viewModel.Items);
        Assert.Equal(ReadingProgressKind.EBooks, row.Kind);
        Assert.Equal(ebook.AssetId, row.AssetId);
        Assert.Equal(string.Empty, viewModel.StatusMessage);

        ReadingProgressPropertyObservation[] recorded;
        lock (observationSync)
        {
            recorded = observations.ToArray();
        }
        Assert.Contains(
            recorded,
            item => item.Phase == 0
                && item.PropertyName == nameof(viewModel.IsLoading)
                && item.IsLoading);
        Assert.Contains(
            recorded,
            item => item.Phase == 2
                && item.PropertyName == nameof(viewModel.IsLoading)
                && !item.IsLoading);
        Assert.DoesNotContain(
            recorded,
            item => item.Phase == 1
                && item.PropertyName == nameof(viewModel.IsLoading)
                && !item.IsLoading);
        Assert.DoesNotContain(
            recorded,
            item => item.Kind == ReadingProgressKind.EBooks
                && item.PropertyName == nameof(viewModel.StatusMessage)
                && !string.IsNullOrEmpty(item.StatusMessage));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deactivating_during_automatic_query_preserves_the_page_and_reloads_on_return(bool fail)
    {
        var token = TestContext.Current.CancellationToken;
        var books = Enumerable.Range(1, 26).Select(n => Item($"Book {n}", $"{n}.epub")).ToArray();
        var query = new SearchAwareEBookQuery(books);
        await using var viewModel = Create(query, new RecordingEBookRoute());
        viewModel.SelectedKind = viewModel.KindOptions.Single(option => option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(() => !viewModel.IsLoading && viewModel.Items.Count == 25, token);
        viewModel.SearchText = "Book";
        await viewModel.SearchCommand.ExecuteAsync(null);
        await viewModel.NextPageCommand.ExecuteAsync(null);
        var selected = Assert.Single(viewModel.Items);
        viewModel.SelectedItem = selected;
        await viewModel.ShowInLibraryCommand.ExecuteAsync(null);
        var priorStatus = viewModel.StatusMessage;
        Assert.NotEmpty(priorStatus);
        string priorPage = viewModel.PageRangeText;
        viewModel.SearchText = "unsubmitted";
        var delayed = new TaskCompletionSource<EBookReadingProgressListPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        query.PageOverride = () => delayed.Task;
        bool active = true;
        viewModel.MarkReadingProgressChanged();
        Task pending = viewModel.RefreshAfterReadingProgressChangedAsync(() => active);
        try
        {
            Assert.True(viewModel.IsLoading);
            Assert.Equal((25, "Book"), query.Calls[^1]);
        }
        finally
        {
            active = false;
            if (fail)
                delayed.SetException(new IOException("private diagnostic"));
            else
                delayed.SetResult(new EBookReadingProgressListPage([], HasMore: false));
        }
        await pending.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Same(selected, Assert.Single(viewModel.Items));
        Assert.Same(selected, viewModel.SelectedItem);
        Assert.Equal(priorPage, viewModel.PageRangeText);
        Assert.Equal(priorStatus, viewModel.StatusMessage);
        Assert.False(viewModel.IsLoading);
        Assert.False(viewModel.RetryPageCommand.CanExecute(null));
        int calls = query.Calls.Count;
        await viewModel.RefreshAfterReadingProgressChangedAsync(() => active);
        Assert.Equal(calls, query.Calls.Count);
        active = true;
        query.PageOverride = null;
        await viewModel.RefreshAfterReadingProgressChangedAsync(() => active);
        Assert.Equal(calls + 1, query.Calls.Count);
        Assert.Equal((25, "Book"), query.Calls[^1]);
        Assert.Equal("unsubmitted", viewModel.SearchText);
        Assert.NotSame(selected, viewModel.SelectedItem);
        Assert.Same(Assert.Single(viewModel.Items), viewModel.SelectedItem);
        Assert.Empty(viewModel.StatusMessage);
        await viewModel.RefreshAfterReadingProgressChangedAsync(() => active);
        Assert.Equal(calls + 1, query.Calls.Count);
    }

    [Fact]
    public async Task Inactive_automatic_refresh_does_not_invalidate_a_waiting_manual_load()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        EBookReadingProgressListItem initial =
            Item("Initial ebook", "initial.epub");
        EBookReadingProgressListItem manual =
            Item("Manual ebook", "manual.epub");
        EBookReadingProgressListItem staleAutomatic =
            Item("Automatic ebook", "automatic.epub");
        var query = new ManualThenAutomaticEBookQuery(
            initial,
            manual,
            staleAutomatic);
        await using ReadingProgressListViewModel viewModel = Create(
            query,
            new RecordingEBookRoute());
        viewModel.SelectedKind = Assert.Single(
            viewModel.KindOptions,
            option =>
                option.Kind == ReadingProgressKind.EBooks);
        await WaitUntilAsync(
            () => !viewModel.IsLoading
                && viewModel.Items.Count == 1,
            token);
        Assert.Equal(initial.AssetId, query.Calls == 1
            ? viewModel.Items[0].AssetId
            : throw new InvalidOperationException(
                $"Unexpected initial query count: {query.Calls}."));

        Task manualLoad = viewModel.RefreshAsync();
        await query.ManualStarted.Task.WaitAsync(token);
        bool active = true;
        viewModel.MarkReadingProgressChanged();
        Task automaticRefresh =
            viewModel.RefreshAfterReadingProgressChangedAsync(
                () => active);
        active = false;
        query.ReleaseManual.TrySetResult(true);

        await manualLoad.WaitAsync(token);
        await automaticRefresh.WaitAsync(token);
        await WaitUntilAsync(() => !viewModel.IsLoading, token);

        Assert.Equal(2, query.Calls);
        Assert.Equal(
            manual.AssetId,
            Assert.Single(viewModel.Items).AssetId);
    }

    [Fact]
    public async Task Comic_search_uses_the_same_explicit_filter_and_clear_contract()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        ComicReadingProgressListItem literal = ComicItem(
            "100% _comic",
            "comic.cbz");
        ComicReadingProgressListItem other = ComicItem(
            "Other comic",
            "other.cbz");
        var query = new SearchAwareComicQuery([literal, other]);
        await using ReadingProgressListViewModel viewModel = new(
            query,
            new EmptyEBookQuery(),
            new UnusedComicReaderFactory(),
            new UnusedComicReaderRoute(),
            new RecordingEBookRoute(),
            new RecordingLibraryNavigationRoute(),
            UiStringTestData.FromResources("zh-Hans"));
        await viewModel.RefreshAsync();
        await WaitUntilAsync(
            () => viewModel.Items.Count == 2,
            token);

        viewModel.SearchText = "% _";
        await viewModel.SearchCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 1,
            token);
        Assert.Equal(
            literal.AssetId,
            Assert.Single(viewModel.Items).AssetId);
        Assert.Equal("% _", query.Calls[^1].SearchText);

        await viewModel.ClearSearchCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.Items.Count == 2,
            token);
        Assert.True(string.IsNullOrEmpty(query.Calls[^1].SearchText));
    }

    private static ReadingProgressListViewModel Create(
        IEBookReadingProgressQuery ebookQuery,
        RecordingEBookRoute ebookRoute,
        RecordingLibraryNavigationRoute? libraryNavigation = null,
        string language = "zh-Hans") =>
        new(
            new EmptyComicQuery(),
            ebookQuery,
            new UnusedComicReaderFactory(),
            new UnusedComicReaderRoute(),
            ebookRoute,
            libraryNavigation ?? new RecordingLibraryNavigationRoute(),
            UiStringTestData.FromResources(language));

    private static EBookReadingProgressListItem Item() =>
        new(
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            "Same title",
            "same-title.epub",
            7,
            EBookFormat.Epub,
            4096,
            new string('A', 64),
            PositionIndex0: 1,
            PositionCount: 4,
            DateTimeOffset.Parse("2026-12-04T10:00:00Z"));

    private static EBookReadingProgressListItem Item(
        string displayName,
        string fileName) =>
        new(
            Guid.NewGuid(),
            displayName,
            fileName,
            7,
            EBookFormat.Epub,
            4096,
            new string('B', 64),
            PositionIndex0: 1,
            PositionCount: 4,
            DateTimeOffset.Parse("2026-12-04T10:00:00Z"));

    private static ComicReadingProgressListItem ComicItem(
        string displayName,
        string fileName) =>
        new(
            Guid.NewGuid(),
            displayName,
            fileName,
            ComicSourceKind.CbzArchive,
            Guid.NewGuid(),
            new string('C', 64),
            Guid.NewGuid(),
            PageNumber: 2,
            PageCount: 5,
            OrderVersion: 1,
            ProgressVersion: 1,
            DateTimeOffset.Parse("2026-12-04T10:00:00Z"));

    private static async Task<ComicQueryFixture> SeedComicAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var factory = new ComicQueryFactory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        DateTimeOffset created = DateTimeOffset.Parse(
            "2026-12-06T12:00:00Z");
        Guid assetId = Guid.NewGuid();
        Guid versionId = Guid.NewGuid();
        Guid snapshotId = Guid.NewGuid();
        string sha256 = new('A', 64);
        string[] names =
        [
            "page-1.png",
            "page-2.png",
            "page-3.png",
            "page-4.png",
            "page-5.png"
        ];
        ComicPageManifest[] manifests = names
            .Select((name, index) => new ComicPageManifest(
                ComicPageIdentity.Create(sha256, index, name),
                index,
                index,
                name,
                ComicImageFormat.Png,
                3,
                3,
                0,
                1,
                1))
            .ToArray();
        int[] displayIndexes = [2, 0, 4, 1, 3];
        Guid[] displayPageIds = displayIndexes
            .Select(index => manifests[index].PageId)
            .ToArray();
        Guid currentPageId = displayPageIds[2];

        await using (MediaDesktopDbContext context =
            factory.CreateDbContext())
        {
            await context.Database.EnsureCreatedAsync(cancellationToken);
            var asset = new MediaAssetRow
            {
                Id = assetId,
                MediaKind = MediaKind.Comic,
                ActualFilename = "exact-order.cbz",
                RelativePath = "exact-order.cbz",
                NormalizedRelativePath = "EXACT-ORDER.CBZ",
                DisplayName = "Exact order comic",
                Size = 512,
                Sha256 = sha256,
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = created,
                UpdatedAtUtc = created
            };
            context.MediaAssets.Add(asset);
            await context.SaveChangesAsync(cancellationToken);

            var volume = new ComicVolumeRow
            {
                AssetId = assetId,
                Asset = asset,
                VolumeState = "active",
                CreatedAtUtc = created,
                UpdatedAtUtc = created
            };
            context.ComicVolumes.Add(volume);
            await context.SaveChangesAsync(cancellationToken);

            ComicPageRow[] pages = manifests
                .Select((manifest, index) => new ComicPageRow
                {
                    Id = manifest.PageId,
                    SourceVersionId = versionId,
                    EntryIndex = index,
                    EntryName = manifest.EntryName,
                    SourceOrder = manifest.SourceOrder,
                    DisplayOrder = Array.IndexOf(
                        displayIndexes,
                        index),
                    ImageFormat = "Png",
                    Length = manifest.Length,
                    CompressedLength = manifest.CompressedLength,
                    Crc32 = manifest.Crc32,
                    Width = manifest.Width,
                    Height = manifest.Height,
                    ContentSha256 = new string('B', 64)
                })
                .ToArray();
            ComicPageRow currentPage = pages.Single(
                page => page.Id == currentPageId);
            var version = new ComicSourceVersionRow
            {
                Id = versionId,
                ComicAssetId = assetId,
                ComicVolume = volume,
                SourceSha256 = sha256,
                SourceLength = asset.Size,
                SourceKind = "CbzArchive",
                ManifestVersion = 1,
                OrderVersion = 7,
                HistoryVersion = 1,
                CurrentOrderSnapshotId = snapshotId,
                CreatedAtUtc = created,
                Progress = new ComicReadingProgressRow
                {
                    SourceVersionId = versionId,
                    CurrentPageId = currentPageId,
                    CurrentPage = currentPage,
                    PageOffset = 0.25,
                    IsCompleted = false,
                    ProgressVersion = 9,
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
                    displayPageIds),
                OrderKind = "custom",
                CreatedAtUtc = created
            };
            foreach (ComicPageRow page in pages)
            {
                page.SourceVersion = version;
                version.Pages.Add(page);
            }
            volume.SourceVersions.Add(version);
            version.OrderSnapshots.Add(snapshot);
            version.Progress.SourceVersion = version;
            context.ComicSourceVersions.Add(version);
            context.ComicPages.AddRange(pages);
            context.ComicReadingProgress.Add(version.Progress);
            context.ComicOrderSnapshots.Add(snapshot);
            await context.SaveChangesAsync(cancellationToken);
            volume.ActiveSourceVersionId = versionId;
            volume.ActiveSourceVersion = version;
            await context.SaveChangesAsync(cancellationToken);
        }

        var storeBinding = new ComicLibraryBinding(
            Path.Combine(
                AppContext.BaseDirectory,
                "reading-progress-fixture.db"),
            Path.Combine(
                AppContext.BaseDirectory,
                "reading-progress-library"));
        var volumeState = new ComicVolumeState(
            assetId,
            "exact-order.cbz",
            new ComicArchiveManifest(
                sha256,
                512,
                manifests),
            ComicOrderKind.Custom,
            displayPageIds,
            orderVersion: 7,
            progress: new ComicProgress(
                currentPageId,
                0.25,
                false,
                9),
            sourceVersionId: versionId,
            historyVersion: 1,
            currentOrderSnapshotId: snapshotId);
        return new ComicQueryFixture(
            factory,
            assetId,
            currentPageId,
            storeBinding,
            volumeState);
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline =
            DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
                throw new TimeoutException("Condition was not reached.");
            await Task.Delay(10, cancellationToken);
        }
    }

    internal sealed class ProgressTestWindow :
        IReadingProgressWindowFactory, IReadingProgressWindow, IUiDispatcher
    {
        public ReadingProgressListViewModel List { get; private set; } = null!;
        public bool IsActive { get; set; }
        public bool IsClosed { get; private set; }
        public bool IsCloseRequested => false;
        public int DispatchCount { get; private set; }

        public ReadingProgressWindowCoordinator CreateCoordinator(
            IEBookReadingProgressQuery query, TraceFold.Media.Desktop.Reading.EBookPdfReaderViewModel reader) =>
            new(this, new EmptyComicQuery(), query, new UnusedComicReaderFactory(),
                new UnusedComicReaderRoute(), new RecordingEBookRoute(),
                new RecordingLibraryNavigationRoute(), this,
                UiStringTestData.FromResources("en-US"), reader);

        public void Enqueue(Action callback)
        {
            DispatchCount++;
            callback();
        }

        public IReadingProgressWindow Create(
            ReadingProgressListViewModel viewModel, Func<Task<bool>> requestClose)
        {
            List = viewModel;
            return this;
        }

        public void InitializePresentation() { }
        public void Activate() => IsActive = true;
        public Task<bool> WaitForActivatedAsync(CancellationToken cancellationToken) =>
            Task.FromResult(IsActive);
        public Task WaitForLoadAsync(CancellationToken token) =>
            WaitUntilAsync(() => !List.IsLoading, token);
        public Task<bool> StopOwnerAsync(CancellationToken cancellationToken) =>
            List.StopAsync(cancellationToken);
        public Task CloseAfterOwnerApprovedAsync()
        {
            IsClosed = true;
            return Task.CompletedTask;
        }
    }

    private sealed class EmptyComicQuery : IComicReadingProgressQuery
    {
        public Task<ComicReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            _ = searchText;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new ComicReadingProgressListPage([], HasMore: false));
        }

        public Task<ComicReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<ComicReadingProgressListItem?>(null);
        }
    }

    private sealed class RecordingEBookQuery(
        EBookReadingProgressListItem initial)
        : IEBookReadingProgressQuery
    {
        public EBookReadingProgressListItem? Current { get; set; } =
            initial;

        public Task<EBookReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            _ = searchText;
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<EBookReadingProgressListItem> items =
                Current is null ? [] : [Current];
            return Task.FromResult(
                new EBookReadingProgressListPage(
                    items,
                    HasMore: false));
        }

        public Task<EBookReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                Current?.AssetId == assetId ? Current : null);
        }
    }

    private sealed class SearchAwareEBookQuery(
        IReadOnlyList<EBookReadingProgressListItem> items)
        : IEBookReadingProgressQuery
    {
        public Func<Task<EBookReadingProgressListPage>>? PageOverride { get; set; }
        public List<(int Offset, string? SearchText)> Calls { get; } = [];

        public Task<EBookReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((offset, searchText));
            if (PageOverride is not null)
                return PageOverride();
            string? normalized = string.IsNullOrWhiteSpace(searchText)
                ? null
                : searchText.Trim();
            EBookReadingProgressListItem[] matches = items
                .Where(item =>
                    normalized is null
                    || item.DisplayName.Contains(
                        normalized,
                        StringComparison.OrdinalIgnoreCase)
                    || item.FileName.Contains(
                        normalized,
                        StringComparison.OrdinalIgnoreCase))
                .ToArray();
            return Task.FromResult(
                new EBookReadingProgressListPage(
                    matches.Skip(offset).Take(pageSize).ToArray(),
                    matches.Length > offset + pageSize));
        }

        public Task<EBookReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                items.SingleOrDefault(item => item.AssetId == assetId));
        }
    }

    private sealed class GatedSearchEBookQuery(
        IReadOnlyList<EBookReadingProgressListItem> items)
        : IEBookReadingProgressQuery
    {
        private int _queryCount;

        public TaskCompletionSource<bool> SearchStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> ReleaseSearch { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<EBookReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            int call = Interlocked.Increment(ref _queryCount);
            if (call == 2)
            {
                Assert.Equal("Needle", searchText);
                SearchStarted.TrySetResult(true);
                await ReleaseSearch.Task.WaitAsync(cancellationToken);
                return new(
                    [items[0]],
                    HasMore: false);
            }

            return new(
                items.Skip(offset).Take(pageSize).ToArray(),
                items.Count > offset + pageSize);
        }

        public Task<EBookReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                items.SingleOrDefault(item => item.AssetId == assetId));
        }
    }

    private sealed class SearchAwareComicQuery(
        IReadOnlyList<ComicReadingProgressListItem> items)
        : IComicReadingProgressQuery
    {
        public bool FailNextPage { get; set; }
        public List<(int Offset, string? SearchText)> Calls { get; } = [];

        public Task<ComicReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((offset, searchText));
            if (FailNextPage)
            {
                FailNextPage = false;
                throw new IOException("synthetic load failure");
            }
            string? normalized = string.IsNullOrWhiteSpace(searchText)
                ? null
                : searchText.Trim();
            ComicReadingProgressListItem[] matches = items
                .Where(item =>
                    normalized is null
                    || item.DisplayName.Contains(
                        normalized,
                        StringComparison.OrdinalIgnoreCase)
                    || item.FileName.Contains(
                        normalized,
                        StringComparison.OrdinalIgnoreCase))
                .ToArray();
            return Task.FromResult(
                new ComicReadingProgressListPage(
                    matches.Skip(offset).Take(pageSize).ToArray(),
                    matches.Length > offset + pageSize));
        }

        public Action? DuringFind { get; set; }

        public Task<ComicReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DuringFind?.Invoke();
            return Task.FromResult(
                items.SingleOrDefault(item => item.AssetId == assetId));
        }
    }

    private sealed class GatedComicQuery(
        ComicReadingProgressListItem item,
        bool fail)
        : IComicReadingProgressQuery
    {
        public TaskCompletionSource<bool> QueryStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> ReleaseQuery { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ComicReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            _ = offset;
            _ = pageSize;
            _ = searchText;
            QueryStarted.TrySetResult(true);
            await ReleaseQuery.Task.WaitAsync(cancellationToken);
            if (fail)
            {
                throw new InvalidOperationException(
                    "Synthetic old comic failure");
            }
            return new([item], HasMore: false);
        }

        public Task<ComicReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<ComicReadingProgressListItem?>(
                item.AssetId == assetId ? item : null);
        }
    }

    private sealed class GatedEBookQuery(
        EBookReadingProgressListItem item)
        : IEBookReadingProgressQuery
    {
        public TaskCompletionSource<bool> QueryStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> ReleaseQuery { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<EBookReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            _ = offset;
            _ = pageSize;
            _ = searchText;
            QueryStarted.TrySetResult(true);
            await ReleaseQuery.Task.WaitAsync(cancellationToken);
            return new([item], HasMore: false);
        }

        public Task<EBookReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<EBookReadingProgressListItem?>(
                item.AssetId == assetId ? item : null);
        }
    }

    private sealed class GatedFindCurrentEBookQuery(
        EBookReadingProgressListItem item)
        : IEBookReadingProgressQuery
    {
        public TaskCompletionSource FindStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseFind { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<EBookReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            _ = offset;
            _ = pageSize;
            _ = searchText;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new EBookReadingProgressListPage(
                    [item],
                    HasMore: false));
        }

        public async Task<EBookReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            FindStarted.TrySetResult();
            await ReleaseFind.Task;
            return item.AssetId == assetId ? item : null;
        }
    }

    private sealed class ManualThenAutomaticEBookQuery(
        EBookReadingProgressListItem initial,
        EBookReadingProgressListItem manual,
        EBookReadingProgressListItem staleAutomatic)
        : IEBookReadingProgressQuery
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public TaskCompletionSource<bool> ManualStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> ReleaseManual { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<EBookReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            _ = offset;
            _ = pageSize;
            _ = searchText;
            int call = Interlocked.Increment(ref _calls);
            if (call == 1)
            {
                return new([initial], HasMore: false);
            }
            if (call == 2)
            {
                ManualStarted.TrySetResult(true);
                await ReleaseManual.Task.WaitAsync(
                    cancellationToken);
                return new([manual], HasMore: false);
            }
            return new([staleAutomatic], HasMore: false);
        }

        public Task<EBookReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<EBookReadingProgressListItem?>(
                new[] { initial, manual, staleAutomatic }
                    .SingleOrDefault(item =>
                        item.AssetId == assetId));
        }
    }

    private sealed class EmptyEBookQuery : IEBookReadingProgressQuery
    {
        public Task<EBookReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            _ = offset;
            _ = pageSize;
            _ = searchText;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new EBookReadingProgressListPage([], HasMore: false));
        }

        public Task<EBookReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = assetId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<EBookReadingProgressListItem?>(null);
        }
    }

    private sealed class RecordingLibraryNavigationRoute(
        bool gate = false)
        : IReadingProgressLibraryNavigationRoute
    {
        public List<Guid> Requests { get; } = [];

        public ReadingProgressLibraryNavigationOutcome Result { get; set; } =
            ReadingProgressLibraryNavigationOutcome.Opened;

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public bool CurrentAtCompletion { get; private set; }

        public int CaptureCallCount { get; private set; }

        public ReadingProgressLibraryNavigationTicket Capture()
        {
            CaptureCallCount++;
            return default;
        }

        public async Task<ReadingProgressLibraryNavigationOutcome> OpenAsync(
            Guid assetId,
            ReadingProgressLibraryNavigationTicket ticket,
            Func<bool> isCurrent,
            CancellationToken cancellationToken)
        {
            _ = ticket;
            ArgumentNullException.ThrowIfNull(isCurrent);
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(assetId);
            Started.TrySetResult();
            if (gate)
            {
                await Release.Task;
            }

            CurrentAtCompletion = isCurrent();
            return CurrentAtCompletion
                ? Result
                : ReadingProgressLibraryNavigationOutcome.Superseded;
        }
    }

    private sealed class RecordingEBookRoute
        : IEBookReadingProgressOpenRoute
    {
        public List<EBookReadingProgressListItem> Requests { get; } = [];

        public Task<EBookReadingProgressOpenResult> OpenAsync(
            EBookReadingProgressListItem item,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(item);
            return Task.FromResult(
                EBookReadingProgressOpenResult.Opened);
        }
    }

    private sealed class UnusedComicReaderFactory
        : IComicReadingServiceFactory
    {
        public Task<ComicReadingService> CreateAsync(
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Comic reader is not used by E-book progress tests.");
    }

    private sealed class UnusedComicReaderRoute
        : IComicReadingWindowRoute
    {
        public event Action? ReadingProgressCommitted
        {
            add { }
            remove { }
        }

        public Task<ComicEditorOpenResult> OpenFromProgressAsync(
            ComicEditorTarget target,
            string displayName,
            long minimumProgressVersion,
            Guid expectedPageId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Comic reader is not used by E-book progress tests.");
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

    private sealed class FixedComicReadingStore(
        ComicVolumeState volume) : IComicReadingStore
    {
        public ComicLibraryBinding Binding { get; } = new(
            Path.Combine(
                AppContext.BaseDirectory,
                "reading-progress-fixture.db"),
            Path.Combine(
                AppContext.BaseDirectory,
                "reading-progress-library"));

        public Task<ComicVolumeState?> LoadAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<ComicVolumeState?>(
                assetId == volume.AssetId ? volume : null);
        }

        public Task<ComicWriteResult> SetOrderAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedOrderVersion,
            ComicOrderKind kind,
            IReadOnlyList<Guid> pageIds,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ComicWriteResult> SetProgressAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedProgressVersion,
            Guid pageId,
            double pageOffset,
            bool completed,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ComicWriteResult> MoveHistoryAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedOrderVersion,
            long expectedHistoryVersion,
            bool redo,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ComicWriteResult> SaveBookmarkAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedHistoryVersion,
            ComicBookmark bookmark,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ComicWriteResult> RenameBookmarkAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedHistoryVersion,
            ComicBookmark expectedBookmark,
            string label,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ComicWriteResult> DeleteBookmarkAsync(
            Guid assetId,
            Guid expectedSourceVersionId,
            string expectedSourceSha256,
            long expectedHistoryVersion,
            Guid bookmarkId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ComicOrderSnapshot>> LoadHistoryAsync(
            Guid assetId,
            Guid sourceVersionId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ComicReconciliationFacts?> LoadReconciliationAsync(
            Guid assetId,
            Guid reconciliationId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ComicCandidatePage> LoadMappingCandidatesAsync(
            Guid assetId,
            Guid reconciliationId,
            Guid previousPageId,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ComicWriteResult> ResolveReconciliationAsync(
            Guid assetId,
            ComicResolveRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedComicPageSource(
        ComicLibraryBinding binding) : IComicPageSource
    {
        public ComicLibraryBinding Binding { get; } = binding;

        public Task<IComicPageSession> OpenAsync(
            ComicVolumeState volume,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingComicReaderRoute
        : IComicReadingWindowRoute
    {
        public List<ComicRouteRequest> Requests { get; } = [];

        public event Action? ReadingProgressCommitted
        {
            add { }
            remove { }
        }

        public Task<ComicEditorOpenResult> OpenFromProgressAsync(
            ComicEditorTarget target,
            string displayName,
            long minimumProgressVersion,
            Guid expectedPageId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(new(
                target,
                displayName,
                minimumProgressVersion,
                expectedPageId));
            return Task.FromResult(ComicEditorOpenResult.Opened);
        }
    }

    private sealed record ComicRouteRequest(
        ComicEditorTarget Target,
        string DisplayName,
        long MinimumProgressVersion,
        Guid ExpectedPageId);

    private sealed record ReadingProgressPropertyObservation(
        long Sequence,
        int Phase,
        string PropertyName,
        ReadingProgressKind Kind,
        bool IsLoading,
        string StatusMessage);

    private sealed record ComicQueryFixture(
        ComicQueryFactory Factory,
        Guid AssetId,
        Guid CurrentPageId,
        ComicLibraryBinding StoreBinding,
        ComicVolumeState Volume);

    private sealed class ComicQueryFactory(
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
