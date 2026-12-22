using System.Reflection;
using System.Text.RegularExpressions;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class DataProtectionViewModelTests
{
    [Theory]
    [InlineData("manifest", false)]
    [InlineData("manifest", true)]
    [InlineData("destination", false)]
    [InlineData("destination", true)]
    [InlineData("parent", false)]
    [InlineData("parent", true)]
    public async Task Protection_picker_returning_after_a_tab_change_cannot_discard_the_review(
        string field, bool fails)
    {
        var token = TestContext.Current.CancellationToken;
        var picker = new DeferredPathPicker();
        var backend = new RecordingProtectionBackend { PrepareCompletion = CompletedReview(Review()) };
        var vm = CreateViewModel(backend, picker: picker);
        vm.SetInspectionViewActive(true);
        SetValidRestoreInputs(vm);
        vm.BackupDestinationParentDirectory = @"C:\Backups";
        await vm.PrepareRestoreCommand.ExecuteAsync(null);
        vm.RestoreConfirmed = true;
        var initial = (vm.BackupManifestPath, vm.BackupDestinationParentDirectory, vm.RestoreTargetParentDirectory);
        var messages = (vm.RestoreStatusMessage, vm.BackupStatusMessage);
        var command = field switch
        {
            "manifest" => vm.ChooseBackupManifestCommand,
            "destination" => vm.ChooseBackupDestinationCommand,
            _ => vm.ChooseRestoreTargetParentCommand
        };
        Task pending = command.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanApplyRestore);
        vm.SetInspectionViewActive(false);
        Task leaving = vm.CancelInspectionForNavigationAsync();
        vm.SetInspectionViewActive(true);
        if (fails)
            picker.Result.SetException(new IOException("late picker failure"));
        else
            picker.Result.SetResult(field == "manifest" ? @"C:\Other\manifest.json" : @"C:\Other");
        await Task.WhenAll(leaving, pending).WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(initial, (vm.BackupManifestPath, vm.BackupDestinationParentDirectory, vm.RestoreTargetParentDirectory));
        Assert.Equal(messages, (vm.RestoreStatusMessage, vm.BackupStatusMessage));
        Assert.True(vm.CanApplyRestore);
        Assert.Empty(backend.CancelledReviews);
        Assert.True(picker.Token.IsCancellationRequested);
        Assert.Equal(1, picker.Requests);
        await vm.CancelRestoreReviewCommand.ExecuteAsync(null);
        Assert.Single(backend.CancelledReviews);
    }

    [Theory]
    [InlineData("manifest")]
    [InlineData("destination")]
    [InlineData("parent")]
    public async Task Protection_picker_respects_edits_cancellation_failure_and_explicit_retry(string field)
    {
        var picker = new DeferredPathPicker();
        var vm = CreateViewModel(new RecordingProtectionBackend(), picker: picker);
        vm.SetInspectionViewActive(true);
        var command = field switch
        {
            "manifest" => vm.ChooseBackupManifestCommand,
            "destination" => vm.ChooseBackupDestinationCommand,
            _ => vm.ChooseRestoreTargetParentCommand
        };
        string Current() => field switch
        {
            "manifest" => vm.BackupManifestPath,
            "destination" => vm.BackupDestinationParentDirectory,
            _ => vm.RestoreTargetParentDirectory
        };
        string Status() => field == "destination" ? vm.BackupStatusMessage : vm.RestoreStatusMessage;
        void Edit(string value)
        {
            if (field == "manifest")
                vm.BackupManifestPath = value;
            else if (field == "destination")
                vm.BackupDestinationParentDirectory = value;
            else
                vm.RestoreTargetParentDirectory = value;
        }

        string draft = field == "manifest" ? @"C:\Draft\manifest.json" : @"C:\Draft";
        string picked = field == "manifest" ? @"C:\Picked\manifest.json" : @"C:\Picked";
        Edit(draft);
        Task pending = command.ExecuteAsync(null);
        await vm.ChooseBackupDestinationCommand.ExecuteAsync(null);
        Assert.Equal(1, picker.Requests);
        Edit("change");
        Edit(draft);
        picker.Result.SetResult(picked);
        await pending;
        Assert.Equal(draft, Current());
        picker.Reset().SetResult(null);
        await command.ExecuteAsync(null);
        Assert.Equal(draft, Current());
        picker.Reset().SetException(new IOException("picker failed"));
        await command.ExecuteAsync(null);
        Assert.Equal(draft, Current());
        Assert.Contains("picker_failed", Status(), StringComparison.Ordinal);
        picker.Reset().SetResult(picked);
        await command.ExecuteAsync(null);
        Assert.Equal(picked, Current());
        Assert.DoesNotContain("picker_failed", Status(), StringComparison.Ordinal);
        Assert.False(vm.IsBusy);
        Assert.Equal(4, picker.Requests);
        if (field == "manifest")
            Assert.Equal(".json", Assert.Single(picker.Extensions));
    }

    [Theory]
    [InlineData("manifest")]
    [InlineData("parent")]
    [InlineData("destination")]
    public async Task Protection_picker_only_invalidates_a_review_for_a_new_restore_input(string field)
    {
        var review = Review();
        var picker = new DeferredPathPicker();
        var backend = new RecordingProtectionBackend { PrepareCompletion = CompletedReview(review) };
        var vm = CreateViewModel(backend, picker: picker);
        vm.SetInspectionViewActive(true);
        SetValidRestoreInputs(vm);
        await vm.PrepareRestoreCommand.ExecuteAsync(null);
        vm.RestoreConfirmed = true;
        var command = field switch
        {
            "manifest" => vm.ChooseBackupManifestCommand,
            "parent" => vm.ChooseRestoreTargetParentCommand,
            _ => vm.ChooseBackupDestinationCommand
        };
        picker.Result.SetResult(field == "manifest" ? @"C:\New\manifest.json" : @"C:\New");
        await command.ExecuteAsync(null);
        await vm.WaitForRestoreCleanupAsync();

        if (field == "destination")
        {
            Assert.True(vm.CanApplyRestore);
            Assert.Empty(backend.CancelledReviews);
            await vm.CancelRestoreReviewCommand.ExecuteAsync(null);
        }
        Assert.False(vm.RestoreConfirmed);
        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task Protection_picker_is_unavailable_after_unload_and_cleanup_waits_for_the_exact_request()
    {
        var token = TestContext.Current.CancellationToken;
        var picker = new DeferredPathPicker();
        var vm = CreateViewModel(new RecordingProtectionBackend(), picker: picker);
        vm.SetInspectionViewActive(true);
        Task pending = vm.ChooseBackupDestinationCommand.ExecuteAsync(null);
        Task closing = vm.DeactivateAsync();
        bool closedEarly = closing.IsCompleted;
        picker.Result.SetResult(@"C:\Discard");
        await Task.WhenAll(pending, closing).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.False(closedEarly);
        Assert.True(picker.Token.IsCancellationRequested);
        Assert.Empty(vm.BackupDestinationParentDirectory);
        Assert.False(vm.ChooseBackupDestinationCommand.CanExecute(null));
        Assert.False(vm.ChooseBackupManifestCommand.CanExecute(null));
        Assert.False(vm.ChooseRestoreTargetParentCommand.CanExecute(null));
        await vm.ChooseBackupManifestCommand.ExecuteAsync(null);
        Assert.Equal(1, picker.Requests);
    }

    [Fact]
    public async Task Metadata_backup_takes_gate_flushes_before_backend()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        var gate = new RecordingWriteGate();
        var editors = new RecordingEditorRegistry();
        DataProtectionViewModel viewModel =
            CreateViewModel(backend, gate, editors);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        backend.BeforeBackup = () =>
        {
            Assert.True(gate.IsActive);
            Assert.Equal(1, editors.FlushCalls);
            return Task.CompletedTask;
        };

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.NotNull(backend.BackupRequest);
        Assert.Equal(
            UserDataBackupIntent.MetadataOnly,
            backend.BackupRequest!.Intent);
        Assert.Null(backend.BackupRequest!.SelectedAssetIds);
        Assert.False(gate.IsActive);
        Assert.Contains(
            "Backup created",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Created_backup_can_be_inspected_by_its_exact_manifest()
    {
        UserDataBackupCreationResult created = BackupResult();
        var backend = new RecordingProtectionBackend
        {
            BackupResult = created,
            Inspection = Inspection(Manifest())
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        viewModel.BackupManifestPath =
            @"C:\Other backup\manifest.json";

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Empty(backend.InspectionPaths);
        Assert.Equal(
            @"C:\Other backup\manifest.json",
            viewModel.BackupManifestPath);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.InspectCreatedBackupVisibility);
        Assert.True(viewModel.CanInspectCreatedBackup);
        Assert.Contains(
            created.ManifestPath,
            viewModel.InspectCreatedBackupHelpText,
            StringComparison.Ordinal);

        await viewModel.InspectCreatedBackupCommand
            .ExecuteAsync(null);

        Assert.Equal(
            [created.ManifestPath],
            backend.InspectionPaths);
        Assert.Equal(
            created.ManifestPath,
            viewModel.BackupManifestPath);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.InspectionResultVisibility);
        Assert.Contains(
            created.ManifestPath,
            viewModel.InspectionIdentityText,
            StringComparison.Ordinal);
        Assert.Contains(
            created.ManifestSha256,
            viewModel.InspectionIdentityText,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Replaced_same_path_manifest_is_not_reported_as_the_created_backup()
    {
        UserDataBackupCreationResult created = BackupResult();
        string replacementSha = new('F', 64);
        var backend = new RecordingProtectionBackend
        {
            BackupResult = created,
            Inspection = Inspection(
                Manifest(),
                manifestPath: created.ManifestPath,
                manifestSha256: replacementSha)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        await viewModel.InspectCreatedBackupCommand
            .ExecuteAsync(null);

        Assert.Contains(
            "identity",
            viewModel.InspectionStatusMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectionResultVisibility);
        Assert.Empty(viewModel.InspectionChecks);

        viewModel.BackupManifestPath = created.ManifestPath;
        await viewModel.InspectBackupCommand.ExecuteAsync(null);

        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.InspectionResultVisibility);
        Assert.Contains(
            replacementSha,
            viewModel.InspectionIdentityText,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Created_backup_inspection_does_not_overwrite_a_later_manifest_choice()
    {
        UserDataBackupCreationResult created = BackupResult();
        var completion =
            new TaskCompletionSource<UserDataBackupInspection>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingProtectionBackend
        {
            BackupResult = created,
            InspectionCompletion = completion
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);
        viewModel.SetInspectionViewActive(true);

        Task inspection =
            viewModel.InspectCreatedBackupCommand.ExecuteAsync(null);
        await backend.InspectionStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(
            [created.ManifestPath],
            backend.InspectionPaths);

        viewModel.BackupManifestPath =
            @"C:\Later choice\manifest.json";
        completion.SetResult(Inspection(Manifest()));
        await inspection.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            @"C:\Later choice\manifest.json",
            viewModel.BackupManifestPath);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectionResultVisibility);
        Assert.Empty(viewModel.InspectionOriginals);
        Assert.True(viewModel.CanInspectCreatedBackup);
    }

    [Fact]
    public async Task Inspection_and_restore_review_identify_the_specific_manifest()
    {
        UserDataBackupCreationResult created = BackupResult();
        string laterManifestPath =
            Assembly.GetExecutingAssembly().Location;
        var backend = new RecordingProtectionBackend
        {
            BackupResult = created,
            Inspection = Inspection(Manifest())
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);
        await viewModel.InspectCreatedBackupCommand
            .ExecuteAsync(null);
        Assert.Contains(
            created.ManifestPath,
            viewModel.InspectionIdentityText,
            StringComparison.Ordinal);

        viewModel.BackupManifestPath = laterManifestPath;
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectionResultVisibility);
        Assert.Equal(
            string.Empty,
            viewModel.InspectionIdentityText);

        UserDataProtectionRestoreReview review =
            Review(manifestPath: laterManifestPath);
        backend.PrepareCompletion = CompletedReview(review);
        viewModel.RestoreTargetParentDirectory = @"C:\Spaces";
        viewModel.RestoreTargetDirectoryName = "Restored";
        viewModel.RestoreNewSpaceDisplayName = "Restored space";
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);

        Assert.Equal(
            laterManifestPath,
            backend.PrepareRequest?.BackupManifestPath);
        Assert.Contains(
            laterManifestPath,
            viewModel.RestoreReviewSummary,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            created.ManifestPath,
            viewModel.RestoreReviewSummary,
            StringComparison.Ordinal);
        Assert.Contains(
            review.Inspection.ManifestSha256,
            viewModel.RestoreReviewSummary,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_failed_new_creation_does_not_keep_the_previous_created_backup_action()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.InspectCreatedBackupVisibility);

        var failure = new UserDataProtectionBackupFailure(
            UserDataProtectionBackupErrorCode.OperationCreateFailed,
            "acquire",
            "The owned backup operation could not be created.",
            null,
            null,
            null,
            null,
            null,
            [],
            null);
        backend.BackupResult = null;
        backend.BackupError =
            new UserDataProtectionBackupException(failure);

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Contains(
            UserDataProtectionBackupErrorCode.OperationCreateFailed,
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectCreatedBackupVisibility);
        Assert.False(viewModel.CanInspectCreatedBackup);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.OpenCreatedBackupFolderVisibility);
        Assert.False(viewModel.CanOpenCreatedBackupFolder);
    }

    [Fact]
    public async Task Open_created_backup_folder_uses_only_the_exact_current_result()
    {
        UserDataBackupCreationResult created = BackupResult();
        var backend = new RecordingProtectionBackend
        {
            BackupResult = created,
            Inspection = Inspection(Manifest())
        };
        var opener = new RecordingCreatedBackupFolderOpener();
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            createdBackupFolderOpener: opener);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        const string referenceManifest =
            @"C:\Reference A\manifest.json";
        viewModel.BackupManifestPath = referenceManifest;

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Equal(0, opener.Calls);
        string createdStatus = viewModel.BackupStatusMessage;
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.OpenCreatedBackupFolderVisibility);
        Assert.True(viewModel.CanOpenCreatedBackupFolder);
        Assert.Equal(
            "Open this backup folder",
            viewModel.OpenCreatedBackupFolderLabel);
        Assert.Contains(
            created.BackupDirectory,
            viewModel.OpenCreatedBackupFolderHelpText,
            StringComparison.Ordinal);
        Assert.Equal(
            string.Empty,
            viewModel.OpenCreatedBackupFolderStatusMessage);

        viewModel.BackupDestinationParentDirectory =
            @"C:\Different parent";
        viewModel.BackupDirectoryName = "Different name";
        const string laterReference =
            @"C:\Reference A\changed.json";
        viewModel.BackupManifestPath = laterReference;
        viewModel.RestoreTargetParentDirectory = @"C:\Restore";

        await viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);

        Assert.Equal(1, opener.Calls);
        Assert.Same(created, Assert.Single(opener.Results));
        Assert.Contains(
            created.BackupDirectory,
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "does not confirm",
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(createdStatus, viewModel.BackupStatusMessage);
        Assert.Equal(laterReference, viewModel.BackupManifestPath);
        Assert.Equal(
            @"C:\Restore",
            viewModel.RestoreTargetParentDirectory);
        Assert.Empty(backend.InspectionPaths);
        Assert.Empty(viewModel.InspectionChecks);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectionResultVisibility);
        Assert.True(viewModel.CanOpenCreatedBackupFolder);
    }

    [Fact]
    public async Task Input_change_during_created_backup_folder_open_does_not_retarget_it()
    {
        UserDataBackupCreationResult created = BackupResult();
        var backend = new RecordingProtectionBackend
        {
            BackupResult = created,
            Inspection = Inspection(Manifest())
        };
        var opener = new RecordingCreatedBackupFolderOpener();
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            createdBackupFolderOpener: opener);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        viewModel.BackupManifestPath =
            @"C:\Reference A\manifest.json";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);
        string createdStatus = viewModel.BackupStatusMessage;
        opener.Completion =
            new TaskCompletionSource<CreatedBackupFolderOpenResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        opener.IgnoreCancellation = true;

        Task opening = viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        await opener.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.BackupDestinationParentDirectory =
            @"C:\Other parent";
        viewModel.BackupDirectoryName = "Other backup";
        viewModel.BackupManifestPath =
            @"C:\Reference A\changed.json";
        viewModel.RestoreTargetParentDirectory = @"C:\Restore root";
        viewModel.RestoreTargetDirectoryName = "Restored";
        viewModel.RestoreNewSpaceDisplayName = "Restored space";
        opener.Completion.SetResult(
            new CreatedBackupFolderOpenResult(
                CreatedBackupFolderOpenOutcome.Requested));

        await opening.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, opener.Calls);
        Assert.Same(created, Assert.Single(opener.Results));
        Assert.Contains(
            created.BackupDirectory,
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(
            @"C:\Reference A\changed.json",
            viewModel.BackupManifestPath);
        Assert.Equal(
            @"C:\Restore root",
            viewModel.RestoreTargetParentDirectory);
        Assert.Equal("Restored", viewModel.RestoreTargetDirectoryName);
        Assert.Equal(
            "Restored space",
            viewModel.RestoreNewSpaceDisplayName);
        Assert.Equal(createdStatus, viewModel.BackupStatusMessage);
        Assert.Empty(backend.InspectionPaths);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectionResultVisibility);
    }

    [Fact]
    public async Task Open_created_backup_folder_requires_the_current_host_space()
    {
        SpaceId firstId = SpaceId.Parse(
            "11111111-2222-4333-8444-aaaaabcdef12");
        SpaceId secondId = SpaceId.Parse(
            "22222222-2222-4333-8444-bbbbabcdef12");
        SpaceContext context = SpaceContext(
            firstId,
            @"C:\spaces\first",
            "Duplicate");
        var managedHost = new DesktopSpaceIdentity(context);
        var opener = new RecordingCreatedBackupFolderOpener();
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult(
                manifest: Manifest(
                    "assigned",
                    firstId.ToString(),
                    Guid.Parse(
                        "EEEEEEEE-EEEE-4EEE-8EEE-EEEEEEEEEEEE")))
        };
        DataProtectionViewModel matching = CreateViewModel(
            backend,
            hostIdentity: managedHost,
            createdBackupFolderOpener: opener);
        matching.SetInspectionViewActive(true);
        matching.BackupDestinationParentDirectory = @"C:\Backups";
        matching.BackupDirectoryName = "TraceFold backup";
        await matching.CreateBackupCommand.ExecuteAsync(null);
        Assert.True(matching.CanOpenCreatedBackupFolder);
        await matching.OpenCreatedBackupFolderCommand.ExecuteAsync(null);
        Assert.Equal(1, opener.Calls);

        var mismatchedOpener =
            new RecordingCreatedBackupFolderOpener();
        var mismatched = CreateViewModel(
            new RecordingProtectionBackend
            {
                BackupResult = BackupResult(
                    manifest: Manifest(
                        "assigned",
                        secondId.ToString(),
                        Guid.Parse(
                            "FFFFFFFF-FFFF-4FFF-8FFF-FFFFFFFFFFFF")))
            },
            hostIdentity: managedHost,
            createdBackupFolderOpener: mismatchedOpener);
        mismatched.SetInspectionViewActive(true);
        mismatched.BackupDestinationParentDirectory = @"C:\Backups";
        mismatched.BackupDirectoryName = "TraceFold backup";
        await mismatched.CreateBackupCommand.ExecuteAsync(null);
        Assert.False(mismatched.CanOpenCreatedBackupFolder);
        await mismatched.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        Assert.Equal(0, mismatchedOpener.Calls);

        var legacyHostOpener =
            new RecordingCreatedBackupFolderOpener();
        DataProtectionViewModel legacyHost = CreateViewModel(
            new RecordingProtectionBackend
            {
                BackupResult = BackupResult(
                    manifest: Manifest(
                        "assigned",
                        firstId.ToString(),
                        Guid.Parse(
                            "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA")))
            },
            hostIdentity: new DesktopSpaceIdentity(null),
            createdBackupFolderOpener: legacyHostOpener);
        legacyHost.SetInspectionViewActive(true);
        legacyHost.BackupDestinationParentDirectory = @"C:\Backups";
        legacyHost.BackupDirectoryName = "TraceFold backup";
        await legacyHost.CreateBackupCommand.ExecuteAsync(null);
        Assert.False(legacyHost.CanOpenCreatedBackupFolder);
        await legacyHost.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        Assert.Equal(0, legacyHostOpener.Calls);

        var mismatchedLegacyOpener =
            new RecordingCreatedBackupFolderOpener();
        DataProtectionViewModel managedWithLegacyResult = CreateViewModel(
            new RecordingProtectionBackend
            {
                BackupResult = BackupResult()
            },
            hostIdentity: managedHost,
            createdBackupFolderOpener: mismatchedLegacyOpener);
        managedWithLegacyResult.SetInspectionViewActive(true);
        managedWithLegacyResult.BackupDestinationParentDirectory =
            @"C:\Backups";
        managedWithLegacyResult.BackupDirectoryName =
            "TraceFold backup";
        await managedWithLegacyResult.CreateBackupCommand
            .ExecuteAsync(null);
        Assert.False(
            managedWithLegacyResult.CanOpenCreatedBackupFolder);
        await managedWithLegacyResult.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        Assert.Equal(0, mismatchedLegacyOpener.Calls);
    }

    [Fact]
    public async Task Created_backup_folder_open_is_single_flight_and_navigation_does_not_revive_it()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        var opener = new RecordingCreatedBackupFolderOpener();
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            createdBackupFolderOpener: opener);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        opener.Completion =
            new TaskCompletionSource<CreatedBackupFolderOpenResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        opener.IgnoreCancellation = true;
        Task opening = viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        await opener.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsOpeningCreatedBackupFolder);
        Assert.False(viewModel.CanOpenCreatedBackupFolder);
        Assert.Contains(
            "Asking Windows",
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.Ordinal);

        Task duplicate = viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        Assert.Equal(1, opener.Calls);

        viewModel.SetInspectionViewActive(false);
        Assert.True(
            Assert.Single(opener.Tokens).IsCancellationRequested);
        Assert.Equal(
            string.Empty,
            viewModel.OpenCreatedBackupFolderStatusMessage);
        Assert.False(viewModel.CanOpenCreatedBackupFolder);

        viewModel.SetInspectionViewActive(true);
        Assert.False(viewModel.CanOpenCreatedBackupFolder);
        opener.Completion.SetResult(
            new CreatedBackupFolderOpenResult(
                CreatedBackupFolderOpenOutcome.Requested));
        await Task.WhenAll(opening, duplicate).WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            string.Empty,
            viewModel.OpenCreatedBackupFolderStatusMessage);
        Assert.False(viewModel.IsOpeningCreatedBackupFolder);
        Assert.True(viewModel.CanOpenCreatedBackupFolder);
        Assert.Equal(1, opener.Calls);

        opener.Completion = null;
        opener.IgnoreCancellation = false;
        await viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        Assert.Equal(2, opener.Calls);
        Assert.Contains(
            "accepted",
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Replaced_created_backup_result_invalidates_the_old_open_request()
    {
        UserDataBackupCreationResult first = BackupResult();
        UserDataBackupCreationResult second = BackupResult(
            @"C:\Backups\Second",
            Manifest(
                backupId: Guid.Parse(
                    "22222222-3333-4444-8555-666666666666")));
        var backend = new RecordingProtectionBackend
        {
            BackupResult = first
        };
        var opener = new RecordingCreatedBackupFolderOpener();
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            createdBackupFolderOpener: opener);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        opener.Completion =
            new TaskCompletionSource<CreatedBackupFolderOpenResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        opener.IgnoreCancellation = true;
        Task oldOpening = viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        await opener.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        backend.BackupResult = second;
        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.True(
            Assert.Single(opener.Tokens).IsCancellationRequested);
        Assert.Equal(
            string.Empty,
            viewModel.OpenCreatedBackupFolderStatusMessage);
        Assert.False(viewModel.CanOpenCreatedBackupFolder);
        opener.Completion.SetResult(
            new CreatedBackupFolderOpenResult(
                CreatedBackupFolderOpenOutcome.Requested));
        await oldOpening.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(
            string.Empty,
            viewModel.OpenCreatedBackupFolderStatusMessage);
        Assert.False(viewModel.IsOpeningCreatedBackupFolder);
        Assert.True(viewModel.CanOpenCreatedBackupFolder);

        opener.Completion = null;
        opener.IgnoreCancellation = false;
        await viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);

        Assert.Equal(2, opener.Calls);
        Assert.Same(second, opener.Results[1]);
        Assert.Contains(
            second.BackupDirectory,
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            first.BackupDirectory,
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Created_backup_folder_outcomes_are_explicit_and_retryable()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        var opener = new RecordingCreatedBackupFolderOpener();
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            createdBackupFolderOpener: opener);
        await viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        Assert.Equal(0, opener.Calls);
        Assert.Equal(
            string.Empty,
            viewModel.OpenCreatedBackupFolderStatusMessage);

        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);
        var cases = new[]
        {
            (
                CreatedBackupFolderOpenOutcome.Unavailable,
                "backup_folder.unavailable",
                "cannot be opened"),
            (
                CreatedBackupFolderOpenOutcome.Rejected,
                "backup_folder.request_rejected",
                "cannot be opened right now"),
            (
                CreatedBackupFolderOpenOutcome.Failed,
                "backup_folder.launch_failed",
                "did not complete")
        };
        foreach (var (outcome, code, expected) in cases)
        {
            opener.Result =
                new CreatedBackupFolderOpenResult(outcome, code);
            await viewModel.OpenCreatedBackupFolderCommand
                .ExecuteAsync(null);
            Assert.Contains(
                expected,
                viewModel.OpenCreatedBackupFolderStatusMessage,
                StringComparison.OrdinalIgnoreCase);
            Assert.Contains(
                code,
                viewModel.OpenCreatedBackupFolderStatusMessage,
                StringComparison.Ordinal);
            Assert.True(viewModel.CanOpenCreatedBackupFolder);
        }

        opener.Error = new InvalidOperationException("probe");
        await viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        Assert.Contains(
            "backup_folder.open_failed",
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.Ordinal);
        Assert.True(viewModel.CanOpenCreatedBackupFolder);

        opener.Error = null;
        opener.Result = new CreatedBackupFolderOpenResult(
            CreatedBackupFolderOpenOutcome.Requested);
        await viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        Assert.Contains(
            "accepted",
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "does not confirm",
            viewModel.OpenCreatedBackupFolderStatusMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(5, opener.Calls);
    }

    [Fact]
    public async Task Deactivate_waits_for_created_backup_folder_open_and_suppresses_late_status()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        var opener = new RecordingCreatedBackupFolderOpener();
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            createdBackupFolderOpener: opener);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.CreateBackupCommand.ExecuteAsync(null);
        opener.Completion =
            new TaskCompletionSource<CreatedBackupFolderOpenResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        opener.IgnoreCancellation = true;
        Task opening = viewModel.OpenCreatedBackupFolderCommand
            .ExecuteAsync(null);
        await opener.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task deactivation = viewModel.DeactivateAsync();

        Assert.True(
            Assert.Single(opener.Tokens).IsCancellationRequested);
        Assert.False(deactivation.IsCompleted);
        opener.Completion.SetResult(
            new CreatedBackupFolderOpenResult(
                CreatedBackupFolderOpenOutcome.Requested));
        await Task.WhenAll(opening, deactivation).WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            string.Empty,
            viewModel.OpenCreatedBackupFolderStatusMessage);
        Assert.False(viewModel.IsOpeningCreatedBackupFolder);
        Assert.False(viewModel.CanOpenCreatedBackupFolder);
        Assert.False(viewModel.CanInspectCreatedBackup);
    }

    [Fact]
    public async Task Metadata_flush_failure_prevents_backup_and_releases_gate()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        var gate = new RecordingWriteGate();
        var editors = new RecordingEditorRegistry
        {
            FlushError = new AggregateException(
                new MetadataFlushFailedException("metadata.write_failed"))
        };
        DataProtectionViewModel viewModel =
            CreateViewModel(backend, gate, editors);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Null(backend.BackupRequest);
        Assert.Contains(
            "metadata.write_failed",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
    }

    [Fact]
    public async Task Backup_owned_operation_failure_preserves_typed_code()
    {
        var failure = new UserDataProtectionBackupFailure(
            UserDataProtectionBackupErrorCode.OperationCreateFailed,
            "acquire",
            "The owned backup operation could not be created.",
            null,
            null,
            null,
            null,
            null,
            [],
            null);
        var backend = new RecordingProtectionBackend
        {
            BackupError = new UserDataProtectionBackupException(failure)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Contains(
            UserDataProtectionBackupErrorCode.OperationCreateFailed,
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stopped_gate_prevents_backup_and_metadata_flush()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        var gate = new RecordingWriteGate();
        var editors = new RecordingEditorRegistry();
        DataProtectionViewModel viewModel =
            CreateViewModel(backend, gate, editors);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        gate.StopAccepting();

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Null(backend.BackupRequest);
        Assert.Equal(0, editors.FlushCalls);
        Assert.Contains(
            "desktop.ui_writes_stopped",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backup_cancel_during_creation_releases_gate_and_retry_succeeds()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult(),
            BackupCompletion =
                new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var gate = new RecordingWriteGate();
        DataProtectionViewModel viewModel =
            CreateViewModel(backend, gate);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        Task first = viewModel.CreateBackupCommand.ExecuteAsync(null);
        await backend.BackupStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(gate.IsActive);
        Assert.True(viewModel.IsBusy);
        Assert.True(viewModel.IsBackupCreating);
        Assert.True(viewModel.CanCancelBackup);
        Assert.False(viewModel.CanCreateBackup);

        viewModel.CancelBackupCommand.Execute(null);
        Assert.False(viewModel.CanCancelBackup);
        await first.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(backend.BackupCancellationToken.IsCancellationRequested);
        Assert.Contains(
            "no completed backup result",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.IsBackupCreating);
        Assert.True(viewModel.CanCreateBackup);
        Assert.Empty(backend.CancelledReviews);

        backend.BackupCompletion = null;
        backend.ResetBackupStarted();
        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Equal(2, backend.BackupCalls);
        Assert.Contains(
            "Backup created",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
    }

    [Fact]
    public async Task Backup_cancel_during_metadata_flush_never_calls_backend_and_retry_succeeds()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        var gate = new RecordingWriteGate();
        var editors = new RecordingEditorRegistry
        {
            FlushCompletion =
                new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        DataProtectionViewModel viewModel =
            CreateViewModel(backend, gate, editors);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        Task first = viewModel.CreateBackupCommand.ExecuteAsync(null);
        await editors.FlushStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(gate.IsActive);
        Assert.Equal(0, backend.BackupCalls);

        viewModel.CancelBackupCommand.Execute(null);
        await first.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(editors.FlushCancellationToken.IsCancellationRequested);
        Assert.Equal(0, backend.BackupCalls);
        Assert.Contains(
            "before it started",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
        Assert.False(viewModel.IsBusy);

        editors.FlushCompletion = null;
        editors.ResetFlushStarted();
        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Equal(1, backend.BackupCalls);
        Assert.Contains(
            "Backup created",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
    }

    [Fact]
    public async Task Host_lease_cancel_during_token_ignoring_flush_prevents_backup_creation()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult()
        };
        var gate = new RecordingWriteGate();
        var editors = new RecordingEditorRegistry
        {
            FlushCompletion =
                new(TaskCreationOptions.RunContinuationsAsynchronously),
            FlushIgnoresCancellation = true
        };
        DataProtectionViewModel viewModel =
            CreateViewModel(backend, gate, editors);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        Task running = viewModel.CreateBackupCommand.ExecuteAsync(null);
        await editors.FlushStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        gate.CancelLease();
        editors.FlushCompletion.SetResult();
        await running.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, backend.BackupCalls);
        Assert.Contains(
            "current Host canceled",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.IsBackupCreating);
    }

    [Fact]
    public async Task Host_lease_cancel_is_observed_by_backend_after_creation_starts()
    {
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult(),
            BackupCompletion =
                new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var gate = new RecordingWriteGate();
        DataProtectionViewModel viewModel =
            CreateViewModel(backend, gate);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        Task running = viewModel.CreateBackupCommand.ExecuteAsync(null);
        await backend.BackupStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        gate.CancelLease();
        await running.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, backend.BackupCalls);
        Assert.True(backend.BackupCancellationToken.IsCancellationRequested);
        Assert.Contains(
            "current Host canceled",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Published_backup_wins_when_cancel_arrives_before_ui_completion()
    {
        var completion =
            new TaskCompletionSource<UserDataBackupCreationResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingProtectionBackend
        {
            BackupResult = BackupResult(),
            BackupCompletion = completion,
            WaitForBackupCompletionDespiteCancellation = true
        };
        var gate = new RecordingWriteGate();
        DataProtectionViewModel viewModel =
            CreateViewModel(backend, gate);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        Task running = viewModel.CreateBackupCommand.ExecuteAsync(null);
        await backend.BackupStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.CancelBackupCommand.Execute(null);
        completion.SetResult(BackupResult());
        await running.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Contains(
            "Backup created",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "published and is kept",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "was canceled before publication",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Release_failure_after_publish_keeps_created_backup_and_cleanup_fact()
    {
        UserDataBackupCreationResult created = BackupResult();
        var cleanupPrimary = new IOException("release failed");
        var cleanup = new UserDataProtectionBackupCleanupFailure(
            UserDataProtectionBackupErrorCode.OperationReleaseFailed,
            "operation-release",
            cleanupPrimary.Message,
            cleanupPrimary.GetType().FullName!,
            cleanupPrimary);
        var failure = new UserDataProtectionBackupFailure(
            UserDataProtectionBackupErrorCode.OperationReleaseFailed,
            "operation-release",
            cleanup.Message,
            Guid.NewGuid(),
            @"C:\Backups\.owned",
            ReservationCommitted: true,
            PromotionCommitted: true,
            OperationReleased: null,
            [created.BackupDirectory],
            cleanupPrimary,
            CreatedBackup: created,
            CleanupFailure: cleanup);
        var backend = new RecordingProtectionBackend
        {
            BackupError = new UserDataProtectionBackupException(
                failure,
                cleanupPrimary)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Contains(
            created.BackupDirectory,
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "cleanup or release was not confirmed",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            cleanup.Code,
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.True(viewModel.CanInspectCreatedBackup);
        Assert.Empty(backend.InspectionPaths);
    }

    [Fact]
    public async Task Canceled_before_publish_preserves_cleanup_failure_status()
    {
        var cleanupPrimary = new IOException("release failed");
        var cleanup = new UserDataProtectionBackupCleanupFailure(
            UserDataProtectionBackupErrorCode.OperationReleaseFailed,
            "operation-release",
            cleanupPrimary.Message,
            cleanupPrimary.GetType().FullName!,
            cleanupPrimary);
        var writeFailure = new UserDataBackupWriteFailure(
            "database-backup",
            Guid.NewGuid(),
            @"C:\Backups\.owned",
            @"C:\Backups\.partial",
            @"C:\Backups\TraceFold backup",
            StagingDirectoryCreated: true,
            FinalPublished: false);
        var canceled = new OperationCanceledException("backup canceled");
        var failure = new UserDataProtectionBackupFailure(
            UserDataProtectionBackupErrorCode.Cancelled,
            "database-backup",
            canceled.Message,
            Guid.NewGuid(),
            @"C:\Backups\.owned",
            ReservationCommitted: true,
            PromotionCommitted: null,
            OperationReleased: null,
            [writeFailure.StagingDirectory],
            canceled,
            WriteFailure: writeFailure,
            CleanupFailure: cleanup);
        UserDataProtectionBackupCancellation.AttachFailure(
            canceled,
            failure);
        var backend = new RecordingProtectionBackend
        {
            BackupError = canceled
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Contains(
            "before publication",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "database-backup",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            cleanup.Code,
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backup_request_preview_tracks_mode_and_exact_pending_ids()
    {
        Guid firstId = Guid.Parse(
            "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA");
        Guid secondId = Guid.Parse(
            "BBBBBBBB-BBBB-4BBB-8BBB-BBBBBBBBBBBB");
        var backend = new RecordingProtectionBackend
        {
            Candidates =
            [
                new UserDataBackupOriginalCandidate(
                    secondId,
                    "second.jpg",
                    "Second",
                    MediaKind.Image,
                    819,
                    4),
                new UserDataBackupOriginalCandidate(
                    firstId,
                    "first.jpg",
                    "First",
                    MediaKind.Image,
                    693,
                    3)
            ],
            BackupResult = BackupResult()
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        BackupIntentOption metadataOnly = viewModel.BackupIntentOptions.Single(
            option => option.Value == UserDataBackupIntent.MetadataOnly);
        BackupIntentOption selectedOriginals =
            viewModel.BackupIntentOptions.Single(
                option =>
                    option.Value == UserDataBackupIntent.SelectedOriginals);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        var changedProperties = new List<string?>();
        viewModel.PropertyChanged += (_, args) =>
            changedProperties.Add(args.PropertyName);

        viewModel.SelectedBackupIntent = selectedOriginals;
        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        foreach (BackupOriginalCandidateViewModel row in
                 viewModel.BackupOriginalCandidates)
        {
            row.IsSelected = true;
        }

        Assert.Equal(2, viewModel.SelectedOriginalCount);
        Assert.Equal(2, viewModel.BackupRequestOriginalCount);
        Assert.Contains(
            selectedOriginals.Label,
            viewModel.BackupRequestScopeText,
            StringComparison.Ordinal);
        Assert.EndsWith(
            ": 2",
            viewModel.BackupRequestOriginalCountText,
            StringComparison.Ordinal);
        Assert.Contains(
            nameof(DataProtectionViewModel.BackupRequestOriginalCountText),
            changedProperties);

        changedProperties.Clear();
        viewModel.SelectedBackupIntent = metadataOnly;

        Assert.Equal(2, viewModel.SelectedOriginalCount);
        Assert.Equal(0, viewModel.BackupRequestOriginalCount);
        Assert.Contains(
            metadataOnly.Label,
            viewModel.BackupRequestScopeText,
            StringComparison.Ordinal);
        Assert.EndsWith(
            ": 0",
            viewModel.BackupRequestOriginalCountText,
            StringComparison.Ordinal);
        Assert.Contains(
            nameof(DataProtectionViewModel.BackupRequestOriginalCountText),
            changedProperties);
        Assert.Equal(0, backend.BackupCalls);
        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Equal(1, backend.BackupCalls);
        Assert.Equal(UserDataBackupIntent.MetadataOnly, backend.BackupRequest?.Intent);
        Assert.Null(backend.BackupRequest?.SelectedAssetIds);
        Assert.Equal(2, viewModel.SelectedOriginalCount);

        viewModel.SelectedBackupIntent = selectedOriginals;
        Assert.Equal(2, viewModel.BackupRequestOriginalCount);

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        Assert.Equal(2, backend.BackupCalls);
        Assert.Equal(
            new[] { secondId, firstId },
            backend.BackupRequest?.SelectedAssetIds);
    }

    [Fact]
    public void Backup_request_preview_uses_the_host_bound_space_identity()
    {
        SpaceId firstId = SpaceId.Parse(
            "11111111-2222-4333-8444-aaaaabcdef12");
        SpaceId secondId = SpaceId.Parse(
            "22222222-2222-4333-8444-bbbbabcdef12");
        DataProtectionViewModel first = CreateViewModel(
            new RecordingProtectionBackend(),
            hostIdentity: new DesktopSpaceIdentity(
                SpaceContext(
                    firstId,
                    @"C:\spaces\first",
                    "Duplicate")));
        DataProtectionViewModel second = CreateViewModel(
            new RecordingProtectionBackend(),
            hostIdentity: new DesktopSpaceIdentity(
                SpaceContext(
                    secondId,
                    @"C:\spaces\second",
                    "Duplicate")));
        DataProtectionViewModel legacy = CreateViewModel(
            new RecordingProtectionBackend(),
            hostIdentity: new DesktopSpaceIdentity(ManagedContext: null));

        Assert.Equal("Duplicate", first.HostIdentityDisplayName);
        Assert.Equal(first.HostIdentityDisplayName, second.HostIdentityDisplayName);
        Assert.Equal(firstId.ToString(), first.HostIdentityFullSpaceId);
        Assert.Equal(secondId.ToString(), second.HostIdentityFullSpaceId);
        Assert.NotEqual(
            first.HostIdentityFullSpaceId,
            second.HostIdentityFullSpaceId);
        Assert.Equal("Legacy workspace", legacy.HostIdentityDisplayName);
        Assert.Equal("Not assigned", legacy.HostIdentityFullSpaceId);
    }

    [Fact]
    public async Task Selected_original_backup_uses_explicit_candidate_ids()
    {
        Guid assetId = Guid.Parse(
            "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA");
        var backend = new RecordingProtectionBackend
        {
            Candidates =
            [
                new UserDataBackupOriginalCandidate(
                    assetId,
                    "photo.jpg",
                    "Trip",
                    MediaKind.Image,
                    693,
                    3)
            ],
            BackupResult = BackupResult()
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SelectedBackupIntent =
            viewModel.BackupIntentOptions.Single(option =>
                option.Value == UserDataBackupIntent.SelectedOriginals);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";

        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        Assert.Single(viewModel.BackupOriginalCandidates);
        Assert.False(viewModel.CanCreateBackup);
        viewModel.BackupOriginalCandidates[0].IsSelected = true;
        Assert.True(viewModel.CanCreateBackup);

        await viewModel.CreateBackupCommand.ExecuteAsync(null);

        IReadOnlyList<Guid> selected =
            backend.BackupRequest?.SelectedAssetIds ?? [];
        Assert.Equal(new[] { assetId }, selected);
        Assert.Equal(
            UserDataBackupIntent.SelectedOriginals,
            backend.BackupRequest?.Intent);
    }

    [Fact]
    public async Task Selected_originals_survive_searches_and_incremental_removal()
    {
        Guid firstId = Guid.Parse(
            "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA");
        Guid secondId = Guid.Parse(
            "BBBBBBBB-BBBB-4BBB-8BBB-BBBBBBBBBBBB");
        var backend = new RecordingProtectionBackend
        {
            Candidates =
            [
                new UserDataBackupOriginalCandidate(
                    firstId,
                    "first.jpg",
                    "Same label",
                    MediaKind.Image,
                    693,
                    3)
            ],
            BackupResult = BackupResult()
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SelectedBackupIntent =
            viewModel.BackupIntentOptions.Single(option =>
                option.Value == UserDataBackupIntent.SelectedOriginals);
        viewModel.BackupDestinationParentDirectory = @"C:\Backups";
        viewModel.BackupDirectoryName = "TraceFold backup";
        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        viewModel.BackupOriginalCandidates[0].IsSelected = true;
        SelectedBackupOriginalViewModel firstSelectedRow =
            Assert.Single(viewModel.SelectedBackupOriginals);

        backend.Candidates =
        [
            new UserDataBackupOriginalCandidate(
                secondId,
                "second.jpg",
                "Same label",
                MediaKind.Image,
                819,
                4)
        ];
        viewModel.BackupSearchText = "second";
        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        viewModel.BackupOriginalCandidates[0].IsSelected = true;
        SelectedBackupOriginalViewModel secondSelectedRow =
            viewModel.SelectedBackupOriginals.Single(
                row => row.AssetId == secondId);

        Assert.Equal(2, viewModel.SelectedOriginalCount);
        Assert.Same(
            firstSelectedRow,
            viewModel.SelectedBackupOriginals[0]);
        Assert.Contains(
            viewModel.SelectedBackupOriginals,
            row => row.AssetId == secondId);

        viewModel.SelectedBackupOriginals.Single(
            row => row.AssetId == firstId)
            .RemoveCommand.Execute(null);
        Assert.Equal(1, viewModel.SelectedOriginalCount);
        Assert.Same(
            secondSelectedRow,
            viewModel.SelectedBackupOriginals.Single());
        Assert.False(viewModel.BackupOriginalCandidates[0].IsSelected
            && viewModel.BackupOriginalCandidates[0].AssetId == firstId);

        await viewModel.CreateBackupCommand.ExecuteAsync(null);
        Assert.Equal(
            new[] { secondId },
            backend.BackupRequest?.SelectedAssetIds);
    }

    [Fact]
    public async Task Failed_or_stale_candidate_loads_do_not_replace_selection()
    {
        Guid selectedId = Guid.Parse(
            "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA");
        Guid staleId = Guid.Parse(
            "BBBBBBBB-BBBB-4BBB-8BBB-BBBBBBBBBBBB");
        var backend = new RecordingProtectionBackend
        {
            Candidates =
            [
                new UserDataBackupOriginalCandidate(
                    selectedId,
                    "selected.jpg",
                    "Selected",
                    MediaKind.Image,
                    10,
                    1)
            ]
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SelectedBackupIntent =
            viewModel.BackupIntentOptions.Single(option =>
                option.Value == UserDataBackupIntent.SelectedOriginals);
        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        viewModel.BackupOriginalCandidates[0].IsSelected = true;

        backend.SearchError = new IOException("candidate search failed");
        viewModel.BackupSearchText = "fails";
        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        Assert.Equal(1, viewModel.SelectedOriginalCount);
        Assert.Empty(viewModel.BackupOriginalCandidates);
        Assert.Contains(
            "backup.originals.load_failed",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);

        backend.SearchError = null;
        backend.ResetSearchStarted();
        backend.SearchCompletion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.BackupSearchText = "stale";
        Task staleSearch =
            viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        await backend.SearchStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.BackupSearchText = "newer query";
        backend.SearchCompletion.SetResult(
            new UserDataBackupOriginalCandidatePage(
                [
                    new UserDataBackupOriginalCandidate(
                        staleId,
                        "stale.jpg",
                        "Stale",
                        MediaKind.Image,
                        20,
                        2)
                ],
                1,
                null));
        await staleSearch;

        Assert.Equal(1, viewModel.SelectedOriginalCount);
        Assert.Equal(selectedId, Assert.Single(
            viewModel.SelectedBackupOriginals).AssetId);
        Assert.DoesNotContain(
            viewModel.BackupOriginalCandidates,
            row => row.AssetId == staleId);
    }

    [Fact]
    public async Task Previous_search_row_cannot_change_selection_after_refresh()
    {
        Guid assetId = Guid.Parse(
            "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA");
        var backend = new RecordingProtectionBackend
        {
            Candidates =
            [
                new UserDataBackupOriginalCandidate(
                    assetId,
                    "asset.jpg",
                    "Asset",
                    MediaKind.Image,
                    10,
                    1)
            ]
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SelectedBackupIntent =
            viewModel.BackupIntentOptions.Single(option =>
                option.Value == UserDataBackupIntent.SelectedOriginals);
        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        BackupOriginalCandidateViewModel oldRow =
            Assert.Single(viewModel.BackupOriginalCandidates);

        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        Assert.NotSame(
            oldRow,
            Assert.Single(viewModel.BackupOriginalCandidates));

        oldRow.IsSelected = true;
        Assert.Equal(0, viewModel.SelectedOriginalCount);
        Assert.Empty(viewModel.SelectedBackupOriginals);
    }

    [Fact]
    public async Task Query_change_clears_stale_rows_and_restores_checkbox_truth()
    {
        Guid assetId = Guid.Parse(
            "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA");
        var backend = new RecordingProtectionBackend
        {
            Candidates =
            [
                new UserDataBackupOriginalCandidate(
                    assetId,
                    "asset.jpg",
                    "Asset",
                    MediaKind.Image,
                    10,
                    1)
            ]
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SelectedBackupIntent =
            viewModel.BackupIntentOptions.Single(option =>
                option.Value == UserDataBackupIntent.SelectedOriginals);
        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        BackupOriginalCandidateViewModel row =
            Assert.Single(viewModel.BackupOriginalCandidates);
        row.IsSelected = true;

        viewModel.BackupSearchText = "changed";

        Assert.Empty(viewModel.BackupOriginalCandidates);
        Assert.Equal(1, viewModel.SelectedOriginalCount);
        Assert.Contains(
            "search text changed",
            viewModel.BackupStatusMessage,
            StringComparison.OrdinalIgnoreCase);
        row.IsSelected = false;
        Assert.True(row.IsSelected);
        Assert.Equal(1, viewModel.SelectedOriginalCount);
    }

    [Fact]
    public async Task Selection_limit_rejects_the_new_row_without_corrupting_count()
    {
        Guid visibleId = Guid.Parse(
            "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA");
        var backend = new RecordingProtectionBackend
        {
            Candidates =
            [
                new UserDataBackupOriginalCandidate(
                    visibleId,
                    "visible.jpg",
                    "Visible",
                    MediaKind.Image,
                    10,
                    1)
            ]
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SelectedBackupIntent =
            viewModel.BackupIntentOptions.Single(option =>
                option.Value == UserDataBackupIntent.SelectedOriginals);
        var selected = (Dictionary<Guid, UserDataBackupOriginalCandidate>)
            typeof(DataProtectionViewModel)
                .GetField(
                    "_selectedBackupOriginals",
                    BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(viewModel)!;
        for (int index = 0; index < UserDataBackupOriginalCandidateLimits
                 .MaximumSelectedAssets; index++)
        {
            Guid id = Guid.NewGuid();
            selected.Add(
                id,
                new UserDataBackupOriginalCandidate(
                    id,
                    $"{index}.jpg",
                    $"Existing {index}",
                    MediaKind.Image,
                    index,
                    index));
        }

        await viewModel.RefreshBackupCandidatesCommand.ExecuteAsync(null);
        viewModel.BackupOriginalCandidates[0].IsSelected = true;

        Assert.False(viewModel.BackupOriginalCandidates[0].IsSelected);
        Assert.Equal(
            UserDataBackupOriginalCandidateLimits.MaximumSelectedAssets,
            viewModel.SelectedOriginalCount);
        Assert.Empty(viewModel.SelectedBackupOriginals);
        Assert.Contains(
            "10,000",
            viewModel.BackupStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_failure_preserves_phase_registration_and_owned_paths()
    {
        Guid backupId = Guid.Parse(
            "BBBBBBBB-BBBB-4BBB-8BBB-BBBBBBBBBBBB");
        UserDataRestoreAppliedNewSpace applied =
            AppliedRestore(backupId);
        UserDataProtectionRestoreReview review = Review();
        string staging = @"C:\RestoreStaging\restore";
        string[] expectedKnownOwnedPaths =
        [
            staging,
            applied.DataRoot
        ];
        var knownOwnedPaths =
            new List<string>(expectedKnownOwnedPaths);
        var backend = new RecordingProtectionBackend
        {
            PrepareError = new UserDataProtectionRestoreException(
                new UserDataProtectionRestoreFailure(
                    "restore.newspace_apply_failed",
                    "apply",
                    "The apply failed.",
                    backupId,
                    staging,
                    "committed",
                    null,
                    knownOwnedPaths,
                    review.Preview,
                    Review: review,
                    Applied: applied,
                    CleanupFailure: new UserDataProtectionRestoreCleanupFailure(
                        "restore.newspace_cleanup_failed",
                        "release-lease",
                        "Lease cleanup failed.",
                        "IOException")),
                new IOException("apply failed"))
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);

        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        knownOwnedPaths[0] = @"C:\Mutated\staging";
        knownOwnedPaths.Add(@"C:\Mutated\extra");

        Assert.Contains(
            "restore.newspace_apply_failed",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "committed",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "Known owned paths retained: 2",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "restore.newspace_cleanup_failed",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            @"C:\Spaces\Restored",
            viewModel.RestoreAppliedText,
            StringComparison.Ordinal);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.RestoreAppliedVisibility);
        Assert.False(viewModel.CanOpenRestoredSpace);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.RestoreOpenVisibility);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.RestoreReviewVisibility);
        DataProtectionRestoreFailureSnapshot snapshot =
            Assert.IsType<DataProtectionRestoreFailureSnapshot>(
                viewModel.LatestRestoreFailure);
        Assert.Equal(
            expectedKnownOwnedPaths,
            snapshot.KnownOwnedPaths);
        Assert.Equal(
            expectedKnownOwnedPaths,
            snapshot.Failure.KnownOwnedPaths);
        Assert.Null(snapshot.Failure.Review);
        Assert.Same(applied, snapshot.Failure.Applied);
        Assert.Equal("committed", snapshot.Failure.RegistrationState);
        Assert.Equal(
            "restore.newspace_cleanup_failed",
            snapshot.Failure.CleanupFailure?.Code);
    }

    [Fact]
    public async Task Canceled_restore_reads_attached_failure_facts()
    {
        var cancellation = new OperationCanceledException();
        string[] expectedKnownOwnedPaths =
        [
            @"C:\RestoreStaging\partial",
            @"C:\RestoreStaging\partial\database.db"
        ];
        string[] knownOwnedPaths = [.. expectedKnownOwnedPaths];
        UserDataProtectionRestoreCancellation.AttachFailure(
            cancellation,
            new UserDataProtectionRestoreFailure(
                "restore.cancelled",
                "stage",
                "Canceled while staging.",
                Guid.Parse("CCCCCCCC-CCCC-4CCC-8CCC-CCCCCCCCCCCC"),
                @"C:\RestoreStaging\partial",
                null,
                null,
                knownOwnedPaths,
                null));
        var backend = new RecordingProtectionBackend
        {
            PrepareError = cancellation
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);

        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        knownOwnedPaths[0] = @"C:\Mutated\partial";

        Assert.Contains(
            "restore.cancelled",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "stage",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            @"C:\RestoreStaging\partial",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(
            Assembly.GetExecutingAssembly().Location,
            backend.PrepareRequest?.BackupManifestPath);
        Assert.Equal(
            @"C:\Spaces",
            backend.PrepareRequest?.TargetParentDirectory);
        Assert.Equal(
            "Restored",
            backend.PrepareRequest?.TargetDirectoryName);
        Assert.Equal(
            "Restored space",
            backend.PrepareRequest?.NewSpaceDisplayName);
        DataProtectionRestoreFailureSnapshot snapshot =
            Assert.IsType<DataProtectionRestoreFailureSnapshot>(
                viewModel.LatestRestoreFailure);
        Assert.Equal("restore.cancelled", snapshot.Failure.Code);
        Assert.Equal("stage", snapshot.Failure.Phase);
        Assert.Equal(
            expectedKnownOwnedPaths,
            snapshot.KnownOwnedPaths);
        Assert.Equal(
            expectedKnownOwnedPaths,
            snapshot.Failure.KnownOwnedPaths);
        Assert.Null(snapshot.Failure.Review);
    }

    [Theory]
    [InlineData("manifest")]
    [InlineData("parent")]
    [InlineData("directory")]
    [InlineData("display-name")]
    [InlineData("creation-mode")]
    public async Task Restore_input_change_during_prepare_discards_stale_review(
        string input)
    {
        UserDataProtectionRestoreReview review = Review();
        var completion = new TaskCompletionSource<UserDataProtectionRestoreReview>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = completion
        };
        var gate = new RecordingWriteGate();
        DataProtectionViewModel viewModel = CreateViewModel(backend, gate);
        SetValidRestoreInputs(viewModel);

        Task prepare =
            viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        await backend.PrepareStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(gate.IsActive);
        switch (input)
        {
            case "manifest":
                viewModel.BackupManifestPath =
                    Assembly.GetExecutingAssembly().Location + ".changed";
                break;
            case "parent":
                viewModel.RestoreTargetParentDirectory = @"C:\Changed";
                break;
            case "directory":
                viewModel.RestoreTargetDirectoryName =
                    "Changed while preparing";
                break;
            case "display-name":
                viewModel.RestoreNewSpaceDisplayName =
                    "Changed while preparing";
                break;
            case "creation-mode":
                viewModel.SelectedCreationMode =
                    viewModel.RestoreCreationModeOptions.Single(option =>
                        option.Value
                            == UserDataRestoreNewSpaceCreationMode
                                .BootstrapNamespaceAndCreate);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(input));
        }

        completion.SetResult(review);
        await prepare;

        Assert.DoesNotContain("retained", viewModel.RestoreStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        Assert.False(viewModel.CanApplyRestore);
        Assert.False(viewModel.RestoreConfirmed);
        Assert.Equal(0, backend.ApplyCalls);
        Assert.False(gate.IsActive);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.RestoreReviewVisibility);
        Assert.Contains(
            "Input changed",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            review.Preview.StagingDirectory,
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unchanged_restore_inputs_publish_review_for_confirmation()
    {
        UserDataProtectionRestoreReview review = Review();
        var completion = new TaskCompletionSource<UserDataProtectionRestoreReview>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = completion
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);

        Task prepare =
            viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        await backend.PrepareStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        completion.SetResult(review);
        await prepare;

        Assert.False(viewModel.CanApplyRestore);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.RestoreReviewVisibility);
        viewModel.RestoreConfirmed = true;
        Assert.True(viewModel.CanApplyRestore);
    }

    [Fact]
    public async Task Apply_uses_the_published_review_and_confirmation_target()
    {
        UserDataProtectionRestoreReview review = Review();
        var completion = new TaskCompletionSource<UserDataProtectionRestoreReview>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = completion,
            ApplyError = new UserDataProtectionRestoreException(
                new UserDataProtectionRestoreFailure(
                    "restore.review_identity_mismatch",
                    "confirmation",
                    "The confirmation was rejected.",
                    review.Inspection.Manifest.BackupId,
                    review.Preview.StagingDirectory,
                    null,
                    null,
                    [],
                    review.Preview),
                new InvalidOperationException("confirmation rejected"))
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);
        Task prepare =
            viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        await backend.PrepareStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        completion.SetResult(review);
        await prepare;
        viewModel.RestoreConfirmed = true;

        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);

        Assert.Same(review, backend.AppliedReview);
        Assert.NotNull(backend.AppliedConfirmation);
        Assert.True(backend.AppliedConfirmation!.ConfirmRestore);
        Assert.Equal(
            review.Target,
            backend.AppliedConfirmation.Target);
    }

    [Fact]
    public async Task Restore_failure_snapshot_resets_on_new_prepare_and_successful_apply()
    {
        Guid backupId = Guid.Parse(
            "DDDDDDDD-DDDD-4DDD-8DDD-DDDDDDDDDDDD");
        var failure = new UserDataProtectionRestoreFailure(
            "restore.failed",
            "stage",
            "The restore failed.",
            backupId,
            @"C:\RestoreStaging\failed",
            null,
            null,
            [@"C:\RestoreStaging\failed"],
            null);
        var backend = new RecordingProtectionBackend
        {
            PrepareError = new UserDataProtectionRestoreException(
                failure,
                new IOException("prepare failed"))
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);

        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        Assert.NotNull(viewModel.LatestRestoreFailure);

        UserDataProtectionRestoreReview review = Review();
        var completion = new TaskCompletionSource<UserDataProtectionRestoreReview>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        backend.PrepareError = null;
        backend.PrepareCompletion = completion;
        backend.ResetPrepareStarted();
        Task prepare =
            viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        await backend.PrepareStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Null(viewModel.LatestRestoreFailure);

        completion.SetResult(review);
        await prepare;
        viewModel.RestoreConfirmed = true;
        backend.ApplyResult = new UserDataProtectionRestoreResult(
            review,
            review.Inspection,
            review.Preview,
            AppliedRestore(review.Inspection.Manifest.BackupId),
            []);
        typeof(DataProtectionViewModel)
            .GetField(
                "_latestRestoreFailure",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(
                viewModel,
                new DataProtectionRestoreFailureSnapshot(failure));

        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);

        Assert.Null(viewModel.LatestRestoreFailure);
    }

    [Fact]
    public async Task Restore_apply_is_unavailable_until_a_review_exists()
    {
        var backend = new RecordingProtectionBackend();
        DataProtectionViewModel viewModel = CreateViewModel(backend);

        Assert.False(viewModel.CanApplyRestore);
        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);
        Assert.Equal(0, backend.ApplyCalls);

        string source = File.ReadAllText(FindFile(
            "apps/media-desktop/src/TraceFold.Media.Desktop/Pages/"
            + "DataProtectionViewModel.cs"));
        Assert.Contains(
            "review.CreateConfirmation(confirmRestore: true)",
            source,
            StringComparison.Ordinal);

        var contracts = new Dictionary<
            string,
            (string Signature, string BackendCall)>(
            StringComparer.Ordinal)
        {
            ["InspectBackupCoreAsync"] = (
                "private async Task InspectBackupCoreAsync(",
                "_backend.InspectBackupAsync("),
            ["CreateBackupAsync"] = (
                "private async Task CreateBackupAsync(",
                "_backend.CreateBackupAsync("),
            ["PrepareRestoreAsync"] = (
                "private async Task PrepareRestoreAsync(",
                "_backend.PrepareRestoreAsync("),
            ["ApplyRestoreAsync"] = (
                "private async Task ApplyRestoreAsync(",
                "_backend.ApplyRestoreAsync("),
            ["OpenRestoredSpaceAsync"] = (
                "private async Task OpenRestoredSpaceAsync(",
                "_managedSpaces.RequestOpenAsync(")
        };
        Assert.Equal(
            contracts.Keys.Order(StringComparer.Ordinal),
            EnclosingMethodNames(source, "_uiWrites.Begin(")
                .Order(StringComparer.Ordinal));
        foreach ((
                     string method,
                     (string signature, string backendCall))
                 in contracts)
        {
            string body = SliceMethod(source, signature);
            int gate = body.IndexOf(
                "_uiWrites.Begin(",
                StringComparison.Ordinal);
            int write = body.IndexOf(
                backendCall,
                StringComparison.Ordinal);
            Assert.True(gate >= 0, method + " must acquire the shared UI gate.");
            Assert.True(
                write > gate,
                method + " must call its backend only after acquiring the gate.");
            Assert.Single(
                Regex.Matches(body, "_uiWrites\\.Begin\\(").Cast<Match>());
        }

        string applyBody = SliceMethod(
            source,
            "private async Task ApplyRestoreAsync(");
        int request = applyBody.IndexOf("applying = _backend.ApplyRestoreAsync(", StringComparison.Ordinal);
        int accepted = applyBody.IndexOf("submitted = true;", StringComparison.Ordinal);
        int awaited = applyBody.IndexOf("await applying;", StringComparison.Ordinal);
        Assert.True(request >= 0 && accepted > request && awaited > accepted);
        Assert.Single(Regex.Matches(applyBody, "_backend\\.ApplyRestoreAsync\\(").Cast<Match>());
        Assert.Contains(
            "review.CreateConfirmation(confirmRestore: true)",
            applyBody,
            StringComparison.Ordinal);
        Assert.Single(
            Regex.Matches(
                source,
                "_metadataEditors\\.FlushAllAsync\\(").Cast<Match>());
    }

    [Fact]
    public async Task Successful_apply_can_request_the_exact_restored_space()
    {
        UserDataProtectionRestoreReview review = Review();
        var spaces = new RecordingSpacesBackend();
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review),
            ApplyResult = new UserDataProtectionRestoreResult(
                review,
                review.Inspection,
                review.Preview,
                AppliedRestore(review.Inspection.Manifest.BackupId),
                [])
        };
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            spaces: spaces);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        viewModel.RestoreConfirmed = true;
        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);

        Assert.True(viewModel.CanOpenRestoredSpace);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.RestoreOpenVisibility);
        await viewModel.OpenRestoredSpaceCommand.ExecuteAsync(null);

        Assert.Equal(
            [AppliedRestore(review.Inspection.Manifest.BackupId).SpaceId],
            spaces.RequestedSpaces);
        Assert.Contains(
            "Open requested",
            viewModel.RestoreOpenStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            AppliedRestore(review.Inspection.Manifest.BackupId)
                .SpaceId.ToString(),
            viewModel.RestoreAppliedText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failed_open_request_keeps_the_result_and_allows_retry()
    {
        UserDataProtectionRestoreReview review = Review();
        var spaces = new RecordingSpacesBackend
        {
            RequestResult = new(false, "space.open.resolve_failed")
        };
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review),
            ApplyResult = new UserDataProtectionRestoreResult(
                review,
                review.Inspection,
                review.Preview,
                AppliedRestore(review.Inspection.Manifest.BackupId),
                [])
        };
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            spaces: spaces);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        viewModel.RestoreConfirmed = true;
        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);

        await viewModel.OpenRestoredSpaceCommand.ExecuteAsync(null);

        Assert.Single(spaces.RequestedSpaces);
        Assert.Contains(
            "space.open.resolve_failed",
            viewModel.RestoreOpenStatusMessage,
            StringComparison.Ordinal);
        Assert.True(viewModel.CanOpenRestoredSpace);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.RestoreOpenVisibility);

        spaces.RequestResult = new(true, null);
        await viewModel.OpenRestoredSpaceCommand.ExecuteAsync(null);

        Assert.Equal(2, spaces.RequestedSpaces.Count);
        Assert.Contains(
            "Open requested",
            viewModel.RestoreOpenStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_restored_space_is_single_flight()
    {
        UserDataProtectionRestoreReview review = Review();
        var completion =
            new TaskCompletionSource<ManagedSpaceLaunchRequestResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var spaces = new RecordingSpacesBackend
        {
            RequestCompletion = completion
        };
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review),
            ApplyResult = new UserDataProtectionRestoreResult(
                review,
                review.Inspection,
                review.Preview,
                AppliedRestore(review.Inspection.Manifest.BackupId),
                [])
        };
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            spaces: spaces);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        viewModel.RestoreConfirmed = true;
        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);

        Task first = viewModel.OpenRestoredSpaceCommand.ExecuteAsync(null);
        await spaces.RequestStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.False(viewModel.CanOpenRestoredSpace);
        await viewModel.OpenRestoredSpaceCommand.ExecuteAsync(null);
        Assert.Single(spaces.RequestedSpaces);

        completion.SetResult(new(true, null));
        await first;
        Assert.True(viewModel.CanOpenRestoredSpace);
    }

    [Fact]
    public async Task Restore_input_change_keeps_result_but_disables_open()
    {
        UserDataProtectionRestoreReview review = Review();
        var spaces = new RecordingSpacesBackend();
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review),
            ApplyResult = new UserDataProtectionRestoreResult(
                review,
                review.Inspection,
                review.Preview,
                AppliedRestore(review.Inspection.Manifest.BackupId),
                [])
        };
        DataProtectionViewModel viewModel = CreateViewModel(
            backend,
            spaces: spaces);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        viewModel.RestoreConfirmed = true;
        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);

        viewModel.RestoreTargetDirectoryName = "Changed after apply";
        await viewModel.WaitForRestoreCleanupAsync();

        Assert.False(viewModel.CanOpenRestoredSpace);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.RestoreOpenVisibility);
        Assert.Contains(
            AppliedRestore(review.Inspection.Manifest.BackupId).DataRoot,
            viewModel.RestoreAppliedText,
            StringComparison.Ordinal);
        await viewModel.OpenRestoredSpaceCommand.ExecuteAsync(null);
        Assert.Empty(spaces.RequestedSpaces);
    }

    [Fact]
    public async Task Stopped_gate_prevents_restore_apply_after_review_and_confirmation()
    {
        UserDataProtectionRestoreReview review = Review();
        var backend = new RecordingProtectionBackend();
        var gate = new RecordingWriteGate();
        DataProtectionViewModel viewModel = CreateViewModel(backend, gate);
        typeof(DataProtectionViewModel)
            .GetField(
                "_restoreReview",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, review);
        viewModel.RestoreConfirmed = true;
        Assert.True(viewModel.CanApplyRestore);
        gate.StopAccepting();

        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);

        Assert.Equal(0, backend.ApplyCalls);
        Assert.Contains(
            "desktop.ui_writes_stopped",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rejected", false)]
    [InlineData("rejected", true)]
    [InlineData("cancelled", false)]
    [InlineData("synchronous-failure", false)]
    public async Task Restore_admission_failure_closes_exact_review_and_waits_for_release(
        string stop, bool cleanupFails)
    {
        var token = TestContext.Current.CancellationToken;
        var review = Review();
        var gate = new RecordingWriteGate();
        var release = new TaskCompletionSource<UserDataProtectionRestoreCleanupFailure?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review),
            CancelCompletion = release,
            CancelResult = cleanupFails
                ? new("restore.cleanup_failed", "release", "Still held", "IOException") : null,
            ThrowOnApply = stop == "synchronous-failure"
        };
        var vm = CreateViewModel(backend, gate);
        SetValidRestoreInputs(vm);
        await vm.PrepareRestoreCommand.ExecuteAsync(null);
        vm.RestoreConfirmed = true;
        if (stop == "rejected")
            gate.StopAccepting();
        if (stop == "cancelled")
            gate.CancelLease();

        Task apply = vm.ApplyRestoreCommand.ExecuteAsync(null);
        Task leaving;
        try
        {
            Assert.Same(review, Assert.Single(backend.CancelledReviews));
            Assert.Equal(0, backend.ApplyCalls);
            Assert.False(vm.RestoreConfirmed);
            Assert.False(vm.CanApplyRestore);
            Assert.False(vm.CanCancelRestoreReview);
            Assert.True(vm.IsBusy);
            Assert.False(apply.IsCompleted);
            leaving = vm.DeactivateAsync();
            Assert.False(leaving.IsCompleted);
        }
        finally
        {
            release.TrySetResult(null);
        }
        await Task.WhenAll(apply, leaving).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Single(backend.CancelledReviews);
        Assert.False(vm.IsBusy);
        Assert.False(gate.IsActive);
        Assert.False(vm.CanOpenRestoredSpace);
        if (stop == "rejected")
            Assert.Contains("desktop.ui_writes_stopped", vm.RestoreStatusMessage, StringComparison.Ordinal);
        if (cleanupFails)
        {
            Assert.Contains("restore.cleanup_failed", vm.RestoreStatusMessage, StringComparison.Ordinal);
            Assert.Equal(review.Preview.StagingDirectory, vm.LatestRestoreFailure?.Failure.StagingDirectory);
        }
    }

    [Fact]
    public async Task Leaving_during_restore_prepare_waits_for_the_returned_review_to_be_released()
    {
        var token = TestContext.Current.CancellationToken;
        var review = Review();
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously),
            CancelCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var vm = CreateViewModel(backend);
        SetValidRestoreInputs(vm);
        Task prepare = vm.PrepareRestoreCommand.ExecuteAsync(null);
        await backend.PrepareStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task leaving = vm.DeactivateAsync();
        bool leftBeforePrepare = leaving.IsCompleted;
        backend.PrepareCompletion.SetResult(review);
        await backend.CancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        bool leftBeforeRelease = leaving.IsCompleted;
        backend.CancelCompletion.SetResult(null);
        await Task.WhenAll(prepare, leaving).WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.False(leftBeforePrepare);
        Assert.False(leftBeforeRelease);
        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        Assert.False(vm.CanCancelRestoreReview);
        Assert.False(vm.CanApplyRestore);
        Assert.Equal(0, backend.ApplyCalls);
        Assert.DoesNotContain("retained", vm.RestoreStatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Leaving_during_restore_apply_waits_without_cancelling_the_submitted_review(bool fail)
    {
        var token = TestContext.Current.CancellationToken;
        var review = Review();
        var gate = new RecordingWriteGate();
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review),
            ApplyCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var vm = CreateViewModel(backend, gate);
        SetValidRestoreInputs(vm);
        await vm.PrepareRestoreCommand.ExecuteAsync(null);
        vm.RestoreConfirmed = true;
        Task apply = vm.ApplyRestoreCommand.ExecuteAsync(null);
        Assert.Same(review, backend.AppliedReview);
        Assert.True(gate.IsActive);
        Assert.Contains("Applying", vm.RestoreStatusMessage, StringComparison.Ordinal);
        bool stillConfirmed = vm.RestoreConfirmed;
        Task leaving = vm.DeactivateAsync();
        bool leftBeforeApply = leaving.IsCompleted;
        var applied = AppliedRestore(review.Inspection.Manifest.BackupId);
        if (fail)
            backend.ApplyCompletion.SetException(new IOException("backend failed"));
        else
            backend.ApplyCompletion.SetResult(new(review, review.Inspection, review.Preview, applied, []));
        await Task.WhenAll(apply, leaving).WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.False(leftBeforeApply);
        Assert.False(stillConfirmed);
        Assert.Empty(backend.CancelledReviews);
        Assert.Equal(1, backend.ApplyCalls);
        Assert.False(gate.IsActive);
        Assert.False(vm.CanOpenRestoredSpace);
        Assert.False(vm.CanApplyRestore);
        Assert.False(vm.IsBusy);
        if (fail)
            Assert.Contains("restore.apply_failed", vm.RestoreStatusMessage, StringComparison.Ordinal);
        else
            Assert.Contains(applied.SpaceId.ToString(), vm.RestoreAppliedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_prepare_observes_the_host_lease_and_does_not_publish_a_cancelled_review()
    {
        var token = TestContext.Current.CancellationToken;
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var gate = new RecordingWriteGate();
        var vm = CreateViewModel(backend, gate);
        SetValidRestoreInputs(vm);
        Task prepare = vm.PrepareRestoreCommand.ExecuteAsync(null);
        await backend.PrepareStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Contains("preparing", vm.RestoreStatusMessage, StringComparison.OrdinalIgnoreCase);
        gate.CancelLease();
        await prepare.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.False(vm.CanCancelRestoreReview);
        Assert.False(vm.CanApplyRestore);
        Assert.False(gate.IsActive);
        Assert.False(vm.IsBusy);
        Assert.Empty(backend.CancelledReviews);
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task Stopped_gate_prevents_restore_prepare()
    {
        var backend = new RecordingProtectionBackend();
        var gate = new RecordingWriteGate();
        DataProtectionViewModel viewModel = CreateViewModel(backend, gate);
        SetValidRestoreInputs(viewModel);
        gate.StopAccepting();

        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);

        Assert.Null(backend.PrepareRequest);
        Assert.Contains(
            "desktop.ui_writes_stopped",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.RestoreReviewVisibility);
    }

    private static UserDataBackupManifest PartialReviewManifest()
    {
        const string sourceSpace = "11111111-1111-4111-8111-111111111111";
        return Manifest("assigned", sourceSpace, Guid.NewGuid()) with
        {
            OriginalsIncluded = true,
            Completeness = UserDataBackupCompleteness.PartialWithOriginals,
            Originals = [new("included", "shared/same.png", "v1", 9, new string('C', 64))],
            OriginalIssues = [.. Enumerable.Range(0, 21).Reverse().Select(index =>
                new UserDataBackupOriginalIssue(
                    $"root-{index:D2}", "shared/same.png",
                    "backup.original_missing", "private raw detail"))]
        };
    }

    [Fact]
    public async Task Review_originals_page_by_identity_keep_other_warnings_and_require_confirmation()
    {
        UserDataBackupManifest manifest = PartialReviewManifest();
        UserDataProtectionRestoreReview review = Review(
            reviewedManifest: manifest,
            warnings: [
                new("restore.partial_data", "warning", "Partial backup"),
                new("restore.original_issue.backup.original_missing",
                    "warning", "root-00/shared/same.png: private raw detail"),
                new("restore.reconfirmation_required.sources", "reconfirmation", "Review sources")
            ]);
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);

        Assert.Contains(manifest.SourceSpaceId!, viewModel.ReviewOriginalsSummary, StringComparison.Ordinal);
        Assert.Contains("Included originals 1, omitted 21", viewModel.ReviewOriginalsSummary, StringComparison.Ordinal);
        Assert.Contains("restore.partial_data", viewModel.RestoreWarningsText, StringComparison.Ordinal);
        Assert.Contains("Review sources", viewModel.RestoreWarningsText, StringComparison.Ordinal);
        Assert.DoesNotContain("private raw detail", viewModel.RestoreWarningsText, StringComparison.Ordinal);
        Assert.True(viewModel.ReviewOmittedOnly);
        Assert.Equal(20, viewModel.ReviewOriginals.Count);
        Assert.Contains("1–20", viewModel.ReviewOriginalsPageText, StringComparison.Ordinal);
        Assert.Contains("root-00", viewModel.ReviewOriginals[0].RootKeyText, StringComparison.Ordinal);
        Assert.Contains("root-19", viewModel.ReviewOriginals[19].RootKeyText, StringComparison.Ordinal);
        Assert.All(viewModel.ReviewOriginals, row =>
        {
            Assert.Contains("shared/same.png", row.AccessibleName, StringComparison.Ordinal);
            Assert.Contains("backup.original_missing", row.AccessibleName, StringComparison.Ordinal);
            Assert.DoesNotContain("private raw detail", row.AccessibleName, StringComparison.Ordinal);
        });
        Assert.False(viewModel.ReviewPreviousOriginalsCommand.CanExecute(null));
        Assert.True(viewModel.ReviewNextOriginalsCommand.CanExecute(null));
        viewModel.ReviewNextOriginalsCommand.Execute(null);
        viewModel.ReviewNextOriginalsCommand.Execute(null);
        Assert.Contains("root-20", Assert.Single(viewModel.ReviewOriginals).RootKeyText, StringComparison.Ordinal);
        Assert.Contains("21–21", viewModel.ReviewOriginalsPageText, StringComparison.Ordinal);
        Assert.False(viewModel.ReviewNextOriginalsCommand.CanExecute(null));
        Assert.True(viewModel.ReviewPreviousOriginalsCommand.CanExecute(null));

        viewModel.ReviewOmittedOnly = false;
        Assert.Contains("1–20 of 22", viewModel.ReviewOriginalsPageText, StringComparison.Ordinal);
        Assert.Contains(new string('C', 64), viewModel.ReviewOriginals[0].DetailsText, StringComparison.Ordinal);
        viewModel.ReviewNextOriginalsCommand.Execute(null);
        Assert.Equal(2, viewModel.ReviewOriginals.Count);
        viewModel.ReviewPreviousOriginalsCommand.Execute(null);
        Assert.Contains("included", viewModel.ReviewOriginals[0].RootKeyText, StringComparison.Ordinal);
        Assert.False(viewModel.RestoreConfirmed);
        Assert.False(viewModel.CanApplyRestore);
        Assert.Empty(backend.InspectionPaths);
        Assert.Equal(0, backend.ApplyCalls);
        await viewModel.CancelRestoreReviewCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.ReviewOriginals);
        Assert.Empty(viewModel.ReviewOriginalsSummary);
        Assert.Empty(viewModel.RestoreWarningsText);
        Assert.False(viewModel.ReviewNextOriginalsCommand.CanExecute(null));
    }

    [Fact]
    public async Task Same_path_inspection_cannot_replace_a_review_and_failed_reprepare_clears_rows()
    {
        var backend = new RecordingProtectionBackend();
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        SetValidRestoreInputs(viewModel);
        UserDataProtectionRestoreReview review = Review(
            viewModel.BackupManifestPath, PartialReviewManifest());
        backend.PrepareCompletion = CompletedReview(review);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        viewModel.ReviewNextOriginalsCommand.Execute(null);
        viewModel.RestoreConfirmed = true;
        backend.Inspection = Inspection(Manifest(), viewModel.BackupManifestPath);
        await viewModel.InspectBackupCommand.ExecuteAsync(null);

        Assert.Single(backend.InspectionPaths);
        Assert.Empty(viewModel.InspectionOriginals);
        Assert.True(viewModel.ReviewOmittedOnly);
        Assert.Contains("root-20", Assert.Single(viewModel.ReviewOriginals).RootKeyText, StringComparison.Ordinal);
        Assert.True(viewModel.CanApplyRestore);
        viewModel.RestoreNewSpaceDisplayName = "Changed";
        await viewModel.WaitForRestoreCleanupAsync();
        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        Assert.Empty(viewModel.ReviewOriginals);
        Assert.Empty(viewModel.ReviewOriginalsPageText);
        Assert.False(viewModel.RestoreConfirmed);
        viewModel.ReviewOmittedOnly = true;
        viewModel.ReviewNextOriginalsCommand.Execute(null);
        Assert.False(viewModel.ReviewOmittedOnly);

        backend.PrepareCompletion = null;
        backend.PrepareError = new IOException("unavailable");
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.ReviewOriginals);
        Assert.False(viewModel.CanApplyRestore);
        Assert.Contains("restore.prepare_failed", viewModel.RestoreStatusMessage, StringComparison.Ordinal);
        backend.PrepareCompletion = CompletedReview(Review());
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        Assert.False(viewModel.ReviewOmittedOnly);
        Assert.Empty(viewModel.ReviewOriginals);
        Assert.Contains("no included or omitted", viewModel.ReviewOriginalsPageText, StringComparison.Ordinal);
        viewModel.ReviewOmittedOnly = true;
        Assert.Contains("no omitted", viewModel.ReviewOriginalsPageText, StringComparison.Ordinal);
        Assert.False(viewModel.ReviewPreviousOriginalsCommand.CanExecute(null));
        Assert.False(viewModel.ReviewNextOriginalsCommand.CanExecute(null));
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task Cancel_review_revokes_consent_waits_and_preserves_inputs_for_an_explicit_retry()
    {
        UserDataProtectionRestoreReview first = Review();
        var release = new TaskCompletionSource<UserDataProtectionRestoreCleanupFailure?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(first),
            CancelCompletion = release
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);
        string manifest = viewModel.BackupManifestPath;
        string target = viewModel.RestoreTargetDirectoryName;
        Assert.False(viewModel.CancelRestoreReviewCommand.CanExecute(null));
        await viewModel.CancelRestoreReviewCommand.ExecuteAsync(null);
        Assert.Empty(backend.CancelledReviews);

        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        Assert.True(viewModel.CancelRestoreReviewCommand.CanExecute(null));
        viewModel.RestoreConfirmed = true;
        Task cancellation = viewModel.CancelRestoreReviewCommand.ExecuteAsync(null);
        await backend.CancelStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.RestoreConfirmed);
        Assert.False(viewModel.CanApplyRestore);
        Assert.False(viewModel.CanCancelRestoreReview);
        Assert.False(viewModel.CanPrepareRestore);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.RestoreReviewVisibility);
        Assert.Contains("Cancelling", viewModel.RestoreStatusMessage, StringComparison.Ordinal);
        await viewModel.ApplyRestoreCommand.ExecuteAsync(null);
        await viewModel.CancelRestoreReviewCommand.ExecuteAsync(null);
        Assert.False(cancellation.IsCompleted);
        Assert.Same(first, Assert.Single(backend.CancelledReviews));
        release.SetResult(null);
        await cancellation;

        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.CanCancelRestoreReview);
        Assert.Equal(manifest, viewModel.BackupManifestPath);
        Assert.Equal(target, viewModel.RestoreTargetDirectoryName);
        Assert.Contains("Review cancelled", viewModel.RestoreStatusMessage, StringComparison.Ordinal);
        Assert.Null(viewModel.LatestRestoreFailure);
        Assert.True(viewModel.CanPrepareRestore);
        UserDataProtectionRestoreReview second = Review();
        backend.PrepareCompletion = CompletedReview(second);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        Assert.False(viewModel.RestoreConfirmed);
        Assert.False(viewModel.CanApplyRestore);
        Assert.True(viewModel.CanCancelRestoreReview);
        await viewModel.CancelRestoreReviewCommand.ExecuteAsync(null);
        Assert.Collection(backend.CancelledReviews,
            item => Assert.Same(first, item),
            item => Assert.Same(second, item));
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancel_review_reports_release_failure_without_reusing_the_closed_ticket(
        bool throws)
    {
        UserDataProtectionRestoreReview review = Review();
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review),
            CancelResult = new UserDataProtectionRestoreCleanupFailure(
                "restore.cleanup_failed", "release", "Still held", "IOException")
        };
        if (throws)
        {
            backend.CancelCompletion = new(
                TaskCreationOptions.RunContinuationsAsynchronously);
            backend.CancelCompletion.SetException(new IOException("Still held"));
        }

        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        await viewModel.CancelRestoreReviewCommand.ExecuteAsync(null);
        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        Assert.False(viewModel.CanApplyRestore);
        Assert.False(viewModel.CanCancelRestoreReview);
        Assert.True(viewModel.CanPrepareRestore);
        Assert.DoesNotContain("Review cancelled", viewModel.RestoreStatusMessage, StringComparison.Ordinal);
        Assert.Contains(
            throws ? "restore.cancel_failed" : "restore.cleanup_failed",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(review.Preview.StagingDirectory,
            viewModel.LatestRestoreFailure?.Failure.StagingDirectory);
        Assert.Null(viewModel.LatestRestoreFailure?.Failure.Review);
        backend.PrepareCompletion = CompletedReview(Review());
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        Assert.Null(viewModel.LatestRestoreFailure);
        Assert.False(viewModel.RestoreConfirmed);
        Assert.True(viewModel.CanCancelRestoreReview);
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task Leaving_during_explicit_review_cancellation_waits_for_the_same_release()
    {
        var release = new TaskCompletionSource<UserDataProtectionRestoreCleanupFailure?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        UserDataProtectionRestoreReview review = Review();
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review),
            CancelCompletion = release
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        Task cancel = viewModel.CancelRestoreReviewCommand.ExecuteAsync(null);
        await backend.CancelStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        Task leaving = viewModel.DeactivateAsync();
        Assert.False(leaving.IsCompleted);

        release.SetResult(null);
        await Task.WhenAll(cancel, leaving);
        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        Assert.False(viewModel.CanApplyRestore);
        Assert.False(viewModel.CanCancelRestoreReview);
        Assert.Empty(viewModel.RestoreStatusMessage);
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task Restore_target_change_invalidates_the_review_and_confirmation()
    {
        var backend = new RecordingProtectionBackend();
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        UserDataProtectionRestoreReview review = Review();
        typeof(DataProtectionViewModel)
            .GetField(
                "_restoreReview",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, review);
        viewModel.RestoreConfirmed = true;
        Assert.True(viewModel.CanApplyRestore);

        viewModel.RestoreTargetDirectoryName = "Changed";
        await viewModel.WaitForRestoreCleanupAsync();

        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        Assert.False(viewModel.CanApplyRestore);
        Assert.False(viewModel.RestoreConfirmed);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.RestoreReviewVisibility);
        Assert.Contains(
            "Input changed",
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Published_review_cancellation_failure_is_retained()
    {
        UserDataProtectionRestoreReview review = Review();
        var cleanup = new UserDataProtectionRestoreCleanupFailure(
            "restore.cleanup_failed",
            "release-operation",
            "The reviewed operation could not be released.",
            "IOException");
        var backend = new RecordingProtectionBackend
        {
            CancelResult = cleanup
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        typeof(DataProtectionViewModel)
            .GetField(
                "_restoreReview",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, review);

        viewModel.RestoreTargetDirectoryName = "Changed";
        await viewModel.WaitForRestoreCleanupAsync();

        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        DataProtectionRestoreFailureSnapshot snapshot =
            Assert.IsType<DataProtectionRestoreFailureSnapshot>(
                viewModel.LatestRestoreFailure);
        Assert.Equal(cleanup.Code, snapshot.Failure.CleanupFailure?.Code);
        Assert.Contains(
            cleanup.Code,
            viewModel.RestoreStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Late_stale_prepare_cancellation_does_not_clear_newer_review()
    {
        UserDataProtectionRestoreReview reviewA = Review();
        UserDataProtectionRestoreReview reviewB = Review();
        var cancelA = new TaskCompletionSource<
            UserDataProtectionRestoreCleanupFailure?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var prepareB = new TaskCompletionSource<UserDataProtectionRestoreReview>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(reviewA),
            CancelCompletion = cancelA
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.RestoreReviewVisibility);

        viewModel.RestoreTargetDirectoryName = "Cancel review A";
        await backend.CancelStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        backend.ResetPrepareStarted();
        backend.PrepareCompletion = prepareB;
        SetValidRestoreInputs(viewModel);
        Task preparingB =
            viewModel.PrepareRestoreCommand.ExecuteAsync(null);
        await backend.PrepareStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        prepareB.SetResult(reviewB);
        await preparingB;

        cancelA.SetResult(null);
        await viewModel.WaitForRestoreCleanupAsync();

        Assert.Same(reviewA, backend.CancelledReviews[0]);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.RestoreReviewVisibility);
        viewModel.RestoreConfirmed = true;
        Assert.True(viewModel.CanApplyRestore);
    }

    [Fact]
    public async Task Deactivate_cancels_and_waits_for_published_review()
    {
        UserDataProtectionRestoreReview review = Review();
        var backend = new RecordingProtectionBackend
        {
            PrepareCompletion = CompletedReview(review)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        SetValidRestoreInputs(viewModel);
        await viewModel.PrepareRestoreCommand.ExecuteAsync(null);

        await viewModel.DeactivateAsync();

        Assert.Same(review, Assert.Single(backend.CancelledReviews));
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.RestoreReviewVisibility);
        Assert.False(viewModel.CanApplyRestore);
    }

    [Fact]
    public async Task Repeated_input_invalidation_cancels_the_exact_ticket_once()
    {
        UserDataProtectionRestoreReview review = Review();
        var backend = new RecordingProtectionBackend();
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        typeof(DataProtectionViewModel)
            .GetField(
                "_restoreReview",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, review);

        viewModel.RestoreTargetDirectoryName = "Changed once";
        viewModel.RestoreTargetParentDirectory = @"C:\Changed again";
        await viewModel.WaitForRestoreCleanupAsync();

        Assert.Same(review, Assert.Single(backend.CancelledReviews));
    }

    [Fact]
    public async Task Inspection_originals_are_distinguished_and_paged_from_manifest_members()
    {
        UserDataBackupOriginalMember[] members =
        [
            .. Enumerable.Range(0, 21).Select(index =>
                new UserDataBackupOriginalMember(
                    $"root-{index:D2}",
                    "same/file.jpg",
                    index == 0 ? null : $"version-{index}",
                    100 + index,
                    $"{index:X2}" + new string('A', 62)))
        ];
        UserDataBackupManifest manifest = Manifest() with
        {
            Completeness =
                UserDataBackupCompleteness.PartialWithOriginals,
            OriginalsIncluded = true,
            Originals = members,
            OriginalIssues =
            [
                new(
                    "root-99",
                    "same/file.jpg",
                    "original.unreadable",
                    "do-not-display raw details")
            ]
        };
        var backend = new RecordingProtectionBackend
        {
            Inspection = Inspection(manifest)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupManifestPath =
            @"C:\Backups\TraceFold backup\manifest.json";

        await viewModel.InspectBackupCommand.ExecuteAsync(null);

        Assert.Equal(20, viewModel.InspectionOriginals.Count);
        Assert.Contains(
            "root-00",
            viewModel.InspectionOriginals[0].RootKeyText,
            StringComparison.Ordinal);
        Assert.Contains(
            "root-01",
            viewModel.InspectionOriginals[1].RootKeyText,
            StringComparison.Ordinal);
        Assert.Equal(
            viewModel.InspectionOriginals[0].RelativePathText,
            viewModel.InspectionOriginals[1].RelativePathText);
        Assert.Contains(
            "unknown",
            viewModel.InspectionOriginals[0].DetailsText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.InspectionNextOriginalsVisibility);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectionPreviousOriginalsVisibility);
        Assert.Contains(
            "1",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);
        Assert.Contains(
            "22",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);

        viewModel.InspectionOriginalsNextCommand.Execute(null);

        Assert.Equal(2, viewModel.InspectionOriginals.Count);
        Assert.Contains(
            "root-20",
            viewModel.InspectionOriginals[0].RootKeyText,
            StringComparison.Ordinal);
        Assert.Contains(
            "root-99",
            viewModel.InspectionOriginals[1].RootKeyText,
            StringComparison.Ordinal);
        Assert.Contains(
            "original.unreadable",
            viewModel.InspectionOriginals[1].DetailsText,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "do-not-display",
            string.Join(
                Environment.NewLine,
                viewModel.InspectionOriginals.Select(row =>
                    row.AccessibleName + row.DetailsText)),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task
        Inspection_originals_can_show_only_omitted_members_across_pages()
    {
        UserDataBackupOriginalMember[] members =
        [
            new(
                "root-included",
                "same/file.jpg",
                "v1",
                100,
                new string('A', 64))
        ];
        UserDataBackupOriginalIssue[] issues =
        [
            .. Enumerable.Range(0, 21).Select(index =>
                new UserDataBackupOriginalIssue(
                    index == 20 ? "root-later" : $"root-{index:D2}",
                    "same/file.jpg",
                    index == 20
                        ? "original.changed"
                        : $"original.missing-{index:D2}",
                    "raw issue details must not be displayed"))
        ];
        UserDataBackupManifest manifest = Manifest() with
        {
            Completeness =
                UserDataBackupCompleteness.PartialWithOriginals,
            OriginalsIncluded = true,
            Originals = members,
            OriginalIssues = issues
        };
        var backend = new RecordingProtectionBackend
        {
            Inspection = Inspection(manifest)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupManifestPath =
            @"C:\Backups\TraceFold backup\manifest.json";

        await viewModel.InspectBackupCommand.ExecuteAsync(null);
        Assert.Equal(
            DataProtectionInspectionOriginalsScope.All,
            viewModel.SelectedInspectionOriginalsScope?.Value);
        Assert.Equal(20, viewModel.InspectionOriginals.Count);

        viewModel.SelectedInspectionOriginalsScope =
            Assert.Single(
                viewModel.InspectionOriginalsScopeOptions,
                option => option.Value
                    == DataProtectionInspectionOriginalsScope.Omitted);

        Assert.Equal(20, viewModel.InspectionOriginals.Count);
        Assert.All(
            viewModel.InspectionOriginals,
            row => Assert.Contains(
                "original.",
                row.DetailsText,
                StringComparison.Ordinal));
        Assert.Contains(
            "21",
            viewModel.InspectionOriginalsScopeCountText,
            StringComparison.Ordinal);
        Assert.Contains(
            "21",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);

        viewModel.InspectionOriginalsNextCommand.Execute(null);

        Assert.Single(viewModel.InspectionOriginals);
        Assert.Contains(
            "root-later",
            viewModel.InspectionOriginals[0].RootKeyText,
            StringComparison.Ordinal);
        Assert.Contains(
            "same/file.jpg",
            viewModel.InspectionOriginals[0].RelativePathText,
            StringComparison.Ordinal);
        Assert.Contains(
            "original.changed",
            viewModel.InspectionOriginals[0].DetailsText,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "raw issue details",
            string.Join(
                Environment.NewLine,
                viewModel.InspectionOriginals.Select(row =>
                    row.AccessibleName + row.DetailsText)),
            StringComparison.Ordinal);

        viewModel.SelectedInspectionOriginalsScope =
            Assert.Single(
                viewModel.InspectionOriginalsScopeOptions,
                option => option.Value
                    == DataProtectionInspectionOriginalsScope.All);

        Assert.Equal(20, viewModel.InspectionOriginals.Count);
        Assert.Contains(
            "1",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);
        Assert.Contains(
            "22",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task
        Inspection_scope_switch_from_all_second_page_starts_omitted_at_one()
    {
        UserDataBackupManifest manifest = Manifest() with
        {
            Completeness =
                UserDataBackupCompleteness.PartialWithOriginals,
            OriginalsIncluded = true,
            Originals =
            [
                new(
                    "root-included",
                    "included/file.jpg",
                    "v1",
                    100,
                    new string('A', 64)),
                new(
                    "root-included-2",
                    "included/second.jpg",
                    "v1",
                    101,
                    new string('B', 64))
            ],
            OriginalIssues =
            [
                .. Enumerable.Range(0, 21).Select(index =>
                    new UserDataBackupOriginalIssue(
                        $"root-{index:D2}",
                        "omitted/file.jpg",
                        $"original.issue-{index:D2}",
                        "raw issue details must not be displayed"))
            ]
        };
        var backend = new RecordingProtectionBackend
        {
            Inspection = Inspection(manifest)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupManifestPath =
            @"C:\Backups\TraceFold backup\manifest.json";

        await viewModel.InspectBackupCommand.ExecuteAsync(null);
        viewModel.InspectionOriginalsNextCommand.Execute(null);
        Assert.Equal(3, viewModel.InspectionOriginals.Count);

        viewModel.SelectedInspectionOriginalsScope =
            Assert.Single(
                viewModel.InspectionOriginalsScopeOptions,
                option => option.Value
                    == DataProtectionInspectionOriginalsScope.Omitted);

        Assert.Equal(20, viewModel.InspectionOriginals.Count);
        Assert.Contains(
            "1–20",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);
        Assert.Contains(
            "21",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);
        Assert.All(
            viewModel.InspectionOriginals,
            row => Assert.Contains(
                "omitted/file.jpg",
                row.RelativePathText,
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task
        Packaged_omitted_manifest_projects_the_first_twentieth_and_last_rows()
    {
        string? manifestPath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_D1_OMITTED_MANIFEST");
        if (string.IsNullOrWhiteSpace(manifestPath))
        {
            Assert.Skip(
                "Set TRACEFOLD_D1_OMITTED_MANIFEST to validate the packaged manifest.");
        }

        UserDataBackupManifest manifest =
            UserDataBackupManifestJson.Deserialize(
                File.ReadAllBytes(manifestPath!));
        Assert.Empty(
            UserDataBackupManifestValidator.Validate(manifest));
        var backend = new RecordingProtectionBackend
        {
            Inspection = Inspection(
                manifest,
                manifestPath: manifestPath!)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupManifestPath = manifestPath!;

        await viewModel.InspectBackupCommand.ExecuteAsync(null);
        viewModel.SelectedInspectionOriginalsScope =
            Assert.Single(
                viewModel.InspectionOriginalsScopeOptions,
                option => option.Value
                    == DataProtectionInspectionOriginalsScope.Omitted);

        Assert.Equal(20, viewModel.InspectionOriginals.Count);
        DataProtectionInspectionOriginalViewModel first =
            viewModel.InspectionOriginals[0];
        Assert.Contains(
            "data",
            first.RootKeyText,
            StringComparison.Ordinal);
        Assert.Contains(
            "second-root/same.png",
            first.RelativePathText,
            StringComparison.Ordinal);
        Assert.Contains(
            "backup.original_changed",
            first.DetailsText,
            StringComparison.Ordinal);
        Assert.Contains(
            "1–20",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);
        Assert.Contains(
            "21",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);

        viewModel.InspectionOriginalsNextCommand.Execute(null);

        DataProtectionInspectionOriginalViewModel last =
            Assert.Single(viewModel.InspectionOriginals);
        Assert.Contains(
            "library",
            last.RootKeyText,
            StringComparison.Ordinal);
        Assert.Contains(
            "zz-last/same.png",
            last.RelativePathText,
            StringComparison.Ordinal);
        Assert.Contains(
            "backup.original_missing",
            last.DetailsText,
            StringComparison.Ordinal);
        Assert.Contains(
            "21–21",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);
        Assert.Contains(
            "21",
            viewModel.InspectionOriginalsPageText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task
        Inspection_omitted_scope_empty_replaces_scope_and_new_manifest_resets_filter()
    {
        UserDataBackupManifest includedOnly = Manifest() with
        {
            Completeness =
                UserDataBackupCompleteness.PartialWithOriginals,
            OriginalsIncluded = true,
            Originals =
            [
                new(
                    "root-a",
                    "present.jpg",
                    null,
                    1,
                    new string('B', 64))
            ],
            OriginalIssues = []
        };
        var backend = new RecordingProtectionBackend
        {
            Inspection = Inspection(includedOnly)
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupManifestPath =
            @"C:\Backups\TraceFold backup\manifest-a.json";
        await viewModel.InspectBackupCommand.ExecuteAsync(null);
        viewModel.SelectedInspectionOriginalsScope =
            Assert.Single(
                viewModel.InspectionOriginalsScopeOptions,
                option => option.Value
                    == DataProtectionInspectionOriginalsScope.Omitted);

        Assert.Empty(viewModel.InspectionOriginals);
        Assert.Contains(
            "no omitted",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "all originals",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "metadata",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "schema",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "disk",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);

        backend.Inspection = Inspection(Manifest());
        viewModel.BackupManifestPath =
            @"C:\Backups\TraceFold backup\manifest-b.json";
        await viewModel.InspectBackupCommand.ExecuteAsync(null);

        Assert.Equal(
            DataProtectionInspectionOriginalsScope.All,
            viewModel.SelectedInspectionOriginalsScope?.Value);
        Assert.Empty(viewModel.InspectionOriginals);
        Assert.Contains(
            "no included or omitted",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "metadata",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "schema",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "disk",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Inspection_empty_and_late_manifest_states_do_not_publish_stale_originals()
    {
        var backend = new RecordingProtectionBackend
        {
            Inspection = Inspection(Manifest())
        };
        DataProtectionViewModel viewModel = CreateViewModel(backend);
        viewModel.SetInspectionViewActive(true);
        viewModel.BackupManifestPath =
            @"C:\Backups\TraceFold backup\manifest.json";

        await viewModel.InspectBackupCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.InspectionOriginals);
        Assert.Contains(
            "no included or omitted",
            viewModel.InspectionOriginalsEmptyText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.InspectionOriginalsEmptyVisibility);

        var completion =
            new TaskCompletionSource<UserDataBackupInspection>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        backend.InspectionCompletion = completion;
        viewModel.BackupManifestPath =
            @"C:\Backups\TraceFold backup\manifest-b.json";
        Task inspect =
            viewModel.InspectBackupCommand.ExecuteAsync(null);
        await backend.InspectionStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.BackupManifestPath =
            @"C:\Backups\TraceFold backup\manifest-c.json";
        completion.SetResult(Inspection(Manifest() with
        {
            Completeness =
                UserDataBackupCompleteness.PartialWithOriginals,
            OriginalsIncluded = true,
            Originals =
            [
                new(
                    "library",
                    "stale.jpg",
                    null,
                    1,
                    new string('B', 64))
            ],
            OriginalIssues = []
        }));

        await inspect;

        Assert.Empty(viewModel.InspectionOriginals);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectionOriginalsEmptyVisibility);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.InspectionResultVisibility);
    }

    [Fact]
    public void Every_data_protection_key_is_bilingual_with_matching_placeholders()
    {
        string[] keys =
        [
            .. typeof(UiTextKey)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                .Select(field => (string)field.GetRawConstantValue()!)
                .Where(value => value.StartsWith(
                    "DataProtection",
                    StringComparison.Ordinal))
        ];
        IUiStringProvider english =
            UiStringTestData.FromResources("en-US", keys);
        IUiStringProvider chinese =
            UiStringTestData.FromResources("zh-Hans", keys);

        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            string en = english.Get(key);
            string zh = chinese.Get(key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
            Assert.Equal(Placeholders(en), Placeholders(zh));
        }
    }

    private static DataProtectionViewModel CreateViewModel(
        RecordingProtectionBackend backend,
        RecordingWriteGate? gate = null,
        RecordingEditorRegistry? editors = null,
        RecordingSpacesBackend? spaces = null,
        DesktopSpaceIdentity? hostIdentity = null,
        RecordingCreatedBackupFolderOpener?
            createdBackupFolderOpener = null,
        DeferredPathPicker? picker = null)
    {
        IUiStringProvider strings =
            UiStringTestData.FromResources("en-US");
        DesktopSpaceIdentity identity =
            hostIdentity ?? new DesktopSpaceIdentity(null);
        return new(
            backend,
            spaces ?? new RecordingSpacesBackend(),
            gate ?? new RecordingWriteGate(),
            editors ?? new RecordingEditorRegistry(),
            (IFolderPicker?)picker ?? new NullFolderPicker(),
            (IFilePathPicker?)picker ?? new NullFilePathPicker(),
            createdBackupFolderOpener
                ?? new RecordingCreatedBackupFolderOpener(),
            identity,
            new DesktopSpaceIdentityPresentation(identity, strings),
            strings);
    }

    private static SpaceContext SpaceContext(
        SpaceId id,
        string root,
        string displayName) =>
        new(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                root,
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));

    private static void SetValidRestoreInputs(DataProtectionViewModel viewModel)
    {
        viewModel.BackupManifestPath = Assembly.GetExecutingAssembly().Location;
        viewModel.RestoreTargetParentDirectory = @"C:\Spaces";
        viewModel.RestoreTargetDirectoryName = "Restored";
        viewModel.RestoreNewSpaceDisplayName = "Restored space";
    }

    private static UserDataBackupCreationResult BackupResult(
        string backupDirectory = @"C:\Backups\TraceFold backup",
        UserDataBackupManifest? manifest = null,
        string? manifestSha256 = null) =>
        new(
            backupDirectory,
            Path.Combine(backupDirectory, "manifest.json"),
            Path.Combine(backupDirectory, "manifest.sha256"),
            manifestSha256 ?? new string('A', 64),
            manifest ?? Manifest());

    private static UserDataRestoreAppliedNewSpace AppliedRestore(Guid backupId) =>
        new(
            UserDataRestoreNewSpaceState.Applied,
            backupId,
            SpaceId.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"),
            @"C:\Spaces\Restored",
            new string('A', 64),
            @"C:\Spaces\Restored\database\space.db",
            new string('B', 64),
            1024,
            [],
            new UserDataRestorePathRebaseResult(0, 0, 0, 0),
            SourceDescriptor: null,
            UiPreferences: null,
            Originals: [],
            OriginalIssues: [],
            OriginalCompleteness:
                UserDataBackupCompleteness.CompletePersistentMetadata,
            Reconfirmations: []);

    private static UserDataBackupInspection Inspection(
        UserDataBackupManifest manifest,
        string manifestPath =
            @"C:\Backups\TraceFold backup\manifest.json",
        string? manifestSha256 = null) =>
        new(
            Path.GetDirectoryName(manifestPath)
                ?? @"C:\Backups\TraceFold backup",
            manifestPath,
            Path.ChangeExtension(manifestPath, ".sha256"),
            manifestSha256 ?? new string('A', 64),
            manifest,
            Path.Combine(
                Path.GetDirectoryName(manifestPath)
                    ?? @"C:\Backups\TraceFold backup",
                "database",
                "media-desktop.db"),
            manifest.Database,
            []);

    private static UserDataProtectionRestoreReview Review(
        string manifestPath =
            @"C:\Backups\TraceFold backup\manifest.json",
        UserDataBackupManifest? reviewedManifest = null,
        UserDataProtectionRestoreWarning[]? warnings = null)
    {
        UserDataBackupManifest manifest = reviewedManifest ?? Manifest();
        UserDataBackupInspection inspection =
            Inspection(manifest, manifestPath);
        var descriptor = new SpaceDescriptor(
            new SpaceId(Guid.NewGuid()),
            "Restored space");
        UserDataRestorePreview preview = Preview(manifest);
        var prepared = new UserDataRestorePreparedNewSpace(
            State: UserDataRestoreNewSpaceState.Prepared,
            Preview: preview,
            DescriptorTemplate: descriptor,
            ParentDirectory: @"C:\Spaces",
            DirectoryName: "Restored",
            CreationMode:
                UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace,
            StagedDatabasePath: @"C:\RestoreStaging\database.db",
            StagedDatabaseSha256: new string('B', 64),
            StagedDatabaseByteLength: 1024,
            SourceDescriptor: null,
            UiPreferences: null,
            Originals: [.. manifest.Originals.Select(item =>
                new UserDataRestoreOriginalCopy(
                    item.RootKey, item.RelativePath, "staging/" + item.RelativePath,
                    item.RelativePath, item.ByteLength, item.Sha256))],
            OriginalIssues: manifest.OriginalIssues ?? [],
            OriginalCompleteness: manifest.Completeness,
            PriorRoots: [],
            Reconfirmations: []);
        UserDataProtectionSourceContext context =
            UserDataProtectionSourceContext.ForLegacy(
                new AppDataPaths(
                    @"C:\TraceFold\data",
                    @"C:\TraceFold\data\media-desktop.db",
                    @"C:\TraceFold\data\logs",
                    @"C:\TraceFold\data\work"),
                "test",
                @"C:\TraceFold.RestoreStaging");
        var source = new UserDataProtectionRestoreSourceIdentity(
            context.SourceDataRoot,
            context.SourceDatabasePath,
            context.SourceSpaceState,
            context.SourceSpaceId,
            context.ProductVersion,
            new string('C', 64));
        var stage = new UserDataProtectionRestoreStageIdentity(
            manifest.BackupId,
            new string('A', 64),
            new string('D', 64),
            @"C:\RestoreStaging",
            new string('B', 64),
            1024,
            "clean",
            RequiresReconfirmation: false,
            BindingSha256: new string('E', 64));
        var target = new UserDataProtectionRestoreTarget(
            @"C:\Spaces",
            "Restored",
            "Restored space",
            UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace);
        return (UserDataProtectionRestoreReview)typeof(
                UserDataProtectionRestoreReview)
            .GetConstructors(
                BindingFlags.Instance | BindingFlags.NonPublic)
            .Single()
            .Invoke(
            [
                "review",
                "fingerprint",
                inspection,
                prepared,
                context,
                source,
                stage,
                target,
                warnings ?? Array.Empty<UserDataProtectionRestoreWarning>(),
                new NoopRestoreOperation()
            ]);
    }

    private static TaskCompletionSource<UserDataProtectionRestoreReview>
        CompletedReview(UserDataProtectionRestoreReview review)
    {
        var source = new TaskCompletionSource<UserDataProtectionRestoreReview>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult(review);
        return source;
    }

    private static UserDataRestorePreview Preview(
        UserDataBackupManifest manifest) =>
        new(
            UserDataRestoreStageState.PreviewReady,
            @"C:\RestoreStaging",
            @"C:\RestoreStaging\manifest.json",
            @"C:\RestoreStaging\manifest.sha256",
            @"C:\RestoreStaging\database\media-desktop.db",
            new string('A', 64),
            1,
            new string('B', 64),
            1,
            manifest,
            [],
            RequiresSanitization: false,
            ApplyBlocked: false,
            SanitizationDetails: string.Empty,
            DurableMembers: [],
            ManagedSpaceRoot: @"C:\Spaces\Restored",
            SanitizationState: UserDataRestoreSanitizationState.Sanitized,
            RequiresReconfirmation: false,
            Sanitization: new UserDataRestoreSanitizationResult(
                UserDataRestoreSanitizationState.Sanitized,
                ManagedRootsRebased: true,
                AutomaticScanDisabled: true,
                PageRefreshDisabled: true,
                InterruptedProcessingJobCount: 0,
                BlockedIngestOperationCount: 0,
                SuspendedCleanupCount: 0,
                InvalidatedConflictCaseCount: 0,
                RootRebindings: [],
                RequiresReconfirmation: []));

    private static UserDataBackupManifest Manifest(
        string sourceSpaceState = "legacy-unassigned",
        string? sourceSpaceId = null,
        Guid? backupId = null) =>
        new(
            UserDataBackupSchema.Name,
            UserDataBackupSchema.Version,
            backupId
                ?? Guid.Parse(
                    "DDDDDDDD-DDDD-4DDD-8DDD-DDDDDDDDDDDD"),
            UserDataBackupCompleteness.CompletePersistentMetadata,
            false,
            DateTimeOffset.Parse("2026-10-25T00:00:00Z"),
            "test",
            "test",
            sourceSpaceState,
            sourceSpaceId,
            new UserDataBackupDatabaseManifest(
                "database/media-desktop.db",
                1,
                new string('A', 64),
                [],
                []),
            [],
            [],
            [],
            [],
            new UserDataBackupCheckResult("integrity_check", true, "ok"),
            new UserDataBackupCheckResult("foreign_key_check", true, "ok"));

    private static string FindFile(string relativePath)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string path = Path.Combine(
                current.FullName,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                return path;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(relativePath);
    }

    private static string SliceMethod(string source, string marker)
    {
        int start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing method marker '{marker}'.");
        int open = source.IndexOf('{', start + marker.Length);
        Assert.True(open >= 0, $"Missing method body for '{marker}'.");
        int depth = 0;
        for (int index = open; index < source.Length; index++)
        {
            depth += source[index] switch
            {
                '{' => 1,
                '}' => -1,
                _ => 0
            };
            if (depth == 0)
            {
                return source[start..(index + 1)];
            }
        }

        throw new Xunit.Sdk.XunitException(
            $"Unterminated method body for '{marker}'.");
    }

    private static IEnumerable<string> EnclosingMethodNames(
        string source,
        string marker)
    {
        MatchCollection declarations = Regex.Matches(
            source,
            @"(?m)^    (?:public|private|internal|protected)\s+(?:async\s+)?[^\r\n=;]+\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(");
        int index = 0;
        while ((index = source.IndexOf(
            marker,
            index,
            StringComparison.Ordinal)) >= 0)
        {
            Match? owner = declarations.Cast<Match>()
                .Where(match => match.Index < index)
                .LastOrDefault();
            Assert.NotNull(owner);
            yield return owner!.Groups["name"].Value;
            index += marker.Length;
        }
    }

    private static string[] Placeholders(string value) =>
        [.. Regex.Matches(value, @"\{\d+\}")
            .Select(match => match.Value)
            .Order(StringComparer.Ordinal)];

    private sealed class RecordingCreatedBackupFolderOpener
        : ICreatedBackupFolderOpener
    {
        public int Calls { get; private set; }

        public List<UserDataBackupCreationResult> Results { get; } = [];

        public List<CancellationToken> Tokens { get; } = [];

        public CreatedBackupFolderOpenResult Result { get; set; } =
            new(CreatedBackupFolderOpenOutcome.Requested);

        public Exception? Error { get; set; }

        public TaskCompletionSource<CreatedBackupFolderOpenResult>?
            Completion
        {
            get;
            set;
        }

        public bool IgnoreCancellation { get; set; }

        public TaskCompletionSource Started { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetStarted() =>
            Started =
                new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CreatedBackupFolderOpenResult> OpenAsync(
            UserDataBackupCreationResult createdBackup,
            CancellationToken cancellationToken)
        {
            Calls++;
            Results.Add(createdBackup);
            Tokens.Add(cancellationToken);
            Started.TrySetResult();
            if (Completion is not null)
            {
                return IgnoreCancellation
                    ? await Completion.Task
                    : await Completion.Task.WaitAsync(
                        cancellationToken);
            }

            if (Error is not null)
            {
                throw Error;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Result;
        }
    }

    private sealed class RecordingProtectionBackend : IDataProtectionBackend
    {
        public IReadOnlyList<UserDataBackupOriginalCandidate> Candidates
        {
            get;
            set;
        } = [];

        public UserDataBackupCreationResult? BackupResult { get; set; }

        public Exception? BackupError { get; set; }

        public TaskCompletionSource<UserDataBackupCreationResult>?
            BackupCompletion
        {
            get;
            set;
        }

        public TaskCompletionSource BackupStarted { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetBackupStarted() =>
            BackupStarted =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool WaitForBackupCompletionDespiteCancellation { get; set; }

        public int BackupCalls { get; private set; }

        public CancellationToken BackupCancellationToken { get; private set; }

        public UserDataBackupInspection? Inspection { get; set; }

        public List<string> InspectionPaths { get; } = [];

        public TaskCompletionSource<UserDataBackupInspection>?
            InspectionCompletion
        {
            get;
            set;
        }

        public TaskCompletionSource InspectionStarted { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetInspectionStarted() =>
            InspectionStarted =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? SearchError { get; set; }

        public TaskCompletionSource<UserDataBackupOriginalCandidatePage>?
            SearchCompletion
        {
            get;
            set;
        }

        public TaskCompletionSource SearchStarted { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetSearchStarted() =>
            SearchStarted =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<UserDataBackupOriginalCandidateRequest> SearchRequests
        {
            get;
        } = [];

        public Exception? PrepareError { get; set; }

        public TaskCompletionSource<UserDataProtectionRestoreReview>?
            PrepareCompletion
        {
            get;
            set;
        }

        public TaskCompletionSource PrepareStarted { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetPrepareStarted() =>
            PrepareStarted =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? ApplyError { get; set; }

        public UserDataProtectionRestoreResult? ApplyResult { get; set; }
        public TaskCompletionSource<UserDataProtectionRestoreResult>? ApplyCompletion { get; set; }
        public bool ThrowOnApply { get; set; }

        public UserDataProtectionRestoreReview? AppliedReview
        {
            get;
            private set;
        }

        public UserDataProtectionRestoreConfirmation? AppliedConfirmation
        {
            get;
            private set;
        }

        public List<UserDataProtectionRestoreReview> CancelledReviews
        {
            get;
        } = [];

        public TaskCompletionSource<UserDataProtectionRestoreCleanupFailure?>?
            CancelCompletion
        {
            get;
            set;
        }

        public UserDataProtectionRestoreCleanupFailure? CancelResult { get; set; }

        public TaskCompletionSource CancelStarted { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetCancelStarted() =>
            CancelStarted =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int ApplyCalls { get; private set; }

        public UserDataProtectionBackupRequest? BackupRequest
        {
            get;
            private set;
        }

        public Func<Task>? BeforeBackup { get; set; }

        public UserDataProtectionRestorePreviewRequest? PrepareRequest
        {
            get;
            private set;
        }

        public async Task<UserDataBackupOriginalCandidatePage>
            SearchOriginalCandidatesAsync(
                UserDataBackupOriginalCandidateRequest request,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SearchRequests.Add(request);
            SearchStarted.TrySetResult();
            if (SearchError is not null)
            {
                throw SearchError;
            }

            if (SearchCompletion is not null)
            {
                return await SearchCompletion.Task.WaitAsync(
                    cancellationToken);
            }

            UserDataBackupOriginalCandidate[] items =
                Candidates.Where(candidate =>
                    request.SearchText is null
                    || candidate.ActualFilename.Contains(
                        request.SearchText,
                        StringComparison.OrdinalIgnoreCase)
                    || candidate.DisplayName.Contains(
                        request.SearchText,
                        StringComparison.OrdinalIgnoreCase))
                .ToArray();
            return new UserDataBackupOriginalCandidatePage(
                items,
                items.Length,
                null);
        }

        public async Task<UserDataBackupCreationResult> CreateBackupAsync(
            UserDataProtectionBackupRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BackupCalls++;
            BackupCancellationToken = cancellationToken;
            if (BeforeBackup is not null)
            {
                await BeforeBackup();
            }

            BackupRequest = request;
            BackupStarted.TrySetResult();
            if (BackupCompletion is not null)
            {
                return WaitForBackupCompletionDespiteCancellation
                    ? await BackupCompletion.Task
                    : await BackupCompletion.Task.WaitAsync(cancellationToken);
            }

            if (BackupError is not null)
            {
                throw BackupError;
            }

            UserDataBackupCreationResult result = BackupResult
                ?? throw new InvalidOperationException("No backup result.");
            return result;
        }

        public Task<UserDataBackupInspection> InspectBackupAsync(
            string backupManifestPath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InspectionPaths.Add(backupManifestPath);
            InspectionStarted.TrySetResult();
            if (InspectionCompletion is not null)
            {
                return InspectionCompletion.Task.WaitAsync(
                    cancellationToken);
            }
            return Inspection is not null
                ? Task.FromResult(Inspection)
                : Task.FromException<UserDataBackupInspection>(
                    new InvalidOperationException(
                        "No inspection fixture."));
        }

        public async Task<UserDataProtectionRestoreReview> PrepareRestoreAsync(
            UserDataProtectionRestorePreviewRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PrepareRequest = request;
            PrepareStarted.TrySetResult();
            if (PrepareCompletion is not null)
            {
                return await PrepareCompletion.Task.WaitAsync(
                    cancellationToken);
            }

            Exception? prepareError = PrepareError;
            if (prepareError is null)
            {
                throw new InvalidOperationException("No review fixture.");
            }

            throw prepareError;
        }

        public Task<UserDataProtectionRestoreResult> ApplyRestoreAsync(
            UserDataProtectionRestoreReview review,
            UserDataProtectionRestoreConfirmation confirmation,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ThrowOnApply)
                throw new InvalidOperationException("No apply operation was accepted.");
            ApplyCalls++;
            AppliedReview = review;
            AppliedConfirmation = confirmation;
            if (ApplyCompletion is not null)
                return ApplyCompletion.Task;
            if (ApplyError is not null)
            {
                return Task.FromException<UserDataProtectionRestoreResult>(
                    ApplyError);
            }

            if (ApplyResult is not null)
            {
                return Task.FromResult(ApplyResult);
            }

            return Task.FromException<UserDataProtectionRestoreResult>(
                new InvalidOperationException("No apply fixture."));
        }

        public async Task<UserDataProtectionRestoreCleanupFailure?>
            CancelRestoreAsync(
            UserDataProtectionRestoreReview review,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CancelledReviews.Add(review);
            CancelStarted.TrySetResult();
            if (CancelCompletion is not null)
            {
                await CancelCompletion.Task.WaitAsync(cancellationToken);
            }

            return CancelResult;
        }
    }

    private sealed class NoopRestoreOperation
        : IUserDataProtectionRestoreOperation
    {
        public Guid OperationId { get; } = Guid.NewGuid();

        public string StagingParentDirectory => @"C:\RestoreOperation";

        public string StagingDirectory =>
            @"C:\RestoreOperation\contents";

        public void BeginApply()
        {
        }

        public UserDataProtectionRestoreCleanupFailure? Close() => null;

        public void Dispose()
        {
        }
    }

    private sealed class RecordingSpacesBackend : IDataSpacesBackend
    {
        public ManagedSpaceLaunchRequestResult RequestResult { get; set; } =
            new(true, null);

        public TaskCompletionSource<ManagedSpaceLaunchRequestResult>?
            RequestCompletion
        {
            get;
            set;
        }

        public TaskCompletionSource RequestStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public List<SpaceId> RequestedSpaces { get; } = [];

        public ValueTask<SpaceCatalogSnapshot> ReadCatalogAsync(
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagedSpaceCreationResult> CreateBlankSpaceAsync(
            ManagedSpaceCreationRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public async Task<ManagedSpaceLaunchRequestResult> RequestOpenAsync(
            SpaceId spaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedSpaces.Add(spaceId);
            RequestStarted.TrySetResult();
            if (RequestCompletion is not null)
            {
                return await RequestCompletion.Task.WaitAsync(
                    cancellationToken);
            }

            return RequestResult;
        }

        public ValueTask<OfflineSpaceRootCheckResult> CheckOfflineRootAsync(
            SpaceId spaceId,
            string candidateRoot,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ManagedSpaceRenamePreview> PreviewRenameAsync(
            SpaceId currentSpaceId,
            SpaceId targetSpaceId,
            string newDisplayName,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagedSpaceRenameResult> RenameAsync(
            ManagedSpaceRenameRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<ManagedSpaceRenameRecoveryPreview?>
            PreviewRenameRecoveryAsync(
                SpaceId currentSpaceId,
                SpaceId targetSpaceId,
                Guid operationId,
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagedSpaceRenameResult> RecoverRenameAsync(
            ManagedSpaceRenameRecoveryRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingWriteGate : IUiWriteGate
    {
        private bool _accepting = true;
        private readonly CancellationTokenSource _leaseCancellation = new();
        public bool IsActive { get; private set; }

        public IMediaOperationLease Begin(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_accepting)
            {
                throw new MediaOperationRejectedException();
            }

            Assert.False(IsActive);
            IsActive = true;
            return new Lease(this);
        }

        public void StopAccepting()
        {
            _accepting = false;
        }

        public void CancelLease() =>
            _leaseCancellation.Cancel();

        private sealed class Lease(RecordingWriteGate owner)
            : IMediaOperationLease
        {
            public CancellationToken CancellationToken =>
                owner._leaseCancellation.Token;

            public ValueTask DisposeAsync()
            {
                owner.IsActive = false;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class RecordingEditorRegistry : IMetadataEditorRegistry
    {
        public Exception? FlushError { get; set; }

        public int FlushCalls { get; private set; }

        public TaskCompletionSource FlushStarted { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetFlushStarted() =>
            FlushStarted =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource? FlushCompletion { get; set; }

        public bool FlushIgnoresCancellation { get; set; }

        public CancellationToken FlushCancellationToken { get; private set; }

        public void Register(IMetadataEditorFlushable editor) => _ = editor;

        public async Task FlushAllAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FlushCalls++;
            FlushCancellationToken = cancellationToken;
            FlushStarted.TrySetResult();
            if (FlushCompletion is not null)
            {
                if (FlushIgnoresCancellation)
                {
                    await FlushCompletion.Task;
                }
                else
                {
                    await FlushCompletion.Task.WaitAsync(
                        cancellationToken);
                }
            }

            if (FlushError is not null)
            {
                throw FlushError;
            }
        }
    }

    private sealed class DeferredPathPicker : IFolderPicker, IFilePathPicker
    {
        public CancellationToken Token { get; private set; }
        public int Requests { get; private set; }
        public IReadOnlyList<string> Extensions { get; private set; } = [];
        public TaskCompletionSource<string?> Result { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string?> Reset() =>
            Result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string?> PickFolderAsync(string title, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            Requests++;
            return Result.Task;
        }

        public Task<string?> PickFileAsync(
            string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken)
        {
            Extensions = extensions;
            return PickFolderAsync(title, cancellationToken);
        }
    }

    private sealed class NullFolderPicker : IFolderPicker
    {
        public Task<string?> PickFolderAsync(
            string title,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);
    }

    private sealed class NullFilePathPicker : IFilePathPicker
    {
        public Task<string?> PickFileAsync(
            string title,
            IReadOnlyList<string> extensions,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);
    }
}
