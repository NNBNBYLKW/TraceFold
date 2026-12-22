using System.Globalization;
using TraceFold.Media.Application.Activity;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Domain.Processing;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed partial class InboxViewModelTests
{
    [Fact]
    public void Row_accessible_name_is_deterministic_and_uses_the_fixed_file_name()
    {
        var card = new InboxCardViewModel(new InboxCardDto(
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            "paired.mp4",
            "paired.mp4",
            MediaKind.Video,
            InboxItemState.RequiresProcessing,
            "等待前置处理",
            false),
            UiStringTestData.Inbox());

        Assert.Equal(
            "Inbox file paired.mp4, status Requires preprocessing",
            card.AccessibleName);
    }

    [Fact]
    public void Row_raises_property_changed_when_display_name_or_status_changes()
    {
        var card = new InboxCardViewModel(new InboxCardDto(
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            "paired.mp4",
            "paired.mp4",
            MediaKind.Video,
            InboxItemState.RequiresProcessing,
            "等待前置处理",
            false),
            UiStringTestData.Inbox());
        List<string?> changed = [];
        card.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        card.Update(card.Card with
        {
            DisplayName = "重命名.mp4",
            State = InboxItemState.ReadyToTag,
            StatusText = "可入库",
        });

        Assert.Contains(nameof(InboxCardViewModel.DisplayName), changed);
        Assert.Contains(nameof(InboxCardViewModel.StatusText), changed);
        Assert.Contains(nameof(InboxCardViewModel.AccessibleName), changed);
        Assert.Equal(
            "Inbox file 重命名.mp4, status Ready to ingest",
            card.AccessibleName);
    }

    [Fact]
    public async Task Search_reload_and_selection_flushes_previous_metadata()
    {
        var query = new RecordingInboxQuery();
        var metadataGateway = new RecordingMetadataGateway();
        var metadata = new MetadataEditorViewModel(
            metadataGateway,
            new BlockingDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        InboxViewModel viewModel = CreateViewModel(query, metadata);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        viewModel.SearchText = "杭州";
        await viewModel.ApplyFiltersAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);
        metadata.DisplayName = "unsaved";
        await viewModel.SelectAsync(
            viewModel.Items[1],
            TestContext.Current.CancellationToken);

        Assert.Equal("杭州", query.LastQuery!.Search);
        Assert.Equal(query.Cards[0].Id, Assert.Single(metadataGateway.SavedOwners).Id);
        Assert.Equal(query.Cards[1].Id, metadata.Owner!.Id);
    }

    [Fact]
    public async Task History_navigation_persists_dirty_A_and_loads_exact_clean_B()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var metadataGateway = new HistoryDirtyMetadataGateway(
            query.Cards[0].Id,
            "Item A",
            query.Cards[1].Id,
            "Item B");
        var metadata = new MetadataEditorViewModel(
            metadataGateway,
            new BlockingDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        InboxViewModel inbox = CreateViewModel(
            query,
            metadata,
            strings: UiStringTestData.FromResources("zh-Hans"));
        await inbox.LoadAsync(token);

        Guid itemA = query.Cards[0].Id;
        Guid itemB = query.Cards[1].Id;
        await inbox.SelectAsync(
            inbox.Items.Single(item => item.Id == itemA),
            token);
        const string marker = "D4-脏编辑保留-A";
        metadata.DisplayName = marker;
        Assert.True(metadata.HasPendingChanges);

        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup)
        {
            SelectedPageKey = "activity",
        };
        var registry = new MetadataEditorRegistry();
        registry.Register(metadata);
        var targetSelection = new SearchTargetSelection(
            (_, _) => Task.FromResult<
                LibraryProgrammaticSelectionRequest?>(null),
            inbox.OpenSearchTargetAsync,
            (_, _, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            inbox.OpenSearchListingAsync,
            (_, _, _) => Task.CompletedTask);
        var navigation = new SearchNavigationAdapter(
            registry,
            new UiWriteGate(new MediaOperationCoordinator()),
            shell,
            targetSelection);
        var activity = new ActivityPageViewModel(
            new UnusedCurrentActivityService(),
            navigation,
            UiStringTestData.FromResources("zh-Hans"),
            shell);
        activity.ResumeForNavigation();
        PreprocessingHistoryRowViewModel historyRow = HistoryRow(itemB);
        activity.HistoryRows.Add(historyRow);

        await activity.OpenHistoryInboxAsync(historyRow, token);

        Assert.Equal(itemA, Assert.Single(metadataGateway.SavedOwners).Id);
        Assert.Equal(1, metadataGateway.SaveCount);
        Assert.Equal(marker, metadataGateway.DisplayNameFor(itemA));
        Assert.Equal("Item B", metadataGateway.DisplayNameFor(itemB));
        Assert.Equal(itemB, inbox.SelectedItem?.Id);
        Assert.Equal(itemB, inbox.Inspector.InboxItemId);
        Assert.Equal("Item B", metadata.DisplayName);
        Assert.False(metadata.HasPendingChanges);

        await inbox.SelectAsync(
            inbox.Items.Single(item => item.Id == itemA),
            token);

        Assert.Equal(itemA, inbox.SelectedItem?.Id);
        Assert.Equal(itemA, inbox.Inspector.InboxItemId);
        Assert.Equal(marker, metadata.DisplayName);
        Assert.Equal(1, metadataGateway.SaveCount);
        Assert.DoesNotContain(marker, metadataGateway.DisplayNameFor(itemB));
    }

    [Fact]
    public async Task History_lookup_navigation_requires_the_exact_persisted_inbox_details()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using InboxLookupSqliteFixture fixture =
            await InboxLookupSqliteFixture.CreateAsync();
        await fixture.SeedProcessingHistoryAsync(54, token);

        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");
        var inboxQuery = new InboxQueryService(
            new EfInboxQueryStore(fixture.Factory));
        var metadata = new MetadataEditorViewModel(
            new MetadataEditorService(
                new EfMetadataStore(fixture.Factory)),
            new ImmediateDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        InboxViewModel inbox = CreateViewModel(
            inboxQuery,
            metadata,
            strings: strings);

        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(StartupState.Ready, "ready", []));
        var shell = new ShellViewModel(startup)
        {
            SelectedPageKey = "activity",
        };
        var targetSelection = new SearchTargetSelection(
            (_, _) => Task.FromResult<
                LibraryProgrammaticSelectionRequest?>(null),
            inbox.OpenSearchTargetAsync,
            (_, _, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            inbox.OpenSearchListingAsync,
            (_, _, _) => Task.CompletedTask);
        var navigation = new SearchNavigationAdapter(
            new MetadataEditorRegistry(),
            new UiWriteGate(new MediaOperationCoordinator()),
            shell,
            targetSelection);
        var history = new PreprocessingHistoryService(
            new EfPreprocessingHistoryQueryStore(
                fixture.DiagnosticFactory));
        var activity = new ActivityPageViewModel(
            new UnusedCurrentActivityService(),
            navigation,
            strings,
            shell,
            history);
        activity.ResumeForNavigation();

        Guid targetJobId = InboxLookupSqliteFixture.TargetJobId;
        activity.HistoryJobLookupIdText = targetJobId.ToString("D");
        await activity.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel targetRow =
            Assert.Single(activity.HistoryJobLookupRows);

        await activity.OpenHistoryLookupInboxAsync(targetRow, token);

        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.Null(inbox.Inspector.InboxItemId);

        await fixture.SeedInboxDetailsAsync(token);
        await activity.OpenHistoryLookupInboxAsync(targetRow, token);

        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Equal(
            InboxLookupSqliteFixture.TargetInboxId,
            inbox.SelectedItem?.Id);
        Assert.Equal(
            InboxLookupSqliteFixture.TargetInboxId,
            inbox.Inspector.InboxItemId);
        Assert.Equal("processing.ffmpeg_failed", inbox.Inspector.ErrorCode);

        shell.SelectedPageKey = "activity";
        activity.ResumeForNavigation();
        activity.HistoryJobLookupIdText =
            InboxLookupSqliteFixture.ControlJobId.ToString("D");
        await activity.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel controlRow =
            Assert.Single(activity.HistoryJobLookupRows);
        await activity.OpenHistoryLookupInboxAsync(controlRow, token);

        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Equal(
            InboxLookupSqliteFixture.ControlInboxId,
            inbox.SelectedItem?.Id);
        Assert.Equal(
            InboxLookupSqliteFixture.ControlInboxId,
            inbox.Inspector.InboxItemId);
        Assert.Equal("processing.decoy_failed", inbox.Inspector.ErrorCode);

        await fixture.MarkInboxCompletedAsync(
            InboxLookupSqliteFixture.TargetInboxId,
            token);
        shell.SelectedPageKey = "activity";
        activity.ResumeForNavigation();
        activity.HistoryJobLookupIdText = targetJobId.ToString("D");
        await activity.LookupProcessingHistoryJobCommand.ExecuteAsync(null);
        PreprocessingHistoryRowViewModel staleTargetRow =
            Assert.Single(activity.HistoryJobLookupRows);
        await activity.OpenHistoryLookupInboxAsync(staleTargetRow, token);

        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.Equal(
            InboxLookupSqliteFixture.ControlInboxId,
            inbox.Inspector.InboxItemId);
    }

    [Fact]
    public async Task Ingest_command_flushes_metadata_before_ingest_and_clears_selection()
    {
        var query = new RecordingInboxQuery();
        var metadataGateway = new RecordingMetadataGateway();
        var metadata = new MetadataEditorViewModel(
            metadataGateway,
            new BlockingDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        var ingest = new RecordingIngestService(
            () => metadataGateway.SaveCount > 0);
        InboxViewModel viewModel = CreateViewModel(query, metadata, ingest);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);
        metadata.DisplayName = "final";

        await viewModel.IngestCommand.ExecuteAsync(null);

        Assert.True(ingest.ObservedFlushedMetadata);
        Assert.Null(viewModel.SelectedItem);
        Assert.Equal("Ingest completed.", viewModel.OperationMessage);
    }

    [Theory]
    [InlineData("selection")]
    [InlineData("page")]
    public async Task Ingest_rechecks_metadata_flush_before_submitting(string interruption)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        query.Cards[1] = query.Cards[1] with
        {
            ActualFilename = query.Cards[0].ActualFilename,
            DisplayName = query.Cards[0].DisplayName
        };
        var metadataGateway = new RecordingMetadataGateway();
        metadataGateway.BlockNextSave();
        var metadata = new MetadataEditorViewModel(
            metadataGateway,
            new BlockingDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        var ingest = new RecordingIngestService(() => true);
        InboxViewModel viewModel = CreateViewModel(query, metadata, ingest);
        await viewModel.LoadAsync(token);
        InboxCardViewModel first = viewModel.Items[0];
        InboxCardViewModel second = viewModel.Items[1];
        await viewModel.SelectAsync(first, token);
        metadata.DisplayName = "pending";

        Task ingesting = viewModel.IngestCommand.ExecuteAsync(null);
        await metadataGateway.WaitForBlockedSaveAsync(token);
        Task? switching = null;
        if (interruption == "selection")
        {
            switching = viewModel.SelectManySafeAsync([second], token);
        }
        else
        {
            await viewModel.StopPageSessionAsync();
        }

        metadataGateway.ReleaseBlockedSave();
        await ingesting.WaitAsync(TimeSpan.FromSeconds(5), token);
        if (switching is not null)
        {
            await switching.WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        Assert.Equal(0, ingest.CallCount);
        Assert.False(viewModel.IsBusy);
        if (interruption == "selection")
        {
            Assert.Same(second, viewModel.SelectedItem);
            Assert.Same(second, viewModel.Selection.SingleSelectedItem);
            Assert.Equal(second.Id, viewModel.Inspector.InboxItemId);
        }
    }

    [Fact]
    public async Task Late_ingest_completion_does_not_clear_new_same_name_selection()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        query.Cards[1] = query.Cards[1] with
        {
            ActualFilename = query.Cards[0].ActualFilename,
            DisplayName = query.Cards[0].DisplayName
        };
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var ingest = new RecordingIngestService(() => true, entered, release);
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata(), ingest);
        await viewModel.LoadAsync(token);
        InboxCardViewModel first = viewModel.Items[0];
        InboxCardViewModel second = viewModel.Items[1];
        await viewModel.SelectAsync(first, token);

        Task ingesting = viewModel.IngestCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(token);
        await viewModel.SelectManySafeAsync([second], token);
        Assert.Same(second, viewModel.SelectedItem);

        release.TrySetResult();
        await ingesting.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal([first.Id], ingest.Calls);
        Assert.Same(second, viewModel.SelectedItem);
        Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        Assert.Equal(second.Id, viewModel.Inspector.InboxItemId);
        Assert.True(viewModel.IngestCommand.CanExecute(null));
    }

    [Fact]
    public async Task Required_item_exposes_start_and_never_calls_ingest()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.RequiresProcessing,
            InboxAction.Preview | InboxAction.EditMetadata
                | InboxAction.OpenFolder | InboxAction.StartProcessing);
        var ingest = new RecordingIngestService(() => true);
        var processing = new RecordingProcessingCommandService();
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            ingest,
            processing);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.StartProcessingCommand.CanExecute(null));
        Assert.False(viewModel.IngestCommand.CanExecute(null));
        await viewModel.StartProcessingCommand.ExecuteAsync(null);

        Assert.Equal(1, processing.StartCalls);
        Assert.Equal(0, ingest.CallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_processing_result_does_not_reselect_or_clear_new_same_name_selection(
        bool removeOriginal)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(
            itemCount: 2,
            state: InboxItemState.RequiresProcessing,
            allowedActions: InboxAction.Preview | InboxAction.StartProcessing);
        query.Cards[1] = query.Cards[1] with
        {
            ActualFilename = query.Cards[0].ActualFilename,
            DisplayName = query.Cards[0].DisplayName
        };
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var processing = new RecordingProcessingCommandService(
            entered: entered,
            release: release);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            processingCommands: processing);
        await viewModel.LoadAsync(token);
        InboxCardViewModel first = viewModel.Items[0];
        InboxCardViewModel second = viewModel.Items[1];
        await viewModel.SelectAsync(first, token);
        Assert.True(viewModel.StartProcessingCommand.CanExecute(null));

        Task running = viewModel.StartProcessingCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(token);
        await viewModel.SelectManySafeAsync([second], token);
        if (removeOriginal)
        {
            query.Remove(first.Id);
        }
        int searchesBefore = query.SearchCount;

        release.TrySetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(1, processing.StartCalls);
        Assert.Equal(searchesBefore, query.SearchCount);
        Assert.Same(second, viewModel.SelectedItem);
        Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        Assert.Equal(second.Id, viewModel.Inspector.InboxItemId);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Queued_processing_uses_real_english_resource_and_stable_code()
    {
        const string backendMessage =
            "已加入处理队列。用户：张三；文件：C:\\资料\\视频.mp4";
        var result = new ProcessingCommandResult(
            ProcessingCommandOutcome.Queued,
            Guid.NewGuid(),
            backendMessage,
            ProcessingCommandCode.Queued);
        var processing = new RecordingProcessingCommandService(result);
        var query = new SingleItemInboxQuery(
            InboxItemState.RequiresProcessing,
            InboxAction.Preview | InboxAction.StartProcessing);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            processingCommands: processing,
            strings: UiStringTestData.FromResources("en-US"));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.StartProcessingCommand.ExecuteAsync(null);

        Assert.Equal("Added to the processing queue.", viewModel.OperationMessage);
        Assert.DoesNotContain(backendMessage, viewModel.OperationMessage);
        Assert.DoesNotContain("已加入处理队列", viewModel.OperationMessage);
        Assert.Equal(backendMessage, processing.StartResult.Message);
    }

    [Theory]
    [InlineData(
        "en-US",
        "This item came from a restored backup. "
        + "Confirm its source file and previous processing intent "
        + "before starting preprocessing again.")]
    [InlineData(
        "zh-Hans",
        "此项目来自恢复的备份。重新开始前置处理前，请确认源文件和之前的处理意图。")]
    public async Task Restore_processing_code_uses_localized_reconfirmation_prompt(
        string language,
        string expected)
    {
        const string backendMessage =
            "恢复副本中的用户：张三；文件：C:\\资料\\视频.mp4；"
            + "原处理意图需要重新确认。";
        var result = new ProcessingCommandResult(
            ProcessingCommandOutcome.NotEligible,
            null,
            backendMessage,
            UserDataRestoreReconfirmationMarker.Processing);
        var processing = new RecordingProcessingCommandService(result);
        var query = new SingleItemInboxQuery(
            InboxItemState.RequiresProcessing,
            InboxAction.Preview | InboxAction.StartProcessing);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            processingCommands: processing,
            strings: UiStringTestData.FromResources(language));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.StartProcessingCommand.ExecuteAsync(null);

        Assert.Equal(expected, viewModel.OperationMessage);
        Assert.DoesNotContain(backendMessage, viewModel.OperationMessage);
        Assert.Equal(backendMessage, processing.StartResult.Message);
    }

    [Fact]
    public async Task Running_item_exposes_stop_and_card_progress()
    {
        var processing = new ProcessingSummaryDto(
            Guid.NewGuid(),
            ProcessingJobStatus.Running,
            "合并视频和音频",
            "backend-step-text-should-not-render",
            63,
            null,
            false,
            "merge");
        var query = new SingleItemInboxQuery(
            InboxItemState.Processing,
            InboxAction.Preview | InboxAction.EditMetadata
                | InboxAction.OpenFolder | InboxAction.StopProcessing,
            processing);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            processingCommands: new RecordingProcessingCommandService());
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        InboxCardViewModel card = Assert.Single(viewModel.Items);
        await viewModel.SelectAsync(card, TestContext.Current.CancellationToken);

        Assert.Equal("Merge audio and video 63%", card.ProgressText);
        Assert.Equal("Processing", viewModel.Inspector.ProcessingStatusText);
        Assert.Equal(
            "Merge audio and video",
            viewModel.Inspector.ProcessingStepText);
        Assert.Equal(63, viewModel.Inspector.ProcessingProgressPercent);
        Assert.True(viewModel.StopProcessingCommand.CanExecute(null));
    }

    [Fact]
    public async Task Missing_processing_tool_disables_start_but_keeps_refresh_available()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.RequiresProcessing,
            InboxAction.Preview | InboxAction.EditMetadata
                | InboxAction.OpenFolder | InboxAction.StartProcessing);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            processingCommands: new RecordingProcessingCommandService(),
            diagnostics: new FixedProcessingDiagnostics(available: false));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        Assert.False(viewModel.StartProcessingCommand.CanExecute(null));
        Assert.True(viewModel.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task Reloading_selected_item_refreshes_card_and_inspector_details()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.ProcessingQueued,
            InboxAction.Preview | InboxAction.CancelProcessing);
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata());
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        query.SetState(
            InboxItemState.ReadyToTag,
            InboxAction.Preview | InboxAction.EditMetadata | InboxAction.Ingest);
        await viewModel.ApplyFiltersAsync(TestContext.Current.CancellationToken);

        Assert.Equal(InboxItemState.ReadyToTag, viewModel.SelectedItem?.State);
        Assert.Equal(InboxItemState.ReadyToTag, viewModel.Inspector.State);
        Assert.Equal(string.Empty, viewModel.Inspector.ProcessingStatusText);
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("query")]
    [InlineData("cancel")]
    [InlineData("leave")]
    public async Task Manual_scan_failure_or_late_completion_never_leaks_or_overwrites_the_inbox(
        string change)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var scanner = new ControlledInboxScanner();
        var vm = CreateViewModel(query, CreateMetadata(), scanner: scanner);
        await vm.LoadAsync(token);
        var before = vm.Items.ToArray();
        await vm.SelectAsync(before[0], token);
        int reads = query.SearchCount;

        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.IsRefreshing);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.Equal(1, scanner.CallCount);
        if (change == "cancel")
            vm.RefreshCommand.Cancel();
        if (change == "leave")
        {
            await vm.StopPageSessionAsync();
            await vm.LoadAsync(token);
            reads = query.SearchCount;
        }
        if (change == "query")
            query.FailNextSearch = true;
        if (change == "throw")
            scanner.Result.SetException(new IOException("private-path"));
        else
            scanner.Complete();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.False(vm.IsRefreshing);
        Assert.True(vm.RefreshCommand.CanExecute(null));
        Assert.Equal(before, vm.Items);
        Assert.Same(before[0], vm.SelectedItem);
        Assert.DoesNotContain("private-path", vm.ScanStatusMessage, StringComparison.Ordinal);
        if (change == "throw")
            Assert.Contains("scan did not complete", vm.ScanStatusMessage, StringComparison.Ordinal);
        else if (change == "query")
            Assert.Contains("Scan completed", vm.ScanStatusMessage, StringComparison.Ordinal);
        else
        {
            Assert.Empty(vm.ScanStatusMessage);
            Assert.Equal(reads, query.SearchCount);
        }
    }

    [Theory]
    [InlineData("zh-Hans", "正在扫描", "发现 9 个文件", "无需再次扫描", "正在读取待入库列表")]
    [InlineData("en-US", "Scanning", "9 files observed", "without scanning", "Reading the inbox list")]
    public async Task Manual_list_retry_keeps_scan_counts_and_filters_without_a_second_scan(
        string culture, string scanning, string counts, string failure, string reading)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var scanner = new ControlledInboxScanner();
        var vm = CreateViewModel(query, CreateMetadata(), scanner: scanner,
            strings: UiStringTestData.FromResources(culture));
        Assert.False(vm.RefreshCommand.CanExecute(null));
        await vm.LoadAsync(token);
        vm.SearchText = "item";
        vm.SelectedStateFilter = vm.StateFilters[1];
        await vm.ApplyFiltersAsync(token);
        var row = vm.Items[0];
        await vm.SelectAsync(row, token);
        int reads = query.SearchCount;
        await vm.RetryInboxListCommand.ExecuteAsync(null);
        Assert.Equal(reads, query.SearchCount);
        query.FailNextSearch = true;
        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        Assert.Contains(scanning, vm.InboxListStatus, StringComparison.Ordinal);
        Assert.False(vm.RetryInboxListCommand.CanExecute(null));
        scanner.Complete();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Contains(counts, vm.ScanStatusMessage, StringComparison.Ordinal);
        string receipt = vm.ScanStatusMessage;
        Assert.Contains(failure, vm.InboxListStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("search failed", vm.InboxListStatus, StringComparison.Ordinal);
        Assert.True(vm.RetryInboxListCommand.CanExecute(null));
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, vm.RetryInboxListVisibility);
        query.FailNextSearch = true;
        await vm.RetryInboxListCommand.ExecuteAsync(null);
        Assert.True(vm.NeedsInboxListRetry);
        Assert.Same(row, vm.SelectedItem);

        var deferred = new TaskCompletionSource<IReadOnlyList<InboxCardDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        query.NextSearch = deferred.Task;
        Task retry = vm.RetryInboxListCommand.ExecuteAsync(null);
        Assert.Contains(reading, vm.InboxListStatus, StringComparison.Ordinal);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.False(vm.RetryInboxListCommand.CanExecute(null));
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(new InboxQuery("item", InboxItemState.ReadyToTag), query.LastQuery);
        deferred.SetResult([]);
        await retry.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(1, scanner.CallCount);
        Assert.Equal(receipt, vm.ScanStatusMessage);
        Assert.Empty(vm.Items);
        Assert.Null(vm.SelectedItem);
        Assert.Equal(UiStringTestData.FromResources(culture).Get(UiTextKey.InboxFilterNoMatches),
            vm.InboxListStatus);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, vm.InboxListStatusVisibility);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.RetryInboxListVisibility);
        Assert.False(vm.RetryInboxListCommand.CanExecute(null));
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task Manual_list_retry_rereads_failed_details_even_if_the_card_already_changed()
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var scanner = new ControlledInboxScanner();
        var vm = CreateViewModel(query, CreateMetadata(), scanner: scanner);
        await vm.LoadAsync(token);
        var row = vm.Items[0];
        await vm.SelectAsync(row, token);
        query.Cards[0] = query.Cards[0] with { ActualFilename = "changed.jpg" };
        query.FailNextDetails = true;
        scanner.Complete();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.NeedsInboxListRetry);
        Assert.DoesNotContain("detail query failed", vm.InboxListStatus, StringComparison.Ordinal);
        Assert.NotEqual("changed.jpg", vm.Inspector.ActualFilename);
        await vm.RetryInboxListCommand.ExecuteAsync(null);
        Assert.Same(row, vm.SelectedItem);
        Assert.Equal("changed.jpg", vm.Inspector.ActualFilename);
        Assert.Equal(1, scanner.CallCount);
        Assert.False(vm.NeedsInboxListRetry);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Manual_list_retry_drops_a_late_query_on_cancel_or_leave(bool leave)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var vm = CreateViewModel(query, CreateMetadata());
        await vm.LoadAsync(token);
        var original = vm.Items.ToArray();
        query.FailNextSearch = true;
        await vm.RefreshCommand.ExecuteAsync(null);
        var deferred = new TaskCompletionSource<IReadOnlyList<InboxCardDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        query.NextSearch = deferred.Task;
        Task retry = vm.RetryInboxListCommand.ExecuteAsync(null);
        if (leave)
            await vm.StopPageSessionAsync();
        else
            vm.RetryInboxListCommand.Cancel();
        deferred.SetResult([]);
        await retry.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.False(vm.IsRefreshing);
        Assert.Equal(original, vm.Items);
        Assert.Equal(!leave, vm.NeedsInboxListRetry);
        Assert.Equal(!leave, vm.RetryInboxListCommand.CanExecute(null));
        if (leave)
        {
            Assert.Empty(vm.ScanStatusMessage);
            Assert.Empty(vm.InboxListStatus);
        }
    }

    [Fact]
    public async Task Scan_can_be_retried_after_the_scanner_throws()
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var scanner = new ControlledInboxScanner();
        var vm = CreateViewModel(query, CreateMetadata(), scanner: scanner);
        await vm.LoadAsync(token);
        scanner.Result.SetException(new InvalidOperationException("private-path"));
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(vm.InboxListStatus);
        Assert.False(vm.RetryInboxListCommand.CanExecute(null));
        scanner.Reset();
        scanner.Complete();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("page content did not change", vm.ScanStatusMessage, StringComparison.Ordinal);
        Assert.Equal(2, scanner.CallCount);
    }

    [Fact]
    public async Task Manual_refresh_reports_no_change_from_real_english_resources()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.ReadyToTag,
            InboxAction.Preview);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            strings: UiStringTestData.FromResources("en-US"));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        InboxCardViewModel selected = Assert.Single(viewModel.Items);
        await viewModel.SelectAsync(
            selected,
            TestContext.Current.CancellationToken);
        int detailsBefore = query.GetDetailsCallCount;

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            "Inbox check completed; page content did not change: "
            + "2 files observed, 0 created, 2 updated.",
            viewModel.ScanStatusMessage);
        Assert.DoesNotContain("扫描完成", viewModel.ScanStatusMessage);
        Assert.Same(selected, Assert.Single(viewModel.Items));
        Assert.Equal(detailsBefore, query.GetDetailsCallCount);
    }

    [Fact]
    public async Task Manual_refresh_uses_real_english_counts_and_ignores_backend_message()
    {
        var query = new RecordingInboxQuery();
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            strings: UiStringTestData.FromResources("en-US"));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        query.Remove(query.Cards[1].Id);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            "Scan completed: 2 files observed, 0 created, 2 updated.",
            viewModel.ScanStatusMessage);
        Assert.DoesNotContain("扫描完成", viewModel.ScanStatusMessage);
    }

    [Theory]
    [InlineData(
        ScanOutcome.NotConfigured,
        "Inbox scanning is not configured. "
        + "Choose the inbox and work folders in Settings.")]
    [InlineData(
        ScanOutcome.InvalidConfiguration,
        "The inbox scan settings are invalid. Review the folder settings.")]
    [InlineData(
        ScanOutcome.Failed,
        "The inbox scan did not complete. "
        + "Review system diagnostics or the logs.")]
    public async Task Manual_refresh_maps_scan_outcome_without_backend_message(
        ScanOutcome outcome,
        string expected)
    {
        const string backendMessage = "后端扫描诊断：用户张三，C:\\资料\\视频.mp4";
        var scanner = new FixedScanner(new ScanResult(
            outcome,
            0,
            0,
            0,
            DateTimeOffset.UtcNow,
            backendMessage));
        InboxViewModel viewModel = CreateViewModel(
            new RecordingInboxQuery(),
            CreateMetadata(),
            scanner: scanner,
            strings: UiStringTestData.FromResources("en-US"));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(expected, viewModel.ScanStatusMessage);
        Assert.DoesNotContain(backendMessage, viewModel.ScanStatusMessage);
    }

    [Fact]
    public async Task Recovery_actions_use_distinct_commands()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.RecoveryBlocked,
            InboxAction.Preview | InboxAction.RecheckRecovery | InboxAction.OpenFolder,
            recovery: Recovery(IngestOperationStage.RecoveryBlocked));
        var recovery = new RecordingRecoveryService();
        var reveal = new RecordingRecoveryRevealService();
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            recovery: recovery,
            recoveryReveal: reveal);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.RecheckRecoveryCommand.CanExecute(null));
        Assert.False(viewModel.RetryCleanupCommand.CanExecute(null));
        Assert.False(viewModel.RetryCommand.CanExecute(null));
        await viewModel.RecheckRecoveryCommand.ExecuteAsync(null);
        await viewModel.OpenRecoveryLocationCommand.ExecuteAsync(null);

        Assert.Equal(1, recovery.RecheckCalls);
        Assert.Equal(0, recovery.CleanupCalls);
        Assert.Equal(1, reveal.CallCount);

        query.SetState(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup | InboxAction.OpenFolder,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        await viewModel.ApplyFiltersAsync(TestContext.Current.CancellationToken);

        Assert.False(viewModel.RecheckRecoveryCommand.CanExecute(null));
        Assert.True(viewModel.RetryCleanupCommand.CanExecute(null));
        await viewModel.RetryCleanupCommand.ExecuteAsync(null);

        Assert.Equal(1, recovery.RecheckCalls);
        Assert.Equal(1, recovery.CleanupCalls);
    }

    [Theory]
    [InlineData(
        true,
        RecoveryResultKind.Completed,
        "recovery.cleanup_retried",
        "Cleanup retry completed.")]
    [InlineData(
        false,
        RecoveryResultKind.StillPending,
        "ingest.cleanup_failed",
        "Cleanup is still pending. Check whether the source file is in use, then retry.")]
    [InlineData(
        false,
        RecoveryResultKind.StillPending,
        "ingest.cleanup_source_changed",
        "The source file changed and was not deleted. Review the inbox item.")]
    [InlineData(
        false,
        RecoveryResultKind.NotRetryable,
        "recovery.cleanup_not_retryable",
        "This item cannot be retried safely.")]
    [InlineData(
        false,
        RecoveryResultKind.Unknown,
        "recovery.unexpected",
        "The cleanup result could not be confirmed. Reload the inbox and check this item.")]
    public async Task Cleanup_retry_reports_the_actual_outcome(
        bool succeeded,
        RecoveryResultKind kind,
        string backendMessage,
        string expectedMessage)
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        var recovery = new RecordingRecoveryService
        {
            CleanupResult = new RecoveryResult(
                succeeded,
                backendMessage,
                kind)
        };
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata(), recovery: recovery);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.RetryCleanupCommand.ExecuteAsync(null);

        Assert.Equal(expectedMessage, viewModel.OperationMessage);
        Assert.Equal(1, recovery.CleanupCalls);
    }

    [Fact]
    public async Task Cleanup_retry_exception_reports_unknown_without_claiming_completion()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        var recovery = new RecordingRecoveryService
        {
            CleanupException = new InvalidOperationException("unknown")
        };
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata(), recovery: recovery);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.RetryCleanupCommand.ExecuteAsync(null);

        Assert.Equal(
            "The cleanup result could not be confirmed. Reload the inbox and check this item.",
            viewModel.OperationMessage);
        Assert.Equal(1, recovery.CleanupCalls);
    }

    [Fact]
    public async Task Cleanup_retry_inner_cancellation_propagates_without_unknown_message()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        var recovery = new RecordingRecoveryService
        {
            CleanupException = new OperationCanceledException("host stopping")
        };
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata(), recovery: recovery);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => viewModel.RetryCleanupCommand.ExecuteAsync(null));

        Assert.NotEqual(
            "The cleanup result could not be confirmed. Reload the inbox and check this item.",
            viewModel.OperationMessage);
    }

    [Fact]
    public async Task Cleanup_success_remains_visible_when_following_refresh_fails()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        var recovery = new RecordingRecoveryService();
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata(), recovery: recovery);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);
        query.NextSearchException =
            new InvalidOperationException("list refresh failed");

        await viewModel.RetryCleanupCommand.ExecuteAsync(null);

        Assert.Equal(
            "Cleanup retry result: Cleanup retry completed. The inbox list could not be refreshed: list refresh failed",
            viewModel.OperationMessage);
    }

    [Fact]
    public async Task Late_cleanup_result_does_not_restore_the_old_selection()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        var completion =
            new TaskCompletionSource<RecoveryResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new RecordingRecoveryService
        {
            CleanupCompletion = completion
        };
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata(), recovery: recovery);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);
        string pendingMessage = viewModel.OperationMessage;
        Assert.Contains(
            "source cleanup is",
            pendingMessage,
            StringComparison.OrdinalIgnoreCase);

        Task retry = viewModel.RetryCleanupCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => recovery.CleanupCalls == 1,
            TestContext.Current.CancellationToken);
        viewModel.SelectedItem = null;
        await WaitUntilAsync(
            () => viewModel.SelectedItem is null
                && !viewModel.Selection.HasSelection,
            TestContext.Current.CancellationToken);

        completion.SetResult(new RecoveryResult(
            true,
            "recovery.cleanup_retried",
            RecoveryResultKind.Completed));
        await retry;

        Assert.Null(viewModel.SelectedItem);
        Assert.Equal(pendingMessage, viewModel.OperationMessage);
    }

    [Fact]
    public async Task Page_stop_discards_late_cleanup_result()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        var completion =
            new TaskCompletionSource<RecoveryResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new RecordingRecoveryService
        {
            CleanupCompletion = completion
        };
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata(), recovery: recovery);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);
        string pendingMessage = viewModel.OperationMessage;
        Assert.Contains(
            "source cleanup is",
            pendingMessage,
            StringComparison.OrdinalIgnoreCase);

        Task retry = viewModel.RetryCleanupCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => recovery.CleanupCalls == 1,
            TestContext.Current.CancellationToken);
        await viewModel.StopPageSessionAsync();

        completion.SetResult(new RecoveryResult(
            true,
            "recovery.cleanup_retried",
            RecoveryResultKind.Completed));
        await retry;

        Assert.Equal(pendingMessage, viewModel.OperationMessage);
    }

    [Fact]
    public async Task Cleanup_retry_command_is_busy_while_the_first_attempt_is_in_flight()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        var completion =
            new TaskCompletionSource<RecoveryResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new RecordingRecoveryService
        {
            CleanupCompletion = completion
        };
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata(), recovery: recovery);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        Task first = viewModel.RetryCleanupCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => recovery.CleanupCalls == 1,
            TestContext.Current.CancellationToken);
        Assert.False(viewModel.RetryCleanupCommand.CanExecute(null));

        completion.SetResult(new RecoveryResult(
            false,
            "ingest.cleanup_failed",
            RecoveryResultKind.StillPending));
        await first;
        Assert.Equal(
            "Cleanup is still pending. Check whether the source file is in use, then retry.",
            viewModel.OperationMessage);
    }

    [Fact]
    public async Task Activity_notification_refreshes_selected_recovery_details()
    {
        var activity = new RecordingActivityNotifier();
        var query = new SingleItemInboxQuery(
            InboxItemState.RecoveryBlocked,
            InboxAction.Preview | InboxAction.RecheckRecovery,
            recovery: Recovery(IngestOperationStage.RecoveryBlocked));
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            activity: activity);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        query.SetState(
            InboxItemState.CleanupPending,
            InboxAction.Preview | InboxAction.RetryCleanup,
            recovery: Recovery(IngestOperationStage.CleanupPending));
        activity.Publish(InboxActivityKind.ItemChanged);

        await WaitUntilAsync(
            () => viewModel.Inspector.State == InboxItemState.CleanupPending,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            "Ingest completed; source cleanup must be retried manually.",
            viewModel.Inspector.RecoveryStatusText);
    }

    [Fact]
    public async Task Unchanged_activity_reuses_items_selection_and_details()
    {
        var activity = new RecordingActivityNotifier();
        var query = new SingleItemInboxQuery(
            InboxItemState.ReadyToTag,
            InboxAction.Preview);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            activity: activity);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        InboxCardViewModel selected = Assert.Single(viewModel.Items);
        await viewModel.SelectAsync(
            selected,
            TestContext.Current.CancellationToken);
        int searchesBefore = query.SearchCount;
        int detailsBefore = query.GetDetailsCallCount;
        int replacing = 0;
        int replaced = 0;
        viewModel.GridItemsReplacing += (_, _) => replacing++;
        viewModel.GridItemsReplaced += (_, _) => replaced++;

        activity.Publish(InboxActivityKind.ItemChanged);
        await WaitUntilAsync(
            () => query.SearchCount == searchesBefore + 1,
            TestContext.Current.CancellationToken);

        Assert.Same(selected, Assert.Single(viewModel.Items));
        Assert.Same(selected, viewModel.Selection.SingleSelectedItem);
        Assert.Equal(detailsBefore, query.GetDetailsCallCount);
        Assert.Equal(0, replacing);
        Assert.Equal(0, replaced);
    }

    [Fact]
    public async Task Zero_change_scan_completion_does_not_query_or_rebuild_the_page()
    {
        var query = new RecordingInboxQuery();
        var activity = new RecordingActivityNotifier();
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            activity: activity);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        int searchesBefore = query.SearchCount;

        activity.Publish(InboxActivityKind.ScanCompleted);
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.Equal(searchesBefore, query.SearchCount);
    }

    [Fact]
    public async Task Activity_is_ignored_while_the_page_is_not_active()
    {
        var query = new RecordingInboxQuery();
        var activity = new RecordingActivityNotifier();
        var debounce = new ControlledDebounceScheduler();
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            activity: activity,
            activityDebounce: debounce);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        int searchesBefore = query.SearchCount;

        await viewModel.StopPageSessionAsync();
        activity.Publish(InboxActivityKind.ItemChanged);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.Equal(searchesBefore, query.SearchCount);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(searchesBefore + 1, query.SearchCount);
    }

    [Fact]
    public async Task Page_session_starts_and_stops_the_periodic_refresh_loop()
    {
        var automaticRefresh = new RecordingPageRefreshLoop();
        InboxViewModel viewModel = CreateViewModel(
            new RecordingInboxQuery(),
            CreateMetadata(),
            pageRefresh: automaticRefresh);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        viewModel.StartAutomaticRefresh();
        await viewModel.StopPageSessionAsync();

        Assert.Equal(1, automaticRefresh.StartCount);
        Assert.Equal(1, automaticRefresh.StopCount);
        Assert.False(automaticRefresh.IsActive);
    }

    [Fact]
    public async Task Pending_metadata_draft_blocks_automatic_activity_reload()
    {
        var query = new SingleItemInboxQuery(
            InboxItemState.ReadyToTag,
            InboxAction.Preview);
        MetadataEditorViewModel metadata = CreateMetadata();
        var activity = new RecordingActivityNotifier();
        InboxViewModel viewModel = CreateViewModel(
            query,
            metadata,
            activity: activity);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);
        int searchesBefore = query.SearchCount;
        metadata.DisplayName = "尚未保存的草稿";

        activity.Publish(InboxActivityKind.ItemChanged);
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.Equal(searchesBefore, query.SearchCount);
        Assert.Equal("尚未保存的草稿", metadata.DisplayName);
    }

    [Fact]
    public async Task Closing_automatic_conflict_dialog_does_not_resolve_case()
    {
        var query = new ConflictFlowInboxQuery(blocked: false);
        ConflictCaseDto conflict = ConflictCase(query.Id);
        var dialog = new RecordingConflictDialogService { NextResult = null };
        var resolution = new RecordingConflictResolutionService();
        var ingest = new ConflictIngestService(query.Block, conflict.Id);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            ingest,
            conflicts: new FixedConflictQueryService(conflict),
            conflictResolution: resolution,
            conflictDialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.IngestCommand.ExecuteAsync(null);

        Assert.Equal(1, dialog.ShowCount);
        Assert.Equal(0, resolution.CallCount);
        Assert.Equal(InboxItemState.ConflictBlocked, viewModel.Inspector.State);
    }

    [Fact]
    public async Task Reopen_command_resolves_selected_single_target_and_refreshes_details()
    {
        var query = new ConflictFlowInboxQuery(blocked: true);
        ConflictCaseDto conflict = ConflictCase(query.Id);
        Guid matchId = Assert.Single(conflict.Matches).Id;
        var dialog = new RecordingConflictDialogService
        {
            NextResult = new ConflictDialogResult(
                ConflictResolution.Replace,
                matchId)
        };
        var resolution = new RecordingConflictResolutionService();
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            conflicts: new FixedConflictQueryService(conflict),
            conflictResolution: resolution,
            conflictDialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);
        int detailsBefore = query.GetDetailsCallCount;

        await viewModel.ResolveConflictCommand.ExecuteAsync(null);

        Assert.Equal((conflict.Id, ConflictResolution.Replace, (Guid?)matchId),
            resolution.LastCall);
        Assert.True(query.GetDetailsCallCount > detailsBefore);
    }

    [Theory]
    [InlineData("inbox")]
    [InlineData("incoming")]
    [InlineData("case")]
    public async Task Ingest_conflict_identity_mismatch_is_not_opened_or_resolved(
        string mismatch)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new ConflictFlowInboxQuery(blocked: false);
        ConflictCaseDto matching = ConflictCase(query.Id);
        Guid otherId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        ConflictCaseDto returned = mismatch switch
        {
            "inbox" => ConflictCase(otherId),
            "incoming" => matching with
            {
                Incoming = matching.Incoming with { Id = otherId }
            },
            _ => matching
        };
        Guid resultCaseId = mismatch == "case" ? otherId : returned.Id;
        Guid matchId = Assert.Single(returned.Matches).Id;
        var dialog = new RecordingConflictDialogService
        {
            NextResult = new ConflictDialogResult(
                ConflictResolution.Replace,
                matchId)
        };
        var resolution = new RecordingConflictResolutionService();
        var ingest = new ConflictIngestService(() => { }, resultCaseId);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            ingest,
            conflicts: new FixedConflictQueryService(returned),
            conflictResolution: resolution,
            conflictDialog: dialog);
        await viewModel.LoadAsync(token);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            token);

        await viewModel.IngestCommand.ExecuteAsync(null);

        Assert.Equal(0, dialog.ShowCount);
        Assert.Equal(0, resolution.CallCount);
        Assert.Same(viewModel.Items[0], viewModel.SelectedItem);
        Assert.False(viewModel.IsBusy);
    }

    [Theory]
    [InlineData("query", "selection")]
    [InlineData("query", "page")]
    [InlineData("dialog", "selection")]
    [InlineData("dialog", "page")]
    public async Task Conflict_flow_rechecks_target_at_query_and_dialog_boundaries(
        string stage,
        string interruption)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        query.Cards[1] = query.Cards[1] with
        {
            ActualFilename = query.Cards[0].ActualFilename,
            DisplayName = query.Cards[0].DisplayName
        };
        Guid firstId = query.Cards[0].Id;
        ConflictCaseDto conflict = ConflictCase(firstId);
        Guid matchId = Assert.Single(conflict.Matches).Id;
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        IConflictQueryService conflicts = stage == "query"
            ? new FixedConflictQueryService(conflict, entered, release)
            : new FixedConflictQueryService(conflict);
        var dialog = stage == "dialog"
            ? new RecordingConflictDialogService(entered, release)
            {
                NextResult = new ConflictDialogResult(
                    ConflictResolution.Replace,
                    matchId)
            }
            : new RecordingConflictDialogService
            {
                NextResult = new ConflictDialogResult(
                    ConflictResolution.Replace,
                    matchId)
            };
        var resolution = new RecordingConflictResolutionService();
        var ingest = new ConflictIngestService(() => { }, conflict.Id);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            ingest,
            conflicts: conflicts,
            conflictResolution: resolution,
            conflictDialog: dialog);
        await viewModel.LoadAsync(token);
        InboxCardViewModel first = viewModel.Items[0];
        InboxCardViewModel second = viewModel.Items[1];
        await viewModel.SelectAsync(first, token);

        Task ingesting = viewModel.IngestCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(token);
        if (interruption == "selection")
        {
            await viewModel.SelectManySafeAsync([second], token);
        }
        else
        {
            await viewModel.StopPageSessionAsync();
        }

        release.TrySetResult();
        await ingesting.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(0, resolution.CallCount);
        Assert.Equal(stage == "dialog" ? 1 : 0, dialog.ShowCount);
        Assert.False(viewModel.IsBusy);
        if (interruption == "selection")
        {
            Assert.Same(second, viewModel.SelectedItem);
            Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        }
    }

    [Fact]
    public async Task Late_conflict_resolution_does_not_overwrite_new_selection()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        query.Cards[1] = query.Cards[1] with
        {
            ActualFilename = query.Cards[0].ActualFilename,
            DisplayName = query.Cards[0].DisplayName
        };
        Guid firstId = query.Cards[0].Id;
        ConflictCaseDto conflict = ConflictCase(firstId);
        Guid matchId = Assert.Single(conflict.Matches).Id;
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new RecordingConflictDialogService
        {
            NextResult = new ConflictDialogResult(
                ConflictResolution.Replace,
                matchId)
        };
        var resolution = new RecordingConflictResolutionService(entered, release);
        var ingest = new ConflictIngestService(() => { }, conflict.Id);
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            ingest,
            conflicts: new FixedConflictQueryService(conflict),
            conflictResolution: resolution,
            conflictDialog: dialog);
        await viewModel.LoadAsync(token);
        InboxCardViewModel first = viewModel.Items[0];
        InboxCardViewModel second = viewModel.Items[1];
        await viewModel.SelectAsync(first, token);

        Task resolving = viewModel.IngestCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(token);
        await viewModel.SelectManySafeAsync([second], token);
        int searchesBefore = query.SearchCount;

        release.TrySetResult();
        await resolving.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(1, resolution.CallCount);
        Assert.Equal(searchesBefore, query.SearchCount);
        Assert.Same(second, viewModel.SelectedItem);
        Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Two_selected_items_flush_single_metadata_and_load_batch_summary()
    {
        var query = new RecordingInboxQuery();
        var gateway = new RecordingMetadataGateway();
        var summary = new RecordingBatchSummaryService();
        var metadata = new MetadataEditorViewModel(
            gateway,
            new BlockingDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        InboxViewModel viewModel = CreateViewModel(
            query,
            metadata,
            batchSummary: summary);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        InboxCardViewModel first = viewModel.Items[0];
        InboxCardViewModel second = viewModel.Items[1];
        await viewModel.SelectManyAsync(
            [first], TestContext.Current.CancellationToken);
        metadata.DisplayName = "等待保存";

        await viewModel.SelectManyAsync(
            [first, second], TestContext.Current.CancellationToken);

        Assert.Equal(1, gateway.SaveCount);
        Assert.True(viewModel.Selection.IsBatchSelection);
        Assert.True(viewModel.BatchSummary.IsVisible);
        Assert.Null(viewModel.Inspector.InboxItemId);
        Assert.Equal(1, summary.LastSelection![0].ExpectedMetadataVersion);
    }

    [Theory]
    [InlineData("search")]
    [InlineData("status")]
    [InlineData("waiting")]
    public async Task New_filter_must_not_accept_an_unverified_batch_from_old_rows(string change)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var vm = CreateViewModel(query, CreateMetadata());
        await vm.LoadAsync(token);
        var previous = vm.Items.ToArray();
        var response = new TaskCompletionSource<IReadOnlyList<InboxCardDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (change == "waiting")
            query.NextSearch = response.Task;
        else
            query.FailNextSearch = true;

        if (change == "status")
            vm.SelectedStateFilter = vm.StateFilters[^1];
        else
            vm.SearchText = "nonmatching";

        try
        {
            await vm.SelectManySafeAsync(previous, token);
            Assert.False(vm.Selection.HasSelection);
            Assert.False(vm.BatchIngestCommand.CanExecute(null));
            Assert.DoesNotContain("search failed", vm.OperationMessage, StringComparison.Ordinal);
        }
        finally
        {
            response.TrySetResult([]);
            if (change == "waiting")
                await vm.ApplyFiltersAsync(token);
        }
    }

    [Theory]
    [InlineData("zh-Hans", "筛选失败", "正在筛选", "没有符合", "列表为空")]
    [InlineData("en-US", "could not be applied", "Applying filters", "No inbox files match", "inbox is empty")]
    public async Task Filter_retry_keeps_both_conditions_and_distinguishes_empty_from_failure(
        string language, string failed, string reading, string noMatches, string empty)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var scanner = new ControlledInboxScanner();
        var vm = CreateViewModel(query, CreateMetadata(), scanner: scanner,
            strings: UiStringTestData.FromResources(language));
        await vm.LoadAsync(token);
        var original = vm.Items.ToArray();
        Assert.False(vm.ClearInboxFiltersCommand.CanExecute(null));
        vm.SearchText = "item";
        query.FailNextSearch = true;
        vm.SelectedStateFilter = vm.StateFilters[1];
        Assert.Equal(original, vm.Items);
        Assert.False(vm.IsInboxListCurrent);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.True(vm.RetryInboxFilterCommand.CanExecute(null));
        Assert.False(vm.RetryInboxListCommand.CanExecute(null));
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, vm.RetryInboxFilterVisibility);
        Assert.Contains(failed, vm.InboxListStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("search failed", vm.InboxListStatus, StringComparison.Ordinal);
        query.FailNextSearch = true;
        await vm.RetryInboxFilterCommand.ExecuteAsync(null);
        Assert.True(vm.RetryInboxFilterCommand.CanExecute(null));

        var response = new TaskCompletionSource<IReadOnlyList<InboxCardDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        query.NextSearch = response.Task;
        Task retry = vm.RetryInboxFilterCommand.ExecuteAsync(null);
        Assert.Equal(new InboxQuery("item", InboxItemState.ReadyToTag), query.LastQuery);
        Assert.Contains(reading, vm.InboxListStatus, StringComparison.Ordinal);
        Assert.False(vm.RetryInboxFilterCommand.CanExecute(null));
        Assert.False(vm.IsInboxListCurrent);
        response.SetResult([]);
        await retry.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.True(vm.IsInboxListCurrent);
        Assert.Empty(vm.Items);
        Assert.Contains(noMatches, vm.InboxListStatus, StringComparison.Ordinal);
        Assert.True(vm.ClearInboxFiltersCommand.CanExecute(null));
        Assert.False(vm.RetryInboxFilterCommand.CanExecute(null));

        query.Cards.Clear();
        int beforeClear = query.SearchCount;
        await vm.ClearInboxFiltersCommand.ExecuteAsync(null);
        Assert.Equal(beforeClear + 1, query.SearchCount);
        Assert.Equal(new InboxQuery(null, null), query.LastQuery);
        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Same(vm.StateFilters[0], vm.SelectedStateFilter);
        Assert.Contains(empty, vm.InboxListStatus, StringComparison.Ordinal);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.ClearInboxFiltersVisibility);
        Assert.False(vm.ClearInboxFiltersCommand.CanExecute(null));
        Assert.Equal(0, scanner.CallCount);
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("clear")]
    [InlineData("leave")]
    public async Task A_superseded_filter_error_never_disables_the_new_list(string action)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var vm = CreateViewModel(query, CreateMetadata());
        await vm.LoadAsync(token);
        var response = new TaskCompletionSource<IReadOnlyList<InboxCardDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        query.NextSearch = response.Task;
        vm.SearchText = "previous";
        Assert.False(vm.IsInboxListCurrent);
        var staleToken = query.LastSearchToken;
        Task? next = null;
        if (action == "clear")
            next = vm.ClearInboxFiltersCommand.ExecuteAsync(null);
        else if (action == "replace")
            vm.SearchText = "current";
        else
        {
            await vm.StopPageSessionAsync();
            Assert.False(vm.ClearInboxFiltersCommand.CanExecute(null));
            next = vm.LoadAsync(token);
        }
        Assert.True(staleToken.IsCancellationRequested);
        response.SetException(new IOException("not-for-the-page"));
        if (next is not null)
            await next.WaitAsync(TimeSpan.FromSeconds(5), token);
        else
            await WaitUntilAsync(() => vm.IsInboxListCurrent, token);

        Assert.True(vm.IsInboxListCurrent);
        Assert.False(vm.RetryInboxFilterCommand.CanExecute(null));
        Assert.DoesNotContain("not-for-the-page", vm.InboxListStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("not-for-the-page", vm.OperationMessage, StringComparison.Ordinal);
        Assert.Equal(action switch { "replace" => "current", "leave" => "previous", _ => null },
            query.LastQuery!.Search);
        Assert.Equal(2, vm.Items.Count);
        await vm.SelectManySafeAsync(vm.Items.ToArray(), token);
        Assert.True(vm.Selection.IsBatchSelection);
    }

    [Fact]
    public async Task Clearing_both_filters_also_exits_incomplete_only_and_can_recover_from_a_failed_reset()
    {
        var (vm, query, _, _) = await LoadIncompleteBatchAsync(twoRemaining: false);
        vm.SearchText = "item";
        vm.SelectedStateFilter = vm.StateFilters[1];
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);
        Assert.Single(vm.Items);
        query.FailNextSearch = true;
        await vm.ClearInboxFiltersCommand.ExecuteAsync(null);
        Assert.False(vm.IsInboxListCurrent);
        Assert.False(vm.ClearBatchIncompleteFilterCommand.CanExecute(null));
        Assert.False(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        Assert.True(vm.RetryInboxFilterCommand.CanExecute(null));
        await vm.RetryInboxFilterCommand.ExecuteAsync(null);
        Assert.Equal(new InboxQuery(null, null), query.LastQuery);
        Assert.Equal(query.Cards.Select(card => card.Id), vm.Items.Select(row => row.Id));
        Assert.Empty(vm.Selection.SelectedIds);
        Assert.True(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        Assert.False(vm.ClearBatchIncompleteFilterCommand.CanExecute(null));
    }

    [Fact]
    public async Task Filter_change_clears_selection_but_scan_refresh_intersects_ids()
    {
        var query = new RecordingInboxQuery();
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata());
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(2).ToArray(),
            TestContext.Current.CancellationToken);
        Guid remaining = viewModel.Items[0].Id;
        query.RemoveAllExcept(remaining);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal([remaining], viewModel.Selection.SelectedIds);
        viewModel.SearchText = "new filter";
        Assert.Empty(viewModel.Selection.SelectedIds);
    }

    [Fact]
    public async Task Overlapping_selection_requests_finish_with_latest_details()
    {
        var query = new RecordingInboxQuery();
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata());
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        InboxCardViewModel first = viewModel.Items[0];
        InboxCardViewModel second = viewModel.Items[1];
        query.DelayDetailsFor(first.Id);

        Task firstSelection = viewModel.SelectManyAsync(
            [first], TestContext.Current.CancellationToken);
        await query.WaitForDelayedDetailsAsync(
            TestContext.Current.CancellationToken);
        Task secondSelection = viewModel.SelectManyAsync(
            [second], TestContext.Current.CancellationToken);
        query.ReleaseDelayedDetails();

        await Task.WhenAll(firstSelection, secondSelection);

        Assert.Equal(second.Id, viewModel.Inspector.InboxItemId);
        Assert.Equal([second.Id], viewModel.Selection.SelectedIds);
    }

    [Fact]
    public async Task Stale_inbox_actions_are_unavailable_during_a_slow_row_switch()
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var ingest = new RecordingIngestService(() => true);
        var vm = CreateViewModel(query, CreateMetadata(), ingest);
        await vm.LoadAsync(token);
        await vm.SelectAsync(vm.Items[0], token);
        Assert.True(vm.IngestCommand.CanExecute(null));
        var second = vm.Items[1];
        query.DelayDetailsFor(second.Id);
        Task switching = vm.SelectManySafeAsync([second], token);
        await query.WaitForDelayedDetailsAsync(token);
        bool enabled = vm.IngestCommand.CanExecute(null);
        var visible = vm.InspectorVisibility;
        Task direct = vm.IngestCommand.ExecuteAsync(null);
        query.ReleaseDelayedDetails();
        await Task.WhenAll(switching, direct).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Empty(ingest.Calls);
        Assert.False(enabled);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, visible);
        Assert.Same(second, vm.SelectedItem);
        Assert.True(vm.IngestCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("owner")]
    [InlineData("failed")]
    public async Task Stale_inbox_actions_stay_disabled_when_details_cannot_verify_the_current_row(
        string reason)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var ingest = new RecordingIngestService(() => true);
        var vm = CreateViewModel(query, CreateMetadata(), ingest);
        await vm.LoadAsync(token);
        var first = vm.Items[0];
        var second = vm.Items[1];
        await vm.SelectAsync(first, token);
        query.NextDetails = details => reason switch
        {
            "missing" => null,
            "foreign" => details with { Card = first.Card },
            "owner" => details with
            {
                Metadata = details.Metadata with
                {
                    Owner = new MetadataOwner(MetadataOwnerKind.MediaAsset, second.Id)
                }
            },
            _ => throw new IOException("private-directory")
        };
        await vm.SelectManySafeAsync([second], token);
        await vm.IngestCommand.ExecuteAsync(null);
        Assert.Empty(ingest.Calls);
        Assert.False(vm.IngestCommand.CanExecute(null));
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.InspectorVisibility);
        Assert.DoesNotContain("private-directory", vm.OperationMessage, StringComparison.Ordinal);
        Assert.True(vm.RetryInboxListCommand.CanExecute(null));
        await vm.RetryInboxListCommand.ExecuteAsync(null);
        Assert.Same(second, vm.SelectedItem);
        Assert.True(vm.IngestCommand.CanExecute(null));
        Assert.False(vm.RetryInboxListCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Old_detail_response_cannot_repopulate_an_exited_or_filtered_page(bool leave)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var ingest = new RecordingIngestService(() => true);
        var vm = CreateViewModel(query, CreateMetadata(), ingest);
        await vm.LoadAsync(token);
        var row = vm.Items[0];
        query.DelayDetailsFor(row.Id);
        Task switching = vm.SelectManySafeAsync([row], token);
        await query.WaitForDelayedDetailsAsync(token);
        Assert.Contains("Reading the selected", vm.InboxListStatus, StringComparison.Ordinal);
        if (leave)
            await vm.StopPageSessionAsync();
        else
            vm.SearchText = "current";
        query.ReleaseDelayedDetails();
        await switching.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.False(vm.IngestCommand.CanExecute(null));
        Assert.Null(vm.Inspector.InboxItemId);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.InspectorVisibility);
        Assert.DoesNotContain("Reading the selected", vm.InboxListStatus, StringComparison.Ordinal);
        await vm.IngestCommand.ExecuteAsync(null);
        Assert.Empty(ingest.Calls);
    }

    [Fact]
    public async Task Direct_invocation_cannot_bypass_the_current_inbox_action_policy()
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var ingest = new RecordingIngestService(() => true);
        var processing = new RecordingProcessingCommandService();
        var recovery = new RecordingRecoveryService();
        var reveal = new RecordingRecoveryRevealService();
        var dialog = new RecordingConflictDialogService();
        var vm = CreateViewModel(query, CreateMetadata(), ingest,
            processingCommands: processing, recovery: recovery, recoveryReveal: reveal,
            conflictDialog: dialog, conflicts: new FixedConflictQueryService(ConflictCase(query.Cards[0].Id)));
        await vm.LoadAsync(token);
        var row = vm.Items[0];
        query.NextDetails = details => details with { AllowedActions = InboxAction.Preview };
        await vm.SelectManySafeAsync([row], token);
        int reads = query.SearchCount;

        foreach (var command in new CommunityToolkit.Mvvm.Input.IAsyncRelayCommand[]
        {
            vm.IngestCommand, vm.ClearMissingCommand, vm.RetryCommand, vm.ResolveConflictCommand,
            vm.RecheckRecoveryCommand, vm.RetryCleanupCommand, vm.OpenRecoveryLocationCommand,
            vm.StartProcessingCommand, vm.CancelProcessingCommand, vm.StopProcessingCommand,
            vm.RetryProcessingCommand
        })
        {
            Assert.False(command.CanExecute(null));
            await command.ExecuteAsync(null);
        }

        Assert.Empty(ingest.Calls);
        Assert.Equal(0, query.ClearMissingCalls);
        Assert.Equal(0, processing.StartCalls);
        Assert.Equal(0, recovery.RecheckCalls);
        Assert.Equal(0, recovery.CleanupCalls);
        Assert.Equal(0, reveal.CallCount);
        Assert.Equal(0, dialog.ShowCount);
        Assert.Equal(reads, query.SearchCount);
        Assert.Same(row, vm.SelectedItem);
    }

    [Fact]
    public async Task Retrying_missing_details_remains_available_until_the_current_read_is_verified()
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var vm = CreateViewModel(query, CreateMetadata(),
            strings: UiStringTestData.FromResources("zh-Hans"));
        await vm.LoadAsync(token);
        query.NextDetails = _ => null;
        await vm.SelectManySafeAsync([vm.Items[0]], token);
        Assert.Contains("不存在", vm.InboxListStatus, StringComparison.Ordinal);
        query.NextDetails = _ => throw new IOException("private-directory");
        await vm.RetryInboxListCommand.ExecuteAsync(null);
        Assert.True(vm.RetryInboxListCommand.CanExecute(null));
        Assert.Contains("加载详情失败", vm.InboxListStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("private-directory", vm.InboxListStatus, StringComparison.Ordinal);
        await vm.RetryInboxListCommand.ExecuteAsync(null);
        Assert.False(vm.RetryInboxListCommand.CanExecute(null));
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, vm.InspectorVisibility);
        Assert.True(vm.IngestCommand.CanExecute(null));
    }

    [Fact]
    public async Task Safe_selection_entry_reports_detail_load_failure()
    {
        var query = new RecordingInboxQuery();
        InboxViewModel viewModel = CreateViewModel(query, CreateMetadata());
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        query.FailNextDetails = true;

        await viewModel.SelectManySafeAsync(
            [viewModel.Items[0]], TestContext.Current.CancellationToken);

        Assert.Contains(
            "Failed to load details",
            viewModel.OperationMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Batch_metadata_command_retries_inside_one_dialog_and_reloads_on_success()
    {
        var query = new RecordingInboxQuery();
        var batchMetadata = new RecordingBatchMetadataService
        {
            PrepareResult = new BatchMetadataEditorDto(2, [], [])
        };
        batchMetadata.ApplyResults.Enqueue(new BatchMetadataResult(
            false, 0, 0, 2, "batch.metadata.version_conflict"));
        batchMetadata.ApplyResults.Enqueue(new BatchMetadataResult(
            true, 2, 0, 2, null));
        var dialog = new RecordingBatchMetadataDialogService
        {
            SubmitTwiceBeforeClosing = true
        };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchMetadata: batchMetadata,
            batchMetadataDialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(2).ToArray(),
            TestContext.Current.CancellationToken);
        int searchesBefore = query.SearchCount;
        InboxFocusRequest? focus = null;
        viewModel.FocusRequested += (_, request) => focus = request;

        await viewModel.BatchEditMetadataCommand.ExecuteAsync(null);

        Assert.Equal(1, dialog.ShowCount);
        Assert.Equal(2, batchMetadata.ApplyCount);
        Assert.True(dialog.InputWasRetainedAfterFailure);
        Assert.True(query.SearchCount > searchesBefore);
        Assert.Contains(
            "Updated details for 2 items; 0 were unchanged.",
            viewModel.OperationMessage,
            StringComparison.Ordinal);
        Assert.Equal(InboxFocusTarget.List, focus?.Target);
    }

    [Fact]
    public async Task Batch_processing_passes_complete_snapshot_and_keeps_selection()
    {
        var query = new RecordingInboxQuery();
        var batchProcessing = new RecordingBatchProcessingService();
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchProcessing: batchProcessing);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(2).ToArray(),
            TestContext.Current.CancellationToken);
        batchProcessing.Result = new BatchProcessingResult(
        [
            new(viewModel.Selection.SelectedIds[0], 0,
                BatchProcessingItemOutcome.NotRequired, null),
            new(viewModel.Selection.SelectedIds[1], 1,
                BatchProcessingItemOutcome.Queued, null)
        ]);

        await viewModel.BatchStartProcessingCommand.ExecuteAsync(null);

        Assert.Equal(2, batchProcessing.LastSelection!.Count);
        Assert.Contains(
            "Queued 1; already queued 0; no processing required 1; needs attention 0.",
            viewModel.OperationMessage,
            StringComparison.Ordinal);
        Assert.Equal(2, viewModel.Selection.SelectedCount);
    }

    private static async Task<(InboxViewModel Model, RecordingInboxQuery Query,
        RecordingBatchIngestConfirmationService Confirmation, Guid[] Unfinished)>
        LoadIncompleteBatchAsync(
            bool twoRemaining = true,
            IUiStringProvider? strings = null,
            MetadataEditorViewModel? metadata = null)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(itemCount: 5);
        var ingest = new RecordingBatchIngestService();
        var confirmation = new RecordingBatchIngestConfirmationService { Confirmed = true };
        var vm = CreateViewModel(query, metadata ?? CreateMetadata(),
            batchIngest: ingest, batchConfirmation: confirmation, strings: strings);
        await vm.LoadAsync(token);
        int count = twoRemaining ? 3 : 2;
        await vm.SelectManyAsync(vm.Items.Take(count).ToArray(), token);
        Guid[] selected = vm.Selection.SelectedIds.ToArray();
        ingest.PreviewCurrentSelection = true;
        ingest.Result = new BatchIngestResult(selected.Select((id, index) =>
            new BatchIngestItemResult(id, index, index switch
            {
                0 => BatchIngestItemOutcome.Completed,
                1 => BatchIngestItemOutcome.Failed,
                _ => BatchIngestItemOutcome.NotStarted
            }, null)).ToArray(), twoRemaining);
        ingest.OnExecuteCompleted = () => query.Remove(selected[0]);
        await vm.BatchIngestCommand.ExecuteAsync(null);
        Assert.True(vm.BatchSummary.HasFinalResult);
        Assert.True(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        return (vm, query, confirmation, selected[1..]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Batch_unfinished_filter_keeps_only_the_exact_unchanged_cards(bool twoRemaining)
    {
        var (vm, query, _, unfinished) = await LoadIncompleteBatchAsync(twoRemaining);
        Assert.Equal(4, vm.Items.Count);
        var first = vm.Items.Single(item => item.Id == unfinished[0]);
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);

        Assert.Equal(unfinished, vm.Items.Select(item => item.Id));
        Assert.Equal(unfinished, vm.Selection.SelectedIds);
        Assert.Same(first, vm.Items[0]);
        query.Cards[^1] = query.Cards[^1] with { DisplayName = "changed outsider" };
        await vm.ApplyFiltersAsync(TestContext.Current.CancellationToken);
        Assert.Equal(unfinished, vm.Items.Select(item => item.Id));
        Assert.False(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Batch_unfinished_filter_retains_the_last_confirmed_ids_after_declining_a_new_preview()
    {
        var (vm, query, confirmation, unfinished) = await LoadIncompleteBatchAsync();
        confirmation.Confirmed = false;
        await vm.BatchIngestCommand.ExecuteAsync(null);
        Assert.Equal(2, confirmation.ShowCount);
        for (int i = 0; i < query.Cards.Count; i++)
            query.Cards[i] = query.Cards[i] with { DisplayName = $"updated-{i}" };
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);

        Assert.Equal(unfinished, vm.Items.Select(item => item.Id));
        Assert.Equal(1, vm.BatchSummary.CompletedCount);
    }

    [Fact]
    public async Task Batch_unfinished_filter_read_failure_keeps_the_previous_list_and_allows_retry()
    {
        var (vm, query, _, unfinished) = await LoadIncompleteBatchAsync();
        var before = vm.Items.ToArray();
        query.FailNextSearch = true;
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);

        Assert.Equal(before, vm.Items);
        Assert.False(vm.IsBusy);
        Assert.True(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);
        Assert.Equal(unfinished, vm.Items.Select(item => item.Id));
    }

    [Theory]
    [InlineData("en-US", "No incomplete items", "Could not refresh")]
    [InlineData("zh-Hans", "没有上次批量入库的未完成项", "列表刷新失败")]
    public async Task Batch_unfinished_filter_can_exit_from_empty_without_losing_search_or_status(
        string language, string empty, string failed)
    {
        var token = TestContext.Current.CancellationToken;
        var (vm, query, confirmation, unfinished) = await LoadIncompleteBatchAsync(
            twoRemaining: false, strings: UiStringTestData.FromResources(language));
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, vm.BatchFilterVisibility);
        Assert.Contains("1", vm.BatchFilterStatus, StringComparison.Ordinal);
        vm.SearchText = "item";
        vm.SelectedStateFilter = vm.StateFilters[1];
        await vm.ApplyFiltersAsync(token);
        var filters = new InboxQuery("item", InboxItemState.ReadyToTag);
        Assert.Equal(filters, query.LastQuery);
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);
        Assert.Equal(unfinished[0], Assert.Single(vm.Items).Id);
        query.Remove(unfinished[0]);
        await vm.ApplyFiltersAsync(token);
        Assert.Empty(vm.Items);
        Assert.False(vm.Selection.HasSelection);
        Assert.Contains(empty, vm.BatchFilterStatus, StringComparison.Ordinal);
        Assert.True(vm.ClearBatchIncompleteFilterCommand.CanExecute(null));

        query.FailNextSearch = true;
        await vm.ClearBatchIncompleteFilterCommand.ExecuteAsync(null);
        Assert.Empty(vm.Items);
        Assert.Contains(failed, vm.BatchFilterStatus, StringComparison.Ordinal);
        Assert.True(vm.ClearBatchIncompleteFilterCommand.CanExecute(null));
        await vm.ClearBatchIncompleteFilterCommand.ExecuteAsync(null);

        Assert.Equal(filters, query.LastQuery);
        Assert.Equal("item", vm.SearchText);
        Assert.Same(vm.StateFilters[1], vm.SelectedStateFilter);
        Assert.Equal(query.Cards.Select(card => card.Id), vm.Items.Select(item => item.Id));
        Assert.DoesNotContain(failed, vm.BatchFilterStatus, StringComparison.Ordinal);
        Assert.True(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        Assert.False(vm.ClearBatchIncompleteFilterCommand.CanExecute(null));
        Assert.Equal(1, confirmation.ShowCount);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("state")]
    [InlineData("cancel")]
    [InlineData("leave")]
    [InlineData("search-target")]
    public async Task Batch_unfinished_filter_cannot_replace_a_later_context(string action)
    {
        var token = TestContext.Current.CancellationToken;
        var (vm, query, _, _) = await LoadIncompleteBatchAsync();
        var response = new TaskCompletionSource<IReadOnlyList<InboxCardDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var before = vm.Items.ToArray();
        query.NextSearch = response.Task;
        Task filtering = vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.False(vm.ClearBatchIncompleteFilterCommand.CanExecute(null));
        Assert.False(vm.BatchIngestCommand.CanExecute(null));
        Assert.Contains("Updating", vm.BatchFilterStatus, StringComparison.Ordinal);
        Task<bool>? target = null;
        switch (action)
        {
            case "edit":
                vm.SearchText = "item";
                break;
            case "state":
                vm.SelectedStateFilter = vm.StateFilters[1];
                break;
            case "cancel":
                vm.ShowBatchIncompleteOnlyCommand.Cancel();
                break;
            case "leave":
                await vm.StopPageSessionAsync();
                break;
            case "search-target":
                target = vm.OpenSearchTargetAsync(before[^1].Id, token);
                break;
        }
        response.SetResult([]);
        await filtering.WaitAsync(TimeSpan.FromSeconds(5), token);
        if (target is not null)
        {
            Assert.True(await target.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.Equal(before[^1].Id, vm.SelectedItem?.Id);
        }
        else if (action == "leave")
        {
            Assert.False(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
            await vm.LoadAsync(token);
        }
        else
            await vm.ApplyFiltersAsync(token);

        Assert.Equal(before, vm.Items);
        Assert.False(vm.IsBusy);
        Assert.DoesNotContain("Updating", vm.BatchFilterStatus, StringComparison.Ordinal);
        Assert.True(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        Assert.False(vm.ClearBatchIncompleteFilterCommand.CanExecute(null));
    }

    [Fact]
    public async Task Batch_unfinished_filter_preserves_dirty_outside_item_until_its_save_succeeds()
    {
        var token = TestContext.Current.CancellationToken;
        var gateway = new RecordingMetadataGateway { FailNextSave = true };
        var metadata = new MetadataEditorViewModel(
            gateway, new BlockingDebounceScheduler(), UiStringTestData.MetadataEditor());
        var (vm, query, _, unfinished) = await LoadIncompleteBatchAsync(metadata: metadata);
        var other = vm.Items[^1];
        await vm.SelectAsync(other, token);
        metadata.DisplayName = "Draft kept";
        int searches = query.SearchCount;
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);

        Assert.Equal(searches, query.SearchCount);
        Assert.Same(other, vm.SelectedItem);
        Assert.True(metadata.HasPendingChanges);
        Assert.Equal("Draft kept", metadata.DisplayName);
        Assert.Contains("Edits are still pending", vm.BatchFilterStatus, StringComparison.Ordinal);
        Assert.True(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);
        Assert.Equal(unfinished, vm.Items.Select(item => item.Id));
        Assert.False(metadata.HasPendingChanges);
        Assert.Equal(2, gateway.SaveCount);
        Assert.All(gateway.SavedOwners, owner => Assert.Equal(other.Id, owner.Id));
        Assert.Null(vm.SelectedItem);
    }

    [Theory]
    [InlineData("became-ready")]
    [InlineData("wrong-id")]
    [InlineData("wrong-ordinal")]
    [InlineData("duplicate-preview")]
    [InlineData("version-changed")]
    public async Task Batch_approval_only_executes_reviewed_ready_ids_still_valid_at_entry(string change)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(itemCount: 4);
        var single = new RecordingIngestService(() => true);
        var store = new ChangingBatchSelectionStore(change);
        var service = new BatchIngestService(store, single);
        var confirmation = new RecordingBatchIngestConfirmationService { Confirmed = true };
        var vm = CreateViewModel(query, CreateMetadata(),
            batchIngest: service, batchConfirmation: confirmation);
        await vm.LoadAsync(token);
        var selected = new[] { vm.Items[0], vm.Items[2], vm.Items[3] };
        await vm.SelectManyAsync(selected, token);
        await vm.BatchIngestCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmation.ShowCount);
        Assert.Equal(new[] { selected[0].Id, selected[2].Id }, single.Calls);
        Assert.Equal(2, vm.BatchSummary.CompletedCount);
        Assert.Equal(new[] { selected[1].Id }, vm.Selection.SelectedIds);
        Assert.True(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        await vm.ShowBatchIncompleteOnlyCommand.ExecuteAsync(null);
        Assert.Same(selected[1], Assert.Single(vm.Items));
        if (change == "became-ready")
        {
            Assert.Equal(1, vm.BatchSummary.RequiresProcessingCount);
            Assert.DoesNotContain(selected[1].Id, store.ExecutionReads);
        }
        else
            Assert.Equal(1, vm.BatchSummary.FailedOrChangedCount);
    }

    [Theory]
    [InlineData("preview-selection")]
    [InlineData("preview-leave")]
    [InlineData("confirm-leave")]
    [InlineData("confirm-selection")]
    [InlineData("confirm-reselect")]
    [InlineData("confirm-version")]
    [InlineData("wrong-preview")]
    [InlineData("empty-preview")]
    public async Task Batch_approval_cannot_survive_a_stale_page_selection_or_unrelated_preview(
        string change)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(itemCount: 3);
        var service = new RecordingBatchIngestService
        {
            BlockPreview = change.StartsWith("preview-", StringComparison.Ordinal)
        };
        var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmation = new RecordingBatchIngestConfirmationService
        {
            Confirmed = true,
            NextConfirmation = change.StartsWith("confirm-", StringComparison.Ordinal)
                ? accepted.Task : null
        };
        var vm = CreateViewModel(query, CreateMetadata(),
            batchIngest: service, batchConfirmation: confirmation);
        await vm.LoadAsync(token);
        var original = vm.Items.Take(2).ToArray();
        await vm.SelectManyAsync(original, token);
        service.Preview = Preview(
            (original[0].Id, change == "empty-preview"
                ? BatchIngestPreviewCategory.ChangedOrInvalid : BatchIngestPreviewCategory.Ready),
            (change == "wrong-preview" ? vm.Items[2].Id : original[1].Id,
                BatchIngestPreviewCategory.RequiresProcessing));

        Task operation = vm.BatchIngestCommand.ExecuteAsync(null);
        if (service.BlockPreview)
            await service.WaitForPreviewAsync(token);
        if (change.StartsWith("confirm-", StringComparison.Ordinal))
            Assert.Equal(1, confirmation.ShowCount);
        if (change.EndsWith("-leave", StringComparison.Ordinal))
        {
            await vm.StopPageSessionAsync();
            await vm.LoadAsync(token);
        }
        if (change.EndsWith("-selection", StringComparison.Ordinal) || change == "confirm-reselect")
        {
            await vm.SelectManyAsync(vm.Items.Skip(1).ToArray(), token);
            if (change == "confirm-reselect")
                await vm.SelectManyAsync(original, token);
        }
        if (change == "confirm-version")
            original[0].UpdateMetadataVersion(999);
        service.ReleasePreview();
        accepted.SetResult(true);
        await operation.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(0, service.ExecuteCalls);
        Assert.False(vm.IsBusy);
        Assert.False(vm.BatchSummary.IsIngestRunning);
        Assert.False(vm.BatchSummary.HasFinalResult);
        if (service.BlockPreview || change == "wrong-preview")
            Assert.Equal(0, confirmation.ShowCount);
    }

    [Fact]
    public async Task Confirmed_batch_ingest_retains_only_unfinished_ids()
    {
        var query = new RecordingInboxQuery(itemCount: 3);
        var conflictDialog = new RecordingConflictDialogService();
        var batchIngest = new RecordingBatchIngestService();
        var confirmation = new RecordingBatchIngestConfirmationService
        {
            Confirmed = true
        };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            conflictDialog: conflictDialog,
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(3).ToArray(),
            TestContext.Current.CancellationToken);
        Guid[] selected = viewModel.Selection.SelectedIds.ToArray();
        batchIngest.Preview = Preview(
            (selected[0], BatchIngestPreviewCategory.Ready),
            (selected[1], BatchIngestPreviewCategory.Ready),
            (selected[2], BatchIngestPreviewCategory.ConflictBlocked));
        batchIngest.Result = new BatchIngestResult(
        [
            new(selected[0], 0, BatchIngestItemOutcome.Completed, null),
            new(selected[1], 1, BatchIngestItemOutcome.Completed, null)
        ], false);
        batchIngest.OnExecuteCompleted = () =>
        {
            query.Remove(selected[0]);
            query.Remove(selected[1]);
        };
        InboxFocusRequest? focus = null;
        viewModel.FocusRequested += (_, request) => focus = request;

        await viewModel.BatchIngestCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmation.ShowCount);
        Assert.Equal(selected.Take(2), batchIngest.LastSubmitted.Select(item => item.InboxItemId));
        Assert.Equal([selected[2]], viewModel.Selection.SelectedIds);
        Assert.Equal(2, viewModel.BatchSummary.CompletedCount);
        Assert.Equal(1, viewModel.BatchSummary.ConflictCount);
        Assert.Equal(0, conflictDialog.ShowCount);
        Assert.Equal(InboxFocusTarget.Item, focus?.Target);
        Assert.Equal(selected[2], focus?.InboxItemId);
    }

    [Fact]
    public async Task Batch_ingest_is_busy_while_preview_and_confirmation_are_open()
    {
        var query = new RecordingInboxQuery();
        var batchIngest = new RecordingBatchIngestService
        {
            BlockPreview = true,
            PreviewCurrentSelection = true
        };
        var confirmation = new RecordingBatchIngestConfirmationService
        {
            Confirmed = false
        };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(2).ToArray(),
            TestContext.Current.CancellationToken);

        Task command = viewModel.BatchIngestCommand.ExecuteAsync(null);
        await batchIngest.WaitForPreviewAsync(
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.BatchEditMetadataCommand.CanExecute(null));
        Assert.False(viewModel.BatchStartProcessingCommand.CanExecute(null));

        batchIngest.ReleasePreview();
        await command;
        Assert.Equal(1, confirmation.ShowCount);
        Assert.Equal(0, batchIngest.ExecuteCalls);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Cancelled_batch_confirmation_preserves_selection_and_reopens_the_same_preview_without_ingest()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(itemCount: 3);
        var batchIngest = new RecordingBatchIngestService
        {
            PreviewCurrentSelection = true
        };
        var confirmation = new RecordingBatchIngestConfirmationService
        {
            Confirmed = false
        };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(token);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(2).ToArray(),
            token);
        Guid[] selected = viewModel.Selection.SelectedIds.ToArray();
        InboxCardViewModel[] itemsBefore = viewModel.Items.ToArray();

        await viewModel.BatchIngestCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmation.ShowCount);
        Assert.Equal(0, batchIngest.ExecuteCalls);
        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.BatchSummary.HasFinalResult);
        Assert.Equal(selected, viewModel.Selection.SelectedIds);
        Assert.Equal(itemsBefore, viewModel.Items.ToArray());

        await viewModel.BatchIngestCommand.ExecuteAsync(null);

        Assert.Equal(2, confirmation.ShowCount);
        Assert.Equal(0, batchIngest.ExecuteCalls);
        Assert.Equal(2, confirmation.Previews.Count);
        Assert.All(confirmation.Previews, preview =>
        {
            Assert.Equal(
                selected,
                preview.Items.Select(item => item.InboxItemId));
            Assert.All(
                preview.Items,
                item => Assert.Equal(
                    BatchIngestPreviewCategory.Ready,
                    item.Category));
        });
        Assert.Equal(
            confirmation.Previews[0].Items.Select(item => (
                item.InboxItemId,
                item.Ordinal,
                item.SafeName,
                item.Category)),
            confirmation.Previews[1].Items.Select(item => (
                item.InboxItemId,
                item.Ordinal,
                item.SafeName,
                item.Category)));
        Assert.Equal(itemsBefore, viewModel.Items.ToArray());
    }

    [Fact]
    public async Task Cancelled_zero_ready_preview_hint_clears_when_selection_changes()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(itemCount: 3);
        var batchIngest = new RecordingBatchIngestService();
        var confirmation = new RecordingBatchIngestConfirmationService { Confirmed = false };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(token);
        await viewModel.SelectManyAsync(viewModel.Items.Take(2).ToArray(), token);
        Guid[] ids = viewModel.Selection.SelectedIds.ToArray();
        batchIngest.Preview = Preview(
            (ids[0], BatchIngestPreviewCategory.RequiresProcessing),
            (ids[1], BatchIngestPreviewCategory.RequiresProcessing));

        await viewModel.BatchIngestCommand.ExecuteAsync(null);

        Assert.Equal(
            UiStringTestData.Inbox().Get(UiTextKey.InboxBatchNoReady),
            viewModel.BatchIngestStatus);
        Assert.Equal(0, batchIngest.ExecuteCalls);

        await viewModel.SelectManyAsync([viewModel.Items[0]], token);

        Assert.Equal(string.Empty, viewModel.BatchIngestStatus);
        Assert.Equal(1, viewModel.Selection.SelectedCount);
    }

    [Fact]
    public async Task Cancelled_zero_ready_hint_survives_reorder_and_duplicate_selection_but_clears_on_real_change()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(itemCount: 3);
        var batchIngest = new RecordingBatchIngestService();
        var confirmation = new RecordingBatchIngestConfirmationService { Confirmed = false };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(token);
        await viewModel.SelectManyAsync(viewModel.Items.Take(2).ToArray(), token);
        Guid[] ids = viewModel.Selection.SelectedIds.ToArray();
        batchIngest.Preview = Preview(
            (ids[0], BatchIngestPreviewCategory.RequiresProcessing),
            (ids[1], BatchIngestPreviewCategory.RequiresProcessing));

        await viewModel.BatchIngestCommand.ExecuteAsync(null);
        string noReady = UiStringTestData.Inbox().Get(UiTextKey.InboxBatchNoReady);
        Assert.Equal(noReady, viewModel.BatchIngestStatus);
        Assert.Equal(0, batchIngest.ExecuteCalls);

        query.Cards.Reverse();
        await viewModel.ApplyFiltersAsync(token);
        Assert.True(ids.ToHashSet().SetEquals(viewModel.Selection.SelectedIds));
        Assert.Equal(noReady, viewModel.BatchIngestStatus);

        await viewModel.SelectManyAsync(
            viewModel.Selection.SelectedIds
                .Select(id => viewModel.Items.Single(item => item.Id == id))
                .ToArray(),
            token);
        Assert.Equal(noReady, viewModel.BatchIngestStatus);

        await viewModel.SelectManyAsync([viewModel.Items[0]], token);
        Assert.Equal(string.Empty, viewModel.BatchIngestStatus);
        Assert.Equal(1, viewModel.Selection.SelectedCount);
    }

    [Fact]
    public async Task Late_zero_ready_confirmation_cannot_overwrite_a_newer_selection()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(itemCount: 3);
        var batchIngest = new RecordingBatchIngestService();
        var gate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmation = new RecordingBatchIngestConfirmationService
        {
            NextConfirmation = gate.Task
        };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(token);
        await viewModel.SelectManyAsync(viewModel.Items.Take(2).ToArray(), token);
        Guid[] ids = viewModel.Selection.SelectedIds.ToArray();
        batchIngest.Preview = Preview(
            (ids[0], BatchIngestPreviewCategory.RequiresProcessing),
            (ids[1], BatchIngestPreviewCategory.RequiresProcessing));

        Task command = viewModel.BatchIngestCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => confirmation.ShowCount == 1, token);
        await viewModel.SelectManyAsync([viewModel.Items[0]], token);
        gate.SetResult(false);
        await command;

        Assert.Equal(1, viewModel.Selection.SelectedCount);
        Assert.DoesNotContain(
            "No selected files are ready to ingest",
            viewModel.BatchIngestStatus,
            StringComparison.Ordinal);
        Assert.Contains(
            "selection or file details changed",
            viewModel.BatchIngestStatus,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Committed_batch_result_is_not_cleared_by_later_selection_change()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery(itemCount: 3);
        var batchIngest = new RecordingBatchIngestService
        {
            PreviewCurrentSelection = true
        };
        var confirmation = new RecordingBatchIngestConfirmationService { Confirmed = true };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(token);
        await viewModel.SelectManyAsync(viewModel.Items.Take(2).ToArray(), token);
        Guid[] ids = viewModel.Selection.SelectedIds.ToArray();
        batchIngest.Result = new BatchIngestResult(
        [
            new(ids[0], 0, BatchIngestItemOutcome.Completed, null),
            new(ids[1], 1, BatchIngestItemOutcome.Completed, null)
        ], false);

        await viewModel.BatchIngestCommand.ExecuteAsync(null);
        string committedStatus = viewModel.BatchIngestStatus;
        Assert.NotEqual(string.Empty, committedStatus);

        await viewModel.SelectManyAsync([viewModel.Items[0]], token);

        Assert.Equal(committedStatus, viewModel.BatchIngestStatus);
    }

    [Fact]
    public async Task Batch_ingest_result_survives_list_refresh_failure()
    {
        var query = new RecordingInboxQuery();
        var batchIngest = new RecordingBatchIngestService();
        var confirmation = new RecordingBatchIngestConfirmationService
        {
            Confirmed = true
        };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(2).ToArray(),
            TestContext.Current.CancellationToken);
        Guid[] selected = viewModel.Selection.SelectedIds.ToArray();
        batchIngest.Preview = Preview(
            (selected[0], BatchIngestPreviewCategory.Ready),
            (selected[1], BatchIngestPreviewCategory.Ready));
        batchIngest.Result = new BatchIngestResult(
        [
            new(selected[0], 0, BatchIngestItemOutcome.Completed, null),
            new(selected[1], 1, BatchIngestItemOutcome.Failed, "io.failed")
        ], false);
        batchIngest.OnExecuteCompleted = () => query.FailNextSearch = true;

        await viewModel.BatchIngestCommand.ExecuteAsync(null);

        Assert.True(viewModel.BatchSummary.HasFinalResult);
        Assert.False(viewModel.BatchSummary.IsIngestRunning);
        Assert.Equal(1, viewModel.BatchSummary.CompletedCount);
        Assert.Equal(1, viewModel.BatchSummary.FailedOrChangedCount);
        Assert.Contains(
            "Ingested 1; incomplete 1.",
            viewModel.OperationMessage,
            StringComparison.Ordinal);
        Assert.Contains("Failed to refresh the list", viewModel.OperationMessage,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en-US", "No items were submitted", "could not be confirmed")]
    [InlineData("zh-Hans", "尚未提交入库", "无法确认批量入库结果")]
    public async Task Batch_approval_distinguishes_preview_failure_incomplete_receipt_and_explicit_retry(
        string language, string notSubmitted, string unknown)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var service = new RecordingBatchIngestService
        {
            PreviewCurrentSelection = true,
            PreviewError = new IOException("private-diagnostic")
        };
        var confirmation = new RecordingBatchIngestConfirmationService { Confirmed = true };
        var vm = CreateViewModel(query, CreateMetadata(),
            strings: UiStringTestData.FromResources(language),
            batchIngest: service, batchConfirmation: confirmation);
        await vm.LoadAsync(token);
        await vm.SelectManyAsync(vm.Items.ToArray(), token);
        Guid[] ids = vm.Selection.SelectedIds.ToArray();

        await vm.BatchIngestCommand.ExecuteAsync(null);
        Assert.Equal(0, service.ExecuteCalls);
        Assert.Equal(0, confirmation.ShowCount);
        Assert.Contains(notSubmitted, vm.BatchIngestStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("private-diagnostic", vm.BatchIngestStatus, StringComparison.Ordinal);
        service.PreviewError = null;
        await vm.BatchIngestCommand.ExecuteAsync(null);
        Assert.Equal(1, service.ExecuteCalls);
        Assert.Contains(unknown, vm.BatchIngestStatus, StringComparison.Ordinal);
        Assert.False(vm.BatchSummary.HasFinalResult);
        Assert.False(vm.IsBusy);
        Assert.Equal(ids, vm.Selection.SelectedIds);

        service.Result = new BatchIngestResult(
        [
            new(ids[0], 0, BatchIngestItemOutcome.Completed, null),
            new(Guid.NewGuid(), 1, BatchIngestItemOutcome.Completed, null)
        ], false);
        await vm.BatchIngestCommand.ExecuteAsync(null);
        Assert.Equal(2, service.ExecuteCalls);
        Assert.Contains(unknown, vm.BatchIngestStatus, StringComparison.Ordinal);
        Assert.False(vm.BatchSummary.HasFinalResult);

        await vm.RefreshCommand.ExecuteAsync(null);
        service.Result = new BatchIngestResult(
        [
            new(ids[0], 0, BatchIngestItemOutcome.Completed, null),
            new(ids[1], 1, BatchIngestItemOutcome.Completed, null)
        ], false);
        service.OnExecuteCompleted = () => query.Cards.Clear();
        await vm.BatchIngestCommand.ExecuteAsync(null);

        Assert.Equal(3, service.ExecuteCalls);
        Assert.Equal(3, confirmation.ShowCount);
        Assert.DoesNotContain(unknown, vm.BatchIngestStatus, StringComparison.Ordinal);
        Assert.Equal(2, vm.BatchSummary.CompletedCount);
        Assert.True(vm.BatchSummary.HasFinalResult);
        Assert.Empty(vm.Items);
        Assert.False(vm.ShowBatchIncompleteOnlyCommand.CanExecute(null));
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.BatchFilterVisibility);
    }

    [Fact]
    public async Task Batch_ingest_execution_failure_ends_running_state()
    {
        var query = new RecordingInboxQuery();
        var batchIngest = new RecordingBatchIngestService
        {
            PreviewCurrentSelection = true,
            ExecuteException = new InvalidOperationException("execute failed")
        };
        var confirmation = new RecordingBatchIngestConfirmationService
        {
            Confirmed = true
        };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(2).ToArray(),
            TestContext.Current.CancellationToken);

        await viewModel.BatchIngestCommand.ExecuteAsync(null);

        Assert.Equal(1, batchIngest.ExecuteCalls);
        Assert.Contains("could not be confirmed", viewModel.BatchIngestStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("execute failed", viewModel.BatchIngestStatus, StringComparison.Ordinal);
        Assert.False(viewModel.BatchSummary.HasFinalResult);
        Assert.False(viewModel.BatchSummary.IsIngestRunning);
        Assert.False(viewModel.BatchSummary.CanStopAfterCurrent);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Stop_command_cancels_only_between_item_token()
    {
        var query = new RecordingInboxQuery();
        var batchIngest = new RecordingBatchIngestService();
        var confirmation = new RecordingBatchIngestConfirmationService
        {
            Confirmed = true
        };
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            batchIngest: batchIngest,
            batchConfirmation: confirmation);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectManyAsync(
            viewModel.Items.Take(2).ToArray(),
            TestContext.Current.CancellationToken);
        Guid[] selected = viewModel.Selection.SelectedIds.ToArray();
        batchIngest.Preview = Preview(
            (selected[0], BatchIngestPreviewCategory.Ready),
            (selected[1], BatchIngestPreviewCategory.Ready));
        batchIngest.Result = new BatchIngestResult(
        [
            new(selected[0], 0, BatchIngestItemOutcome.Completed, null),
            new(selected[1], 1, BatchIngestItemOutcome.NotStarted, null)
        ], true);
        batchIngest.OnFirstProgress = () =>
        {
            viewModel.StopBatchIngestCommand.Execute(null);
            Assert.False(viewModel.StopBatchIngestCommand.CanExecute(null));
            Assert.Contains("Stopping", viewModel.BatchIngestStatus, StringComparison.Ordinal);
        };

        await viewModel.BatchIngestCommand.ExecuteAsync(null);

        Assert.Contains("not started", viewModel.BatchIngestStatus, StringComparison.Ordinal);
        Assert.Equal(1, viewModel.BatchSummary.NotStartedCount);
        Assert.True(batchIngest.StopTokenWasCancelled);
        Assert.False(batchIngest.OperationTokenWasCancelled);
    }

    [Fact]
    public async Task Burst_item_notifications_trigger_one_debounced_query_reload()
    {
        var query = new RecordingInboxQuery();
        var activity = new RecordingActivityNotifier();
        var debounce = new ControlledDebounceScheduler();
        InboxViewModel viewModel = CreateViewModel(
            query,
            CreateMetadata(),
            activity: activity,
            activityDebounce: debounce);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        int baseline = query.SearchCount;

        activity.Publish(InboxActivityKind.ItemChanged);
        activity.Publish(InboxActivityKind.ItemChanged);
        activity.Publish(InboxActivityKind.ItemChanged);
        debounce.ReleaseLatest();
        await WaitUntilAsync(
            () => query.SearchCount == baseline + 1,
            TestContext.Current.CancellationToken);

        Assert.Equal(baseline + 1, query.SearchCount);
    }

    private static InboxViewModel CreateViewModel(
        IInboxQueryService query,
        MetadataEditorViewModel metadata,
        IIngestService? ingest = null,
        IProcessingCommandService? processingCommands = null,
        IProcessingDiagnosticsService? diagnostics = null,
        IConflictQueryService? conflicts = null,
        IConflictResolutionService? conflictResolution = null,
        IConflictDialogService? conflictDialog = null,
        IIngestRecoveryService? recovery = null,
        IRecoveryRevealService? recoveryReveal = null,
        IInboxActivityNotifier? activity = null,
        IBatchMetadataService? batchMetadata = null,
        IBatchMetadataDialogService? batchMetadataDialog = null,
        IBatchProcessingService? batchProcessing = null,
        IBatchIngestService? batchIngest = null,
        IBatchIngestConfirmationService? batchConfirmation = null,
        IDebounceScheduler? activityDebounce = null,
        IInboxBatchSummaryService? batchSummary = null,
        IPageRefreshLoop? pageRefresh = null,
        IInboxScanner? scanner = null,
        IUiStringProvider? strings = null,
        IThumbnailPresentationLoader? thumbnailLoader = null,
        DesktopSpaceIdentityPresentation? spaceIdentity = null)
    {
        IUiStringProvider text = strings ?? UiStringTestData.Inbox();
        DesktopSpaceIdentityPresentation identity = spaceIdentity
            ?? new DesktopSpaceIdentityPresentation(
                new DesktopSpaceIdentity(ManagedContext: null),
                text);
        return new(
            query,
            scanner ?? new CompletedScanner(),
            activity ?? new RecordingActivityNotifier(),
            new ImmediateDispatcher(),
            activityDebounce ?? new ImmediateDebounceScheduler(),
            new MissingPreviewResolver(),
            new InboxInspectorViewModel(metadata, text),
            new InboxSelectionViewModel(),
            new InboxBatchSummaryViewModel(
                batchSummary ?? new RecordingBatchSummaryService(),
                text),
            text,
            identity,
            batchMetadata ?? new RecordingBatchMetadataService(),
            batchMetadataDialog ?? new RecordingBatchMetadataDialogService(),
            batchProcessing ?? new RecordingBatchProcessingService(),
            batchIngest ?? new RecordingBatchIngestService(),
            batchConfirmation ?? new RecordingBatchIngestConfirmationService(),
            ingest ?? new RecordingIngestService(() => true),
            recovery ?? new NoOpRecoveryService(),
            conflicts ?? new FixedConflictQueryService(null),
            conflictResolution ?? new RecordingConflictResolutionService(),
            conflictDialog ?? new RecordingConflictDialogService(),
            thumbnailLoader ?? new MissingThumbnailLoader(),
            new MediaOperationCoordinator(),
            processingCommands ?? new RecordingProcessingCommandService(),
            diagnostics,
            recoveryReveal,
            pageRefresh);
    }

    private static RecoverySummaryDto Recovery(IngestOperationStage stage) =>
        new(
            Guid.NewGuid(),
            stage,
            stage == IngestOperationStage.RecoveryBlocked
                ? IngestOperationStage.FileCommitted
                : null,
            null,
            0,
            null);

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 50 && !condition(); attempt++)
        {
            await Task.Delay(10, cancellationToken);
        }

        Assert.True(condition());
    }

    private static ConflictCaseDto ConflictCase(Guid inboxItemId)
    {
        Guid matchId = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var metadata = new ConflictMetadataSnapshot(null, [], null, []);
        var technical = new ConflictTechnicalMetadata("jpg", 100, 100, null);
        var incoming = new ConflictMediaDto(
            inboxItemId,
            true,
            false,
            null,
            "photo.jpg",
            "photo.jpg",
            MediaKind.Image,
            3,
            DateTimeOffset.UtcNow,
            new string('A', 64),
            ConflictReason.None,
            metadata,
            technical,
            null);
        var match = new ConflictMediaDto(
            matchId,
            false,
            true,
            Guid.NewGuid(),
            "photo.jpg",
            "旧图片",
            MediaKind.Image,
            3,
            DateTimeOffset.UtcNow,
            new string('B', 64),
            ConflictReason.Name,
            metadata,
            technical,
            null);
        return new ConflictCaseDto(
            Guid.Parse("44444444-4444-4444-4444-444444444444"),
            inboxItemId,
            incoming,
            [match],
            null,
            null,
            matchId,
            true);
    }

    private static MetadataEditorViewModel CreateMetadata() =>
        new(
            new RecordingMetadataGateway(),
            new BlockingDebounceScheduler(),
            UiStringTestData.MetadataEditor());

    private static PreprocessingHistoryRowViewModel HistoryRow(Guid inboxItemId)
    {
        Guid jobId = Guid.Parse("77777777-7777-7777-7777-777777777777");
        DateTimeOffset queuedAt =
            new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
        var source = new PreprocessingHistoryRow(
            jobId,
            jobId.ToString("N"),
            inboxItemId,
            "processed-pair.mp4",
            PreprocessingHistoryState.Succeeded,
            1,
            "merge",
            100,
            null,
            false,
            "2026-11-23T12:00:00.0000000Z",
            queuedAt.UtcDateTime.Ticks,
            queuedAt,
            queuedAt,
            queuedAt,
            null,
            []);
        return new(
            source,
            "job",
            "inbox",
            "attempt",
            "succeeded",
            "time",
            "merge",
            "100%",
            null,
            null,
            null,
            null,
            "history row",
            "open",
            "open history inbox",
            "output",
            "open output",
            "retry",
            "retry history row",
            "view Inbox history",
            "view Inbox history for history row");
    }

    private sealed class RecordingInboxQuery : IInboxQueryService
    {
        private readonly TaskCompletionSource _delayedDetailsStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _delayedDetailsRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Guid? _delayedDetailsId;
        private readonly InboxAction allowedActions;

        public RecordingInboxQuery(
            int itemCount = 2,
            InboxItemState state = InboxItemState.ReadyToTag,
            InboxAction allowedActions = InboxAction.Preview
                | InboxAction.EditMetadata | InboxAction.Ingest)
        {
            this.allowedActions = allowedActions;
            Guid[] fixedIds =
            [
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Guid.Parse("22222222-2222-2222-2222-222222222222")
            ];
            Cards = Enumerable.Range(0, itemCount)
                .Select(index => Card(
                    index < fixedIds.Length ? fixedIds[index] : Guid.NewGuid(),
                    $"item-{index}.jpg",
                    state))
                .ToList();
        }

        public List<InboxCardDto> Cards { get; }

        public void RemoveAllExcept(Guid inboxItemId) =>
            Cards.RemoveAll(card => card.Id != inboxItemId);

        public void Remove(Guid inboxItemId) =>
            Cards.RemoveAll(card => card.Id == inboxItemId);

        public InboxQuery? LastQuery { get; private set; }

        public int SearchCount { get; private set; }

        public bool FailNextDetails { get; set; }

        public Func<InboxDetailsDto, InboxDetailsDto?>? NextDetails { get; set; }

        public bool FailNextSearch { get; set; }

        public Task<IReadOnlyList<InboxCardDto>>? NextSearch { get; set; }

        public CancellationToken LastSearchToken { get; private set; }

        public void DelayDetailsFor(Guid inboxItemId) =>
            _delayedDetailsId = inboxItemId;

        public Task WaitForDelayedDetailsAsync(CancellationToken cancellationToken) =>
            _delayedDetailsStarted.Task.WaitAsync(cancellationToken);

        public void ReleaseDelayedDetails() =>
            _delayedDetailsRelease.TrySetResult();

        public Task<IReadOnlyList<InboxCardDto>> SearchAsync(
            InboxQuery query,
            CancellationToken cancellationToken)
        {
            if (FailNextSearch)
            {
                FailNextSearch = false;
                throw new InvalidOperationException("search failed");
            }

            LastSearchToken = cancellationToken;
            LastQuery = query;
            SearchCount++;
            if (NextSearch is { } deferred)
            {
                NextSearch = null;
                return deferred;
            }
            return Task.FromResult<IReadOnlyList<InboxCardDto>>(Cards.ToArray());
        }

        public async Task<InboxDetailsDto?> GetDetailsAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            if (FailNextDetails)
            {
                FailNextDetails = false;
                throw new InvalidOperationException("detail query failed");
            }

            if (_delayedDetailsId == inboxItemId)
            {
                _delayedDetailsStarted.TrySetResult();
                await _delayedDetailsRelease.Task.WaitAsync(cancellationToken);
                _delayedDetailsId = null;
            }

            InboxCardDto card = Cards.Single(item => item.Id == inboxItemId);
            var owner = new MetadataOwner(MetadataOwnerKind.InboxItem, inboxItemId);
            var details = new InboxDetailsDto(
                card,
                [],
                null,
                new MetadataDocument(owner, null, [], null, [], 0),
                allowedActions,
                null,
                null,
                false);
            var transform = NextDetails;
            NextDetails = null;
            return transform is null ? details : transform(details);
        }

        public Func<InboxMissingReview, Task<InboxMissingClearOutcome>>? OnReviewedClear { get; init; }

        public List<InboxMissingReview> ReviewedClears { get; } = [];

        public Task<InboxMissingClearOutcome> ClearReviewedMissingAsync(
            InboxMissingReview review, CancellationToken cancellationToken)
        {
            ReviewedClears.Add(review);
            return OnReviewedClear?.Invoke(review) ?? Task.FromResult(InboxMissingClearOutcome.Unavailable);
        }

        public int ClearMissingCalls { get; private set; }

        public Task ClearMissingAsync(Guid inboxItemId, CancellationToken cancellationToken)
        {
            ClearMissingCalls++;
            return Task.CompletedTask;
        }

        private static InboxCardDto Card(
            Guid id,
            string filename,
            InboxItemState state) =>
            new(
                id,
                filename,
                filename,
                MediaKind.Image,
                state,
                state == InboxItemState.ReadyToTag
                    ? "待入库"
                    : state.ToString(),
                state == InboxItemState.ReadyToTag);
    }

    private sealed class RecordingBatchSummaryService : IInboxBatchSummaryService
    {
        public IReadOnlyList<InboxSelectionEntry>? LastSelection { get; private set; }

        public Task<InboxBatchSummaryDto> SummarizeAsync(
            IReadOnlyList<InboxSelectionEntry> selection,
            CancellationToken cancellationToken)
        {
            LastSelection = selection;
            return Task.FromResult(new InboxBatchSummaryDto(
                selection.Count,
                selection.Count,
                0,
                selection.Count,
                0,
                0,
                0,
                0,
                0,
                true,
                true,
                selection.Count >= 2));
        }
    }

    private sealed class RecordingBatchProcessingService : IBatchProcessingService
    {
        public BatchProcessingResult Result { get; set; } = new([]);

        public IReadOnlyList<InboxSelectionEntry>? LastSelection { get; private set; }

        public Task<BatchProcessingResult> StartAsync(
            IReadOnlyList<InboxSelectionEntry> selection,
            CancellationToken cancellationToken)
        {
            LastSelection = selection;
            return Task.FromResult(Result);
        }
    }

    private sealed class ChangingBatchSelectionStore(string change) : IInboxSelectionStore
    {
        public List<Guid> ExecutionReads { get; } = [];

        public Task<IReadOnlyList<InboxSelectionItemDto>> LoadAsync(
            IReadOnlyList<InboxSelectionEntry> selection,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool preview = selection.Count > 1;
            List<InboxSelectionItemDto> rows = [];
            foreach (var entry in selection)
            {
                if (!preview)
                    ExecutionReads.Add(entry.InboxItemId);
                bool middle = entry.Ordinal == 2;
                bool ready = !middle || !preview || change != "became-ready";
                var row = new InboxSelectionItemDto(
                    entry.InboxItemId, entry.ExpectedMetadataVersion, entry.Ordinal,
                    MediaKind.Image, ready ? InboxItemState.ReadyToTag : InboxItemState.RequiresProcessing,
                    ready ? InboxAction.Ingest : InboxAction.StartProcessing, "same-name.jpg");
                if (middle && !preview)
                {
                    row = change switch
                    {
                        "wrong-id" => row with { InboxItemId = Guid.NewGuid() },
                        "wrong-ordinal" => row with { Ordinal = 0 },
                        "version-changed" => row with { MetadataVersion = row.MetadataVersion + 1 },
                        _ => row
                    };
                }
                rows.Add(row);
                if (preview && middle && change == "duplicate-preview")
                    rows.Add(row);
            }
            return Task.FromResult<IReadOnlyList<InboxSelectionItemDto>>(rows);
        }
    }

    private sealed class RecordingBatchIngestService : IBatchIngestService
    {
        private readonly TaskCompletionSource _previewStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _previewRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BatchIngestPreviewDto Preview { get; set; } = new([]);

        public BatchIngestResult Result { get; set; } = new([], false);

        public int ExecuteCalls { get; private set; }

        public IReadOnlyList<InboxSelectionEntry> LastSubmitted { get; private set; } = [];

        public bool PreviewCurrentSelection { get; set; }

        public Exception? PreviewError { get; set; }

        public Exception? ExecuteException { get; init; }

        public Action? OnFirstProgress { get; set; }

        public Action? OnExecuteCompleted { get; set; }

        public bool StopTokenWasCancelled { get; private set; }

        public bool OperationTokenWasCancelled { get; private set; }

        public bool BlockPreview { get; init; }

        public Task WaitForPreviewAsync(CancellationToken cancellationToken) =>
            _previewStarted.Task.WaitAsync(cancellationToken);

        public void ReleasePreview() => _previewRelease.TrySetResult();

        public async Task<BatchIngestPreviewDto> PreviewAsync(
            IReadOnlyList<InboxSelectionEntry> selection,
            CancellationToken cancellationToken)
        {
            _previewStarted.TrySetResult();
            if (BlockPreview)
            {
                await _previewRelease.Task.WaitAsync(cancellationToken);
            }

            if (PreviewError is not null)
                throw PreviewError;
            return PreviewCurrentSelection
                ? new BatchIngestPreviewDto(selection.Select(entry =>
                    new BatchIngestPreviewItemDto(entry.InboxItemId, entry.Ordinal,
                        $"file-{entry.Ordinal}", BatchIngestPreviewCategory.Ready)).ToArray())
                : Preview;
        }

        public Task<BatchIngestResult> ExecuteAsync(
            IReadOnlyList<InboxSelectionEntry> selection,
            IProgress<BatchIngestProgress>? progress,
            CancellationToken stopAfterCurrent,
            CancellationToken cancellationToken)
        {
            ExecuteCalls++;
            LastSubmitted = selection.ToArray();
            if (ExecuteException is not null)
            {
                throw ExecuteException;
            }

            if (selection.Count > 0)
            {
                progress?.Report(new BatchIngestProgress(
                    1,
                    selection.Count,
                    1,
                    selection[0].InboxItemId,
                    "item-0"));
            }

            OnFirstProgress?.Invoke();
            StopTokenWasCancelled = stopAfterCurrent.IsCancellationRequested;
            OperationTokenWasCancelled = cancellationToken.IsCancellationRequested;
            OnExecuteCompleted?.Invoke();
            return Task.FromResult(Result);
        }
    }

    private sealed class RecordingBatchIngestConfirmationService
        : IBatchIngestConfirmationService
    {
        public bool Confirmed { get; set; }

        public int ShowCount { get; private set; }

        public List<BatchIngestPreviewDto> Previews { get; } = [];

        public Task<bool>? NextConfirmation { get; init; }

        public Task<bool> ConfirmAsync(
            BatchIngestPreviewDto preview,
            CancellationToken cancellationToken)
        {
            ShowCount++;
            Previews.Add(preview);
            return NextConfirmation ?? Task.FromResult(Confirmed);
        }
    }

    private static BatchIngestPreviewDto Preview(
        params (Guid Id, BatchIngestPreviewCategory Category)[] items) =>
        new(items.Select((item, ordinal) => new BatchIngestPreviewItemDto(
            item.Id,
            ordinal,
            $"item-{ordinal}",
            item.Category)).ToArray());

    private sealed class RecordingBatchMetadataService : IBatchMetadataService
    {
        public BatchMetadataEditorDto? PrepareResult { get; set; }

        public Queue<BatchMetadataResult> ApplyResults { get; } = [];

        public int ApplyCount { get; private set; }

        public Task<BatchMetadataEditorDto?> PrepareAsync(
            IReadOnlyList<InboxSelectionEntry> selection,
            CancellationToken cancellationToken) =>
            Task.FromResult<BatchMetadataEditorDto?>(PrepareResult
                ?? new BatchMetadataEditorDto(selection.Count, [], []));

        public Task<BatchMetadataResult> ApplyAsync(
            BatchMetadataCommand command,
            CancellationToken cancellationToken)
        {
            ApplyCount++;
            return Task.FromResult(ApplyResults.Count > 0
                ? ApplyResults.Dequeue()
                : new BatchMetadataResult(
                    true,
                    command.Selection.Count,
                    0,
                    command.Selection.Count,
                    null));
        }
    }

    private sealed class RecordingBatchMetadataDialogService
        : IBatchMetadataDialogService
    {
        public bool SubmitTwiceBeforeClosing { get; init; }

        public int ShowCount { get; private set; }

        public bool InputWasRetainedAfterFailure { get; private set; }

        public async Task<BatchMetadataDialogResult> ShowAsync(
            BatchMetadataEditorDto editor,
            IReadOnlyList<InboxSelectionEntry> selection,
            Func<BatchMetadataCommand, CancellationToken,
                Task<BatchMetadataResult>> submit,
            CancellationToken cancellationToken)
        {
            ShowCount++;
            BatchMetadataCommand command = BatchMetadataCommand.Create(
                selection,
                BatchMetadataMode.Add,
                new BatchMetadataSetEdit(
                    BatchMetadataFieldOperation.Add,
                    [BatchTaxonomyReference.New(
                        TaxonomyKind.Author,
                        "作者甲")]),
                BatchMetadataSeriesEdit.Unchanged,
                BatchMetadataSetEdit.Unchanged);
            BatchMetadataResult result = await submit(command, cancellationToken);
            if (SubmitTwiceBeforeClosing && !result.Succeeded)
            {
                InputWasRetainedAfterFailure = true;
                result = await submit(command, cancellationToken);
            }

            return new BatchMetadataDialogResult(result.Succeeded, result);
        }
    }

    private sealed class RecordingMetadataGateway : IMetadataEditorService
    {
        private TaskCompletionSource? blockedSaveStarted;
        private TaskCompletionSource? blockedSaveRelease;

        public int SaveCount { get; private set; }

        public bool FailNextSave { get; set; }

        public List<MetadataOwner> SavedOwners { get; } = [];

        public void BlockNextSave()
        {
            blockedSaveStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            blockedSaveRelease = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Task WaitForBlockedSaveAsync(CancellationToken cancellationToken) =>
            (blockedSaveStarted ?? throw new InvalidOperationException(
                "No save block was configured.")).Task.WaitAsync(cancellationToken);

        public void ReleaseBlockedSave() => blockedSaveRelease?.TrySetResult();

        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken) =>
            Task.FromResult<MetadataDocument?>(new MetadataDocument(
                owner,
                null,
                [],
                null,
                [],
                0));

        public async Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken)
        {
            SaveCount++;
            SavedOwners.Add(owner);
            TaskCompletionSource? started = blockedSaveStarted;
            TaskCompletionSource? release = blockedSaveRelease;
            started?.TrySetResult();
            if (release is not null)
            {
                await release.Task.WaitAsync(cancellationToken);
                blockedSaveRelease = null;
            }

            if (FailNextSave)
            {
                FailNextSave = false;
                return new MetadataSaveResult(false, update.ExpectedVersion, "save.failed");
            }
            return new MetadataSaveResult(
                true,
                update.ExpectedVersion + 1,
                null);
        }
    }

    private sealed class HistoryDirtyMetadataGateway(
        Guid itemA,
        string initialA,
        Guid itemB,
        string initialB) : IMetadataEditorService
    {
        private readonly Dictionary<Guid, string?> _displayNames = new()
        {
            [itemA] = initialA,
            [itemB] = initialB,
        };
        private readonly Dictionary<Guid, long> _versions = new();

        public int SaveCount { get; private set; }

        public List<MetadataOwner> SavedOwners { get; } = [];

        public string? DisplayNameFor(Guid inboxItemId) =>
            _displayNames[inboxItemId];

        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<MetadataDocument?>(new MetadataDocument(
                owner,
                _displayNames[owner.Id],
                [],
                null,
                [],
                _versions.GetValueOrDefault(owner.Id)));
        }

        public Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SaveCount++;
            SavedOwners.Add(owner);
            long expected = _versions.GetValueOrDefault(owner.Id);
            if (update.ExpectedVersion != expected)
            {
                return Task.FromResult(new MetadataSaveResult(
                    false,
                    expected,
                    "metadata.version_conflict"));
            }

            _displayNames[owner.Id] = update.DisplayName;
            _versions[owner.Id] = expected + 1;
            return Task.FromResult(new MetadataSaveResult(
                true,
                expected + 1,
                null));
        }
    }

    private sealed class InboxLookupSqliteFixture : IDisposable
    {
        public static readonly Guid TargetJobId =
            Guid.Parse("83afc0de-0000-4000-8000-000000000001");
        public static readonly Guid ControlJobId =
            Guid.Parse("83afc0de-0000-4000-8000-000000000054");
        public static readonly Guid TargetInboxId =
            Guid.Parse("81000000-0000-0000-0000-000000000001");
        public static readonly Guid ControlInboxId =
            Guid.Parse("81000000-0000-0000-0000-000000000054");

        private readonly string _root;

        private InboxLookupSqliteFixture(
            string root,
            DbContextOptions<MediaDesktopDbContext> options)
        {
            _root = root;
            Factory = new TestContextFactory(options);
            DiagnosticFactory = new TestDiagnosticContextFactory(options);
        }

        public IDbContextFactory<MediaDesktopDbContext> Factory { get; }

        public IReadOnlyDiagnosticDbContextFactory DiagnosticFactory { get; }

        public static async Task<InboxLookupSqliteFixture> CreateAsync()
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                $"tracefold-d4-inbox-lookup-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(
                    $"Data Source={Path.Combine(root, "lookup.db")};Pooling=False")
                .Options;
            var fixture = new InboxLookupSqliteFixture(root, options);
            await using MediaDesktopDbContext context =
                await fixture.Factory.CreateDbContextAsync();
            await context.Database.MigrateAsync();
            return fixture;
        }

        public async Task SeedProcessingHistoryAsync(
            int total,
            CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(total, 3);
            DateTimeOffset instant =
                DateTimeOffset.Parse("2026-12-04T12:00:00Z");
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            await using var transaction =
                await context.Database.BeginTransactionAsync(cancellationToken);
            for (int ordinal = 1; ordinal <= total; ordinal++)
            {
                string suffix = ordinal.ToString("D12", CultureInfo.InvariantCulture);
                bool isTarget = ordinal == 1;
                bool isInterrupted = ordinal == 2;
                bool isControl = ordinal == total;
                bool isFailed = isTarget || isControl;
                string state = isFailed
                    ? "failed"
                    : isInterrupted
                        ? "processinginterrupted"
                        : "requiresprocessing";
                string jobStatus = isFailed
                    ? "failed"
                    : isInterrupted
                        ? "interrupted"
                        : "cancelled";
                string filename = isFailed
                    ? "同名筛选目标.mp4"
                    : isInterrupted
                        ? "中断筛选目标.mp4"
                        : $"取消筛选填充 {ordinal - 2:D2}.mp4";
                string? errorCode = isTarget
                    ? "processing.ffmpeg_failed"
                    : isControl
                        ? "processing.decoy_failed"
                        : isInterrupted
                            ? "processing.interrupted"
                            : null;
                Guid inboxId = Guid.Parse(
                    "81000000-0000-0000-0000-" + suffix);
                Guid planId = Guid.Parse(
                    "82000000-0000-0000-0000-" + suffix);
                Guid jobId = Guid.Parse(
                    "83afc0de-0000-4000-8000-" + suffix);

                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO inbox_items
                        (id, state, media_kind, actual_filename, grouping_rule,
                         required_capability, error_code, is_retryable,
                         created_at_utc, updated_at_utc)
                    VALUES
                        ({inboxId}, {state}, {"video"}, {filename}, {"mp4_m4a"},
                         {"mp4_m4a_merge"}, {errorCode}, {isFailed || isInterrupted},
                         {instant}, {instant});
                    """, cancellationToken);
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO processing_plans
                        (id, capability, created_at_utc, inbox_item_id,
                         output_filename, processor_display_name, processor_key,
                         processor_version, step_keys_json,
                         work_directory_relative_path)
                    VALUES
                        ({planId}, {"mp4_m4a_merge"}, {instant}, {inboxId},
                         {filename + ".merged.mp4"}, {"Synthetic history processor"},
                         {"tracefold.history.lookup"}, {"1"}, {"[]"},
                         {$"history/{suffix}"});
                    """, cancellationToken);
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO processing_jobs
                        (id, plan_id, inbox_item_id, active_inbox_item_id,
                         attempt, status, current_step_key, progress_percent,
                         error_code, is_retryable, correlation_id,
                         queued_at_utc, started_at_utc, finished_at_utc,
                         updated_at_utc)
                    VALUES
                        ({jobId}, {planId}, {inboxId}, {(Guid?)null}, {1},
                         {jobStatus}, {(isFailed || isInterrupted ? "probe" : null)},
                         {(isFailed || isInterrupted ? 40 : 0)}, {errorCode},
                         {isFailed || isInterrupted}, {$"d4-lookup-{suffix}"},
                         {instant}, {(isFailed || isInterrupted ? instant : (DateTimeOffset?)null)},
                         {instant.AddSeconds(10)}, {instant.AddSeconds(10)});
                    """, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        public async Task SeedInboxDetailsAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            await using var transaction =
                await context.Database.BeginTransactionAsync(cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO metadata_drafts
                    (inbox_item_id, display_name, series_id, version, updated_at_utc)
                SELECT item.id, item.actual_filename, NULL, 0, item.updated_at_utc
                FROM inbox_items AS item
                WHERE NOT EXISTS
                (
                    SELECT 1
                    FROM metadata_drafts AS draft
                    WHERE draft.inbox_item_id = item.id
                );
                """, cancellationToken);

            Guid[] inboxIds = await context.InboxItems
                .AsNoTracking()
                .OrderBy(item => item.Id)
                .Select(item => item.Id)
                .ToArrayAsync(cancellationToken);
            foreach (Guid inboxId in inboxIds)
            {
                string stem = inboxId.ToString("N");
                foreach ((string extension, string kind, bool primary) entry in
                    new[]
                    {
                        (".mp4", "VIDEO", true),
                        (".m4a", "AUDIO", false),
                    })
                {
                    string path =
                        $"C:/INBOX/{stem.ToUpperInvariant()}{entry.kind}{entry.extension}";
                    await context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO source_files
                            (id, inbox_item_id, normalized_path, active_path_key,
                             filename, extension, size, last_write_time_utc,
                             first_observed_at_utc, stable_observation_count,
                             sha256, is_present, is_primary)
                        VALUES
                            ({Guid.NewGuid()}, {inboxId}, {path}, {path},
                             {stem + entry.kind.ToLowerInvariant() + entry.extension},
                             {entry.extension}, {128L}, {DateTimeOffset.Parse("2026-12-04T12:00:00Z")},
                             {DateTimeOffset.Parse("2026-12-04T12:00:00Z")}, {2},
                             {new string(entry.primary ? 'A' : 'B', 64)}, {true}, {entry.primary});
                        """, cancellationToken);
                }
            }

            await transaction.CommitAsync(cancellationToken);
        }

        public async Task MarkInboxCompletedAsync(
            Guid inboxId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            int updated = await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE inbox_items
                SET state = {"completed"}
                WHERE id = {inboxId};
                """, cancellationToken);
            Assert.Equal(1, updated);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        private sealed class TestContextFactory(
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

        private sealed class TestDiagnosticContextFactory(
            DbContextOptions<MediaDesktopDbContext> options)
            : IReadOnlyDiagnosticDbContextFactory
        {
            public ValueTask<MediaDesktopDbContext> CreateDbContextAsync(
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(
                    new MediaDesktopDbContext(options));
            }
        }
    }

    private sealed class UnusedCurrentActivityService
        : ICurrentActivityService
    {
        public Task<CurrentActivitySnapshot> RefreshAsync(
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "History navigation must not refresh current activity.");
    }

    private sealed class RecordingIngestService(
        Func<bool> metadataWasFlushed,
        TaskCompletionSource? entered = null,
        TaskCompletionSource? release = null)
        : IIngestService
    {
        public bool ObservedFlushedMetadata { get; private set; }

        public List<Guid> Calls { get; } = [];

        public int CallCount { get; private set; }

        public async Task<IngestResult> IngestAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            Calls.Add(inboxItemId);
            ObservedFlushedMetadata = metadataWasFlushed();
            entered?.TrySetResult();
            if (release is not null)
                await release.Task.WaitAsync(cancellationToken);
            return new IngestResult(
                IngestOutcome.Completed,
                Guid.NewGuid(),
                Guid.NewGuid(),
                null,
                "ingest.completed");
        }
    }

    private sealed class ConflictIngestService(Action block, Guid caseId)
        : IIngestService
    {
        public Task<IngestResult> IngestAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            block();
            return Task.FromResult(new IngestResult(
                IngestOutcome.ConflictBlocked,
                null,
                null,
                caseId,
                "ingest.conflict"));
        }
    }

    private sealed class FixedConflictQueryService(
        ConflictCaseDto? conflict,
        TaskCompletionSource? entered = null,
        TaskCompletionSource? release = null)
        : IConflictQueryService
    {
        public async Task<ConflictCaseDto?> GetOpenAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            entered?.TrySetResult();
            if (release is not null)
                await release.Task.WaitAsync(cancellationToken);
            return conflict;
        }
    }

    private sealed class RecordingConflictResolutionService(
        TaskCompletionSource? entered = null,
        TaskCompletionSource? release = null)
        : IConflictResolutionService
    {
        public int CallCount { get; private set; }

        public (Guid CaseId, ConflictResolution Resolution, Guid? MatchId)? LastCall
            { get; private set; }

        public async Task<IngestResult> ResolveAsync(
            Guid conflictCaseId,
            ConflictResolution resolution,
            Guid? selectedMatchId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastCall = (conflictCaseId, resolution, selectedMatchId);
            entered?.TrySetResult();
            if (release is not null)
                await release.Task.WaitAsync(cancellationToken);
            return new IngestResult(
                resolution == ConflictResolution.Skip
                    ? IngestOutcome.Skipped
                    : IngestOutcome.Completed,
                Guid.NewGuid(),
                resolution == ConflictResolution.Skip ? null : Guid.NewGuid(),
                conflictCaseId,
                "ok");
        }
    }

    private sealed class RecordingConflictDialogService(
        TaskCompletionSource? entered = null,
        TaskCompletionSource? release = null)
        : IConflictDialogService
    {
        public ConflictDialogResult? NextResult { get; set; }

        public int ShowCount { get; private set; }

        public async Task<ConflictDialogResult?> ShowAsync(
            ConflictCaseDto conflict,
            CancellationToken cancellationToken)
        {
            ShowCount++;
            entered?.TrySetResult();
            if (release is not null)
                await release.Task.WaitAsync(cancellationToken);
            return NextResult;
        }
    }

    private sealed class ConflictFlowInboxQuery : IInboxQueryService
    {
        private InboxItemState state;

        public ConflictFlowInboxQuery(bool blocked)
        {
            state = blocked
                ? InboxItemState.ConflictBlocked
                : InboxItemState.ReadyToTag;
        }

        public Guid Id { get; } = Guid.NewGuid();

        public int GetDetailsCallCount { get; private set; }

        public int SearchCount { get; private set; }

        public void Block() => state = InboxItemState.ConflictBlocked;

        public Task<IReadOnlyList<InboxCardDto>> SearchAsync(
            InboxQuery query,
            CancellationToken cancellationToken)
        {
            SearchCount++;
            return Task.FromResult<IReadOnlyList<InboxCardDto>>([Card()]);
        }

        public Task<InboxDetailsDto?> GetDetailsAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            GetDetailsCallCount++;
            InboxCardDto card = Card();
            var owner = new MetadataOwner(MetadataOwnerKind.InboxItem, Id);
            return Task.FromResult<InboxDetailsDto?>(new InboxDetailsDto(
                card,
                [],
                null,
                new MetadataDocument(owner, null, [], null, [], 0),
                state == InboxItemState.ConflictBlocked
                    ? InboxAction.Preview | InboxAction.ResolveConflict
                    : InboxAction.Preview | InboxAction.EditMetadata
                        | InboxAction.Ingest,
                null,
                null,
                false));
        }

        public Task ClearMissingAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) => Task.CompletedTask;

        private InboxCardDto Card() => new(
            Id,
            "photo.jpg",
            "photo.jpg",
            MediaKind.Image,
            state,
            state.ToString(),
            state == InboxItemState.ReadyToTag);
    }

    private sealed class SingleItemInboxQuery : IInboxQueryService
    {
        private readonly Guid id = Guid.NewGuid();
        private InboxDetailsDto details;

        public SingleItemInboxQuery(
            InboxItemState state,
            InboxAction allowedActions,
            ProcessingSummaryDto? processing = null,
            RecoverySummaryDto? recovery = null)
        {
            details = CreateDetails(state, allowedActions, processing, recovery);
        }

        public void SetState(
            InboxItemState state,
            InboxAction allowedActions,
            ProcessingSummaryDto? processing = null,
            RecoverySummaryDto? recovery = null)
        {
            details = CreateDetails(state, allowedActions, processing, recovery);
        }

        private InboxDetailsDto CreateDetails(
            InboxItemState state,
            InboxAction allowedActions,
            ProcessingSummaryDto? processing,
            RecoverySummaryDto? recovery)
        {
            var card = new InboxCardDto(
                id,
                "clip.mp4",
                "clip.mp4",
                MediaKind.Video,
                state,
                state.ToString(),
                false,
                processing);
            var owner = new MetadataOwner(MetadataOwnerKind.InboxItem, card.Id);
            return new InboxDetailsDto(
                card,
                [],
                null,
                new MetadataDocument(owner, null, [], null, [], 0),
                allowedActions,
                null,
                "mp4_m4a_merge",
                false,
                processing,
                recovery);
        }

        public int SearchCount { get; private set; }

        public int GetDetailsCallCount { get; private set; }

        public Exception? NextSearchException { get; set; }

        public Task<IReadOnlyList<InboxCardDto>> SearchAsync(
            InboxQuery query,
            CancellationToken cancellationToken)
        {
            SearchCount++;
            if (NextSearchException is not null)
            {
                Exception exception = NextSearchException;
                NextSearchException = null;
                return Task.FromException<IReadOnlyList<InboxCardDto>>(
                    exception);
            }

            return Task.FromResult<IReadOnlyList<InboxCardDto>>([details.Card]);
        }

        public Task<InboxDetailsDto?> GetDetailsAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            GetDetailsCallCount++;
            return Task.FromResult<InboxDetailsDto?>(details);
        }

        public Task ClearMissingAsync(Guid inboxItemId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class RecordingProcessingCommandService(
        ProcessingCommandResult? startResult = null,
        TaskCompletionSource? entered = null,
        TaskCompletionSource? release = null)
        : IProcessingCommandService
    {
        public ProcessingCommandResult StartResult { get; } = startResult
            ?? new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "已加入处理队列。",
                ProcessingCommandCode.Queued);

        public int StartCalls { get; private set; }

        public async Task<ProcessingCommandResult> StartAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            StartCalls++;
            entered?.TrySetResult();
            if (release is not null)
                await release.Task.WaitAsync(cancellationToken);
            return StartResult;
        }

        public Task<ProcessingCommandResult> CancelQueuedAsync(Guid inboxItemId, CancellationToken cancellationToken) =>
            Task.FromResult(new ProcessingCommandResult(
                ProcessingCommandOutcome.Cancelled,
                Guid.NewGuid(),
                "已取消排队。",
                ProcessingCommandCode.Cancelled));

        public Task<ProcessingCommandResult> StopAsync(Guid inboxItemId, CancellationToken cancellationToken) =>
            Task.FromResult(new ProcessingCommandResult(
                ProcessingCommandOutcome.StopRequested,
                Guid.NewGuid(),
                "正在停止处理。",
                ProcessingCommandCode.StopRequested));

        public Task<ProcessingCommandResult> RetryAsync(Guid inboxItemId, CancellationToken cancellationToken) =>
            Task.FromResult(new ProcessingCommandResult(
                ProcessingCommandOutcome.Queued,
                Guid.NewGuid(),
                "已加入处理队列。",
                ProcessingCommandCode.Queued));
    }

    private sealed class FixedProcessingDiagnostics(bool available)
        : IProcessingDiagnosticsService
    {
        public Task<ProcessingDiagnosticsDto> CheckAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(new ProcessingDiagnosticsDto(
                available,
                available ? "test" : null,
                available ? null : "processing.tool_missing"));
    }

    private sealed class ControlledInboxScanner : IInboxScanner
    {
        public int CallCount { get; private set; }

        public TaskCompletionSource<ScanResult> Result { get; private set; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public void Reset() => Result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Complete() => Result.SetResult(new ScanResult(
            ScanOutcome.Completed, 9, 3, 2, DateTimeOffset.UtcNow, "private-path"));

        public Task<ScanResult> ScanAsync(ScanTrigger trigger, CancellationToken cancellationToken)
        {
            CallCount++;
            return Result.Task;
        }
    }

    private sealed class CompletedScanner : IInboxScanner
    {
        public Task<ScanResult> ScanAsync(
            ScanTrigger trigger,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ScanResult(
                ScanOutcome.Completed,
                2,
                0,
                2,
                DateTimeOffset.UtcNow,
                "扫描完成"));
    }

    private sealed class FixedScanner(ScanResult result) : IInboxScanner
    {
        public Task<ScanResult> ScanAsync(
            ScanTrigger trigger,
            CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }

    private sealed class RecordingActivityNotifier : IInboxActivityNotifier
    {
        public event EventHandler<InboxActivityEventArgs>? Changed;

        public void Publish(
            InboxActivityKind kind,
            bool hasChanges = false,
            bool isFailure = false) =>
            Changed?.Invoke(
                this,
                new InboxActivityEventArgs(kind, hasChanges, isFailure));

        public Task WaitForCandidateAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class RecordingPageRefreshLoop : IPageRefreshLoop
    {
        public int StartCount { get; private set; }

        public int StopCount { get; private set; }

        public bool IsActive { get; private set; }

        public void Start(Func<CancellationToken, Task> refreshAsync)
        {
            _ = refreshAsync;
            StartCount++;
            IsActive = true;
        }

        public Task StopAsync()
        {
            StopCount++;
            IsActive = false;
            return Task.CompletedTask;
        }
    }

    private sealed class MissingPreviewResolver : IMediaPreviewResolver
    {
        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken) =>
            throw new PreviewNotRegisteredException();
    }

    private sealed class MissingThumbnailLoader
        : IThumbnailPresentationLoader
    {
        public Task<ImageSource?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<ImageSource?>(null);
        }
    }

    private sealed class NoOpRecoveryService : IIngestRecoveryService
    {
        public Task ReconcileAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<RecoveryResult> RetryAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new RecoveryResult(true, "ok"));
    }

    private sealed class RecordingRecoveryService : IIngestRecoveryService
    {
        public int RecheckCalls { get; private set; }

        public int CleanupCalls { get; private set; }

        public RecoveryResult CleanupResult { get; set; } =
            new(true, "recovery.cleanup_retried", RecoveryResultKind.Completed);

        public Exception? CleanupException { get; set; }

        public TaskCompletionSource<RecoveryResult>? CleanupCompletion { get; set; }

        public Task ReconcileAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<RecoveryResult> RetryAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            RecheckCalls++;
            return Task.FromResult(new RecoveryResult(true, "ok"));
        }

        public async Task<RecoveryResult> RetryCleanupAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            CleanupCalls++;
            if (CleanupException is not null)
            {
                throw CleanupException;
            }
            if (CleanupCompletion is not null)
            {
                return await CleanupCompletion.Task.WaitAsync(cancellationToken);
            }

            return CleanupResult;
        }
    }

    private sealed class RecordingRecoveryRevealService : IRecoveryRevealService
    {
        public int CallCount { get; private set; }

        public Task<bool> RevealAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(true);
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback) => callback();
    }

    private sealed class ImmediateDebounceScheduler : IDebounceScheduler
    {
        public Task DelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ControlledDebounceScheduler : IDebounceScheduler
    {
        private readonly object _gate = new();
        private TaskCompletionSource? _latest;

        public async Task DelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            _ = delay;
            var completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _latest = completion;
            }

            using CancellationTokenRegistration registration =
                cancellationToken.Register(() =>
                    completion.TrySetCanceled(cancellationToken));
            await completion.Task;
        }

        public void ReleaseLatest()
        {
            TaskCompletionSource? completion;
            lock (_gate)
            {
                completion = _latest;
            }

            completion?.TrySetResult();
        }
    }

    private sealed class BlockingDebounceScheduler : IDebounceScheduler
    {
        public Task DelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken) =>
            Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}
