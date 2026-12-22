using System.Globalization;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>Unexecuted memory models/early private-parent negatives only; no real grant, FS, SID, Native, DB or process.</summary>
public sealed class SoftwareLaunchUsePureTests
{
    [Fact]
    public void Metadata_lease_interface_cannot_mint_genuine_launch_use()
    {
        var resolver = new NeverResolve(); var lease = new NeverLease();
        SpaceClaimException error = Assert.Throws<SpaceClaimException>(() =>
            Coordinator(resolver).RetainSoftwareLaunchUse(lease, TestContext.Current.CancellationToken));
        Assert.Equal("software.launch.use.genuine_managed_parent_required", error.Code);
        Assert.Equal(0, resolver.Calls); Assert.Equal(0, lease.Reads);
    }

    [Fact]
    public void Precancelled_capture_preserves_token_without_parent_or_native_lookup()
    {
        var token = new CancellationToken(canceled: true); var resolver = new NeverResolve();
        OperationCanceledException error = Assert.Throws<OperationCanceledException>(() =>
            Coordinator(resolver).RetainSoftwareLaunchUse(new NeverLease(), token));
        Assert.Equal(token, error.CancellationToken); Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public async Task Unresolved_process_lifetime_blocks_closure_even_when_handle_flag_claims_closed()
    {
        var state = new MemoryUse(); var resources = new Resources { Lifetime = false, Closed = true };
        state.Use.AttachOwnedResources(resources, TestContext.Current.CancellationToken);
        SpaceClaimException error = await Assert.ThrowsAsync<SpaceClaimException>(() => state.Use.DisposeAsync().AsTask());
        Assert.Equal("software.launch.use.process_lifetime_unresolved", error.Code);
        Assert.Equal(0, resources.Calls); Assert.Equal(0, state.Guard.Calls); Assert.Equal(0, state.Releases);
        Assert.False(state.Use.CloseConfirmed);
        resources.Lifetime = true;
        await state.Use.RetryCloseAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, resources.Calls); Assert.Equal(1, state.Releases); Assert.True(state.Use.CloseConfirmed);
    }

    [Fact]
    public async Task Failed_resource_noop_is_not_real_close_ack_or_tree_exit_evidence()
    {
        var failure = new IOException("memory native resources pending");
        var state = new MemoryUse(); var resources = new Resources { Lifetime = true, Failure = failure };
        state.Use.AttachOwnedResources(resources, TestContext.Current.CancellationToken);
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => state.Use.DisposeAsync().AsTask()));
        await resources.DisposeAsync(); // Its second no-op still leaves Closed false.
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.RetryCloseAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(0, state.Releases); Assert.False(state.Use.CloseConfirmed);
        resources.Closed = true; // Explicit memory owner acknowledgement, not a Dispose flag.
        await state.Use.RetryCloseAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, state.Releases); Assert.Equal(2, resources.Calls);
        Assert.Contains(state.Use.FailureHistory, error => ReferenceEquals(error, failure));
    }

    [Fact]
    public async Task Payload_traversal_is_rejected_before_any_filesystem_lookup()
    {
        var state = new MemoryUse(); state.Use.AttachOwnedResources(new Resources { Lifetime = true }, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<SpaceClaimException>(() => state.Use.VerifyTargetAsync(
            new("../outside/payload", "app.exe", ".", 4, new string('A', 64)), TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(0, state.Resolver.Calls);
        await state.Use.DisposeAsync(); Assert.Equal(1, state.Releases);
    }

    [Fact]
    public async Task Native_guard_unknown_never_becomes_confirmed_from_repeated_dispose_noop()
    {
        var failure = new IOException("memory guard child not closed");
        var state = new MemoryUse(failure);
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.DisposeAsync().AsTask());
        state.Guard.Dispose();
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.RetryCloseAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(0, state.Releases); Assert.Equal(2, state.Guard.Calls); Assert.False(state.Use.CloseConfirmed);
    }

    private static RootIdentity Identity(int value) => new(1, value.ToString("X32", CultureInfo.InvariantCulture));
    private static JsonRootClaimCoordinator Coordinator(NeverResolve resolver) => new(
        new SpaceRegistryLocation(@"T:\unused\launch-use", "S-1-5-21-1"), resolver, Guid.Parse("11111111-1111-4111-8111-111111111111"));
    private sealed class MemoryUse
    {
        internal NeverResolve Resolver { get; } = new();
        internal Guard Guard { get; }
        internal int Releases { get; private set; }
        internal AdmittedSoftwareLaunchUse Use { get; }
        internal MemoryUse(Exception? guardFailure = null)
        {
            Guard = new(guardFailure);
            var context = new SpaceContext(new SpaceDescriptor(new SpaceId(Guid.Parse("22222222-2222-4222-8222-222222222222")), "memory only"),
                new(Identity(1), @"T:\memory\managed", [], true), new string('A', 64));
            Use = new(Guid.Parse("33333333-3333-4333-8333-333333333333"),
                WriterSessionReference.ForManaged(context.SpaceId, Guid.Parse("44444444-4444-4444-8444-444444444444"), Guid.Parse("55555555-5555-4555-8555-555555555555")),
                context, Resolver, (expected, retained, _, token) =>
                {
                    token.ThrowIfCancellationRequested(); if (expected is null) retained.Add(Guard);
                    return new(context.DataRoot, new(Identity(2), @"T:\memory\managed\software", [Identity(1)], true));
                }, () => Releases++, _ => { });
            Use.Initialize(TestContext.Current.CancellationToken);
        }
    }
    private sealed class Resources : ISoftwareLaunchOwnedResources
    {
        internal bool Lifetime, Closed; internal int Calls; internal Exception? Failure;
        public bool SoftwareLaunchLifetimeResolved => Lifetime;
        public bool SoftwareLaunchResourcesClosed => Closed;
        public ValueTask DisposeAsync()
        {
            Calls++;
            if (Failure is not null) return Calls == 1 ? ValueTask.FromException(Failure) : ValueTask.CompletedTask;
            Closed = true; return ValueTask.CompletedTask;
        }
    }
    private sealed class Guard(Exception? failure) : IRootIdentityHandle
    {
        internal int Calls; private bool _disposed;
        public RootIdentitySnapshot Snapshot { get; } = new(Identity(2), @"T:\memory\managed\software", [Identity(1)], true);
        public void Dispose() { Calls++; if (_disposed) return; _disposed = true; if (failure is not null) throw failure; }
    }
    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        internal int Calls;
        public IRootIdentityHandle Resolve(string directoryPath) { Calls++; throw new InvalidOperationException("unexpected native lookup"); }
    }
    private sealed class NeverLease : IRootClaimLease
    {
        internal int Reads;
        public SpaceContext Context { get { Reads++; throw new InvalidOperationException("not private authority"); } }
        public RootClaimLeaseReference Reference { get { Reads++; throw new InvalidOperationException("not private authority"); } }
        public void Dispose() => throw new InvalidOperationException("not owned");
        public ValueTask DisposeAsync() => throw new InvalidOperationException("not owned");
    }
}
