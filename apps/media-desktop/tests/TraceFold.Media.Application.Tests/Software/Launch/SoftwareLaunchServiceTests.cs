using System.Collections.Concurrent;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Launch;

public sealed class SoftwareLaunchServiceTests
{
    private static readonly Guid LaunchId =
        Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid AssetId =
        Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid ImportOperationId =
        Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly Guid PublicationId =
        Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
    private static readonly DateTimeOffset RecordedAt =
        new(2026, 10, 31, 13, 0, 0, TimeSpan.Zero);
    private const string PayloadPath =
        ".tracefold-software-publication-0123456789ABCDEF0123456789ABCDEF/payload";

    [Fact]
    public async Task Constructor_is_inert_and_service_forwards_complete_request()
    {
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Blocked, LaunchId,
                null, null)
        };
        var service = new SoftwareLaunchService(backend);
        Assert.Equal(0, backend.Calls);
        Assert.False(service.TryGetRunOwner(LaunchId, out SoftwareLaunchRunOwner? none));
        Assert.Null(none);

        SoftwareLaunchServiceRequest request = Request();
        SoftwareLaunchServiceResult result =
            await service.StartAsync(request,
                TestContext.Current.CancellationToken);

        SoftwareLaunchProducerRequest forwarded =
            Assert.Single(backend.Requests);
        Assert.Equal(request.LaunchId, forwarded.LaunchId);
        Assert.Equal(request.AssetId, forwarded.PackageId);
        Assert.Equal(request.AssetId, forwarded.MediaAssetId);
        Assert.Equal(request.ExpectedMetadataVersion,
            forwarded.ExpectedMetadataVersion);
        Assert.Equal(request.ExpectedLifecycleVersion,
            forwarded.ExpectedLifecycleVersion);
        Assert.Equal(request.LaunchOrdinal, forwarded.LaunchOrdinal);
        Assert.Equal(SoftwareLaunchProducerStatus.Blocked, result.Status);
        Assert.Equal(LaunchId, result.LaunchId);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Same_launch_identity_returns_same_owner_and_conflict_keeps_it()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var observationGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new FakeRun(running)
        {
            WaitGate = observationGate
        };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceRequest request = Request();

        SoftwareLaunchServiceResult first = await service.StartAsync(
            request, TestContext.Current.CancellationToken);
        SoftwareLaunchServiceResult repeated = await service.StartAsync(
            request, TestContext.Current.CancellationToken);
        SoftwareLaunchServiceResult conflict = await service.StartAsync(
            request with { LaunchOrdinal = request.LaunchOrdinal + 1 },
            TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Started, first.Status);
        Assert.NotNull(first.Owner);
        Assert.Equal(SoftwareLaunchProducerStatus.Existing, repeated.Status);
        Assert.Same(first.Owner, repeated.Owner);
        Assert.Equal(SoftwareLaunchProducerStatus.Blocked, conflict.Status);
        Assert.Null(conflict.Owner);
        Assert.Equal("software.launch.service.launch_id_conflict",
            conflict.ErrorCode);
        Assert.True(service.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? retained));
        Assert.Same(first.Owner, retained);
        Assert.Equal(1, backend.Calls);
        Assert.Equal(1, run.WaitCalls);
        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? observing));
        Assert.Equal(SoftwareLaunchServiceObservationState.Observing,
            observing!.State);

        observationGate.TrySetResult(TerminalRecord());
        await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Completed);
        Assert.False(service.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? released));
        Assert.Null(released);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Pre_cancelled_start_never_calls_backend_or_creates_owner()
    {
        var backend = new FakeBackend();
        var service = new SoftwareLaunchService(backend);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.StartAsync(Request(), cancellation.Token).AsTask());

        Assert.Equal(0, backend.Calls);
        Assert.False(service.TryGetRunOwner(LaunchId, out _));
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Dropped_result_and_dropped_start_task_keep_strong_owner()
    {
        var droppedResultBackend = new FakeBackend
        {
            Result = StartedResult(out FakeRun droppedResultRun,
                out TaskCompletionSource<SoftwareLaunchLedgerRecord>
                    droppedResultGate)
        };
        var droppedResultService =
            new SoftwareLaunchService(droppedResultBackend);
        await StartAndDropResultAsync(droppedResultService, Request(),
            TestContext.Current.CancellationToken);

        Assert.True(droppedResultService.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? droppedResultOwner));
        Assert.NotNull(droppedResultOwner);
        await WaitForObservationStartAsync(
            droppedResultService, droppedResultRun);
        Assert.Equal(1, droppedResultRun.WaitCalls);
        droppedResultGate.TrySetResult(TerminalRecord());
        await WaitForObservationAsync(droppedResultService,
            SoftwareLaunchServiceObservationState.Completed);
        Assert.True(droppedResultOwner!.IsReleased);
        Assert.Equal(1, droppedResultRun.DisposeCalls);
        await droppedResultService.DisposeAsync();

        var droppedTaskBackend = new FakeBackend
        {
            Gate = new(TaskCreationOptions.RunContinuationsAsynchronously),
            Result = StartedResult(out FakeRun droppedTaskRun,
                out TaskCompletionSource<SoftwareLaunchLedgerRecord>
                    droppedTaskGate)
        };
        var droppedTaskService =
            new SoftwareLaunchService(droppedTaskBackend);
        _ = droppedTaskService.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        await droppedTaskBackend.Entered.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        droppedTaskBackend.Gate.TrySetResult();

        SoftwareLaunchRunOwner? droppedTaskOwner = null;
        for (int attempt = 0;
            attempt < 100
                && !droppedTaskService.TryGetRunOwner(LaunchId,
                    out droppedTaskOwner);
            attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.NotNull(droppedTaskOwner);
        await WaitForObservationStartAsync(
            droppedTaskService, droppedTaskRun);
        Assert.Equal(1, droppedTaskRun.WaitCalls);
        droppedTaskGate.TrySetResult(TerminalRecord());
        await WaitForObservationAsync(droppedTaskService,
            SoftwareLaunchServiceObservationState.Completed);
        Assert.True(droppedTaskOwner!.IsReleased);
        Assert.Equal(1, droppedTaskRun.DisposeCalls);
        await droppedTaskService.DisposeAsync();
    }

    [Fact]
    public async Task Cancellation_after_backend_return_keeps_the_result_owner()
    {
        using var cancellation = new CancellationTokenSource();
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var observationGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new FakeRun(running)
        {
            WaitGate = observationGate
        };
        var backend = new FakeBackend
        {
            BeforeReturn = cancellation.Cancel,
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run)
        };
        var service = new SoftwareLaunchService(backend);

        SoftwareLaunchServiceResult result = await service.StartAsync(
            Request(), cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(SoftwareLaunchProducerStatus.Started, result.Status);
        Assert.NotNull(result.Owner);
        Assert.Equal(LaunchId, result.Owner!.LaunchId);
        AssertObservationObserving(service);
        observationGate.TrySetResult(TerminalRecord());
        await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Completed);
        Assert.True(result.Owner.IsReleased);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Producer_exception_owner_is_registered_with_primary_failure()
    {
        SoftwareLaunchLedgerRecord unknown = Record(
            SoftwareLaunchLedgerState.Unknown);
        var observationGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new FakeRun(unknown)
        {
            WaitGate = observationGate
        };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var expected = new SoftwareLaunchProducerException(
            "software.launch.fixture_unknown",
            SoftwareLaunchProducerStatus.Unknown,
            unknown,
            run,
            new InvalidOperationException("primary"),
            retained);
        var backend = new FakeBackend { ExceptionToThrow = expected };
        var service = new SoftwareLaunchService(backend);

        SoftwareLaunchServiceResult result = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);

        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, result.Status);
        Assert.NotNull(result.Owner);
        Assert.Same(expected, result.PrimaryFailure);
        Assert.True(service.TryGetRunOwner(LaunchId, out var registered));
        Assert.Same(result.Owner, registered);
        AssertObservationObserving(service);
        observationGate.TrySetResult(TerminalRecord());
        await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Completed);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(1, run.DisposeCalls);
        Assert.True(retained.SoftwarePublicationCloseConfirmed);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Dropped_task_with_bad_owner_binding_keeps_run_and_retainer_owned()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord badRecord = running with
        {
            Intent = running.Intent with
            {
                MetadataVersion = running.Intent.MetadataVersion + 1
            }
        };
        var run = new FakeRun(running);
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var backend = new FakeBackend
        {
            Gate = new(TaskCreationOptions.RunContinuationsAsynchronously),
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                badRecord, run, RetainedResource: retained)
        };
        var service = new SoftwareLaunchService(backend);

        _ = service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        await backend.Entered.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        backend.Gate.TrySetResult();

        SoftwareLaunchRunOwner? owner = null;
        for (int attempt = 0;
            attempt < 100
                && !service.TryGetRunOwner(LaunchId, out owner);
            attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.NotNull(owner);
        Exception initialBindingFailure = Assert.IsType<ArgumentException>(
            owner!.BindingFailure);
        SoftwareLaunchServiceObservation observed =
            await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Faulted);
        SoftwareLaunchProducerException observeFailure =
            Assert.IsType<SoftwareLaunchProducerException>(
                observed.CurrentFailure);
        Assert.Same(observeFailure, observed.PrimaryFailure);
        Assert.Empty(observed.CleanupFailures!);
        AssertBadOwnerBindingAttempt(observeFailure, badRecord, run,
            retained, initialBindingFailure);

        SoftwareLaunchProducerException bindingFailure =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => owner.WaitForExitAsync(
                    TestContext.Current.CancellationToken));
        Assert.NotSame(observeFailure, bindingFailure);
        AssertBadOwnerBindingAttempt(bindingFailure, badRecord, run,
            retained, initialBindingFailure);

        SoftwareLaunchServiceCloseObservation close =
            await service.CloseAsync(TestContext.Current.CancellationToken);
        Assert.False(close.AllOwnersReleased);
        Assert.Same(owner, Assert.Single(close.ActiveOwners));
        Assert.Equal(2, close.Failures.Count);
        Assert.Same(observeFailure, close.Failures[0]);
        SoftwareLaunchProducerException closeDrainFailure =
            Assert.IsType<SoftwareLaunchProducerException>(
                close.Failures[1]);
        Assert.DoesNotContain(bindingFailure, close.Failures);
        Assert.NotSame(observeFailure, closeDrainFailure);
        AssertBadOwnerBindingAttempt(closeDrainFailure, badRecord, run,
            retained, initialBindingFailure);
        Assert.True(service.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? retainedOwner));
        Assert.Same(owner, retainedOwner);
        Assert.False(owner.IsReleased);
        Assert.Equal(0, run.WaitCalls);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);

        SoftwareLaunchProducerException disposeFailure =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
                () => service.DisposeAsync().AsTask());
        Assert.Equal("software.launch.service.close_unknown",
            disposeFailure.Code);
        AggregateException disposeAggregate =
            Assert.IsType<AggregateException>(disposeFailure.InnerException);
        Assert.Equal(3, disposeAggregate.InnerExceptions.Count);
        Assert.Same(observeFailure, disposeAggregate.InnerExceptions[0]);
        Assert.Same(closeDrainFailure, disposeAggregate.InnerExceptions[1]);
        SoftwareLaunchProducerException disposeDrainFailure =
            Assert.IsType<SoftwareLaunchProducerException>(
                disposeAggregate.InnerExceptions[2]);
        Assert.DoesNotContain(bindingFailure,
            disposeAggregate.InnerExceptions);
        Assert.NotSame(observeFailure, disposeDrainFailure);
        Assert.NotSame(closeDrainFailure, disposeDrainFailure);
        AssertBadOwnerBindingAttempt(disposeDrainFailure, badRecord, run,
            retained, initialBindingFailure);
        ISoftwareLaunchOwnerGroup group = Assert.IsAssignableFrom<
            ISoftwareLaunchOwnerGroup>(disposeFailure.RetainedResource);
        Assert.Same(owner, Assert.Single(group.Owners));
        SoftwareLaunchServiceCloseObservation drain =
            await group.DrainAsync(TestContext.Current.CancellationToken);
        Assert.False(drain.AllOwnersReleased);
        Assert.Same(owner, Assert.Single(drain.ActiveOwners));
        SoftwareLaunchProducerException groupDrainFailure =
            Assert.IsType<SoftwareLaunchProducerException>(
                Assert.Single(drain.Failures));
        Assert.NotSame(bindingFailure, groupDrainFailure);
        Assert.NotSame(observeFailure, groupDrainFailure);
        Assert.NotSame(closeDrainFailure, groupDrainFailure);
        Assert.NotSame(disposeDrainFailure, groupDrainFailure);
        AssertBadOwnerBindingAttempt(groupDrainFailure, badRecord, run,
            retained, initialBindingFailure);
        Assert.True(service.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? finalOwner));
        Assert.Same(owner, finalOwner);
        Assert.False(owner.IsReleased);
        Assert.Equal(0, run.WaitCalls);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);
    }

    [Fact]
    public async Task Service_dispose_does_not_stop_writers_or_release_active_owner()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord activeUnknown =
            Record(SoftwareLaunchLedgerState.Unknown) with
            {
                Revision = running.Revision + 1
            };
        var observationGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new FakeRun(running)
        {
            WaitGate = observationGate
        };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run, RetainedResource: retained)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        Assert.NotNull(started.Owner);
        AssertObservationObserving(service);
        observationGate.TrySetResult(activeUnknown);
        await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Unknown);

        SoftwareLaunchProducerException failure =
            await Assert.ThrowsAsync<SoftwareLaunchProducerException>(
            () => service.DisposeAsync().AsTask());

        Assert.Equal("software.launch.service.close_unknown", failure.Code);
        Assert.NotNull(failure.RetainedResource);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.False(run.WritersStopped);
        Assert.False(started.Owner!.IsReleased);
        Assert.True(service.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? retainedOwner));
        Assert.Same(started.Owner, retainedOwner);

        ISoftwareLaunchOwnerGroup group = Assert.IsAssignableFrom<
            ISoftwareLaunchOwnerGroup>(failure.RetainedResource);
        Assert.Same(started.Owner, Assert.Single(group.Owners));
        var terminalGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = terminalGate;
        terminalGate.TrySetResult(TerminalRecord() with
        {
            Revision = activeUnknown.Revision + 1
        });
        SoftwareLaunchServiceCloseObservation drained =
            await group.DrainAsync(TestContext.Current.CancellationToken);
        Assert.True(drained.AllOwnersReleased);
        Assert.Empty(drained.ActiveOwners);
        Assert.Empty(drained.Failures);
        Assert.True(started.Owner.IsReleased);
        Assert.False(service.TryGetRunOwner(LaunchId, out _));
    }

    [Fact]
    public async Task Close_releases_terminal_owner_and_seals_new_starts()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var observationGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new FakeRun(running)
        {
            WaitGate = observationGate
        };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run, RetainedResource: retained)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        Assert.NotNull(started.Owner);
        AssertObservationObserving(service);
        observationGate.TrySetResult(TerminalRecord());
        await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Completed);

        SoftwareLaunchServiceCloseObservation observation =
            await service.CloseAsync(TestContext.Current.CancellationToken);

        Assert.True(observation.AllOwnersReleased);
        Assert.Empty(observation.ActiveOwners);
        Assert.Empty(observation.Failures);
        Assert.True(started.Owner!.IsReleased);
        Assert.Equal(1, retained.DisposeCalls);
        Assert.Equal(1, run.DisposeCalls);
        Assert.False(service.TryGetRunOwner(LaunchId, out _));
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => service.StartAsync(Request(),
                TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(1, backend.Calls);
    }

    [Fact]
    public async Task Close_reports_join_failure_and_retains_same_active_owner()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var expected = new InvalidOperationException("join failed");
        var run = new FakeRun(running)
        {
            WaitFailure = expected
        };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        Assert.NotNull(started.Owner);
        SoftwareLaunchServiceObservation firstObservation =
            await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Faulted);
        Assert.Same(expected, firstObservation.Failure);
        Assert.Same(expected,
            Assert.Single(firstObservation.Failures!));
        SoftwareLaunchServiceResult repeated = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        Assert.Equal(SoftwareLaunchProducerStatus.Existing, repeated.Status);
        Assert.Same(started.Owner, repeated.Owner);
        Assert.Equal(1, run.WaitCalls);

        SoftwareLaunchServiceCloseObservation observation =
            await service.CloseAsync(TestContext.Current.CancellationToken);

        Assert.False(observation.AllOwnersReleased);
        Assert.Same(started.Owner, Assert.Single(observation.ActiveOwners));
        Assert.Same(expected, Assert.Single(observation.Failures));
        Assert.False(started.Owner!.IsReleased);
        Assert.True(service.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? retained));
        Assert.Same(started.Owner, retained);
        Assert.Equal(0, run.DisposeCalls);

        var retryRetained = new FakeRetainer
        {
            AcknowledgeDispose = true
        };
        var retryFailure = new SoftwareLaunchProducerException(
            "software.launch.owner_child_cleanup_unknown",
            SoftwareLaunchProducerStatus.Unknown,
            running,
            retainedResource: retryRetained);
        run.WaitFailure = retryFailure;
        SoftwareLaunchServiceObservation retryFaulted =
            await service.RetryObservationAsync(LaunchId,
                TestContext.Current.CancellationToken);
        Assert.Equal(SoftwareLaunchServiceObservationState.Faulted,
            retryFaulted.State);
        Assert.Same(retryFailure, retryFaulted.CurrentFailure);
        Assert.Same(expected, retryFaulted.PrimaryFailure);
        Assert.Equal(2, retryFaulted.FailureHistory.Count);
        Assert.Same(expected, retryFaulted.FailureHistory[0]);
        Assert.Same(retryFailure, retryFaulted.FailureHistory[1]);
        Assert.Same(retryFailure,
            Assert.Single(retryFaulted.CleanupFailures!));
        Assert.Equal(0, retryRetained.DisposeCalls);

        run.WaitFailure = null;
        var retryGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = retryGate;
        retryGate.TrySetResult(TerminalRecord());
        SoftwareLaunchServiceCloseObservation completed =
            await service.CloseAsync(
                TestContext.Current.CancellationToken);
        Assert.True(completed.AllOwnersReleased);
        Assert.Empty(completed.ActiveOwners);
        Assert.Empty(completed.Failures);
        Assert.True(started.Owner.IsReleased);
        Assert.Equal(1, run.DisposeCalls);
        Assert.Equal(1, retryRetained.DisposeCalls);
        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? recovered));
        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            recovered!.State);
        Assert.Null(recovered.CurrentFailure);
        Assert.Same(expected, recovered.PrimaryFailure);
        Assert.Equal(2, recovered.FailureHistory.Count);
        Assert.Same(expected, recovered.FailureHistory[0]);
        Assert.Same(retryFailure, recovered.FailureHistory[1]);
        Assert.Same(retryFailure,
            Assert.Single(recovered.CleanupFailures!));
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Close_after_observation_fault_records_completed_exit_and_history()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var firstFailure = new InvalidOperationException("first wait failed");
        var run = new FakeRun(running) { WaitFailure = firstFailure };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        SoftwareLaunchServiceObservation faulted =
            await WaitForObservationAsync(service,
                SoftwareLaunchServiceObservationState.Faulted);
        Assert.Same(firstFailure, faulted.Failure);

        run.WaitFailure = null;
        var exitGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = exitGate;
        exitGate.TrySetResult(TerminalRecord());

        SoftwareLaunchServiceCloseObservation closed =
            await service.CloseAsync(TestContext.Current.CancellationToken);

        Assert.True(closed.AllOwnersReleased);
        Assert.Empty(closed.ActiveOwners);
        Assert.Empty(closed.Failures);
        Assert.True(started.Owner!.IsReleased);
        Assert.Equal(1, run.DisposeCalls);
        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? recovered));
        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            recovered!.State);
        Assert.Null(recovered.CurrentFailure);
        Assert.Same(firstFailure, recovered.PrimaryFailure);
        Assert.Same(firstFailure,
            Assert.Single(recovered.FailureHistory));
        Assert.Empty(recovered.CleanupFailures!);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Wait_failures_stay_primary_until_real_cleanup_failure_is_recorded()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var firstWaitFailure =
            new InvalidOperationException("first observation wait failed");
        var secondWaitFailure =
            new InvalidOperationException("close wait failed");
        var childCloseFailure =
            new InvalidOperationException("child close failed");
        var run = new FakeRun(running)
        {
            WaitFailure = firstWaitFailure
        };
        var retained = new FakeRetainer
        {
            AcknowledgeDispose = true,
            DisposeFailureOnce = childCloseFailure
        };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run, RetainedResource: retained)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        SoftwareLaunchServiceObservation first =
            await WaitForObservationAsync(service,
                SoftwareLaunchServiceObservationState.Faulted);
        Assert.Same(firstWaitFailure, first.CurrentFailure);

        run.WaitFailure = secondWaitFailure;
        SoftwareLaunchServiceCloseObservation waitFailureClose =
            await service.CloseAsync(
                TestContext.Current.CancellationToken);
        Assert.False(waitFailureClose.AllOwnersReleased);
        Assert.Same(started.Owner,
            Assert.Single(waitFailureClose.ActiveOwners));
        Assert.Same(secondWaitFailure,
            Assert.Single(waitFailureClose.Failures,
                failure => ReferenceEquals(failure, secondWaitFailure)));

        run.WaitFailure = null;
        var terminalGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = terminalGate;
        terminalGate.TrySetResult(TerminalRecord());
        SoftwareLaunchServiceCloseObservation cleanupFailureClose =
            await service.CloseAsync(
                TestContext.Current.CancellationToken);
        Assert.False(cleanupFailureClose.AllOwnersReleased);
        SoftwareLaunchProducerException cleanupFailure =
            Assert.IsType<SoftwareLaunchProducerException>(
                Assert.Single(cleanupFailureClose.Failures,
                    failure => failure is SoftwareLaunchProducerException
                        { Code: "software.launch.owner_child_cleanup_unknown" }));
        Assert.True(ContainsException(cleanupFailure, childCloseFailure));
        Assert.False(started.Owner!.IsReleased);

        SoftwareLaunchServiceCloseObservation recovered =
            await service.CloseAsync(
                TestContext.Current.CancellationToken);
        Assert.True(recovered.AllOwnersReleased);
        Assert.Empty(recovered.ActiveOwners);
        Assert.Empty(recovered.Failures);
        Assert.True(started.Owner.IsReleased);
        Assert.Equal(1, run.DisposeCalls);
        Assert.Equal(2, retained.DisposeCalls);

        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? observation));
        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            observation!.State);
        Assert.Null(observation.CurrentFailure);
        Assert.Same(firstWaitFailure, observation.PrimaryFailure);
        Assert.Equal(3, observation.FailureHistory.Count);
        Assert.Same(firstWaitFailure, observation.FailureHistory[0]);
        Assert.Same(secondWaitFailure, observation.FailureHistory[1]);
        Assert.Same(cleanupFailure, observation.FailureHistory[2]);
        Assert.Same(cleanupFailure,
            Assert.Single(observation.CleanupFailures!));
        Assert.True(ContainsException(cleanupFailure, childCloseFailure));
        await service.DisposeAsync();
    }

    [Fact]
    public async Task External_owner_release_reconciles_observation_and_retry()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord terminal = TerminalRecord();
        var firstFailure = new InvalidOperationException("external wait failed");
        var run = new FakeRun(running) { WaitFailure = firstFailure };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        _ = await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Faulted);

        run.WaitFailure = null;
        var exitGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = exitGate;
        exitGate.TrySetResult(terminal);
        SoftwareLaunchLedgerRecord externallyCompleted =
            await started.Owner!.WaitForExitAsync(
                TestContext.Current.CancellationToken);
        Assert.Same(terminal, externallyCompleted);
        Assert.True(started.Owner.IsReleased);

        SoftwareLaunchServiceObservation final =
            await service.RetryObservationAsync(LaunchId,
                TestContext.Current.CancellationToken);
        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            final.State);
        Assert.Same(terminal, final.Record);
        Assert.Null(final.CurrentFailure);
        Assert.Same(firstFailure, final.PrimaryFailure);
        Assert.Same(firstFailure, Assert.Single(final.FailureHistory));

        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? repeated));
        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            repeated!.State);
        Assert.Same(terminal, repeated.Record);
        Assert.Same(firstFailure, Assert.Single(repeated.FailureHistory));
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Late_observation_failure_cannot_overwrite_external_release()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord terminal = TerminalRecord();
        var firstGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFailure =
            new InvalidOperationException("late observation failure");
        var run = new FakeRun(running) { WaitGate = firstGate };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run)
        };
        var service = new SoftwareLaunchService(backend);
        using var observationContext = new ManualSynchronizationContext();
        SynchronizationContext? priorContext =
            SynchronizationContext.Current;
        ValueTask<SoftwareLaunchServiceResult> starting;
        try
        {
            SynchronizationContext.SetSynchronizationContext(
                observationContext);
            starting = service.StartAsync(
                Request(), TestContext.Current.CancellationToken);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(priorContext);
        }
        SoftwareLaunchServiceResult started = await starting;

        var exitGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = exitGate;
        exitGate.TrySetResult(terminal);
        Task<SoftwareLaunchLedgerRecord> externalRelease =
            started.Owner!.WaitForExitAsync(
                TestContext.Current.CancellationToken);
        Assert.False(externalRelease.IsCompleted);

        firstGate.SetException(firstFailure);
        // Complete the FakeRun wait.
        await observationContext.RunNextAsync(
            TestContext.Current.CancellationToken);
        // Propagate that failure through the owner and release its serial.
        await observationContext.RunNextAsync(
            TestContext.Current.CancellationToken);
        await externalRelease.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        // The external release is now final; run the held late observation catch.
        await observationContext.RunNextAsync(
            TestContext.Current.CancellationToken);

        SoftwareLaunchServiceCloseObservation completed =
            await service.CloseAsync(
                TestContext.Current.CancellationToken);

        Assert.True(completed.AllOwnersReleased);
        Assert.Empty(completed.ActiveOwners);
        Assert.Empty(completed.Failures);
        Assert.True(started.Owner.IsReleased);
        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? observation));
        SoftwareLaunchServiceObservation confirmed =
            Assert.IsType<SoftwareLaunchServiceObservation>(observation);
        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            confirmed.State);
        Assert.Same(terminal, confirmed.Record);
        Assert.Null(confirmed.CurrentFailure);
        Assert.Same(firstFailure, confirmed.PrimaryFailure);
        Assert.Same(firstFailure,
            Assert.Single(confirmed.FailureHistory));
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Late_unknown_success_cannot_overwrite_external_release()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord unknown =
            Record(SoftwareLaunchLedgerState.Unknown) with
            {
                Revision = running.Revision + 1,
                UpdatedAtUtc = running.UpdatedAtUtc.AddSeconds(1)
            };
        SoftwareLaunchLedgerRecord terminal =
            Record(SoftwareLaunchLedgerState.Exited) with
            {
                Revision = unknown.Revision + 1,
                UpdatedAtUtc = unknown.UpdatedAtUtc.AddSeconds(1)
            };
        var firstGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new FakeRun(running) { WaitGate = firstGate };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run)
        };
        var service = new SoftwareLaunchService(backend);
        using var observationContext = new ManualSynchronizationContext();
        SynchronizationContext? priorContext =
            SynchronizationContext.Current;
        ValueTask<SoftwareLaunchServiceResult> starting;
        try
        {
            SynchronizationContext.SetSynchronizationContext(
                observationContext);
            starting = service.StartAsync(
                Request(), TestContext.Current.CancellationToken);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(priorContext);
        }
        SoftwareLaunchServiceResult started = await starting;

        var exitGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = exitGate;
        exitGate.TrySetResult(terminal);
        Task<SoftwareLaunchLedgerRecord> externalRelease =
            started.Owner!.WaitForExitAsync(
                TestContext.Current.CancellationToken);
        Assert.False(externalRelease.IsCompleted);

        firstGate.TrySetResult(unknown);
        // Complete the FakeRun wait with the stale nonterminal receipt.
        await observationContext.RunNextAsync(
            TestContext.Current.CancellationToken);
        // Propagate the receipt through the owner and release its serial.
        await observationContext.RunNextAsync(
            TestContext.Current.CancellationToken);
        await externalRelease.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        // The external release is now final; commit the held stale Unknown receipt.
        await observationContext.RunNextAsync(
            TestContext.Current.CancellationToken);

        SoftwareLaunchServiceCloseObservation completed =
            await service.CloseAsync(
                TestContext.Current.CancellationToken);

        Assert.True(completed.AllOwnersReleased);
        Assert.Empty(completed.ActiveOwners);
        Assert.Empty(completed.Failures);
        Assert.True(started.Owner.IsReleased);
        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? observation));
        SoftwareLaunchServiceObservation confirmed =
            Assert.IsType<SoftwareLaunchServiceObservation>(observation);
        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            confirmed.State);
        Assert.Same(terminal, confirmed.Record);
        Assert.Null(confirmed.CurrentFailure);
        Assert.Null(confirmed.PrimaryFailure);
        Assert.Empty(confirmed.FailureHistory);
        Assert.Empty(confirmed.CleanupFailures!);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Mixed_aggregate_preserves_primary_cleanup_and_hierarchy()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var waitFailure =
            new InvalidOperationException("wait failure");
        var cleanupFailure = new SoftwareLaunchProducerException(
            "software.launch.owner_child_cleanup_unknown",
            SoftwareLaunchProducerStatus.Unknown);
        var mixed = new AggregateException(waitFailure, cleanupFailure);
        var run = new FakeRun(running) { WaitFailure = mixed };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        SoftwareLaunchServiceObservation faulted =
            await WaitForObservationAsync(service,
                SoftwareLaunchServiceObservationState.Faulted);

        Assert.Same(mixed, faulted.CurrentFailure);
        Assert.Same(waitFailure, faulted.PrimaryFailure);
        Assert.Same(cleanupFailure,
            Assert.Single(faulted.CleanupFailures!));
        Assert.Same(mixed, Assert.Single(faulted.FailureHistory));
        Assert.Same(waitFailure, mixed.InnerExceptions[0]);
        Assert.Same(cleanupFailure, mixed.InnerExceptions[1]);

        run.WaitFailure = null;
        var exitGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = exitGate;
        exitGate.TrySetResult(TerminalRecord());
        SoftwareLaunchServiceCloseObservation recovered =
            await service.CloseAsync(
                TestContext.Current.CancellationToken);

        Assert.True(recovered.AllOwnersReleased);
        Assert.Empty(recovered.Failures);
        Assert.True(started.Owner!.IsReleased);
        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? final));
        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            final!.State);
        Assert.Null(final.CurrentFailure);
        Assert.Same(waitFailure, final.PrimaryFailure);
        Assert.Same(cleanupFailure,
            Assert.Single(final.CleanupFailures!));
        Assert.Same(mixed, Assert.Single(final.FailureHistory));
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Unknown_observation_retry_uses_same_owner_and_cleanup()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        SoftwareLaunchLedgerRecord unknown =
            Record(SoftwareLaunchLedgerState.Unknown) with
            {
                Revision = running.Revision + 1
            };
        SoftwareLaunchLedgerRecord terminal =
            Record(SoftwareLaunchLedgerState.Exited) with
            {
                Revision = unknown.Revision + 1
            };
        var firstGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new FakeRun(running) { WaitGate = firstGate };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run, RetainedResource: retained)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);

        firstGate.TrySetResult(unknown);
        await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Unknown);
        Assert.True(service.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? originalOwner));
        Assert.Same(started.Owner, originalOwner);
        Assert.False(originalOwner!.IsReleased);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);

        var retryGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        run.WaitGate = retryGate;
        ValueTask<SoftwareLaunchServiceObservation> retry =
            service.RetryObservationAsync(LaunchId,
                TestContext.Current.CancellationToken);
        retryGate.TrySetResult(terminal);
        SoftwareLaunchServiceObservation completed = await retry;

        Assert.Equal(SoftwareLaunchServiceObservationState.Completed,
            completed.State);
        Assert.Same(terminal, completed.Record);
        Assert.True(originalOwner.IsReleased);
        Assert.Equal(1, run.DisposeCalls);
        Assert.Equal(1, retained.DisposeCalls);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task Close_cancellation_seals_starts_and_preserves_same_owner()
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        var observationGate =
            new TaskCompletionSource<SoftwareLaunchLedgerRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new FakeRun(running) { WaitGate = observationGate };
        var retained = new FakeRetainer { AcknowledgeDispose = true };
        var backend = new FakeBackend
        {
            Result = new(SoftwareLaunchProducerStatus.Started, LaunchId,
                running, run, RetainedResource: retained)
        };
        var service = new SoftwareLaunchService(backend);
        SoftwareLaunchServiceResult started = await service.StartAsync(
            Request(), TestContext.Current.CancellationToken);
        AssertObservationObserving(service);
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(20));

        SoftwareLaunchServiceCloseObservation canceled =
            await service.CloseAsync(cancellation.Token);

        Assert.False(canceled.AllOwnersReleased);
        Assert.Same(started.Owner, Assert.Single(canceled.ActiveOwners));
        Assert.NotEmpty(canceled.Failures);
        Assert.Equal(0, run.DisposeCalls);
        Assert.Equal(0, retained.DisposeCalls);
        Assert.True(service.TryGetRunOwner(LaunchId,
            out SoftwareLaunchRunOwner? retainedOwner));
        Assert.Same(started.Owner, retainedOwner);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => service.StartAsync(
                Request() with { LaunchId =
                    Guid.Parse("10000000-0000-0000-0000-000000000099") },
                TestContext.Current.CancellationToken).AsTask());

        observationGate.TrySetResult(TerminalRecord());
        await WaitForObservationAsync(service,
            SoftwareLaunchServiceObservationState.Completed);
        Assert.True(started.Owner!.IsReleased);
        await service.DisposeAsync();
    }

    private static async Task StartAndDropResultAsync(
        ISoftwareLaunchService service,
        SoftwareLaunchServiceRequest request,
        CancellationToken cancellationToken)
    {
        _ = await service.StartAsync(request, cancellationToken);
    }

    private static void AssertObservationObserving(
        ISoftwareLaunchService service)
    {
        Assert.True(service.TryGetObservationStatus(LaunchId,
            out SoftwareLaunchServiceObservation? observation));
        Assert.Equal(SoftwareLaunchServiceObservationState.Observing,
            observation!.State);
    }

    private static void AssertBadOwnerBindingAttempt(
        SoftwareLaunchProducerException failure,
        SoftwareLaunchLedgerRecord expectedRecord,
        FakeRun run,
        FakeRetainer retained,
        Exception bindingFailure)
    {
        Assert.Equal("software.launch.owner_initial_binding_unknown",
            failure.Code);
        Assert.Equal(SoftwareLaunchProducerStatus.Unknown, failure.Status);
        Assert.Same(expectedRecord, failure.Record);
        Assert.Same(run, failure.Run);
        Assert.Same(retained, failure.RetainedResource);
        Assert.Same(bindingFailure, failure.InnerException);
    }

    private static bool ContainsException(
        Exception? exception,
        Exception expected)
    {
        var pending = new Stack<Exception>();
        var seen = new HashSet<Exception>(
            ReferenceEqualityComparer.Instance);
        if (exception is not null)
            pending.Push(exception);
        while (pending.Count != 0)
        {
            Exception current = pending.Pop();
            if (!seen.Add(current))
                continue;
            if (ReferenceEquals(current, expected))
                return true;
            if (current is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions)
                    pending.Push(inner);
            }
            else if (current.InnerException is not null)
            {
                pending.Push(current.InnerException);
            }
        }
        return false;
    }

    private static async Task WaitForObservationStartAsync(
        ISoftwareLaunchService service,
        FakeRun run)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            if (service.TryGetObservationStatus(LaunchId,
                    out SoftwareLaunchServiceObservation? observation)
                && observation is not null
                && observation.State
                    == SoftwareLaunchServiceObservationState.Observing
                && run.WaitCalls == 1)
                return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Fail("Observation did not register and enter run.Wait.");
    }

    private static async Task<SoftwareLaunchServiceObservation>
        WaitForObservationAsync(
            ISoftwareLaunchService service,
            SoftwareLaunchServiceObservationState expected)
    {
        SoftwareLaunchServiceObservation? observation = null;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            if (service.TryGetObservationStatus(LaunchId,
                    out observation)
                && observation is not null
                && observation.State == expected)
                return observation;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"Observation did not reach {expected}.");
        return observation!;
    }

    private static SoftwareLaunchProducerResult StartedResult(
        out FakeRun run,
        out TaskCompletionSource<SoftwareLaunchLedgerRecord> observationGate)
    {
        SoftwareLaunchLedgerRecord running = Record(
            SoftwareLaunchLedgerState.Running);
        observationGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        run = new FakeRun(running) { WaitGate = observationGate };
        return new(SoftwareLaunchProducerStatus.Started, LaunchId,
            running, run);
    }

    private static SoftwareLaunchServiceRequest Request() =>
        new(LaunchId, AssetId, 7, 11, 0);

    private static SoftwareLaunchLedgerIntent Intent() => new(
        LaunchId,
        AssetId,
        AssetId,
        ImportOperationId,
        PublicationId,
        0,
        7,
        11,
        new string('C', 64),
        new string('A', 64),
        PayloadPath,
        new string('B', 64),
        3,
        PayloadPath + "/bin/app.exe",
        1,
        new string('F', 64));

    private static SoftwareLaunchLedgerRecord Record(
        SoftwareLaunchLedgerState state)
    {
        SoftwareLaunchLedgerIntent intent = Intent();
        return state switch
        {
            SoftwareLaunchLedgerState.Starting =>
                new(intent, 0, state, RecordedAt),
            SoftwareLaunchLedgerState.Unknown =>
                new(intent, 1, state, RecordedAt.AddSeconds(1),
                    "software.launch.fixture_unknown"),
            SoftwareLaunchLedgerState.Exited =>
                new(intent, 2, state, RecordedAt.AddSeconds(2),
                    TreeExitEvidence: new(
                        Guid.Parse("40000000-0000-0000-0000-000000000004"),
                        LaunchId,
                        intent.ConfigFingerprint)),
            _ => new(intent, 1, state, RecordedAt.AddSeconds(1))
        };
    }

    private static SoftwareLaunchLedgerRecord TerminalRecord() =>
        Record(SoftwareLaunchLedgerState.Exited);

    private sealed class FakeBackend : ISoftwareLaunchServiceBackend
    {
        public int Calls { get; private set; }
        public List<SoftwareLaunchProducerRequest> Requests { get; } = [];
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Gate { get; set; }
        public Action? BeforeReturn { get; set; }
        public Exception? ExceptionToThrow { get; set; }
        public SoftwareLaunchProducerResult? Result { get; set; }

        public async ValueTask<SoftwareLaunchProducerResult> StartAsync(
            SoftwareLaunchProducerRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            Requests.Add(request);
            Entered.TrySetResult();
            if (Gate is not null)
                await Gate.Task.WaitAsync(cancellationToken);
            BeforeReturn?.Invoke();
            if (ExceptionToThrow is not null)
                throw ExceptionToThrow;
            return Result ?? throw new InvalidOperationException(
                "missing fixture result");
        }
    }

    private sealed class FakeRun(SoftwareLaunchLedgerRecord current)
        : ISoftwareLaunchRun
    {
        public Guid LaunchId { get; set; } = current.Intent.LaunchId;
        public SoftwareLaunchLedgerRecord Current { get; set; } = current;
        public SoftwareLaunchProcessMetadata? ProcessMetadataBinding
        {
            get;
            set;
        } = current.ProcessMetadata;
        public SoftwareLaunchLedgerRecord WaitResult { get; set; } = current;
        public Exception? WaitFailure { get; set; }
        public TaskCompletionSource<SoftwareLaunchLedgerRecord>? WaitGate
        {
            get;
            set;
        }
        public Exception? DisposeFailure { get; set; }
        public int WaitCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public bool WritersStopped { get; set; }
        public bool Disposed { get; private set; }

        public async Task<SoftwareLaunchLedgerRecord> WaitForExitAsync(
            CancellationToken cancellationToken)
        {
            WaitCalls++;
            if (WaitFailure is not null)
                throw WaitFailure;
            if (WaitGate is not null)
            {
                Current = await WaitGate.Task.WaitAsync(cancellationToken);
                return Current;
            }
            Current = WaitResult;
            return WaitResult;
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            if (DisposeFailure is not null)
                throw DisposeFailure;
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRetainer :
        IAsyncDisposable,
        ISoftwarePublicationCloseAcknowledgement
    {
        public bool AcknowledgeDispose { get; set; }
        public Exception? DisposeFailureOnce { get; set; }
        public int DisposeCalls { get; private set; }
        public bool SoftwarePublicationCloseConfirmed { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            if (DisposeFailureOnce is not null)
            {
                Exception failure = DisposeFailureOnce;
                DisposeFailureOnce = null;
                throw failure;
            }
            if (AcknowledgeDispose)
                SoftwarePublicationCloseConfirmed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ManualSynchronizationContext
        : SynchronizationContext, IDisposable
    {
        private readonly ConcurrentQueue<(
            SendOrPostCallback Callback,
            object? State)> pending = new();
        private readonly SemaphoreSlim posted = new(0);

        public override void Post(SendOrPostCallback d, object? state)
        {
            pending.Enqueue((d, state));
            posted.Release();
        }

        public async Task RunNextAsync(CancellationToken cancellationToken)
        {
            bool signaled = await posted.WaitAsync(
                TimeSpan.FromSeconds(2), cancellationToken);
            if (!signaled)
                throw new TimeoutException(
                    "manual synchronization callback was not posted");
            if (!pending.TryDequeue(out var work))
                throw new InvalidOperationException(
                    "manual synchronization callback signal had no callback");
            SynchronizationContext? prior =
                SynchronizationContext.Current;
            try
            {
                // A different context prevents the next continuation from inlining.
                SynchronizationContext.SetSynchronizationContext(null);
                work.Callback(work.State);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prior);
            }
        }

        public void Dispose() => posted.Dispose();
    }
}
