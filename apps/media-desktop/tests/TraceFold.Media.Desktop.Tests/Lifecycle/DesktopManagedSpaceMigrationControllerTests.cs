using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Pages;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopManagedSpaceMigrationControllerTests
{
    [Fact]
    public async Task Begin_consent_precedes_service_creation_and_can_retry()
    {
        var sequence = new List<string>();
        int factoryCalls = 0;
        var prompt = new RecordingPrompt(sequence)
        {
            BeginConfirmed = false
        };
        SpaceContext source = SourceContext();
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var controller = new DesktopManagedSpaceMigrationController(
            () =>
            {
                factoryCalls++;
                sequence.Add("service");
                return new RecordingMigrationService(
                    Review(source),
                    DeclinedReceipt(source));
            },
            prompt,
            new RecordingRootClaims(sequence),
            source,
            lifetime,
            (_, _) =>
            {
                sequence.Add("activate-source");
                return Task.CompletedTask;
            });

        await Assert.ThrowsAsync<
            ManagedSpaceMigrationPreflightDeclinedException>(
            () => controller.RelocateAsync(
                Request(),
                TestContext.Current.CancellationToken));

        Assert.Equal(0, factoryCalls);
        Assert.Equal(["begin-consent"], sequence);

        prompt.BeginConfirmed = true;
        ManagedSpaceMigrationResult retry =
            await controller.RelocateAsync(
                Request(),
                TestContext.Current.CancellationToken);

        Assert.Equal(ManagedSpaceMigrationOutcome.Declined, retry.Outcome);
        Assert.Equal(1, factoryCalls);
        Assert.Equal(
            [
                "begin-consent",
                "begin-consent",
                "service",
                "review",
                "reopen-consent"
            ],
            sequence);
    }

    [Fact]
    public async Task
        Ineligible_preflight_prevents_consent_and_service_creation()
    {
        var sequence = new List<string>();
        int factoryCalls = 0;
        SpaceContext source = SourceContext();
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var controller = new DesktopManagedSpaceMigrationController(
            () =>
            {
                factoryCalls++;
                sequence.Add("service");
                return new RecordingMigrationService(
                    Review(source),
                    DeclinedReceipt(source));
            },
            new RecordingPrompt(sequence),
            new RecordingRootClaims(sequence),
            source,
            lifetime,
            (_, _) =>
            {
                sequence.Add("activate-source");
                return Task.CompletedTask;
            },
            _ =>
            {
                sequence.Add("preflight");
                return ValueTask.FromResult(
                    ManagedSpaceRelocationBeginEligibility
                        .OtherWriterPresent);
            });

        ManagedSpaceMigrationServiceException failure =
            await Assert.ThrowsAsync<
                ManagedSpaceMigrationServiceException>(
                () => controller.RelocateAsync(
                    Request(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            ManagedSpaceMigrationErrorCode.OtherWriterPresent,
            failure.Code);
        Assert.Equal(
            ManagedSpaceMigrationPhase.ValidateRequest,
            failure.Phase);
        Assert.Equal(["preflight"], sequence);
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public async Task Ready_preflight_precedes_first_confirmation()
    {
        var sequence = new List<string>();
        SpaceContext source = SourceContext();
        var prompt = new RecordingPrompt(sequence)
        {
            ReviewDecision = ManagedSpaceMigrationDecision.Confirm
        };
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var controller = new DesktopManagedSpaceMigrationController(
            () =>
            {
                sequence.Add("service");
                return new RecordingMigrationService(
                    Review(source),
                    CompletedReceipt(source));
            },
            prompt,
            new RecordingRootClaims(sequence),
            source,
            lifetime,
            (_, _) =>
            {
                sequence.Add("activate-source");
                return Task.CompletedTask;
            },
            _ =>
            {
                sequence.Add("preflight");
                return ValueTask.FromResult(
                    ManagedSpaceRelocationBeginEligibility.Ready);
            });

        ManagedSpaceMigrationResult result =
            await controller.RelocateAsync(
                Request(),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ManagedSpaceMigrationOutcome.Completed,
            result.Outcome);
        Assert.Equal(
            ["preflight", "begin-consent", "service", "review"],
            sequence);
    }

    [Fact]
    public async Task
        Begin_probe_failure_exits_safely_and_a_later_attempt_reaches_confirmation()
    {
        var sequence = new List<string>();
        int preflightCalls = 0;
        int factoryCalls = 0;
        SpaceContext source = SourceContext();
        var prompt = new RecordingPrompt(sequence);
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var controller = new DesktopManagedSpaceMigrationController(
            () =>
            {
                factoryCalls++;
                sequence.Add("service");
                return new RecordingMigrationService(
                    Review(source),
                    DeclinedReceipt(source));
            },
            prompt,
            new RecordingRootClaims(sequence),
            source,
            lifetime,
            (_, _) =>
            {
                sequence.Add("activate-source");
                return Task.CompletedTask;
            },
            _ =>
            {
                sequence.Add("preflight");
                if (Interlocked.Increment(ref preflightCalls) == 1)
                {
                    throw new IOException(
                        "supplied transient registry lock");
                }

                return ValueTask.FromResult(
                    ManagedSpaceRelocationBeginEligibility.Ready);
            });

        ManagedSpaceMigrationServiceException failure =
            await Assert.ThrowsAsync<
                ManagedSpaceMigrationServiceException>(
                () => controller.RelocateAsync(
                    Request(),
                    TestContext.Current.CancellationToken));
        Assert.Equal(
            ManagedSpaceMigrationErrorCode.PreflightUnavailable,
            failure.Code);
        Assert.Equal(
            ManagedSpaceMigrationPhase.ValidateRequest,
            failure.Phase);
        Assert.IsType<IOException>(failure.PrimaryFailure);
        Assert.Equal(
            ["preflight"],
            sequence);
        Assert.Equal(0, factoryCalls);

        ManagedSpaceMigrationResult retry =
            await controller.RelocateAsync(
                Request(),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ManagedSpaceMigrationOutcome.Declined,
            retry.Outcome);
        Assert.Equal(
            [
                "preflight",
                "preflight",
                "begin-consent",
                "service",
                "review",
                "reopen-consent"
            ],
            sequence);
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public async Task Begin_probe_cancellation_is_typed_as_a_safe_cancel()
    {
        var sequence = new List<string>();
        SpaceContext source = SourceContext();
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var original =
            new OperationCanceledException(cancellation.Token);
        var controller = new DesktopManagedSpaceMigrationController(
            () =>
            {
                sequence.Add("service");
                return new RecordingMigrationService(
                    Review(source),
                    DeclinedReceipt(source));
            },
            new RecordingPrompt(sequence),
            new RecordingRootClaims(sequence),
            source,
            lifetime,
            (_, _) =>
            {
                sequence.Add("activate-source");
                return Task.CompletedTask;
            },
            _ =>
            {
                sequence.Add("preflight");
                throw original;
            });

        ManagedSpaceMigrationServiceException failure =
            await Assert.ThrowsAsync<
                ManagedSpaceMigrationServiceException>(
                () => controller.RelocateAsync(
                    Request(),
                    CancellationToken.None));

        Assert.Equal(
            ManagedSpaceMigrationErrorCode.Cancelled,
            failure.Code);
        Assert.Equal(
            ManagedSpaceMigrationPhase.ValidateRequest,
            failure.Phase);
        Assert.Same(original, failure.PrimaryFailure);
        Assert.Equal(["preflight"], sequence);
    }

    [Fact]
    public async Task Confirmed_begin_calls_service_and_review()
    {
        var sequence = new List<string>();
        SpaceContext source = SourceContext();
        var prompt = new RecordingPrompt(sequence)
        {
            ReviewDecision = ManagedSpaceMigrationDecision.Confirm
        };
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var controller = new DesktopManagedSpaceMigrationController(
            () =>
            {
                sequence.Add("service");
                return new RecordingMigrationService(
                    Review(source),
                    CompletedReceipt(source));
            },
            prompt,
            new RecordingRootClaims(sequence),
            source,
            lifetime,
            (_, _) =>
            {
                sequence.Add("activate-source");
                return Task.CompletedTask;
            });

        ManagedSpaceMigrationResult result =
            await controller.RelocateAsync(
                Request(),
                TestContext.Current.CancellationToken);

        Assert.Equal(ManagedSpaceMigrationOutcome.Completed, result.Outcome);
        Assert.Equal(
            ["begin-consent", "service", "review"],
            sequence);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_reopen_controls_source_acquisition(
        bool reopen)
    {
        var sequence = new List<string>();
        SpaceContext source = SourceContext();
        var prompt = new RecordingPrompt(sequence)
        {
            ReopenConfirmed = reopen
        };
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var controller = new DesktopManagedSpaceMigrationController(
            () =>
            {
                sequence.Add("service");
                return new RecordingMigrationService(
                    Review(source),
                    DeclinedReceipt(source));
            },
            prompt,
            new RecordingRootClaims(sequence),
            source,
            lifetime,
            (_, _) =>
            {
                sequence.Add("activate-source");
                return Task.CompletedTask;
            });

        ManagedSpaceMigrationResult result =
            await controller.RelocateAsync(
                Request(),
                TestContext.Current.CancellationToken);

        Assert.Equal(ManagedSpaceMigrationOutcome.Declined, result.Outcome);
        if (reopen)
        {
            Assert.Equal(
                [
                    "begin-consent",
                    "service",
                    "review",
                    "reopen-consent",
                    "acquire-source",
                    "activate-source"
                ],
                sequence);
        }
        else
        {
            Assert.Equal(
                ["begin-consent", "service", "review", "reopen-consent"],
                sequence);
        }
    }

    private static ManagedSpaceMigrationRequest Request() =>
        new(@"T:\fixture\destination", "target");

    private static SpaceContext SourceContext() =>
        new(
            new SpaceDescriptor(
                new SpaceId(
                    Guid.Parse(
                        "11111111-2222-3333-4444-555555555555")),
                "Fixture space"),
            Root(@"T:\fixture\source"),
            new string('C', 64));

    private static RootIdentitySnapshot Root(string path) =>
        new(
            new RootIdentity(
                1,
                "0123456789ABCDEF0123456789ABCDEF"),
            path,
            [],
            ancestryVerified: true);

    private static ManagedSpaceMigrationReview Review(
        SpaceContext source) =>
        new(
            Guid.NewGuid(),
            source.SpaceId,
            source.DataRoot,
            Root(@"T:\fixture\target"),
            source.DescriptorSha256,
            new string('D', 64),
            7,
            new string('E', 64),
            new string('F', 64),
            100,
            new string('1', 64),
            100,
            new string('1', 64),
            ["202610280001_Test"],
            Guid.NewGuid());

    private static ManagedSpaceMigrationReceipt CompletedReceipt(
        SpaceContext source) =>
        Receipt(
            source,
            ManagedSpaceMaintenanceOwnership.New,
            targetActivated: true);

    private static ManagedSpaceMigrationReceipt DeclinedReceipt(
        SpaceContext source) =>
        Receipt(
            source,
            ManagedSpaceMaintenanceOwnership.Old,
            targetActivated: false);

    private static ManagedSpaceMigrationReceipt Receipt(
        SpaceContext source,
        ManagedSpaceMaintenanceOwnership ownership,
        bool targetActivated) =>
        new(
            Review(source).MigrationId,
            source.SpaceId,
            ownership,
            source,
            null,
            SourceDrained: true,
            SourceLeaseReleased: true,
            TargetWritersClosed: true,
            TargetActivated: targetActivated,
            MaintenanceReleased: true,
            JournalFinalized: true,
            KnownOwnedPaths: [],
            OwnershipTransferred:
                ownership == ManagedSpaceMaintenanceOwnership.New,
            SourceHostClosed: true);

    private sealed class RecordingPrompt(List<string> sequence)
        : IManagedSpaceMigrationReviewPrompt
    {
        public bool BeginConfirmed { get; set; } = true;
        public bool ReopenConfirmed { get; init; }
        public ManagedSpaceMigrationDecision ReviewDecision { get; init; } =
            ManagedSpaceMigrationDecision.Decline;

        public Task<bool> ConfirmMaintenanceBeginAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("begin-consent");
            return Task.FromResult(BeginConfirmed);
        }

        public Task<ManagedSpaceMigrationDecision> ReviewAsync(
            ManagedSpaceMigrationReview review,
            CancellationToken cancellationToken)
        {
            _ = review;
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("review");
            return Task.FromResult(ReviewDecision);
        }

        public Task<bool> ConfirmSourceReopenAsync(
            ManagedSpaceMigrationReview review,
            ManagedSpaceMigrationReceipt receipt,
            CancellationToken cancellationToken)
        {
            _ = review;
            _ = receipt;
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("reopen-consent");
            return Task.FromResult(ReopenConfirmed);
        }
    }

    private sealed class RecordingMigrationService(
        ManagedSpaceMigrationReview review,
        ManagedSpaceMigrationReceipt receipt)
        : IManagedSpaceMigrationService
    {
        public async Task<ManagedSpaceMigrationResult> RelocateAsync(
            ManagedSpaceMigrationRequest request,
            Func<ManagedSpaceMigrationReview, CancellationToken, Task<ManagedSpaceMigrationDecision>>
                confirmReviewAsync,
            CancellationToken cancellationToken)
        {
            _ = request;
            await confirmReviewAsync(review, cancellationToken);
            ManagedSpaceMigrationReceipt boundReceipt =
                receipt with { MigrationId = review.MigrationId };
            return new(
                boundReceipt.Ownership
                    == ManagedSpaceMaintenanceOwnership.New
                    ? ManagedSpaceMigrationOutcome.Completed
                    : ManagedSpaceMigrationOutcome.Declined,
                review,
                boundReceipt);
        }
    }

    private sealed class RecordingRootClaims(List<string> sequence)
        : IRootClaimCoordinator
    {
        public ValueTask<IRootClaimLease> AcquireAsync(
            RootClaimRequest request,
            CancellationToken cancellationToken)
        {
            Assert.Equal(RootClaimOperation.OpenExistingSpace, request.Operation);
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("acquire-source");
            SpaceContext context = SourceContext();
            return ValueTask.FromResult<IRootClaimLease>(
                new RecordingLease(context));
        }
    }

    private sealed class RecordingLease(SpaceContext context)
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
