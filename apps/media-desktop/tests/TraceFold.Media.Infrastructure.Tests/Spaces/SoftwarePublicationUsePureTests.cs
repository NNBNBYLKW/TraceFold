using System.Globalization;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Memory close-owner models and early private-parent negatives only. No real
/// grant is forged or claimed, and no filesystem/SID/Native/registry/DB/process
/// call occurs in construction, discovery or these bodies. Definitions only.
/// </summary>
public sealed class SoftwarePublicationUsePureTests
{
    [Fact]
    public void Public_lease_interface_and_metadata_cannot_mint_a_software_use()
    {
        var resolver = new NeverResolve();
        var coordinator = Coordinator(resolver);
        var fake = new NeverLease();
        SpaceClaimException error = Assert.Throws<SpaceClaimException>(() =>
            coordinator.RetainSoftwarePublicationUse(fake, TestContext.Current.CancellationToken));
        Assert.Equal("software.publication.genuine_managed_parent_required", error.Code);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, fake.MetadataReads);
    }

    [Fact]
    public void Precancelled_software_capture_preserves_token_before_parent_or_native_lookup()
    {
        var resolver = new NeverResolve();
        var fake = new NeverLease();
        var token = new CancellationToken(canceled: true);
        OperationCanceledException error = Assert.Throws<OperationCanceledException>(() =>
            Coordinator(resolver).RetainSoftwarePublicationUse(fake, token));
        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, fake.MetadataReads);
    }

    [Fact]
    public async Task Successful_first_close_releases_actual_chain_before_guard_and_parent_pin()
    {
        var events = new List<string>();
        var guard = new CloseGuard(events);
        var state = new MemoryUse(guard);
        var resource = new SuccessfulResource(events);
        state.Use.AttachOwnedResources(resource, TestContext.Current.CancellationToken);
        await state.Use.DisposeAsync();
        await state.Use.DisposeAsync();
        Assert.Equal(new[] { "resources", "guard" }, events);
        Assert.Equal(1, state.Releases);
        Assert.False(state.Use.CloseFailed);
    }

    [Fact]
    public async Task Resource_disposed_flag_then_noop_retry_is_not_actual_close_acknowledgement()
    {
        var original = new IOException("memory child still open");
        var events = new List<string>();
        var guard = new CloseGuard(events);
        var state = new MemoryUse(guard);
        var resource = new NoopAfterFailureResource(original);
        state.Use.AttachOwnedResources(resource, TestContext.Current.CancellationToken);
        Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => state.Use.DisposeAsync().AsTask()));
        await resource.DisposeAsync(); // Legal second no-op; its actual memory child remains open.
        SpacesFailureAggregateException retry = await Assert.ThrowsAsync<SpacesFailureAggregateException>(() =>
            state.Use.RetryCloseAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Same(original, retry.FailureFacts.PrimaryFailure);
        Assert.True(resource.DisposedFlag);
        Assert.False(resource.ActualChildClosed);
        Assert.Equal(2, resource.Calls);
        Assert.Equal(0, guard.Calls);
        Assert.Equal(0, state.Releases);
        Assert.True(state.Use.CloseFailed);
        Assert.Contains(state.Use.CloseFailureHistory, failure => ReferenceEquals(failure, original));
    }

    [Fact]
    public async Task Resource_release_requires_its_independent_actual_close_ack_after_failure()
    {
        var original = new IOException("memory audited child pending");
        var state = new MemoryUse(new CloseGuard([]));
        var resource = new AuditedResource(original);
        state.Use.AttachOwnedResources(resource, TestContext.Current.CancellationToken);
        Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => state.Use.DisposeAsync().AsTask()));
        await resource.DisposeAsync();
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.RetryCloseAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(0, state.Releases);
        resource.CloseActualMemoryChild(); // Separate owner audit, not Dispose's flag or task completion.
        await state.Use.RetryCloseAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, state.Releases);
        Assert.Equal(2, resource.Calls);
        Assert.Contains(state.Use.CloseFailureHistory, failure => ReferenceEquals(failure, original));
    }

    [Fact]
    public async Task Completed_dispose_task_with_declared_unconfirmed_child_is_not_a_join()
    {
        var state = new MemoryUse(new CloseGuard([]));
        var resource = new PrematureResource();
        state.Use.AttachOwnedResources(resource, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.DisposeAsync().AsTask());
        Assert.Equal(0, state.Releases);
        Assert.Equal(1, resource.Calls);
        resource.CloseActualMemoryChild();
        await state.Use.RetryCloseAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, state.Releases);
        Assert.Equal(1, resource.Calls);
    }

    [Fact]
    public async Task Guard_unknown_and_later_noop_cannot_release_the_original_parent_pin()
    {
        var original = new IOException("memory guard still open");
        var guard = new CloseGuard([], original);
        var state = new MemoryUse(guard);
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.DisposeAsync().AsTask());
        guard.Dispose(); // A second no-op still does not attest actual closure.
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.RetryCloseAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(2, guard.Calls);
        Assert.Equal(0, state.Releases);
        Assert.False(guard.ActualChildClosed);
        Assert.Contains(state.Use.CloseFailureHistory, failure => ReferenceEquals(failure, original));
    }

    [Fact]
    public async Task Audited_guard_ack_can_resolve_unknown_without_discarding_first_failure()
    {
        var original = new IOException("memory guard audit pending");
        var guard = new AuditedGuard(original);
        var state = new MemoryUse(guard);
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.RetryCloseAsync(TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.DisposeAsync().AsTask());
        Assert.Equal(1, guard.Calls);
        Assert.Equal(0, state.Releases);
        guard.CloseActualMemoryChild();
        await state.Use.RetryCloseAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, guard.Calls);
        Assert.Equal(1, state.Releases);
        Assert.Contains(state.Use.CloseFailureHistory, failure => ReferenceEquals(failure, original));
    }

    [Fact]
    public async Task Close_releases_use_gate_before_waiting_for_the_borrowed_stage_gate()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var stageGate = new SemaphoreSlim(1, 1);
        await stageGate.WaitAsync(token);
        var state = new MemoryUse(new CloseGuard([]));
        var resource = new StageGateResource(stageGate);
        state.Use.AttachOwnedResources(resource, token);
        Task closing = state.Use.DisposeAsync().AsTask();
        try
        {
            await resource.Started.Task.WaitAsync(token);
            // Model a publisher already borrowing stage._close and entering the
            // use after close sealed it. This must be rejected, not gate-deadlocked.
            Task publisher = Task.Run(() => Assert.Throws<SpaceClaimException>(() => state.Use.RequireLive(token)), token);
            await publisher.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(0, state.Releases);
        }
        finally
        {
            stageGate.Release();
            await closing; // Always join the actual memory close; timeout is never a close acknowledgement.
        }
        Assert.True(resource.SoftwarePublicationCloseConfirmed);
        Assert.Equal(1, state.Releases);
    }

    [Fact]
    public async Task Concurrent_dispose_joins_one_faulted_close_attempt_without_noop_retry()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var original = new IOException("memory controlled actual child pending");
        var state = new MemoryUse(new CloseGuard([]));
        var resource = new ControlledFaultResource(original);
        state.Use.AttachOwnedResources(resource, token);
        Task first = state.Use.DisposeAsync().AsTask();
        Task second = state.Use.DisposeAsync().AsTask();
        try
        {
            await resource.Started.Task.WaitAsync(token);
            Assert.Equal(1, resource.Calls);
        }
        finally
        {
            resource.Continue.TrySetResult();
            try { await Task.WhenAll(first, second); }
            catch (IOException error) when (ReferenceEquals(error, original)) { }
        }
        Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => first));
        Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => second));
        Assert.Equal(1, resource.Calls);
        Assert.Equal(0, state.Releases);
        resource.CloseActualMemoryChild();
        await state.Use.RetryCloseAsync(token);
        Assert.Equal(1, resource.Calls);
        Assert.Equal(1, state.Releases);
    }

    [Fact]
    public async Task Source_validation_keeps_its_primary_and_exact_failed_guard_until_actual_ack()
    {
        var primary = new SpaceClaimException("memory.source_changed");
        var close = new IOException("memory source-validation guard close");
        var failedGuard = new AuditedGuard(close);
        var state = new MemoryUse(new CloseGuard([]), (_, retainUnknown, _) =>
        {
            try { failedGuard.Dispose(); }
            catch (Exception cleanup)
            {
                retainUnknown(failedGuard, cleanup);
                throw new SpacesFailureAggregateException(new SpacesFailureFacts(primary, [cleanup],
                    SpacesFailurePhase.Unknown, "memory.source_validation_failed"));
            }
            throw new InvalidOperationException("memory guard was expected to fail");
        });
        bool callbackEntered = false;
        SpacesFailureAggregateException failure = Assert.Throws<SpacesFailureAggregateException>(() =>
        {
            state.Use.RequireSourceOperation(new NeverOperation(), TestContext.Current.CancellationToken);
            callbackEntered = true;
        });
        Assert.Same(primary, failure.FailureFacts.PrimaryFailure);
        Assert.Same(close, Assert.Single(failure.FailureFacts.CleanupFailures));
        Assert.False(callbackEntered);
        Assert.True(state.Use.CloseFailed);
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(() => state.Use.DisposeAsync().AsTask());
        Assert.Equal(0, state.Releases);
        Assert.Equal(1, failedGuard.Calls);
        Assert.Contains(state.Use.CloseFailureHistory, error => ReferenceEquals(error, failure));
        Assert.Contains(state.Use.CloseFailureHistory, error => ReferenceEquals(error, close));
        failedGuard.CloseActualMemoryChild();
        await state.Use.RetryCloseAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, state.Releases);
        Assert.Equal(1, failedGuard.Calls);
    }

    private static RootIdentity Identity(int value) => new(1, value.ToString("X32", CultureInfo.InvariantCulture));
    private static JsonRootClaimCoordinator Coordinator(NeverResolve resolver) => new(
        new SpaceRegistryLocation(@"T:\unused\software-test", "S-1-5-21-1"), resolver,
        Guid.Parse("11111111-1111-4111-8111-111111111111"));

    private sealed class MemoryUse
    {
        internal int Releases { get; private set; }
        internal AdmittedSoftwarePublicationUse Use { get; }
        internal MemoryUse(IRootIdentityHandle guard,
            Func<IManagedSpaceOperation, Action<IDisposable, Exception>, CancellationToken, SoftwarePublicationSource>? source = null)
        {
            var role = new SoftwarePublicationRole(
                new(Identity(1), @"T:\memory\data", [], true),
                new(Identity(2), @"T:\memory\data\software", [Identity(1)], true));
            Use = new(Guid.Parse("22222222-2222-4222-8222-222222222222"),
                WriterSessionReference.ForManaged(new SpaceId(Guid.Parse("33333333-3333-4333-8333-333333333333")),
                    Guid.Parse("44444444-4444-4444-8444-444444444444"), Guid.Parse("55555555-5555-4555-8555-555555555555")),
                new NeverResolve(), (expected, retained, _, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (expected is null) retained.Add(guard);
                    return role;
                }, source ?? ((_, _, _) => throw new InvalidOperationException("memory source callback must not run")),
                () => Releases++, _ => { });
            Use.Initialize(TestContext.Current.CancellationToken);
        }
    }

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        internal int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath)
        { Calls++; throw new InvalidOperationException("unexpected native lookup"); }
    }
    private sealed class NeverLease : IRootClaimLease
    {
        internal int MetadataReads { get; private set; }
        public SpaceContext Context { get { MetadataReads++; throw new InvalidOperationException("unexpected context read"); } }
        public RootClaimLeaseReference Reference { get { MetadataReads++; throw new InvalidOperationException("unexpected reference read"); } }
        public void Dispose() => throw new InvalidOperationException("not owned");
        public ValueTask DisposeAsync() => throw new InvalidOperationException("not owned");
    }
    private sealed class NeverOperation : IManagedSpaceOperation
    {
        public Guid OperationId => throw new InvalidOperationException("memory metadata is not authority");
        public ManagedWorkRootPurpose Purpose => throw new InvalidOperationException("memory metadata is not authority");
        public RootIdentitySnapshot Root => throw new InvalidOperationException("memory metadata is not authority");
        public void Dispose() => throw new InvalidOperationException("not owned");
        public ValueTask DisposeAsync() => throw new InvalidOperationException("not owned");
    }
    private sealed class SuccessfulResource(List<string> events) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() { events.Add("resources"); return ValueTask.CompletedTask; }
    }
    private sealed class StageGateResource(SemaphoreSlim gate) : IAsyncDisposable, ISoftwarePublicationCloseAcknowledgement
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SoftwarePublicationCloseConfirmed { get; private set; }
        public async ValueTask DisposeAsync()
        {
            Started.TrySetResult();
            await gate.WaitAsync(TestContext.Current.CancellationToken);
            try { SoftwarePublicationCloseConfirmed = true; }
            finally { gate.Release(); }
        }
    }
    private sealed class ControlledFaultResource(Exception failure) : IAsyncDisposable, ISoftwarePublicationCloseAcknowledgement
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }
        public bool SoftwarePublicationCloseConfirmed { get; private set; }
        internal void CloseActualMemoryChild() => SoftwarePublicationCloseConfirmed = true;
        public async ValueTask DisposeAsync()
        {
            Calls++; Started.TrySetResult();
            await Continue.Task;
            throw failure;
        }
    }
    private sealed class PrematureResource : IAsyncDisposable, ISoftwarePublicationCloseAcknowledgement
    {
        internal int Calls { get; private set; }
        public bool SoftwarePublicationCloseConfirmed { get; private set; }
        internal void CloseActualMemoryChild() => SoftwarePublicationCloseConfirmed = true;
        public ValueTask DisposeAsync() { Calls++; return ValueTask.CompletedTask; }
    }
    private class NoopAfterFailureResource(Exception failure) : IAsyncDisposable
    {
        internal int Calls { get; private set; }
        internal bool DisposedFlag { get; private set; }
        internal bool ActualChildClosed { get; private protected set; }
        public ValueTask DisposeAsync()
        {
            Calls++;
            if (DisposedFlag) return ValueTask.CompletedTask;
            DisposedFlag = true;
            return ValueTask.FromException(failure);
        }
    }
    private sealed class AuditedResource(Exception failure) : NoopAfterFailureResource(failure), ISoftwarePublicationCloseAcknowledgement
    {
        public bool SoftwarePublicationCloseConfirmed => ActualChildClosed;
        internal void CloseActualMemoryChild() => ActualChildClosed = true;
    }
    private class CloseGuard(List<string> events, Exception? failure = null) : IRootIdentityHandle
    {
        private bool _disposedFlag;
        internal int Calls { get; private set; }
        internal bool ActualChildClosed { get; private protected set; }
        public RootIdentitySnapshot Snapshot { get; } = new(Identity(2), @"T:\memory\data\software", [Identity(1)], true);
        public void Dispose()
        {
            Calls++;
            if (_disposedFlag) return;
            _disposedFlag = true;
            if (failure is not null) throw failure;
            ActualChildClosed = true; events.Add("guard");
        }
    }
    private sealed class AuditedGuard(Exception failure) : CloseGuard([], failure), ISoftwarePublicationCloseAcknowledgement
    {
        public bool SoftwarePublicationCloseConfirmed => ActualChildClosed;
        internal void CloseActualMemoryChild() => ActualChildClosed = true;
    }
}
