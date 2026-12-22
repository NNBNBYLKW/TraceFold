using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Search;

public sealed class SearchNavigationAdapterTests
{
    [Fact]
    public async Task Search_page_requires_editor_flush_before_navigation()
    {
        var events = new List<string>();
        var editor = new RecordingEditorRegistry(events);
        var writeGate = new RecordingWriteGate(events);
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var adapter = new SearchNavigationAdapter(
            editor,
            writeGate,
            shell,
            new RecordingTargetSelection(events, "library"));

        SearchNavigationResult result = await adapter.OpenSearchPageAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal("search", shell.SelectedPageKey);
        Assert.Equal(["write.begin", "metadata.flush", "write.dispose"], events);
    }

    [Fact]
    public async Task Retry_uses_the_existing_write_gate_and_keeps_partial_results_if_flush_fails()
    {
        var events = new List<string>();
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup) { SelectedPageKey = "search" };
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events, fail: true),
            new RecordingWriteGate(events), shell,
            new RecordingTargetSelection(events, "library"));
        var search = new RecordingSearchService
        {
            ResultStatus = UnifiedSearchStatus.PartiallyFailed
        };
        var page = new SearchPageViewModel(search, adapter, UiStringTestData.Library(), shell);
        await page.SubmitAsync("prior", TestContext.Current.CancellationToken);
        SearchGroupViewModel original = page.Groups[0];
        var coordinator = new SearchSubmissionCoordinator(adapter, page, shell);
        await coordinator.RetryAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["write.begin", "metadata.flush", "write.dispose"], events);
        Assert.Same(original, page.Groups[0]);
        Assert.True(page.CanRetry);
        Assert.Contains("未保存", page.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(["prior"], search.SubmittedText);
    }

    [Fact]
    public async Task Navigation_exception_when_retrying_is_reported_without_running_another_query()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup) { SelectedPageKey = "search" };
        var navigation = new DeferredNavigationAdapter();
        var search = new RecordingSearchService { ResultStatus = UnifiedSearchStatus.Failed };
        var page = new SearchPageViewModel(search, navigation, UiStringTestData.Library(), shell);
        await page.SubmitAsync("first", TestContext.Current.CancellationToken);
        var coordinator = new SearchSubmissionCoordinator(navigation, page, shell);
        Task retry = coordinator.RetryAsync(TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        navigation.Release.SetException(new IOException("private error"));
        await retry;

        Assert.Equal(["first"], search.SubmittedText);
        Assert.True(page.CanRetry);
        Assert.False(page.IsSearchInProgress);
        Assert.Contains("无法打开", page.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("private error", page.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_blocks_duplicate_clicks_during_navigation_and_stops_on_invalidation()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup) { SelectedPageKey = "search" };
        var navigation = new DeferredNavigationAdapter();
        var search = new RecordingSearchService { ResultStatus = UnifiedSearchStatus.Failed };
        var page = new SearchPageViewModel(search, navigation, UiStringTestData.Library(), shell);
        await page.SubmitAsync("old", TestContext.Current.CancellationToken);
        var coordinator = new SearchSubmissionCoordinator(navigation, page, shell);

        Task retry = coordinator.RetryAsync(TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(page.CanRetry);
        Assert.True(page.IsSearchInProgress);
        await coordinator.RetryAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, navigation.CallCount);

        coordinator.Invalidate();
        navigation.Release.SetResult();
        await retry;
        Assert.False(page.IsSearchInProgress);
        Assert.Equal(["old"], search.SubmittedText);
        Assert.True(page.CanRetry);
    }

    [Fact]
    public async Task Host_rebound_during_flush_does_not_switch_the_new_binding_to_search()
    {
        var events = new List<string>();
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup);
        var editor = new IgnoringCancellationEditorRegistry(events);
        var adapter = new SearchNavigationAdapter(
            editor, new RecordingWriteGate(events), shell,
            new RecordingTargetSelection(events, "library"));
        Task<SearchNavigationResult> navigation = adapter.OpenSearchPageAsync(
            TestContext.Current.CancellationToken);
        await editor.Started.Task.WaitAsync(TestContext.Current.CancellationToken);

        startup.Publish(new StartupStatus(StartupState.Failed, "disconnected", []));
        startup.Publish(new StartupStatus(StartupState.Ready, "reconnected", []));
        editor.Release.SetResult();

        SearchNavigationResult result = await navigation.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(SearchNavigationOutcome.Superseded, result.Outcome);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Equal(["write.begin", "metadata.flush", "write.dispose"], events);
    }

    [Fact]
    public async Task Host_rebound_after_search_navigation_cannot_submit_the_previous_query()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup);
        var navigation = new DeferredNavigationAdapter();
        var search = new RecordingSearchService();
        var page = new SearchPageViewModel(
            search, navigation, UiStringTestData.Library(), shell);
        var coordinator = new SearchSubmissionCoordinator(navigation, page, shell);
        Task first = coordinator.SubmitCapturedAsync(
            "prior-space", LibrarySearchScope.NamesAndMusicTags,
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(TestContext.Current.CancellationToken);

        startup.Publish(new StartupStatus(StartupState.Failed, "disconnected", []));
        startup.Publish(new StartupStatus(StartupState.Ready, "reconnected", []));
        navigation.Release.SetResult();
        await first.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Empty(search.SubmittedText);
        Assert.False(page.HasSearched);
        Assert.Empty(page.Groups);
        Assert.Contains("确认空间", page.StatusMessage, StringComparison.Ordinal);

        await coordinator.SubmitCapturedAsync(
            "new-space", TestContext.Current.CancellationToken);
        Assert.Equal(["new-space"], search.SubmittedText);
        Assert.Equal([LibrarySearchScope.Names], search.SubmittedScopes);
    }

    [Fact]
    public async Task Missing_target_does_not_change_the_selected_page()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            new RecordingTargetSelection(events, pageKey: null));

        SearchNavigationResult result = await adapter.OpenResultAsync(
            Item(UnifiedSearchGroupKind.Library),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            SearchNavigationOutcome.TargetMissing,
            result.Outcome);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Equal(
            ["write.begin", "metadata.flush", "target.open", "write.dispose"],
            events);
    }

    [Fact]
    public async Task Taxonomy_library_navigation_validates_exact_kind_and_id_after_flush()
    {
        foreach (TaxonomyKind kind in new[]
                 {
                     TaxonomyKind.Author,
                     TaxonomyKind.Series,
                     TaxonomyKind.Tag
                 })
        {
            Guid termId = Guid.NewGuid();
            var events = new List<string>();
            var shell = new ShellViewModel(new FakeStartupCoordinator());
            var target = new RecordingTargetSelection(events, "library");
            var lookup = new RecordingTaxonomyLookup(
                events,
                new TaxonomyReferenceValidationResult(
                    kind,
                    termId,
                    true,
                    null));
            var adapter = new SearchNavigationAdapter(
                new RecordingEditorRegistry(events),
                new RecordingWriteGate(events),
                shell,
                target,
                taxonomyLookup: lookup);

            SearchNavigationResult result =
                await adapter.OpenTaxonomyLibraryAsync(
                    kind,
                    termId,
                    "Same Name",
                    TestContext.Current.CancellationToken);

            Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
            Assert.Equal("library", shell.SelectedPageKey);
            Assert.Equal(kind, lookup.LastKind);
            Assert.Equal(termId, lookup.LastId);
            Assert.Equal(kind, target.LastTaxonomyKind);
            Assert.Equal(termId, target.LastTaxonomyId);
            Assert.Equal("Same Name", target.LastTaxonomyDisplayName);
            Assert.True(target.LastTaxonomyNavigationCurrent);
            Assert.Equal(
                [
                    "write.begin",
                    "metadata.flush",
                    "taxonomy.validate",
                    "taxonomy-library.open",
                    "write.dispose"
                ],
                events);
        }
    }

    [Theory]
    [InlineData("metadata.taxonomy_missing")]
    [InlineData("metadata.taxonomy_kind_mismatch")]
    public async Task Taxonomy_library_navigation_rejects_unavailable_identity(
        string validationError)
    {
        Guid termId = Guid.NewGuid();
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "inbox";
        var target = new RecordingTargetSelection(events, "library");
        var lookup = new RecordingTaxonomyLookup(
            events,
            new TaxonomyReferenceValidationResult(
                TaxonomyKind.Author,
                termId,
                false,
                validationError));
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target,
            taxonomyLookup: lookup);

        SearchNavigationResult result =
            await adapter.OpenTaxonomyLibraryAsync(
                TaxonomyKind.Author,
                termId,
                "Same Name",
                TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.TargetMissing, result.Outcome);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Null(target.LastTaxonomyId);
        Assert.DoesNotContain("taxonomy-library.open", events);
    }

    [Fact]
    public async Task Invalid_taxonomy_identity_never_opens_library_or_writes_metadata()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "inbox";
        var target = new RecordingTargetSelection(events, "library");
        var lookup = new RecordingTaxonomyLookup(events);
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target,
            taxonomyLookup: lookup);

        SearchNavigationResult empty =
            await adapter.OpenTaxonomyLibraryAsync(
                TaxonomyKind.Author,
                Guid.Empty,
                "Same Name",
                TestContext.Current.CancellationToken);
        SearchNavigationResult unknownKind =
            await adapter.OpenTaxonomyLibraryAsync(
                (TaxonomyKind)99,
                Guid.NewGuid(),
                "Same Name",
                TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.TargetMissing, empty.Outcome);
        Assert.Equal(SearchNavigationOutcome.TargetMissing, unknownKind.Outcome);
        Assert.Empty(events);
        Assert.Equal("inbox", shell.SelectedPageKey);
    }

    [Fact]
    public async Task Superseded_taxonomy_validation_cannot_open_library()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "inbox";
        var target = new RecordingTargetSelection(events, "library");
        var lookup = new DeferredTaxonomyLookup();
        Guid termId = lookup.TermId;
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target,
            taxonomyLookup: lookup);

        Task<SearchNavigationResult> navigation =
            adapter.OpenTaxonomyLibraryAsync(
                TaxonomyKind.Series,
                termId,
                "Same Name",
                TestContext.Current.CancellationToken);
        await lookup.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        _ = shell.BeginPageNavigation();
        lookup.Release.TrySetResult(
        [
            new TaxonomyReferenceValidationResult(
                TaxonomyKind.Series,
                termId,
                true,
                null)
        ]);
        SearchNavigationResult result = await navigation.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Superseded, result.Outcome);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Null(target.LastTaxonomyId);
        Assert.DoesNotContain("taxonomy-library.open", events);
    }

    [Fact]
    public async Task Library_asset_navigation_returns_the_committed_selection_generations()
    {
        Guid assetId = Guid.NewGuid();
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var target = new RecordingTargetSelection(events, "library");
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target);

        SearchNavigationResult result =
            await adapter.OpenLibraryAssetAsync(
                assetId,
                TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal(assetId, target.LastLibraryAssetId);
        Assert.Equal(17, result.LibrarySelectionRequestGeneration);
        Assert.Equal(23, result.LibrarySelectionGeneration);
    }

    [Fact]
    public async Task Metadata_flush_failure_stops_navigation()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events, fail: true),
            new RecordingWriteGate(events),
            shell,
            new RecordingTargetSelection(events, "library"));

        SearchNavigationResult result = await adapter.OpenResultAsync(
            Item(UnifiedSearchGroupKind.Library),
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Failed, result.Outcome);
        Assert.Equal(
            "desktop.search.metadata_flush_failed",
            result.ErrorCode);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.DoesNotContain("target.open", events);
        Assert.Equal(["write.begin", "metadata.flush", "write.dispose"], events);
    }

    [Fact]
    public async Task Closing_write_gate_reports_shutdown_without_flushing()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events, reject: true),
            shell,
            new RecordingTargetSelection(events, "library"));

        SearchNavigationResult result = await adapter.OpenResultAsync(
            Item(UnifiedSearchGroupKind.Library),
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.ShuttingDown, result.Outcome);
        Assert.Equal("desktop.search.shutting_down", result.ErrorCode);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.DoesNotContain("metadata.flush", events);
        Assert.DoesNotContain("target.open", events);
    }

    [Fact]
    public async Task Software_import_navigation_validates_the_exact_pair_after_flush()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "activity";
        var target = new RecordingTargetSelection(events, "library");
        var imports = new RecordingSoftwareImportService(
            events,
            validationResult: true);
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target,
            imports);

        SearchNavigationResult result =
            await adapter.OpenSoftwareImportAssetAsync(
                operationId,
                assetId,
                TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal(operationId, imports.LastOperationId);
        Assert.Equal(assetId, imports.LastAssetId);
        Assert.Equal(assetId, target.LastLibraryAssetId);
        Assert.Equal("library", shell.SelectedPageKey);
        Assert.Equal(
            [
                "write.begin",
                "metadata.flush",
                "software-import.validate",
                "library.open",
                "library.presentation",
                "write.dispose"
            ],
            events);
    }

    [Fact]
    public async Task Failed_software_import_revalidation_keeps_activity_rows()
    {
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "activity";
        var target = new RecordingTargetSelection(events, "library");
        var imports = new RecordingSoftwareImportService(
            events,
            validationResult: false);
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target,
            imports);

        SearchNavigationResult result =
            await adapter.OpenSoftwareImportAssetAsync(
                operationId,
                assetId,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SearchNavigationOutcome.TargetMissing,
            result.Outcome);
        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.Null(target.LastLibraryAssetId);
        Assert.DoesNotContain("library.open", events);
    }

    [Fact]
    public async Task Software_import_revalidation_cannot_commit_after_a_newer_navigation()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "activity";
        var target = new RecordingTargetSelection(events, "library");
        var imports = new DeferredSoftwareImportService();
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target,
            imports);

        Task<SearchNavigationResult> navigation =
            adapter.OpenSoftwareImportAssetAsync(
                Guid.NewGuid(),
                Guid.NewGuid(),
                TestContext.Current.CancellationToken);
        await imports.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        _ = shell.BeginPageNavigation();
        imports.Release.TrySetResult(true);

        SearchNavigationResult result =
            await navigation.WaitAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            SearchNavigationOutcome.Superseded,
            result.Outcome);
        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.Null(target.LastLibraryAssetId);
        Assert.DoesNotContain("library.open", events);
    }

    [Fact]
    public async Task Canceled_software_import_revalidation_never_opens_the_library_target()
    {
        var events = new List<string>();
        using var cancellation = new CancellationTokenSource();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "activity";
        var target = new RecordingTargetSelection(events, "library");
        var imports = new DeferredSoftwareImportService();
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new ShutdownWriteGate(events, cancellation.Token),
            shell,
            target,
            imports);

        Task<SearchNavigationResult> navigation =
            adapter.OpenSoftwareImportAssetAsync(
                Guid.NewGuid(),
                Guid.NewGuid(),
                cancellation.Token);
        await imports.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();
        imports.Release.TrySetResult(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => navigation);

        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.Null(target.LastLibraryAssetId);
        Assert.DoesNotContain("library.open", events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Editing_the_exact_lookup_revokes_only_navigation_from_its_result(
        bool fromLookup)
    {
        var token = TestContext.Current.CancellationToken;
        var events = new List<string>();
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup) { SelectedPageKey = "activity" };
        Guid operationId = Guid.NewGuid();
        Guid assetId = Guid.NewGuid();
        var source = RecentRow(operationId, assetId, "One package");
        var imports = new RefreshableSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot([source], false)))
        {
            LookupResult = source
        };
        var target = new RecordingTargetSelection(events, "library");
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target,
            imports);
        var vm = new ActivityPageViewModel(
            new EmptyCurrentActivityService(),
            adapter,
            UiStringTestData.FromResources("en-US"),
            shell,
            softwareImports: imports,
            softwareImportNavigation: adapter);
        vm.ResumeForNavigation();
        await vm.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        vm.SoftwareImportLookupIdText = operationId.ToString("D");
        await vm.LookupSoftwareImportCommand.ExecuteAsync(null);
        var lookup = Assert.Single(vm.SoftwareImportLookupRows);
        var recent = Assert.Single(vm.SoftwareImportRows);
        Assert.NotSame(lookup, recent);
        Assert.Same(lookup.Source, recent.Source);

        Task opening = vm.OpenSoftwareImportInLibraryAsync(
            fromLookup ? lookup : recent, token);
        await imports.ValidationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        vm.SoftwareImportLookupIdText = Guid.NewGuid().ToString("D");
        vm.SoftwareImportLookupIdText = operationId.ToString("D");
        imports.ValidationRelease.SetResult(true);
        await opening.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Empty(vm.SoftwareImportLookupRows);
        Assert.Equal(fromLookup ? "activity" : "library", shell.SelectedPageKey);
        if (fromLookup)
        {
            Assert.Null(target.LastLibraryAssetId);
            Assert.DoesNotContain("library.open", events);
            Assert.DoesNotContain("library.presentation", events);
        }
        else
        {
            Assert.Equal(assetId, target.LastLibraryAssetId);
            Assert.Contains("library.presentation", events);
        }
    }

    [Fact]
    public async Task Refreshing_import_rows_cancels_validation_before_hidden_library_selection()
    {
        var events = new List<string>();
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        var shell = new ShellViewModel(startup)
        {
            SelectedPageKey = "activity"
        };
        Guid firstOperationId = Guid.NewGuid();
        Guid firstAssetId = Guid.NewGuid();
        Guid replacementOperationId = Guid.NewGuid();
        Guid replacementAssetId = Guid.NewGuid();
        var imports = new RefreshableSoftwareImportService(
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                RecentRow(
                    firstOperationId,
                    firstAssetId,
                    "First package")
            ],
            false)),
            Task.FromResult(new RecentSoftwareImportSnapshot(
            [
                RecentRow(
                    replacementOperationId,
                    replacementAssetId,
                    "Replacement package")
            ],
            false)));
        var target = new RecordingTargetSelection(events, "library");
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target,
            imports);
        var viewModel = new ActivityPageViewModel(
            new EmptyCurrentActivityService(),
            adapter,
            UiStringTestData.FromResources("en-US"),
            shell,
            softwareImports: imports,
            softwareImportNavigation: adapter);
        viewModel.ResumeForNavigation();
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        RecentSoftwareImportRowViewModel first =
            Assert.Single(viewModel.SoftwareImportRows);

        Task opening = viewModel.OpenSoftwareImportInLibraryAsync(
            first,
            TestContext.Current.CancellationToken);
        await imports.ValidationStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.RefreshSoftwareImportsCommand.ExecuteAsync(null);
        imports.ValidationRelease.TrySetResult(true);
        await opening.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Null(target.LastLibraryAssetId);
        Assert.DoesNotContain("library.open", events);
        RecentSoftwareImportRowViewModel replacement =
            Assert.Single(viewModel.SoftwareImportRows);
        Assert.Equal(
            replacementOperationId,
            replacement.Source.ImportOperationId);
    }

    [Fact]
    public async Task More_navigation_flushes_then_opens_the_exact_group_query()
    {
        const string query = "双  空格\u3000标题";
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var selection = new RecordingTargetSelection(events, "library");
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            selection);

        SearchNavigationResult result =
            await adapter.OpenGroupWithLibrarySearchScopeAsync(
            query,
            UnifiedSearchGroupKind.Library,
            LibrarySearchScope.NamesAndMusicTags,
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal("library", shell.SelectedPageKey);
        Assert.Equal(query, selection.LastGroupQuery);
        Assert.Equal(UnifiedSearchGroupKind.Library, selection.LastGroup!.Value);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            selection.LastGroupLibrarySearchScope);
        Assert.Equal(
            ["write.begin", "metadata.flush", "group.open", "write.dispose"],
            events);
    }

    [Fact]
    public async Task Canceled_late_flush_does_not_switch_to_search()
    {
        var events = new List<string>();
        var editor = new DeferredEditorRegistry(events);
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var adapter = new SearchNavigationAdapter(
            editor,
            new RecordingWriteGate(events),
            shell,
            new RecordingTargetSelection(events, "library"));
        using var cancellation = new CancellationTokenSource();

        Task<SearchNavigationResult> navigation =
            adapter.OpenSearchPageAsync(cancellation.Token);
        await editor.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => navigation);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.DoesNotContain("target.open", events);
    }

    [Fact]
    public async Task Canceled_target_cannot_switch_after_a_newer_target_starts()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "library";
        var selection = new IgnoringCancellationTargetSelection();
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            selection);
        using var firstCancellation = new CancellationTokenSource();

        Task<SearchNavigationResult> first =
            adapter.OpenResultAsync(
                Item(UnifiedSearchGroupKind.Library),
                firstCancellation.Token);
        await selection.FirstStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        firstCancellation.Cancel();

        Task<SearchNavigationResult> second =
            adapter.OpenResultAsync(
                Item(UnifiedSearchGroupKind.Inbox),
                TestContext.Current.CancellationToken);
        selection.FirstRelease.TrySetResult();
        await selection.SecondStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal("library", shell.SelectedPageKey);
        selection.SecondRelease.TrySetResult();
        SearchNavigationResult secondResult = await second.WaitAsync(
            TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => first);
        Assert.Equal(SearchNavigationOutcome.Opened, secondResult.Outcome);
        Assert.Equal("inbox", shell.SelectedPageKey);
    }

    [Fact]
    public async Task Newer_navigation_that_is_waiting_for_the_gate_supersedes_an_older_target()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "activity";
        var selection = new IgnoringCancellationTargetSelection();
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            selection);

        Task<SearchNavigationResult> first =
            adapter.OpenResultAsync(
                Item(UnifiedSearchGroupKind.Library),
                TestContext.Current.CancellationToken);
        await selection.FirstStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task<SearchNavigationResult> second =
            adapter.OpenResultAsync(
                Item(UnifiedSearchGroupKind.Inbox),
                TestContext.Current.CancellationToken);
        selection.FirstRelease.TrySetResult();

        SearchNavigationResult firstResult = await first.WaitAsync(
            TestContext.Current.CancellationToken);
        await selection.SecondStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(
            SearchNavigationOutcome.Superseded,
            firstResult.Outcome);
        Assert.Equal("activity", shell.SelectedPageKey);

        selection.SecondRelease.TrySetResult();
        SearchNavigationResult secondResult = await second.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(SearchNavigationOutcome.Opened, secondResult.Outcome);
        Assert.Equal("inbox", shell.SelectedPageKey);
    }

    [Fact]
    public async Task Shutdown_token_stops_flush_then_target_commit()
    {
        var events = new List<string>();
        using var shutdown = new CancellationTokenSource();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var editor = new IgnoringCancellationEditorRegistry(events);
        var adapter = new SearchNavigationAdapter(
            editor,
            new ShutdownWriteGate(events, shutdown.Token),
            shell,
            new RecordingTargetSelection(events, "library"));

        Task<SearchNavigationResult> navigation =
            adapter.OpenGroupAsync(
                "query",
                UnifiedSearchGroupKind.Library,
                TestContext.Current.CancellationToken);
        await editor.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        shutdown.Cancel();
        editor.Release.TrySetResult();
        SearchNavigationResult result = await navigation.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.ShuttingDown, result.Outcome);
        Assert.Equal("desktop.search.shutting_down", result.ErrorCode);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.DoesNotContain("group.open", events);
    }

    [Fact]
    public async Task Shutdown_during_target_returns_to_calling_shell_without_switch()
    {
        var events = new List<string>();
        using var shutdown = new CancellationTokenSource();
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "library";
        var selection = new IgnoringCancellationTargetSelection();
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new ShutdownWriteGate(events, shutdown.Token),
            shell,
            selection);

        Task<SearchNavigationResult> navigation =
            adapter.OpenResultAsync(
                Item(UnifiedSearchGroupKind.Inbox),
                TestContext.Current.CancellationToken);
        await selection.FirstStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        shutdown.Cancel();
        selection.FirstRelease.TrySetResult();
        SearchNavigationResult result = await navigation.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.ShuttingDown, result.Outcome);
        Assert.Equal("desktop.search.shutting_down", result.ErrorCode);
        Assert.Equal("library", shell.SelectedPageKey);
    }

    [Fact]
    public async Task Captured_query_survives_delayed_search_page_navigation()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        ShellViewModel shell = new(startup);
        var navigation = new DeferredNavigationAdapter();
        var search = new RecordingSearchService();
        var viewModel = new SearchPageViewModel(
            search,
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "first"
        };
        var coordinator = new SearchSubmissionCoordinator(
            navigation,
            viewModel,
            shell);

        Task submission = coordinator.SubmitCapturedAsync(
            "first",
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.QueryText = "draft-second";
        navigation.Release.TrySetResult();
        await submission.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["first"], search.SubmittedText);
        Assert.Equal(
            [LibrarySearchScope.Names],
            search.SubmittedScopes);
        Assert.Equal("draft-second", viewModel.QueryText);
        Assert.Equal("first", viewModel.SubmittedQueryText);
    }

    [Fact]
    public async Task Captured_music_tag_scope_survives_navigation_and_draft_changes()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        ShellViewModel shell = new(startup);
        var navigation = new DeferredNavigationAdapter();
        var search = new RecordingSearchService();
        var viewModel = new SearchPageViewModel(
            search,
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "artist",
            IncludeMusicTags = true
        };
        var coordinator = new SearchSubmissionCoordinator(
            navigation,
            viewModel,
            shell);

        Task submission = coordinator.SubmitCapturedAsync(
            "artist",
            LibrarySearchScope.NamesAndMusicTags,
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.IncludeMusicTags = false;
        viewModel.QueryText = "another draft";
        navigation.Release.TrySetResult();
        await submission.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["artist"], search.SubmittedText);
        Assert.Equal(
            [LibrarySearchScope.NamesAndMusicTags],
            search.SubmittedScopes);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            viewModel.Groups.Single(
                group => group.Kind
                    == UnifiedSearchGroupKind.Library)
                .LibrarySearchScope);
        Assert.Equal("another draft", viewModel.QueryText);
    }

    [Fact]
    public void Shell_scope_policy_uses_music_tags_only_on_the_search_page()
    {
        Assert.Equal(
            LibrarySearchScope.Names,
            SearchSubmissionCoordinator.ResolveShellLibrarySearchScope(
                "library",
                LibrarySearchScope.NamesAndMusicTags));
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            SearchSubmissionCoordinator.ResolveShellLibrarySearchScope(
                "search",
                LibrarySearchScope.NamesAndMusicTags));
    }

    [Fact]
    public async Task Blank_enter_does_not_flush_switch_or_call_the_backend()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        ShellViewModel shell = new(startup);
        var navigation = new DeferredNavigationAdapter();
        var search = new RecordingSearchService();
        var viewModel = new SearchPageViewModel(
            search,
            navigation,
            UiStringTestData.Library())
        {
            QueryText = "unsubmitted draft"
        };
        var coordinator = new SearchSubmissionCoordinator(
            navigation,
            viewModel,
            shell);

        await coordinator.SubmitCapturedAsync(
            "\u3000\t",
            TestContext.Current.CancellationToken);

        Assert.Equal(0, navigation.CallCount);
        Assert.Empty(search.SubmittedText);
        Assert.Equal("unsubmitted draft", viewModel.QueryText);
        Assert.False(viewModel.HasSearched);
    }

    [Fact]
    public async Task Newer_submission_wins_when_older_navigation_returns_last()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        ShellViewModel shell = new(startup);
        var navigation = new OrderedNavigationAdapter();
        var search = new RecordingSearchService();
        var viewModel = new SearchPageViewModel(
            search,
            navigation,
            UiStringTestData.Library());
        var coordinator = new SearchSubmissionCoordinator(
            navigation,
            viewModel,
            shell);

        Task first = coordinator.SubmitCapturedAsync(
            "first",
            TestContext.Current.CancellationToken);
        await navigation.Call(0).Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task second = coordinator.SubmitCapturedAsync(
            "second",
            TestContext.Current.CancellationToken);
        await navigation.Call(1).Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        navigation.Call(1).Release.TrySetResult();
        await second.WaitAsync(TestContext.Current.CancellationToken);
        navigation.Call(0).Release.TrySetResult();
        await first.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["second"], search.SubmittedText);
        Assert.Equal("second", viewModel.SubmittedQueryText);
    }

    [Fact]
    public async Task User_navigation_invalidates_a_pending_captured_submission()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        ShellViewModel shell = new(startup);
        var navigation = new DeferredNavigationAdapter();
        var search = new RecordingSearchService();
        var viewModel = new SearchPageViewModel(
            search,
            navigation,
            UiStringTestData.Library());
        var coordinator = new SearchSubmissionCoordinator(
            navigation,
            viewModel,
            shell);

        Task pending = coordinator.SubmitCapturedAsync(
            "discarded",
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        coordinator.Invalidate();
        navigation.Release.TrySetResult();
        await pending.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(search.SubmittedText);
        Assert.Empty(viewModel.SubmittedQueryText);
    }

    [Fact]
    public async Task Invalidating_a_pending_menu_search_discards_its_late_result()
    {
        var navigation = new DeferredNavigationAdapter();
        var coordinator = new ShellSearchMenuCoordinator(navigation);

        Task<SearchNavigationResult?> pending =
            coordinator.NavigateAsync(
                TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        coordinator.Invalidate();
        navigation.Release.TrySetResult();

        Assert.Null(await pending.WaitAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(1, navigation.CallCount);
    }

    [Fact]
    public async Task Current_menu_failure_is_returned_for_ui_rollback()
    {
        var navigation = new DeferredNavigationAdapter
        {
            Result = new(
                SearchNavigationOutcome.Failed,
                "desktop.search.metadata_flush_failed")
        };
        var coordinator = new ShellSearchMenuCoordinator(navigation);
        navigation.Release.TrySetResult();

        SearchNavigationResult? result = await coordinator.NavigateAsync(
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(SearchNavigationOutcome.Failed, result!.Outcome);
        Assert.Equal(
            "desktop.search.metadata_flush_failed",
            result.ErrorCode);
    }

    private static UnifiedSearchItem Item(UnifiedSearchGroupKind group) =>
        new(group, Guid.NewGuid(), "Result", 1);

    private static UnifiedSearchResult Result(
        string query,
        LibrarySearchScope librarySearchScope =
            LibrarySearchScope.Names) =>
        new(
            query,
            UnifiedSearchStatus.Completed,
            Enum.GetValues<UnifiedSearchGroupKind>()
                .Select(kind => new UnifiedSearchGroupResult(
                    kind,
                    UnifiedSearchGroupStatus.Succeeded,
                    [],
                    false,
                    null))
                .ToArray(),
            null,
            librarySearchScope);

    private sealed class RecordingEditorRegistry(
        List<string> events,
        bool fail = false) : IMetadataEditorRegistry
    {
        public void Register(IMetadataEditorFlushable editor) =>
            _ = editor;

        public Task FlushAllAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("metadata.flush");
            return fail
                ? Task.FromException(
                    new MetadataFlushFailedException("metadata.failed"))
                : Task.CompletedTask;
        }
    }

    private sealed class DeferredEditorRegistry(List<string> events)
        : IMetadataEditorRegistry
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public void Register(IMetadataEditorFlushable editor) =>
            _ = editor;

        public async Task FlushAllAsync(CancellationToken cancellationToken)
        {
            events.Add("metadata.flush");
            Started.TrySetResult();
            await Task.Delay(
                Timeout.InfiniteTimeSpan,
                cancellationToken);
        }
    }

    private sealed class IgnoringCancellationEditorRegistry(
        List<string> events) : IMetadataEditorRegistry
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public void Register(IMetadataEditorFlushable editor) =>
            _ = editor;

        public async Task FlushAllAsync(CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            events.Add("metadata.flush");
            Started.TrySetResult();
            await Release.Task;
        }
    }

    private sealed class RecordingWriteGate(
        List<string> events,
        bool reject = false)
        : IUiWriteGate
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reject)
                throw new MediaOperationRejectedException();
            events.Add("write.begin");
            return new RecordingLease(events, cancellationToken);
        }

        public void StopAccepting()
        {
        }
    }

    private sealed class RecordingLease(
        List<string> events,
        CancellationToken cancellationToken)
        : IMediaOperationLease
    {
        public CancellationToken CancellationToken => cancellationToken;

        public ValueTask DisposeAsync()
        {
            events.Add("write.dispose");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ShutdownWriteGate(
        List<string> events,
        CancellationToken shutdownToken) : IUiWriteGate
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken)
        {
            events.Add("write.begin");
            return new ShutdownLease(
                events,
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    shutdownToken));
        }

        public void StopAccepting()
        {
        }
    }

    private sealed class ShutdownLease(
        List<string> events,
        CancellationTokenSource source) : IMediaOperationLease
    {
        public CancellationToken CancellationToken => source.Token;

        public ValueTask DisposeAsync()
        {
            events.Add("write.dispose");
            source.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingSearchService :
        IUnifiedSearchScopedService
    {
        public UnifiedSearchStatus ResultStatus { get; init; } = UnifiedSearchStatus.Completed;
        public List<string?> SubmittedText { get; } = [];
        public List<LibrarySearchScope> SubmittedScopes { get; } = [];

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
            cancellationToken.ThrowIfCancellationRequested();
            SubmittedText.Add(request.Text);
            SubmittedScopes.Add(request.LibrarySearchScope);
            return Task.FromResult(Result(
                request.Text ?? string.Empty,
                request.LibrarySearchScope) with { Status = ResultStatus });
        }
    }

    private sealed class DeferredNavigationAdapter
        : ISearchNavigationAdapter
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public SearchNavigationResult Result { get; init; } =
            new(SearchNavigationOutcome.Opened);
        public int CallCount { get; private set; }

        public async Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            CallCount++;
            Started.TrySetResult();
            await Release.Task;
            return Result;
        }

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            _ = item;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Result);
        }

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken)
        {
            _ = query;
            _ = group;
            cancellationToken.ThrowIfCancellationRequested();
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
    }

    private sealed class OrderedNavigationAdapter
        : ISearchNavigationAdapter
    {
        private readonly List<NavigationCall> _calls = [];

        public NavigationCall Call(int index) => _calls[index];

        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            var call = new NavigationCall();
            _calls.Add(call);
            call.Started.TrySetResult();
            return AwaitCall(call);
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

        private static async Task<SearchNavigationResult> AwaitCall(
            NavigationCall call)
        {
            await call.Release.Task;
            return new(SearchNavigationOutcome.Opened);
        }
    }

    private sealed class NavigationCall
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class RecordingTargetSelection(
        List<string> events,
        string? pageKey) : ISearchTargetSelection
    {
        public string? LastGroupQuery { get; private set; }
        public UnifiedSearchGroupKind? LastGroup { get; private set; }
        public LibrarySearchScope? LastGroupLibrarySearchScope
        {
            get;
            private set;
        }
        public Guid? LastLibraryAssetId { get; private set; }
        public TaxonomyKind? LastTaxonomyKind { get; private set; }
        public Guid? LastTaxonomyId { get; private set; }
        public string? LastTaxonomyDisplayName { get; private set; }
        public bool? LastTaxonomyNavigationCurrent { get; private set; }

        public Task<string?> OpenAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            _ = item;
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("target.open");
            return Task.FromResult(pageKey);
        }

        public Task<string?> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken) =>
            OpenGroupWithLibrarySearchScopeAsync(
                query,
                group,
                LibrarySearchScope.Names,
                cancellationToken);

        public Task<string?> OpenGroupWithLibrarySearchScopeAsync(
            string query,
            UnifiedSearchGroupKind group,
            LibrarySearchScope librarySearchScope,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastGroupQuery = query;
            LastGroup = group;
            LastGroupLibrarySearchScope = librarySearchScope;
            events.Add("group.open");
            return Task.FromResult(pageKey);
        }

        public Task<string?> OpenInboxAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("inbox.open");
            return Task.FromResult(pageKey);
        }

        public Task<string?> OpenLibraryAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastLibraryAssetId = assetId;
            events.Add("library.open");
            return Task.FromResult(pageKey);
        }

        public Task<string?> OpenTaxonomyLibraryAsync(
            TaxonomyKind kind,
            Guid termId,
            string displayName,
            Func<bool> isNavigationCurrent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastTaxonomyKind = kind;
            LastTaxonomyId = termId;
            LastTaxonomyDisplayName = displayName;
            LastTaxonomyNavigationCurrent = isNavigationCurrent();
            events.Add("taxonomy-library.open");
            return Task.FromResult(pageKey);
        }

        public bool IsLibrarySelectionCurrent(Guid assetId)
        {
            _ = assetId;
            return pageKey == "library";
        }

        public bool PublishLibrarySelectionPresentation(Guid assetId)
        {
            _ = assetId;
            events.Add("library.presentation");
            return pageKey == "library";
        }

        public bool PublishLibrarySelectionPresentation(
            Guid assetId,
            out long requestGeneration,
            out long selectionGeneration)
        {
            requestGeneration = 17;
            selectionGeneration = 23;
            return PublishLibrarySelectionPresentation(assetId);
        }
    }

    private sealed class RecordingTaxonomyLookup : ITaxonomyLookup
    {
        private readonly List<string> _events;
        private readonly TaxonomyReferenceValidationResult[] _results;

        public RecordingTaxonomyLookup(
            List<string> events,
            params TaxonomyReferenceValidationResult[] results)
        {
            _events = events;
            _results = results;
        }

        public TaxonomyKind? LastKind { get; private set; }
        public Guid? LastId { get; private set; }

        public Task<TaxonomyValidationResult> ValidateAsync(
            MetadataSelection selection,
            CancellationToken cancellationToken)
        {
            _ = selection;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(TaxonomyValidationResult.Success);
        }

        public Task<IReadOnlyList<TaxonomyReferenceValidationResult>>
            ValidateReferencesAsync(
            IReadOnlyList<(TaxonomyKind Kind, Guid Id)> references,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _events.Add("taxonomy.validate");
            if (references.Count == 1)
            {
                LastKind = references[0].Kind;
                LastId = references[0].Id;
            }
            return Task.FromResult<
                IReadOnlyList<TaxonomyReferenceValidationResult>>(_results);
        }
    }

    private sealed class DeferredTaxonomyLookup : ITaxonomyLookup
    {
        public Guid TermId { get; } = Guid.NewGuid();
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<
            IReadOnlyList<TaxonomyReferenceValidationResult>> Release
        {
            get;
        } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<TaxonomyValidationResult> ValidateAsync(
            MetadataSelection selection,
            CancellationToken cancellationToken)
        {
            _ = selection;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(TaxonomyValidationResult.Success);
        }

        public async Task<IReadOnlyList<TaxonomyReferenceValidationResult>>
            ValidateReferencesAsync(
            IReadOnlyList<(TaxonomyKind Kind, Guid Id)> references,
            CancellationToken cancellationToken)
        {
            _ = references;
            Started.TrySetResult();
            return await Release.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class IgnoringCancellationTargetSelection
        : ISearchTargetSelection
    {
        private int _calls;

        public TaskCompletionSource FirstStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstRelease { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondRelease { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string?> OpenAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            if (Interlocked.Increment(ref _calls) == 1)
            {
                FirstStarted.TrySetResult();
                await FirstRelease.Task;
                return "library";
            }

            SecondStarted.TrySetResult();
            await SecondRelease.Task;
            return "inbox";
        }

        public Task<string?> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken)
        {
            _ = query;
            _ = group;
            _ = cancellationToken;
            return Task.FromResult<string?>(null);
        }

        public Task<string?> OpenInboxAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            _ = cancellationToken;
            return Task.FromResult<string?>(null);
        }

        public Task<string?> OpenLibraryAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = assetId;
            _ = cancellationToken;
            return Task.FromResult<string?>(null);
        }

        public bool IsLibrarySelectionCurrent(Guid assetId)
        {
            _ = assetId;
            return true;
        }

        public bool PublishLibrarySelectionPresentation(Guid assetId)
        {
            _ = assetId;
            return true;
        }
    }

    private sealed class RecordingSoftwareImportService(
        List<string> events,
        bool validationResult)
        : IRecentSoftwareImportService
    {
        public Guid? LastOperationId { get; private set; }
        public Guid? LastAssetId { get; private set; }

        public Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new RecentSoftwareImportSnapshot([], false));
        }

        public Task<bool> ValidateLibraryNavigationAsync(
            Guid importOperationId,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastOperationId = importOperationId;
            LastAssetId = assetId;
            events.Add("software-import.validate");
            return Task.FromResult(validationResult);
        }
    }

    private sealed class RefreshableSoftwareImportService(
        params Task<RecentSoftwareImportSnapshot>[] reads)
        : IRecentSoftwareImportService, IRecentSoftwareImportLookupService
    {
        private int _readIndex;

        public RecentSoftwareImportRow? LookupResult { get; init; }

        public Task<RecentSoftwareImportRow?> ReadByOperationIdAsync(
            Guid importOperationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(LookupResult?.ImportOperationId == importOperationId
                ? LookupResult
                : null);
        }

        public TaskCompletionSource ValidationStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ValidationRelease { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = Interlocked.Increment(ref _readIndex) - 1;
            if ((uint)index >= (uint)reads.Length)
                throw new InvalidOperationException(
                    "Unexpected software import read.");
            return reads[index];
        }

        public async Task<bool> ValidateLibraryNavigationAsync(
            Guid importOperationId,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = importOperationId;
            _ = assetId;
            _ = cancellationToken;
            ValidationStarted.TrySetResult();
            return await ValidationRelease.Task;
        }
    }

    private static RecentSoftwareImportRow RecentRow(
        Guid operationId,
        Guid assetId,
        string name) =>
        new(
            operationId.ToString("D"),
            operationId,
            assetId,
            DateTimeOffset.Parse("2026-11-25T12:00:00Z"),
            DateTimeOffset.Parse("2026-11-25T12:01:00Z"),
            SoftwareImportState.Committed,
            SoftwareImportCommitKnowledge.Confirmed,
            RecentSoftwareImportResultState.CommittedConfirmed,
            null,
            [],
            name,
            assetId);

    private sealed class EmptyCurrentActivityService
        : ICurrentActivityService
    {
        public Task<CurrentActivitySnapshot> RefreshAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new CurrentActivitySnapshot(
                CurrentActivityStatus.Succeeded,
                [],
                null,
                CurrentActivityReadStatus.Succeeded,
                CurrentActivityReadStatus.Failed,
                false,
                []));
        }
    }

    private sealed class DeferredSoftwareImportService
        : IRecentSoftwareImportService
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<RecentSoftwareImportSnapshot> ReadRecentAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new RecentSoftwareImportSnapshot([], false));
        }

        public async Task<bool> ValidateLibraryNavigationAsync(
            Guid importOperationId,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = importOperationId;
            _ = assetId;
            _ = cancellationToken;
            Started.TrySetResult();
            return await Release.Task;
        }
    }
}
