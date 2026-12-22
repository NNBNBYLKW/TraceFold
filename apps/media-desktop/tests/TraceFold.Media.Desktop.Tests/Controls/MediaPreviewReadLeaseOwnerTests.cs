using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Controls;

public sealed class MediaPreviewReadLeaseOwnerTests
{
    [Fact]
    public async Task Applied_owner_survives_hanging_and_failed_close_then_retries_same_lease()
    {
        var owner = new MediaPreviewReadLeaseOwner();
        var lease = new RecordingPreviewReadLease();
        owner.SetApplied(lease);
        var closeStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var closeCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Task release = owner.ReleaseAppliedAsync(
            lease,
            async () =>
            {
                closeStarted.TrySetResult();
                await closeCompletion.Task;
            });
        await closeStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Same(lease, owner.Applied);
        Assert.Equal(0, lease.DisposeAttempts);

        closeCompletion.SetException(
            new IOException("simulated native close failure"));
        await Assert.ThrowsAsync<IOException>(() => release);

        Assert.Same(lease, owner.Applied);
        Assert.Equal(0, lease.DisposeAttempts);

        await owner.ReleaseAppliedAsync(
            lease,
            () => Task.CompletedTask);

        Assert.Null(owner.Applied);
        Assert.Equal(1, lease.DisposeAttempts);
    }

    [Fact]
    public async Task Retired_unapplied_lease_retries_without_touching_current_binding()
    {
        var owner = new MediaPreviewReadLeaseOwner();
        var retired = new RecordingPreviewReadLease
        {
            FailuresRemaining = 1
        };
        var current = new RecordingPreviewReadLease();
        owner.SetApplied(current);

        await Assert.ThrowsAsync<IOException>(
            () => owner.RetireUnappliedAsync(retired));

        Assert.Equal(1, retired.DisposeAttempts);
        Assert.Equal(0, current.DisposeAttempts);
        Assert.Equal(1, owner.RetiredCount);
        Assert.Same(current, owner.Applied);

        await owner.RetryRetiredAsync();

        Assert.Equal(2, retired.DisposeAttempts);
        Assert.Equal(0, current.DisposeAttempts);
        Assert.Equal(0, owner.RetiredCount);
        Assert.Same(current, owner.Applied);
    }

    [Fact]
    public async Task Tracked_lease_cancellation_releases_owner_and_finishes_media_drain()
    {
        var operations = new MediaOperationCoordinator();
        var assetId = Guid.NewGuid();
        var readUse = new RecordingReadUse(assetId);
        var lease = new TrackedMediaPreviewResolver.PreviewReadLease(
            new PreviewDescriptor(
                MediaKind.Image,
                @"T:\fixture\preview.png",
                Exists: true,
                assetId,
                "fixture/preview.png"),
            readUse,
            operations.Begin(CancellationToken.None));
        var owner = new MediaPreviewReadLeaseOwner();
        var cancellation = new MediaPreviewLeaseCancellation();
        owner.SetApplied(lease);
        int presentationCloseAttempts = 0;
        var stopRequested = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        cancellation.Bind(
            lease.CancellationToken,
            () => stopRequested.TrySetResult());

        MediaOperationDrainObservation observation =
            operations.StopAccepting();
        await stopRequested.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        await owner.ReleaseAppliedAsync(
                lease,
                () =>
                {
                    presentationCloseAttempts++;
                    cancellation.Clear();
                    return Task.CompletedTask;
                });
        observation = await operations.DrainObservedAsync(
            TestContext.Current.CancellationToken);

        Assert.Null(owner.Applied);
        Assert.Equal(1, presentationCloseAttempts);
        Assert.Equal(1, readUse.DisposeAttempts);
        Assert.True(observation.CleanlyDrained);
        Assert.Equal(0, observation.ActiveLeaseCount);
    }

