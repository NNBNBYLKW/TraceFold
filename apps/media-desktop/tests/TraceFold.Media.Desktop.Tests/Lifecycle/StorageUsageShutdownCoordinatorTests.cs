using Microsoft.Extensions.Logging.Abstractions;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class StorageUsageShutdownCoordinatorTests
{
    [Fact]
    public async Task Shutdown_waits_for_storage_refresh_before_existing_drains()
    {
        var sequence = new List<string>();
        var storage = new DeferredStorageUsagePageShutdown(sequence);
        AppShutdownCoordinator coordinator =
            CreateCoordinator(sequence, storage);

        Task<bool> stop = coordinator.StopAsync(CancellationToken.None);
        await storage.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.False(stop.IsCompleted);
        Assert.Equal(["ui-close", "storage-close-start"], sequence);

        storage.Release.TrySetResult(null);
        Assert.True(await stop.WaitAsync(
            TestContext.Current.CancellationToken));

        Assert.True(
            sequence.IndexOf("storage-close-end")
            < sequence.IndexOf("flush"));
        Assert.True(
            sequence.IndexOf("storage-close-end")
            < sequence.IndexOf("drain"));
        Assert.True(
            sequence.IndexOf("storage-close-end")
            < sequence.IndexOf("host-stop"));
    }

    [Fact]
    public async Task Storage_cancel_callback_failure_is_recorded_and_drains_continue()
    {
        var sequence = new List<string>();
        var storage = new SequencedStorageUsagePageShutdown(
            sequence,
            new AggregateException(
                new InvalidOperationException(
                    "storage cancel callback failed")),
            null);
        AppShutdownCoordinator coordinator =
            CreateCoordinator(sequence, storage);

        Assert.False(await coordinator.StopAsync(CancellationToken.None));
        Assert.Contains(
            coordinator.Failures,
            failure => failure.Code
                == "desktop.shutdown.storage_usage_cancel_failed");
        Assert.Contains("flush", sequence);
        Assert.Contains("drain", sequence);
        Assert.DoesNotContain("host-stop", sequence);
        Assert.Equal(1, storage.CallCount);

        Assert.True(await coordinator.StopAsync(CancellationToken.None));
        Assert.Equal(2, storage.CallCount);
        Assert.Equal(1, sequence.Count(item => item == "host-stop"));
        Assert.Contains(
            coordinator.Failures,
            failure => failure.Code
                == "desktop.shutdown.storage_usage_cancel_failed");
    }

    private static AppShutdownCoordinator CreateCoordinator(
        List<string> sequence,
        IStorageUsagePageShutdown storage) =>
        new(
            new RecordingEditorRegistry(sequence),
            new RecordingMediaOperationCoordinator(sequence),
            new RecordingUiWriteGate(sequence),
            new NoopComicReaderShutdown(),
            new RecordingHostStopper(sequence),
            NullLogger<AppShutdownCoordinator>.Instance,
            SoftwareLaunchTestAdmission.Empty(),
            storageUsagePage: storage);

    private sealed class DeferredStorageUsagePageShutdown(
        List<string> sequence) : IStorageUsagePageShutdown
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<Exception?> Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<Exception?> CloseForShutdownAsync()
        {
            sequence.Add("storage-close-start");
            Started.TrySetResult();
            Exception? failure = await Release.Task;
            sequence.Add("storage-close-end");
            return failure;
        }
    }

    private sealed class SequencedStorageUsagePageShutdown(
        List<string> sequence,
        params Exception?[] outcomes) : IStorageUsagePageShutdown
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public Task<Exception?> CloseForShutdownAsync()
        {
            int call = Interlocked.Increment(ref _callCount) - 1;
            sequence.Add("storage-close-start");
            Exception? outcome = call < outcomes.Length
                ? outcomes[call]
                : null;
            sequence.Add("storage-close-end");
            return Task.FromResult(outcome);
        }
    }

    private sealed class RecordingEditorRegistry(List<string> sequence)
        : IMetadataEditorRegistry
    {
        public void Register(IMetadataEditorFlushable editor) =>
            _ = editor;

        public Task FlushAllAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("flush");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingMediaOperationCoordinator(
        List<string> sequence)
        : IMediaOperationCoordinator, IMediaOperationDrainObserver
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task StopAcceptingAndDrainAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("drain");
            return Task.CompletedTask;
        }

        public MediaOperationDrainObservation StopAccepting() =>
            new(
                Revision: 1,
                Accepting: false,
                ActiveLeaseCount: 0,
                CancelRequested: true,
                Drained: true,
                CancellationCallbackFailure: null,
                WaitCancellationFailure: null);

        public Task<MediaOperationDrainObservation> DrainObservedAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("drain");
            return Task.FromResult(Observe());
        }

        public MediaOperationDrainObservation Observe() =>
            new(
                Revision: 1,
                Accepting: false,
                ActiveLeaseCount: 0,
                CancelRequested: true,
                Drained: true,
                CancellationCallbackFailure: null,
                WaitCancellationFailure: null);
    }

    private sealed class RecordingUiWriteGate(List<string> sequence)
        : IUiWriteGate
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void StopAccepting() => sequence.Add("ui-close");
    }

    private sealed class NoopComicReaderShutdown : IComicReaderShutdown
    {
        public Task<bool> CloseForShutdownAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingHostStopper(List<string> sequence)
        : IDesktopHostStopper
    {
        public Task StopAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("host-stop");
            return Task.CompletedTask;
        }
    }
}
