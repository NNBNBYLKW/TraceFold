using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Search;

public sealed class SearchPageViewModelTests
{
    [Fact]
    public async Task Typing_does_not_search_until_explicit_submission()
    {
        var search = new RecordingSearchService(
            (_, _) => Task.FromResult(Result("needle")));
        var viewModel = new SearchPageViewModel(
            search,
            new NoOpNavigationAdapter(),
            UiStringTestData.Library());

        viewModel.QueryText = "nee";
        viewModel.QueryText = "needle";
        Assert.Equal(0, search.CallCount);

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, search.CallCount);
        Assert.Equal("needle", search.LastText);
        Assert.Equal(
            LibrarySearchScope.Names,
            search.LastRequest!.LibrarySearchScope);
        Assert.Equal("needle", viewModel.SubmittedQueryText);
    }

    [Fact]
    public async Task Music_tag_scope_changes_only_the_next_explicit_submission()
    {
        var search = new RecordingSearchService(
            (text, _) => Task.FromResult(
                Result(
                    text ?? string.Empty,
                    [],
                    UnifiedSearchStatus.Completed,
                    LibrarySearchScope.NamesAndMusicTags)));
        var viewModel = new SearchPageViewModel(
            search,
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = "artist",
            IncludeMusicTags = true
        };

        Assert.Equal(0, search.CallCount);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            viewModel.RequestedLibrarySearchScope);

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, search.CallCount);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            search.LastRequest!.LibrarySearchScope);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            viewModel.Groups.Single(
                group => group.Kind
                    == UnifiedSearchGroupKind.Library)
                .LibrarySearchScope);
        Assert.Contains(
            "音乐标签",
            viewModel.SubmittedLibrarySearchScopeText);
    }

    [Fact]
    public async Task Legacy_search_service_rejects_music_scope_without_querying()
    {
        IUiStringProvider strings = UiStringTestData.Library();
        var search = new LegacySearchService();
        var viewModel = new SearchPageViewModel(
            search,
            new NoOpNavigationAdapter(),
            strings)
        {
            QueryText = "artist",
            IncludeMusicTags = true
        };

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(0, search.CallCount);
        Assert.False(viewModel.HasSearched);
        Assert.Equal(
            strings.Get(UiTextKey.SearchScopedUnsupported),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Legacy_more_navigation_rejects_music_scope_without_opening()
    {
        IUiStringProvider strings = UiStringTestData.Library();
        UnifiedSearchResult result = Result(
            "artist",
            [
                Group(
                    UnifiedSearchGroupKind.Library,
                    UnifiedSearchGroupStatus.Succeeded,
                    [Item(UnifiedSearchGroupKind.Library, "Tag only")],
                    hasMore: true)
            ],
            UnifiedSearchStatus.Completed,
            LibrarySearchScope.NamesAndMusicTags);
        var navigation = new NoOpNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(result)),
            navigation,
            strings)
        {
            QueryText = "artist",
            IncludeMusicTags = true
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchGroupViewModel group = viewModel.Groups.Single(
            candidate => candidate.Kind
                == UnifiedSearchGroupKind.Library);

        await viewModel.OpenMoreAsync(
            group,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, navigation.GroupCallCount);
        Assert.Equal(
            strings.Get(UiTextKey.SearchScopedUnsupported),
            viewModel.StatusMessage);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("\u3000\t")]
    public async Task Blank_query_does_not_call_the_search_service(
        string queryText)
    {
        var search = new RecordingSearchService(
            (_, _) => Task.FromResult(Result("unexpected")));
        var viewModel = new SearchPageViewModel(
            search,
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = queryText
        };

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(0, search.CallCount);
        Assert.False(viewModel.HasSearched);
        Assert.Empty(viewModel.Groups);
    }

    [Fact]
    public async Task Raw_query_is_sent_and_application_returned_text_is_displayed()
    {
        const string raw = "  e\u0301 \t  书 \n";
        const string applicationQuery = "e\u0301 \t  书";
        var search = new RecordingSearchService(
            (_, _) => Task.FromResult(Result(applicationQuery)));
        var viewModel = new SearchPageViewModel(
            search,
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = raw
        };

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(raw, search.LastText);
        Assert.Equal(applicationQuery, viewModel.SubmittedQueryText);
        Assert.Contains(applicationQuery, viewModel.StatusMessage);
    }

    [Fact]
    public async Task More_navigation_uses_the_application_returned_query()
    {
        const string raw = " \t双  空格\u3000标题 ";
        const string applicationQuery = "双  空格\u3000标题";
        UnifiedSearchResult result = Result(
            applicationQuery,
            [
                Group(
                    UnifiedSearchGroupKind.Library,
                    UnifiedSearchGroupStatus.Succeeded,
                    [Item(UnifiedSearchGroupKind.Library, "Manual")],
                    hasMore: true)
            ],
            UnifiedSearchStatus.Completed,
            LibrarySearchScope.NamesAndMusicTags);
        var navigation = new RecordingNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(result)),
            navigation,
            UiStringTestData.Library())
        {
            QueryText = raw
        };
        await viewModel.SubmitAsync(
            raw,
            LibrarySearchScope.NamesAndMusicTags,
            TestContext.Current.CancellationToken);
        SearchGroupViewModel group = viewModel.Groups.Single(
            candidate => candidate.Kind == UnifiedSearchGroupKind.Library);
        viewModel.IncludeMusicTags = false;
        viewModel.QueryText = "unsubmitted next query";

        await viewModel.OpenMoreAsync(
            group,
            TestContext.Current.CancellationToken);

        Assert.Equal(applicationQuery, navigation.LastGroupQuery);
        Assert.Equal(UnifiedSearchGroupKind.Library, navigation.LastGroup);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            navigation.LastGroupLibrarySearchScope);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            group.LibrarySearchScope);
        Assert.Empty(viewModel.StatusMessage);
    }

    [Fact]
    public async Task Library_result_shows_music_title_without_replacing_display_name()
    {
        UnifiedSearchItem item = Item(
            UnifiedSearchGroupKind.Library,
            "Shared Display",
            metadataVersion: 3,
            mediaKind: MediaKind.Audio,
            availability: LibraryAssetAvailability.Available,
            actualFilename: "beta.wav",
            entryKind: LibraryAssetEntryKind.File,
            musicTitle: "Lantern Song");
        UnifiedSearchResult result = Result(
            "Lantern Song",
            [
                Group(
                    UnifiedSearchGroupKind.Library,
                    UnifiedSearchGroupStatus.Succeeded,
                    [item],
                    hasMore: false)
            ],
            UnifiedSearchStatus.Completed,
            LibrarySearchScope.NamesAndMusicTags);
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(result)),
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = "Lantern Song",
            IncludeMusicTags = true
        };

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);

        SearchResultRowViewModel row = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .Single();
        Assert.Equal("Shared Display", row.Title);
        Assert.Equal("实际文件：beta.wav", row.ActualNameText);
        Assert.Equal("歌曲标题：Lantern Song", row.MusicTitleText);
        Assert.Equal(Visibility.Visible, row.MusicTitleVisibility);
        Assert.Contains("歌曲标题：Lantern Song", row.AccessibleName);
    }

    [Fact]
    public async Task Group_states_keep_partial_failures_and_has_more_visible()
    {
        UnifiedSearchItem libraryItem = Item(
            UnifiedSearchGroupKind.Library,
            "Manual",
            metadataVersion: 7,
            mediaKind: MediaKind.Video,
            availability: LibraryAssetAvailability.Available);
        UnifiedSearchResult result = Result(
            "manual",
            [
                Group(
                    UnifiedSearchGroupKind.Library,
                    UnifiedSearchGroupStatus.Succeeded,
                    [libraryItem],
                    hasMore: true),
                Group(
                    UnifiedSearchGroupKind.Inbox,
                    UnifiedSearchGroupStatus.Failed,
                    [],
                    hasMore: null,
                    UnifiedSearchErrorCode.InboxFailed),
                Group(
                    UnifiedSearchGroupKind.Authors,
                    UnifiedSearchGroupStatus.Succeeded,
                    [],
                    hasMore: false),
                Group(
                    UnifiedSearchGroupKind.Series,
                    UnifiedSearchGroupStatus.Succeeded,
                    [],
                    hasMore: false),
                Group(
                    UnifiedSearchGroupKind.Tags,
                    UnifiedSearchGroupStatus.Succeeded,
                    [],
                    hasMore: false)
            ],
            UnifiedSearchStatus.PartiallyFailed);
        IUiStringProvider strings = UiStringTestData.Library();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(result)),
            new NoOpNavigationAdapter(),
            strings)
        {
            QueryText = "manual"
        };

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(5, viewModel.Groups.Count);
        SearchGroupViewModel library = viewModel.Groups.Single(
            group => group.Kind == UnifiedSearchGroupKind.Library);
        Assert.True(library.HasMore);
        Assert.Equal(Visibility.Visible, library.ItemsVisibility);
        Assert.Equal(Visibility.Visible, library.MoreVisibility);
        Assert.Contains("Manual", library.Items[0].Title);

        SearchGroupViewModel inbox = viewModel.Groups.Single(
            group => group.Kind == UnifiedSearchGroupKind.Inbox);
        Assert.Equal(UnifiedSearchGroupStatus.Failed, inbox.Status);
        Assert.Null(inbox.HasMore);
        Assert.Contains(
            UnifiedSearchErrorCode.InboxFailed,
            inbox.StatusText);
        Assert.Equal(Visibility.Collapsed, inbox.ItemsVisibility);
        Assert.Equal(Visibility.Collapsed, inbox.MoreVisibility);
        Assert.Equal(
            strings.Get(UiTextKey.SearchPartiallyFailed),
            viewModel.StatusMessage);
    }

    [Theory]
    [InlineData(UnifiedSearchStatus.PartiallyFailed)]
    [InlineData(UnifiedSearchStatus.Failed)]
    public async Task Retry_preserves_the_failed_request_not_the_new_draft(
        UnifiedSearchStatus failure)
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup) { SelectedPageKey = "search" };
        var navigation = new NoOpNavigationAdapter();
        bool fail = true;
        var search = new RecordingSearchService((_, _) => Task.FromResult(Result(
            "artist",
            fail ? [Group(UnifiedSearchGroupKind.Inbox,
                UnifiedSearchGroupStatus.Failed, [], null, UnifiedSearchErrorCode.InboxFailed)] : [],
            fail ? failure : UnifiedSearchStatus.Completed,
            LibrarySearchScope.NamesAndMusicTags)));
        var page = new SearchPageViewModel(search, navigation, UiStringTestData.Library(), shell);
        var submission = new SearchSubmissionCoordinator(navigation, page, shell);
        Assert.False(page.CanRetry);
        Assert.Equal(Visibility.Collapsed, page.RetryVisibility);
        await submission.SubmitCapturedAsync("  artist  ", LibrarySearchScope.NamesAndMusicTags,
            TestContext.Current.CancellationToken);

        Assert.Equal("artist", page.SubmittedQueryText);
        Assert.True(page.CanRetry);
        Assert.Equal(Visibility.Visible, page.RetryVisibility);
        page.QueryText = "a new draft";
        page.IncludeMusicTags = false;
        fail = false;
        await submission.RetryAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, search.CallCount);
        Assert.Equal(new UnifiedSearchRequest("  artist  ", LibrarySearchScope.NamesAndMusicTags),
            search.LastRequest);
        Assert.Equal("a new draft", page.QueryText);
        Assert.False(page.IncludeMusicTags);
        Assert.False(page.CanRetry);
        Assert.Equal(Visibility.Collapsed, page.RetryVisibility);
        Assert.False(page.IsSearchInProgress);
        await submission.RetryAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, search.CallCount);
    }

    [Fact]
    public async Task Retry_from_exception_cannot_cross_a_host_change_or_revive_an_old_query()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup) { SelectedPageKey = "search" };
        var navigation = new NoOpNavigationAdapter();
        var search = new RecordingSearchService((_, _) => throw new IOException("private detail"));
        var page = new SearchPageViewModel(search, navigation, UiStringTestData.Library(), shell);
        var submission = new SearchSubmissionCoordinator(navigation, page, shell);
        await submission.SubmitCapturedAsync("earlier", TestContext.Current.CancellationToken);
        Assert.Equal("earlier", page.SubmittedQueryText);
        Assert.DoesNotContain("private detail", page.StatusMessage, StringComparison.Ordinal);
        Assert.True(page.CanRetry);

        shell.SelectedPageKey = "activity";
        await submission.RetryAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, search.CallCount);
        shell.SelectedPageKey = "search";
        startup.Publish(new StartupStatus(StartupState.Failed, "down", []));
        startup.Publish(new StartupStatus(StartupState.Ready, "new", []));
        Assert.False(page.CanRetry);
        await submission.RetryAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, search.CallCount);
        page.InvalidateStaleHost();
        Assert.Empty(page.SubmittedQueryText);
        Assert.Equal(Visibility.Collapsed, page.RetryVisibility);

        await submission.SubmitCapturedAsync("current", TestContext.Current.CancellationToken);
        page.InvalidateStaleHost();
        Assert.True(page.CanRetry);
        await submission.SubmitCapturedAsync("  ", TestContext.Current.CancellationToken);
        await submission.RetryAsync(TestContext.Current.CancellationToken);
        Assert.False(page.CanRetry);
        Assert.Equal(2, search.CallCount);
        Assert.Empty(page.Groups);
    }

    [Fact]
    public async Task Superseded_retry_failure_cannot_replace_a_new_success()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup) { SelectedPageKey = "search" };
        var navigation = new NoOpNavigationAdapter();
        var pending = new TaskCompletionSource<UnifiedSearchResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var search = new RecordingSearchService((query, _) => (++calls) switch
        {
            1 => Task.FromResult(Result("old", [], UnifiedSearchStatus.Failed)),
            2 => pending.Task,
            _ => Task.FromResult(Result(query!))
        });
        var page = new SearchPageViewModel(search, navigation, UiStringTestData.Library(), shell);
        var submission = new SearchSubmissionCoordinator(navigation, page, shell);
        await submission.SubmitCapturedAsync("old", TestContext.Current.CancellationToken);
        Task retry = submission.RetryAsync(TestContext.Current.CancellationToken);
        Assert.True(page.IsSearchInProgress);
        Assert.False(page.CanRetry);
        await submission.RetryAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, search.CallCount);

        await submission.SubmitCapturedAsync("new", TestContext.Current.CancellationToken);
        pending.SetException(new IOException("late failure"));
        await retry;
        Assert.Equal("new", page.SubmittedQueryText);
        Assert.False(page.CanRetry);
        Assert.False(page.IsSearchInProgress);
        Assert.Equal(3, search.CallCount);
    }

    [Fact]
    public async Task Superseded_search_cannot_replace_the_latest_result()
    {
        var search = new DeferredSearchService();
        var viewModel = new SearchPageViewModel(
            search,
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = "old"
        };

        Task first = viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        await search.FirstStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        viewModel.QueryText = "new";
        Task second = viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        await search.SecondStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        search.Second.SetResult(Result("new"));
        await second.WaitAsync(TestContext.Current.CancellationToken);
        search.First.SetResult(Result("old"));
        await first.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal("new", viewModel.SubmittedQueryText);
        Assert.Contains(
            "new",
            viewModel.StatusMessage);
        Assert.DoesNotContain(
            "old",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Canceled_search_ignores_a_late_ordinary_failure()
    {
        var search = new DeferredSearchService();
        var viewModel = new SearchPageViewModel(
            search,
            new NoOpNavigationAdapter(),
            UiStringTestData.Library());
        using var cancellation = new CancellationTokenSource();
        string initialStatus = viewModel.StatusMessage;

        Task pending = viewModel.SubmitAsync(
            "old",
            cancellation.Token);
        await search.FirstStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();
        search.First.SetException(
            new InvalidOperationException("late search failure"));
        await pending.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(initialStatus, viewModel.StatusMessage);
        Assert.False(viewModel.HasSearched);
        Assert.Empty(viewModel.Groups);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Result_open_passes_the_stable_application_item_to_navigation()
    {
        UnifiedSearchItem item = Item(
            UnifiedSearchGroupKind.Library,
            "Manual",
            metadataVersion: 3,
            mediaKind: MediaKind.Video);
        UnifiedSearchResult result = Result(
            "manual",
            Group(
                UnifiedSearchGroupKind.Library,
                UnifiedSearchGroupStatus.Succeeded,
                [item],
                hasMore: false));
        var navigation = new RecordingNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(result)),
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "manual"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel row = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .Single();

        await viewModel.OpenResultAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Same(item, navigation.LastItem);
        Assert.Empty(viewModel.StatusMessage);
    }

    [Fact]
    public async Task Same_name_rows_show_actual_names_and_open_the_selected_identity()
    {
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        UnifiedSearchItem first = new(
            UnifiedSearchGroupKind.Library,
            firstId,
            "Same Horizon",
            MetadataVersion: 3,
            MediaKind: MediaKind.Audio,
            Availability: LibraryAssetAvailability.Available,
            ActualFilename: @"C:\private\first.flac",
            EntryKind: LibraryAssetEntryKind.File);
        UnifiedSearchItem second = new(
            UnifiedSearchGroupKind.Library,
            secondId,
            "Same Horizon",
            MetadataVersion: 4,
            MediaKind: MediaKind.Audio,
            Availability: LibraryAssetAvailability.Available,
            ActualFilename: @"C:\private\second.flac",
            EntryKind: LibraryAssetEntryKind.File);
        var navigation = new RecordingNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "same horizon",
                    Group(
                        UnifiedSearchGroupKind.Library,
                        UnifiedSearchGroupStatus.Succeeded,
                        [first, second],
                        hasMore: false)))),
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "same horizon"
        };

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel[] rows = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .ToArray();

        Assert.Equal("实际文件：first.flac", rows[0].ActualNameText);
        Assert.Equal("实际文件：second.flac", rows[1].ActualNameText);
        Assert.DoesNotContain("private", rows[1].ActualNameText);
        Assert.Contains("音频", rows[1].Detail);
        Assert.Contains("可用", rows[1].Detail);
        Assert.Contains("在正式文件库中定位", rows[1].ActionText);
        Assert.Contains("second.flac", rows[1].AccessibleName);

        await viewModel.OpenResultAsync(
            rows[1],
            TestContext.Current.CancellationToken);

        Assert.Equal(1, navigation.ResultCallCount);
        Assert.Equal(secondId, navigation.LastItem!.Id);
        Assert.NotEqual(firstId, navigation.LastItem.Id);
    }

    [Fact]
    public async Task Inbox_and_software_rows_distinguish_names_kinds_and_states()
    {
        UnifiedSearchItem inbox = new(
            UnifiedSearchGroupKind.Inbox,
            Guid.NewGuid(),
            "Same Horizon",
            MetadataVersion: 1,
            MediaKind: MediaKind.Video,
            InboxState: InboxItemState.ReadyToTag,
            ActualFilename: "clip-with-original-name.mp4");
        UnifiedSearchItem software = new(
            UnifiedSearchGroupKind.Library,
            Guid.NewGuid(),
            "Same Horizon",
            MetadataVersion: 2,
            MediaKind: MediaKind.Software,
            Availability: LibraryAssetAvailability.Available,
            ActualFilename: @"C:\private\Tool Package",
            EntryKind: LibraryAssetEntryKind.SoftwarePackage);
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "same horizon",
                    Group(
                        UnifiedSearchGroupKind.Library,
                        UnifiedSearchGroupStatus.Succeeded,
                        [software],
                        hasMore: false),
                    Group(
                        UnifiedSearchGroupKind.Inbox,
                        UnifiedSearchGroupStatus.Succeeded,
                        [inbox],
                        hasMore: false)))),
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = "same horizon"
        };

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel inboxRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Inbox)
            .Items
            .Single();
        SearchResultRowViewModel softwareRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .Single();

        Assert.Equal(
            "实际名称：clip-with-original-name.mp4",
            inboxRow.ActualNameText);
        Assert.Contains("视频", inboxRow.Detail);
        Assert.Contains("待入库", inboxRow.ActionText);
        Assert.Equal(
            "软件包：Tool Package",
            softwareRow.ActualNameText);
        Assert.DoesNotContain("实际文件", softwareRow.ActualNameText);
        Assert.Contains("软件", softwareRow.Detail);
    }

    [Fact]
    public async Task Taxonomy_rows_have_no_actual_file_claim_and_unknown_library_kind_stays_neutral()
    {
        UnifiedSearchItem author = new(
            UnifiedSearchGroupKind.Authors,
            Guid.NewGuid(),
            "Same Horizon",
            MetadataVersion: 1,
            TaxonomyKind: TaxonomyKind.Author,
            ReferenceCount: 4);
        UnifiedSearchItem unknownEntry = new(
            UnifiedSearchGroupKind.Library,
            Guid.NewGuid(),
            "Same Horizon",
            MetadataVersion: 2,
            MediaKind: MediaKind.Image,
            Availability: LibraryAssetAvailability.Available,
            ActualFilename: "same.bin",
            EntryKind: null);
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "same horizon",
                    Group(
                        UnifiedSearchGroupKind.Library,
                        UnifiedSearchGroupStatus.Succeeded,
                        [unknownEntry],
                        hasMore: false),
                    Group(
                        UnifiedSearchGroupKind.Authors,
                        UnifiedSearchGroupStatus.Succeeded,
                        [author],
                        hasMore: false)))),
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = "same horizon"
        };

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel authorRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Authors)
            .Items
            .Single();
        SearchResultRowViewModel libraryRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .Single();

        Assert.Equal(string.Empty, authorRow.ActualNameText);
        Assert.Equal(
            Visibility.Collapsed,
            authorRow.ActualNameVisibility);
        Assert.DoesNotContain("未记录实际名称", authorRow.AccessibleName);
        Assert.DoesNotContain("实际文件", authorRow.AccessibleName);
        Assert.Equal(
            "实际名称：same.bin",
            libraryRow.ActualNameText);
        Assert.DoesNotContain("实际文件", libraryRow.ActualNameText);
    }

    [Fact]
    public async Task Taxonomy_rows_expose_exact_linked_file_action_without_changing_row_click()
    {
        Guid firstAuthorId = Guid.NewGuid();
        Guid secondAuthorId = Guid.NewGuid();
        Guid seriesId = Guid.NewGuid();
        Guid tagId = Guid.NewGuid();
        UnifiedSearchItem firstAuthor = new(
            UnifiedSearchGroupKind.Authors,
            firstAuthorId,
            "Same Horizon",
            MetadataVersion: 1,
            TaxonomyKind: TaxonomyKind.Author,
            ReferenceCount: 4);
        UnifiedSearchItem secondAuthor = new(
            UnifiedSearchGroupKind.Authors,
            secondAuthorId,
            "Same Horizon",
            MetadataVersion: 1,
            TaxonomyKind: TaxonomyKind.Author,
            ReferenceCount: 2);
        UnifiedSearchItem series = new(
            UnifiedSearchGroupKind.Series,
            seriesId,
            "Same Horizon",
            MetadataVersion: 1,
            TaxonomyKind: TaxonomyKind.Series,
            ReferenceCount: 1);
        UnifiedSearchItem tag = new(
            UnifiedSearchGroupKind.Tags,
            tagId,
            "Same Horizon",
            MetadataVersion: 1,
            TaxonomyKind: TaxonomyKind.Tag,
            ReferenceCount: 1);
        UnifiedSearchItem library = new(
            UnifiedSearchGroupKind.Library,
            Guid.NewGuid(),
            "Same Horizon",
            MetadataVersion: 1,
            MediaKind: MediaKind.Image,
            Availability: LibraryAssetAvailability.Available,
            ActualFilename: "same.png",
            EntryKind: LibraryAssetEntryKind.File);
        var navigation = new RecordingNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "same horizon",
                    Group(
                        UnifiedSearchGroupKind.Authors,
                        UnifiedSearchGroupStatus.Succeeded,
                        [firstAuthor, secondAuthor],
                        hasMore: false),
                    Group(
                        UnifiedSearchGroupKind.Series,
                        UnifiedSearchGroupStatus.Succeeded,
                        [series],
                        hasMore: false),
                    Group(
                        UnifiedSearchGroupKind.Tags,
                        UnifiedSearchGroupStatus.Succeeded,
                        [tag],
                        hasMore: false),
                    Group(
                        UnifiedSearchGroupKind.Library,
                        UnifiedSearchGroupStatus.Succeeded,
                        [library],
                        hasMore: false)))),
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "same horizon"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel[] authorRows = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Authors)
            .Items
            .ToArray();
        SearchResultRowViewModel seriesRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Series)
            .Items
            .Single();
        SearchResultRowViewModel tagRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Tags)
            .Items
            .Single();
        SearchResultRowViewModel libraryRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .Single();

        Assert.Equal(
            Visibility.Visible,
            authorRows[0].RelatedFilesVisibility);
        Assert.Equal(
            "查看关联文件",
            authorRows[0].RelatedFilesActionText);
        Assert.Contains("作者", authorRows[0].RelatedFilesAccessibleName);
        Assert.Contains(
            "Same Horizon",
            authorRows[0].RelatedFilesAccessibleName);
        Assert.Equal("操作：在词表中定位", authorRows[0].ActionText);
        Assert.Equal(
            Visibility.Visible,
            seriesRow.RelatedFilesVisibility);
        Assert.Equal(
            Visibility.Visible,
            tagRow.RelatedFilesVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            libraryRow.RelatedFilesVisibility);

        await viewModel.OpenResultAsync(
            authorRows[0],
            TestContext.Current.CancellationToken);
        Assert.Equal(1, navigation.ResultCallCount);
        Assert.Same(firstAuthor, navigation.LastItem);
        Assert.Equal(0, navigation.RelatedFilesCallCount);

        await viewModel.OpenRelatedFilesAsync(
            authorRows[1],
            TestContext.Current.CancellationToken);
        Assert.Equal(TaxonomyKind.Author, navigation.LastTaxonomyKind);
        Assert.Equal(secondAuthorId, navigation.LastTaxonomyId);
        Assert.Equal("Same Horizon", navigation.LastTaxonomyDisplayName);
        await viewModel.OpenRelatedFilesAsync(
            seriesRow,
            TestContext.Current.CancellationToken);
        Assert.Equal(TaxonomyKind.Series, navigation.LastTaxonomyKind);
        Assert.Equal(seriesId, navigation.LastTaxonomyId);
        await viewModel.OpenRelatedFilesAsync(
            tagRow,
            TestContext.Current.CancellationToken);
        Assert.Equal(TaxonomyKind.Tag, navigation.LastTaxonomyKind);
        Assert.Equal(tagId, navigation.LastTaxonomyId);
        Assert.Equal(3, navigation.RelatedFilesCallCount);
    }

    [Fact]
    public async Task Mismatched_or_superseded_taxonomy_rows_cannot_open_linked_files()
    {
        var navigation = new RecordingNavigationAdapter();
        UnifiedSearchItem mismatched = new(
            UnifiedSearchGroupKind.Authors,
            Guid.NewGuid(),
            "Same Horizon",
            MetadataVersion: 1,
            TaxonomyKind: TaxonomyKind.Tag,
            ReferenceCount: 1);
        UnifiedSearchItem valid = new(
            UnifiedSearchGroupKind.Series,
            Guid.NewGuid(),
            "Same Horizon",
            MetadataVersion: 1,
            TaxonomyKind: TaxonomyKind.Series,
            ReferenceCount: 1);
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "same horizon",
                    Group(
                        UnifiedSearchGroupKind.Authors,
                        UnifiedSearchGroupStatus.Succeeded,
                        [mismatched],
                        hasMore: false),
                    Group(
                        UnifiedSearchGroupKind.Series,
                        UnifiedSearchGroupStatus.Succeeded,
                        [valid],
                        hasMore: false)))),
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "same horizon"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel mismatchedRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Authors)
            .Items
            .Single();
        SearchResultRowViewModel oldValidRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Series)
            .Items
            .Single();

        Assert.Equal(
            Visibility.Collapsed,
            mismatchedRow.RelatedFilesVisibility);
        await viewModel.OpenRelatedFilesAsync(
            mismatchedRow,
            TestContext.Current.CancellationToken);
        Assert.Equal(0, navigation.RelatedFilesCallCount);

        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.OpenRelatedFilesAsync(
            oldValidRow,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, navigation.RelatedFilesCallCount);
    }

    [Fact]
    public async Task Host_change_and_cancelled_related_files_open_are_ignored()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup);
        var navigation = new IgnoringCancellationNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "same horizon",
                    Group(
                        UnifiedSearchGroupKind.Authors,
                        UnifiedSearchGroupStatus.Succeeded,
                        [Item(
                            UnifiedSearchGroupKind.Authors,
                            "Same Horizon",
                            taxonomyKind: TaxonomyKind.Author)],
                        hasMore: false)))),
            navigation,
            UiStringTestData.Library(),
            shell)
        {
            QueryText = "same horizon"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel row = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Authors)
            .Items
            .Single();
        string statusBefore = viewModel.StatusMessage;
        using var cancellation = new CancellationTokenSource();

        Task opening = viewModel.OpenRelatedFilesAsync(
            row,
            cancellation.Token);
        await navigation.RelatedStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();
        navigation.RelatedRelease.SetResult(
            new SearchNavigationResult(SearchNavigationOutcome.Opened));
        await opening.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, navigation.RelatedFilesCallCount);
        Assert.Equal(statusBefore, viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);

        startup.Publish(new StartupStatus(
            StartupState.Failed,
            "host changed",
            []));
        await viewModel.OpenRelatedFilesAsync(
            row,
            TestContext.Current.CancellationToken);
        Assert.Equal(1, navigation.RelatedFilesCallCount);
    }

    [Fact]
    public async Task Cross_group_rows_with_the_same_id_keep_group_and_directory_identity()
    {
        Guid sharedId = Guid.NewGuid();
        UnifiedSearchItem library = new(
            UnifiedSearchGroupKind.Library,
            sharedId,
            "Same Horizon",
            MetadataVersion: 1,
            MediaKind: MediaKind.Comic,
            Availability: LibraryAssetAvailability.Available,
            ActualFilename: @"C:\private\pages",
            EntryKind: LibraryAssetEntryKind.ImageDirectory);
        UnifiedSearchItem inbox = new(
            UnifiedSearchGroupKind.Inbox,
            sharedId,
            "Same Horizon",
            MetadataVersion: 2,
            MediaKind: MediaKind.Comic,
            InboxState: InboxItemState.ReadyToTag,
            ActualFilename: "pages.cbz");
        var navigation = new RecordingNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "same horizon",
                    Group(
                        UnifiedSearchGroupKind.Library,
                        UnifiedSearchGroupStatus.Succeeded,
                        [library],
                        hasMore: false),
                    Group(
                        UnifiedSearchGroupKind.Inbox,
                        UnifiedSearchGroupStatus.Succeeded,
                        [inbox],
                        hasMore: false)))),
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "same horizon"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel libraryRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .Single();
        SearchResultRowViewModel inboxRow = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Inbox)
            .Items
            .Single();

        Assert.Equal("实际目录：pages", libraryRow.ActualNameText);
        Assert.Equal("实际名称：pages.cbz", inboxRow.ActualNameText);

        await viewModel.OpenResultAsync(
            inboxRow,
            TestContext.Current.CancellationToken);
        Assert.Equal(UnifiedSearchGroupKind.Inbox, navigation.LastItem!.Group);
        Assert.Equal(sharedId, navigation.LastItem.Id);

        await viewModel.OpenResultAsync(
            libraryRow,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            UnifiedSearchGroupKind.Library,
            navigation.LastItem!.Group);
        Assert.Equal(sharedId, navigation.LastItem.Id);
    }

    [Fact]
    public async Task Old_equal_looking_row_and_group_cannot_start_navigation()
    {
        Guid itemId = Guid.NewGuid();
        UnifiedSearchResult result = Result(
            "manual",
            Group(
                UnifiedSearchGroupKind.Library,
                UnifiedSearchGroupStatus.Succeeded,
                [
                    new UnifiedSearchItem(
                        UnifiedSearchGroupKind.Library,
                        itemId,
                        "Manual",
                        1,
                        MediaKind.Image,
                        LibraryAssetAvailability.Available,
                        ActualFilename: "manual.png",
                        EntryKind: LibraryAssetEntryKind.File)
                ],
                hasMore: true));
        var search = new DeferredSearchService();
        var navigation = new RecordingNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            search,
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "manual"
        };

        Task firstSubmission = viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        await search.FirstStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        search.First.SetResult(result);
        await firstSubmission.WaitAsync(
            TestContext.Current.CancellationToken);
        SearchGroupViewModel oldGroup = viewModel.Groups.Single(
            group => group.Kind == UnifiedSearchGroupKind.Library);
        SearchResultRowViewModel oldRow = oldGroup.Items.Single();

        Task secondSubmission = viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        await search.SecondStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        string statusDuringSecondSearch = viewModel.StatusMessage;

        await viewModel.OpenResultAsync(
            oldRow,
            TestContext.Current.CancellationToken);
        await viewModel.OpenMoreAsync(
            oldGroup,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, navigation.ResultCallCount);
        Assert.Equal(0, navigation.GroupCallCount);
        Assert.False(search.SecondToken!.Value.IsCancellationRequested);
        Assert.Equal(statusDuringSecondSearch, viewModel.StatusMessage);

        search.Second.SetResult(result);
        await secondSubmission.WaitAsync(
            TestContext.Current.CancellationToken);
        SearchGroupViewModel currentGroup = viewModel.Groups.Single(
            group => group.Kind == UnifiedSearchGroupKind.Library);
        SearchResultRowViewModel currentRow = currentGroup.Items.Single();

        Assert.NotSame(oldGroup, currentGroup);
        Assert.NotSame(oldRow, currentRow);
        Assert.Equal(oldRow.Item, currentRow.Item);

        await viewModel.OpenResultAsync(
            currentRow,
            TestContext.Current.CancellationToken);
        await viewModel.OpenMoreAsync(
            currentGroup,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, navigation.ResultCallCount);
        Assert.Equal(1, navigation.GroupCallCount);
        Assert.Equal(itemId, navigation.LastItem!.Id);
    }

    [Fact]
    public async Task Changed_host_generation_rejects_an_otherwise_current_row()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        var shell = new ShellViewModel(startup);
        var navigation = new RecordingNavigationAdapter();
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "manual",
                    Group(
                        UnifiedSearchGroupKind.Library,
                        UnifiedSearchGroupStatus.Succeeded,
                        [Item(UnifiedSearchGroupKind.Library, "Manual")],
                        hasMore: false)))),
            navigation,
            UiStringTestData.Library(),
            shell)
        {
            QueryText = "manual"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel row = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .Single();
        string currentStatus = viewModel.StatusMessage;

        startup.Publish(new StartupStatus(
            StartupState.Failed,
            "host changed",
            []));
        await viewModel.OpenResultAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, navigation.ResultCallCount);
        Assert.Equal(currentStatus, viewModel.StatusMessage);
    }

    [Fact]
    public async Task Canceled_result_and_more_ignore_late_success_without_status_changes()
    {
        var navigation = new IgnoringCancellationNavigationAdapter();
        var viewModel = await CreateCurrentSearchAsync(navigation);
        SearchGroupViewModel group = viewModel.Groups.Single(
            candidate => candidate.Kind == UnifiedSearchGroupKind.Library);
        SearchResultRowViewModel row = group.Items.Single();
        string statusBefore = viewModel.StatusMessage;

        using var resultCancellation = new CancellationTokenSource();
        Task resultOpen = viewModel.OpenResultAsync(
            row,
            resultCancellation.Token);
        await navigation.ResultStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        resultCancellation.Cancel();
        navigation.ResultRelease.SetResult(
            new SearchNavigationResult(SearchNavigationOutcome.Opened));
        await resultOpen.WaitAsync(TestContext.Current.CancellationToken);

        using var groupCancellation = new CancellationTokenSource();
        Task groupOpen = viewModel.OpenMoreAsync(
            group,
            groupCancellation.Token);
        await navigation.GroupStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        groupCancellation.Cancel();
        navigation.GroupRelease.SetResult(
            new SearchNavigationResult(SearchNavigationOutcome.Opened));
        await groupOpen.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(statusBefore, viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
        Assert.Equal(1, navigation.ResultCallCount);
        Assert.Equal(1, navigation.GroupCallCount);
    }

    [Fact]
    public async Task Canceled_result_and_more_ignore_late_ordinary_failures()
    {
        var navigation = new IgnoringCancellationNavigationAdapter
        {
            ThrowResult = true,
            ThrowGroup = true
        };
        var viewModel = await CreateCurrentSearchAsync(navigation);
        SearchGroupViewModel group = viewModel.Groups.Single(
            candidate => candidate.Kind == UnifiedSearchGroupKind.Library);
        SearchResultRowViewModel row = group.Items.Single();
        string statusBefore = viewModel.StatusMessage;

        using var resultCancellation = new CancellationTokenSource();
        Task resultOpen = viewModel.OpenResultAsync(
            row,
            resultCancellation.Token);
        await navigation.ResultStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        resultCancellation.Cancel();
        navigation.ResultRelease.SetResult(
            new SearchNavigationResult(SearchNavigationOutcome.Opened));
        await resultOpen.WaitAsync(TestContext.Current.CancellationToken);

        using var groupCancellation = new CancellationTokenSource();
        Task groupOpen = viewModel.OpenMoreAsync(
            group,
            groupCancellation.Token);
        await navigation.GroupStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        groupCancellation.Cancel();
        navigation.GroupRelease.SetResult(
            new SearchNavigationResult(SearchNavigationOutcome.Opened));
        await groupOpen.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(statusBefore, viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    private static async Task<SearchPageViewModel> CreateCurrentSearchAsync(
        ISearchNavigationAdapter navigation)
    {
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "manual",
                    Group(
                        UnifiedSearchGroupKind.Library,
                        UnifiedSearchGroupStatus.Succeeded,
                        [Item(UnifiedSearchGroupKind.Library, "Manual")],
                        hasMore: true)))),
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "manual"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        return viewModel;
    }

    [Fact]
    public async Task Startup_incomplete_state_clears_old_results_and_explains_the_block()
    {
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result("old"))),
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = "old"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.HasSearched);
        Assert.Equal(5, viewModel.Groups.Count);

        viewModel.ReportStartupUnavailable();

        Assert.False(viewModel.HasSearched);
        Assert.Empty(viewModel.Groups);
        Assert.Empty(viewModel.SubmittedQueryText);
        Assert.Contains("准备完成", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Startup_incomplete_state_cannot_be_overwritten_by_an_old_search()
    {
        var search = new DeferredSearchService();
        var viewModel = new SearchPageViewModel(
            search,
            new NoOpNavigationAdapter(),
            UiStringTestData.Library())
        {
            QueryText = "old"
        };
        Task pending = viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        await search.FirstStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        viewModel.ReportStartupUnavailable();
        search.First.SetResult(Result("old"));
        await pending.WaitAsync(TestContext.Current.CancellationToken);

        Assert.False(viewModel.HasSearched);
        Assert.Empty(viewModel.Groups);
        Assert.Contains("准备完成", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Metadata_flush_navigation_failure_remains_visible()
    {
        var navigation = new RecordingNavigationAdapter
        {
            Result = new SearchNavigationResult(
                SearchNavigationOutcome.Failed,
                "desktop.search.metadata_flush_failed")
        };
        var viewModel = new SearchPageViewModel(
            new RecordingSearchService(
                (_, _) => Task.FromResult(Result(
                    "manual",
                    Group(
                        UnifiedSearchGroupKind.Library,
                        UnifiedSearchGroupStatus.Succeeded,
                        [Item(UnifiedSearchGroupKind.Library, "Manual")],
                        hasMore: false)))),
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "manual"
        };
        await viewModel.SubmitAsync(
            TestContext.Current.CancellationToken);
        SearchResultRowViewModel row = viewModel.Groups
            .Single(group => group.Kind == UnifiedSearchGroupKind.Library)
            .Items
            .Single();

        await viewModel.OpenResultAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Contains("未保存", viewModel.StatusMessage);
    }

    private static UnifiedSearchItem Item(
        UnifiedSearchGroupKind group,
        string name,
        long? metadataVersion = null,
        MediaKind? mediaKind = null,
        LibraryAssetAvailability? availability = null,
        InboxItemState? inboxState = null,
        TaxonomyKind? taxonomyKind = null,
        int? referenceCount = null,
        string? actualFilename = null,
        LibraryAssetEntryKind? entryKind = null,
        string? musicTitle = null) =>
        new(
            group,
            Guid.NewGuid(),
            name,
            metadataVersion,
            mediaKind,
            availability,
            inboxState,
            taxonomyKind,
            actualFilename,
            referenceCount,
            entryKind,
            musicTitle);

    private static UnifiedSearchGroupResult Group(
        UnifiedSearchGroupKind kind,
        UnifiedSearchGroupStatus status,
        IReadOnlyList<UnifiedSearchItem> items,
        bool? hasMore,
        string? errorCode = null) =>
        new(kind, status, items, hasMore, errorCode);

    private static UnifiedSearchResult Result(
        string query,
        params UnifiedSearchGroupResult[] supplied) =>
        Result(query, supplied, UnifiedSearchStatus.Completed);

    private static UnifiedSearchResult Result(
        string query,
        IReadOnlyList<UnifiedSearchGroupResult> supplied,
        UnifiedSearchStatus status,
        LibrarySearchScope librarySearchScope =
            LibrarySearchScope.Names)
    {
        UnifiedSearchGroupResult[] groups = Enum
            .GetValues<UnifiedSearchGroupKind>()
            .Select(kind => supplied.FirstOrDefault(group => group.Kind == kind)
                ?? Group(
                    kind,
                    UnifiedSearchGroupStatus.Succeeded,
                    [],
                    hasMore: false))
            .ToArray();
        return new(
            query,
            status,
            groups,
            null,
            librarySearchScope);
    }

    private sealed class RecordingSearchService(
        Func<string?, CancellationToken, Task<UnifiedSearchResult>> handler)
        : IUnifiedSearchScopedService
    {
        public int CallCount { get; private set; }
        public string? LastText { get; private set; }
        public UnifiedSearchRequest? LastRequest { get; private set; }

        public Task<UnifiedSearchResult> SubmitAsync(
            string? text,
            CancellationToken cancellationToken) =>
            SubmitScopedAsync(
                new UnifiedSearchRequest(text),
                cancellationToken);

        public Task<UnifiedSearchResult> SubmitScopedAsync(
            UnifiedSearchRequest request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            LastText = request.Text;
            return handler(request.Text, cancellationToken);
        }
    }

    private sealed class DeferredSearchService : IUnifiedSearchService
    {
        private int _calls;

        public TaskCompletionSource FirstStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<UnifiedSearchResult> First { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<UnifiedSearchResult> Second { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken? FirstToken { get; private set; }
        public CancellationToken? SecondToken { get; private set; }

        public Task<UnifiedSearchResult> SubmitAsync(
            string? text,
            CancellationToken cancellationToken)
        {
            _ = text;
            if (Interlocked.Increment(ref _calls) == 1)
            {
                FirstToken = cancellationToken;
                return StartedResult(FirstStarted, First);
            }
            SecondToken = cancellationToken;
            return StartedResult(SecondStarted, Second);
        }

        private static Task<UnifiedSearchResult> StartedResult(
            TaskCompletionSource started,
            TaskCompletionSource<UnifiedSearchResult> result)
        {
            started.TrySetResult();
            return result.Task;
        }
    }

    private sealed class NoOpNavigationAdapter : ISearchNavigationAdapter
    {
        public int GroupCallCount { get; private set; }

        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));
        }

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            _ = item;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));
        }

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken)
        {
            _ = query;
            _ = group;
            GroupCallCount++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));
        }

        public Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));
        }

        public Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));
        }
    }

    private sealed class LegacySearchService : IUnifiedSearchService
    {
        public int CallCount { get; private set; }

        public Task<UnifiedSearchResult> SubmitAsync(
            string? text,
            CancellationToken cancellationToken)
        {
            CallCount++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result(text ?? string.Empty));
        }
    }

    private sealed class RecordingNavigationAdapter
        : IScopedSearchNavigationAdapter,
            ITaxonomyLibraryNavigationAdapter
    {
        public int ResultCallCount { get; private set; }
        public int GroupCallCount { get; private set; }
        public int RelatedFilesCallCount { get; private set; }
        public UnifiedSearchItem? LastItem { get; private set; }
        public TaxonomyKind? LastTaxonomyKind { get; private set; }
        public Guid? LastTaxonomyId { get; private set; }
        public string? LastTaxonomyDisplayName { get; private set; }
        public string? LastGroupQuery { get; private set; }
        public UnifiedSearchGroupKind? LastGroup { get; private set; }
        public LibrarySearchScope? LastGroupLibrarySearchScope
        {
            get;
            private set;
        }
        public SearchNavigationResult Result { get; init; } =
            new(SearchNavigationOutcome.Opened);

        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));
        }

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResultCallCount++;
            LastItem = item;
            return Task.FromResult(Result);
        }

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken) =>
            OpenGroupWithLibrarySearchScopeAsync(
                query,
                group,
                LibrarySearchScope.Names,
                cancellationToken);

        public Task<SearchNavigationResult>
            OpenGroupWithLibrarySearchScopeAsync(
            string query,
            UnifiedSearchGroupKind group,
            LibrarySearchScope librarySearchScope,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GroupCallCount++;
            LastGroupQuery = query;
            LastGroup = group;
            LastGroupLibrarySearchScope = librarySearchScope;
            return Task.FromResult(Result);
        }

        public Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result);
        }

        public Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result);
        }

        public Task<SearchNavigationResult> OpenTaxonomyLibraryAsync(
            TaxonomyKind kind,
            Guid termId,
            string displayName,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RelatedFilesCallCount++;
            LastTaxonomyKind = kind;
            LastTaxonomyId = termId;
            LastTaxonomyDisplayName = displayName;
            return Task.FromResult(Result);
        }
    }

    private sealed class IgnoringCancellationNavigationAdapter
        : IScopedSearchNavigationAdapter,
            ITaxonomyLibraryNavigationAdapter
    {
        public bool ThrowResult { get; init; }
        public bool ThrowGroup { get; init; }
        public bool ThrowRelated { get; init; }
        public int ResultCallCount { get; private set; }
        public int GroupCallCount { get; private set; }
        public int RelatedFilesCallCount { get; private set; }
        public TaskCompletionSource ResultStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource GroupStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource RelatedStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SearchNavigationResult> ResultRelease
        {
            get;
        } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SearchNavigationResult> GroupRelease
        {
            get;
        } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SearchNavigationResult> RelatedRelease
        {
            get;
        } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));

        public async Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            _ = item;
            _ = cancellationToken;
            ResultCallCount++;
            ResultStarted.TrySetResult();
            SearchNavigationResult result =
                await ResultRelease.Task.ConfigureAwait(false);
            if (ThrowResult)
                throw new InvalidOperationException("late result failure");
            return result;
        }

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken) =>
            OpenGroupWithLibrarySearchScopeAsync(
                query,
                group,
                LibrarySearchScope.Names,
                cancellationToken);

        public async Task<SearchNavigationResult>
            OpenGroupWithLibrarySearchScopeAsync(
            string query,
            UnifiedSearchGroupKind group,
            LibrarySearchScope librarySearchScope,
            CancellationToken cancellationToken)
        {
            _ = query;
            _ = group;
            _ = librarySearchScope;
            _ = cancellationToken;
            GroupCallCount++;
            GroupStarted.TrySetResult();
            SearchNavigationResult result =
                await GroupRelease.Task.ConfigureAwait(false);
            if (ThrowGroup)
                throw new InvalidOperationException("late group failure");
            return result;
        }

        public Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));

        public Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                new SearchNavigationResult(SearchNavigationOutcome.Opened));

        public async Task<SearchNavigationResult> OpenTaxonomyLibraryAsync(
            TaxonomyKind kind,
            Guid termId,
            string displayName,
            CancellationToken cancellationToken)
        {
            _ = kind;
            _ = termId;
            _ = displayName;
            _ = cancellationToken;
            RelatedFilesCallCount++;
            RelatedStarted.TrySetResult();
            SearchNavigationResult result =
                await RelatedRelease.Task.ConfigureAwait(false);
            if (ThrowRelated)
                throw new InvalidOperationException("late related failure");
            return result;
        }
    }
}