    [Fact]
    public async Task Tracked_lease_close_failure_remains_retryable_before_media_drain()
    {
        var operations = new MediaOperationCoordinator();
        var assetId = Guid.NewGuid();
        var readUse = new RecordingReadUse(assetId);
        var lease = new TrackedMediaPreviewResolver.PreviewReadLease(
            new PreviewDescriptor(
                MediaKind.Image,
                @"T:\fixture\preview.png",
                Exists: true,
                assetId,
                "fixture/preview.png"),
            readUse,
            operations.Begin(CancellationToken.None));
        var owner = new MediaPreviewReadLeaseOwner();
        var cancellation = new MediaPreviewLeaseCancellation();
        owner.SetApplied(lease);
        cancellation.Bind(lease.CancellationToken, () => { });
        operations.StopAccepting();

        await Assert.ThrowsAsync<IOException>(
            () => owner.ReleaseAppliedAsync(
                lease,
                () => Task.FromException(
                    new IOException("simulated presentation close failure"))));

        Assert.Same(lease, owner.Applied);
        Assert.Equal(0, readUse.DisposeAttempts);
        Assert.Equal(1, operations.Observe().ActiveLeaseCount);

        await owner.ReleaseAppliedAsync(
            lease,
            () =>
            {
                cancellation.Clear();
                return Task.CompletedTask;
            });
        MediaOperationDrainObservation observation =
            await operations.DrainObservedAsync(
                TestContext.Current.CancellationToken);

        Assert.Null(owner.Applied);
        Assert.Equal(1, readUse.DisposeAttempts);
        Assert.True(observation.CleanlyDrained);
    }

    [Fact]
    public async Task Cancelled_unapplied_tracked_lease_can_retire_without_retaining_drain()
    {
        var operations = new MediaOperationCoordinator();
        var assetId = Guid.NewGuid();
        var readUse = new RecordingReadUse(assetId);
        var lease = new TrackedMediaPreviewResolver.PreviewReadLease(
            new PreviewDescriptor(
                MediaKind.Image,
                @"T:\fixture\preview.png",
                Exists: true,
                assetId,
                "fixture/preview.png"),
            readUse,
            operations.Begin(CancellationToken.None));
        var owner = new MediaPreviewReadLeaseOwner();
        var cancellation = new MediaPreviewLeaseCancellation();
        var stopRequested = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        cancellation.Bind(
            lease.CancellationToken,
            () => stopRequested.TrySetResult());

        operations.StopAccepting();
        await stopRequested.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await owner.RetireUnappliedAsync(lease);
        cancellation.Clear();
        MediaOperationDrainObservation observation =
            await operations.DrainObservedAsync(
                TestContext.Current.CancellationToken);

        Assert.Null(owner.Applied);
        Assert.Equal(1, readUse.DisposeAttempts);
        Assert.True(observation.CleanlyDrained);
    }

    [Fact]
    public void Replacing_tracked_cancellation_does_not_retire_the_new_generation()
    {
        using var previous = new CancellationTokenSource();
        using var current = new CancellationTokenSource();
        var cancellation = new MediaPreviewLeaseCancellation();
        int previousStops = 0;
        int currentStops = 0;
        cancellation.Bind(
            previous.Token,
            () => previousStops++);
        cancellation.Bind(
            current.Token,
            () => currentStops++);

        previous.Cancel();

        Assert.Equal(0, previousStops);
        Assert.Equal(0, currentStops);

        current.Cancel();

        Assert.Equal(1, currentStops);

        cancellation.Clear();
        Assert.Equal(1, currentStops);
    }

    private sealed class RecordingPreviewReadLease
        : IPreviewReadLease
    {
        public int DisposeAttempts { get; private set; }

        public int FailuresRemaining { get; set; }

        public PreviewDescriptor Descriptor { get; } = new(
            MediaKind.Image,
            @"T:\fixture\preview.png",
            Exists: true);

        public ILibraryLifecycleReadUse ReadUse { get; } =
            new RecordingReadUse();

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                DisposeAttempts != 0,
                this);
        }

        public ValueTask DisposeAsync()
        {
            DisposeAttempts++;
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new IOException(
                    "simulated preview lease release failure");
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingReadUse(Guid? assetId = null)
        : ILibraryLifecycleReadUse
    {
        public int DisposeAttempts { get; private set; }

        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.Assigned,
            new SpaceId(
                Guid.Parse("61616161-6161-6161-6161-616161616161")),
            Guid.Parse("62626262-6262-6262-6262-626262626262"));

        public Guid? AssetId { get; } = assetId;

        public string? NormalizedRelativePath { get; } =
            "fixture/preview.png";

        public RootIdentitySnapshot DataRoot => null!;

        public RootIdentitySnapshot? LibraryRoot => null;

        public string DatabasePath => @"T:\fixture\library.db";

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                DisposeAttempts != 0,
                this);
        }

        public ValueTask DisposeAsync()
        {
            DisposeAttempts++;
            return ValueTask.CompletedTask;
        }
    }

}
