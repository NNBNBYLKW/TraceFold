using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Migration;

public sealed class ManagedSpaceMigrationHostReadyExceptionTests
{
    [Fact]
    public void Construction_keeps_primary_and_readonly_cleanup_without_reading_or_disposing_the_lease()
    {
        var lease = new UnreadableLease();
        var primary = new IOException("supplied observer");
        var cleanup = new IOException("supplied cleanup");
        var supplied = new List<Exception> { cleanup };
        var failure = new ManagedSpaceMigrationHostReadyException(lease, primary, supplied);
        supplied.Clear();
        Assert.Same(lease, failure.ReadyLease);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Same(cleanup, Assert.Single(failure.CleanupFailures));
        Assert.Equal("space.migration.host_ready_observer_failed", failure.Code);
    }

    private sealed class UnreadableLease : IRootClaimLease
    {
        public SpaceContext Context => throw new InvalidOperationException("Lease getter must not run during construction.");
        public RootClaimLeaseReference Reference => throw new InvalidOperationException("Lease getter must not run during construction.");
        public void Dispose() => throw new InvalidOperationException("Construction must not dispose the lease.");
        public ValueTask DisposeAsync() => ValueTask.FromException(new InvalidOperationException("Construction must not dispose the lease."));
    }
}
