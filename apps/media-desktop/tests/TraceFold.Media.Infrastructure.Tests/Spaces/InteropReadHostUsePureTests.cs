using System.Globalization;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Interop;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>Memory-only definitions. No factory positive is faked; no SID/FS/Native/DB/Host/pipe/discovery IO.</summary>
public sealed class InteropReadHostUsePureTests
{
    [Fact]
    public void Construction_with_explicit_dependencies_is_inert()
    {
        var resolver = new NeverResolve();
        var lease = new NeverLease();
        _ = Factory(resolver, lease);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, lease.Reads);
    }

    [Fact]
    public async Task Legacy_is_unavailable_without_root_lookup_or_default_owner()
    {
        var resolver = new NeverResolve();
        InteropReadHostUseException error = await Assert.ThrowsAsync<InteropReadHostUseException>(() =>
            Factory(resolver, null).AcquireAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(InteropReadHostUseCode.LegacyUnavailable, error.Code);
        Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public async Task A_public_lease_interface_cannot_supply_private_host_authority()
    {
        var resolver = new NeverResolve();
        var lease = new NeverLease();
        InteropReadHostUseException error = await Assert.ThrowsAsync<InteropReadHostUseException>(() =>
            Factory(resolver, lease).AcquireAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(InteropReadHostUseCode.Unavailable, error.Code);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, lease.Reads);
    }

    [Fact]
    public async Task Precancelled_acquire_preserves_token_before_parent_or_platform_access()
    {
        var resolver = new NeverResolve();
        var token = new CancellationToken(canceled: true);
        OperationCanceledException error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Factory(resolver, null).AcquireAsync(token).AsTask());
        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public async Task Metadata_without_a_real_database_pin_is_not_an_active_factory_use()
    {
        var guard = new MemoryGuard();
        int releases = 0;
        var use = MemoryUse(guard, () => releases++);
        use.Initialize(TestContext.Current.CancellationToken);
        Assert.Equal(Binding(), use.Binding);
        InteropReadHostUseException error = Assert.Throws<InteropReadHostUseException>(use.EnsureActive);
        Assert.Equal(InteropReadHostUseCode.Closed, error.Code);
        Assert.False(use.CloseConfirmed);
        await use.DisposeAsync();
        Assert.True(use.CloseConfirmed); // Memory owner close only, not real factory/DB authority.
        Assert.Equal(1, guard.Calls);
        Assert.Equal(1, releases);
    }

    [Fact]
    public async Task Unknown_native_model_close_keeps_original_failure_and_never_accepts_second_noop()
    {
        var first = new IOException("memory native close unknown");
        var guard = new MemoryGuard(first);
        int releases = 0;
        var use = MemoryUse(guard, () => releases++);
        use.Initialize(TestContext.Current.CancellationToken);
        InteropReadHostUseException error = await Assert.ThrowsAsync<InteropReadHostUseException>(() => use.DisposeAsync().AsTask());
        guard.Dispose(); // Model's second no-op does not close its actual memory child.
        InteropReadHostUseException again = await Assert.ThrowsAsync<InteropReadHostUseException>(() => use.DisposeAsync().AsTask());
        Assert.Same(error, again);
        Assert.Same(first, error.FailureFacts.PrimaryFailure);
        Assert.False(guard.ActualClosed);
        Assert.False(use.CloseConfirmed);
        Assert.Equal(0, releases);
        Assert.Equal(2, guard.Calls);
    }

    [Fact]
    public void Failed_capture_keeps_validation_objects_and_original_primary_cleanup_facts()
    {
        var primary = new SpaceClaimException("memory root changed");
        var cleanup = new IOException("memory validation guard close");
        var guard = new MemoryGuard(cleanup);
        int releases = 0;
        var use = new AdmittedInteropReadHostUse((_, retained, _, retainUnknown, _) =>
        {
            retained.Add(guard);
            try { guard.Dispose(); }
            catch (Exception failure)
            {
                retainUnknown(guard, failure);
                throw new InteropReadHostUseException(InteropReadHostUseCode.Unavailable, primary, [failure]);
            }
            throw new InvalidOperationException("expected memory failure");
        }, () => releases++, _ => { });
        InteropReadHostUseException capture = Assert.Throws<InteropReadHostUseException>(() =>
            use.Initialize(TestContext.Current.CancellationToken));
        Assert.Same(primary, capture.FailureFacts.PrimaryFailure);
        Assert.Same(cleanup, Assert.Single(capture.FailureFacts.CleanupFailures));
        Assert.Throws<InteropReadHostUseException>(use.CloseFailedCapture);
        Assert.False(use.CloseConfirmed);
        Assert.Equal(1, guard.Calls);
        Assert.Equal(0, releases);
    }

    private static RootIdentity Identity(int value) => new(1, value.ToString("X32", CultureInfo.InvariantCulture));
    private static InteropReadHostBinding Binding() => new(
        new SpaceId(Guid.Parse("11111111-1111-4111-8111-111111111111")),
        WriterSessionReference.ForManaged(new SpaceId(Guid.Parse("11111111-1111-4111-8111-111111111111")),
            Guid.Parse("22222222-2222-4222-8222-222222222222"), Guid.Parse("33333333-3333-4333-8333-333333333333")),
        Identity(1), new string('A', 64), Identity(2), @"T:\memory\database\space.db");
    private static CurrentHostInteropReadUseFactory Factory(NeverResolve resolver, IRootClaimLease? parent) => new(
        new JsonRootClaimCoordinator(new SpaceRegistryLocation(@"T:\unused\interop", "S-1-5-21-1"), resolver,
            Guid.Parse("44444444-4444-4444-8444-444444444444")), parent,
        new AppDataPaths(@"T:\unused\managed", @"T:\unused\managed\database\space.db", @"T:\unused\managed\logs", @"T:\unused\managed\work"));
    private static AdmittedInteropReadHostUse MemoryUse(MemoryGuard guard, Action release) => new(
        (_, retained, _, _, _) => { retained.Add(guard); return Binding(); }, release, _ => { });
    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        internal int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath) { Calls++; throw new InvalidOperationException("unexpected native lookup"); }
    }
    private sealed class NeverLease : IRootClaimLease
    {
        internal int Reads { get; private set; }
        public SpaceContext Context { get { Reads++; throw new InvalidOperationException("unexpected metadata"); } }
        public RootClaimLeaseReference Reference { get { Reads++; throw new InvalidOperationException("unexpected metadata"); } }
        public void Dispose() => throw new InvalidOperationException("not owned");
        public ValueTask DisposeAsync() => throw new InvalidOperationException("not owned");
    }
    private sealed class MemoryGuard(Exception? failure = null) : IRootIdentityHandle
    {
        private bool _disposed;
        internal int Calls { get; private set; }
        internal bool ActualClosed { get; private set; }
        public RootIdentitySnapshot Snapshot { get; } = new(Identity(1), @"T:\memory", [], true);
        public void Dispose()
        {
            Calls++;
            if (_disposed) return;
            _disposed = true;
            if (failure is not null) throw failure;
            ActualClosed = true;
        }
    }
}
