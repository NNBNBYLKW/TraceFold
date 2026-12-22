using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Software;

public sealed class SoftwareSourceCleanupViewModelTests
{
    private static readonly Guid ImportOperationId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PackageId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid PublicationId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset ObservedAt =
        new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Construction_is_inert_and_exposes_only_default_keep()
    {
        Scenario scenario = CreateScenario();
        var service = new FakeCleanupService(scenario.Observation);
        var viewModel = CreateViewModel(service, scenario);

        Assert.Equal(0, service.ReadCalls);
        Assert.Equal(0, service.KeepCalls);
        Assert.Equal(0, service.DisposeCalls);
        Assert.Same(scenario.Receipt, viewModel.Target.Receipt);
        Assert.Same(scenario.Observation, viewModel.Observation);
        Assert.True(viewModel.CanKeep);
        Assert.True(viewModel.CanClose);
        Assert.True(viewModel.KeepSourceCommand.CanExecute(null));
        Assert.False(viewModel.WasKeepSubmitted);
        Assert.False(viewModel.WasDeclined);
        Assert.False(viewModel.WasCancelled);
        Assert.Empty(viewModel.FailureHolders);
        Assert.Empty(viewModel.KeepAttempts);
        Assert.Equal("Kept", viewModel.DecisionText);
        Assert.Contains(
            scenario.Observation.Intent.Source.SourceFullPath,
            viewModel.SourceText,
            StringComparison.Ordinal);
        Assert.Equal(
            scenario.Observation.Published!.ObservedPayloadRelativePath,
            viewModel.PublishedPayloadText);
    }

    [Fact]
    public void TryCreateTarget_accepts_only_an_exact_confirmed_managed_directory()
    {
        Scenario scenario = CreateScenario();

        bool created = WindowsSoftwareSourceCleanupDialogService.TryCreateTarget(
            scenario.Receipt,
            scenario.Observation,
            out SoftwareSourceCleanupTarget? target,
            out string errorCode);

        Assert.True(created);
        Assert.Equal(string.Empty, errorCode);
        Assert.NotNull(target);
        Assert.Same(scenario.Receipt, target.Receipt);
        Assert.Same(scenario.Observation, target.Observation);
    }

    [Theory]
    [InlineData("missing-receipt",
        SoftwareSourceCleanupDialogCode.ReceiptIncomplete)]
    [InlineData("not-committed",
        SoftwareSourceCleanupDialogCode.ReceiptIncomplete)]
    [InlineData("mismatched-package",
        SoftwareSourceCleanupDialogCode.ObservationMismatch)]
    [InlineData("mismatched-fingerprint",
        SoftwareSourceCleanupDialogCode.ObservationMismatch)]
    [InlineData("mismatched-published",
        SoftwareSourceCleanupDialogCode.ObservationMismatch)]
    [InlineData("already-declined",
        SoftwareSourceCleanupDialogCode.AlreadyDeclined)]
    [InlineData("zip",
        SoftwareSourceCleanupCode.SourceNotDirectory)]
    [InlineData("unconfirmed",
        SoftwareSourceCleanupCode.CommitNotConfirmed)]
    [InlineData("state-unknown",
        SoftwareSourceCleanupCode.DecisionUnknown)]
    public void TryCreateTarget_rejects_untrusted_or_nonprompting_shapes(
        string shape,
        string expectedCode)
    {
        InvalidTarget invalid = CreateInvalidTarget(shape);

        bool created = WindowsSoftwareSourceCleanupDialogService.TryCreateTarget(
            invalid.Receipt,
            invalid.Observation,
            out SoftwareSourceCleanupTarget? target,
            out string errorCode);

        Assert.False(created);
        Assert.Null(target);
        Assert.Equal(expectedCode, errorCode);
    }

