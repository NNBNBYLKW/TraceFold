using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

public sealed class ManagedSpaceRelocationRecoveryFactoryPureTests
{
    [Fact]
    public async Task Construction_and_selection_are_inert_and_dispose_of_an_unbegun_receiver_does_not_open_a_namespace()
    {
        var resolver = new NeverResolve();
        var verifier = new NeverVerify();
        var factory = Factory(resolver, verifier);
        IManagedSpaceRelocationRecovery receiver = factory.Create(Selector());
        Assert.Equal(Selector().MigrationId, receiver.ReadReceipt().MigrationId);
        Assert.Equal(Guid.Empty, receiver.ReadReceipt().RecoveryEpoch);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.Unknown, receiver.ReadReceipt().Ownership);
        Assert.False(receiver.ReadReceipt().CheckpointValidated == true);
        await receiver.DisposeAsync();
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task One_factory_retains_the_actual_pending_receiver_and_rejects_a_different_selection_for_that_migration()
    {
        var resolver = new NeverResolve();
        var verifier = new NeverVerify();
        var factory = Factory(resolver, verifier);
        IManagedSpaceRelocationRecovery first = factory.Create(Selector());
        Assert.Same(first, factory.Create(Selector()));
        var changed = new ManagedSpaceRecoverySelector(Selector().MigrationId, Selector().MaintenanceEpoch, new string('B', 64));
        var error = Assert.Throws<ManagedSpaceRelocationRecoveryException>(() => factory.Create(changed));
        Assert.Equal(ManagedSpaceRecoveryErrorCode.LiveForeignWriter, error.Code);
        Assert.Null(error.Facts);
        await first.DisposeAsync();
        IManagedSpaceRelocationRecovery later = factory.Create(changed);
        Assert.NotSame(first, later);
        await later.DisposeAsync();
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task Precancelled_admission_preserves_the_token_and_never_calls_native_or_database_dependencies()
    {
        var resolver = new NeverResolve();
        var verifier = new NeverVerify();
        IManagedSpaceRelocationRecovery receiver = Factory(resolver, verifier).Create(Selector());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            receiver.BeginAsync(cancellation.Token).AsTask());
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, verifier.Calls);
        await receiver.DisposeAsync();
    }

    private static ManagedSpaceRecoverySelector Selector() => new(
        Guid.Parse("11111111-1111-4111-8111-111111111111"), Guid.Parse("22222222-2222-4222-8222-222222222222"), new string('A', 64));
    private static ManagedSpaceRelocationRecoveryFactory Factory(NeverResolve resolver, NeverVerify verifier) => new(
        new JsonRootClaimCoordinator(new SpaceRegistryLocation(@"T:\explicit-recovery-fixture", "S-1-5-21-1-2-3-1001"),
            resolver, Guid.Parse("33333333-3333-4333-8333-333333333333")), verifier);

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        public int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath)
        { Calls++; throw new InvalidOperationException("test.no_native_or_namespace_call_expected"); }
    }
    private sealed class NeverVerify : IUserDataRelocationRecoveryDatabaseVerifier
    {
        public int Calls { get; private set; }
        private Exception Unexpected() { Calls++; return new InvalidOperationException("test.no_database_call_expected"); }
        public Task<UserDataRelocationRecoverySourceSnapshotEvidence> VerifySourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse, IManagedSpaceRelocationRecoveryData data, long expectedLength,
            string expectedSha256, CancellationToken cancellationToken) => throw Unexpected();
        public Task<UserDataRelocationRecoverySourceSnapshotEvidence> CaptureSourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse, IManagedSpaceRelocationRecoveryData data,
            CancellationToken cancellationToken) => throw Unexpected();
        public Task<UserDataRelocationRecoveryTargetResetEvidence> ResetTargetFromOwnedSourceSnapshotAsync(
            IManagedSpaceRecoveryUse recoveryUse, IManagedSpaceRelocationRecoveryData data,
            ManagedSpaceRelocationRecoveryFacts expected, CancellationToken cancellationToken) => throw Unexpected();
        public Task<UserDataRelocationRecoveryDatabaseEvidence> VerifyAsync(IManagedSpaceRecoveryUse recoveryUse,
            IManagedSpaceRelocationRecoveryData data, ManagedSpaceRelocationRecoveryFacts expected,
            CancellationToken cancellationToken) => throw Unexpected();
    }
}
