using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>All fixtures stay in memory; no native/registry/filesystem test bodies.</summary>
public sealed class SpaceRegistryConstructionTests
{
    [Fact]
    public void Construction_does_not_resolve_identity_or_open_explicit_namespace()
    {
        var resolver = new NeverResolve();
        var location = new SpaceRegistryLocation(@"T:\explicit-fixture-only\registry", "S-1-5-21-1-2-3-1001");
        var coordinator = new JsonRootClaimCoordinator(location, resolver, Epoch());
        var nativeResolver = new Win32RootIdentityResolver();

        Assert.NotNull(coordinator);
        Assert.NotNull(nativeResolver);
        Assert.IsAssignableFrom<IRootIdentityProbe>(nativeResolver);
        Assert.Equal(0, resolver.Calls);
        Assert.Throws<ArgumentException>(() => new JsonRootClaimCoordinator(location, resolver, Guid.Empty));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("T:relative")]
    public void No_implicit_default_path_or_relative_namespace_is_accepted(string path)
    {
        Assert.Throws<ArgumentException>(() => new SpaceRegistryLocation(path, "S-1-5-21-1-2-3-1001"));
    }

    [Fact]
    public void Create_request_cannot_adopt_unknown_directories_and_fails_before_any_io()
    {
        var resolver = new NeverResolve();
        JsonRootClaimCoordinator coordinator = Coordinator(resolver);
        SpaceClaimException exception = Assert.Throws<SpaceClaimException>(() =>
        {
            _ = coordinator.AcquireAsync(Request(RootClaimOperation.CreateManagedSpace,
                RootWriterBoundary.CooperatingManagedWritersOnly), TestContext.Current.CancellationToken);
        });

        Assert.Equal("space.creation_or_adoption_not_supported", exception.Code);
        Assert.Equal(0, resolver.Calls);
    }

    [Theory]
    [InlineData(RootWriterBoundary.Unknown)]
    [InlineData(RootWriterBoundary.UncontrolledLegacyWriter)]
    public void Uncontrolled_writer_boundary_fails_before_io(RootWriterBoundary boundary)
    {
        var resolver = new NeverResolve();
        JsonRootClaimCoordinator coordinator = Coordinator(resolver);
        SpaceClaimException exception = Assert.Throws<SpaceClaimException>(() =>
        {
            _ = coordinator.AcquireAsync(Request(RootClaimOperation.OpenExistingSpace, boundary), TestContext.Current.CancellationToken);
        });

        Assert.Equal("space.uncontrolled_writer_boundary", exception.Code);
        Assert.Equal(0, resolver.Calls);
    }

    private static Guid Epoch() => Guid.Parse("44444444-4444-4444-8444-444444444444");

    private static JsonRootClaimCoordinator Coordinator(ISpaceRootIdentityResolver resolver) =>
        new(new SpaceRegistryLocation(@"T:\explicit-fixture-only\registry", "S-1-5-21-1-2-3-1001"), resolver, Epoch());

    private static RootClaimRequest Request(RootClaimOperation operation, RootWriterBoundary boundary)
    {
        var root = new RootIdentitySnapshot(new RootIdentity(7, "00000000000000000000000000000001"),
            @"T:\owned\space", [], true);
        var context = new SpaceContext(new SpaceDescriptor(
            SpaceId.Parse("11111111-1111-4111-8111-111111111111"), "Work"), root, new string('A', 64));
        return new RootClaimRequest(context, operation, boundary, []);
    }

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        public int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath)
        {
            Calls++;
            throw new InvalidOperationException("test.identity_resolution_must_not_run");
        }
    }
}
