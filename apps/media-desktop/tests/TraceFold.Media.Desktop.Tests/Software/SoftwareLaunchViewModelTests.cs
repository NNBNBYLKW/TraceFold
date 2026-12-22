using System.Collections.Specialized;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Software;

public sealed class SoftwareLaunchViewModelTests
{
    private static readonly Guid AssetId =
        Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid OtherAssetId =
        Guid.Parse("20000000-0000-0000-0000-000000000003");

    [Fact]
    public void Constructor_is_inert_and_exposes_a_empty_dialog()
    {
        var reader = new ScriptedChoiceReader();
        var service = new RecordingLaunchService();

        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());

        Assert.Empty(reader.Calls);
        Assert.Equal(0, service.StartCalls);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
        Assert.Empty(viewModel.Choices);
        Assert.Empty(viewModel.FailureHolders);
        Assert.Null(viewModel.Target);
        Assert.Null(viewModel.SelectedChoice);
        Assert.Null(viewModel.LastFailure);
        Assert.Null(viewModel.LastErrorCode);
        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.CanRefresh);
        Assert.False(viewModel.CanStart);
        Assert.Equal("Software launch", viewModel.Title);
        Assert.Equal("Choose a launch entry.", viewModel.Description);
    }

    [Fact]
    public async Task Load_queries_exact_target_once_and_requires_explicit_choice()
    {
        SoftwareLaunchTarget target = Target();
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(3, "tool.exe"))
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());

        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);

        ReaderCall call = Assert.Single(reader.Calls);
        Assert.Equal(target.AssetId, call.AssetId);
        Assert.Equal(target.MetadataVersion, call.MetadataVersion);
        Assert.Equal(target.LifecycleVersion!.Value,
            call.LifecycleVersion);
        Assert.Equal(0, service.StartCalls);
        Assert.Same(target, viewModel.Target);
        SoftwareLaunchChoiceItem choice = Assert.Single(viewModel.Choices);
        Assert.Equal(3, choice.Ordinal);
        Assert.Equal("tool.exe", choice.SafeLabel);
        Assert.Equal("Launch 4: tool.exe", choice.DisplayLabel);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.Equal("Ready", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Empty_choices_keep_selection_and_start_disabled()
    {
        SoftwareLaunchTarget target = Target();
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(target)
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());

        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Choices);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.Equal("No launch entries.", viewModel.StatusMessage);
        Assert.Equal(0, service.StartCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Duplicate_start_is_suppressed_and_same_tuple_reuses_launch_id(
        bool useExecuteAsync)
    {
        SoftwareLaunchTarget target = Target();
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(0, "first.exe"),
                new SoftwareLaunchChoice(1, "second.exe"))
        };
        var service = new RecordingLaunchService();
        var release = new TaskCompletionSource<SoftwareLaunchServiceResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        service.StartHandler = async call =>
        {
            if (call.Number == 1)
                return await release.Task.WaitAsync(call.Token);
            return Started(call.Request.LaunchId);
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];

        Task ExecuteStart()
        {
            if (useExecuteAsync)
                return viewModel.StartCommand.ExecuteAsync(null);
            viewModel.StartCommand.Execute(null);
            return viewModel.StartCommand.ExecutionTask
                ?? throw new InvalidOperationException(
                    "start command was not running");
        }

        Task running = ExecuteStart();
        await service.Entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsStarting);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Task duplicate = ExecuteStart();
        await duplicate.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        Assert.Equal(1, service.StartCalls);

        StartCall first = Assert.Single(service.Calls);
        Assert.False(running.IsCompleted);
        Assert.False(first.Token.IsCancellationRequested);
        release.TrySetResult(Started(first.Request.LaunchId));
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.WasStarted);

        Task retry = ExecuteStart();
        await retry.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.Equal(2, service.StartCalls);
        Assert.Equal(first.Request.LaunchId,
            service.Calls[1].Request.LaunchId);
    }

    [Fact]
    public async Task Choice_change_uses_new_launch_id_and_actual_ordinal()
    {
        SoftwareLaunchTarget target = Target();
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(0, "first.exe"),
                new SoftwareLaunchChoice(1, "second.exe"))
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);

        viewModel.SelectedChoice = viewModel.Choices[0];
        await viewModel.StartCommand.ExecuteAsync(null);
        Guid firstLaunchId = Assert.Single(service.Calls).Request.LaunchId;

        viewModel.SelectedChoice = viewModel.Choices[1];
        await viewModel.StartCommand.ExecuteAsync(null);

        Assert.Equal(2, service.StartCalls);
        StartCall second = service.Calls[1];
        Assert.NotEqual(firstLaunchId, second.Request.LaunchId);
        Assert.Equal(1, second.Request.LaunchOrdinal);
        Assert.Equal(target.AssetId, second.Request.AssetId);
        Assert.Equal(target.MetadataVersion,
            second.Request.ExpectedMetadataVersion);
        Assert.Equal(target.LifecycleVersion!.Value,
            second.Request.ExpectedLifecycleVersion);
    }

    [Fact]
    public async Task New_target_cancels_query_and_ignores_late_result()
    {
        SoftwareLaunchTarget firstTarget = Target();
        var secondTarget = new SoftwareLaunchTarget(
            OtherAssetId, 8, 12);
        var firstEntered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var firstResult = new TaskCompletionSource<SoftwareLaunchChoices>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader
        {
            Handler = async call =>
            {
                if (call.AssetId == firstTarget.AssetId)
                {
                    firstEntered.TrySetResult(call);
                    return await firstResult.Task;
                }

                secondEntered.TrySetResult(call);
                return Choices(secondTarget,
                    new SoftwareLaunchChoice(4, "current.exe"));
            }
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;

        Task firstLoad = viewModel.LoadAsync(
            firstTarget, TestContext.Current.CancellationToken);
        ReaderCall firstCall = await firstEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task secondLoad = viewModel.LoadAsync(
            secondTarget, TestContext.Current.CancellationToken);
        await secondEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await secondLoad.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(firstCall.Token.IsCancellationRequested);
        firstResult.TrySetResult(Choices(
            firstTarget,
            new SoftwareLaunchChoice(0, "stale.exe")));
        await firstLoad.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Same(failureHolders, viewModel.FailureHolders);
        Assert.Empty(viewModel.FailureHolders);
        SoftwareLaunchChoiceItem current = Assert.Single(viewModel.Choices);
        Assert.Equal(4, current.Ordinal);
        Assert.Equal("current.exe", current.SafeLabel);
        Assert.Null(viewModel.SelectedChoice);
        Assert.Same(secondTarget, viewModel.Target);
        Assert.Equal("Ready", viewModel.StatusMessage);
        Assert.Equal(0, service.StartCalls);
    }

    [Theory]
    [InlineData(SoftwareLaunchProducerStatus.Started)]
    [InlineData(SoftwareLaunchProducerStatus.Existing)]
    public async Task Late_start_result_after_target_change_cannot_update_ui(
        SoftwareLaunchProducerStatus status)
    {
        SoftwareLaunchTarget firstTarget = Target();
        var secondTarget = new SoftwareLaunchTarget(
            AssetId, firstTarget.MetadataVersion + 1,
            firstTarget.LifecycleVersion + 1);
        var reader = new ScriptedChoiceReader();
        reader.Handler = call =>
            Task.FromResult(call.AssetId == firstTarget.AssetId
                && call.MetadataVersion == firstTarget.MetadataVersion
                ? Choices(firstTarget,
                    new SoftwareLaunchChoice(0, "first.exe"))
                : Choices(secondTarget,
                    new SoftwareLaunchChoice(2, "current.exe")));
        var service = new RecordingLaunchService();
        var startEntered = new TaskCompletionSource<StartCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var startResult = new TaskCompletionSource<SoftwareLaunchServiceResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        service.StartHandler = async call =>
        {
            startEntered.TrySetResult(call);
            return await startResult.Task;
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        await viewModel.LoadAsync(
            firstTarget, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];

        viewModel.StartCommand.Execute(null);
        StartCall startCall = await startEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task running = viewModel.StartCommand.ExecutionTask
            ?? throw new InvalidOperationException("start command was not running");
        await viewModel.LoadAsync(
            secondTarget, TestContext.Current.CancellationToken);
        Assert.Null(viewModel.SelectedChoice);

        Assert.Equal(SoftwareLaunchAttemptObservationState.Pending,
            Assert.Single(viewModel.StartAttempts).State);
        startResult.TrySetResult(new SoftwareLaunchServiceResult(
            status, startCall.Request.LaunchId, null, null));
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.False(viewModel.WasStarted);
        Assert.False(viewModel.WasExisting);
        Assert.Equal("Ready", viewModel.StatusMessage);
        Assert.Equal(2, Assert.Single(viewModel.Choices).Ordinal);
        SoftwareLaunchAttemptObservation attempt =
            Assert.Single(viewModel.StartAttempts);
        Assert.Equal(startCall.Request.LaunchId, attempt.LaunchId);
        Assert.Equal(
            status == SoftwareLaunchProducerStatus.Started
                ? SoftwareLaunchAttemptObservationState.Started
                : SoftwareLaunchAttemptObservationState.Existing,
            attempt.State);
        Assert.Null(attempt.Record);
        Assert.Null(attempt.Failure);
    }

    [Fact]
    public async Task Request_cancellation_stops_query_without_touching_host_service()
    {
        SoftwareLaunchTarget target = Target();
        var entered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader
        {
            Handler = async call =>
            {
                entered.TrySetResult(call);
                await Task.Delay(Timeout.InfiniteTimeSpan, call.Token);
                throw new InvalidOperationException("unreachable");
            }
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());

        Task loading = viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        ReaderCall call = await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.RequestCancellation();
        await loading.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(call.Token.IsCancellationRequested);
        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.WasCancelled);
        Assert.False(viewModel.IsBusy);
        Assert.Empty(viewModel.Choices);
        Assert.Equal("Cancelled", viewModel.StatusMessage);
        Assert.Equal(0, service.StartCalls);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Fact]
    public async Task Request_cancellation_captures_throwing_token_callbacks()
    {
        SoftwareLaunchTarget target = Target();
        var retained = new TrackedRetainer();
        var callbackFailure = new SoftwareLaunchProducerException(
            "software.launch.fixture_cancel_callback",
            SoftwareLaunchProducerStatus.Unknown,
            retainedResource: retained);
        var entered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<SoftwareLaunchChoices>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader
        {
            Handler = async call =>
            {
                _ = call.Token.Register(() => throw callbackFailure);
                entered.TrySetResult(call);
                return await release.Task;
            }
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;

        Task loading = viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        ReaderCall call = await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Exception? escaped = Record.Exception(viewModel.RequestCancellation);

        Assert.Null(escaped);
        Assert.True(call.Token.IsCancellationRequested);
        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.WasCancelled);
        Assert.False(viewModel.IsBusy);
        Assert.Equal(2, failureHolders.Count);
        AggregateException callbackRoot =
            Assert.IsType<AggregateException>(failureHolders[0]);
        Assert.Same(callbackFailure,
            Assert.Single(callbackRoot.InnerExceptions));
        Assert.Same(callbackFailure, failureHolders[1]);
        Assert.Same(retained, callbackFailure.RetainedResource);
        Assert.Equal(0, retained.DisposeCalls);

        release.TrySetResult(Choices(
            target,
            new SoftwareLaunchChoice(0, "late.exe")));
        await loading.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Choices);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Fact]
    public async Task Request_cancellation_during_start_only_cancels_caller()
    {
        SoftwareLaunchTarget target = Target();
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(0, "tool.exe"))
        };
        var service = new RecordingLaunchService
        {
            StartHandler = async call =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, call.Token);
                throw new InvalidOperationException("unreachable");
            }
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];

        viewModel.StartCommand.Execute(null);
        await service.Entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task running = viewModel.StartCommand.ExecutionTask
            ?? throw new InvalidOperationException("start command was not running");
        StartCall call = Assert.Single(service.Calls);
        viewModel.RequestCancellation();
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(call.Token.IsCancellationRequested);
        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.WasCancelled);
        Assert.False(viewModel.IsBusy);
        Assert.Empty(viewModel.Choices);
        Assert.Equal(1, service.StartCalls);
        SoftwareLaunchAttemptObservation attempt =
            Assert.Single(viewModel.StartAttempts);
        Assert.Equal(call.Request.LaunchId, attempt.LaunchId);
        Assert.Equal(SoftwareLaunchAttemptObservationState.Unknown,
            attempt.State);
        Assert.IsAssignableFrom<OperationCanceledException>(
            attempt.Failure);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Fact]
    public async Task Closed_query_late_typed_failure_stays_in_holders()
    {
        SoftwareLaunchTarget target = Target();
        var retained = new TrackedRetainer();
        var lateFailure = new SoftwareLaunchProducerException(
            "software.launch.fixture_late_query",
            SoftwareLaunchProducerStatus.Unknown,
            retainedResource: retained);
        var entered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<object?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader
        {
            Handler = async call =>
            {
                entered.TrySetResult(call);
                await release.Task;
                throw lateFailure;
            }
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;

        Task loading = viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        ReaderCall call = await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.RequestCancellation();
        release.TrySetResult(null);
        await loading.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(call.Token.IsCancellationRequested);
        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.WasCancelled);
        Assert.Null(viewModel.LastFailure);
        Assert.Null(viewModel.LastErrorCode);
        Assert.Same(failureHolders, viewModel.FailureHolders);
        Assert.Same(lateFailure, Assert.Single(failureHolders));
        Assert.Same(retained, lateFailure.RetainedResource);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Fact]
    public async Task Throwing_show_session_does_not_wait_and_keeps_late_failure()
    {
        SoftwareLaunchTarget target = Target();
        var retained = new TrackedRetainer();
        var showFailure = new InvalidOperationException("show failed");
        var lateFailure = new SoftwareLaunchProducerException(
            "software.launch.fixture_late_query",
            SoftwareLaunchProducerStatus.Unknown,
            retainedResource: retained);
        var entered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<object?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader
        {
            Handler = async call =>
            {
                entered.TrySetResult(call);
                await release.Task;
                throw lateFailure;
            }
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;

        Task load = viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task<SoftwareLaunchDialogResult> session =
            SoftwareLaunchDialog.RunSessionAsync(
                viewModel,
                load,
                () => Task.FromException(showFailure),
                TestContext.Current.CancellationToken,
                viewModel.RequestCancellation);
        SoftwareLaunchDialogResult result = await session.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        Assert.False(load.IsCompleted);
        Assert.True(result.Cancelled);
        Assert.Same(showFailure, result.Failure);
        Assert.Equal("software.launch.dialog_session_failed",
            result.ErrorCode);
        Assert.Same(failureHolders, result.FailureHolders);
        Assert.Same(showFailure, Assert.Single(result.FailureHolders));

        release.TrySetResult(null);
        await load.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Same(failureHolders, result.FailureHolders);
        Assert.Equal(2, result.FailureHolders.Count);
        Assert.Same(showFailure, result.FailureHolders[0]);
        Assert.Same(lateFailure, result.FailureHolders[1]);
        Assert.Null(viewModel.LastFailure);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Fact]
    public async Task Throwing_show_and_cancellation_keep_both_failures()
    {
        SoftwareLaunchTarget target = Target();
        var showFailure = new InvalidOperationException("show failed");
        var retained = new TrackedRetainer();
        var innerFailure = new IOException("cancel callback failed");
        var cancellationFailure = new SoftwareLaunchProducerException(
            "software.launch.fixture_cancel_callback",
            SoftwareLaunchProducerStatus.Unknown,
            innerException: innerFailure,
            retainedResource: retained);
        var entered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<SoftwareLaunchChoices>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader
        {
            Handler = async call =>
            {
                entered.TrySetResult(call);
                return await release.Task;
            }
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;

        Task load = viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task<SoftwareLaunchDialogResult> session =
            SoftwareLaunchDialog.RunSessionAsync(
                viewModel,
                load,
                () => Task.FromException(showFailure),
                TestContext.Current.CancellationToken,
                () =>
                {
                    viewModel.RequestCancellation();
                    throw cancellationFailure;
                });
        SoftwareLaunchDialogResult result = await session.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        Assert.False(load.IsCompleted);
        Assert.Same(showFailure, result.Failure);
        Assert.Equal("software.launch.dialog_session_failed",
            result.ErrorCode);
        Assert.Same(failureHolders, result.FailureHolders);
        Assert.Equal(2, result.FailureHolders.Count);
        Assert.Same(showFailure, result.FailureHolders[0]);
        Assert.Same(cancellationFailure, result.FailureHolders[1]);
        Assert.Same(innerFailure, cancellationFailure.InnerException);
        Assert.Same(retained, cancellationFailure.RetainedResource);

        release.TrySetResult(Choices(
            target,
            new SoftwareLaunchChoice(0, "late.exe")));
        await load.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, result.FailureHolders.Count);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Theory]
    [InlineData(SoftwareLaunchProducerStatus.Started)]
    [InlineData(SoftwareLaunchProducerStatus.Existing)]
    public async Task Closing_after_acknowledged_start_preserves_confirmed_outcome(
        SoftwareLaunchProducerStatus status)
    {
        SoftwareLaunchTarget target = Target();
        var retained = new TrackedRetainer();
        var outcomeFailure = new SoftwareLaunchProducerException(
            "software.launch.fixture_result_unknown",
            SoftwareLaunchProducerStatus.Unknown,
            retainedResource: retained);
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(0, "tool.exe"))
        };
        var service = new RecordingLaunchService
        {
            StartHandler = call => Task.FromResult(
                new SoftwareLaunchServiceResult(
                    status,
                    call.Request.LaunchId,
                    null,
                    null,
                    "software.launch.fixture_result",
                    outcomeFailure))
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;
        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];

        await viewModel.StartCommand.ExecuteAsync(null);
        viewModel.RequestCancellation();

        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.WasCancelled);
        Assert.Equal(
            status == SoftwareLaunchProducerStatus.Started,
            viewModel.WasStarted);
        Assert.Equal(
            status == SoftwareLaunchProducerStatus.Existing,
            viewModel.WasExisting);
        Assert.Same(outcomeFailure, viewModel.LastFailure);
        Assert.Equal("software.launch.fixture_result",
            viewModel.LastErrorCode);
        Assert.Same(failureHolders, viewModel.FailureHolders);
        Assert.Same(outcomeFailure,
            Assert.Single(viewModel.FailureHolders));
        Assert.Same(retained, outcomeFailure.RetainedResource);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Theory]
    [InlineData(SoftwareLaunchProducerStatus.Started)]
    [InlineData(SoftwareLaunchProducerStatus.Existing)]
    public async Task Closing_during_start_keeps_late_backend_ack_in_attempts(
        SoftwareLaunchProducerStatus status)
    {
        SoftwareLaunchTarget target = Target();
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(0, "tool.exe"))
        };
        var startEntered = new TaskCompletionSource<StartCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var startResult = new TaskCompletionSource<SoftwareLaunchServiceResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingLaunchService
        {
            StartHandler = async call =>
            {
                startEntered.TrySetResult(call);
                return await startResult.Task;
            }
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];

        viewModel.StartCommand.Execute(null);
        StartCall call = await startEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task running = viewModel.StartCommand.ExecutionTask
            ?? throw new InvalidOperationException("start command was not running");
        viewModel.RequestCancellation();
        Assert.True(call.Token.IsCancellationRequested);
        Assert.Equal(SoftwareLaunchAttemptObservationState.Pending,
            Assert.Single(viewModel.StartAttempts).State);

        startResult.TrySetResult(new SoftwareLaunchServiceResult(
            status, call.Request.LaunchId, null, null));
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.WasCancelled);
        Assert.False(viewModel.WasStarted);
        Assert.False(viewModel.WasExisting);
        SoftwareLaunchAttemptObservation attempt =
            Assert.Single(viewModel.StartAttempts);
        Assert.Equal(call.Request.LaunchId, attempt.LaunchId);
        Assert.Equal(
            status == SoftwareLaunchProducerStatus.Started
                ? SoftwareLaunchAttemptObservationState.Started
                : SoftwareLaunchAttemptObservationState.Existing,
            attempt.State);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Fact]
    public async Task External_cancellation_after_reader_ignores_token_does_not_publish()
    {
        SoftwareLaunchTarget target = Target();
        var entered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<SoftwareLaunchChoices>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader
        {
            Handler = async call =>
            {
                entered.TrySetResult(call);
                return await release.Task;
            }
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        using var cancellation = new CancellationTokenSource();

        Task loading = viewModel.LoadAsync(target, cancellation.Token);
        ReaderCall call = await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();
        release.TrySetResult(Choices(
            target,
            new SoftwareLaunchChoice(0, "late.exe")));
        await loading.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(call.Token.IsCancellationRequested);
        Assert.Empty(viewModel.Choices);
        Assert.Null(viewModel.SelectedChoice);
        Assert.True(viewModel.WasCancelled);
        Assert.Equal("Cancelled", viewModel.StatusMessage);
        Assert.Equal(0, service.StartCalls);
    }

    [Fact]
    public async Task Late_query_failure_cannot_pollute_new_target_diagnostics()
    {
        SoftwareLaunchTarget firstTarget = Target();
        var secondTarget = new SoftwareLaunchTarget(
            OtherAssetId, 8, 12);
        var firstEntered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource<object?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var lateFailure = new SoftwareLaunchException(
            SoftwareLaunchErrorCode.StaleMetadata);
        var reader = new ScriptedChoiceReader();
        reader.Handler = async call =>
        {
            if (call.AssetId == firstTarget.AssetId)
            {
                firstEntered.TrySetResult(call);
                await firstRelease.Task;
                throw lateFailure;
            }

            return Choices(secondTarget,
                new SoftwareLaunchChoice(0, "current.exe"));
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;

        Task firstLoad = viewModel.LoadAsync(
            firstTarget, TestContext.Current.CancellationToken);
        await firstEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.LoadAsync(
            secondTarget, TestContext.Current.CancellationToken);
        Assert.Null(viewModel.LastFailure);
        Assert.Null(viewModel.LastErrorCode);
        Assert.Equal("Ready", viewModel.StatusMessage);

        firstRelease.TrySetResult(null);
        await firstLoad.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Same(failureHolders, viewModel.FailureHolders);
        Assert.Null(viewModel.LastFailure);
        Assert.Null(viewModel.LastErrorCode);
        Assert.Equal("Ready", viewModel.StatusMessage);
        Assert.Equal(0, Assert.Single(viewModel.Choices).Ordinal);
        Assert.Same(lateFailure, Assert.Single(failureHolders));
        Assert.Equal(0, service.StartCalls);
    }

    [Fact]
    public async Task Late_start_failure_after_target_change_cannot_pollute_diagnostics()
    {
        SoftwareLaunchTarget firstTarget = Target();
        var secondTarget = new SoftwareLaunchTarget(
            OtherAssetId, 8, 12);
        var reader = new ScriptedChoiceReader();
        reader.Handler = call =>
            Task.FromResult(call.AssetId == firstTarget.AssetId
                ? Choices(firstTarget,
                    new SoftwareLaunchChoice(0, "first.exe"))
                : Choices(secondTarget,
                    new SoftwareLaunchChoice(1, "current.exe")));
        var startEntered = new TaskCompletionSource<StartCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var startRelease = new TaskCompletionSource<object?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var lateFailure = new InvalidOperationException("late start failure");
        var service = new RecordingLaunchService
        {
            StartHandler = async call =>
            {
                startEntered.TrySetResult(call);
                await startRelease.Task;
                throw lateFailure;
            }
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;
        await viewModel.LoadAsync(
            firstTarget, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];

        viewModel.StartCommand.Execute(null);
        await startEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task running = viewModel.StartCommand.ExecutionTask
            ?? throw new InvalidOperationException("start command was not running");
        await viewModel.LoadAsync(
            secondTarget, TestContext.Current.CancellationToken);
        Assert.Null(viewModel.LastFailure);
        Assert.Null(viewModel.LastErrorCode);
        Assert.Equal("Ready", viewModel.StatusMessage);

        startRelease.TrySetResult(null);
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Same(failureHolders, viewModel.FailureHolders);
        Assert.Null(viewModel.LastFailure);
        Assert.Null(viewModel.LastErrorCode);
        Assert.Equal("Ready", viewModel.StatusMessage);
        Assert.False(viewModel.WasStarted);
        Assert.Equal(1, Assert.Single(viewModel.Choices).Ordinal);
        Assert.Same(lateFailure, Assert.Single(failureHolders));
    }

    [Fact]
    public async Task Choices_reset_null_push_does_not_cancel_new_query()
    {
        SoftwareLaunchTarget firstTarget = Target();
        var secondTarget = new SoftwareLaunchTarget(
            OtherAssetId, 8, 12);
        var secondEntered = new TaskCompletionSource<ReaderCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<SoftwareLaunchChoices>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader();
        reader.Handler = async call =>
        {
            if (call.AssetId == firstTarget.AssetId)
            {
                return Choices(firstTarget,
                    new SoftwareLaunchChoice(0, "first.exe"));
            }

            secondEntered.TrySetResult(call);
            return await release.Task;
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;
        await viewModel.LoadAsync(
            firstTarget, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];
        bool pushedNull = false;
        viewModel.Choices.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset
                && !pushedNull)
            {
                pushedNull = true;
                viewModel.SelectedChoice = null;
            }
        };
        Task secondLoad = viewModel.LoadAsync(
            secondTarget, TestContext.Current.CancellationToken);
        ReaderCall secondCall = await secondEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.True(pushedNull);
        Assert.False(secondCall.Token.IsCancellationRequested);
        release.TrySetResult(Choices(
            secondTarget,
            new SoftwareLaunchChoice(1, "current.exe")));
        await secondLoad.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Same(failureHolders, viewModel.FailureHolders);
        Assert.Empty(viewModel.FailureHolders);
        Assert.Null(viewModel.SelectedChoice);
        Assert.Equal(1, Assert.Single(viewModel.Choices).Ordinal);
        Assert.Equal("Ready", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Failure_holders_keep_stable_reference_and_ordered_errors()
    {
        SoftwareLaunchTarget firstTarget = Target();
        var secondTarget = new SoftwareLaunchTarget(
            OtherAssetId, 8, 12);
        var firstFailure = new SoftwareLaunchException(
            SoftwareLaunchErrorCode.StaleMetadata);
        var secondFailure = new SoftwareLaunchException(
            SoftwareLaunchErrorCode.InvalidManifest);
        var reader = new ScriptedChoiceReader();
        reader.Handler = call =>
            Task.FromException<SoftwareLaunchChoices>(
                call.AssetId == firstTarget.AssetId
                    ? firstFailure
                    : secondFailure);
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        SoftwareLaunchFailureHolderList failureHolders =
            viewModel.FailureHolders;

        await viewModel.LoadAsync(
            firstTarget, TestContext.Current.CancellationToken);
        Assert.Same(firstFailure, viewModel.LastFailure);
        Assert.Same(failureHolders, viewModel.FailureHolders);
        Assert.Same(firstFailure, Assert.Single(failureHolders));

        await viewModel.LoadAsync(
            secondTarget, TestContext.Current.CancellationToken);

        Assert.Same(secondFailure, viewModel.LastFailure);
        Assert.Same(failureHolders, viewModel.FailureHolders);
        Assert.Equal(2, failureHolders.Count);
        Assert.Same(firstFailure, failureHolders[0]);
        Assert.Same(secondFailure, failureHolders[1]);
    }

    [Theory]
    [InlineData(SoftwareLaunchProducerStatus.Started)]
    [InlineData(SoftwareLaunchProducerStatus.Existing)]
    public async Task Unknown_completion_does_not_overwrite_terminal_start_attempt(
        SoftwareLaunchProducerStatus terminalStatus)
    {
        SoftwareLaunchTarget target = Target();
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(0, "tool.exe"))
        };
        SoftwareLaunchLedgerRecord? terminalRecord = null;
        var retryEntered = new TaskCompletionSource<StartCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingLaunchService
        {
            StartHandler = async call =>
            {
                if (call.Number == 1)
                {
                    terminalRecord = LedgerRecord(call.Request.LaunchId);
                    return new SoftwareLaunchServiceResult(
                        terminalStatus,
                        call.Request.LaunchId,
                        terminalRecord,
                        null);
                }

                retryEntered.TrySetResult(call);
                await Task.Delay(
                    Timeout.InfiniteTimeSpan, call.Token);
                throw new InvalidOperationException("unreachable");
            }
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];

        await viewModel.StartCommand.ExecuteAsync(null);
        Guid launchId = Assert.Single(service.Calls).Request.LaunchId;
        SoftwareLaunchAttemptObservation terminal =
            Assert.Single(viewModel.StartAttempts);
        Assert.Equal(
            terminalStatus == SoftwareLaunchProducerStatus.Started
                ? SoftwareLaunchAttemptObservationState.Started
                : SoftwareLaunchAttemptObservationState.Existing,
            terminal.State);
        Assert.Same(terminalRecord, terminal.Record);
        Assert.Null(terminal.Failure);

        viewModel.StartCommand.Execute(null);
        StartCall retry = await retryEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task running = viewModel.StartCommand.ExecutionTask
            ?? throw new InvalidOperationException("retry command was not running");
        viewModel.RequestCancellation();
        await running.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, service.StartCalls);
        Assert.Equal(launchId, retry.Request.LaunchId);
        SoftwareLaunchAttemptObservation retained =
            Assert.Single(viewModel.StartAttempts);
        Assert.Equal(terminal.State, retained.State);
        Assert.Same(terminalRecord, retained.Record);
        Assert.Null(retained.Failure);
        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.WasCancelled);
        Assert.Equal(0, service.CloseCalls);
        Assert.Equal(0, service.DisposeCalls);
    }

    [Theory]
    [InlineData(
        SoftwareLaunchProducerStatus.Started,
        SoftwareLaunchProducerStatus.Unknown)]
    [InlineData(
        SoftwareLaunchProducerStatus.Started,
        SoftwareLaunchProducerStatus.Blocked)]
    [InlineData(
        SoftwareLaunchProducerStatus.Existing,
        SoftwareLaunchProducerStatus.Unsupported)]
    [InlineData(
        SoftwareLaunchProducerStatus.Existing,
        SoftwareLaunchProducerStatus.NotStarted)]
    public async Task Nonconfirming_retry_keeps_confirmed_attempt_and_record(
        SoftwareLaunchProducerStatus confirmedStatus,
        SoftwareLaunchProducerStatus retryStatus)
    {
        SoftwareLaunchTarget target = Target();
        var reader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(0, "tool.exe"))
        };
        SoftwareLaunchLedgerRecord? confirmedRecord = null;
        var retryFailure = new InvalidOperationException("retry diagnostic");
        var service = new RecordingLaunchService
        {
            StartHandler = call =>
            {
                if (call.Number == 1)
                {
                    confirmedRecord = LedgerRecord(call.Request.LaunchId);
                    return Task.FromResult(new SoftwareLaunchServiceResult(
                        confirmedStatus,
                        call.Request.LaunchId,
                        confirmedRecord,
                        null));
                }

                return Task.FromResult(new SoftwareLaunchServiceResult(
                    retryStatus,
                    call.Request.LaunchId,
                    null,
                    null,
                    "software.launch.fixture_retry_not_confirmed",
                    retryFailure));
            }
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = viewModel.Choices[0];

        await viewModel.StartCommand.ExecuteAsync(null);
        Guid launchId = Assert.Single(service.Calls).Request.LaunchId;
        SoftwareLaunchAttemptObservation confirmed =
            Assert.Single(viewModel.StartAttempts);
        Assert.Same(confirmedRecord, confirmed.Record);

        await viewModel.StartCommand.ExecuteAsync(null);

        Assert.Equal(2, service.StartCalls);
        Assert.Equal(launchId, service.Calls[1].Request.LaunchId);
        SoftwareLaunchAttemptObservation retained =
            Assert.Single(viewModel.StartAttempts);
        Assert.Equal(confirmed.State, retained.State);
        Assert.Same(confirmedRecord, retained.Record);
        Assert.Null(retained.Failure);
        Assert.Same(retryFailure, viewModel.LastFailure);
        Assert.Equal("software.launch.fixture_retry_not_confirmed",
            viewModel.LastErrorCode);
        Assert.Same(retryFailure,
            Assert.Single(viewModel.FailureHolders));
    }

    [Fact]
    public async Task Stale_or_forged_choice_cannot_start()
    {
        SoftwareLaunchTarget firstTarget = Target();
        var secondTarget = new SoftwareLaunchTarget(
            firstTarget.AssetId,
            firstTarget.MetadataVersion + 1,
            firstTarget.LifecycleVersion + 1);
        var reader = new ScriptedChoiceReader();
        reader.Handler = call =>
            Task.FromResult(call.MetadataVersion
                == firstTarget.MetadataVersion
                ? Choices(firstTarget,
                    new SoftwareLaunchChoice(0, "old.exe"))
                : Choices(secondTarget,
                    new SoftwareLaunchChoice(0, "current.exe")));
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());
        await viewModel.LoadAsync(
            firstTarget, TestContext.Current.CancellationToken);
        SoftwareLaunchChoiceItem stale = viewModel.Choices[0];
        await viewModel.LoadAsync(
            secondTarget, TestContext.Current.CancellationToken);
        SoftwareLaunchChoiceItem current = Assert.Single(viewModel.Choices);

        viewModel.SelectedChoice = stale;
        Assert.False(viewModel.CanStart);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        viewModel.StartCommand.Execute(null);
        Assert.Equal(0, service.StartCalls);

        viewModel.SelectedChoice = new SoftwareLaunchChoiceItem(
            current.Ordinal, current.SafeLabel, "forged");
        Assert.False(viewModel.CanStart);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        viewModel.StartCommand.Execute(null);
        Assert.Equal(0, service.StartCalls);

        viewModel.SelectedChoice = current;
        Assert.True(viewModel.CanStart);
        await viewModel.StartCommand.ExecuteAsync(null);
        StartCall started = Assert.Single(service.Calls);
        Assert.Equal(current.Ordinal, started.Request.LaunchOrdinal);
        Assert.Equal(secondTarget.MetadataVersion,
            started.Request.ExpectedMetadataVersion);
        Assert.Equal(secondTarget.LifecycleVersion!.Value,
            started.Request.ExpectedLifecycleVersion);
    }

    [Fact]
    public async Task Missing_lifecycle_is_unavailable_without_reader_or_start_calls()
    {
        var target = new SoftwareLaunchTarget(AssetId, 7, null);
        var reader = new ScriptedChoiceReader();
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader, service, Strings());

        await viewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);

        Assert.Empty(reader.Calls);
        Assert.Equal(0, service.StartCalls);
        Assert.False(viewModel.HasChoices);
        Assert.Null(viewModel.SelectedChoice);
        Assert.Equal("software.launch.target_unavailable",
            viewModel.LastErrorCode);
        Assert.Equal("Unavailable", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Query_and_start_failures_keep_original_exception_references()
    {
        SoftwareLaunchTarget target = Target();
        var queryFailure = new SoftwareLaunchException(
            SoftwareLaunchErrorCode.InvalidManifest);
        var queryReader = new ScriptedChoiceReader
        {
            Handler = _ => Task.FromException<SoftwareLaunchChoices>(
                queryFailure)
        };
        var queryService = new RecordingLaunchService();
        var queryViewModel = new SoftwareLaunchDialogViewModel(
            queryReader, queryService, Strings());

        await queryViewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);

        Assert.Same(queryFailure, queryViewModel.LastFailure);
        Assert.Equal("InvalidManifest", queryViewModel.LastErrorCode);
        Assert.Equal("Invalid manifest", queryViewModel.StatusMessage);
        Assert.Same(queryFailure,
            Assert.Single(queryViewModel.FailureHolders));
        Assert.Equal(0, queryService.StartCalls);

        var retained = new TrackedRetainer();
        var startFailure = new SoftwareLaunchProducerException(
            "software.launch.fixture_unknown",
            SoftwareLaunchProducerStatus.Unknown,
            retainedResource: retained);
        var startReader = new ScriptedChoiceReader
        {
            Result = Choices(
                target,
                new SoftwareLaunchChoice(0, "tool.exe"))
        };
        var startService = new RecordingLaunchService
        {
            StartHandler = call => Task.FromResult(
                new SoftwareLaunchServiceResult(
                    SoftwareLaunchProducerStatus.Unknown,
                    call.Request.LaunchId,
                    null,
                    null,
                    "software.launch.fixture_unknown",
                    startFailure))
        };
        var startViewModel = new SoftwareLaunchDialogViewModel(
            startReader, startService, Strings());
        await startViewModel.LoadAsync(
            target, TestContext.Current.CancellationToken);
        startViewModel.SelectedChoice = startViewModel.Choices[0];

        await startViewModel.StartCommand.ExecuteAsync(null);

        Assert.Same(startFailure, startViewModel.LastFailure);
        Assert.Equal("software.launch.fixture_unknown",
            startViewModel.LastErrorCode);
        Assert.Equal("Unknown result", startViewModel.StatusMessage);
        Assert.Same(startFailure,
            Assert.Single(startViewModel.FailureHolders));
        Assert.Same(retained, startFailure.RetainedResource);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.Equal(0, startService.CloseCalls);
        Assert.Equal(0, startService.DisposeCalls);
    }

    private static SoftwareLaunchTarget Target() =>
        new(AssetId, 7, 11);

    private static SoftwareLaunchLedgerRecord LedgerRecord(Guid launchId) =>
        new(
            new SoftwareLaunchLedgerIntent(
                launchId,
                AssetId,
                AssetId,
                Guid.Parse("30000000-0000-0000-0000-000000000003"),
                Guid.Parse("01234567-89ab-cdef-0123-456789abcdef"),
                0,
                7,
                11,
                new string('A', 64),
                new string('B', 64),
                ".payload",
                new string('C', 64),
                1,
                "tool.exe",
                1,
                new string('D', 64)),
            1,
            SoftwareLaunchLedgerState.Running,
            new DateTimeOffset(
                2026, 10, 31, 12, 0, 0, TimeSpan.Zero));

    private static SoftwareLaunchChoices Choices(
        SoftwareLaunchTarget target,
        params SoftwareLaunchChoice[] entries) =>
        new(target.AssetId,
            target.MetadataVersion,
            target.LifecycleVersion!.Value,
            Array.AsReadOnly(entries));

    private static SoftwareLaunchServiceResult Started(Guid launchId) =>
        new(SoftwareLaunchProducerStatus.Started, launchId, null, null);

    private static IUiStringProvider Strings() =>
        new InMemoryUiStringProvider(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [UiTextKey.SoftwareLaunchTitle] = "Software launch",
                [UiTextKey.SoftwareLaunchDescription] =
                    "Choose a launch entry.",
                [UiTextKey.SoftwareLaunchChoiceLabel] = "Launch entry",
                [UiTextKey.SoftwareLaunchRefresh] = "Refresh",
                [UiTextKey.SoftwareLaunchStart] = "Start",
                [UiTextKey.SoftwareLaunchClose] = "Close",
                [UiTextKey.SoftwareLaunchSelectionReady] =
                    "Launch entry selected.",
                [UiTextKey.SoftwareLaunchLoading] = "Loading",
                [UiTextKey.SoftwareLaunchReady] = "Ready",
                [UiTextKey.SoftwareLaunchStarting] = "Starting",
                [UiTextKey.SoftwareLaunchStarted] = "Started",
                [UiTextKey.SoftwareLaunchExisting] = "Already running",
                [UiTextKey.SoftwareLaunchUnknown] = "Unknown result",
                [UiTextKey.SoftwareLaunchUnavailable] = "Unavailable",
                [UiTextKey.SoftwareLaunchChanged] = "Changed",
                [UiTextKey.SoftwareLaunchCancelled] = "Cancelled",
                [UiTextKey.SoftwareLaunchNoLaunchConfig] =
                    "No launch entries.",
                [UiTextKey.SoftwareLaunchInvalidManifest] =
                    "Invalid manifest",
                [UiTextKey.SoftwareLaunchFailed] = "Failed",
                [UiTextKey.SoftwareLaunchChoiceNumberFormat] =
                    "Launch {0}: {1}"
            });

    private sealed record ReaderCall(
        Guid AssetId,
        long MetadataVersion,
        long LifecycleVersion,
        CancellationToken Token);

    private sealed class ScriptedChoiceReader
        : ISoftwareLaunchChoiceReader
    {
        public List<ReaderCall> Calls { get; } = [];
        public SoftwareLaunchChoices? Result { get; set; }
        public Func<ReaderCall, Task<SoftwareLaunchChoices>>? Handler
        {
            get;
            set;
        }

        public async ValueTask<SoftwareLaunchChoices> ReadAsync(
            Guid assetId,
            long expectedMetadataVersion,
            long expectedLifecycleVersion,
            CancellationToken cancellationToken)
        {
            var call = new ReaderCall(
                assetId,
                expectedMetadataVersion,
                expectedLifecycleVersion,
                cancellationToken);
            Calls.Add(call);
            if (Handler is not null)
                return await Handler(call);
            return Result ?? throw new InvalidOperationException(
                "missing fixture choices");
        }
    }

    private sealed record StartCall(
        int Number,
        SoftwareLaunchServiceRequest Request,
        CancellationToken Token);

    private sealed class RecordingLaunchService : ISoftwareLaunchService
    {
        public List<StartCall> Calls { get; } = [];
        public int StartCalls { get; private set; }
        public int CloseCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<StartCall, Task<SoftwareLaunchServiceResult>>?
            StartHandler { get; set; }

        public async ValueTask<SoftwareLaunchServiceResult> StartAsync(
            SoftwareLaunchServiceRequest request,
            CancellationToken cancellationToken)
        {
            StartCalls++;
            var call = new StartCall(
                StartCalls, request, cancellationToken);
            Calls.Add(call);
            Entered.TrySetResult();
            if (StartHandler is not null)
                return await StartHandler(call);
            return Started(request.LaunchId);
        }

        public bool TryGetRunOwner(
            Guid launchId,
            out SoftwareLaunchRunOwner? owner)
        {
            owner = null;
            return false;
        }

        public ValueTask<SoftwareLaunchServiceCloseObservation> CloseAsync(
            CancellationToken cancellationToken)
        {
            CloseCalls++;
            return ValueTask.FromResult(
                new SoftwareLaunchServiceCloseObservation(
                    true,
                    Array.Empty<SoftwareLaunchRunOwner>(),
                    Array.Empty<Exception>()));
        }

        public bool TryGetObservationStatus(
            Guid launchId,
            out SoftwareLaunchServiceObservation? observation)
        {
            observation = null;
            return false;
        }

        public ValueTask<SoftwareLaunchServiceObservation>
            RetryObservationAsync(
                Guid launchId,
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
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
