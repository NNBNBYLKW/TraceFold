using System.Globalization;
using System.Reflection;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Pure injected snapshots/handles only, not Native or OS-authority evidence.
/// No discovery/static IO or actual factory call. Child negatives stop before
/// coordinator lookup; a successful real registered child requires owned validation.
/// </summary>
public sealed class OwnedValidationRootGuardTests
{
    [Fact]
    public void Physical_descendant_is_allowed_even_when_locator_looks_unrelated()
    {
        var candidate = new MemoryHandle(Snapshot(2, @"T:\canonical\scope\child", [1, 9]));
        var resolver = new MemoryResolver(_ => candidate);
        using Harness scope = Guard(resolver);
        using IRootIdentityHandle actual = scope.Resolver.Resolve(@"T:\alias\child");
        Assert.Same(candidate, actual);
        Assert.Equal(Identity(2), actual.Snapshot.Identity);
    }

    [Theory]
    [InlineData("T:\\scope-foreign\\child")]
    [InlineData("T:\\scope\\alias-to-foreign")]
    public void Lexical_prefix_or_alias_does_not_authorize_an_outside_physical_root(string path)
    {
        var candidate = new MemoryHandle(Snapshot(3, @"T:\foreign\child", [9]));
        using Harness scope = Guard(new MemoryResolver(_ => candidate));
        Assert.Equal("space.owned_validation_outside_sandbox", Assert.Throws<SpaceClaimException>(() =>
            scope.Resolver.Resolve(path)).Code);
        Assert.Equal(1, candidate.DisposeCount);
    }

    [Fact]
    public void Unverified_ancestry_is_unknown_not_a_missing_target()
    {
        var candidate = new MemoryHandle(new RootIdentitySnapshot(Identity(2), @"T:\scope\child", [], false));
        using Harness scope = Guard(new MemoryResolver(_ => candidate));
        using RootIdentityProbeResult probe = scope.Probe.Probe(@"T:\scope\child");
        Assert.Equal(RootIdentityProbeState.Unknown, probe.State);
        Assert.Equal("space.owned_validation_identity_unknown", probe.ErrorCode);
        Assert.Equal(1, candidate.DisposeCount);
    }

    [Fact]
    public void Missing_child_requires_an_existing_physical_in_scope_ancestor()
    {
        var resolver = new MemoryResolver(path => path == @"T:\scope"
            ? new MemoryHandle(Snapshot(1, path, [9])) : throw Missing());
        using Harness scope = Guard(resolver);
        using RootIdentityProbeResult probe = scope.Probe.Probe(@"T:\scope\fresh\leaf");
        Assert.Equal(RootIdentityProbeState.NotFound, probe.State);
        Assert.Equal(new[] { @"T:\scope\fresh\leaf", @"T:\scope\fresh", @"T:\scope" }, resolver.Calls);
    }

    [Fact]
    public void Missing_outside_child_is_unknown_even_when_its_existing_parent_is_known()
    {
        var resolver = new MemoryResolver(path => path == @"T:\foreign"
            ? new MemoryHandle(Snapshot(3, path, [9])) : throw Missing());
        using Harness scope = Guard(resolver);
        using RootIdentityProbeResult probe = scope.Probe.Probe(@"T:\foreign\fresh");
        Assert.Equal(RootIdentityProbeState.Unknown, probe.State);
        Assert.Equal("space.owned_validation_outside_sandbox", probe.ErrorCode);
    }

    [Fact]
    public void Unknown_initial_lookup_is_never_reinterpreted_by_walking_parents()
    {
        var denied = new UnauthorizedAccessException("fixture-only");
        var resolver = new MemoryResolver(_ => throw denied);
        using Harness scope = Guard(resolver);
        using RootIdentityProbeResult probe = scope.Probe.Probe(@"T:\scope\child");
        Assert.Equal(RootIdentityProbeState.Unknown, probe.State);
        Assert.Same(denied, probe.Error);
        Assert.Single(resolver.Calls);
    }

