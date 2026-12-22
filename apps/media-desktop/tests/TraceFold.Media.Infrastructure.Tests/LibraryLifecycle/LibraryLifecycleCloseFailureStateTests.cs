using TraceFold.Media.Infrastructure.LibraryLifecycle;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.LibraryLifecycle;

/// <summary>Memory failure-notification state only, not genuine grant/native-close evidence.</summary>
public sealed class LibraryLifecycleCloseFailureStateTests
{
    [Fact]
    public async Task Failure_keeps_the_same_resource_and_notifies_a_waiter_without_claiming_close()
    {
        var state = new LibraryLifecycleCloseFailureState();
        object resource = new();
        var failure = new IOException("literal-close-failure");
        Task waiting = state.Snapshot().FailureObserved;
        Assert.False(waiting.IsCompleted);
        state.Record(resource, failure);
        await waiting.WaitAsync(TestContext.Current.CancellationToken);
        LibraryLifecycleCloseFailure retained = Assert.Single(state.Snapshot().Failures);
        Assert.Same(resource, retained.Resource);
        Assert.Same(failure, retained.Failure);
    }

    [Fact]
    public void Resolving_one_actual_resource_does_not_erase_another_unknown_close()
    {
        var state = new LibraryLifecycleCloseFailureState();
        object first = new(), second = new();
        state.Record(first, new IOException("first")); state.Record(second, new IOException("second"));
        state.Resolved(first);
        Assert.Same(second, Assert.Single(state.Snapshot().Failures).Resource);
        Assert.True(state.Snapshot().FailureObserved.IsCompleted);
        state.Resolved(second);
        Assert.Empty(state.Snapshot().Failures);
        Assert.False(state.Snapshot().FailureObserved.IsCompleted);
    }

    [Fact]
    public void Retry_failure_remains_reachable_and_does_not_become_a_successful_resolution()
    {
        var state = new LibraryLifecycleCloseFailureState();
        object actual = new();
        state.Record(actual, new IOException("original"));
        var retry = new IOException("retry");
        state.Record(actual, retry);
        var failure = Assert.Single(state.Snapshot().Failures);
        Assert.Same(actual, failure.Resource);
        Assert.Same(retry, failure.Failure);
        Assert.True(state.Snapshot().FailureObserved.IsCompleted);
    }
}