    [Theory]
    [InlineData("not-committed",
        SoftwareSourceCleanupDialogCode.NotCommitted)]
    [InlineData("cleanup-pending",
        SoftwareSourceCleanupDialogCode.CleanupPending)]
    [InlineData("failure",
        SoftwareSourceCleanupDialogCode.CleanupPending)]
    [InlineData("retained",
        SoftwareSourceCleanupDialogCode.CleanupPending)]
    [InlineData("missing-receipt",
        SoftwareSourceCleanupDialogCode.ReceiptIncomplete)]
    public async Task Dialog_service_early_failures_do_not_read_or_touch_a_window(
        string shape,
        string expectedCode)
    {
        Scenario scenario = CreateScenario();
        var cleanup = new FakeCleanupService(scenario.Observation);
        await using ServiceProvider services = Provider(cleanup);
        var dialog = new WindowsSoftwareSourceCleanupDialogService(
            services, new WindowContext());

        SoftwareSourceCleanupDialogResult result =
            await dialog.ShowAfterImportAsync(
                ImportResult(scenario, shape),
                TestContext.Current.CancellationToken);

        Assert.False(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.NotPresented,
            result.Outcome);
        Assert.Equal(expectedCode, result.ErrorCode);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.KeepCalls);
        Assert.Equal(0, cleanup.DisposeCalls);
    }

    [Fact]
    public async Task Dialog_service_without_a_port_is_unavailable_without_a_window()
    {
        Scenario scenario = CreateScenario();
        using ServiceProvider services = new ServiceCollection()
            .BuildServiceProvider();
        var dialog = new WindowsSoftwareSourceCleanupDialogService(
            services, new WindowContext());

        SoftwareSourceCleanupDialogResult result =
            await dialog.ShowAfterImportAsync(
                ImportResult(scenario, "committed"),
                TestContext.Current.CancellationToken);

        Assert.False(dialog.IsAvailable);
        Assert.False(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.NotPresented,
            result.Outcome);
        Assert.Equal(
            SoftwareSourceCleanupDialogCode.Unavailable,
            result.ErrorCode);
    }

    [Fact]
    public async Task Dialog_service_availability_does_not_call_cleanup_or_ui()
    {
        Scenario scenario = CreateScenario();
        var cleanup = new FakeCleanupService(scenario.Observation);
        await using ServiceProvider services = Provider(cleanup);
        var dialog = new WindowsSoftwareSourceCleanupDialogService(
            services, new WindowContext());

        Assert.True(dialog.IsAvailable);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.KeepCalls);
        Assert.Equal(0, cleanup.DisposeCalls);
    }

    [Fact]
    public async Task Dialog_service_does_not_read_after_cancellation()
    {
        Scenario scenario = CreateScenario();
        var cleanup = new FakeCleanupService(scenario.Observation);
        await using ServiceProvider services = Provider(cleanup);
        var dialog = new WindowsSoftwareSourceCleanupDialogService(
            services, new WindowContext());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        SoftwareSourceCleanupDialogResult result =
            await dialog.ShowAfterImportAsync(
                ImportResult(scenario, "committed"),
                cancellation.Token);

        Assert.False(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Cancelled,
            result.Outcome);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.KeepCalls);
    }

    [Theory]
    [InlineData("missing",
        SoftwareSourceCleanupDialogCode.ObservationMissing)]
    [InlineData("already-declined",
        SoftwareSourceCleanupDialogCode.AlreadyDeclined)]
    [InlineData("zip",
        SoftwareSourceCleanupCode.SourceNotDirectory)]
    [InlineData("unconfirmed",
        SoftwareSourceCleanupCode.CommitNotConfirmed)]
    [InlineData("mismatch",
        SoftwareSourceCleanupDialogCode.ObservationMismatch)]
    [InlineData("state-unknown",
        SoftwareSourceCleanupCode.DecisionUnknown)]
    public async Task Dialog_service_observation_rejections_never_open_fake_ui(
        string shape,
        string expectedCode)
    {
        Scenario scenario = CreateScenario();
        DialogShape current = ObservationForShape(scenario, shape);
        var cleanup = new FakeCleanupService(current.Observation);
        await using ServiceProvider services = Provider(cleanup);
        var dialog = new WindowsSoftwareSourceCleanupDialogService(
            services, new WindowContext());

        SoftwareSourceCleanupDialogResult result =
            await dialog.ShowAfterImportAsync(
                ImportResult(
                    new Scenario(
                        current.Receipt,
                        current.Observation!,
                        scenario.Preview),
                    "committed"),
                TestContext.Current.CancellationToken);

        Assert.False(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.NotPresented,
            result.Outcome);
        Assert.Equal(expectedCode, result.ErrorCode);
        Assert.Equal(1, cleanup.ReadCalls);
        Assert.Equal(ImportOperationId, cleanup.LastReadId);
        Assert.Equal(0, cleanup.KeepCalls);
        Assert.Equal(0, cleanup.DisposeCalls);
    }

    [Fact]
    public async Task Dialog_service_read_failure_preserves_typed_retainer_without_ui()
    {
        Scenario scenario = CreateScenario();
        var retained = new TrackedRetainer();
        var cleanupFailure = new InvalidOperationException("cleanup read");
        var primary = new InvalidOperationException("read primary");
        var typed = new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown,
            primary: primary,
            cleanupFailures: [cleanupFailure],
            retainedResource: retained);
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            ReadHandler = (_, _) =>
                Task.FromException<SoftwareSourceCleanupObservation?>(typed)
        };
        await using ServiceProvider services = Provider(cleanup);
        var dialog = new WindowsSoftwareSourceCleanupDialogService(
            services, new WindowContext());

        SoftwareSourceCleanupDialogResult result =
            await dialog.ShowAfterImportAsync(
                ImportResult(scenario, "committed"),
                TestContext.Current.CancellationToken);

        Assert.False(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Unknown,
            result.Outcome);
        Assert.Same(typed, result.Failure);
        Assert.Equal(SoftwareImportCode.CleanupUnknown, result.ErrorCode);
        Assert.Equal(2, result.FailureHolders.Count);
        Assert.Same(typed, result.FailureHolders[0]);
        Assert.Same(cleanupFailure, result.FailureHolders[1]);
        Assert.Same(retained, typed.RetainedResource);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(0, cleanup.KeepCalls);
    }

    [Fact]
    public async Task Close_before_explicit_keep_is_ui_only_and_writes_nothing()
    {
        Scenario scenario = CreateScenario();
        var cleanup = new FakeCleanupService(scenario.Observation);
        var viewModel = CreateViewModel(cleanup, scenario);

        SoftwareSourceCleanupDialogResult result =
            await SoftwareSourceCleanupDialog.RunSessionAsync(
                viewModel,
                () =>
                {
                    viewModel.RequestCancellation();
                    return Task.CompletedTask;
                },
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);

        Assert.True(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Cancelled,
            result.Outcome);
        Assert.False(result.KeepSubmitted);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.KeepCalls);
        Assert.Equal(0, cleanup.DisposeCalls);
        Assert.Equal(
            SoftwareSourceCleanupState.Kept,
            result.Observation!.State);

        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.KeepCalls);
    }

    [Fact]
    public async Task Default_close_reports_kept_without_claiming_never_asked()
    {
        Scenario scenario = CreateScenario();
        var cleanup = new FakeCleanupService(scenario.Observation);
        var viewModel = CreateViewModel(cleanup, scenario);

        SoftwareSourceCleanupDialogResult result =
            await SoftwareSourceCleanupDialog.RunSessionAsync(
                viewModel,
                () => Task.CompletedTask,
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);

        Assert.True(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Kept,
            result.Outcome);
        Assert.True(result.Kept);
        Assert.False(result.KeepSubmitted);
        Assert.Equal(
            SoftwareSourceCleanupState.Kept,
            result.Observation!.State);
        Assert.Equal("Kept", viewModel.DecisionText);
        Assert.True(viewModel.WasClosed);
        Assert.False(viewModel.CanKeep);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.KeepCalls);

        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.KeepCalls);
    }

    [Fact]
    public async Task Show_failure_before_keep_blocks_direct_entries_and_retains_error()
    {
        Scenario scenario = CreateScenario();
        var cleanup = new FakeCleanupService(scenario.Observation);
        var viewModel = CreateViewModel(cleanup, scenario);
        var showFailure = new InvalidOperationException("show failed");

        SoftwareSourceCleanupDialogResult result =
            await SoftwareSourceCleanupDialog.RunSessionAsync(
                viewModel,
                () => Task.FromException(showFailure),
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);

        Assert.False(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Unknown,
            result.Outcome);
        Assert.Same(showFailure, result.Failure);
        Assert.True(ReferenceEquals(
            viewModel.FailureHolders,
            result.FailureHolders));
        Assert.Same(
            showFailure,
            Assert.Single(result.FailureHolders));
        Assert.True(viewModel.WasClosed);
        Assert.False(viewModel.CanKeep);

        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.KeepCalls);
        Assert.Equal(0, cleanup.DisposeCalls);
    }

    [Fact]
    public async Task Explicit_keep_forwards_exact_current_binding_and_declines()
    {
        Scenario scenario = CreateScenario();
        SoftwareSourceCleanupObservation declined =
            Declined(scenario.Observation);
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            KeepHandler = (_, _) => Task.FromResult(declined)
        };
        var viewModel = CreateViewModel(cleanup, scenario);

        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        KeepCall call = Assert.Single(cleanup.Calls);

        Assert.Equal(ImportOperationId, call.Request.ImportOperationId);
        Assert.Equal(PackageId, call.Request.PackageId);
        Assert.Equal(
            scenario.Observation.Intent.Fingerprint,
            call.Request.ExpectedIntentFingerprint);
        Assert.Same(
            scenario.Observation.Published,
            call.Request.ExpectedPublished);
        Assert.Equal(
            SoftwareSourceCleanupState.Kept,
            call.Request.ExpectedState);
        Assert.False(call.Token.CanBeCanceled);
        Assert.Equal(1, cleanup.KeepCalls);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.False(viewModel.CanKeep);
        Assert.True(viewModel.WasKeepSubmitted);
        Assert.True(viewModel.WasDeclined);
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Declined,
            Assert.Single(viewModel.KeepAttempts).Outcome);
        Assert.Equal(0, cleanup.DisposeCalls);

        SoftwareSourceCleanupDialogResult result =
            await SoftwareSourceCleanupDialog.RunSessionAsync(
                viewModel,
                () => Task.CompletedTask,
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Declined,
            result.Outcome);
        Assert.Same(scenario.Receipt, viewModel.Target.Receipt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Direct_duplicate_keep_entries_share_one_cas(
        bool firstUsesAsyncEntry)
    {
        Scenario scenario = CreateScenario();
        var release = new TaskCompletionSource<
            SoftwareSourceCleanupObservation>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            KeepHandler = (_, _) => release.Task
        };
        var viewModel = CreateViewModel(cleanup, scenario);

        Task running = firstUsesAsyncEntry
            ? viewModel.KeepSourceCommand.ExecuteAsync(null)
            : ExecuteSync(viewModel);
        KeepCall first = await cleanup.Entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task secondAsync =
            viewModel.KeepSourceCommand.ExecuteAsync(null);
        await secondAsync.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        viewModel.KeepSourceCommand.Execute(null);

        Assert.Equal(1, cleanup.KeepCalls);
        Assert.False(running.IsCompleted);
        Assert.False(first.Token.IsCancellationRequested);
        Assert.True(viewModel.WasKeepSubmitted);
        Assert.False(viewModel.CanKeep);
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Pending,
            Assert.Single(viewModel.KeepAttempts).Outcome);

        release.TrySetResult(Declined(scenario.Observation));
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, cleanup.KeepCalls);
        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.Equal(1, cleanup.KeepCalls);
    }

    [Fact]
    public async Task Unknown_keep_blocks_both_direct_retries_and_reads_same_id()
    {
        Scenario scenario = CreateScenario();
        var retained = new TrackedRetainer();
        var cleanupFailure =
            new InvalidOperationException("cleanup failed");
        var primary = new InvalidOperationException("primary failed");
        var typed = new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown,
            primary: primary,
            cleanupFailures: [cleanupFailure],
            retainedResource: retained);
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            KeepHandler = (_, _) =>
                Task.FromException<SoftwareSourceCleanupObservation>(typed)
        };
        var viewModel = CreateViewModel(cleanup, scenario);

        await viewModel.KeepSourceCommand.ExecuteAsync(null);

        Assert.Equal(1, cleanup.KeepCalls);
        Assert.Equal(1, cleanup.ReadCalls);
        Assert.Equal(ImportOperationId, cleanup.LastReadId);
        Assert.True(viewModel.WasKeepSubmitted);
        Assert.False(viewModel.WasDeclined);
        Assert.False(viewModel.CanKeep);
        Assert.Same(typed, viewModel.LastFailure);
        Assert.Equal(SoftwareImportCode.CleanupUnknown,
            viewModel.LastErrorCode);
        Assert.Equal(2, viewModel.FailureHolders.Count);
        Assert.Same(typed, viewModel.FailureHolders[0]);
        Assert.Same(cleanupFailure, viewModel.FailureHolders[1]);
        Assert.Same(retained, typed.RetainedResource);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Unknown,
            Assert.Single(viewModel.KeepAttempts).Outcome);

        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);

        Assert.Equal(1, cleanup.KeepCalls);
        Assert.Equal(1, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.DisposeCalls);

        SoftwareSourceCleanupDialogResult result =
            await SoftwareSourceCleanupDialog.RunSessionAsync(
                viewModel,
                () => Task.CompletedTask,
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Unknown,
            result.Outcome);
        Assert.Same(typed, result.Failure);
    }

    [Fact]
    public async Task Declined_readback_resolves_unknown_attempt_without_retry()
    {
        Scenario scenario = CreateScenario();
        SoftwareSourceCleanupObservation declined =
            Declined(scenario.Observation);
        var typed = Failure("declined readback", new TrackedRetainer());
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            KeepHandler = (_, _) =>
                Task.FromException<SoftwareSourceCleanupObservation>(typed),
            ReadHandler = (_, _) =>
                Task.FromResult<SoftwareSourceCleanupObservation?>(declined)
        };
        var viewModel = CreateViewModel(cleanup, scenario);

        await viewModel.KeepSourceCommand.ExecuteAsync(null);

        Assert.Equal(1, cleanup.KeepCalls);
        Assert.Equal(1, cleanup.ReadCalls);
        Assert.True(viewModel.WasDeclined);
        Assert.False(viewModel.CanKeep);
        Assert.Same(typed, viewModel.LastFailure);
        Assert.Equal(
            SoftwareSourceCleanupState.Declined,
            viewModel.Observation.State);
        SoftwareSourceCleanupAttemptObservation attempt =
            Assert.Single(viewModel.KeepAttempts);
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Declined,
            attempt.Outcome);
        Assert.Same(typed, attempt.Failure);

        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.Equal(1, cleanup.KeepCalls);
    }

    [Fact]
    public async Task Wrong_binding_readback_cannot_promote_to_declined()
    {
        Scenario scenario = CreateScenario();
        SoftwareSourceCleanupObservation wrong =
            Declined(scenario.Observation) with
            {
                PackageId = Guid.Parse(
                    "44444444-4444-4444-4444-444444444444")
            };
        var typed = Failure("wrong binding", new TrackedRetainer());
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            KeepHandler = (_, _) =>
                Task.FromException<SoftwareSourceCleanupObservation>(typed),
            ReadHandler = (_, _) =>
                Task.FromResult<SoftwareSourceCleanupObservation?>(wrong)
        };
        var viewModel = CreateViewModel(cleanup, scenario);

        await viewModel.KeepSourceCommand.ExecuteAsync(null);

        Assert.Equal(1, cleanup.KeepCalls);
        Assert.Equal(1, cleanup.ReadCalls);
        Assert.False(viewModel.WasDeclined);
        Assert.Same(scenario.Observation, viewModel.Observation);
        Assert.Same(typed, viewModel.LastFailure);
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Unknown,
            Assert.Single(viewModel.KeepAttempts).Outcome);
        Assert.False(viewModel.CanKeep);

        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.Equal(1, cleanup.KeepCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ui_close_after_keep_does_not_cancel_or_dispose_pending_cas(
        bool cancelRequested)
    {
        Scenario scenario = CreateScenario();
        var release = new TaskCompletionSource<
            SoftwareSourceCleanupObservation>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            KeepHandler = (_, _) => release.Task
        };
        var viewModel = CreateViewModel(cleanup, scenario);

        Task running = viewModel.KeepSourceCommand.ExecuteAsync(null);
        KeepCall call = await cleanup.Entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        SoftwareSourceCleanupDialogResult result =
            await SoftwareSourceCleanupDialog.RunSessionAsync(
                viewModel,
                () =>
                {
                    if (cancelRequested)
                        viewModel.RequestCancellation();
                    else
                        viewModel.MarkClosedWithoutDecision();
                    return Task.CompletedTask;
                },
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);

        Assert.True(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Pending,
            result.Outcome);
        Assert.True(result.KeepSubmitted);
        Assert.True(ReferenceEquals(
            viewModel.FailureHolders,
            result.FailureHolders));
        Assert.True(ReferenceEquals(
            viewModel.KeepAttempts,
            result.KeepAttempts));
        Assert.True(viewModel.CloseRequestedAfterKeep);
        Assert.False(viewModel.WasCancelled);
        Assert.True(viewModel.CanClose);
        Assert.False(call.Token.CanBeCanceled);
        Assert.False(running.IsCompleted);

        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.Equal(1, cleanup.KeepCalls);

        release.TrySetResult(Declined(scenario.Observation));
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.WasDeclined);
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Declined,
            Assert.Single(result.KeepAttempts).Outcome);
        Assert.Equal(0, cleanup.DisposeCalls);
        Assert.Same(scenario.Receipt, viewModel.Target.Receipt);
    }

    [Fact]
    public async Task Show_failure_keeps_pending_late_unknown_and_original_owners()
    {
        Scenario scenario = CreateScenario();
        var release = new TaskCompletionSource<
            SoftwareSourceCleanupObservation>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var retained = new TrackedRetainer();
        var cleanupFailure =
            new InvalidOperationException("late cleanup failure");
        var typed = new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown,
            primary: new InvalidOperationException("late primary"),
            cleanupFailures: [cleanupFailure],
            retainedResource: retained);
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            KeepHandler = (_, _) => release.Task
        };
        var viewModel = CreateViewModel(cleanup, scenario);
        Task running = viewModel.KeepSourceCommand.ExecuteAsync(null);
        await cleanup.Entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        var showFailure = new InvalidOperationException("show failed");

        SoftwareSourceCleanupDialogResult result =
            await SoftwareSourceCleanupDialog.RunSessionAsync(
                viewModel,
                () => Task.FromException(showFailure),
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);

        Assert.False(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Pending,
            result.Outcome);
        Assert.Same(showFailure, result.Failure);
        Assert.Equal(
            SoftwareSourceCleanupDialogCode.ShowFailed,
            result.ErrorCode);
        Assert.True(ReferenceEquals(
            viewModel.FailureHolders,
            result.FailureHolders));
        Assert.Same(showFailure, Assert.Single(result.FailureHolders));
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Pending,
            Assert.Single(result.KeepAttempts).Outcome);

        release.SetException(typed);
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(3, result.FailureHolders.Count);
        Assert.Same(showFailure, result.FailureHolders[0]);
        Assert.Same(typed, result.FailureHolders[1]);
        Assert.Same(cleanupFailure, result.FailureHolders[2]);
        Assert.Same(typed, viewModel.LastFailure);
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Unknown,
            Assert.Single(result.KeepAttempts).Outcome);
        Assert.Same(retained, typed.RetainedResource);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(1, cleanup.KeepCalls);
        Assert.Equal(1, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.DisposeCalls);
        Assert.Same(scenario.Receipt, viewModel.Target.Receipt);
    }

    [Fact]
    public async Task Confirmed_declined_keep_precedes_show_failure_and_retains_ui_error()
    {
        Scenario scenario = CreateScenario();
        SoftwareSourceCleanupObservation declined =
            Declined(scenario.Observation);
        var cleanup = new FakeCleanupService(scenario.Observation)
        {
            KeepHandler = (_, _) => Task.FromResult(declined)
        };
        var viewModel = CreateViewModel(cleanup, scenario);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.True(viewModel.WasDeclined);

        var retained = new TrackedRetainer();
        SoftwareImportException showFailure =
            Failure("show failure after decline", retained);
        SoftwareSourceCleanupDialogResult result =
            await SoftwareSourceCleanupDialog.RunSessionAsync(
                viewModel,
                () => Task.FromException(showFailure),
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);

        Assert.False(result.Presented);
        Assert.Equal(
            SoftwareSourceCleanupDialogOutcome.Declined,
            result.Outcome);
        Assert.True(result.KeepSubmitted);
        Assert.Same(showFailure, result.Failure);
        Assert.Equal(
            SoftwareSourceCleanupState.Declined,
            result.Observation!.State);
        Assert.Equal(
            SoftwareSourceCleanupAttemptOutcome.Declined,
            Assert.Single(result.KeepAttempts).Outcome);
        Assert.Equal(2, result.FailureHolders.Count);
        Assert.Same(showFailure, result.FailureHolders[0]);
        Assert.Same(showFailure.CleanupFailures[0],
            result.FailureHolders[1]);
        Assert.Same(retained, showFailure.RetainedResource);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(1, cleanup.KeepCalls);
        Assert.Equal(0, cleanup.ReadCalls);
        Assert.Equal(0, cleanup.DisposeCalls);

        viewModel.KeepSourceCommand.Execute(null);
        await viewModel.KeepSourceCommand.ExecuteAsync(null);
        Assert.Equal(1, cleanup.KeepCalls);
        Assert.Same(scenario.Receipt, viewModel.Target.Receipt);
    }

    private static SoftwareSourceCleanupDialogViewModel CreateViewModel(
        ISoftwareSourceCleanupService service,
        Scenario scenario) =>
        new(
            service,
            new SoftwareSourceCleanupTarget(
                scenario.Receipt,
                scenario.Observation),
            Strings());

    private static Task ExecuteSync(
        SoftwareSourceCleanupDialogViewModel viewModel)
    {
        viewModel.KeepSourceCommand.Execute(null);
        return viewModel.KeepSourceCommand.ExecutionTask
            ?? throw new InvalidOperationException(
                "keep command did not start");
    }

    private static DialogShape ObservationForShape(
        Scenario scenario,
        string shape)
    {
        if (shape == "zip")
        {
            Scenario zip = CreateScenario(
                sourceKind: SoftwarePackageSourceKind.ZipArchive,
                eligibility:
                    SoftwareSourceCleanupEligibility.Ineligible,
                ineligibilityCode:
                    SoftwareSourceCleanupCode.SourceNotDirectory);
            return new(zip.Receipt, zip.Observation);
        }
        return new(
            scenario.Receipt,
            shape switch
            {
                "missing" => null,
                "already-declined" => scenario.Observation with
                {
                    State = SoftwareSourceCleanupState.Declined,
                    Eligibility =
                        SoftwareSourceCleanupEligibility.AlreadyDeclined
                },
                "unconfirmed" => scenario.Observation with
                {
                    CommitKnowledge =
                        SoftwareImportCommitKnowledge.Unknown,
                    IneligibilityCode =
                        SoftwareSourceCleanupCode.CommitNotConfirmed
                },
                "state-unknown" => scenario.Observation with
                {
                    State = SoftwareSourceCleanupState.Unknown,
                    Eligibility =
                        SoftwareSourceCleanupEligibility.Ineligible,
                    IneligibilityCode =
                        SoftwareSourceCleanupCode.DecisionUnknown
                },
                "mismatch" => scenario.Observation with
                {
                    Published = scenario.Observation.Published! with
                    {
                        VerifiedAtUtc = ObservedAt.AddMinutes(2)
                    }
                },
                _ => throw new InvalidOperationException()
            });
    }

    private static InvalidTarget CreateInvalidTarget(string shape)
    {
        Scenario scenario = CreateScenario();
        if (shape == "zip")
        {
            Scenario zip = CreateScenario(
                sourceKind: SoftwarePackageSourceKind.ZipArchive,
                eligibility:
                    SoftwareSourceCleanupEligibility.Ineligible,
                ineligibilityCode:
                    SoftwareSourceCleanupCode.SourceNotDirectory);
            return new(
                zip.Receipt,
                zip.Observation,
                SoftwareSourceCleanupCode.SourceNotDirectory);
        }
        return shape switch
        {
            "missing-receipt" => new(
                null,
                scenario.Observation,
                SoftwareSourceCleanupDialogCode.ReceiptIncomplete),
            "not-committed" => new(
                scenario.Receipt with
                {
                    State = SoftwareImportState.Blocked
                },
                scenario.Observation,
                SoftwareSourceCleanupDialogCode.ReceiptIncomplete),
            "mismatched-package" => new(
                scenario.Receipt,
                scenario.Observation with
                {
                    PackageId = Guid.Parse(
                        "44444444-4444-4444-4444-444444444444")
                },
                SoftwareSourceCleanupDialogCode.ObservationMismatch),
            "mismatched-fingerprint" => new(
                scenario.Receipt,
                scenario.Observation with
                {
                    Intent = IntentFor(
                        scenario.Preview,
                        "Different display name")
                },
                SoftwareSourceCleanupDialogCode.ObservationMismatch),
            "mismatched-published" => new(
                scenario.Receipt,
                scenario.Observation with
                {
                    Published = scenario.Observation.Published! with
                    {
                        VerifiedAtUtc = ObservedAt.AddMinutes(2)
                    }
                },
                SoftwareSourceCleanupDialogCode.ObservationMismatch),
            "already-declined" => new(
                scenario.Receipt,
                scenario.Observation with
                {
                    State = SoftwareSourceCleanupState.Declined,
                    Eligibility =
                        SoftwareSourceCleanupEligibility.AlreadyDeclined
                },
                SoftwareSourceCleanupDialogCode.AlreadyDeclined),
            "unconfirmed" => new(
                scenario.Receipt,
                scenario.Observation with
                {
                    CommitKnowledge =
                        SoftwareImportCommitKnowledge.Unknown,
                    IneligibilityCode =
                        SoftwareSourceCleanupCode.CommitNotConfirmed
                },
                SoftwareSourceCleanupCode.CommitNotConfirmed),
            "state-unknown" => new(
                scenario.Receipt,
                scenario.Observation with
                {
                    State = SoftwareSourceCleanupState.Unknown,
                    Eligibility =
                        SoftwareSourceCleanupEligibility.Ineligible,
                    IneligibilityCode =
                        SoftwareSourceCleanupCode.DecisionUnknown
                },
                SoftwareSourceCleanupCode.DecisionUnknown),
            _ => throw new InvalidOperationException()
        };
    }

    private static SoftwareImportDialogResult ImportResult(
        Scenario scenario,
        string shape)
    {
        var retainer = new TrackedRetainer();
        return shape switch
        {
            "not-committed" => new(
                Committed: false,
                CleanupPending: false,
                Cancelled: false,
                Receipt: null,
                Failure: null,
                RetainedResource: null,
                ErrorCode: null),
            "cleanup-pending" => new(
                Committed: true,
                CleanupPending: true,
                Cancelled: false,
                Receipt: scenario.Receipt,
                Failure: null,
                RetainedResource: null,
                ErrorCode: null),
            "failure" => new(
                Committed: true,
                CleanupPending: false,
                Cancelled: false,
                Receipt: scenario.Receipt,
                Failure: Failure("import failure", retainer),
                RetainedResource: null,
                ErrorCode: null),
            "retained" => new(
                Committed: true,
                CleanupPending: false,
                Cancelled: false,
                Receipt: scenario.Receipt,
                Failure: null,
                RetainedResource: retainer,
                ErrorCode: null),
            "missing-receipt" => new(
                Committed: true,
                CleanupPending: false,
                Cancelled: false,
                Receipt: null,
                Failure: null,
                RetainedResource: null,
                ErrorCode: null),
            "committed" => new(
                Committed: true,
                CleanupPending: false,
                Cancelled: false,
                Receipt: scenario.Receipt,
                Failure: null,
                RetainedResource: null,
                ErrorCode: null),
            _ => throw new InvalidOperationException()
        };
    }

    private static Scenario CreateScenario(
        SoftwareSourceCleanupState state =
            SoftwareSourceCleanupState.Kept,
        SoftwareSourceCleanupEligibility eligibility =
            SoftwareSourceCleanupEligibility.Eligible,
        SoftwarePackageSourceKind sourceKind =
            SoftwarePackageSourceKind.Directory,
        SoftwareImportCommitKnowledge commitKnowledge =
            SoftwareImportCommitKnowledge.Confirmed,
        string? ineligibilityCode = null,
        string displayName = "Cleanup Demo")
    {
        SoftwarePackagePreview preview = Preview(sourceKind);
        SoftwareImportIntent intent = IntentFor(preview, displayName);
        RootIdentity payloadIdentity =
            new(2, new string('2', 32));
        string containerRelative =
            ".tracefold-software-publication-"
            + PublicationId.ToString("N");
        var target = new SoftwarePublicationTargetBinding(
            Guid.Parse("55555555-5555-5555-5555-555555555555"),
            PublicationId,
            new RootIdentity(3, new string('3', 32)),
            payloadIdentity,
            containerRelative,
            containerRelative + "/payload",
            intent.Payload.PayloadSha256,
            ObservedAt);
        var published = new SoftwarePublishedBinding(
            target,
            payloadIdentity,
            target.PlannedPayloadRelativePath,
            ObservedAt.AddMinutes(1));
        var package = new SoftwarePackageSnapshot(
            PackageId,
            ImportOperationId,
            PublicationId,
            published.ObservedPayloadRelativePath,
            intent.Payload.PayloadSha256,
            PayloadVersion: 1,
            intent.Payload.TotalFileBytes,
            intent.Payload.FileCount,
            intent.Payload.DirectoryCount,
            MetadataVersion: 7,
            LifecycleVersion: 3);
        var receipt = new SoftwareImportReceipt(
            ImportOperationId,
            PackageId,
            intent.Fingerprint,
            SoftwareImportState.Committed,
            Published: published,
            Package: package);
        var observation = new SoftwareSourceCleanupObservation(
            ImportOperationId,
            PackageId,
            state,
            eligibility,
            commitKnowledge,
            intent,
            published,
            IneligibilityCode: ineligibilityCode);
        return new(receipt, observation, preview);
    }

    private static SoftwarePackagePreview Preview(
        SoftwarePackageSourceKind sourceKind)
    {
        string path = Path.GetFullPath(Path.Combine(
            Path.GetTempPath(),
            sourceKind == SoftwarePackageSourceKind.Directory
                ? "cleanup-folder"
                : "cleanup-folder.zip"));
        return sourceKind == SoftwarePackageSourceKind.Directory
            ? new SoftwarePackagePreview(
                sourceKind,
                path,
                null,
                null,
                [
                    new("bin", SoftwareEntryKind.Directory, 0),
                    new(
                        "bin/app.exe",
                        SoftwareEntryKind.File,
                        3,
                        new string('A', 64))
                ],
                totalFileBytes: 3,
                totalCompressedBytes: 0,
                inventorySha256: new string('D', 64))
            : new SoftwarePackagePreview(
                sourceKind,
                path,
                128,
                new string('C', 64),
                [
                    new(
                        "bin",
                        SoftwareEntryKind.Directory,
                        0,
                        zipDosLastWrite: 1),
                    new(
                        "bin/app.exe",
                        SoftwareEntryKind.File,
                        3,
                        new string('A', 64),
                        compressedLength: 1,
                        crc32: 1,
                        zipDosLastWrite: 1)
                ],
                totalFileBytes: 3,
                totalCompressedBytes: 1,
                inventorySha256: new string('D', 64));
    }

    private static SoftwareImportIntent IntentFor(
        SoftwarePackagePreview preview,
        string displayName) =>
        SoftwareImportIntent.Create(
            new SoftwarePackageImportRequest(
                ImportOperationId,
                preview,
                displayName,
                [
                    new(
                        "bin/app.exe",
                        [],
                        "bin")
                ]),
            PackageId);

    private static SoftwareSourceCleanupObservation Declined(
        SoftwareSourceCleanupObservation observation) =>
        observation with
        {
            State = SoftwareSourceCleanupState.Declined,
            Eligibility =
                SoftwareSourceCleanupEligibility.AlreadyDeclined,
            IneligibilityCode = null
        };

    private static SoftwareImportException Failure(
        string message,
        IAsyncDisposable retained) =>
        new(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown,
            primary: new InvalidOperationException(message),
            cleanupFailures:
            [
                new InvalidOperationException(message + " cleanup")
            ],
            retainedResource: retained);

    private static ServiceProvider Provider(
        ISoftwareSourceCleanupService service) =>
        new ServiceCollection()
            .AddSingleton<ISoftwareSourceCleanupService>(service)
            .BuildServiceProvider();

    private static IUiStringProvider Strings() =>
        new FakeStrings();

    private sealed record Scenario(
        SoftwareImportReceipt Receipt,
        SoftwareSourceCleanupObservation Observation,
        SoftwarePackagePreview Preview);

    private sealed record InvalidTarget(
        SoftwareImportReceipt? Receipt,
        SoftwareSourceCleanupObservation? Observation,
        string ExpectedCode);

    private sealed record DialogShape(
        SoftwareImportReceipt Receipt,
        SoftwareSourceCleanupObservation? Observation);

    private sealed record KeepCall(
        SoftwareSourceKeepRequest Request,
        CancellationToken Token);

    private sealed class FakeCleanupService(
        SoftwareSourceCleanupObservation? observation)
        : ISoftwareSourceCleanupService, IAsyncDisposable
    {
        public Func<Guid, CancellationToken,
            Task<SoftwareSourceCleanupObservation?>>? ReadHandler
        { get; set; }

        public Func<SoftwareSourceKeepRequest, CancellationToken,
            Task<SoftwareSourceCleanupObservation>>? KeepHandler
        { get; set; }

        public List<KeepCall> Calls { get; } = [];

        public TaskCompletionSource<KeepCall> Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int ReadCalls { get; private set; }

        public int KeepCalls { get; private set; }

        public int DisposeCalls { get; private set; }

        public Guid? LastReadId { get; private set; }

        public async Task<SoftwareSourceCleanupObservation?> ReadAsync(
            Guid importOperationId,
            CancellationToken cancellationToken)
        {
            ReadCalls++;
            LastReadId = importOperationId;
            return ReadHandler is null
                ? observation
                : await ReadHandler(
                    importOperationId,
                    cancellationToken);
        }

        public async Task<SoftwareSourceCleanupObservation> KeepAsync(
            SoftwareSourceKeepRequest request,
            CancellationToken cancellationToken)
        {
            KeepCalls++;
            var call = new KeepCall(request, cancellationToken);
            Calls.Add(call);
            Entered.TrySetResult(call);
            if (KeepHandler is not null)
            {
                return await KeepHandler(
                    request,
                    cancellationToken);
            }
            return observation is null
                ? throw new InvalidOperationException(
                    "fixture observation is required")
                : Declined(observation);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeStrings : IUiStringProvider
    {
        private static readonly IReadOnlyDictionary<string, string> Values =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [UiTextKey.SoftwareSourceCleanupTitle] = "Cleanup",
                [UiTextKey.SoftwareSourceCleanupDescription] =
                    "Decide whether to keep the imported source.",
                [UiTextKey.SoftwareSourceCleanupSourceHeading] = "Source",
                [UiTextKey.SoftwareSourceCleanupSourceFormat] =
                    "{0}: {1}",
                [UiTextKey.SoftwareSourceCleanupSourceDirectory] =
                    "Folder",
                [UiTextKey.SoftwareSourceCleanupSourceStatsFormat] =
                    "{0} files, {1} folders, {2} bytes",
                [UiTextKey.SoftwareSourceCleanupPublishedHeading] =
                    "Published",
                [UiTextKey.SoftwareSourceCleanupPublishedFormat] =
                    "{0}",
                [UiTextKey.SoftwareSourceCleanupPublishedAtFormat] =
                    "{0:O}",
                [UiTextKey.SoftwareSourceCleanupIdentityFormat] =
                    "{0}|{1}|{2}",
                [UiTextKey.SoftwareSourceCleanupDecisionHeading] =
                    "Decision",
                [UiTextKey.SoftwareSourceCleanupDecisionKept] = "Kept",
                [UiTextKey.SoftwareSourceCleanupDecisionDeclined] =
                    "Declined",
                [UiTextKey.SoftwareSourceCleanupKeepExplanation] =
                    "Keeping leaves the source unchanged.",
                [UiTextKey.SoftwareSourceCleanupKeep] = "Keep",
                [UiTextKey.SoftwareSourceCleanupClose] = "Close",
                [UiTextKey.SoftwareSourceCleanupWorking] = "Working",
                [UiTextKey.SoftwareSourceCleanupDeclined] = "Declined",
                [UiTextKey.SoftwareSourceCleanupUnknown] = "Unknown",
                [UiTextKey.SoftwareSourceCleanupCancelled] = "Cancelled"
            };

        public string Get(string key) =>
            Values.TryGetValue(key, out string? value)
                ? value
                : key;
    }

    private sealed class TrackedRetainer : IAsyncDisposable
    {
        public int DisposeCalls { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }
}
