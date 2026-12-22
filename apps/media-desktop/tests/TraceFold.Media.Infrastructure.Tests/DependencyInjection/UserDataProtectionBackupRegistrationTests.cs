using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Settings;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.DependencyInjection;

public sealed class UserDataProtectionBackupRegistrationTests
{
    [Fact]
    public async Task Missing_live_session_registers_a_fail_closed_factory()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-backup-registration-" + Guid.NewGuid().ToString("N"));
        var services = new ServiceCollection();
        services.AddMediaInfrastructureWithPaths(Paths(root));
        using ServiceProvider provider = services.BuildServiceProvider();

        IUserDataProtectionBackupOperationFactory factory =
            provider.GetRequiredService<
                IUserDataProtectionBackupOperationFactory>();

        Assert.IsType<
            UnavailableUserDataProtectionBackupOperationFactory>(factory);
        UserDataProtectionBackupException exception =
            await Assert.ThrowsAsync<UserDataProtectionBackupException>(
                async () => await factory.AcquireAsync(
                    root,
                    TestContext.Current.CancellationToken));
        Assert.Equal(
            UserDataProtectionBackupErrorCode
                .OperationSessionUnavailable,
            exception.Failure.Code);
    }

    [Fact]
    public async Task Managed_registration_reuses_the_live_operations_owner()
    {
        var fixture = new ManagedSettingsFixture();
        AppDataPaths paths = Paths(fixture.Root);
        string selectedParent = Directory.CreateDirectory(
            Path.Combine(
                Path.GetTempPath(),
                "tracefold-backup-registration-parent-"
                + Guid.NewGuid().ToString("N")))
            .FullName;
        string outerRoot = Directory.CreateDirectory(
            Path.Combine(
                selectedParent,
                ".tracefold-backup-registration-root"))
            .FullName;
        var lease = new OperationsLease(fixture.Context, outerRoot);
        var services = new ServiceCollection();
        services.AddSingleton<IRootIdentityProbe>(fixture);
        services.AddMediaManagedSpaceInfrastructure(paths, lease);
        using ServiceProvider provider = services.BuildServiceProvider();
        try
        {
            IUserDataProtectionBackupOperationFactory factory =
                provider.GetRequiredService<
                    IUserDataProtectionBackupOperationFactory>();

            Assert.IsType<
                ManagedUserDataProtectionBackupOperationFactory>(factory);
            IUserDataProtectionBackupOperation operation =
                await factory.AcquireAsync(
                    selectedParent,
                    TestContext.Current.CancellationToken);

            Assert.Equal(1, lease.CreateBackupCalls);
            Assert.Equal(selectedParent, lease.LastParent);
            Assert.Equal(outerRoot, operation.OuterRootDirectory);
            Assert.Null(operation.Close());
            Assert.Equal(1, lease.LastOperation!.DisposeCalls);
            Assert.True(Directory.Exists(outerRoot));
        }
        finally
        {
            Directory.Delete(selectedParent, recursive: true);
        }
    }

    private static AppDataPaths Paths(string root) =>
        new(
            root,
            Path.Combine(
                root,
                SpaceDescriptorContract.DatabaseDirectory,
                "space.db"),
            Path.Combine(
                root,
                SpaceDescriptorContract.LogsDirectory),
            Path.Combine(
                root,
                SpaceDescriptorContract.WorkDirectory));

    private sealed class OperationsLease(
        SpaceContext context,
        string outerRoot)
        : IRootClaimLease, IManagedSpaceOperations
    {
        public int CreateBackupCalls { get; private set; }

        public string? LastParent { get; private set; }

        public Operation? LastOperation { get; private set; }

        public SpaceContext Context => context;

        public RootClaimLeaseReference Reference { get; } =
            new(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                context.DataRoot.Identity);

        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(
            ManagedWorkRootPurpose purpose,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CreateBackupCalls++;
            LastParent = existingDestinationParent;
            LastOperation = new Operation(outerRoot);
            return ValueTask.FromResult<IManagedSpaceOperation>(
                LastOperation);
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Operation(string root) : IManagedSpaceOperation
    {
        public Guid OperationId { get; } = Guid.NewGuid();

        public ManagedWorkRootPurpose Purpose =>
            ManagedWorkRootPurpose.BackupDestination;

        public RootIdentitySnapshot Root { get; } = new(
            new RootIdentity(1, new string('A', 32)),
            root,
            [new RootIdentity(2, new string('B', 32))],
            ancestryVerified: true);

        public int DisposeCalls { get; private set; }

        public void Dispose() => DisposeCalls++;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
