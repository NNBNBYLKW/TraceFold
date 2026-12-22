using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Reading;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookBookmarkSpaceSearchOpenStateTests
{
    [Fact]
    public async Task Space_search_runs_without_selection_and_lists_distinct_books()
    {
        Guid firstAssetId = Guid.NewGuid();
        Guid secondAssetId = Guid.NewGuid();
        var search = new RecordingSearch(
            Hit(firstAssetId, "Alpha Notebook", "Shared marker"),
            Hit(secondAssetId, "Beta Notebook", "Shared marker"));
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        viewModel.UpdateLibraryContext(NoSelection(3));

        viewModel.Query = "Shared";
        Assert.True(viewModel.SearchCommand.CanExecute(null));
        await viewModel.SearchCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsExpanded);
        Assert.Equal(
            new HashSet<Guid> { firstAssetId, secondAssetId },
            viewModel.Results.Select(item => item.AssetId).ToHashSet());

        viewModel.UpdateLibraryContext(SingleSelection(Guid.NewGuid(), 4));
        viewModel.Query = "shared";
        Assert.True(viewModel.SearchCommand.CanExecute(null));
        await viewModel.SearchCommand.ExecuteAsync(null);
        Assert.Equal(2, viewModel.Results.Count);
    }

    [Fact]
    public async Task Collapsed_panel_cannot_search_and_collapse_discards_a_late_page()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<EBookReaderBookmarkSearchPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new RecordingSearch(hit)
        {
            PageHandler = async (_, _) =>
            {
                started.TrySetResult();
                return await held.Task;
            }
        };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        viewModel.Collapse();
        viewModel.Query = "Marker";
        Assert.False(viewModel.IsExpanded);
        Assert.False(viewModel.SearchCommand.CanExecute(null));
        await viewModel.SearchCommand.ExecuteAsync(null);
        Assert.Equal(0, search.PageCallCount);

        viewModel.Expand();
        Assert.True(viewModel.SearchCommand.CanExecute(null));
        Task searchTask = viewModel.SearchCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsSearching);

        viewModel.Collapse();
        Assert.False(viewModel.IsExpanded);
        Assert.False(viewModel.IsSearching);
        Assert.Empty(viewModel.Results);

        held.SetResult(new(
            [hit],
            HasPrevious: false,
            HasNext: false,
            HasAvailableBookmarks: true));
        await searchTask.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Empty(viewModel.Results);
        Assert.False(viewModel.IsSearching);
    }

    [Fact]
    public async Task Open_requires_a_published_hit_an_expanded_panel_and_no_reentrant_request()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var search = new RecordingSearch(hit) { ExactResult = hit };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        EBookBookmarkSearchHitViewModel published =
            await PublishSingleAsync(viewModel);
        EBookBookmarkSearchLibraryContext context = NoSelection(5);

        EBookBookmarkSearchOpenStart first = viewModel.TryBeginOpen(
            published,
            context,
            TestContext.Current.CancellationToken);
        Assert.True(first.Succeeded);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(first.Request);

        EBookBookmarkSearchOpenStart reentrant = viewModel.TryBeginOpen(
            published,
            context,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookBookmarkSearchOpenStartStatus.AlreadyOpening,
            reentrant.Status);
        Assert.Null(reentrant.Request);

        viewModel.EndOpen(request);
        EBookBookmarkSearchOpenStart replacement = viewModel.TryBeginOpen(
            published,
            context,
            TestContext.Current.CancellationToken);
        Assert.True(replacement.Succeeded);
        viewModel.EndOpen(Assert.IsType<EBookBookmarkSearchOpenRequest>(
            replacement.Request));

        viewModel.Collapse();
        EBookBookmarkSearchOpenStart collapsed = viewModel.TryBeginOpen(
            published,
            context,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookBookmarkSearchOpenStartStatus.PanelCollapsed,
            collapsed.Status);
        Assert.Null(collapsed.Request);
    }

    [Fact]
    public async Task Batch_or_invalid_selection_contexts_cannot_start_an_open()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var search = new RecordingSearch(hit) { ExactResult = hit };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        EBookBookmarkSearchHitViewModel published =
            await PublishSingleAsync(viewModel);

        EBookBookmarkSearchOpenStart batch = viewModel.TryBeginOpen(
            published,
            new EBookBookmarkSearchLibraryContext(2, null, 1),
            TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookBookmarkSearchOpenStartStatus.BatchSelectionUnsupported,
            batch.Status);

        EBookBookmarkSearchLibraryContext[] invalid =
        [
            new(-1, null, 1),
            new(0, Guid.NewGuid(), 1),
            new(1, null, 1),
            new(1, Guid.Empty, 1),
            new(2, Guid.NewGuid(), 1),
            new(0, null, -1)
        ];
        foreach (EBookBookmarkSearchLibraryContext context in invalid)
        {
            EBookBookmarkSearchOpenStart attempt = viewModel.TryBeginOpen(
                published,
                context,
                TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookBookmarkSearchOpenStartStatus.InvalidSelectionContext,
                attempt.Status);
            Assert.Null(attempt.Request);
        }

        EBookBookmarkSearchOpenStart valid = viewModel.TryBeginOpen(
            published,
            NoSelection(2),
            TestContext.Current.CancellationToken);
        Assert.True(valid.Succeeded);
        viewModel.EndOpen(Assert.IsType<EBookBookmarkSearchOpenRequest>(
            valid.Request));
    }

    [Fact]
    public async Task Clearing_changing_or_revisiting_a_selection_invalidates_an_open_request()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new RecordingSearch(hit)
        {
            ExactHandler = async (_, _, cancellationToken) =>
            {
                started.TrySetResult();
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);
                return null;
            }
        };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        EBookBookmarkSearchHitViewModel published =
            await PublishSingleAsync(viewModel);
        EBookBookmarkSearchLibraryContext initial = NoSelection(0);
        EBookBookmarkSearchOpenStart start = viewModel.TryBeginOpen(
            published,
            initial,
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(start.Request);

        Task<bool> validation = viewModel.RevalidateOpenRequestAsync(
            request,
            initial,
            CancellationToken.None);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        EBookBookmarkSearchLibraryContext changed =
            SingleSelection(Guid.NewGuid(), 1);
        viewModel.UpdateLibraryContext(changed);

        Assert.True(request.SearchToken.IsCancellationRequested);
        Assert.False(await validation.WaitAsync(
            TestContext.Current.CancellationToken));
        Assert.False(viewModel.IsOpenRequestCurrent(request, changed));
        string statusBeforeLateReport = viewModel.StatusText;
        Assert.False(viewModel.TryReportStale(request));
        Assert.Equal(statusBeforeLateReport, viewModel.StatusText);
        viewModel.EndOpen(request);

        Guid selectedAssetId = Guid.NewGuid();
        EBookBookmarkSearchOpenStart selectedStart = viewModel.TryBeginOpen(
            published,
            SingleSelection(selectedAssetId, 10),
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest selectedRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(selectedStart.Request);
        viewModel.UpdateLibraryContext(
            SingleSelection(Guid.NewGuid(), 11));
        viewModel.UpdateLibraryContext(
            SingleSelection(selectedAssetId, 12));
        EBookBookmarkSearchLibraryContext returned =
            SingleSelection(selectedAssetId, 12);
        Assert.False(viewModel.IsOpenRequestCurrent(
            selectedRequest,
            returned));
        Assert.False(viewModel.TryReportTargetUnavailable(selectedRequest));
        viewModel.EndOpen(selectedRequest);

        EBookBookmarkSearchOpenStart freshStart = viewModel.TryBeginOpen(
            published,
            returned,
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest freshRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(freshStart.Request);
        EBookBookmarkSearchLibraryContext cleared = NoSelection(13);
        viewModel.UpdateLibraryContext(cleared);
        Assert.True(freshRequest.SearchToken.IsCancellationRequested);
        Assert.False(viewModel.IsOpenRequestCurrent(
            freshRequest,
            cleared));
        viewModel.EndOpen(freshRequest);

        EBookBookmarkSearchOpenStart clearedStart = viewModel.TryBeginOpen(
            published,
            cleared,
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest clearedRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(clearedStart.Request);
        viewModel.UpdateLibraryContext(cleared);
        Assert.True(viewModel.IsOpenRequestCurrent(
            clearedRequest,
            cleared));
        viewModel.EndOpen(clearedRequest);
    }

    [Fact]
    public async Task Target_selection_transition_is_exact_and_preserves_the_user_generation()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var search = new RecordingSearch(hit) { ExactResult = hit };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        EBookBookmarkSearchHitViewModel published =
            await PublishSingleAsync(viewModel);
        EBookBookmarkSearchLibraryContext initial = NoSelection(7);
        EBookBookmarkSearchOpenStart start = viewModel.TryBeginOpen(
            published,
            initial,
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(start.Request);

        Assert.False(viewModel.TryPrepareTargetSelection(
            request,
            initial));
        Assert.True(await viewModel.RevalidateOpenRequestAsync(
            request,
            initial,
            TestContext.Current.CancellationToken));
        Assert.True(viewModel.TryPrepareTargetSelection(request, initial));
        Assert.False(viewModel.TryPrepareTargetSelection(request, initial));
        Assert.False(viewModel.TryConfirmTargetSelection(request, initial));

        EBookBookmarkSearchLibraryContext target =
            SingleSelection(hit.AssetId, 7);
        viewModel.UpdateLibraryContext(target);
        Assert.True(viewModel.IsOpenRequestCurrent(request, target));
        Assert.True(viewModel.TryConfirmTargetSelection(request, target));
        Assert.False(viewModel.IsOpenRequestCurrent(request, initial));
        Assert.True(viewModel.IsOpenRequestCurrent(request, target));
        Assert.True(viewModel.TryBeginReaderOpen(
            request,
            target,
            out CancellationToken readerToken));
        Assert.False(viewModel.TryBeginReaderOpen(
            request,
            target,
            out CancellationToken duplicateReaderToken));
        Assert.True(duplicateReaderToken == default);
        Assert.True(viewModel.TryReportOpened(
            request,
            bookmarkApplied: true));
        Assert.Equal("Opened the selected bookmark.", viewModel.StatusText);
        Assert.False(viewModel.TryReportOpened(
            request,
            bookmarkApplied: false));
        viewModel.EndOpen(request);
        Assert.True(readerToken.IsCancellationRequested);

        viewModel.UpdateLibraryContext(NoSelection(20));
        EBookBookmarkSearchOpenStart wrongStart = viewModel.TryBeginOpen(
            published,
            NoSelection(20),
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest wrongRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(wrongStart.Request);
        Assert.True(await viewModel.RevalidateOpenRequestAsync(
            wrongRequest,
            NoSelection(20),
            TestContext.Current.CancellationToken));
        Assert.True(viewModel.TryPrepareTargetSelection(
            wrongRequest,
            NoSelection(20)));
        EBookBookmarkSearchLibraryContext other =
            SingleSelection(Guid.NewGuid(), 20);
        viewModel.UpdateLibraryContext(other);
        Assert.False(viewModel.IsOpenRequestCurrent(
            wrongRequest,
            other));
        Assert.True(wrongRequest.SearchToken.IsCancellationRequested);
        Assert.False(viewModel.TryConfirmTargetSelection(
            wrongRequest,
            other));
        viewModel.EndOpen(wrongRequest);

        viewModel.UpdateLibraryContext(NoSelection(30));
        EBookBookmarkSearchOpenStart manualStart = viewModel.TryBeginOpen(
            published,
            NoSelection(30),
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest manualRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(manualStart.Request);
        Assert.True(await viewModel.RevalidateOpenRequestAsync(
            manualRequest,
            NoSelection(30),
            TestContext.Current.CancellationToken));
        Assert.True(viewModel.TryPrepareTargetSelection(
            manualRequest,
            NoSelection(30)));
        EBookBookmarkSearchLibraryContext manualTarget =
            SingleSelection(hit.AssetId, 31);
        viewModel.UpdateLibraryContext(manualTarget);
        Assert.True(manualRequest.SearchToken.IsCancellationRequested);
        Assert.False(viewModel.TryConfirmTargetSelection(
            manualRequest,
            manualTarget));
        viewModel.EndOpen(manualRequest);
    }

    [Fact]
    public async Task Revalidation_rejects_deleted_or_changed_source_and_bookmark_identity()
    {
        EBookReaderBookmarkSelection selection = Selection(
            "prefix selected suffix",
            "selected");
        EBookReaderBookmarkSearchHit original =
            Hit(Guid.NewGuid(), "Book", "Marker");
        EBookReaderBookmarkSearchHit epub =
            Hit(Guid.NewGuid(), "EPUB", "Marker", EBookFormat.Epub);
        (string Name, EBookReaderBookmarkSearchHit? Result)[] variants =
        [
            ("deleted", null),
            ("source length", original with
            {
                SourceLength = original.SourceLength + 1
            }),
            ("source hash", original with
            {
                SourceSha256 = new string('B', 64)
            }),
            ("format", original with { Format = EBookFormat.Epub }),
            ("bookmark id", original with
            {
                Bookmark = original.Bookmark with { Id = Guid.NewGuid() }
            }),
            ("label", original with
            {
                Bookmark = original.Bookmark with { Label = "Renamed" }
            }),
            ("position index", original with
            {
                Bookmark = original.Bookmark with { PositionIndex0 = 3 }
            }),
            ("position count", original with
            {
                Bookmark = original.Bookmark with { PositionCount = 11 }
            }),
            ("selection", epub with
            {
                Bookmark = epub.Bookmark with { Selection = selection }
            })
        ];

        foreach ((string name, EBookReaderBookmarkSearchHit? variant) in variants)
        {
            var search = new RecordingSearch(original)
            {
                ExactHandler = (_, _, _) => Task.FromResult(variant)
            };
            EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
            EBookBookmarkSearchHitViewModel published =
                await PublishSingleAsync(viewModel);
            EBookBookmarkSearchLibraryContext context = NoSelection(1);
            EBookBookmarkSearchOpenStart start = viewModel.TryBeginOpen(
                published,
                context,
                TestContext.Current.CancellationToken);
            EBookBookmarkSearchOpenRequest request = Assert.IsType<
                EBookBookmarkSearchOpenRequest>(start.Request);

            bool valid = await viewModel.RevalidateOpenRequestAsync(
                request,
                context,
                TestContext.Current.CancellationToken);
            Assert.False(valid);
            Assert.False(
                viewModel.TryPrepareTargetSelection(request, context),
                name);
            Assert.True(viewModel.TryReportStale(request), name);
            Assert.Equal(
                "That bookmark result is no longer current. Search again.",
                viewModel.StatusText);
            viewModel.EndOpen(request);
        }
    }

    [Fact]
    public async Task Exact_recheck_after_selection_must_still_pass_before_reader_open()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var search = new RecordingSearch(hit) { ExactResult = hit };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        EBookBookmarkSearchHitViewModel published =
            await PublishSingleAsync(viewModel);
        EBookBookmarkSearchLibraryContext initial = NoSelection(4);
        EBookBookmarkSearchLibraryContext target =
            SingleSelection(hit.AssetId, 4);
        EBookBookmarkSearchOpenStart start = viewModel.TryBeginOpen(
            published,
            initial,
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(start.Request);
        Assert.True(await viewModel.RevalidateOpenRequestAsync(
            request,
            initial,
            TestContext.Current.CancellationToken));
        Assert.True(viewModel.TryPrepareTargetSelection(request, initial));
        viewModel.UpdateLibraryContext(target);
        Assert.True(viewModel.TryConfirmTargetSelection(request, target));

        search.ExactResult = null;
        Assert.False(await viewModel.RevalidateOpenRequestAsync(
            request,
            target,
            TestContext.Current.CancellationToken));
        Assert.False(viewModel.TryBeginReaderOpen(
            request,
            target,
            out CancellationToken readerToken));
        Assert.True(readerToken == default);
        viewModel.EndOpen(request);
    }

    [Fact]
    public async Task Query_change_clear_and_collapse_cancel_the_open_and_reader_tokens()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var search = new RecordingSearch(hit) { ExactResult = hit };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        EBookBookmarkSearchHitViewModel published =
            await PublishSingleAsync(viewModel);
        EBookBookmarkSearchOpenStart start = viewModel.TryBeginOpen(
            published,
            NoSelection(1),
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(start.Request);
        CancellationToken firstReaderToken = await ReachReaderOpenAsync(
            viewModel,
            request,
            NoSelection(1),
            SingleSelection(hit.AssetId, 1));

        viewModel.Query = "Other";
        Assert.True(request.SearchToken.IsCancellationRequested);
        Assert.True(firstReaderToken.IsCancellationRequested);
        Assert.False(viewModel.IsOpenRequestCurrent(
            request,
            SingleSelection(hit.AssetId, 1)));
        Assert.False(viewModel.TryReportOpenFailed(request));
        Assert.Empty(viewModel.Results);
        Assert.Empty(viewModel.StatusText);
        viewModel.EndOpen(request);

        EBookBookmarkSearchHitViewModel secondPublished =
            await PublishSingleAsync(viewModel);
        EBookBookmarkSearchOpenStart secondStart = viewModel.TryBeginOpen(
            secondPublished,
            NoSelection(2),
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest secondRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(secondStart.Request);
        CancellationToken secondReaderToken = await ReachReaderOpenAsync(
            viewModel,
            secondRequest,
            NoSelection(2),
            SingleSelection(hit.AssetId, 2));
        viewModel.ClearCommand.Execute(null);
        Assert.True(secondRequest.SearchToken.IsCancellationRequested);
        Assert.True(secondReaderToken.IsCancellationRequested);
        Assert.Empty(viewModel.Query);
        Assert.Empty(viewModel.Results);
        Assert.Empty(viewModel.StatusText);
        viewModel.EndOpen(secondRequest);

        EBookBookmarkSearchHitViewModel thirdPublished =
            await PublishSingleAsync(viewModel);
        EBookBookmarkSearchOpenStart thirdStart = viewModel.TryBeginOpen(
            thirdPublished,
            NoSelection(3),
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest thirdRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(thirdStart.Request);
        CancellationToken thirdReaderToken = await ReachReaderOpenAsync(
            viewModel,
            thirdRequest,
            NoSelection(3),
            SingleSelection(hit.AssetId, 3));
        viewModel.Collapse();
        Assert.False(viewModel.IsExpanded);
        Assert.True(thirdRequest.SearchToken.IsCancellationRequested);
        Assert.True(thirdReaderToken.IsCancellationRequested);
        Assert.Empty(viewModel.Results);
        Assert.Empty(viewModel.StatusText);
        viewModel.EndOpen(thirdRequest);

        viewModel.Expand();
        EBookBookmarkSearchHitViewModel currentPublished =
            await PublishSingleAsync(viewModel);
        Assert.NotSame(thirdPublished, currentPublished);
        EBookBookmarkSearchLibraryContext currentContext = NoSelection(4);
        Assert.False(viewModel.IsOpenRequestCurrent(
            thirdRequest,
            SingleSelection(hit.AssetId, 3)));
        Assert.Equal(
            EBookBookmarkSearchOpenStartStatus.HitUnavailable,
            viewModel.TryBeginOpen(
                thirdPublished,
                currentContext,
                TestContext.Current.CancellationToken).Status);
        EBookBookmarkSearchOpenStart currentStart = viewModel.TryBeginOpen(
            currentPublished,
            currentContext,
            TestContext.Current.CancellationToken);
        Assert.True(currentStart.Succeeded);
        viewModel.EndOpen(Assert.IsType<EBookBookmarkSearchOpenRequest>(
            currentStart.Request));
    }

    [Fact]
    public async Task Page_cancellation_stops_revalidation_and_rejects_late_failure()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new RecordingSearch(hit)
        {
            ExactHandler = async (_, _, cancellationToken) =>
            {
                started.TrySetResult();
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);
                return null;
            }
        };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        EBookBookmarkSearchHitViewModel published =
            await PublishSingleAsync(viewModel);
        using var pageCancellation = new CancellationTokenSource();
        EBookBookmarkSearchOpenStart start = viewModel.TryBeginOpen(
            published,
            NoSelection(0),
            pageCancellation.Token);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(start.Request);
        Task<bool> validation = viewModel.RevalidateOpenRequestAsync(
            request,
            NoSelection(0),
            CancellationToken.None);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);

        pageCancellation.Cancel();
        Assert.True(request.SearchToken.IsCancellationRequested);
        Assert.False(await validation.WaitAsync(
            TestContext.Current.CancellationToken));
        Assert.False(viewModel.IsOpenRequestCurrent(
            request,
            NoSelection(0)));
        Assert.False(viewModel.TryReportOpenFailed(request));
        viewModel.EndOpen(request);

        using var alreadyCanceled = new CancellationTokenSource();
        alreadyCanceled.Cancel();
        EBookBookmarkSearchOpenStart late = viewModel.TryBeginOpen(
            published,
            NoSelection(0),
            alreadyCanceled.Token);
        Assert.Equal(
            EBookBookmarkSearchOpenStartStatus.Canceled,
            late.Status);
        Assert.Null(late.Request);
    }

    [Fact]
    public async Task Failed_or_empty_search_clears_old_hits_and_invalidates_an_open()
    {
        EBookReaderBookmarkSearchHit hit =
            Hit(Guid.NewGuid(), "Book", "Marker");
        var search = new RecordingSearch(hit) { ExactResult = hit };
        EBookBookmarkSearchViewModel viewModel = CreateExpanded(search);
        EBookBookmarkSearchHitViewModel oldPublished =
            await PublishSingleAsync(viewModel);
        EBookBookmarkSearchOpenStart oldOpen = viewModel.TryBeginOpen(
            oldPublished,
            NoSelection(1),
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest oldRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(oldOpen.Request);

        search.PageHandler = (_, _) => Task.FromException<
            EBookReaderBookmarkSearchPage>(
            new InvalidOperationException("boom"));
        viewModel.Query = "Failure";
        Assert.True(oldRequest.SearchToken.IsCancellationRequested);
        Assert.False(viewModel.IsOpenRequestCurrent(
            oldRequest,
            NoSelection(1)));
        await viewModel.SearchCommand.ExecuteAsync(null);
        Assert.False(viewModel.TryReportOpenFailed(oldRequest));
        viewModel.EndOpen(oldRequest);
        Assert.Empty(viewModel.Results);
        Assert.Equal(
            "The bookmark search did not complete.",
            viewModel.StatusText);
        Assert.False(viewModel.IsPublishedHit(oldPublished));
        Assert.Equal(
            EBookBookmarkSearchOpenStartStatus.HitUnavailable,
            viewModel.TryBeginOpen(
                oldPublished,
                NoSelection(1),
                TestContext.Current.CancellationToken).Status);

        search.PageHandler = (_, _) => Task.FromResult(
            new EBookReaderBookmarkSearchPage(
                [],
                HasPrevious: false,
                HasNext: false,
                HasAvailableBookmarks: true));
        viewModel.Query = "NoSuchBookmark";
        await viewModel.SearchCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.Results);
        Assert.Equal(
            "No available bookmark matches that name.",
            viewModel.StatusText);
    }

    [Fact]
    public async Task Preview_is_unavailable_while_an_open_request_is_active()
    {
        EBookReaderBookmarkSelection selection = Selection(
            "prefix selected suffix",
            "selected");
        EBookReaderBookmarkSearchHit hit = Hit(
            Guid.NewGuid(),
            "EPUB",
            "Marker",
            EBookFormat.Epub,
            selection);
        var preview = new RecordingSelectionPreview();
        var search = new RecordingSearch(hit) { ExactResult = hit };
        EBookBookmarkSearchViewModel viewModel =
            CreateExpanded(search, preview);
        EBookBookmarkSearchHitViewModel published =
            await PublishSingleAsync(viewModel);
        Assert.True(viewModel.CanPreviewSelection(published));

        EBookBookmarkSearchOpenStart start = viewModel.TryBeginOpen(
            published,
            NoSelection(0),
            TestContext.Current.CancellationToken);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(start.Request);
        Assert.False(viewModel.CanPreviewSelection(published));
        await viewModel.ToggleSelectionPreviewAsync(
            published,
            TestContext.Current.CancellationToken);
        Assert.Equal(0, preview.CallCount);
        Assert.False(published.IsSelectionPreviewExpanded);

        viewModel.EndOpen(request);
        Assert.True(viewModel.CanPreviewSelection(published));
        await viewModel.ToggleSelectionPreviewAsync(
            published,
            TestContext.Current.CancellationToken);
        Assert.Equal(1, preview.CallCount);
        Assert.Equal("Selected text", published.SelectionPreviewText);
    }

    private static EBookBookmarkSearchViewModel CreateExpanded(
        RecordingSearch search,
        IEBookReaderBookmarkSelectionPreviewService? preview = null)
    {
        var viewModel = new EBookBookmarkSearchViewModel(
            search,
            preview ?? new UnavailableSelectionPreview(),
            UiStringTestData.FromResources("en-US"));
        viewModel.Expand();
        return viewModel;
    }

    private static async Task<EBookBookmarkSearchHitViewModel>
        PublishSingleAsync(
        EBookBookmarkSearchViewModel viewModel)
    {
        viewModel.Query = "Marker";
        await viewModel.SearchCommand.ExecuteAsync(null);
        return Assert.Single(viewModel.Results);
    }

    private static async Task<CancellationToken> ReachReaderOpenAsync(
        EBookBookmarkSearchViewModel viewModel,
        EBookBookmarkSearchOpenRequest request,
        EBookBookmarkSearchLibraryContext initial,
        EBookBookmarkSearchLibraryContext target)
    {
        Assert.True(await viewModel.RevalidateOpenRequestAsync(
            request,
            initial,
            TestContext.Current.CancellationToken));
        Assert.True(viewModel.TryPrepareTargetSelection(request, initial));
        viewModel.UpdateLibraryContext(target);
        Assert.True(viewModel.TryConfirmTargetSelection(request, target));
        Assert.True(viewModel.TryBeginReaderOpen(
            request,
            target,
            out CancellationToken readerToken));
        Assert.False(readerToken.IsCancellationRequested);
        return readerToken;
    }

    private static EBookBookmarkSearchLibraryContext NoSelection(
        long userSelectionGeneration) =>
        new(0, null, userSelectionGeneration);

    private static EBookBookmarkSearchLibraryContext SingleSelection(
        Guid assetId,
        long userSelectionGeneration) =>
        new(1, assetId, userSelectionGeneration);

    private static EBookReaderBookmarkSearchHit Hit(
        Guid assetId,
        string bookTitle,
        string label,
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
                2,
                10,
                label,
                DateTimeOffset.UnixEpoch)
            {
                Selection = selection
            },
            BookTitleMatch: false,
            BookmarkLabelMatch: true);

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

    private sealed class RecordingSearch : IEBookReaderBookmarkSearch
    {
        private readonly EBookReaderBookmarkSearchHit[] _hits;

        public RecordingSearch(params EBookReaderBookmarkSearchHit[] hits)
        {
            _hits = hits;
        }

        public int PageCallCount { get; private set; }

        public EBookReaderBookmarkSearchHit? ExactResult { get; set; }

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

        public async Task<EBookReaderBookmarkSearchResult> SearchAsync(
            string query,
            CancellationToken cancellationToken)
        {
            EBookReaderBookmarkSearchPage page = await SearchPageAsync(
                new(
                    query,
                    EBookReaderBookmarkSearchDirection.First),
                cancellationToken);
            return new(
                page.Hits,
                page.HasNext,
                page.HasAvailableBookmarks);
        }

        public Task<EBookReaderBookmarkSearchPage> SearchPageAsync(
            EBookReaderBookmarkSearchPageRequest request,
            CancellationToken cancellationToken)
        {
            PageCallCount += 1;
            if (PageHandler is not null)
            {
                return PageHandler(request, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new EBookReaderBookmarkSearchPage(
                _hits,
                HasPrevious: false,
                HasNext: false,
                HasAvailableBookmarks: _hits.Length > 0));
        }

        public Task<EBookReaderBookmarkSearchHit?> FindExactAsync(
            Guid assetId,
            Guid bookmarkId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ExactHandler is not null)
            {
                return ExactHandler(assetId, bookmarkId, cancellationToken);
            }

            return Task.FromResult(
                ExactResult is { } result
                    && result.AssetId == assetId
                    && result.Bookmark.Id == bookmarkId
                    ? result
                    : null);
        }
    }

    private sealed class RecordingSelectionPreview
        : IEBookReaderBookmarkSelectionPreviewService
    {
        public int CallCount { get; private set; }

        public Task<EBookReaderBookmarkSelectionPreview>
            ReadSelectionPreviewAsync(
            EBookReaderBookmarkSearchHit expected,
            CancellationToken cancellationToken)
        {
            _ = expected;
            cancellationToken.ThrowIfCancellationRequested();
            CallCount += 1;
            return Task.FromResult(
                new EBookReaderBookmarkSelectionPreview(
                    "Selected text",
                    IsTruncated: false));
        }
    }

    private sealed class UnavailableSelectionPreview
        : IEBookReaderBookmarkSelectionPreviewService
    {
        public Task<EBookReaderBookmarkSelectionPreview>
            ReadSelectionPreviewAsync(
            EBookReaderBookmarkSearchHit expected,
            CancellationToken cancellationToken)
        {
            _ = expected;
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                "Selection preview must not be requested.");
        }
    }
}
