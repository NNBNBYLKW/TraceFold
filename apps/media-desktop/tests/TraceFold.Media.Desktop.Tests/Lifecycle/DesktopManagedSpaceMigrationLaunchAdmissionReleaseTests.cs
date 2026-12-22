using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class
    DesktopManagedSpaceMigrationLaunchAdmissionReleaseTests
{
    [Fact]
    public async Task Same_root_reentry_cannot_release_the_retained_unknown_hold()
    {
        var lifetime = new DesktopManagedSpaceMaintenanceLifetime();
        SpaceContext context = Context();
        var sourceLease = new FakeRootClaimLease(
            context,
            new RootClaimLeaseReference(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                context.DataRoot.Identity));
        var prompt = new BlockingUnknownReviewPrompt();
        int releaseCalls = 0;
        var root = new DesktopManagedSpaceMigrationRoot(
            new AppDataPaths(
                @"T:\unused\root-release-parent",
                @"T:\unused\root-release-parent\media.db",
                @"T:\unused\root-release-parent\logs",
                @"T:\unused\root-release-parent\work"),
            sourceLease,
            new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(
                    @"T:\unused\root-release-registry",
                    "S-1-5-21-1-2-3-1001"),
                new UnexpectedIdentityResolver(),
                Guid.NewGuid()),
            lifetime,
            prompt,
            activateSourceHost: (_, _) => Task.CompletedTask,
            releaseLaunchAdmission: releaseConfirmed =>
            {
                if (releaseConfirmed)
                    Interlocked.Increment(ref releaseCalls);
                return ValueTask.CompletedTask;
            },
            inspectBeginEligibility: _ =>
                ValueTask.FromResult(
                    ManagedSpaceRelocationBeginEligibility.Ready));
        var request = new ManagedSpaceMigrationRequest(
            @"T:\unused\root-release-target",
            "migration");

        Task<ManagedSpaceMigrationResult> first =
            root.RelocateAsync(request, CancellationToken.None);
        await prompt.Entered.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        InvalidOperationException rejected =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => root.RelocateAsync(
                    request,
                    CancellationToken.None));
        Assert.Equal(
            "space.migration.root.already_running",
            rejected.Message);
        Assert.True(root.IsRunning);
        Assert.Equal(1, prompt.CallCount);
        Assert.Equal(0, releaseCalls);

        prompt.CompleteAsUnknown();
        await Assert.ThrowsAsync<IOException>(async () => await first);
        Assert.True(root.IsRunning);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => root.RelocateAsync(
                request,
                CancellationToken.None));
        Assert.Equal(1, prompt.CallCount);
        Assert.Equal(0, releaseCalls);
        await lifetime.DisposeAsync();
    }

    [Fact]
    public void Completed_result_or_explicit_preflight_can_release_admission()
    {
        var completed = new ManagedSpaceMigrationResult(
            ManagedSpaceMigrationOutcome.Completed,
            Review: null!,
            Receipt(true, true));
        var declined = new ManagedSpaceMigrationPreflightDeclinedException(
            "space.migration.declined");
        var invalid = OperationFailure(
            ManagedSpaceMigrationPhase.ValidateRequest,
            Receipt(null, null));
        ManagedSpaceMigrationServiceException probe =
            ManagedSpaceMigrationErrorCode.BeginProbeFailure(
                new IOException("supplied registry lock"));

        Assert.True(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(completed, null));
        Assert.True(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(null, declined));
        Assert.True(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(null, invalid));
        Assert.True(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(null, probe));
    }

    [Fact]
    public async Task Preflight_cancel_releases_the_guard_and_can_be_requested_again()
    {
        var lifetime = new DesktopManagedSpaceMaintenanceLifetime();
        SpaceContext context = Context();
        var sourceLease = new FakeRootClaimLease(
            context,
            new RootClaimLeaseReference(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                context.DataRoot.Identity));
        var prompt = new DeclineBeginPrompt();
        int releaseCalls = 0;
        var root = new DesktopManagedSpaceMigrationRoot(
            new AppDataPaths(
                @"T:\unused\cancel-first-parent",
                @"T:\unused\cancel-first-parent\media.db",
                @"T:\unused\cancel-first-parent\logs",
                @"T:\unused\cancel-first-parent\work"),
            sourceLease,
            new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(
                    @"T:\unused\cancel-first-registry",
                    "S-1-5-21-1-2-3-1001"),
                new UnexpectedIdentityResolver(),
                Guid.NewGuid()),
            lifetime,
            prompt,
            activateSourceHost: (_, _) => Task.CompletedTask,
            releaseLaunchAdmission: releaseConfirmed =>
            {
                Assert.True(releaseConfirmed);
                Interlocked.Increment(ref releaseCalls);
                return ValueTask.CompletedTask;
            },
            inspectBeginEligibility: _ =>
                ValueTask.FromResult(
                    ManagedSpaceRelocationBeginEligibility.Ready));
        var request = new ManagedSpaceMigrationRequest(
            @"T:\unused\cancel-first-target",
            "migration");

        await Assert.ThrowsAsync<
            ManagedSpaceMigrationPreflightDeclinedException>(
            () => root.RelocateAsync(
                request,
                CancellationToken.None));
        Assert.False(root.IsRunning);
        Assert.Equal(1, prompt.CallCount);
        Assert.Equal(1, releaseCalls);

        await Assert.ThrowsAsync<
            ManagedSpaceMigrationPreflightDeclinedException>(
            () => root.RelocateAsync(
                request,
                CancellationToken.None));
        Assert.False(root.IsRunning);
        Assert.Equal(2, prompt.CallCount);
        Assert.Equal(2, releaseCalls);
        await lifetime.DisposeAsync();
    }

    [Fact]
    public async Task
        Begin_probe_failure_releases_the_root_for_a_later_attempt()
    {
        var lifetime = new DesktopManagedSpaceMaintenanceLifetime();
        SpaceContext context = Context();
        var sourceLease = new FakeRootClaimLease(
            context,
            new RootClaimLeaseReference(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                context.DataRoot.Identity));
        var prompt = new DeclineBeginPrompt();
        int preflightCalls = 0;
        int releaseCalls = 0;
        var root = new DesktopManagedSpaceMigrationRoot(
            new AppDataPaths(
                @"T:\unused\probe-retry-parent",
                @"T:\unused\probe-retry-parent\media.db",
                @"T:\unused\probe-retry-parent\logs",
                @"T:\unused\probe-retry-parent\work"),
            sourceLease,
            new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(
                    @"T:\unused\probe-retry-registry",
                    "S-1-5-21-1-2-3-1001"),
                new UnexpectedIdentityResolver(),
                Guid.NewGuid()),
            lifetime,
            prompt,
            activateSourceHost: (_, _) => Task.CompletedTask,
            releaseLaunchAdmission: releaseConfirmed =>
            {
                Assert.True(releaseConfirmed);
                Interlocked.Increment(ref releaseCalls);
                return ValueTask.CompletedTask;
            },
            inspectBeginEligibility: _ =>
            {
                if (Interlocked.Increment(ref preflightCalls) == 1)
                {
                    throw new IOException(
                        "supplied transient registry lock");
                }

                return ValueTask.FromResult(
                    ManagedSpaceRelocationBeginEligibility.Ready);
            });
        var request = new ManagedSpaceMigrationRequest(
            @"T:\unused\probe-retry-target",
            "migration");

        ManagedSpaceMigrationServiceException probe =
            await Assert.ThrowsAsync<
                ManagedSpaceMigrationServiceException>(
                () => root.RelocateAsync(
                    request,
                    CancellationToken.None));
        Assert.Equal(
            ManagedSpaceMigrationErrorCode.PreflightUnavailable,
            probe.Code);
        Assert.Equal(
            ManagedSpaceMigrationPhase.ValidateRequest,
            probe.Phase);
        Assert.IsType<IOException>(probe.PrimaryFailure);
        Assert.False(root.IsRunning);
        Assert.Equal(0, prompt.CallCount);
        Assert.Equal(1, releaseCalls);

        await Assert.ThrowsAsync<
            ManagedSpaceMigrationPreflightDeclinedException>(
            () => root.RelocateAsync(
                request,
                CancellationToken.None));
        Assert.False(root.IsRunning);
        Assert.Equal(1, prompt.CallCount);
        Assert.Equal(2, releaseCalls);
        await lifetime.DisposeAsync();
    }

    [Fact]
    public void Confirmed_maintenance_release_can_release_admission()
    {
        ManagedSpaceMigrationServiceException completedCleanup =
            OperationFailure(
                ManagedSpaceMigrationPhase.BeginMaintenance,
                Receipt(maintenanceReleased: true, journalFinalized: true));

        Assert.True(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(
                    null,
                    completedCleanup));
    }

    [Fact]
    public void Unknown_or_incomplete_cleanup_keeps_admission()
    {
        ManagedSpaceMigrationServiceException unknownState =
            OperationFailure(
                ManagedSpaceMigrationPhase.CopyFiles,
                Receipt(maintenanceReleased: true, journalFinalized: false));
        ManagedSpaceMigrationServiceException cleanupUnknown =
            OperationFailure(
                ManagedSpaceMigrationPhase.BeginMaintenance,
                Receipt(maintenanceReleased: true, journalFinalized: true),
                new IOException("maintenance close unknown"));
        ManagedSpaceMigrationServiceException sealUnknown =
            OperationFailure(
                ManagedSpaceMigrationPhase.SealAdmission,
                Receipt(null, null));

        Assert.False(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(null, unknownState));
        Assert.False(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(null, cleanupUnknown));
        Assert.False(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(null, sealUnknown));
        Assert.False(
            DesktopManagedSpaceMigrationRoot
                .IsLaunchAdmissionReleaseConfirmed(
                    null,
                    new InvalidOperationException("untyped failure")));
    }

    private static ManagedSpaceMigrationServiceException OperationFailure(
        ManagedSpaceMigrationPhase phase,
        ManagedSpaceMigrationReceipt receipt,
        params Exception[] cleanupFailures) =>
        new(
            ManagedSpaceMigrationErrorCode.Failed,
            phase,
            receipt,
            new InvalidOperationException("primary failure"),
            cleanupFailures);

    private static ManagedSpaceMigrationReceipt Receipt(
        bool? maintenanceReleased,
        bool? journalFinalized) =>
        new(
            MigrationId: null,
            SpaceId: null,
            Ownership: ManagedSpaceMaintenanceOwnership.Unknown,
            SourceContext: null,
            TargetContext: null,
            SourceDrained: null,
            SourceLeaseReleased: null,
            TargetWritersClosed: null,
            TargetActivated: null,
            MaintenanceReleased: maintenanceReleased,
            JournalFinalized: journalFinalized,
            KnownOwnedPaths: []);

    private static SpaceContext Context()
    {
        var spaceId = new SpaceId(Guid.NewGuid());
        var identity = new RootIdentity(1, new string('1', 32));
        return new SpaceContext(
            new SpaceDescriptor(spaceId, "Migration release test"),
            new RootIdentitySnapshot(
                identity,
                @"T:\unused\root-release-source",
                [],
                ancestryVerified: true),
            new string('A', 64));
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

    private sealed class UnexpectedIdentityResolver
        : ISpaceRootIdentityResolver
    {
        public IRootIdentityHandle Resolve(string directoryPath)
        {
            _ = directoryPath;
            throw new InvalidOperationException(
                "root identity resolution is outside this fake");
        }
    }

    private sealed class BlockingUnknownReviewPrompt
        : IManagedSpaceMigrationReviewPrompt
    {
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _callCount;

        public Task Entered => _entered.Task;
        public int CallCount => Volatile.Read(ref _callCount);

        public async Task<bool> ConfirmMaintenanceBeginAsync(
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            _entered.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            throw new IOException("maintenance begin outcome unknown");
        }

        public Task<ManagedSpaceMigrationDecision> ReviewAsync(
            ManagedSpaceMigrationReview review,
            CancellationToken cancellationToken)
        {
            _ = review;
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException();
        }

        public Task<bool> ConfirmSourceReopenAsync(
            ManagedSpaceMigrationReview review,
            ManagedSpaceMigrationReceipt receipt,
            CancellationToken cancellationToken)
        {
            _ = review;
            _ = receipt;
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException();
        }

        public void CompleteAsUnknown() => _release.TrySetResult();
    }

    private sealed class DeclineBeginPrompt
        : IManagedSpaceMigrationReviewPrompt
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public Task<bool> ConfirmMaintenanceBeginAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _callCount);
            return Task.FromResult(false);
        }

        public Task<ManagedSpaceMigrationDecision> ReviewAsync(
            ManagedSpaceMigrationReview review,
            CancellationToken cancellationToken)
        {
            _ = review;
            _ = cancellationToken;
            throw new NotSupportedException();
        }

        public Task<bool> ConfirmSourceReopenAsync(
            ManagedSpaceMigrationReview review,
            ManagedSpaceMigrationReceipt receipt,
            CancellationToken cancellationToken)
        {
            _ = review;
            _ = receipt;
            _ = cancellationToken;
            throw new NotSupportedException();
        }
    }
}
