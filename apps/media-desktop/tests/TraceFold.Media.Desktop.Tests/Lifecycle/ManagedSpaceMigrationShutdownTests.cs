using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class ManagedSpaceMigrationShutdownTests
{
    [Fact]
    public async Task Shutdown_waits_past_initial_budget_for_the_same_media_join()
    {
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var stopper = new RecordingHostStopper();
        var operations = new MediaOperationCoordinator();
        await using IMediaOperationLease lease =
            operations.Begin(TestContext.Current.CancellationToken);
        var coordinator = CreateCoordinator(
            operations,
            new RecordingUiWriteGate(),
            stopper,
            logger,
            TimeSpan.FromMilliseconds(20));

        Task<bool> stopping = coordinator.StopAsync(
            TestContext.Current.CancellationToken);
        await Task.Delay(
            TimeSpan.FromMilliseconds(60),
            TestContext.Current.CancellationToken);

        Assert.False(stopping.IsCompleted);
        Assert.Equal(0, stopper.CallCount);
        Assert.Contains(
            logger.Events,
            item => item.Contains(
                "MediaOperationDrainTimedOut",
                StringComparison.Ordinal));

        await lease.DisposeAsync();
        Assert.True(await stopping);
        Assert.Equal(1, stopper.CallCount);
    }

    [Fact]
    public async Task Cancellation_failure_is_retained_while_active_join_finishes()
    {
        var logger = new RecordingLogger<AppShutdownCoordinator>();
        var stopper = new RecordingHostStopper();
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new CallbackFailureCoordinator(release.Task);
        var coordinator = CreateCoordinator(
            operations,
            new RecordingUiWriteGate(),
            stopper,
            logger,
            TimeSpan.FromSeconds(1));

        Task<bool> stopping = coordinator.StopAsync(
            TestContext.Current.CancellationToken);
        await Task.Delay(
            TimeSpan.FromMilliseconds(50),
            TestContext.Current.CancellationToken);

        Assert.False(stopping.IsCompleted);
        Assert.Equal(0, stopper.CallCount);

        release.TrySetResult();
        Assert.False(await stopping);
        Assert.Equal(0, stopper.CallCount);
        Assert.Contains(
            coordinator.Failures,
            failure => failure.Code
                == "desktop.shutdown.media_cancel_failed");
        Assert.Contains(
            logger.Events,
            item => item.Contains(
                "MediaOperationDrainCancellationFailed",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task Maintenance_drain_needs_a_real_media_join_before_confirmation()
    {
        var operations = new MediaOperationCoordinator();
        var uiWrites = new UiWriteGate(operations);
        await using IMediaOperationLease lease =
            operations.Begin(TestContext.Current.CancellationToken);
        var coordinator = CreateCoordinator(
            operations,
            uiWrites,
            new RecordingHostStopper(),
            new RecordingLogger<AppShutdownCoordinator>());
        SpaceId spaceId = new(Guid.NewGuid());
        var source = new RootClaimLeaseReference(
            Guid.NewGuid(),
            Guid.NewGuid(),
            spaceId,
            new RootIdentity(
                1,
                "0123456789ABCDEF0123456789ABCDEF"));

        Task<ManagedSpaceMigrationQuiescence> draining =
            coordinator.DrainSourceForMaintenanceAsync(
                source,
                TestContext.Current.CancellationToken);
        await Task.Delay(
            TimeSpan.FromMilliseconds(20),
            TestContext.Current.CancellationToken);

        Assert.False(draining.IsCompleted);
        await lease.DisposeAsync();
        ManagedSpaceMigrationQuiescence quiescence =
            await draining.WaitAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(source, quiescence.SourceLease);
        Assert.Equal(
            ManagedSpaceMigrationQuiescenceState.Confirmed,
            quiescence.State);
        Assert.Empty(quiescence.UnconfirmedResources);
    }

    private static AppShutdownCoordinator CreateCoordinator(
        IMediaOperationCoordinator operations,
        IUiWriteGate uiWrites,
        RecordingHostStopper stopper,
        ILogger<AppShutdownCoordinator> logger,
        TimeSpan? timeout = null) =>
        new(
            new RecordingEditorRegistry(),
            operations,
            uiWrites,
            new RecordingComicReaderShutdown(),
            stopper,
            logger,
            SoftwareLaunchTestAdmission.Empty(),
            timeout);

    private sealed class RecordingEditorRegistry : IMetadataEditorRegistry
    {
        public void Register(IMetadataEditorFlushable editor) => _ = editor;

        public Task FlushAllAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingComicReaderShutdown
        : IComicReaderShutdown
    {
        public Task<bool> CloseForShutdownAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingUiWriteGate : IUiWriteGate
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void StopAccepting()
        {
        }
    }

    private sealed class RecordingHostStopper : IDesktopHostStopper
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public Task StopAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _callCount);
            return Task.CompletedTask;
        }
    }

    private sealed class CallbackFailureCoordinator(Task release)
        : IMediaOperationCoordinator, IMediaOperationDrainObserver
    {
        private bool _accepting = true;

        public IMediaOperationLease Begin(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task StopAcceptingAndDrainAsync(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public MediaOperationDrainObservation StopAccepting()
        {
            _accepting = false;
            return Observe();
        }

        public async Task<MediaOperationDrainObservation> DrainObservedAsync(
            CancellationToken cancellationToken)
        {
            await release.WaitAsync(cancellationToken);
            return Observe();
        }

        public MediaOperationDrainObservation Observe() =>
            new(
                Revision: release.IsCompleted ? 2 : 1,
                Accepting: _accepting,
                ActiveLeaseCount: release.IsCompleted ? 0 : 1,
                CancelRequested: !_accepting,
                Drained: !_accepting && release.IsCompleted,
                CancellationCallbackFailure:
                    new InvalidOperationException(
                        "cancel callback failed"),
                WaitCancellationFailure: null);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Events.Add(formatter(state, exception));
        }
    }
}
