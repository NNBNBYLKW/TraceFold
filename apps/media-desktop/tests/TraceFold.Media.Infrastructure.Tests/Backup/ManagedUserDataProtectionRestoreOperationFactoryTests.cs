using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class ManagedUserDataProtectionRestoreOperationFactoryTests
{
    [Fact]
    public async Task Ticket_cleans_only_the_owned_child_and_is_single_use()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-d1-operation-" + Guid.NewGuid().ToString("N"));
        string content = Path.Combine(root, "contents");
        Directory.CreateDirectory(content);
        await File.WriteAllTextAsync(
            Path.Combine(content, "staged.db"),
            "fixture",
            TestContext.Current.CancellationToken);
        var operation = new FakeManagedOperation(root);
        var operations = new FakeManagedOperations(operation);
        var factory = new ManagedUserDataProtectionRestoreOperationFactory(
            operations);
        try
        {
            using IUserDataProtectionRestoreOperation ticket =
                await factory.AcquireAsync(
                    TestContext.Current.CancellationToken);

            Assert.Same(operation, operations.LastOperation);
            Assert.Equal(
                ManagedWorkRootPurpose.RestoreStaging,
                operations.LastPurpose);
            Assert.Equal(content, ticket.StagingDirectory);

            ticket.BeginApply();
            UserDataBackupException exception =
                Assert.Throws<UserDataBackupException>(
                    ticket.BeginApply);
            Assert.Equal(
                UserDataProtectionRestoreErrorCode.OperationTicketConsumed,
                exception.Code);

            Assert.Null(ticket.Close());
            Assert.False(Directory.Exists(content));
            Assert.True(Directory.Exists(root));
            Assert.Equal(1, operation.DisposeCalls);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Legacy_factory_uses_the_registered_session_owned_work_root()
    {
        var operation = new FakeLegacyOperation(
            Path.Combine(
                Path.GetTempPath(),
                "tracefold-d1-legacy-" + Guid.NewGuid().ToString("N")));
        var operations = new FakeLegacyOperations(operation);
        var factory = new LegacyUserDataProtectionRestoreOperationFactory(
            operations);

        using IUserDataProtectionRestoreOperation ticket =
            await factory.AcquireAsync(
                TestContext.Current.CancellationToken);

        Assert.Same(operation, operations.LastOperation);
        Assert.Equal(
            LegacyWorkRootPurpose.RestoreStaging,
            operations.LastPurpose);
        Assert.Equal(
            Path.Combine(operation.Root.CanonicalPath, "contents"),
            ticket.StagingDirectory);
        Assert.Null(ticket.Close());
        Assert.Equal(1, operation.DisposeCalls);
    }

    [Fact]
    public async Task Work_root_creation_failure_preserves_reservation_and_owned_paths()
    {
        string owned = Path.Combine(
            Path.GetTempPath(),
            "tracefold-d1-partial-reservation");
        var creationFailure = new ManagedWorkRootCreationException(
            "work_reservation_commit",
            true,
            false,
            [owned],
            new IOException("fixture"));
        var operations = new ThrowingManagedOperations(creationFailure);
        var factory = new ManagedUserDataProtectionRestoreOperationFactory(
            operations);

        UserDataProtectionRestoreOperationException exception =
            await Assert.ThrowsAsync<
                UserDataProtectionRestoreOperationException>(() =>
                factory.AcquireAsync(
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.OperationCreateFailed,
            exception.Code);
        Assert.Equal("work_reservation_commit", exception.Phase);
        Assert.True(exception.ReservationCommitted == true);
        Assert.False(exception.PromotionCommitted == true);
        Assert.Contains(owned, exception.KnownOwnedPaths);
        Assert.Same(creationFailure.FailureFacts, exception.FailureFacts);
    }

    [Fact]
    public async Task Opaque_operation_aggregate_keeps_unknown_primary_attribution()
    {
        var aggregate = new AggregateException(
            new UserDataBackupException(
                "writer.fixture_failure",
                "fixture only"),
            new IOException("fixture cleanup"));
        var factory = new ManagedUserDataProtectionRestoreOperationFactory(
            new ThrowingManagedOperations(aggregate));

        UserDataProtectionRestoreOperationException exception =
            await Assert.ThrowsAsync<
                UserDataProtectionRestoreOperationException>(() =>
                factory.AcquireAsync(
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Same(aggregate, exception.FailureFacts.PrimaryFailure);
        Assert.False(exception.FailureFacts.PrimaryAttributionKnown);
        Assert.Equal(
            SpacesFailurePhase.Unknown,
            exception.FailureFacts.PrimaryPhase);
        Assert.Null(exception.FailureFacts.PrimaryStableCode);
    }

    [Fact]
    public async Task Operation_creation_cancellation_preserves_the_original_oce()
    {
        using var cancellation = new CancellationTokenSource();
        var canceled = new OperationCanceledException(
            "fixture cancellation",
            cancellation.Token);
        var factory = new ManagedUserDataProtectionRestoreOperationFactory(
            new ThrowingManagedOperations(canceled));

        OperationCanceledException exception =
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                factory.AcquireAsync(
                    cancellation.Token).AsTask());

        Assert.Same(canceled, exception);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    private sealed class FakeManagedOperations(
        IManagedSpaceOperation operation) : IManagedSpaceOperations
    {
        public IManagedSpaceOperation? LastOperation { get; private set; }

        public ManagedWorkRootPurpose? LastPurpose { get; private set; }

        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(
            ManagedWorkRootPurpose purpose,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastPurpose = purpose;
            LastOperation = operation;
            return ValueTask.FromResult(operation);
        }

        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeManagedOperation(string root)
        : IManagedSpaceOperation
    {
        public Guid OperationId { get; } = Guid.NewGuid();

        public ManagedWorkRootPurpose Purpose =>
            ManagedWorkRootPurpose.RestoreStaging;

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

    private sealed class ThrowingManagedOperations(
        Exception exception) : IManagedSpaceOperations
    {
        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(
            ManagedWorkRootPurpose purpose,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromException<IManagedSpaceOperation>(exception);
        }

        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeLegacyOperations(
        ILegacySpaceOperation operation) : ILegacySpaceOperations
    {
        public ILegacySpaceOperation? LastOperation { get; private set; }

        public LegacyWorkRootPurpose? LastPurpose { get; private set; }

        public ValueTask<ILegacySpaceOperation> CreateOwnedWorkRootAsync(
            LegacyWorkRootPurpose purpose,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastPurpose = purpose;
            LastOperation = operation;
            return ValueTask.FromResult(operation);
        }

        public ValueTask<ILegacySpaceOperation> CreateOwnedBackupRootAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeLegacyOperation(string root)
        : ILegacySpaceOperation
    {
        public Guid OperationId { get; } = Guid.NewGuid();

        public LegacyWorkRootPurpose Purpose =>
            LegacyWorkRootPurpose.RestoreStaging;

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
}
