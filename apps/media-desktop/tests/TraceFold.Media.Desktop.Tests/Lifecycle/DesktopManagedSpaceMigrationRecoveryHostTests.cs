using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopManagedSpaceMigrationRecoveryHostTests
{
    [Fact]
    public async Task Source_and_target_activation_accept_one_exact_lease_each()
    {
        int sourceCalls = 0;
        int targetCalls = 0;
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var host = new DesktopManagedSpaceMigrationRecoveryHost(
            lifetime,
            (lease, _) =>
            {
                Assert.NotNull(lease);
                sourceCalls++;
                return Task.CompletedTask;
            },
            (lease, _) =>
            {
                Assert.NotNull(lease);
                targetCalls++;
                return Task.CompletedTask;
            },
            (_, _) => Task.CompletedTask);
        FakeLease source = Lease("source");
        FakeLease target = Lease("target");

        await host.ActivateRecoveredSourceAsync(
            source,
            TestContext.Current.CancellationToken);
        await host.ActivateRecoveredSourceAsync(
            source,
            TestContext.Current.CancellationToken);
        await host.ActivateRecoveredTargetAsync(
            target,
            TestContext.Current.CancellationToken);
        await host.ActivateRecoveredTargetAsync(
            target,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, sourceCalls);
        Assert.Equal(1, targetCalls);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.ActivateRecoveredSourceAsync(
                Lease("other"),
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unconfirmed_close_joins_once_per_known_ownership()
    {
        var oldCalls = new List<ManagedSpaceMaintenanceOwnership>();
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var host = new DesktopManagedSpaceMigrationRecoveryHost(
            lifetime,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (ownership, _) =>
            {
                oldCalls.Add(ownership);
                return Task.CompletedTask;
            });

        await host.CloseUnconfirmedRecoveredHostAsync(
            ManagedSpaceMaintenanceOwnership.Old,
            TestContext.Current.CancellationToken);
        await host.CloseUnconfirmedRecoveredHostAsync(
            ManagedSpaceMaintenanceOwnership.Old,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [ManagedSpaceMaintenanceOwnership.Old],
            oldCalls);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.CloseUnconfirmedRecoveredHostAsync(
                ManagedSpaceMaintenanceOwnership.New,
                TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.CloseUnconfirmedRecoveredHostAsync(
                ManagedSpaceMaintenanceOwnership.Unknown,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Completed_activation_is_never_reclosed_as_unconfirmed()
    {
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var host = new DesktopManagedSpaceMigrationRecoveryHost(
            lifetime,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask);
        await host.ActivateRecoveredTargetAsync(
            Lease("target"),
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.CloseUnconfirmedRecoveredHostAsync(
                ManagedSpaceMaintenanceOwnership.New,
                TestContext.Current.CancellationToken));
    }

    private static FakeLease Lease(string label)
    {
        SpaceId spaceId = new(Guid.NewGuid());
        var root = new RootIdentitySnapshot(
            new RootIdentity(
                1,
                new string(
                    label == "target" ? '3' : '2',
                    32)),
            Path.Combine(@"T:\fixture", label),
            [],
            ancestryVerified: true);
        var context = new SpaceContext(
            new SpaceDescriptor(spaceId, "Fixture"),
            root,
            new string(
                label == "target" ? 'B' : 'A',
                64));
        return new(context);
    }

    private sealed class FakeLease(SpaceContext context)
        : IRootClaimLease
    {
        public SpaceContext Context { get; } = context;
        public RootClaimLeaseReference Reference { get; } = new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            context.SpaceId,
            context.DataRoot.Identity);

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() =>
            ValueTask.CompletedTask;
    }
}
