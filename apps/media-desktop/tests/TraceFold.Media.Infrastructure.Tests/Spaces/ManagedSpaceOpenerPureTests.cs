using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

public sealed class ManagedSpaceOpenerPureTests
{
    [Fact]
    public void Unassigned_id_is_rejected_without_native_or_namespace_io()
    {
        var resolver = new NeverResolve();
        IManagedSpaceOpener opener = Coordinator(resolver);
        Assert.Throws<ArgumentException>(() =>
        {
            _ = opener.ResolveRegisteredReadyAsync(default, TestContext.Current.CancellationToken);
        });
        Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public void Cancelled_lookup_does_not_open_namespace_or_resolve_root()
    {
        var resolver = new NeverResolve();
        IManagedSpaceOpener opener = Coordinator(resolver);
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = opener.ResolveRegisteredReadyAsync(
                SpaceId.Parse("11111111-1111-4111-8111-111111111111"), new CancellationToken(canceled: true));
        });
        Assert.Equal(0, resolver.Calls);
    }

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
}
