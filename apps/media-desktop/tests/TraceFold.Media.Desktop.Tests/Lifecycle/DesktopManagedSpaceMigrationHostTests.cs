using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopManagedSpaceMigrationHostTests
{
    [Fact]
    public async Task Host_runs_seal_drain_handoff_close_and_activate_in_order()
    {
        var sequence = new List<string>();
        FakeRootClaimLease source = Lease();
        var operations = new RecordingOperations(
            sequence,
            source.Reference);
        var host = new DesktopManagedSpaceMigrationHost(source);
        host.Attach(operations);

        await host.SealSourceAdmissionAsync(
            TestContext.Current.CancellationToken);
        ManagedSpaceMigrationQuiescence drained =
            await host.DrainSourceAsync(
                TestContext.Current.CancellationToken);
        await host.AcknowledgeSourceHandoffAsync(
            source,
            TestContext.Current.CancellationToken);
        await host.CloseSourceAsync(
            TestContext.Current.CancellationToken);
        FakeRootClaimLease target = Lease();
        await host.ActivateTargetAsync(
            target,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            ManagedSpaceMigrationQuiescenceState.Confirmed,
            drained.State);
        Assert.Equal(
            [
                "seal",
                "drain",
                "handoff",
                "close-source",
                "activate-target"
            ],
            sequence);
        Assert.Same(target, operations.LastTargetLease);
    }

    [Fact]
    public async Task Handoff_requires_the_original_lease_object_once()
    {
        FakeRootClaimLease source = Lease();
        var operations = new RecordingOperations(
            sourceLease: source.Reference);
        var host = new DesktopManagedSpaceMigrationHost(source);
        host.Attach(operations);
        await host.SealSourceAdmissionAsync(
            TestContext.Current.CancellationToken);
        await host.DrainSourceAsync(
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.AcknowledgeSourceHandoffAsync(
                Lease(),
                TestContext.Current.CancellationToken));
        await host.AcknowledgeSourceHandoffAsync(
            source,
            TestContext.Current.CancellationToken);
        await host.AcknowledgeSourceHandoffAsync(
            source,
            TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.AcknowledgeSourceHandoffAsync(
                Lease(),
                TestContext.Current.CancellationToken));

        Assert.Equal(1, operations.HandoffCount);
    }

    [Fact]
    public async Task Unknown_quiescence_cannot_open_source_close()
    {
        FakeRootClaimLease source = Lease();
        var operations = new RecordingOperations(
            sourceLease: source.Reference)
        {
            Quiescence = ManagedSpaceMigrationQuiescenceState.Unknown
        };
        var host = new DesktopManagedSpaceMigrationHost(source);
        host.Attach(operations);
        await host.SealSourceAdmissionAsync(
            TestContext.Current.CancellationToken);
        ManagedSpaceMigrationQuiescence result =
            await host.DrainSourceAsync(
                TestContext.Current.CancellationToken);
        await host.AcknowledgeSourceHandoffAsync(
            source,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            ManagedSpaceMigrationQuiescenceState.Unknown,
            result.State);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.CloseSourceAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(0, operations.CloseSourceCount);
    }

    [Fact]
    public async Task Activated_target_is_never_closed_as_unconfirmed_rollback()
    {
        FakeRootClaimLease source = Lease();
        var operations = new RecordingOperations(
            sourceLease: source.Reference);
        var host = new DesktopManagedSpaceMigrationHost(source);
        host.Attach(operations);
        await SealDrainHandoffAndCloseAsync(host, source);
        await host.ActivateTargetAsync(
            Lease(),
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.CloseUnconfirmedTargetAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(0, operations.CloseUnconfirmedTargetCount);
    }

    [Fact]
    public async Task Host_operations_transfer_the_exact_source_lease_once()
    {
        var lease = new RecordingLease(Lease());
        ManagedSpaceLaunchSession session =
            ManagedSpaceLaunchSession.AdoptAcquiredLease(lease);
        var operations = new DesktopManagedSpaceMigrationHostOperations(
            session,
            _ => Task.CompletedTask,
            cancellationToken => Task.FromResult(
                new ManagedSpaceMigrationQuiescence(
                    lease.Reference,
                    ManagedSpaceMigrationQuiescenceState.Confirmed,
                    [])),
            _ => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask);

        await operations.AcknowledgeSourceHandoffAsync(
            lease,
            TestContext.Current.CancellationToken);
        await session.DisposeAsync();

        Assert.Equal(0, lease.DisposeCalls);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => operations.AcknowledgeSourceHandoffAsync(
                lease,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Closed_app_root_lifetime_blocks_maintenance()
    {
        FakeRootClaimLease source = Lease();
        var lifetime = new DesktopManagedSpaceMaintenanceLifetime();
        var host = new DesktopManagedSpaceMigrationHost(
            source,
            lifetime);
        await lifetime.DisposeAsync();

        Assert.Throws<InvalidOperationException>(
            host.EnsureMaintenanceLifetimeActive);
    }

    [Fact]
    public async Task Failed_source_close_is_the_same_joined_task_once()
    {
        FakeRootClaimLease source = Lease();
        var failure = new IOException("source close unknown");
        var operations = new RecordingOperations(
            sourceLease: source.Reference)
        {
            CloseSourceFailure = failure
        };
        var host = new DesktopManagedSpaceMigrationHost(source);
        host.Attach(operations);
        await host.SealSourceAdmissionAsync(
            TestContext.Current.CancellationToken);
        await host.DrainSourceAsync(
            TestContext.Current.CancellationToken);
        await host.AcknowledgeSourceHandoffAsync(
            source,
            TestContext.Current.CancellationToken);

        IOException first = await Assert.ThrowsAsync<IOException>(
            () => host.CloseSourceAsync(
                TestContext.Current.CancellationToken));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        IOException second = await Assert.ThrowsAsync<IOException>(
            () => host.CloseSourceAsync(
                canceled.Token));

        Assert.Same(first, second);
        Assert.Equal(1, operations.CloseSourceCount);
    }

    private static async Task SealDrainHandoffAndCloseAsync(
        DesktopManagedSpaceMigrationHost host,
        IRootClaimLease source)
    {
        await host.SealSourceAdmissionAsync(
            TestContext.Current.CancellationToken);
        await host.DrainSourceAsync(
            TestContext.Current.CancellationToken);
        await host.AcknowledgeSourceHandoffAsync(
            source,
            TestContext.Current.CancellationToken);
        await host.CloseSourceAsync(
            TestContext.Current.CancellationToken);
    }

    private static FakeRootClaimLease Lease()
    {
        SpaceId spaceId = new(Guid.NewGuid());
        var root = new RootIdentitySnapshot(
            new RootIdentity(
                1,
                "0123456789ABCDEF0123456789ABCDEF"),
            @"T:\fixture\space",
            [],
            ancestryVerified: true);
        var context = new SpaceContext(
            new SpaceDescriptor(spaceId, "Fixture space"),
            root,
            new string('A', 64));
        return new FakeRootClaimLease(
            context,
            new RootClaimLeaseReference(
                Guid.NewGuid(),
                Guid.NewGuid(),
                spaceId,
                root.Identity));
    }

    private sealed class RecordingOperations(
        List<string>? sequence = null,
        RootClaimLeaseReference? sourceLease = null)
        : IDesktopManagedSpaceMigrationHostOperations
    {
        public ManagedSpaceMigrationQuiescenceState Quiescence
        {
            get;
            init;
        } = ManagedSpaceMigrationQuiescenceState.Confirmed;

        public int HandoffCount { get; private set; }
        public int CloseSourceCount { get; private set; }
        public int CloseUnconfirmedTargetCount { get; private set; }
        public IRootClaimLease? LastTargetLease { get; private set; }
        public Exception? CloseSourceFailure { get; init; }

        public Task SealSourceAdmissionAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence?.Add("seal");
            return Task.CompletedTask;
        }

        public Task<ManagedSpaceMigrationQuiescence> DrainSourceAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence?.Add("drain");
            return Task.FromResult(
                new ManagedSpaceMigrationQuiescence(
                    sourceLease
                        ?? throw new InvalidOperationException(
                            "Fixture source lease is unavailable."),
                    Quiescence,
                    []));
        }

        public Task AcknowledgeSourceHandoffAsync(
            IRootClaimLease sourceLease,
            CancellationToken cancellationToken)
        {
            _ = sourceLease;
            cancellationToken.ThrowIfCancellationRequested();
            HandoffCount++;
            sequence?.Add("handoff");
            return Task.CompletedTask;
        }

        public Task CloseSourceAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CloseSourceCount++;
            sequence?.Add("close-source");
            return CloseSourceFailure is null
                ? Task.CompletedTask
                : Task.FromException(CloseSourceFailure);
        }

        public Task ActivateTargetAsync(
            IRootClaimLease targetLease,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastTargetLease = targetLease;
            sequence?.Add("activate-target");
            return Task.CompletedTask;
        }

        public Task CloseUnconfirmedTargetAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CloseUnconfirmedTargetCount++;
            sequence?.Add("close-unconfirmed-target");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRootClaimLease(
        SpaceContext context,
        RootClaimLeaseReference reference) : IRootClaimLease
    {
        public SpaceContext Context { get; } = context;
        public RootClaimLeaseReference Reference { get; } = reference;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingLease(IRootClaimLease inner)
        : IRootClaimLease
    {
        public int DisposeCalls { get; private set; }
        public SpaceContext Context => inner.Context;
        public RootClaimLeaseReference Reference => inner.Reference;

        public void Dispose()
        {
            DisposeCalls++;
            inner.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return inner.DisposeAsync();
        }
    }
}