    [Fact]
    public void Disposed_scope_rejects_before_any_new_lookup_and_closes_its_handle_once()
    {
        var resolver = new MemoryResolver(_ => throw new InvalidOperationException("unexpected lookup"));
        using Harness scope = Guard(resolver);
        scope.Dispose();
        scope.Dispose();
        Assert.Equal(1, scope.Sandbox.DisposeCount);
        Assert.Equal("space.owned_validation_scope_disposed", Assert.Throws<SpaceClaimException>(() =>
            scope.Resolver.Resolve(@"T:\scope\child")).Code);
        Assert.Empty(resolver.Calls);
    }

    [Fact]
    public void Rejected_handle_cleanup_preserves_primary_and_cleanup_attribution()
    {
        var cleanup = new IOException("fixture-only cleanup");
        var candidate = new MemoryHandle(Snapshot(3, @"T:\foreign", [9]), cleanup);
        using Harness scope = Guard(new MemoryResolver(_ => candidate));
        SpacesFailureAggregateException failure = Assert.Throws<SpacesFailureAggregateException>(() =>
            scope.Resolver.Resolve(@"T:\scope\alias"));
        Assert.Equal("space.owned_validation_outside_sandbox",
            Assert.IsType<SpaceClaimException>(failure.FailureFacts.PrimaryFailure).Code);
        Assert.Same(cleanup, Assert.Single(failure.FailureFacts.CleanupFailures));
        Assert.Equal(SpacesFailurePhase.Unknown, failure.FailureFacts.BoundaryPhase);
    }

    [Fact]
    public void Missing_target_parent_rejection_and_cleanup_are_both_preserved()
    {
        var cleanup = new IOException("fixture-only parent cleanup");
        var resolver = new MemoryResolver(path => path == @"T:\foreign"
            ? new MemoryHandle(Snapshot(3, path, [9]), cleanup) : throw Missing());
        using Harness scope = Guard(resolver);
        using RootIdentityProbeResult probe = scope.Probe.Probe(@"T:\foreign\fresh");
        Assert.Equal(RootIdentityProbeState.Unknown, probe.State);
        SpacesFailureAggregateException failure = Assert.IsType<SpacesFailureAggregateException>(probe.Error);
        Assert.Equal("space.owned_validation_outside_sandbox",
            Assert.IsType<SpaceClaimException>(failure.FailureFacts.PrimaryFailure).Code);
        Assert.Same(cleanup, Assert.Single(failure.FailureFacts.CleanupFailures));
    }

    [Fact]
    public async Task Child_wrong_secret_is_rejected_before_any_registry_or_native_lookup()
    {
        var resolver = new MemoryResolver(_ => throw new InvalidOperationException("unexpected lookup"));
        using Harness scope = Guard(resolver);
        using OwnedValidationLaunchEnvironment environment = Environment(scope);
        SpaceClaimException failure = await Assert.ThrowsAsync<SpaceClaimException>(async () =>
            await environment.CreateManagedChildMarkerAsync(Target(), Token(2), TestContext.Current.CancellationToken));
        Assert.Equal("space.owned_validation_proof_mismatch", failure.Code);
        Assert.Empty(resolver.Calls);
    }

