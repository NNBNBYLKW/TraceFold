using System.Windows.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class ManagedSpaceMigrationViewModelTests
{
    [Fact]
    public void Relocation_requires_an_explicit_command_and_valid_destination()
    {
        var migration = new RecordingMigrationService();
        ManagedSpaceMigrationViewModel viewModel = CreateViewModel(migration);

        Assert.Equal(0, migration.CallCount);
        Assert.False(viewModel.CanRelocate);
        Assert.False(viewModel.RelocateCommand.CanExecute(null));

        viewModel.DestinationParentDirectory = @"relative-parent";
        viewModel.DirectoryName = "target";
        Assert.False(viewModel.CanRelocate);

        viewModel.DestinationParentDirectory = @"T:\fixture";
        Assert.True(viewModel.CanRelocate);
        Assert.Equal(0, migration.CallCount);
    }

    [Fact]
    public async Task Relocation_button_enablement_follows_the_real_command()
    {
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ManagedSpaceMigrationResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var migration = new RecordingMigrationService(
            (_, _) =>
            {
                started.TrySetResult();
                return release.Task;
            });
        ManagedSpaceMigrationViewModel viewModel =
            CreateViewModel(migration);
        using var button =
            new CommandButtonBindingProbe(viewModel.RelocateCommand);

        Assert.False(button.IsEnabled);

        viewModel.DestinationParentDirectory =
            @"T:\fixture\destination";
        Assert.False(button.IsEnabled);
        viewModel.DirectoryName = "relocated-space";
        Assert.True(button.IsEnabled);

        viewModel.DestinationParentDirectory = string.Empty;
        viewModel.DirectoryName = string.Empty;
        Assert.False(button.IsEnabled);
        viewModel.DirectoryName = "relocated-space";
        Assert.False(button.IsEnabled);
        viewModel.DestinationParentDirectory =
            @"T:\fixture\destination";
        Assert.True(button.IsEnabled);

        viewModel.DestinationParentDirectory = "relative-parent";
        Assert.False(button.IsEnabled);
        viewModel.DestinationParentDirectory =
            @"T:\fixture\destination";
        Assert.True(button.IsEnabled);

        button.Invoke();
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.False(button.IsEnabled);

        release.SetException(
            new ManagedSpaceMigrationPreflightDeclinedException(
                "space.migration.maintenance_begin_declined"));
        await WaitUntilAsync(
            () => button.IsEnabled,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, migration.CallCount);
        Assert.Equal(
            "Maintenance was not started.",
            viewModel.StatusMessage);
        Assert.Null(viewModel.LastReview);
        Assert.Null(viewModel.LastReceipt);
        Assert.Equal(string.Empty, viewModel.ResultText);
    }

    [Fact]
    public void Legacy_space_is_explicitly_unavailable()
    {
        var migration = new RecordingMigrationService();
        ManagedSpaceMigrationViewModel viewModel = CreateViewModel(
            migration,
            new DesktopSpaceIdentity(null));

        Assert.False(viewModel.IsManagedCurrentSpace);
        Assert.False(viewModel.CanRelocate);
        Assert.Equal(
            "Relocation is available only for a managed current space.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Relocate_sends_only_destination_and_requires_review_decision()
    {
        ManagedSpaceMigrationReview review = Review();
        var migration = new RecordingMigrationService(
            (request, cancellationToken) =>
            {
                Assert.Equal(
                    new ManagedSpaceMigrationRequest(
                        @"T:\fixture\destination",
                        "relocated-space"),
                    request);
                return Task.FromResult(
                    new ManagedSpaceMigrationResult(
                        ManagedSpaceMigrationOutcome.Completed,
                        review,
                        Receipt(
                            review.SpaceId,
                            ManagedSpaceMaintenanceOwnership.New,
                            sourceHostClosed: true)));
            });
        ManagedSpaceMigrationViewModel viewModel = CreateViewModel(migration);
        viewModel.DestinationParentDirectory =
            @"T:\fixture\destination";
        viewModel.DirectoryName = "relocated-space";

        await viewModel.RelocateCommand.ExecuteAsync(null);

        Assert.Equal(1, migration.CallCount);
        Assert.Same(review, viewModel.LastReview);
        Assert.NotNull(viewModel.LastReceipt);
        Assert.Equal(
            "The managed-space relocation completed.",
            viewModel.StatusMessage);
        Assert.Contains("Outcome: Completed", viewModel.ResultText);
        Assert.Contains("source Host closed: Yes", viewModel.ResultText);
        Assert.Contains(
            "The retained source is not an automatic undo.",
            viewModel.ResultText);
    }

    [Fact]
    public async Task Decline_is_a_distinct_typed_result()
    {
        ManagedSpaceMigrationReview review = Review();
        var migration = new RecordingMigrationService(
            (_, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(new ManagedSpaceMigrationResult(
                    ManagedSpaceMigrationOutcome.Declined,
                    review,
                    Receipt(
                        review.SpaceId,
                        ManagedSpaceMaintenanceOwnership.Old,
                        sourceHostClosed: true)));
            });
        ManagedSpaceMigrationViewModel viewModel = CreateViewModel(migration);
        SetDestination(viewModel);

        await viewModel.RelocateCommand.ExecuteAsync(null);

        Assert.Equal(
            "The managed-space relocation was declined.",
            viewModel.StatusMessage);
        Assert.Contains("Outcome: Declined", viewModel.ResultText);
    }

    [Fact]
    public async Task Typed_failure_keeps_receipt_and_unknown_facts()
    {
        ManagedSpaceMigrationReview review = Review();
        ManagedSpaceMigrationReceipt receipt = Receipt(
            review.SpaceId,
            ManagedSpaceMaintenanceOwnership.Unknown,
            sourceDrained: null,
            sourceLeaseReleased: null,
            targetWritersClosed: null,
            targetActivated: null,
            maintenanceReleased: null,
            journalFinalized: null);
        var migration = new RecordingMigrationService(
            (request, cancellationToken) =>
                throw new ManagedSpaceMigrationServiceException(
                    ManagedSpaceMigrationErrorCode.Incomplete,
                    ManagedSpaceMigrationPhase.ActivateTarget,
                    receipt,
                    new InvalidOperationException("test"),
                    [
                        new IOException("cleanup")
                    ]));
        ManagedSpaceMigrationViewModel viewModel = CreateViewModel(migration);
        SetDestination(viewModel);

        await viewModel.RelocateCommand.ExecuteAsync(null);

        Assert.Same(receipt, viewModel.LastReceipt);
        Assert.Equal(
            "The managed-space relocation did not complete.",
            viewModel.StatusMessage);
        Assert.Contains(
            ManagedSpaceMigrationErrorCode.Incomplete,
            viewModel.ResultText);
        Assert.Contains("ActivateTarget", viewModel.ResultText);
        Assert.Contains("Cleanup failures: 1.", viewModel.ResultText);
        Assert.Contains("Source drained: Unknown", viewModel.ResultText);
    }

    [Theory]
    [InlineData(
        ManagedSpaceRelocationBeginEligibility.ActiveRelocation,
        "This space already has a relocation or maintenance operation in progress. Wait for it to finish, then try again.")]
    [InlineData(
        ManagedSpaceRelocationBeginEligibility.OtherWriterPresent,
        "Another TraceFold window still holds write access; it may be the first window opened. Close those windows normally, then try again.")]
    [InlineData(
        ManagedSpaceRelocationBeginEligibility.SourceWriterUnavailable,
        "The current window no longer holds exclusive write access to this space. Reopen the space, then try the relocation again.")]
    public async Task Begin_conflict_uses_the_specific_localized_prompt(
        ManagedSpaceRelocationBeginEligibility eligibility,
        string expected)
    {
        var migration = new RecordingMigrationService(
            (_, _) => throw
                ManagedSpaceMigrationErrorCode.BeginPreflightFailure(
                    eligibility));
        ManagedSpaceMigrationViewModel viewModel =
            CreateViewModel(migration);
        SetDestination(viewModel);

        await viewModel.RelocateCommand.ExecuteAsync(null);

        Assert.Equal(expected, viewModel.StatusMessage);
        Assert.Equal(expected, viewModel.ResultText);
        Assert.NotNull(viewModel.LastReceipt);
        Assert.DoesNotContain("Failure:", viewModel.ResultText);
        Assert.DoesNotContain(@"T:\", viewModel.ResultText);
    }

    [Fact]
    public async Task
        Late_other_writer_after_seal_prompts_safe_reopen_not_direct_retry()
    {
        ManagedSpaceMigrationServiceException early =
            ManagedSpaceMigrationErrorCode.BeginPreflightFailure(
                ManagedSpaceRelocationBeginEligibility
                    .OtherWriterPresent);
        var late = new ManagedSpaceMigrationServiceException(
            ManagedSpaceMigrationErrorCode.OtherWriterPresent,
            ManagedSpaceMigrationPhase.BeginMaintenance,
            early.Receipt,
            new ManagedSpaceRelocationBeginConflictException(
                ManagedSpaceRelocationBeginEligibility
                    .OtherWriterPresent),
            []);
        var migration = new RecordingMigrationService(
            (_, _) => throw late);
        ManagedSpaceMigrationViewModel viewModel =
            CreateViewModel(migration);
        SetDestination(viewModel);

        await viewModel.RelocateCommand.ExecuteAsync(null);

        Assert.Equal(
            "Another TraceFold window acquired write access while maintenance was starting. Close the related windows normally, reopen this space, then try the relocation again.",
            viewModel.StatusMessage);
        Assert.Equal(viewModel.StatusMessage, viewModel.ResultText);
    }

    [Fact]
    public async Task
        Begin_probe_failure_is_visible_without_claiming_a_writer_conflict()
    {
        var primary = new IOException("supplied registry lock");
        var migration = new RecordingMigrationService(
            (_, _) => throw
                ManagedSpaceMigrationErrorCode.BeginProbeFailure(
                    primary));
        ManagedSpaceMigrationViewModel viewModel =
            CreateViewModel(migration);
        SetDestination(viewModel);

        await viewModel.RelocateCommand.ExecuteAsync(null);

        Assert.Equal(
            "The write-access state of this space could not be checked. Try again later.",
            viewModel.StatusMessage);
        Assert.Same(
            primary,
            Assert.IsType<ManagedSpaceMigrationServiceException>(
                migration.LastFailure).PrimaryFailure);
        Assert.DoesNotContain(
            "another TraceFold window",
            viewModel.ResultText,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task
        Begin_probe_cancellation_is_not_reported_as_a_writer_conflict()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var primary =
            new OperationCanceledException(cancellation.Token);
        var migration = new RecordingMigrationService(
            (_, _) => throw
                ManagedSpaceMigrationErrorCode.BeginProbeFailure(
                    primary));
        ManagedSpaceMigrationViewModel viewModel =
            CreateViewModel(migration);
        SetDestination(viewModel);

        await viewModel.RelocateCommand.ExecuteAsync(null);

        Assert.Equal(
            "The managed-space relocation was canceled.",
            viewModel.StatusMessage);
        Assert.Equal(Visibility.Collapsed, viewModel.ResultVisibility);
        Assert.Equal(string.Empty, viewModel.ResultText);
    }

    [Fact]
    public async Task Preflight_decline_clears_stale_review_and_allows_retry()
    {
        ManagedSpaceMigrationReview previousReview = Review();
        int calls = 0;
        var migration = new RecordingMigrationService(
            (_, _) => Interlocked.Increment(ref calls) == 1
                ? Task.FromResult(new ManagedSpaceMigrationResult(
                    ManagedSpaceMigrationOutcome.Declined,
                    previousReview,
                    Receipt(
                        previousReview.SpaceId,
                        ManagedSpaceMaintenanceOwnership.Old,
                        sourceHostClosed: true)))
                : Task.FromException<ManagedSpaceMigrationResult>(
                    new ManagedSpaceMigrationPreflightDeclinedException(
                        "space.migration.maintenance_begin_declined")));
        ManagedSpaceMigrationViewModel viewModel =
            CreateViewModel(migration);
        SetDestination(viewModel);

        await viewModel.RelocateCommand.ExecuteAsync(null);
        Assert.Same(previousReview, viewModel.LastReview);
        Assert.NotNull(viewModel.LastReceipt);
        Assert.NotNull(viewModel.ResultText);

        await viewModel.RelocateCommand.ExecuteAsync(null);

        Assert.Equal(2, migration.CallCount);
        Assert.Equal(
            "Maintenance was not started.",
            viewModel.StatusMessage);
        Assert.Null(viewModel.LastReview);
        Assert.Null(viewModel.LastReceipt);
        Assert.Equal(string.Empty, viewModel.ResultText);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.ResultVisibility);
        Assert.True(viewModel.CanRelocate);
        Assert.True(viewModel.RelocateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Page_detach_does_not_cancel_root_operation_and_ignores_late_result()
    {
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ManagedSpaceMigrationResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var migration = new RecordingMigrationService(
            (request, cancellationToken) =>
            {
                _ = request;
                started.TrySetResult();
                return release.Task;
            });
        ManagedSpaceMigrationViewModel viewModel = CreateViewModel(migration);
        SetDestination(viewModel);
        Task relocation = viewModel.RelocateCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task<Exception?> cancellation =
            viewModel.DetachViewAsync();
        Assert.True(cancellation.IsCompletedSuccessfully);
        Assert.False(viewModel.IsBusy);
        Assert.Equal(
            "The managed-space relocation was canceled.",
            viewModel.StatusMessage);

        ManagedSpaceMigrationReview review = Review();
        release.TrySetResult(
            new ManagedSpaceMigrationResult(
                ManagedSpaceMigrationOutcome.Completed,
                review,
                Receipt(
                    review.SpaceId,
                    ManagedSpaceMaintenanceOwnership.New)));
        Assert.Null(await cancellation.WaitAsync(
            TestContext.Current.CancellationToken));
        await relocation.WaitAsync(TestContext.Current.CancellationToken);

        Assert.False(viewModel.IsBusy);
        Assert.Null(viewModel.LastReview);
        Assert.Null(viewModel.LastReceipt);
        Assert.Equal(
            "The managed-space relocation was canceled.",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Relocate_while_busy_does_not_start_a_second_operation()
    {
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ManagedSpaceMigrationResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var migration = new RecordingMigrationService(
            (_, _) =>
            {
                started.TrySetResult();
                return release.Task;
            });
        ManagedSpaceMigrationViewModel viewModel =
            CreateViewModel(migration);
        SetDestination(viewModel);

        Task first = viewModel.RelocateCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.CanRelocate);
        Assert.False(viewModel.RelocateCommand.CanExecute(null));
        Task second = viewModel.RelocateCommand.ExecuteAsync(null);
        await Task.Yield();
        Assert.Equal(1, migration.CallCount);

        ManagedSpaceMigrationReview review = Review();
        release.TrySetResult(new ManagedSpaceMigrationResult(
            ManagedSpaceMigrationOutcome.Declined,
            review,
            Receipt(
                review.SpaceId,
                ManagedSpaceMaintenanceOwnership.Old,
                sourceHostClosed: true)));
        await Task.WhenAll(first, second)
            .WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, migration.CallCount);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.CanRelocate);
    }

    [Fact]
    public async Task Folder_picker_updates_destination_without_starting_migration()
    {
        var migration = new RecordingMigrationService();
        ManagedSpaceMigrationViewModel viewModel = CreateViewModel(
            migration,
            folderPicker: new QueueFolderPicker(
                @"T:\fixture\picked"));

        await viewModel.ChooseParentCommand.ExecuteAsync(null);

        Assert.Equal(
            @"T:\fixture\picked",
            viewModel.DestinationParentDirectory);
        Assert.Equal(0, migration.CallCount);
    }

    private static void SetDestination(
        ManagedSpaceMigrationViewModel viewModel)
    {
        viewModel.DestinationParentDirectory = @"T:\fixture\destination";
        viewModel.DirectoryName = "relocated-space";
    }

    private static ManagedSpaceMigrationViewModel CreateViewModel(
        IDesktopManagedSpaceMigrationController migration,
        DesktopSpaceIdentity? currentSpace = null,
        IFolderPicker? folderPicker = null) =>
        new(
            migration,
            folderPicker ?? new QueueFolderPicker(),
            currentSpace ?? new DesktopSpaceIdentity(SourceContext()),
            UiStringTestData.FromResources("en-US"));

    private static ManagedSpaceMigrationReview Review()
    {
        SpaceId spaceId = new(Guid.NewGuid());
        return new(
            Guid.NewGuid(),
            spaceId,
            Root(@"T:\fixture\source", 1, 'A'),
            Root(@"T:\fixture\target", 1, 'B'),
            Hash('C'),
            Hash('D'),
            RegistryGeneration: 12,
            Hash('E'),
            Hash('F'),
            SourceDatabaseLength: 100,
            Hash('1'),
            TargetDatabaseLength: 100,
            Hash('1'),
            AppliedMigrations: ["202610280001_Test"],
            MaintenanceEpoch: Guid.NewGuid());
    }

    private static SpaceContext SourceContext() =>
        new(
            new SpaceDescriptor(
                new SpaceId(Guid.NewGuid()),
                "Fixture space"),
            Root(@"T:\fixture\source", 1, 'A'),
            Hash('C'));

    private static ManagedSpaceMigrationReceipt Receipt(
        SpaceId spaceId,
        ManagedSpaceMaintenanceOwnership ownership,
        bool? sourceDrained = true,
        bool? sourceLeaseReleased = true,
        bool? targetWritersClosed = true,
        bool? targetActivated = true,
        bool? maintenanceReleased = true,
        bool? journalFinalized = true,
        bool? sourceHostClosed = null) =>
        new(
            Guid.NewGuid(),
            spaceId,
            ownership,
            SourceContext: null,
            TargetContext: null,
            SourceDrained: sourceDrained,
            SourceLeaseReleased: sourceLeaseReleased,
            TargetWritersClosed: targetWritersClosed,
            TargetActivated: targetActivated,
            MaintenanceReleased: maintenanceReleased,
            JournalFinalized: journalFinalized,
            KnownOwnedPaths: [],
            OwnershipTransferred: ownership
                == ManagedSpaceMaintenanceOwnership.New,
            SourceHostClosed: sourceHostClosed);

    private static RootIdentitySnapshot Root(
        string path,
        ulong volume,
        char fileId) =>
        new(
            new RootIdentity(
                volume,
                new string(fileId, 32)),
            path,
            [],
            ancestryVerified: true);

    private static string Hash(char value) =>
        new(value, 64);

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            if (condition())
                return;
            await Task.Delay(10, cancellationToken);
        }

        Assert.True(condition(), "The expected command state was not observed.");
    }

    private sealed class CommandButtonBindingProbe : IDisposable
    {
        private readonly ICommand _command;

        public CommandButtonBindingProbe(ICommand command)
        {
            _command = command;
            IsEnabled = command.CanExecute(null);
            command.CanExecuteChanged += OnCanExecuteChanged;
        }

        public bool IsEnabled { get; private set; }

        public void Invoke()
        {
            Assert.True(IsEnabled);
            _command.Execute(null);
        }

        public void Dispose() =>
            _command.CanExecuteChanged -= OnCanExecuteChanged;

        private void OnCanExecuteChanged(object? sender, EventArgs args)
        {
            _ = sender;
            _ = args;
            IsEnabled = _command.CanExecute(null);
        }
    }

    private sealed class RecordingMigrationService(
        Func<
            ManagedSpaceMigrationRequest,
            CancellationToken,
            Task<ManagedSpaceMigrationResult>>? handler = null)
        : IDesktopManagedSpaceMigrationController
    {
        public int CallCount { get; private set; }
        public Exception? LastFailure { get; private set; }

        public Task<ManagedSpaceMigrationResult> RelocateAsync(
            ManagedSpaceMigrationRequest request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            if (handler is null)
            {
                throw new InvalidOperationException(
                    "Unexpected relocation.");
            }
            try
            {
                return handler(
                    request,
                    cancellationToken);
            }
            catch (Exception failure)
            {
                LastFailure = failure;
                throw;
            }
        }
    }
}
