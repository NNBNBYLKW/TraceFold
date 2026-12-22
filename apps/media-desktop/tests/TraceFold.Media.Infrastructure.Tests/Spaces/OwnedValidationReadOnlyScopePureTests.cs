using System.Globalization;
using System.Reflection;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Unexecuted memory handles/marker/TCS-free close definitions. No SID, Native,
/// filesystem, registry, SQLite, process or discovery I/O. Not physical proof.
/// </summary>
public sealed class OwnedValidationReadOnlyScopePureTests
{
    [Fact]
    public void Observations_use_retained_canonical_roots_and_export_no_coordinator_context_or_lease()
    {
        var fixture = new MemoryScope();
        using OwnedValidationReadOnlyScope scope = fixture.Scope;
        Assert.NotEqual(scope.Marker.SandboxRootLocator, scope.SandboxRoot.CanonicalPath);
        Assert.Equal(@"T:\canonical\sandbox\spaces", scope.NamespaceDirectory);
        Assert.Equal(Path.Combine(scope.NamespaceDirectory, "spaces-registry.json"), scope.RegistryPath);
        Assert.Same(fixture.Guard, scope.IdentityResolver);
        Assert.Same(fixture.Guard, scope.IdentityProbe);
        Assert.Equal(scope.Marker.ScopeId, scope.ScopeId);
        Type[] forbidden = [typeof(JsonRootClaimCoordinator), typeof(SpaceContext),
            typeof(IRootClaimLease), typeof(ILegacyWriterSession)];
        Assert.DoesNotContain(typeof(OwnedValidationReadOnlyScope).GetProperties(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance),
            property => forbidden.Contains(property.PropertyType));
        Assert.Equal(0, fixture.Resolver.Calls);
    }

    [Fact]
    public void Precancelled_entry_preserves_the_same_token_before_sid_or_native_lookup()
    {
        string token = Convert.ToBase64String(new byte[32]).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string encoded = OwnedValidationMarkerCodec.EncodeForOwnedFixture(Marker(), token);
        var cancelled = new CancellationToken(canceled: true);
        OperationCanceledException error = Assert.Throws<OperationCanceledException>(() =>
            OwnedValidationSpaceServicesFactory.VerifyKnownReadOnlyScope(encoded, token, cancelled));
        Assert.Equal(cancelled, error.CancellationToken);
    }

    [Fact]
    public void Normal_close_releases_namespace_before_sandbox_once_and_seals_cached_lookups()
    {
        var fixture = new MemoryScope();
        using OwnedValidationReadOnlyScope scope = fixture.Scope;
        ISpaceRootIdentityResolver cached = scope.IdentityResolver;
        scope.Dispose();
        scope.Dispose();
        Assert.Equal(new[] { "namespace", "sandbox" }, fixture.Closed);
        Assert.Equal(1, fixture.Namespace.CloseCalls);
        Assert.Equal(1, fixture.Sandbox.CloseCalls);
        Assert.Equal("space.owned_validation_scope_disposed", Assert.Throws<SpaceClaimException>(() =>
            cached.Resolve(@"T:\canonical\sandbox\child")).Code);
        Assert.Equal(0, fixture.Resolver.Calls);
    }

    [Fact]
    public void Namespace_close_unknown_retains_that_exact_chain_and_retries_before_parent_release()
    {
        var failure = new IOException("memory namespace close");
        var fixture = new MemoryScope(namespaceFailure: failure);
        using OwnedValidationReadOnlyScope scope = fixture.Scope;
        ISpaceRootIdentityResolver cached = scope.IdentityResolver;
        SpacesFailureAggregateException error = Assert.Throws<SpacesFailureAggregateException>(scope.Dispose);
        Assert.Null(error.FailureFacts.PrimaryFailure);
        Assert.Same(failure, Assert.Single(error.FailureFacts.CleanupFailures));
        Assert.Equal(SpacesFailurePhase.Unknown, error.FailureFacts.BoundaryPhase);
        Assert.Equal(1, fixture.Namespace.CloseCalls);
        Assert.Equal(0, fixture.Sandbox.CloseCalls);
        Assert.Throws<SpaceClaimException>(() => cached.Resolve(@"T:\canonical\sandbox\child"));
        scope.Dispose();
        Assert.Equal(new[] { "namespace", "namespace", "sandbox" }, fixture.Closed);
        Assert.Equal(2, fixture.Namespace.CloseCalls);
        Assert.Equal(1, fixture.Sandbox.CloseCalls);
        Assert.Equal(0, fixture.Resolver.Calls);
    }

    [Fact]
    public void Sandbox_close_unknown_retains_the_same_guard_handle_for_explicit_retry()
    {
        var failure = new IOException("memory sandbox close");
        var fixture = new MemoryScope(sandboxFailure: failure);
        using OwnedValidationReadOnlyScope scope = fixture.Scope;
        SpacesFailureAggregateException error = Assert.Throws<SpacesFailureAggregateException>(scope.Dispose);
        Assert.Same(failure, Assert.Single(error.FailureFacts.CleanupFailures));
        Assert.Equal(1, fixture.Namespace.CloseCalls);
        Assert.Equal(1, fixture.Sandbox.CloseCalls);
        scope.Dispose();
        Assert.Equal(1, fixture.Namespace.CloseCalls);
        Assert.Equal(2, fixture.Sandbox.CloseCalls);
        Assert.Equal(new[] { "namespace", "sandbox", "sandbox" }, fixture.Closed);
        Assert.Equal(0, fixture.Resolver.Calls);
    }

    private static RootIdentity Identity(int value) => new(1, value.ToString("X32", CultureInfo.InvariantCulture));
    private static OwnedValidationMarker Marker() => new(
        Guid.Parse("11111111-1111-4111-8111-111111111111"), "spaces", @"T:\marker\sandbox",
        Identity(1), "S-1-5-21-1", OwnedValidationLaunchMode.Legacy, null);

    private sealed class MemoryScope
    {
        internal List<string> Closed { get; } = [];
        internal NeverResolve Resolver { get; } = new();
        internal MemoryHandle Sandbox { get; }
        internal MemoryHandle Namespace { get; }
        internal OwnedValidationRootGuard Guard { get; }
        internal OwnedValidationReadOnlyScope Scope { get; }
        internal MemoryScope(Exception? namespaceFailure = null, Exception? sandboxFailure = null)
        {
            Sandbox = new(new RootIdentitySnapshot(Identity(1), @"T:\canonical\sandbox", [Identity(9)], true),
                "sandbox", Closed, sandboxFailure);
            Namespace = new(new RootIdentitySnapshot(Identity(2), @"T:\canonical\sandbox\spaces", [Identity(1), Identity(9)], true),
                "namespace", Closed, namespaceFailure);
            Guard = new(Resolver, Sandbox);
            Scope = new(Marker(), Guard, Namespace);
        }
    }

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        internal int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath)
        { Calls++; throw new InvalidOperationException("memory unexpected lookup"); }
    }

    private sealed class MemoryHandle(RootIdentitySnapshot snapshot, string name, List<string> closed,
        Exception? failure) : IRootIdentityHandle
    {
        private Exception? _failure = failure;
        internal int CloseCalls { get; private set; }
        public RootIdentitySnapshot Snapshot { get; } = snapshot;
        public void Dispose()
        {
            CloseCalls++;
            closed.Add(name);
            if (_failure is { } error) { _failure = null; throw error; }
        }
    }
}