    [Fact]
    public async Task Child_pre_cancel_preserves_the_explicit_token_without_observing_registry()
    {
        var resolver = new MemoryResolver(_ => throw new InvalidOperationException("unexpected lookup"));
        using Harness scope = Guard(resolver);
        using OwnedValidationLaunchEnvironment environment = Environment(scope);
        var cancelled = new CancellationToken(canceled: true); // This case specifically exercises a pre-cancelled token.
        OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await environment.CreateManagedChildMarkerAsync(Target(), Token(1), cancelled));
        Assert.Equal(cancelled, failure.CancellationToken);
        Assert.Empty(resolver.Calls);
    }

    [Fact]
    public async Task Child_after_environment_dispose_is_rejected_without_coordinator_lookup()
    {
        var resolver = new MemoryResolver(_ => throw new InvalidOperationException("unexpected lookup"));
        using Harness scope = Guard(resolver);
        using OwnedValidationLaunchEnvironment environment = Environment(scope);
        environment.Dispose();
        SpaceClaimException failure = await Assert.ThrowsAsync<SpaceClaimException>(async () =>
            await environment.CreateManagedChildMarkerAsync(Target(), Token(1), TestContext.Current.CancellationToken));
        Assert.Equal("space.owned_validation_scope_disposed", failure.Code);
        Assert.Empty(resolver.Calls);
        Assert.Equal(1, scope.Sandbox.DisposeCount);
    }

    private static Harness Guard(MemoryResolver resolver)
    {
        var sandbox = new MemoryHandle(Snapshot(1, @"T:\scope", [9]));
        Type type = typeof(OwnedValidationSpaceServicesFactory).Assembly.GetType(
            "TraceFold.Media.Infrastructure.Spaces.OwnedValidationRootGuard", throwOnError: true)!;
        object implementation = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [resolver, sandbox], culture: null)
            ?? throw new InvalidOperationException("test.guard_constructor_missing");
        return new Harness(implementation, sandbox);
    }

    private static OwnedValidationLaunchEnvironment Environment(Harness scope)
    {
        var marker = new OwnedValidationMarker(Guid.Parse("11111111-1111-1111-1111-111111111111"),
            "registry", @"T:\scope", Identity(1), "S-1-5-21-1-2-3-1001", OwnedValidationLaunchMode.Legacy, null);
        var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(@"T:\scope\registry", marker.Sid),
            scope.Resolver, Guid.Parse("33333333-3333-3333-3333-333333333333")); // Constructor is inert.
        return (OwnedValidationLaunchEnvironment)(Activator.CreateInstance(typeof(OwnedValidationLaunchEnvironment),
            BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
            args: [marker, OwnedValidationMarkerCodec.EncodeForOwnedFixture(marker, Token(1)), coordinator,
                scope.Implementation, @"T:\scope\legacy", null], culture: null)
            ?? throw new InvalidOperationException("test.environment_constructor_missing"));
    }

    private static RootIdentity Identity(int value) => new(7, value.ToString("X32", CultureInfo.InvariantCulture));
    private static RootIdentitySnapshot Snapshot(int id, string path, int[] ancestors) =>
        new(Identity(id), path, ancestors.Select(Identity), true);
    private static SpaceId Target() => new(Guid.Parse("22222222-2222-2222-2222-222222222222"));
    private static SpaceClaimException Missing() => new("space.requested_directory_not_found");
    private static string Token(byte value) => Convert.ToBase64String(Enumerable.Repeat(value, 32).ToArray())
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class MemoryResolver(Func<string, IRootIdentityHandle> resolve) : ISpaceRootIdentityResolver
    {
        public List<string> Calls { get; } = [];
        public IRootIdentityHandle Resolve(string path) { Calls.Add(path); return resolve(path); }
    }

    private sealed class MemoryHandle(RootIdentitySnapshot snapshot, Exception? disposeFailure = null) : IRootIdentityHandle
    {
        public RootIdentitySnapshot Snapshot { get; } = snapshot;
        public int DisposeCount { get; private set; }
        public void Dispose() { DisposeCount++; if (disposeFailure is not null) throw disposeFailure; }
    }

    private sealed record Harness(object Implementation, MemoryHandle Sandbox) : IDisposable
    {
        public ISpaceRootIdentityResolver Resolver => (ISpaceRootIdentityResolver)Implementation;
        public IRootIdentityProbe Probe => (IRootIdentityProbe)Implementation;
        public void Dispose() => ((IDisposable)Implementation).Dispose();
    }
}
