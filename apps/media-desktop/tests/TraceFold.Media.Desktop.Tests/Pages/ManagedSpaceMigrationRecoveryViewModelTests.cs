using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;
using Facts =
    TraceFold.Media.Application.Spaces.ManagedSpaceRelocationRecoveryFacts;
using Listing =
    TraceFold.Media.Application.Spaces.ManagedSpaceRelocationRecoverySummary;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class ManagedSpaceMigrationRecoveryViewModelTests
{
    [Fact]
    public void Unavailable_recovery_controller_disables_commands()
    {
        var viewModel = new ManagedSpaceMigrationRecoveryViewModel(
            new UnavailableManagedSpaceMigrationRecoveryController(),
            UiStringTestData.FromResources("en-US"));

        Assert.False(viewModel.IsAvailable);
        Assert.False(viewModel.RefreshCommand.CanExecute(null));
        Assert.False(viewModel.RecoverCommand.CanExecute(null));
        Assert.Equal(
            "Recovery is unavailable in this build.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Refresh_keeps_blocked_summaries_and_selects_admissible_one()
    {
        Listing blocked = SummaryFrom(Facts(oldOwnership: false, blocks:
        [
            new("space.recovery.live_foreign_writer", "foreign")
        ]));
        Listing selectable = SummaryFrom(Facts(oldOwnership: false));
        Listing sourceCloseUnconfirmed = SummaryFrom(Facts(
            oldOwnership: false,
            sourceHostClosed: false));
        var controller = new RecordingRecoveryController
        {
            Listed = [blocked, selectable, sourceCloseUnconfirmed]
        };
        var viewModel = new ManagedSpaceMigrationRecoveryViewModel(
            controller,
            UiStringTestData.FromResources("en-US"));

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(3, viewModel.Candidates.Count);
        Assert.False(viewModel.Candidates[0].CanSelect);
        Assert.Contains(
            "space.recovery.live_foreign_writer",
            viewModel.Candidates[0].FactsText,
            StringComparison.Ordinal);
        Assert.True(viewModel.Candidates[1].CanSelect);
        Assert.True(viewModel.Candidates[2].CanSelect);
        Assert.Contains(
            "Source Host closed: No",
            viewModel.Candidates[2].FactsText,
            StringComparison.Ordinal);
        Assert.Same(viewModel.Candidates[1], viewModel.SelectedCandidate);
        Assert.True(viewModel.CanRecover);
    }

    [Fact]
    public async Task Recover_sends_only_the_selected_registered_selector()
    {
        Facts facts = Facts();
        ManagedSpaceMigrationRecoveryResult expected =
            Result(facts);
        var controller = new RecordingRecoveryController
        {
            Listed = [SummaryFrom(facts)],
            Recovery = expected
        };
        var viewModel = new ManagedSpaceMigrationRecoveryViewModel(
            controller,
            UiStringTestData.FromResources("en-US"));
        await viewModel.RefreshCommand.ExecuteAsync(null);

        await viewModel.RecoverCommand.ExecuteAsync(null);

        Assert.Equal(
            new ManagedSpaceMigrationRecoveryRequest(
                facts.MigrationId,
                facts.SelectedMaintenanceEpoch,
                facts.RegistryRawSha256),
            controller.LastRequest);
        Assert.Equal(
            "Recovery completed.",
            viewModel.StatusMessage);
        Assert.Contains(
            "Recovery outcome: TargetActivated",
            viewModel.ResultText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typed_recovery_failure_preserves_receipt_facts()
    {
        Facts facts = Facts();
        ManagedSpaceMigrationRecoveryReceipt receipt =
            Receipt(facts);
        var controller = new RecordingRecoveryController
        {
            Listed = [SummaryFrom(facts)],
            Failure = new ManagedSpaceMigrationRecoveryException(
                ManagedSpaceMigrationRecoveryErrorCode
                    .CheckpointUnconfirmed,
                ManagedSpaceMigrationRecoveryPhase.Revalidate,
                receipt,
                new IOException("unknown"),
                [])
        };
        var viewModel = new ManagedSpaceMigrationRecoveryViewModel(
            controller,
            UiStringTestData.FromResources("en-US"));
        await viewModel.RefreshCommand.ExecuteAsync(null);

        await viewModel.RecoverCommand.ExecuteAsync(null);

        Assert.Equal(
            "Recovery did not complete.",
            viewModel.StatusMessage);
        Assert.Contains(
            ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed,
            viewModel.ResultText,
            StringComparison.Ordinal);
        Assert.Contains(
            "recovery released: True",
            viewModel.ResultText,
            StringComparison.Ordinal);
    }

    private static Facts Facts(
        bool oldOwnership = false,
        IReadOnlyList<ManagedSpaceRecoveryBlock>? blocks = null,
        bool sourceHostClosed = true)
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
            oldOwnership
                ? ManagedSpaceMaintenanceOwnership.Old
                : ManagedSpaceMaintenanceOwnership.New,
            oldOwnership
                ? ManagedSpaceRelocationCheckpoint.SnapshotFixed
                : ManagedSpaceRelocationCheckpoint.OwnershipTransferred,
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
            SourceHostClosed: sourceHostClosed,
            CheckpointValidated: true,
            PublicationUnknown: false,
            TransferFacts: null,
            Blocks: blocks ?? []);
    }

    private static Listing SummaryFrom(Facts facts) =>
        new(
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

    private static ManagedSpaceMigrationRecoveryResult Result(
        Facts facts) =>
        new(
            ManagedSpaceMigrationRecoveryOutcome.TargetActivated,
            Review(facts),
            Receipt(facts));

    private static ManagedSpaceMigrationRecoveryReview Review(
        Facts facts) =>
        new(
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

    private static ManagedSpaceMigrationRecoveryReceipt Receipt(
        Facts facts) =>
        new(
            new ManagedSpaceMigrationReceipt(
                facts.MigrationId,
                facts.SpaceId,
                facts.Ownership,
                facts.SourceContext,
                facts.TargetContext,
                SourceDrained: true,
                SourceLeaseReleased: true,
                TargetWritersClosed: true,
                TargetActivated: true,
                MaintenanceReleased: true,
                JournalFinalized: true,
                KnownOwnedPaths: [],
                OwnershipTransferred: true,
                SourceHostClosed: true),
            facts.RecoveryEpoch,
            CheckpointValidated: true,
            RecoveryReleased: true,
            SourceActivated: false);

    private sealed class RecordingRecoveryController
        : IDesktopManagedSpaceMigrationRecoveryController
    {
        public bool IsAvailable { get; init; } = true;
        public bool IsRunning { get; init; }
        public IReadOnlyList<Listing> Listed { get; init; } = [];
        public ManagedSpaceMigrationRecoveryResult? Recovery { get; init; }
        public Exception? Failure { get; init; }
        public ManagedSpaceMigrationRecoveryRequest? LastRequest
        {
            get;
            private set;
        }

        public ValueTask<IReadOnlyList<Listing>>
            ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<Listing>>(Listed);
        }

        public Task<ManagedSpaceMigrationRecoveryResult> RecoverAsync(
            ManagedSpaceMigrationRecoveryRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastRequest = request;
            if (Failure is not null)
                return Task.FromException<ManagedSpaceMigrationRecoveryResult>(
                    Failure);
            return Task.FromResult(
                Recovery
                ?? throw new InvalidOperationException(
                    "No recovery result was configured."));
        }
    }
}
