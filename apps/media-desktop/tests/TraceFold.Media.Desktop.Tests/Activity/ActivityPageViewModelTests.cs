using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Inbox;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Activity;

public sealed class ActivityPageViewModelTests
{
    [Fact]
    public async Task Page_does_not_refresh_until_explicit_command()
    {
        var activity = new RecordingActivityService(Snapshot());
        ActivityPageViewModel viewModel = CreateViewModel(activity);

        Assert.Equal(0, activity.CallCount);
        Assert.Equal(
            "Refresh to load current activity.",
            viewModel.StatusMessage);
        Assert.False(viewModel.HasSnapshot);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(1, activity.CallCount);
        Assert.True(viewModel.HasSnapshot);
    }

    [Fact]
    public async Task Refresh_before_ready_does_not_call_activity_service()
    {
        var activity = new RecordingActivityService(Snapshot());
        ActivityPageViewModel viewModel = CreateViewModel(
            activity,
            startupState: StartupState.Initializing);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(0, activity.CallCount);
        Assert.Equal(
            "Current activity is available after the current space is ready.",
            viewModel.StatusMessage);
        Assert.Empty(viewModel.Rows);
    }

    [Fact]
    public async Task Rows_keep_real_task_ids_separate_from_inbox_identity()
    {
        Guid processingId = Guid.NewGuid();
        Guid recoveryId = Guid.NewGuid();
        Guid processingInboxId = Guid.NewGuid();
        Guid recoveryInboxId = Guid.NewGuid();
        CurrentActivityRow[] rows =
        [
            Row(
                new(CurrentActivityKind.Processing, processingId),
                processingInboxId,
                metadataVersion: 7,
                displayName: "Processing item",
                state: CurrentActivityState.Running,
                progress: 42),
            Row(
                new(CurrentActivityKind.IngestRecovery, recoveryId),
                recoveryInboxId,
                metadataVersion: 9,
                displayName: "Recovery item",
                state: CurrentActivityState.RecoveryBlocked,
                progress: null)
        ];
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(Snapshot(rows)));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        ActivityRowViewModel processing = viewModel.Rows[0];
        Assert.Equal(
            $"Processing ID: {processingId:D}",
            processing.TaskText);
        Assert.Contains(processingInboxId.ToString("D"), processing.InboxText);
        Assert.Contains("metadata v7", processing.InboxText);
        Assert.Contains("42%", processing.ProgressText);
        ActivityRowViewModel recovery = viewModel.Rows[1];
        Assert.Equal(
            $"Ingest recovery ID: {recoveryId:D}",
            recovery.TaskText);
        Assert.Contains(recoveryInboxId.ToString("D"), recovery.InboxText);
        Assert.Contains("metadata v9", recovery.InboxText);
        Assert.Equal("Progress: Unknown", recovery.ProgressText);
    }

    [Fact]
    public async Task Unknown_task_identity_never_reuses_the_inbox_id()
    {
        Guid inboxId = Guid.NewGuid();
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(
                Snapshot(
                [
                    new CurrentActivityRow(
                        null,
                        inboxId,
                        3,
                        "Unknown task",
                        InboxItemState.Ingesting,
                        CurrentActivityState.Unknown,
                        null,
                        ErrorCode: null,
                        ObservationCode:
                            CurrentActivityIssueCode.MissingTaskIdentity)
                ])));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        ActivityRowViewModel row = Assert.Single(viewModel.Rows);
        Assert.Equal(
            "Task ID: not confirmed by this query",
            row.TaskText);
        Assert.DoesNotContain(inboxId.ToString("D"), row.TaskText);
        Assert.Contains(inboxId.ToString("D"), row.InboxText);
        Assert.Equal(
            $"Observation: {CurrentActivityIssueCode.MissingTaskIdentity}",
            row.ObservationText);
    }

    [Fact]
    public async Task Summary_is_not_merged_into_rows_and_empty_rows_do_not_prove_idle()
    {
        CurrentActivitySnapshot snapshot = new(
            CurrentActivityStatus.PartiallyFailed,
            [],
            new BackgroundWorkSummary(2, 1, 3, 4, 5),
            CurrentActivityReadStatus.Failed,
            CurrentActivityReadStatus.Succeeded,
            null,
            [
                new CurrentActivityIssue(
                    CurrentActivityIssueCode.InboxFailed),
                new CurrentActivityIssue(
                    CurrentActivityIssueCode.DetailsFailed,
                    Guid.NewGuid())
            ]);
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(snapshot));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.Rows);
        Assert.Equal(
            "Some current activity sources failed; unavailable values remain unknown.",
            viewModel.StatusMessage);
        Assert.Equal(
            "Background work: 2 queued, 1 running, 3 interrupted, 4 failed, 5 recovery pending.",
            viewModel.SummaryText);
        Assert.Equal(
            "Inbox coverage is unknown.",
            viewModel.CoverageText);
        Assert.Contains(
            CurrentActivityIssueCode.InboxFailed,
            viewModel.IssuesText);
        Assert.Contains(
            CurrentActivityIssueCode.DetailsFailed,
            viewModel.IssuesText);
        Assert.Equal(Visibility.Visible, viewModel.EmptyRowsVisibility);
        Assert.Equal(Visibility.Visible, viewModel.IssuesVisibility);
    }

    [Fact]
    public async Task Failed_summary_remains_unknown_instead_of_zero()
    {
        CurrentActivitySnapshot snapshot = new(
            CurrentActivityStatus.Succeeded,
            [Row()],
            Summary: null,
            CurrentActivityReadStatus.Succeeded,
            CurrentActivityReadStatus.Failed,
            HasMoreInboxItems: false,
            Issues: []);
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(snapshot));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            "Background work summary: Unknown.",
            viewModel.SummaryText);
        Assert.DoesNotContain("0 queued", viewModel.SummaryText);
    }

    [Fact]
    public async Task HasMore_inbox_items_is_shown_as_partial_coverage()
    {
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(
                Snapshot(
                    [Row()],
                    hasMoreInboxItems: true)));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            "Only the first Inbox items were inspected; more items exist.",
            viewModel.CoverageText);
    }

    [Fact]
    public async Task Begin_closing_cancels_refresh_and_blocks_later_lifecycle_work()
    {
        var delayedStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var delayedRelease = new TaskCompletionSource<CurrentActivitySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var throwingActivity = new RecordingActivityService(
            _ => Task.FromResult(
                Snapshot([Row(displayName: "stable snapshot")])),
            cancellationToken =>
            {
                cancellationToken.Register(
                    () => throw new InvalidOperationException(
                        "cancel callback failed"));
                delayedStarted.TrySetResult();
                return delayedRelease.Task;
            });
        var navigation = new RecordingNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            throwingActivity,
            navigation: navigation);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        ActivityRowViewModel stableRow = Assert.Single(viewModel.Rows);
        Task refresh = viewModel.RefreshCommand.ExecuteAsync(null);
        await delayedStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Exception? closingFailure = viewModel.BeginClosing();
        AggregateException cancellationFailure =
            Assert.IsType<AggregateException>(closingFailure);
        Assert.Contains(
            cancellationFailure.InnerExceptions,
            exception => exception is InvalidOperationException
                && exception.Message == "cancel callback failed");
        delayedRelease.TrySetResult(
            Snapshot([Row(displayName: "late snapshot")]));
        await refresh.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, throwingActivity.CallCount);
        Assert.True(viewModel.HasSnapshot);
        Assert.Same(stableRow, Assert.Single(viewModel.Rows));
        Assert.Equal(
            "TraceFold is closing; current activity cannot be refreshed.",
            viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.CanRefresh);

        await viewModel.RefreshCommand.ExecuteAsync(null);
        await viewModel.OpenInboxAsync(
            stableRow,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, throwingActivity.CallCount);
        Assert.Equal(0, navigation.OpenInboxItemCallCount);
    }

    [Fact]
    public async Task Failure_clears_an_older_snapshot()
    {
        var activity = new RecordingActivityService(
            _ => Task.FromResult(Snapshot([Row()])),
            _ => Task.FromException<CurrentActivitySnapshot>(
                new InvalidOperationException("read failed")));
        ActivityPageViewModel viewModel = CreateViewModel(activity);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasSnapshot);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasSnapshot);
        Assert.Empty(viewModel.Rows);
        Assert.Equal(
            "Current activity could not be read.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Row_action_opens_the_exact_inbox_id()
    {
        Guid inboxId = Guid.NewGuid();
        var navigation = new RecordingNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(Snapshot([Row(inboxId: inboxId)])),
            navigation: navigation);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        await viewModel.OpenInboxAsync(
            Assert.Single(viewModel.Rows),
            TestContext.Current.CancellationToken);

        Assert.Equal(inboxId, navigation.LastInboxItemId);
        Assert.Equal(1, navigation.OpenInboxItemCallCount);
        Assert.Empty(viewModel.StatusMessage);
    }

    [Fact]
    public async Task Empty_inbox_id_does_not_start_navigation()
    {
        var navigation = new RecordingNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(
                Snapshot([Row(inboxId: Guid.Empty)])),
            navigation: navigation);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        ActivityRowViewModel row = Assert.Single(viewModel.Rows);
        Assert.False(row.CanOpen);

        await viewModel.OpenInboxAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, navigation.OpenInboxItemCallCount);
    }

    [Fact]
    public async Task Canceling_a_row_navigation_discards_its_late_result()
    {
        var navigation = new DeferredInboxNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(Snapshot([Row()])),
            navigation: navigation);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        string loadedMessage = viewModel.StatusMessage;

        Task navigationTask = viewModel.OpenInboxAsync(
            Assert.Single(viewModel.Rows),
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.CancelPendingOperation();
        navigation.Release.TrySetResult(
            new SearchNavigationResult(SearchNavigationOutcome.Opened));
        await navigationTask.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(loadedMessage, viewModel.StatusMessage);
        Assert.Single(viewModel.Rows);
        Assert.False(viewModel.IsBusy);
    }

    [Theory]
    [InlineData(
        SearchNavigationOutcome.TargetMissing,
        null,
        "The Inbox item is no longer present in the current list.")]
    [InlineData(
        SearchNavigationOutcome.ShuttingDown,
        "desktop.search.shutting_down",
        "TraceFold is shutting down; the Inbox item was not opened.")]
    [InlineData(
        SearchNavigationOutcome.Failed,
        "desktop.search.metadata_flush_failed",
        "Unsaved metadata could not be saved, so navigation was stopped.")]
    [InlineData(
        SearchNavigationOutcome.Failed,
        "desktop.search.navigation_failed",
        "The Inbox item could not be opened.")]
    public async Task Navigation_failure_is_visible_without_clearing_rows(
        SearchNavigationOutcome outcome,
        string? errorCode,
        string expectedMessage)
    {
        var navigation = new RecordingNavigationAdapter
        {
            Result = new(outcome, errorCode)
        };
        ActivityPageViewModel viewModel = CreateViewModel(
            new RecordingActivityService(Snapshot([Row()])),
            navigation: navigation);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        await viewModel.OpenInboxAsync(
            Assert.Single(viewModel.Rows),
            TestContext.Current.CancellationToken);

        Assert.Equal(expectedMessage, viewModel.StatusMessage);
        Assert.Single(viewModel.Rows);
        Assert.True(viewModel.HasSnapshot);
    }

    private static ActivityPageViewModel CreateViewModel(
        ICurrentActivityService activity,
        ISearchNavigationAdapter? navigation = null,
        StartupState startupState = StartupState.Ready,
        IUiStringProvider? strings = null)
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(startupState, "test", []));
        return new ActivityPageViewModel(
            activity,
            navigation ?? new RecordingNavigationAdapter(),
            strings ?? UiStringTestData.FromResources("en-US"),
            new ShellViewModel(startup));
    }

    private static CurrentActivityRow Row(
        CurrentActivityKey? key = null,
        Guid? inboxId = null,
        long metadataVersion = 1,
        string displayName = "Inbox item",
        CurrentActivityState state = CurrentActivityState.Running,
        int? progress = 0,
        string? observationCode = null) =>
        new(
            key ?? new CurrentActivityKey(
                CurrentActivityKind.Processing,
                Guid.Parse("11111111-1111-1111-1111-111111111111")),
            inboxId ?? Guid.Parse(
                "22222222-2222-2222-2222-222222222222"),
            metadataVersion,
            displayName,
            InboxItemState.Processing,
            state,
            progress,
            ErrorCode: null,
            ObservationCode: observationCode);

    private static CurrentActivitySnapshot Snapshot(
        IReadOnlyList<CurrentActivityRow>? rows = null,
        bool? hasMoreInboxItems = false) =>
        new(
            CurrentActivityStatus.Succeeded,
            rows ?? [],
            new BackgroundWorkSummary(0, 0, 0, 0, 0),
            CurrentActivityReadStatus.Succeeded,
            CurrentActivityReadStatus.Succeeded,
            hasMoreInboxItems,
            []);

    private sealed class RecordingActivityService(
        params Func<CancellationToken, Task<CurrentActivitySnapshot>>[] reads)
        : ICurrentActivityService
    {
        private readonly IReadOnlyList<
            Func<CancellationToken, Task<CurrentActivitySnapshot>>> _reads =
            reads;
        private int _calls;

        public int CallCount => Volatile.Read(ref _calls);

        public RecordingActivityService(CurrentActivitySnapshot snapshot)
            : this(_ => Task.FromResult(snapshot))
        {
        }

        public Task<CurrentActivitySnapshot> RefreshAsync(
            CancellationToken cancellationToken)
        {
            int index = Interlocked.Increment(ref _calls) - 1;
            if ((uint)index >= (uint)_reads.Count)
            {
                throw new InvalidOperationException(
                    "Unexpected current activity refresh.");
            }

            return _reads[index](cancellationToken);
        }
    }

    private sealed class RecordingNavigationAdapter
        : ISearchNavigationAdapter
    {
        public Guid? LastInboxItemId { get; private set; }
        public int OpenInboxItemCallCount { get; private set; }
        public SearchNavigationResult Result { get; init; } =
            new(SearchNavigationOutcome.Opened);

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
            cancellationToken.ThrowIfCancellationRequested();
            OpenInboxItemCallCount++;
            LastInboxItemId = inboxItemId;
            return Task.FromResult(Result);
        }
    }

    private sealed class DeferredInboxNavigationAdapter
        : ISearchNavigationAdapter
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SearchNavigationResult> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            _ = cancellationToken;
            Started.TrySetResult();
            return await Release.Task;
        }

        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Opened();
        }

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken)
        {
            _ = item;
            cancellationToken.ThrowIfCancellationRequested();
            return Opened();
        }

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken)
        {
            _ = query;
            _ = group;
            cancellationToken.ThrowIfCancellationRequested();
            return Opened();
        }

        public Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Opened();
        }

        private static Task<SearchNavigationResult> Opened() =>
            Task.FromResult(
                new SearchNavigationResult(
                    SearchNavigationOutcome.Opened));
    }
}
