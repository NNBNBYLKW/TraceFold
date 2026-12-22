using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Pages;
using Xunit;
using Listing = TraceFold.Media.Application.Spaces.ManagedSpaceRelocationRecoverySummary;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopManagedSpaceMigrationRecoveryControllerTests
{
    [Fact]
    public async Task Discovery_is_read_only_and_does_not_start_recovery()
    {
        var sequence = new List<string>();
        Listing listing = SummaryFrom();
        var service = new RecordingService(sequence)
        {
            Listed = [listing]
        };
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var controller = new DesktopManagedSpaceMigrationRecoveryController(
            () =>
            {
                sequence.Add("service");
                return service;
            },
            new RecordingPrompt(sequence),
            lifetime);

        IReadOnlyList<ManagedSpaceRelocationRecoverySummary> listed =
            await controller.ListAsync(
                TestContext.Current.CancellationToken);

        Assert.Single(listed);
        Assert.Equal(["service", "list"], sequence);
        Assert.Null(service.Request);
    }

    [Fact]
    public async Task Recovery_passes_only_the_selector_then_uses_root_review()
    {
        var sequence = new List<string>();
        Listing listing = SummaryFrom();
        await using var lifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var service = new RecordingService(sequence);
        var controller = new DesktopManagedSpaceMigrationRecoveryController(
            () =>
            {
                sequence.Add("service");
                return service;
            },
            new RecordingPrompt(sequence),
            lifetime);
        var request = new ManagedSpaceMigrationRecoveryRequest(
            listing.MigrationId,
            listing.SelectedMaintenanceEpoch,
            listing.RegistryRawSha256);

        ManagedSpaceMigrationRecoveryResult result =
            await controller.RecoverAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(request, service.Request);
        Assert.Equal(
            ["service", "review"],
            sequence);
        Assert.Equal(
            ManagedSpaceMigrationRecoveryOutcome.TargetActivated,
            result.Outcome);
    }

    private static Listing SummaryFrom()
    {
        ManagedSpaceRelocationRecoveryFacts facts = AdmittedFacts();
        return new(
            facts.MigrationId,
            facts.SelectedMaintenanceEpoch,
            facts.SpaceId,
            facts.Ownership,
            facts.Checkpoint,
            facts.RegistryGeneration,
            facts.RegistryRawSha256,
            facts.SourceContext,
            facts.TargetContext,
            facts.SourceHostClosed,
            facts.PublicationUnknown,
            facts.Blocks);
    }

    private static ManagedSpaceRelocationRecoveryFacts AdmittedFacts()
    {
        SpaceContext source = Context(
            @"T:\fixture\source",
            'A',
            '2');
        SpaceContext target = Context(
            @"T:\fixture\target",
            'B',
            '3');
        return new(
            Guid.Parse("11111111-aaaa-bbbb-cccc-222222222222"),
            Guid.Parse("33333333-dddd-eeee-ffff-444444444444"),
            Guid.Parse("22222222-bbbb-cccc-dddd-333333333333"),
            source.SpaceId,
            ManagedSpaceMaintenanceOwnership.New,
            ManagedSpaceRelocationCheckpoint.OwnershipTransferred,
            9,
            new string('E', 64),
            source,
            target,
            new string('F', 64),
            100,
            new string('1', 64),
            100,
            new string('1', 64),
            ["202610280001_Test"],
            SourceHostClosed: true,
            CheckpointValidated: true,
            PublicationUnknown: false,
            TransferFacts: null,
            Blocks: []);
    }

    private static SpaceContext Context(
        string path,
        char descriptor,
        char fileId)
    {
        SpaceId spaceId = new(
            Guid.Parse("11111111-2222-3333-4444-555555555555"));
        return new(
            new SpaceDescriptor(spaceId, "Fixture"),
            new RootIdentitySnapshot(
                new RootIdentity(
                    1,
                    new string(fileId, 32)),
                path,
                [],
                ancestryVerified: true),
            new string(descriptor, 64));
    }

    private sealed class RecordingService(List<string> sequence)
        : IManagedSpaceMigrationRecoveryService
    {
        public IReadOnlyList<Listing> Listed { get; init; } = [];

        public ManagedSpaceMigrationRecoveryRequest? Request
        {
            get;
            private set;
        }

        public Task<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>
            ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("list");
            return Task.FromResult<
                IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>(
                Listed);
        }

        public async Task<ManagedSpaceMigrationRecoveryResult> RecoverAsync(
            ManagedSpaceMigrationRecoveryRequest request,
            Func<
                ManagedSpaceMigrationRecoveryReview,
                CancellationToken,
                Task<ManagedSpaceMigrationRecoveryDecision>>
                confirmReviewAsync,
            CancellationToken cancellationToken)
        {
            Request = request;
            ManagedSpaceMigrationRecoveryReview review = Review();
            ManagedSpaceMigrationRecoveryDecision decision =
                await confirmReviewAsync(review, cancellationToken);
            Assert.Equal(
                ManagedSpaceMigrationRecoveryDecision.ResumeTarget,
                decision);
            return new(
                ManagedSpaceMigrationRecoveryOutcome.TargetActivated,
                review,
                Receipt(review));
        }

        private static ManagedSpaceMigrationRecoveryReview Review()
        {
            ManagedSpaceRelocationRecoveryFacts facts = AdmittedFacts();
            return new(
                facts.MigrationId,
                facts.SourceContext,
                facts.TargetContext,
                new ManagedSpaceMigrationReview(
                    facts.MigrationId,
                    facts.SpaceId,
                    facts.SourceContext!.DataRoot,
                    facts.TargetContext!.DataRoot,
                    facts.SourceContext.DescriptorSha256,
                    facts.TargetContext.DescriptorSha256,
                    facts.RegistryGeneration,
                    facts.RegistryRawSha256,
                    facts.InventorySha256!,
                    facts.SourceDatabaseLength!.Value,
                    facts.SourceDatabaseSha256!,
                    facts.TargetDatabaseLength!.Value,
                    facts.TargetDatabaseSha256!,
                    facts.AppliedMigrations,
                    facts.SelectedMaintenanceEpoch),
                facts.Ownership,
                facts.Checkpoint.ToString(),
                facts.RecoveryEpoch,
                facts.SourceHostClosed,
                facts.PublicationUnknown);
        }

        private static ManagedSpaceMigrationRecoveryReceipt Receipt(
            ManagedSpaceMigrationRecoveryReview review) =>
            new(
                new ManagedSpaceMigrationReceipt(
                    review.MigrationId,
                    review.SourceContext?.SpaceId,
                    review.Ownership,
                    review.SourceContext,
                    review.TargetContext,
                    SourceDrained: true,
                    SourceLeaseReleased: true,
                    TargetWritersClosed: true,
                    TargetActivated: true,
                    MaintenanceReleased: true,
                    JournalFinalized: true,
                    KnownOwnedPaths: [],
                    OwnershipTransferred: true,
                    SourceHostClosed: true),
                review.RecoveryEpoch,
                CheckpointValidated: true,
                RecoveryReleased: true,
                SourceActivated: false);
    }

    private sealed class RecordingPrompt(List<string> sequence)
        : IManagedSpaceMigrationRecoveryReviewPrompt
    {
        public Task<ManagedSpaceMigrationRecoveryDecision> ReviewAsync(
            ManagedSpaceMigrationRecoveryReview review,
            CancellationToken cancellationToken)
        {
            _ = review;
            cancellationToken.ThrowIfCancellationRequested();
            sequence.Add("review");
            return Task.FromResult(
                ManagedSpaceMigrationRecoveryDecision.ResumeTarget);
        }
    }

}
