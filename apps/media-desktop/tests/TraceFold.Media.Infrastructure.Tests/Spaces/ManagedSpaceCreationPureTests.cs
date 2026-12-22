using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

public sealed class ManagedSpaceCreationPureTests
{
    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../foreign")]
    [InlineData("bad:leaf")]
    [InlineData("CON")]
    [InlineData("COM1.txt")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    public void Invalid_leaf_fails_before_namespace_or_native_work(string leaf)
    {
        var resolver = new NeverResolve();
        JsonRootClaimCoordinator coordinator = Coordinator(resolver);
        Assert.ThrowsAny<ArgumentException>(() =>
        {
            _ = coordinator.CreateManagedAsync(Descriptor(), @"T:\explicit-owned-parent", leaf,
                RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        });
        Assert.Equal(0, resolver.Calls);
    }

    [Theory]
    [InlineData(RootWriterBoundary.Unknown)]
    [InlineData(RootWriterBoundary.UncontrolledLegacyWriter)]
    public void Both_creation_entries_reject_uncontrolled_boundary_before_io(RootWriterBoundary boundary)
    {
        var resolver = new NeverResolve();
        JsonRootClaimCoordinator coordinator = Coordinator(resolver);
        Assert.Throws<SpaceClaimException>(() =>
        {
            _ = coordinator.CreateManagedAsync(Descriptor(), @"T:\explicit-owned-parent", "new-space",
                boundary, TestContext.Current.CancellationToken);
        });
        Assert.Throws<SpaceClaimException>(() =>
        {
            _ = coordinator.BootstrapAndCreateManagedAsync(Descriptor(), @"T:\explicit-owned-parent", "new-space",
                boundary, TestContext.Current.CancellationToken);
        });
        Assert.Equal(0, resolver.Calls);
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("T:relative")]
    public void Relative_creation_parent_fails_before_io(string parent)
    {
        var resolver = new NeverResolve();
        JsonRootClaimCoordinator coordinator = Coordinator(resolver);
        Assert.Throws<ArgumentException>(() =>
        {
            _ = coordinator.CreateManagedAsync(Descriptor(), parent, "new-space",
                RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        });
        Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public void Cancelled_creation_has_no_materialization()
    {
        var resolver = new NeverResolve();
        JsonRootClaimCoordinator coordinator = Coordinator(resolver);
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = coordinator.CreateManagedAsync(Descriptor(), @"T:\explicit-owned-parent", "new-space",
                RootWriterBoundary.CooperatingManagedWritersOnly, new CancellationToken(canceled: true));
        });
        Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public void Arbitrary_lease_cannot_publish_initialization_ready()
    {
        var resolver = new NeverResolve();
        JsonRootClaimCoordinator coordinator = Coordinator(resolver);
        using var fake = new FakeLease();
        SpaceInitializationException exception = Assert.Throws<SpaceInitializationException>(() =>
        {
            _ = coordinator.CompleteInitializationAsync(fake, TestContext.Current.CancellationToken);
        });
        Assert.Equal("space.live_initializer_lease_required", exception.Code);
        Assert.Equal(0, resolver.Calls);
    }

    private static SpaceDescriptor Descriptor() =>
        new(SpaceId.Parse("11111111-1111-4111-8111-111111111111"), "Owned test");

    private static JsonRootClaimCoordinator Coordinator(ISpaceRootIdentityResolver resolver) =>
        new(new SpaceRegistryLocation(@"T:\explicit-fixture-registry", "S-1-5-21-1-2-3-1001"), resolver,
            Guid.Parse("44444444-4444-4444-8444-444444444444"));

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        public int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath)
        {
            Calls++;
            throw new InvalidOperationException("test.no_identity_call_expected");
        }
    }

    private sealed class FakeLease : IRootClaimLease
    {
        private readonly RootIdentity _identity = new(7, "00000000000000000000000000000001");
        public SpaceContext Context => new(Descriptor(),
            new RootIdentitySnapshot(_identity, @"T:\fixture-only", [], true), new string('A', 64));
        public RootClaimLeaseReference Reference => new(
            Guid.Parse("33333333-3333-4333-8333-333333333333"),
            Guid.Parse("44444444-4444-4444-8444-444444444444"), Descriptor().SpaceId, _identity);
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
