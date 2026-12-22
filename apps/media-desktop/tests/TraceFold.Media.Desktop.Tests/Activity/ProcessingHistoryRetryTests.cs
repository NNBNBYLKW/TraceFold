using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Activity;

public sealed class ProcessingHistoryRetryTests
{
    [Fact]
    public async Task Retryable_failed_row_queues_its_exact_job_and_refreshes_history()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var history = new RecordingHistoryService(
            Page(FailedRow(jobId, inboxItemId, retryEligible: true)),
            Page(
                QueuedRow(Guid.NewGuid(), inboxItemId, attempt: 2),
                FailedRow(jobId, inboxItemId, retryEligible: false)));
        var retry = new RecordingRetryCommand(new ProcessingCommandResult(
            ProcessingCommandOutcome.Queued,
            Guid.NewGuid(),
            "queued",
            ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel row =
            Assert.Single(viewModel.HistoryRows);
        Assert.True(row.CanRetry);

        await viewModel.RetryHistoryAsync(
            row,
            TestContext.Current.CancellationToken);

        ProcessingRetryTarget target = Assert.Single(retry.Targets);
        Assert.Equal(jobId, target.JobId);
        Assert.Equal(inboxItemId, target.InboxItemId);
        Assert.Equal(2, history.ReadCount);
        Assert.Equal(2, viewModel.HistoryRows.Count);
        Assert.DoesNotContain(
            viewModel.HistoryRows,
            candidate => candidate.Source.JobId == jobId
                && candidate.CanRetry);
        Assert.Equal(
            UiStringTestData.FromResources("en-US")
                .Get(TraceFold.Media.Desktop.Localization.UiTextKey.InboxProcessingQueued),
            viewModel.HistoryStatusMessage);
    }

    [Fact]
    public async Task Second_click_while_first_retry_is_pending_does_not_queue_again()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var history = new RecordingHistoryService(
            Page(FailedRow(jobId, inboxItemId, retryEligible: true)));
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued),
            deferred: true);
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel row =
            Assert.Single(viewModel.HistoryRows);

        Task first = viewModel.RetryHistoryAsync(
            row,
            TestContext.Current.CancellationToken);
        await retry.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.RetryHistoryAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Single(retry.Targets);
        retry.Release.TrySetResult();
        await first.WaitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Removed_history_row_cannot_submit_a_late_retry()
    {
        Guid firstJobId = Guid.NewGuid();
        Guid secondJobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var history = new RecordingHistoryService(
            Page(FailedRow(firstJobId, inboxItemId, retryEligible: true)),
            Page(FailedRow(secondJobId, inboxItemId, retryEligible: true)));
        var retry = new RecordingRetryCommand(new ProcessingCommandResult(
            ProcessingCommandOutcome.Queued,
            Guid.NewGuid(),
            "queued",
            ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel oldRow =
            Assert.Single(viewModel.HistoryRows);
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        Assert.NotSame(oldRow, Assert.Single(viewModel.HistoryRows));

        await viewModel.RetryHistoryAsync(
            oldRow,
            TestContext.Current.CancellationToken);

        Assert.Empty(retry.Targets);
    }

    [Fact]
    public async Task Suspended_page_does_not_start_a_history_retry()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var history = new RecordingHistoryService(
            Page(FailedRow(jobId, inboxItemId, retryEligible: true)));
        var retry = new RecordingRetryCommand(new ProcessingCommandResult(
            ProcessingCommandOutcome.Queued,
            Guid.NewGuid(),
            "queued",
            ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel row =
            Assert.Single(viewModel.HistoryRows);

        _ = viewModel.SuspendForNavigation();
        await viewModel.RetryHistoryAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Empty(retry.Targets);
    }

    [Fact]
    public async Task Already_active_result_has_its_own_visible_message()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var history = new RecordingHistoryService(
            Page(FailedRow(jobId, inboxItemId, retryEligible: true)));
        var retry = new RecordingRetryCommand(new ProcessingCommandResult(
            ProcessingCommandOutcome.AlreadyActive,
            Guid.NewGuid(),
            "active",
            ProcessingCommandCode.AlreadyActive));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);

        await viewModel.RetryHistoryAsync(
            Assert.Single(viewModel.HistoryRows),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            UiStringTestData.FromResources("en-US")
                .Get(TraceFold.Media.Desktop.Localization.UiTextKey.InboxProcessingAlreadyActive),
            viewModel.HistoryStatusMessage);
    }

    [Fact]
    public async Task Closed_ui_write_gate_submits_no_retry()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var history = new RecordingHistoryService(
            Page(FailedRow(jobId, inboxItemId, retryEligible: true)));
        var retry = new RecordingRetryCommand(new ProcessingCommandResult(
            ProcessingCommandOutcome.Queued,
            Guid.NewGuid(),
            "queued",
            ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            retry,
            new ClosedWriteGate());
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);

        await viewModel.RetryHistoryAsync(
            Assert.Single(viewModel.HistoryRows),
            TestContext.Current.CancellationToken);

        Assert.Empty(retry.Targets);
        Assert.Equal(
            UiStringTestData.FromResources("en-US")
                .Get(TraceFold.Media.Desktop.Localization.UiTextKey.InboxProcessingShuttingDown),
            viewModel.HistoryStatusMessage);
    }

    [Fact]
    public async Task Ui_write_gate_token_is_forwarded_and_lease_is_released()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var history = new RecordingHistoryService(
            Page(FailedRow(jobId, inboxItemId, retryEligible: true)));
        var retry = new RecordingRetryCommand(new ProcessingCommandResult(
            ProcessingCommandOutcome.Queued,
            Guid.NewGuid(),
            "queued",
            ProcessingCommandCode.Queued));
        using var gateSource = new CancellationTokenSource();
        var gate = new OpenWriteGate(gateSource.Token);
        ActivityPageViewModel viewModel = CreateViewModel(history, retry, gate);
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);

        await viewModel.RetryHistoryAsync(
            Assert.Single(viewModel.HistoryRows),
            TestContext.Current.CancellationToken);

        Assert.Equal(gateSource.Token, Assert.Single(retry.Tokens));
        Assert.Equal(1, gate.DisposeCount);
    }

    [Fact]
    public async Task State_filter_switch_does_not_publish_the_previous_page()
    {
        Guid failedJobId = Guid.NewGuid();
        Guid queuedJobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var history = new GatedHistoryService(
            Page(QueuedRow(queuedJobId, inboxItemId, attempt: 1)),
            Page(FailedRow(failedJobId, inboxItemId, retryEligible: true)));
        var retry = new RecordingRetryCommand(new ProcessingCommandResult(
            ProcessingCommandOutcome.Queued,
            Guid.NewGuid(),
            "queued",
            ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Task initial =
            viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        await history.FirstStarted.Task.WaitAsync(cancellationToken);
        Task filtered = viewModel.ChangeHistoryStateFilterAsync(
            PreprocessingHistoryState.Failed,
            cancellationToken);
        await history.SecondStarted.Task.WaitAsync(cancellationToken);
        Assert.Equal(
            PreprocessingHistoryState.Failed,
            history.Requests[1].StateFilter);

        history.ReleaseSecond.TrySetResult();
        await filtered.WaitAsync(cancellationToken);
        PreprocessingHistoryRowViewModel retained =
            Assert.Single(viewModel.HistoryRows);
        Assert.Equal(failedJobId, retained.Source.JobId);
        Assert.Equal(
            PreprocessingHistoryState.Failed,
            viewModel.HistoryStateFilter);

        history.ReleaseFirst.TrySetResult();
        await initial.WaitAsync(cancellationToken);

        Assert.Same(retained, Assert.Single(viewModel.HistoryRows));
        Assert.DoesNotContain(
            viewModel.HistoryRows,
            row => row.Source.JobId == queuedJobId);
    }

    [Fact]
    public async Task Job_id_lookup_normalizes_case_and_distinguishes_found_and_not_found()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: false)
        };
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)));

        viewModel.HistoryJobLookupIdText =
            "ABCDEF01-2345-4678-9ABC-DEF012345678";
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        Assert.Equal(jobId, Assert.Single(history.Requests));
        Assert.Equal(
            jobId,
            Assert.Single(viewModel.HistoryJobLookupRows).Source.JobId);

        viewModel.HistoryJobLookupIdText =
            "abcdef01-2345-4678-9abc-def012345678";
        history.Result = null;
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        Assert.Equal(2, history.Requests.Count);
        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupNotFound),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Job_id_not_found_clears_an_existing_result_for_the_same_input()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: false)
        };
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)));

        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel found =
            Assert.Single(viewModel.HistoryJobLookupRows);
        Assert.Contains(jobId.ToString("D"), found.JobText);

        history.Result = null;
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.False(viewModel.HasHistoryJobLookupResult);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupNotFound),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task History_context_changes_clear_a_published_job_lookup_result()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: false)
        };
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)));
        string prompt = UiStringTestData.FromResources("en-US").Get(
            TraceFold.Media.Desktop.Localization.UiTextKey
                .ActivityHistoryJobLookupPrompt);

        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        Assert.Single(viewModel.HistoryJobLookupRows);
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.False(viewModel.HasHistoryJobLookupResult);
        Assert.Equal(prompt, viewModel.HistoryJobLookupStatusMessage);

        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        Assert.Single(viewModel.HistoryJobLookupRows);
        await viewModel.ChangeHistoryStateFilterAsync(
            PreprocessingHistoryState.Failed,
            TestContext.Current.CancellationToken);
        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.False(viewModel.HasHistoryJobLookupResult);
        Assert.Equal(prompt, viewModel.HistoryJobLookupStatusMessage);

        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        Assert.Single(viewModel.HistoryJobLookupRows);
        _ = viewModel.SuspendForNavigation();
        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.False(viewModel.HasHistoryJobLookupResult);
        Assert.Equal(prompt, viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Job_id_lookup_rejects_invalid_and_reports_read_failure()
    {
        var history = new LookupHistoryService();
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)));

        viewModel.HistoryJobLookupIdText = "not-a-guid";
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        Assert.Empty(history.Requests);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupInvalid),
            viewModel.HistoryJobLookupStatusMessage);

        history.Failure = new IOException("history unavailable");
        viewModel.HistoryJobLookupIdText =
            "abcdef01-2345-4678-9abc-def012345678";
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupFailed),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Late_job_id_lookup_does_not_publish_after_input_changes()
    {
        Guid firstJobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        Guid secondJobId = Guid.Parse(
            "abcdef02-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Hold = true,
            Result = FailedRow(
                firstJobId,
                Guid.NewGuid(),
                retryEligible: false)
        };
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)));
        viewModel.HistoryJobLookupIdText =
            firstJobId.ToString("D");
        Task lookup =
            viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        await history.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        viewModel.HistoryJobLookupIdText =
            secondJobId.ToString("D");
        history.Release.TrySetResult();
        await lookup.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupPrompt),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Late_job_id_lookup_does_not_publish_after_leaving_page()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Hold = true,
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: false)
        };
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)));
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        Task lookup =
            viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        await history.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        _ = viewModel.SuspendForNavigation();
        history.Release.TrySetResult();
        await lookup.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupPrompt),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Exact_lookup_row_opens_only_its_inbox_item_outside_the_history_page()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        Guid inboxItemId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                inboxItemId,
                retryEligible: false)
        };
        var navigation = new RecordingNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)),
            navigation: navigation);

        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);
        Assert.Empty(viewModel.HistoryRows);

        await viewModel.OpenHistoryLookupInboxAsync(
            exact,
            TestContext.Current.CancellationToken);

        Assert.Equal(inboxItemId, Assert.Single(navigation.InboxTargets));
    }

    [Fact]
    public async Task Exact_lookup_row_is_not_accepted_by_paged_history_navigation()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: false)
        };
        var navigation = new RecordingNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)),
            navigation: navigation);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        await viewModel.OpenHistoryInboxAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);

        Assert.Empty(navigation.InboxTargets);
    }

    [Fact]
    public async Task Exact_lookup_navigation_is_canceled_when_the_lookup_context_changes()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: false)
        };
        var navigation = new RecordingNavigationAdapter
        {
            Hold = true
        };
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)),
            navigation: navigation);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        Task opening = viewModel.OpenHistoryLookupInboxAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);
        await navigation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.HistoryJobLookupIdText =
            "abcdef02-2345-4678-9abc-def012345678";
        navigation.Release.TrySetResult();
        await opening.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupPrompt),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Exact_lookup_without_an_inbox_target_does_not_navigate()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.Empty,
                retryEligible: false)
        };
        var navigation = new RecordingNavigationAdapter();
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)),
            navigation: navigation);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        await viewModel.OpenHistoryLookupInboxAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);

        Assert.Empty(navigation.InboxTargets);
    }

    [Fact]
    public async Task Exact_lookup_output_opens_only_its_bound_output_file()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        Guid inboxItemId = Guid.NewGuid();
        PreprocessingHistoryOutput output = Output();
        var history = new LookupHistoryService
        {
            Result = SucceededRow(
                jobId,
                inboxItemId,
                output)
        };
        var outputOpener = new RecordingOutputOpener();
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)),
            outputOpener: outputOpener);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        await viewModel.OpenHistoryLookupOutputAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);

        PreprocessingHistoryOutputLocationRequest request =
            Assert.Single(outputOpener.Requests);
        Assert.Equal(jobId, request.JobId);
        Assert.Equal(inboxItemId, request.InboxItemId);
        Assert.Same(output, request.Output);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryOutputHandoffAccepted),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Exact_lookup_output_is_canceled_when_the_lookup_context_changes()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Result = SucceededRow(
                jobId,
                Guid.NewGuid(),
                Output())
        };
        var outputOpener = new RecordingOutputOpener
        {
            Hold = true
        };
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)),
            outputOpener: outputOpener);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        Task opening = viewModel.OpenHistoryLookupOutputAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);
        await outputOpener.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.HistoryJobLookupIdText =
            "abcdef02-2345-4678-9abc-def012345678";
        outputOpener.Release.TrySetResult();
        await opening.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Single(outputOpener.Requests);
        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupPrompt),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Exact_lookup_output_is_not_accepted_by_the_paged_history_surface()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        var history = new LookupHistoryService
        {
            Result = SucceededRow(
                jobId,
                Guid.NewGuid(),
                Output())
        };
        var outputOpener = new RecordingOutputOpener();
        ActivityPageViewModel viewModel = CreateViewModel(
            history,
            new RecordingRetryCommand(
                new ProcessingCommandResult(
                    ProcessingCommandOutcome.Queued,
                    Guid.NewGuid(),
                    "queued",
                    ProcessingCommandCode.Queued)),
            outputOpener: outputOpener);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        await viewModel.OpenHistoryOutputAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);

        Assert.Empty(outputOpener.Requests);
    }

    [Fact]
    public async Task Exact_lookup_retry_uses_the_lookup_surface_and_shows_the_original_attempt()
    {
        Guid jobId = Guid.Parse(
            "abcdef01-2345-4678-9abc-def012345678");
        Guid inboxItemId = Guid.NewGuid();
        Guid newJobId = Guid.Parse(
            "abcdef02-2345-4678-9abc-def012345679");
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                inboxItemId,
                retryEligible: true)
        };
        history.ResultsByJobId[newJobId] =
            QueuedRow(newJobId, inboxItemId, attempt: 2);
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                newJobId,
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);
        Assert.True(exact.CanRetry);
        Assert.Empty(viewModel.HistoryRows);

        await viewModel.RetryHistoryLookupAsync(
            exact,
            TestContext.Current.CancellationToken);

        ProcessingRetryTarget target = Assert.Single(retry.Targets);
        Assert.Equal(jobId, target.JobId);
        Assert.Equal(inboxItemId, target.InboxItemId);
        PreprocessingHistoryRowViewModel retained =
            Assert.Single(viewModel.HistoryJobLookupRows);
        Assert.Equal(jobId, retained.Source.JobId);
        Assert.False(retained.CanRetry);
        Assert.Equal(
            Visibility.Visible,
            viewModel.HistoryJobLookupNewJobVisibility);
        Assert.Contains(
            newJobId.ToString("D"),
            viewModel.HistoryJobLookupNewJobActionLabel);
        Assert.True(
            viewModel.OpenHistoryLookupNewJobCommand.CanExecute(null));
        Assert.Equal(
            string.Format(
                UiStringTestData.FromResources("en-US").Get(
                    TraceFold.Media.Desktop.Localization.UiTextKey
                        .ActivityHistoryLookupRetryQueuedFormat),
                1,
                newJobId.ToString("D")),
            viewModel.HistoryJobLookupStatusMessage);

        await viewModel.OpenHistoryLookupNewJobCommand.ExecuteAsync(null);

        Assert.Equal(
            [jobId, newJobId],
            history.Requests);
        PreprocessingHistoryRowViewModel opened =
            Assert.Single(viewModel.HistoryJobLookupRows);
        Assert.Equal(newJobId, opened.Source.JobId);
        Assert.Equal(inboxItemId, opened.Source.InboxItemId);
        Assert.Equal(2, opened.Source.Attempt);
        Assert.Equal(
            newJobId.ToString("D"),
            viewModel.HistoryJobLookupIdText);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.HistoryJobLookupNewJobVisibility);
        Assert.Single(retry.Targets);
    }

    [Fact]
    public async Task New_retry_job_open_rejects_a_mismatched_attempt()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        Guid newJobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                inboxItemId,
                retryEligible: true)
        };
        history.ResultsByJobId[newJobId] =
            QueuedRow(newJobId, inboxItemId, attempt: 3);
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                newJobId,
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);

        await viewModel.RetryHistoryLookupAsync(
            exact,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            Visibility.Visible,
            viewModel.HistoryJobLookupNewJobVisibility);

        await viewModel.OpenHistoryLookupNewJobCommand.ExecuteAsync(null);

        Assert.Equal(jobId, Assert.Single(viewModel.HistoryJobLookupRows)
            .Source.JobId);
        Assert.Equal(jobId.ToString("D"),
            viewModel.HistoryJobLookupIdText);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.HistoryJobLookupNewJobVisibility);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryLookupNewRetryJobUnavailable),
            viewModel.HistoryJobLookupStatusMessage);
        Assert.Single(retry.Targets);
    }

    [Fact]
    public async Task New_retry_job_open_is_single_flight_and_drops_input_edits()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        Guid newJobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                inboxItemId,
                retryEligible: true)
        };
        history.ResultsByJobId[newJobId] =
            QueuedRow(newJobId, inboxItemId, attempt: 2);
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                newJobId,
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        await viewModel.RetryHistoryLookupAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);
        Assert.True(
            viewModel.OpenHistoryLookupNewJobCommand.CanExecute(null));

        history.HoldCreatedJobRead = true;
        Task opening = viewModel.OpenHistoryLookupNewJobCommand
            .ExecuteAsync(null);
        await history.CreatedJobStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsHistoryBusy);
        Assert.Equal([jobId, newJobId], history.Requests);
        Assert.False(
            viewModel.OpenHistoryLookupNewJobCommand.CanExecute(null));

        viewModel.HistoryJobLookupIdText =
            "abcdef03-2345-4678-9abc-def01234567a";
        history.CreatedJobRelease.TrySetResult();
        await opening.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.HistoryJobLookupNewJobVisibility);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupPrompt),
            viewModel.HistoryJobLookupStatusMessage);
        Assert.Single(retry.Targets);
    }

    [Fact]
    public async Task Already_active_exact_retry_does_not_offer_a_new_job()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        Guid activeJobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                inboxItemId,
                retryEligible: true)
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.AlreadyActive,
                activeJobId,
                "active",
                ProcessingCommandCode.AlreadyActive));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        await viewModel.RetryHistoryLookupAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            Visibility.Collapsed,
            viewModel.HistoryJobLookupNewJobVisibility);
        Assert.False(
            viewModel.OpenHistoryLookupNewJobCommand.CanExecute(null));
        Assert.Single(retry.Targets);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.FromResources("en-US").Get(
                    TraceFold.Media.Desktop.Localization.UiTextKey
                        .ActivityHistoryLookupRetryActiveFormat),
                activeJobId.ToString("D")),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Failed_exact_retry_does_not_offer_a_new_job()
    {
        Guid jobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: true)
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Failed,
                Guid.NewGuid(),
                "failed",
                ProcessingCommandCode.Failed));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        await viewModel.RetryHistoryLookupAsync(
            Assert.Single(viewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            Visibility.Collapsed,
            viewModel.HistoryJobLookupNewJobVisibility);
        Assert.False(
            viewModel.OpenHistoryLookupNewJobCommand.CanExecute(null));
        Assert.Single(retry.Targets);
    }

    [Fact]
    public async Task Exact_and_paged_retry_surfaces_do_not_accept_each_others_rows()
    {
        Guid jobId = Guid.NewGuid();
        Guid inboxItemId = Guid.NewGuid();
        var exactHistory = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                inboxItemId,
                retryEligible: true)
        };
        var exactRetry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel exactViewModel = CreateViewModel(
            exactHistory,
            exactRetry);
        exactViewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await exactViewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        await exactViewModel.RetryHistoryAsync(
            Assert.Single(exactViewModel.HistoryJobLookupRows),
            TestContext.Current.CancellationToken);

        Assert.Empty(exactRetry.Targets);

        Guid pagedJobId = Guid.NewGuid();
        var pagedHistory = new RecordingHistoryService(
            Page(FailedRow(
                pagedJobId,
                Guid.NewGuid(),
                retryEligible: true)));
        var pagedRetry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel pagedViewModel = CreateViewModel(
            pagedHistory,
            pagedRetry);
        await pagedViewModel.RefreshHistoryCommand.ExecuteAsync(null);

        await pagedViewModel.RetryHistoryLookupAsync(
            Assert.Single(pagedViewModel.HistoryRows),
            TestContext.Current.CancellationToken);

        Assert.Empty(pagedRetry.Targets);
    }

    [Fact]
    public async Task Changed_input_or_navigation_prevents_an_unsubmitted_exact_retry()
    {
        Guid jobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: true)
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel changed = CreateViewModel(history, retry);
        changed.HistoryJobLookupIdText = jobId.ToString("D");
        await changed.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel stale =
            Assert.Single(changed.HistoryJobLookupRows);

        changed.HistoryJobLookupIdText =
            "abcdef02-2345-4678-9abc-def012345678";
        await changed.RetryHistoryLookupAsync(
            stale,
            TestContext.Current.CancellationToken);

        Assert.Empty(retry.Targets);

        ActivityPageViewModel suspended = CreateViewModel(history, retry);
        suspended.HistoryJobLookupIdText = jobId.ToString("D");
        await suspended.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel navigating =
            Assert.Single(suspended.HistoryJobLookupRows);
        _ = suspended.SuspendForNavigation();

        await suspended.RetryHistoryLookupAsync(
            navigating,
            TestContext.Current.CancellationToken);

        Assert.Empty(retry.Targets);
    }

    [Fact]
    public async Task Second_exact_retry_click_while_first_is_pending_does_not_queue_again()
    {
        Guid jobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: true)
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued),
            deferred: true);
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);

        Task first = viewModel.RetryHistoryLookupAsync(
            exact,
            TestContext.Current.CancellationToken);
        await retry.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.RetryHistoryLookupAsync(
            exact,
            TestContext.Current.CancellationToken);

        Assert.Single(retry.Targets);
        retry.Release.TrySetResult();
        await first.WaitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Late_exact_retry_result_does_not_overwrite_new_lookup_input()
    {
        Guid jobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                Guid.NewGuid(),
                retryEligible: true)
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued),
            deferred: true);
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);

        Task retrying = viewModel.RetryHistoryLookupAsync(
            exact,
            TestContext.Current.CancellationToken);
        await retry.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.HistoryJobLookupIdText =
            "abcdef02-2345-4678-9abc-def012345678";
        retry.Release.TrySetResult();
        await retrying.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Single(retry.Targets);
        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.HistoryJobLookupNewJobVisibility);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryJobLookupPrompt),
            viewModel.HistoryJobLookupStatusMessage);
    }

    [Fact]
    public async Task Exact_job_can_show_bounded_attempt_history_for_its_inbox_item()
    {
        Guid inboxItemId = Guid.NewGuid();
        Guid firstJobId = Guid.NewGuid();
        Guid latestJobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                firstJobId,
                inboxItemId,
                retryEligible: false),
            InboxHistory = new(
                [
                    QueuedRow(latestJobId, inboxItemId, attempt: 2),
                    FailedRow(
                        firstJobId,
                        inboxItemId,
                        retryEligible: false)
                ],
                HasMore: false,
                [])
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = firstJobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);

        await viewModel.ViewHistoryLookupInboxAttemptsAsync(
            exact,
            TestContext.Current.CancellationToken);

        Assert.Same(
            exact,
            Assert.Single(viewModel.HistoryJobLookupRows));
        Assert.Equal(
            [latestJobId, firstJobId],
            viewModel.HistoryInboxItemAttempts
                .Select(row => row.Source.JobId));
        Assert.Equal(
            [2, 1],
            viewModel.HistoryInboxItemAttempts
                .Select(row => row.Source.Attempt));
        Assert.True(viewModel.HasHistoryInboxItemHistory);
        Assert.Equal(
            [inboxItemId],
            history.InboxHistoryPageRequests
                .Select(request => request.InboxItemId));
        Assert.Empty(retry.Targets);
    }

    [Fact]
    public async Task Inbox_item_history_load_more_appends_the_exact_next_page()
    {
        Guid inboxItemId = Guid.NewGuid();
        Guid exactJobId = Guid.NewGuid();
        PreprocessingHistoryRow[] firstRows = Enumerable.Range(0, 50)
            .Select(index => QueuedRow(
                NewJobId(index),
                inboxItemId,
                attempt: 60 - index))
            .ToArray();
        PreprocessingHistoryInboxItemCursor firstCursor = new(
            "job-lookup-test",
            inboxItemId,
            firstRows[^1].StoredAttempt ?? firstRows[^1].Attempt,
            firstRows[^1].NormalizedQueuedAtUtcTicks,
            firstRows[^1].StoredJobId);
        PreprocessingHistoryInboxItemPage firstPage = new(
            firstRows,
            HasMore: true,
            firstCursor,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);
        PreprocessingHistoryRow older =
            QueuedRow(Guid.NewGuid(), inboxItemId, attempt: 1);
        PreprocessingHistoryInboxItemPage secondPage = new(
            [older],
            HasMore: false,
            NextCursor: null,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                exactJobId,
                inboxItemId,
                retryEligible: false),
            InboxHistoryPageReader = (request, _) =>
                Task.FromResult(
                    request.Cursor is null ? firstPage : secondPage)
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = exactJobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);

        await viewModel.ViewHistoryLookupInboxAttemptsAsync(
            exact,
            TestContext.Current.CancellationToken);

        Assert.Equal(50, viewModel.HistoryInboxItemAttempts.Count);
        Assert.True(viewModel.HasMoreHistoryInboxItemAttempts);
        Assert.Equal(
            Visibility.Visible,
            viewModel.HistoryInboxItemMoreVisibility);
        Assert.True(
            viewModel.CanLoadMoreHistoryInboxItemAttempts);

        await viewModel.LoadMoreHistoryInboxItemAttemptsCommand
            .ExecuteAsync(null);

        Assert.Equal(51, viewModel.HistoryInboxItemAttempts.Count);
        Assert.Equal(
            older.JobId,
            viewModel.HistoryInboxItemAttempts[^1].Source.JobId);
        Assert.False(viewModel.HasMoreHistoryInboxItemAttempts);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.HistoryInboxItemMoreVisibility);
        Assert.False(
            viewModel.CanLoadMoreHistoryInboxItemAttempts);
        Assert.Equal(
            [null, firstCursor],
            history.InboxHistoryPageRequests
                .Select(request => request.Cursor));
    }

    [Fact]
    public async Task Inbox_item_history_load_more_failure_keeps_rows_and_cursor_for_retry()
    {
        Guid inboxItemId = Guid.NewGuid();
        Guid exactJobId = Guid.NewGuid();
        PreprocessingHistoryRow[] firstRows = Enumerable.Range(0, 50)
            .Select(index => QueuedRow(
                NewJobId(index),
                inboxItemId,
                attempt: 60 - index))
            .ToArray();
        PreprocessingHistoryInboxItemCursor firstCursor = new(
            "job-lookup-test",
            inboxItemId,
            firstRows[^1].StoredAttempt ?? firstRows[^1].Attempt,
            firstRows[^1].NormalizedQueuedAtUtcTicks,
            firstRows[^1].StoredJobId);
        PreprocessingHistoryInboxItemPage firstPage = new(
            firstRows,
            HasMore: true,
            firstCursor,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);
        PreprocessingHistoryInboxItemPage secondPage = new(
            [QueuedRow(Guid.NewGuid(), inboxItemId, attempt: 1)],
            HasMore: false,
            NextCursor: null,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);
        int continuedReads = 0;
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                exactJobId,
                inboxItemId,
                retryEligible: false),
            InboxHistoryPageReader = (request, _) =>
            {
                if (request.Cursor is null)
                    return Task.FromResult(firstPage);
                if (Interlocked.Increment(ref continuedReads) == 1)
                    throw new IOException("synthetic older-page failure");
                return Task.FromResult(secondPage);
            }
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = exactJobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);
        await viewModel.ViewHistoryLookupInboxAttemptsAsync(
            exact,
            TestContext.Current.CancellationToken);

        await viewModel.LoadMoreHistoryInboxItemAttemptsCommand
            .ExecuteAsync(null);

        Assert.Equal(50, viewModel.HistoryInboxItemAttempts.Count);
        Assert.True(viewModel.HasMoreHistoryInboxItemAttempts);
        Assert.True(
            viewModel.CanLoadMoreHistoryInboxItemAttempts);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryInboxItemLoadMoreFailed),
            viewModel.HistoryInboxItemAttemptStatusMessage);

        await viewModel.LoadMoreHistoryInboxItemAttemptsCommand
            .ExecuteAsync(null);

        Assert.Equal(51, viewModel.HistoryInboxItemAttempts.Count);
        Assert.False(viewModel.HasMoreHistoryInboxItemAttempts);
        Assert.Equal(2, continuedReads);
    }

    [Fact]
    public async Task
        Inbox_item_history_original_cursor_response_keeps_rows_and_retry_cursor()
    {
        Guid inboxItemId = Guid.NewGuid();
        Guid exactJobId = Guid.NewGuid();
        PreprocessingHistoryRow[] firstRows = Enumerable.Range(0, 50)
            .Select(index => QueuedRow(
                NewJobId(index),
                inboxItemId,
                attempt: 60 - index))
            .ToArray();
        string[] firstIds = firstRows
            .Select(row => row.StoredJobId)
            .ToArray();
        PreprocessingHistoryInboxItemCursor firstCursor = new(
            "job-lookup-test",
            inboxItemId,
            firstRows[^1].StoredAttempt ?? firstRows[^1].Attempt,
            firstRows[^1].NormalizedQueuedAtUtcTicks,
            firstRows[^1].StoredJobId);
        PreprocessingHistoryInboxItemPage firstPage = new(
            firstRows,
            HasMore: true,
            firstCursor,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);
        PreprocessingHistoryRow older =
            QueuedRow(Guid.NewGuid(), inboxItemId, attempt: 1);
        PreprocessingHistoryInboxItemPage nonAdvancingPage = new(
            [older],
            HasMore: true,
            firstCursor,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);
        PreprocessingHistoryInboxItemPage validSecondPage = new(
            [older],
            HasMore: false,
            NextCursor: null,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);
        int continuedReads = 0;
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                exactJobId,
                inboxItemId,
                retryEligible: false),
            InboxHistoryPageReader = (request, _) =>
            {
                if (request.Cursor is null)
                    return Task.FromResult(firstPage);
                return Interlocked.Increment(ref continuedReads) == 1
                    ? Task.FromResult(nonAdvancingPage)
                    : Task.FromResult(validSecondPage);
            }
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = exactJobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);
        await viewModel.ViewHistoryLookupInboxAttemptsAsync(
            exact,
            TestContext.Current.CancellationToken);

        await viewModel.LoadMoreHistoryInboxItemAttemptsCommand
            .ExecuteAsync(null);

        Assert.Equal(
            firstIds,
            viewModel.HistoryInboxItemAttempts
                .Select(row => row.Source.StoredJobId));
        Assert.Equal(50, viewModel.HistoryInboxItemAttempts.Count);
        Assert.True(viewModel.HasMoreHistoryInboxItemAttempts);
        Assert.True(viewModel.CanLoadMoreHistoryInboxItemAttempts);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryInboxItemLoadMoreFailed),
            viewModel.HistoryInboxItemAttemptStatusMessage);

        await viewModel.LoadMoreHistoryInboxItemAttemptsCommand
            .ExecuteAsync(null);

        Assert.Equal(51, viewModel.HistoryInboxItemAttempts.Count);
        Assert.Equal(
            older.JobId,
            viewModel.HistoryInboxItemAttempts[^1].Source.JobId);
        Assert.False(viewModel.HasMoreHistoryInboxItemAttempts);
        Assert.False(viewModel.CanLoadMoreHistoryInboxItemAttempts);
        Assert.Equal(2, continuedReads);
        Assert.Equal(
            [null, firstCursor, firstCursor],
            history.InboxHistoryPageRequests
                .Select(request => request.Cursor));
    }

    [Fact]
    public async Task Late_inbox_item_history_page_does_not_cross_input_change()
    {
        Guid inboxItemId = Guid.NewGuid();
        Guid exactJobId = Guid.NewGuid();
        PreprocessingHistoryRow[] firstRows = Enumerable.Range(0, 50)
            .Select(index => QueuedRow(
                NewJobId(index),
                inboxItemId,
                attempt: 60 - index))
            .ToArray();
        PreprocessingHistoryInboxItemCursor firstCursor = new(
            "job-lookup-test",
            inboxItemId,
            firstRows[^1].StoredAttempt ?? firstRows[^1].Attempt,
            firstRows[^1].NormalizedQueuedAtUtcTicks,
            firstRows[^1].StoredJobId);
        PreprocessingHistoryInboxItemPage firstPage = new(
            firstRows,
            HasMore: true,
            firstCursor,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);
        var continuedStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var continuedRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                exactJobId,
                inboxItemId,
                retryEligible: false),
            InboxHistoryPageReader = async (request, cancellationToken) =>
            {
                if (request.Cursor is null)
                    return firstPage;
                continuedStarted.TrySetResult();
                await continuedRelease.Task.WaitAsync(cancellationToken);
                return new PreprocessingHistoryInboxItemPage(
                    [QueuedRow(
                        Guid.NewGuid(),
                        inboxItemId,
                        attempt: 1)],
                    HasMore: false,
                    NextCursor: null,
                    PreprocessingHistoryPageCoverage.CompletePage,
                    []);
            }
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = exactJobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);
        await viewModel.ViewHistoryLookupInboxAttemptsAsync(
            exact,
            TestContext.Current.CancellationToken);

        Task loading = viewModel.LoadMoreHistoryInboxItemAttemptsCommand
            .ExecuteAsync(null);
        await continuedStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.HistoryJobLookupIdText =
            "abcdef02-2345-4678-9abc-def012345678";
        continuedRelease.TrySetResult();
        await loading.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Empty(viewModel.HistoryInboxItemAttempts);
        Assert.False(viewModel.HasHistoryInboxItemHistory);
        Assert.False(viewModel.HasMoreHistoryInboxItemAttempts);
    }

    [Fact]
    public async Task Late_inbox_history_does_not_cross_changed_job_selection()
    {
        Guid inboxItemId = Guid.NewGuid();
        Guid jobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                inboxItemId,
                retryEligible: false),
            HoldInboxHistory = true,
            InboxHistory = new(
                [QueuedRow(Guid.NewGuid(), inboxItemId, attempt: 2)],
                HasMore: false,
                [])
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);

        Task reading = viewModel.ViewHistoryLookupInboxAttemptsAsync(
            exact,
            TestContext.Current.CancellationToken);
        await history.InboxHistoryStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.HistoryJobLookupIdText =
            "abcdef02-2345-4678-9abc-def012345678";
        history.InboxHistoryRelease.TrySetResult();
        await reading.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.Empty(viewModel.HistoryInboxItemAttempts);
        Assert.False(viewModel.HasHistoryInboxItemHistory);
        Assert.Equal(string.Empty,
            viewModel.HistoryInboxItemAttemptStatusMessage);
    }

    [Fact]
    public async Task Inbox_history_failure_is_distinct_from_an_empty_result()
    {
        Guid inboxItemId = Guid.NewGuid();
        Guid jobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Result = FailedRow(
                jobId,
                inboxItemId,
                retryEligible: false),
            InboxHistoryFailure = new IOException(
                "inbox history unavailable")
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");
        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel exact =
            Assert.Single(viewModel.HistoryJobLookupRows);

        await viewModel.ViewHistoryLookupInboxAttemptsAsync(
            exact,
            TestContext.Current.CancellationToken);

        Assert.Same(
            exact,
            Assert.Single(viewModel.HistoryJobLookupRows));
        Assert.Empty(viewModel.HistoryInboxItemAttempts);
        Assert.False(viewModel.HasHistoryInboxItemHistory);
        Assert.Equal(
            UiStringTestData.FromResources("en-US").Get(
                TraceFold.Media.Desktop.Localization.UiTextKey
                    .ActivityHistoryInboxItemFailed),
            viewModel.HistoryInboxItemAttemptStatusMessage);
    }

    [Fact]
    public async Task Lookup_read_failure_leaves_no_retry_surface_or_write()
    {
        Guid jobId = Guid.NewGuid();
        var history = new LookupHistoryService
        {
            Failure = new IOException("history unavailable")
        };
        var retry = new RecordingRetryCommand(
            new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "queued",
                ProcessingCommandCode.Queued));
        ActivityPageViewModel viewModel = CreateViewModel(history, retry);
        viewModel.HistoryJobLookupIdText = jobId.ToString("D");

        await viewModel.LookupProcessingHistoryJobCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.HistoryJobLookupRows);
        Assert.False(viewModel.HasHistoryJobLookupResult);
        Assert.Empty(retry.Targets);
    }

    private static ActivityPageViewModel CreateViewModel(
        IPreprocessingHistoryService history,
        IProcessingHistoryRetryCommand retry,
        IUiWriteGate? uiWrites = null,
        ISearchNavigationAdapter? navigation = null,
        IPreprocessingHistoryOutputOpener? outputOpener = null)
    {
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup)
        {
            SelectedPageKey = "activity"
        };
        var viewModel = new ActivityPageViewModel(
            new EmptyActivityService(),
            navigation ?? new EmptyNavigationAdapter(),
            UiStringTestData.FromResources("en-US"),
            shell,
            history,
            outputOpener: outputOpener,
            processingRetry: retry,
            uiWrites: uiWrites);
        viewModel.ResumeForNavigation();
        return viewModel;
    }

    private static PreprocessingHistoryPage Page(
        params PreprocessingHistoryRow[] rows) =>
        new(
            rows,
            HasMore: false,
            NextCursor: null,
            PreprocessingHistoryPageCoverage.CompletePage,
            []);

    private static PreprocessingHistoryRow FailedRow(
        Guid jobId,
        Guid inboxItemId,
        bool retryEligible) =>
        Row(
            jobId,
            inboxItemId,
            PreprocessingHistoryState.Failed,
            attempt: 1,
            isRetryable: retryEligible,
            retryEligible: retryEligible);

    private static PreprocessingHistoryRow SucceededRow(
        Guid jobId,
        Guid inboxItemId,
        PreprocessingHistoryOutput output) =>
        Row(
            jobId,
            inboxItemId,
            PreprocessingHistoryState.Succeeded,
            attempt: 1,
            isRetryable: false,
            retryEligible: false) with
        {
            Output = output
        };

    private static PreprocessingHistoryRow QueuedRow(
        Guid jobId,
        Guid inboxItemId,
        int attempt) =>
        Row(
            jobId,
            inboxItemId,
            PreprocessingHistoryState.Queued,
            attempt,
            isRetryable: false,
            retryEligible: false);

    private static Guid NewJobId(int index) =>
        Guid.Parse($"10000000-0000-0000-0000-{index + 1:D12}");

    private static PreprocessingHistoryRow Row(
        Guid jobId,
        Guid inboxItemId,
        PreprocessingHistoryState state,
        int attempt,
        bool isRetryable,
        bool retryEligible)
    {
        DateTimeOffset queued = DateTimeOffset.UtcNow;
        return new PreprocessingHistoryRow(
            jobId,
            jobId.ToString("D"),
            inboxItemId,
            "retry-fixture.mp4",
            state,
            attempt,
            null,
            state == PreprocessingHistoryState.Queued ? 0 : 100,
            state == PreprocessingHistoryState.Failed
                ? "processing.ffmpeg_failed"
                : null,
            isRetryable,
            queued.ToString("O"),
            queued.UtcTicks,
            queued,
            queued,
            queued,
            null,
            [])
        {
            RetryEligible = retryEligible
        };
    }

    private static PreprocessingHistoryOutput Output()
    {
        DateTimeOffset lastWrite = DateTimeOffset.UtcNow;
        return new(
            "retry-fixture-output.mp4",
            4096,
            lastWrite.ToString("O"),
            lastWrite,
            new string('A', 64),
            TimeSpan.FromSeconds(5).Ticks,
            HasVideo: true,
            HasAudio: true,
            IsValid: true);
    }

    private sealed class RecordingOutputOpener
        : IPreprocessingHistoryOutputOpener
    {
        private readonly object _sync = new();
        private readonly List<PreprocessingHistoryOutputLocationRequest>
            _requests = [];

        public bool Hold { get; init; }

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<PreprocessingHistoryOutputLocationRequest>
            Requests
        {
            get
            {
                lock (_sync)
                    return _requests.ToArray();
            }
        }

        public async Task<PreprocessingHistoryOutputOpenResult> OpenAsync(
            PreprocessingHistoryOutputLocationRequest request,
            Func<bool> isCurrent,
            CancellationToken cancellationToken)
        {
            lock (_sync)
                _requests.Add(request);
            Started.TrySetResult();
            if (Hold)
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            if (!isCurrent())
            {
                return new(
                    PreprocessingHistoryOutputOpenOutcome.Stale);
            }
            return new(
                PreprocessingHistoryOutputOpenOutcome.HandedOff);
        }
    }

    private sealed class RecordingHistoryService(
        params PreprocessingHistoryPage[] pages)
        : IPreprocessingHistoryService
    {
        private int _reads;

        public string ServiceBinding { get; } = "retry-test";

        public int ReadCount => Volatile.Read(ref _reads);

        public Task<PreprocessingHistoryPage> ReadPageAsync(
            PreprocessingHistoryPageRequest request,
            CancellationToken cancellationToken)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            int index = Math.Min(
                Interlocked.Increment(ref _reads) - 1,
                pages.Length - 1);
            return Task.FromResult(pages[index]);
        }

        public Task<PreprocessingHistoryRow?> FindByJobIdAsync(
            Guid jobId,
            CancellationToken cancellationToken)
        {
            _ = jobId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<PreprocessingHistoryRow?>(null);
        }

        public Task<PreprocessingHistoryInboxItemHistory>
            FindByInboxItemIdAsync(
                Guid inboxItemId,
                CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new PreprocessingHistoryInboxItemHistory(
                    [],
                    HasMore: false,
                    []));
        }

        public bool TrySealForShutdown() => true;

        public ValueTask<PreprocessingHistoryCloseObservation>
            CloseForShutdownAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(
                new PreprocessingHistoryCloseObservation(
                    Confirmed: true,
                    PreprocessingHistoryCloseCode.Confirmed,
                    []));
    }

    private sealed class GatedHistoryService(
        PreprocessingHistoryPage first,
        PreprocessingHistoryPage second)
        : IPreprocessingHistoryService
    {
        private readonly List<PreprocessingHistoryPageRequest> _requests =
            [];
        private int _reads;

        public string ServiceBinding { get; } = "filter-test";

        public IReadOnlyList<PreprocessingHistoryPageRequest> Requests
        {
            get
            {
                lock (_requests)
                {
                    return _requests.ToArray();
                }
            }
        }

        public TaskCompletionSource FirstStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource SecondStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseFirst { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseSecond { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PreprocessingHistoryPage> ReadPageAsync(
            PreprocessingHistoryPageRequest request,
            CancellationToken cancellationToken)
        {
            int index = Interlocked.Increment(ref _reads) - 1;
            lock (_requests)
            {
                _requests.Add(request);
            }
            if (index == 0)
            {
                FirstStarted.TrySetResult();
                await ReleaseFirst.Task.WaitAsync(cancellationToken);
                return first;
            }
            if (index == 1)
            {
                SecondStarted.TrySetResult();
                await ReleaseSecond.Task.WaitAsync(cancellationToken);
                return second;
            }
            throw new InvalidOperationException("Unexpected history read.");
        }

        public Task<PreprocessingHistoryRow?> FindByJobIdAsync(
            Guid jobId,
            CancellationToken cancellationToken)
        {
            _ = jobId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<PreprocessingHistoryRow?>(null);
        }

        public Task<PreprocessingHistoryInboxItemHistory>
            FindByInboxItemIdAsync(
                Guid inboxItemId,
                CancellationToken cancellationToken)
        {
            _ = inboxItemId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new PreprocessingHistoryInboxItemHistory(
                    [],
                    HasMore: false,
                    []));
        }

        public bool TrySealForShutdown() => true;

        public ValueTask<PreprocessingHistoryCloseObservation>
            CloseForShutdownAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(
                new PreprocessingHistoryCloseObservation(
                    Confirmed: true,
                    PreprocessingHistoryCloseCode.Confirmed,
                    []));
    }

    private sealed class RecordingRetryCommand(
        ProcessingCommandResult result,
        bool deferred = false)
        : IProcessingHistoryRetryCommand
    {
        public List<ProcessingRetryTarget> Targets { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProcessingCommandResult> RetryHistoryAsync(
            ProcessingRetryTarget target,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Targets.Add(target);
            Tokens.Add(cancellationToken);
            Started.TrySetResult();
            return deferred
                ? AwaitReleaseAsync()
                : Task.FromResult(result);
        }

        private async Task<ProcessingCommandResult> AwaitReleaseAsync()
        {
            await Release.Task;
            return result;
        }
    }

    private sealed class LookupHistoryService
        : IPreprocessingHistoryService
    {
        private readonly List<Guid> _requests = [];
        private readonly List<Guid> _inboxHistoryRequests = [];
        private readonly List<PreprocessingHistoryInboxItemPageRequest>
            _inboxHistoryPageRequests = [];
        private readonly Queue<PreprocessingHistoryInboxItemPage>
            _inboxHistoryPages = [];

        public string ServiceBinding { get; } = "job-lookup-test";

        public PreprocessingHistoryRow? Result { get; set; }

        public Dictionary<Guid, PreprocessingHistoryRow?>
            ResultsByJobId { get; } = [];

        public Exception? Failure { get; set; }

        public PreprocessingHistoryInboxItemHistory InboxHistory { get; set; } =
            new([], HasMore: false, []);

        public Exception? InboxHistoryFailure { get; set; }

        public Func<
            PreprocessingHistoryInboxItemPageRequest,
            CancellationToken,
            Task<PreprocessingHistoryInboxItemPage>>?
            InboxHistoryPageReader { get; set; }

        public bool Hold { get; set; }

        public bool HoldInboxHistory { get; set; }
        public bool HoldCreatedJobRead { get; set; }

        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource InboxHistoryStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource InboxHistoryRelease { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CreatedJobStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CreatedJobRelease { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<Guid> Requests
        {
            get
            {
                lock (_requests)
                    return _requests.ToArray();
            }
        }

        public IReadOnlyList<Guid> InboxHistoryRequests
        {
            get
            {
                lock (_requests)
                    return _inboxHistoryRequests.ToArray();
            }
        }

        public IReadOnlyList<PreprocessingHistoryInboxItemPageRequest>
            InboxHistoryPageRequests
        {
            get
            {
                lock (_requests)
                    return _inboxHistoryPageRequests.ToArray();
            }
        }

        public void QueueInboxHistoryPage(
            PreprocessingHistoryInboxItemPage page)
        {
            ArgumentNullException.ThrowIfNull(page);
            lock (_requests)
                _inboxHistoryPages.Enqueue(page);
        }

        public Task<PreprocessingHistoryPage> ReadPageAsync(
            PreprocessingHistoryPageRequest request,
            CancellationToken cancellationToken)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Page());
        }

        public async Task<PreprocessingHistoryRow?> FindByJobIdAsync(
            Guid jobId,
            CancellationToken cancellationToken)
        {
            lock (_requests)
                _requests.Add(jobId);
            Started.TrySetResult();
            if (Hold)
                await Release.Task.WaitAsync(cancellationToken);
            if (HoldCreatedJobRead)
            {
                HoldCreatedJobRead = false;
                CreatedJobStarted.TrySetResult();
                await CreatedJobRelease.Task.WaitAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null)
                throw Failure;
            return ResultsByJobId.TryGetValue(
                jobId,
                out PreprocessingHistoryRow? result)
                ? result
                : Result;
        }

        public async Task<PreprocessingHistoryInboxItemHistory>
            FindByInboxItemIdAsync(
                Guid inboxItemId,
                CancellationToken cancellationToken)
        {
            lock (_requests)
                _inboxHistoryRequests.Add(inboxItemId);
            InboxHistoryStarted.TrySetResult();
            if (HoldInboxHistory)
            {
                await InboxHistoryRelease.Task.WaitAsync(
                    cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (InboxHistoryFailure is not null)
                throw InboxHistoryFailure;
            return InboxHistory;
        }

        public async Task<PreprocessingHistoryInboxItemPage>
            ReadInboxItemPageAsync(
                PreprocessingHistoryInboxItemPageRequest request,
                CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            lock (_requests)
                _inboxHistoryPageRequests.Add(request);
            InboxHistoryStarted.TrySetResult();
            if (HoldInboxHistory)
            {
                await InboxHistoryRelease.Task.WaitAsync(
                    cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (InboxHistoryFailure is not null)
                throw InboxHistoryFailure;
            if (InboxHistoryPageReader is not null)
            {
                return await InboxHistoryPageReader(
                    request,
                    cancellationToken);
            }

            PreprocessingHistoryInboxItemPage? queued = null;
            lock (_requests)
            {
                _inboxHistoryPages.TryDequeue(out queued);
            }
            if (queued is not null)
                return queued;

            if (request.Cursor is not null)
            {
                throw new InvalidOperationException(
                    "No continued Inbox history page was configured.");
            }
            PreprocessingHistoryRow[] rows = InboxHistory.Rows
                .Take(request.PageSize)
                .ToArray();
            bool hasMore = InboxHistory.HasMore
                || InboxHistory.Rows.Count > request.PageSize;
            PreprocessingHistoryInboxItemCursor? nextCursor =
                hasMore && rows.Length != 0
                    ? new(
                        ServiceBinding,
                        request.InboxItemId,
                        rows[^1].StoredAttempt ?? rows[^1].Attempt,
                        rows[^1].NormalizedQueuedAtUtcTicks,
                        rows[^1].StoredJobId)
                    : null;
            return new(
                Array.AsReadOnly(rows),
                hasMore,
                nextCursor,
                rows.Any(row =>
                        row.IssueCodes is null
                        || row.IssueCodes.Count != 0
                        || row.State == PreprocessingHistoryState.Unknown)
                    ? PreprocessingHistoryPageCoverage.PartialPage
                    : PreprocessingHistoryPageCoverage.CompletePage,
                InboxHistory.Issues);
        }

        public bool TrySealForShutdown() => true;

        public ValueTask<PreprocessingHistoryCloseObservation>
            CloseForShutdownAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(
                new PreprocessingHistoryCloseObservation(
                    Confirmed: true,
                    PreprocessingHistoryCloseCode.Confirmed,
                    []));
    }

    private sealed class ClosedWriteGate : IUiWriteGate
    {
        public IMediaOperationLease Begin(CancellationToken cancellationToken) =>
            throw new MediaOperationRejectedException();

        public void StopAccepting()
        {
        }
    }

    private sealed class OpenWriteGate(CancellationToken token) : IUiWriteGate
    {
        public int DisposeCount { get; private set; }

        public IMediaOperationLease Begin(CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            return new RecordingLease(token, () => DisposeCount++);
        }

        public void StopAccepting()
        {
        }

        private sealed class RecordingLease(
            CancellationToken token,
            Action dispose) : IMediaOperationLease
        {
            public CancellationToken CancellationToken => token;

            public ValueTask DisposeAsync()
            {
                dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class EmptyActivityService : ICurrentActivityService
    {
        public Task<CurrentActivitySnapshot> RefreshAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new CurrentActivitySnapshot(
                CurrentActivityStatus.Succeeded,
                [],
                new BackgroundWorkSummary(0, 0, 0, 0, 0),
                CurrentActivityReadStatus.Succeeded,
                CurrentActivityReadStatus.Succeeded,
                HasMoreInboxItems: false,
                Issues: []));
        }
    }

    private sealed class RecordingNavigationAdapter
        : ISearchNavigationAdapter
    {
        private readonly List<Guid> _inboxTargets = [];

        public bool Hold { get; init; }

        public IReadOnlyList<Guid> InboxTargets
        {
            get
            {
                lock (_inboxTargets)
                    return _inboxTargets.ToArray();
            }
        }

        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.Opened));

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing));

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing));

        public Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.Opened));

        public async Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            lock (_inboxTargets)
                _inboxTargets.Add(inboxItemId);
            Started.TrySetResult();
            if (Hold)
                await Release.Task.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new SearchNavigationResult(
                SearchNavigationOutcome.Opened);
        }
    }

    private sealed class EmptyNavigationAdapter : ISearchNavigationAdapter
    {
        public Task<SearchNavigationResult> OpenSearchPageAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.Opened));

        public Task<SearchNavigationResult> OpenResultAsync(
            UnifiedSearchItem item,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing));

        public Task<SearchNavigationResult> OpenGroupAsync(
            string query,
            UnifiedSearchGroupKind group,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.TargetMissing));

        public Task<SearchNavigationResult> OpenActivityPageAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.Opened));

        public Task<SearchNavigationResult> OpenInboxItemAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SearchNavigationResult(
                SearchNavigationOutcome.Opened));
    }
}
