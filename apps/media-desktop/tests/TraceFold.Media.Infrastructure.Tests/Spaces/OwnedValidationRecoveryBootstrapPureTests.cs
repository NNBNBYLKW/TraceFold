using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>Memory transport/handle observations only; no real factory root/SID lookup or discovery I/O.</summary>
public sealed class OwnedValidationRecoveryBootstrapPureTests
{
    [Fact]
    public async Task Recovery_entry_rejects_a_signed_legacy_subject_before_any_native_lookup()
    {
        var marker = Marker(OwnedValidationLaunchMode.Legacy, null);
        string encoded = OwnedValidationMarkerCodec.EncodeForOwnedFixture(marker, Token());
        var error = await Assert.ThrowsAsync<SpaceClaimException>(() =>
            OwnedValidationSpaceServicesFactory.CreateExplicitForRecoveryAsync(encoded, Token(),
                TestContext.Current.CancellationToken).AsTask());
        Assert.Equal("space.owned_validation_recovery_subject_required", error.Code);
    }

    [Fact]
    public async Task Cancelled_managed_recovery_entry_preserves_token_before_platform_sid_or_root_io()
    {
        var marker = Marker(OwnedValidationLaunchMode.Managed, new SpaceId(Guid.Parse("11111111-1111-4111-8111-111111111111")));
        string encoded = OwnedValidationMarkerCodec.EncodeForOwnedFixture(marker, Token());
        var cancelled = new CancellationToken(canceled: true);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            OwnedValidationSpaceServicesFactory.CreateExplicitForRecoveryAsync(encoded, Token(), cancelled).AsTask());
        Assert.Equal(cancelled, error.CancellationToken);
    }

    [Fact]
    public void Environment_exposes_the_retained_canonical_sandbox_not_the_marker_locator_and_no_context_grant()
    {
        var resolver = new NeverResolve();
        var actual = new RootIdentitySnapshot(Identity(), @"T:\canonical\owned-scope", [], true);
        using var guard = new OwnedValidationRootGuard(resolver, new MemoryHandle(actual));
        var marker = Marker(OwnedValidationLaunchMode.Managed, new SpaceId(Guid.Parse("11111111-1111-4111-8111-111111111111")));
        var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(@"T:\canonical\owned-scope\spaces", marker.Sid),
            guard, Guid.Parse("33333333-3333-4333-8333-333333333333"));
        using var environment = new OwnedValidationLaunchEnvironment(marker, "unused-memory-transport", coordinator, guard, null, null)
            { IsRecoveryBootstrap = true };
        Assert.True(environment.IsRecoveryBootstrap);
        Assert.Equal(actual.CanonicalPath, environment.VerifiedSandboxRoot);
        Assert.NotEqual(marker.SandboxRootLocator, environment.VerifiedSandboxRoot);
        Assert.Null(environment.VerifiedManagedContext);
        Assert.Same(coordinator, environment.Coordinator);
        Assert.Same(guard, environment.IdentityProbe);
        Assert.Equal(0, resolver.Calls);
    }

    private static OwnedValidationMarker Marker(OwnedValidationLaunchMode mode, SpaceId? id) => new(
        Guid.Parse("22222222-2222-4222-8222-222222222222"), "spaces", @"T:\locator-alias", Identity(),
        "S-1-5-21-1-2-3-1001", mode, id);
    private static RootIdentity Identity() => new(1, "11111111111111111111111111111111");
    private static string Token() => Convert.ToBase64String(new byte[32]).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        public int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath)
        { Calls++; throw new InvalidOperationException("test.native_lookup_not_expected"); }
    }
    private sealed class MemoryHandle(RootIdentitySnapshot snapshot) : IRootIdentityHandle
    { public RootIdentitySnapshot Snapshot => snapshot; public void Dispose() { } }
}
