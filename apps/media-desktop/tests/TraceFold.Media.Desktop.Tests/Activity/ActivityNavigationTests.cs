using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Activity;

public sealed class ActivityNavigationTests
{
    [Fact]
    public async Task Activity_page_waits_for_metadata_flush_before_selection()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(ReadyShell());
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            new RecordingTargetSelection(events));

        SearchNavigationResult result = await adapter.OpenActivityPageAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.Equal(
            ["write.begin", "metadata.flush", "write.dispose"],
            events);
    }

    [Fact]
    public async Task Inbox_action_uses_the_exact_stable_id_after_flush()
    {
        Guid inboxId = Guid.NewGuid();
        var events = new List<string>();
        var shell = new ShellViewModel(ReadyShell());
        shell.SelectedPageKey = "activity";
        var target = new RecordingTargetSelection(events)
        {
            PageKey = "inbox"
        };
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events),
            shell,
            target);

        SearchNavigationResult result = await adapter.OpenInboxItemAsync(
            inboxId,
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal(inboxId, target.LastInboxItemId);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Equal(
            ["write.begin", "metadata.flush", "inbox.open", "write.dispose"],
            events);
    }

    [Fact]
    public async Task Flush_failure_preserves_the_current_page_and_activity_rows()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(ReadyShell());
        shell.SelectedPageKey = "activity";
        var target = new RecordingTargetSelection(events)
        {
            PageKey = "inbox"
        };
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events, fail: true),
            new RecordingWriteGate(events),
            shell,
            target);

        SearchNavigationResult result = await adapter.OpenInboxItemAsync(
            Guid.NewGuid(),
            TestContext.Current.CancellationToken);

        Assert.Equal(SearchNavigationOutcome.Failed, result.Outcome);
        Assert.Equal(
            "desktop.search.metadata_flush_failed",
            result.ErrorCode);
        Assert.Null(target.LastInboxItemId);
        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.DoesNotContain("inbox.open", events);
    }

    [Fact]
    public async Task Closing_write_gate_preserves_the_current_page()
    {
        var events = new List<string>();
        var shell = new ShellViewModel(ReadyShell());
        shell.SelectedPageKey = "activity";
        var target = new RecordingTargetSelection(events)
        {
            PageKey = "inbox"
        };
        var adapter = new SearchNavigationAdapter(
            new RecordingEditorRegistry(events),
            new RecordingWriteGate(events, reject: true),
            shell,
            target);

        SearchNavigationResult result = await adapter.OpenInboxItemAsync(
            Guid.NewGuid(),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            SearchNavigationOutcome.ShuttingDown,
            result.Outcome);
        Assert.Equal("desktop.search.shutting_down", result.ErrorCode);
        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.DoesNotContain("metadata.flush", events);
    }

    [Fact]
    public async Task Invalidating_pending_activity_navigation_discards_late_result()
    {
        var navigation = new DeferredNavigationAdapter();
        var coordinator = new ShellSearchMenuCoordinator(navigation);

        Task<SearchNavigationResult?> pending =
            coordinator.NavigateActivityAsync(
                TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        coordinator.Invalidate();
        navigation.Release.TrySetResult(
            new SearchNavigationResult(
                SearchNavigationOutcome.Opened));

        Assert.Null(await pending.WaitAsync(
            TestContext.Current.CancellationToken));
    }

    private static FakeStartupCoordinator ReadyShell()
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "ready",
            []));
        return startup;
    }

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

    private sealed class RecordingWriteGate(
        List<string> events,
        bool reject = false) : IUiWriteGate
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reject)
                throw new MediaOperationRejectedException();
            events.Add("write.begin");
            return new RecordingLease(events);
        }

        public void StopAccepting()
        {
        }
    }

    private sealed class RecordingLease(List<string> events)
        : IMediaOperationLease
    {
        public CancellationToken CancellationToken { get; } =
            CancellationToken.None;

        public ValueTask DisposeAsync()
        {
            events.Add("write.dispose");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingTargetSelection(List<string> events)
        : ISearchTargetSelection
    {
        public string? PageKey { get; init; }
        public Guid? LastInboxItemId { get; private set; }

        public Task<string?> OpenAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            _ = item;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(PageKey);
        }

        public Task<string?> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken)
        {
            _ = query;
            _ = group;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(PageKey);
        }

        public Task<string?> OpenInboxAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("inbox.open");
            LastInboxItemId = inboxItemId;
            return Task.FromResult(PageKey);
        }

        public Task<string?> OpenLibraryAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = assetId;
            cancellationToken.ThrowIfCancellationRequested();
            events.Add("library.open");
            return Task.FromResult(PageKey);
        }

        public bool IsLibrarySelectionCurrent(Guid assetId)
        {
            _ = assetId;
            return PageKey == "library";
        }

        public bool PublishLibrarySelectionPresentation(Guid assetId)
        {
            _ = assetId;
            return PageKey == "library";
        }
    }

    private sealed class DeferredNavigationAdapter
        : ISearchNavigationAdapter
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SearchNavigationResult> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            Started.TrySetResult();
            return await Release.Task;
        }

        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(
                    SearchNavigationOutcome.Opened));
        }

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            _ = item;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(
                    SearchNavigationOutcome.Opened));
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
                new SearchNavigationResult(
                    SearchNavigationOutcome.Opened));
        }

        public Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SearchNavigationResult(
                    SearchNavigationOutcome.Opened));
        }
    }
}
