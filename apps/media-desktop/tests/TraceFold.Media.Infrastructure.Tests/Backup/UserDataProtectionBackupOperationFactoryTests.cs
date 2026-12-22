using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class UserDataProtectionBackupOperationFactoryTests
{
    [Fact]
    public async Task Managed_factory_mints_a_direct_child_and_close_preserves_it()
    {
        string fixtureRoot = FixtureRoot();
        string selectedParent = Directory.CreateDirectory(
            Path.Combine(fixtureRoot, "selected")).FullName;
        string outerRoot = Directory.CreateDirectory(
            Path.Combine(selectedParent, ".tracefold-backup-operation"))
            .FullName;
        try
        {
            var operation = new FakeManagedOperation(
                outerRoot,
                ManagedWorkRootPurpose.BackupDestination);
            var operations = new FakeManagedOperations(operation);
            var rootIdentities = new FakeRootIdentityResolver(
                operation.Root.AncestorIdentities[0]);
            var factory =
                new ManagedUserDataProtectionBackupOperationFactory(
                    operations,
                    rootIdentities);

            IUserDataProtectionBackupOperation backup =
                await factory.AcquireAsync(
                    selectedParent,
                    TestContext.Current.CancellationToken);

            Assert.Equal(selectedParent, operations.LastParent);
            Assert.Same(operation, operations.LastOperation);
            Assert.Equal(operation.OperationId, backup.OperationId);
            Assert.Equal(outerRoot, backup.OuterRootDirectory);
            Assert.Null(backup.Close());
            Assert.True(Directory.Exists(outerRoot));
            Assert.Equal(1, operation.DisposeCalls);
        }
        finally
        {
            Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Legacy_factory_uses_the_same_session_backup_root_capability()
    {
        string fixtureRoot = FixtureRoot();
        string selectedParent = Directory.CreateDirectory(
            Path.Combine(fixtureRoot, "selected")).FullName;
        string outerRoot = Directory.CreateDirectory(
            Path.Combine(selectedParent, ".tracefold-legacy-backup"))
            .FullName;
        try
        {
            var operation = new FakeLegacyOperation(
                outerRoot,
                LegacyWorkRootPurpose.BackupDestination);
            var operations = new FakeLegacyOperations(operation);
            var rootIdentities = new FakeRootIdentityResolver(
                operation.Root.AncestorIdentities[0]);
            var factory =
                new LegacyUserDataProtectionBackupOperationFactory(
                    operations,
                    rootIdentities);

            IUserDataProtectionBackupOperation backup =
                await factory.AcquireAsync(
                    selectedParent,
                    TestContext.Current.CancellationToken);

            Assert.Equal(selectedParent, operations.LastParent);
            Assert.Same(operation, operations.LastOperation);
            Assert.Equal(operation.OperationId, backup.OperationId);
            Assert.Equal(outerRoot, backup.OuterRootDirectory);
            Assert.Null(backup.Close());
            Assert.True(Directory.Exists(outerRoot));
            Assert.Equal(1, operation.DisposeCalls);
        }
        finally
        {
            Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Managed_creation_failure_preserves_commit_and_cleanup_facts()
    {
        string owned = Path.Combine(
            Path.GetTempPath(),
            "tracefold-backup-create-failure");
        var primary = new IOException("fixture creation");
        var cleanup = new IOException("fixture cleanup");
        var facts = new SpacesFailureFacts(
            primary,
            [cleanup],
            SpacesFailurePhase.OperationPromotion,
            "writer.operation_promotion_failed",
            "writer.operation_promotion_failed");
        var creationException = new ManagedWorkRootCreationException(
            "operation-promotion",
            reservationCommitted: true,
            promotionCommitted: false,
            knownOwnedPaths: [owned],
            innerException: primary,
            failureFacts: facts);
        var factory =
            new ManagedUserDataProtectionBackupOperationFactory(
                new ThrowingManagedOperations(creationException),
                new FakeRootIdentityResolver(
                    new RootIdentity(2, new string('B', 32))));

        UserDataProtectionBackupException exception =
            await Assert.ThrowsAsync<UserDataProtectionBackupException>(() =>
                factory.AcquireAsync(
                    Path.GetTempPath(),
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(
            UserDataProtectionBackupErrorCode.OperationCreateFailed,
            exception.Failure.Code);
        Assert.Equal("operation-promotion", exception.Failure.Phase);
        Assert.True(exception.Failure.ReservationCommitted);
        Assert.False(exception.Failure.PromotionCommitted);
        Assert.Contains(owned, exception.Failure.KnownOwnedPaths);
        Assert.Same(facts, exception.Failure.SpacesFailureFacts);
        Assert.Same(primary, exception.Failure.PrimaryFailure);
        Assert.Same(creationException, exception.InnerException);
    }

    [Fact]
    public async Task Unavailable_factory_fails_closed_with_a_stable_code()
    {
        var factory =
            new UnavailableUserDataProtectionBackupOperationFactory(
                UserDataProtectionBackupErrorCode
                    .OperationSessionUnavailable);

        UserDataProtectionBackupException exception =
            await Assert.ThrowsAsync<UserDataProtectionBackupException>(
                async () => await factory.AcquireAsync(
                    Path.GetTempPath(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionBackupErrorCode
                .OperationSessionUnavailable,
            exception.Failure.Code);
        Assert.Empty(exception.Failure.KnownOwnedPaths);
        Assert.Null(exception.Failure.OperationId);
    }

    [Fact]
    public async Task Release_failure_is_returned_without_deleting_the_outer_root()
    {
        string fixtureRoot = FixtureRoot();
        string selectedParent = Directory.CreateDirectory(
            Path.Combine(fixtureRoot, "selected")).FullName;
        string outerRoot = Directory.CreateDirectory(
            Path.Combine(selectedParent, ".tracefold-backup-release"))
            .FullName;
        var releaseFailure = new IOException("fixture release");
        try
        {
            var operation = new FakeManagedOperation(
                outerRoot,
                ManagedWorkRootPurpose.BackupDestination,
                releaseFailure);
            var rootIdentities = new FakeRootIdentityResolver(
                operation.Root.AncestorIdentities[0]);
            var factory =
                new ManagedUserDataProtectionBackupOperationFactory(
                    new FakeManagedOperations(operation),
                    rootIdentities);
            IUserDataProtectionBackupOperation backup =
                await factory.AcquireAsync(
                    selectedParent,
                    TestContext.Current.CancellationToken);

            UserDataProtectionBackupCleanupFailure cleanup =
                Assert.IsType<UserDataProtectionBackupCleanupFailure>(
                    backup.Close());

            Assert.Equal(
                UserDataProtectionBackupErrorCode.OperationReleaseFailed,
                cleanup.Code);
            Assert.Same(releaseFailure, cleanup.PrimaryFailure);
            Assert.True(Directory.Exists(outerRoot));
            Assert.Equal(1, operation.DisposeCalls);
        }
        finally
        {
            Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    private static string FixtureRoot() =>
        Directory.CreateDirectory(
            Path.Combine(
                Path.GetTempPath(),
                "tracefold-backup-factory-" + Guid.NewGuid().ToString("N")))
            .FullName;

    private sealed class FakeManagedOperations(
        IManagedSpaceOperation operation) : IManagedSpaceOperations
    {
        public IManagedSpaceOperation? LastOperation { get; private set; }

        public string? LastParent { get; private set; }

        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(
            ManagedWorkRootPurpose purpose,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastParent = existingDestinationParent;
            LastOperation = operation;
            return ValueTask.FromResult(operation);
        }
    }

    private sealed class ThrowingManagedOperations(
        Exception exception) : IManagedSpaceOperations
    {
        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(
            ManagedWorkRootPurpose purpose,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken) =>
            ValueTask.FromException<IManagedSpaceOperation>(exception);
    }

    private sealed class FakeManagedOperation(
        string root,
        ManagedWorkRootPurpose purpose,
        Exception? releaseFailure = null) : IManagedSpaceOperation
    {
        public Guid OperationId { get; } = Guid.NewGuid();

        public ManagedWorkRootPurpose Purpose { get; } = purpose;

        public RootIdentitySnapshot Root { get; } = new(
            new RootIdentity(1, new string('A', 32)),
            root,
            [new RootIdentity(2, new string('B', 32))],
            ancestryVerified: true);

        public int DisposeCalls { get; private set; }

        public void Dispose()
        {
            DisposeCalls++;
            if (releaseFailure is not null)
            {
                throw releaseFailure;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeLegacyOperations(
        ILegacySpaceOperation operation) : ILegacySpaceOperations
    {
        public ILegacySpaceOperation? LastOperation { get; private set; }

        public string? LastParent { get; private set; }

        public ValueTask<ILegacySpaceOperation> CreateOwnedWorkRootAsync(
            LegacyWorkRootPurpose purpose,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ILegacySpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastParent = existingDestinationParent;
            LastOperation = operation;
            return ValueTask.FromResult(operation);
        }
    }

    private sealed class FakeLegacyOperation(
        string root,
        LegacyWorkRootPurpose purpose) : ILegacySpaceOperation
    {
        public Guid OperationId { get; } = Guid.NewGuid();

        public LegacyWorkRootPurpose Purpose { get; } = purpose;

        public RootIdentitySnapshot Root { get; } = new(
            new RootIdentity(1, new string('C', 32)),
            root,
            [new RootIdentity(2, new string('D', 32))],
            ancestryVerified: true);

        public int DisposeCalls { get; private set; }

        public void Dispose() => DisposeCalls++;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRootIdentityResolver(
        RootIdentity identity) : ISpaceRootIdentityResolver
    {
        public IRootIdentityHandle Resolve(string directoryPath)
        {
            string canonical = Path.GetFullPath(directoryPath);
            return new FakeRootIdentityHandle(
                new RootIdentitySnapshot(
                    identity,
                    canonical,
                    [new RootIdentity(identity.VolumeSerialNumber + 1,
                        new string('E', 32))],
                    ancestryVerified: true));
        }
    }

    private sealed class FakeRootIdentityHandle(
        RootIdentitySnapshot snapshot) : IRootIdentityHandle
    {
        public RootIdentitySnapshot Snapshot { get; } = snapshot;

        public void Dispose()
        {
        }
    }
}
