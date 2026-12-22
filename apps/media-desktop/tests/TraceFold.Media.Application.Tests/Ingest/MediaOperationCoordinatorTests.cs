using TraceFold.Media.Application.Ingest;
using Xunit;

namespace TraceFold.Media.Application.Tests.Ingest;

public sealed class MediaOperationCoordinatorTests
{
    [Fact]
    public async Task Stop_rejects_new_operations_and_waits_for_active_lease()
    {
        var coordinator = new MediaOperationCoordinator();
        await using IMediaOperationLease lease = coordinator.Begin(
            TestContext.Current.CancellationToken);

        Task drain = coordinator.StopAcceptingAndDrainAsync(
            TestContext.Current.CancellationToken);
        Assert.False(drain.IsCompleted);
        Assert.Throws<MediaOperationRejectedException>(() =>
            coordinator.Begin(TestContext.Current.CancellationToken));

        await lease.DisposeAsync();
        await drain;
    }

    [Fact]
    public async Task Disposing_a_lease_twice_decrements_active_count_once()
    {
        var coordinator = new MediaOperationCoordinator();
        IMediaOperationLease lease = coordinator.Begin(
            TestContext.Current.CancellationToken);
        await lease.DisposeAsync();
        await lease.DisposeAsync();

        await coordinator.StopAcceptingAndDrainAsync(
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Cancel_callback_failure_does_not_complete_before_active_lease_release()
    {
        var coordinator = new MediaOperationCoordinator();
        await using IMediaOperationLease lease = coordinator.Begin(
            TestContext.Current.CancellationToken);
        using CancellationTokenRegistration registration =
            lease.CancellationToken.Register(
                static () => throw new InvalidOperationException(
                    "fixture cancellation callback failed"));

        Task drain = coordinator.StopAcceptingAndDrainAsync(
            TestContext.Current.CancellationToken);
        Assert.False(drain.IsCompleted);
        await lease.DisposeAsync();

        MediaOperationDrainException exception =
            await Assert.ThrowsAsync<MediaOperationDrainException>(
                () => drain);
        Assert.True(exception.Observation.Drained);
        Assert.Equal(0, exception.Observation.ActiveLeaseCount);
        Assert.False(exception.Observation.CleanlyDrained);
        Assert.NotNull(
            exception.Observation.CancellationCallbackFailure);
    }

    [Fact]
    public async Task Caller_cancellation_while_lease_is_active_is_not_drained()
    {
        var coordinator = new MediaOperationCoordinator();
        await using IMediaOperationLease lease = coordinator.Begin(
            TestContext.Current.CancellationToken);
        using var waitCancellation = new CancellationTokenSource();

        Task drain = coordinator.StopAcceptingAndDrainAsync(
            waitCancellation.Token);
        waitCancellation.Cancel();
        Assert.False(drain.IsCompleted);
        MediaOperationDrainObservation blocked =
            await coordinator.DrainObservedAsync(
                waitCancellation.Token);
        Assert.False(blocked.Drained);
        Assert.Equal(1, blocked.ActiveLeaseCount);
        Assert.NotNull(blocked.WaitCancellationFailure);

        await lease.DisposeAsync();
        MediaOperationDrainException exception =
            await Assert.ThrowsAsync<MediaOperationDrainException>(
                () => drain);
        Assert.True(exception.Observation.Drained);
        Assert.Equal(0, exception.Observation.ActiveLeaseCount);
        Assert.False(exception.Observation.CleanlyDrained);
        Assert.NotNull(exception.Observation.WaitCancellationFailure);

        MediaOperationDrainObservation completed =
            await coordinator.DrainObservedAsync(
                TestContext.Current.CancellationToken);
        Assert.True(completed.Drained);
        Assert.True(completed.CleanlyDrained);
        Assert.Equal(0, completed.ActiveLeaseCount);
    }
}
