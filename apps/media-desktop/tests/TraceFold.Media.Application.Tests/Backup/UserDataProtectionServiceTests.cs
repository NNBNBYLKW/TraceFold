using System.Runtime.ExceptionServices;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Backup;

public sealed class UserDataProtectionServiceTests
{
    [Fact]
    public void Source_context_rejects_database_outside_current_root()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-protection-context-root");
        string outsideDatabase = Path.Combine(
            Path.GetTempPath(),
            "tracefold-other-root",
            "database",
            "space.db");

        Assert.Throws<ArgumentException>(() =>
            new UserDataProtectionSourceContext(
                root,
                outsideDatabase,
                UserDataBackupSourceSpaceState.Assigned,
                "55555555-5555-4555-8555-555555555555",
                "test-product",
                UserDataProtectionSourceContextTestPaths.StagingParent));
    }

    [Fact]
    public void Source_context_rejects_staging_inside_current_root()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-protection-context-root");

        Assert.Throws<ArgumentException>(() =>
            new UserDataProtectionSourceContext(
                root,
                Path.Combine(root, "database", "space.db"),
                UserDataBackupSourceSpaceState.Assigned,
                "55555555-5555-4555-8555-555555555555",
                "test-product",
                Path.Combine(root, "staging")));
    }

    [Fact]
    public void Legacy_source_context_preserves_the_explicit_app_database_path()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-legacy-source");
        string databasePath = Path.Combine(
            root,
            "database",
            "explicit-legacy.db");
        var paths = new AppDataPaths(
            root,
            databasePath,
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));

        UserDataProtectionSourceContext context =
            UserDataProtectionSourceContext.ForLegacy(
                paths,
                "test-product",
                UserDataProtectionSourceContextTestPaths.StagingParent);

        Assert.Equal(root, context.SourceDataRoot);
        Assert.Equal(databasePath, context.SourceDatabasePath);
        Assert.Equal(
            UserDataBackupSourceSpaceState.LegacyUnassigned,
            context.SourceSpaceState);
        Assert.Null(context.SourceSpaceId);
    }

    [Fact]
    public async Task Candidate_search_forwards_only_explicit_page_and_filters()
    {
        var candidates = new FakeCandidateStore
        {
            Page = new UserDataBackupOriginalCandidatePage(
                [
                    new UserDataBackupOriginalCandidate(
                        Guid.Parse("11111111-1111-4111-8111-111111111111"),
                        "photo.jpg",
                        "Photo",
                        MediaKind.Image,
                        123,
                        4)
                ],
                TotalCount: 92,
                NextOffset: 40)
        };
        UserDataProtectionService service = CreateService(candidates: candidates);
        var request = new UserDataBackupOriginalCandidateRequest(
            "photo",
            LibraryMediaFilter.Image,
            Offset: 20,
            PageSize: 20);

        UserDataBackupOriginalCandidatePage result =
            await service.SearchOriginalCandidatesAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Same(request, candidates.LastSearch);
        Assert.Single(result.Items);
        Assert.Equal(92L, result.TotalCount);
        Assert.Equal(40, result.NextOffset);
    }

    [Fact]
    public async Task Metadata_only_backup_uses_current_context_without_candidates()
    {
        var backup = new FakeBackupService();
        var candidates = new FakeCandidateStore();
        var backupOperations = new FakeBackupOperationFactory();
        UserDataProtectionSourceContext context = SourceContext();
        UserDataProtectionService service = CreateService(
            backup,
            candidates,
            context: context,
            backupOperations: backupOperations);
        bool operationWasOpenDuringCreate = false;
        backup.BeforeCreate = () =>
            operationWasOpenDuringCreate =
                backupOperations.LastOperation is { Closed: false };
        string selectedParent = Path.Combine(
            Path.GetTempPath(),
            "tracefold-backup-parent");

        UserDataBackupCreationResult result =
            await service.CreateBackupAsync(
            new UserDataProtectionBackupRequest(
                selectedParent,
                "metadata-backup",
                UserDataBackupIntent.MetadataOnly),
            TestContext.Current.CancellationToken);

        Assert.Equal(0, candidates.ResolveCalls);
        Assert.Equal(1, backupOperations.AcquireCalls);
        Assert.Equal(
            selectedParent,
            backupOperations.LastDestinationParent);
        Assert.True(operationWasOpenDuringCreate);
        FakeBackupOperation operation =
            Assert.IsType<FakeBackupOperation>(
                backupOperations.LastOperation);
        Assert.True(operation.Closed);
        Assert.Equal(1, operation.CloseCalls);
        UserDataBackupCreateRequest captured =
            Assert.IsType<UserDataBackupCreateRequest>(backup.LastCreate);
        Assert.Equal(context.SourceDataRoot, captured.SourceDataRoot);
        Assert.Equal(context.SourceDatabasePath, captured.SourceDatabasePath);
        Assert.Equal(context.SourceSpaceState, captured.SourceSpaceState);
        Assert.Equal(context.SourceSpaceId, captured.SourceSpaceId);
        Assert.Equal(context.ProductVersion, captured.ProductVersion);
        Assert.False(captured.IncludeOriginals);
        Assert.Empty(captured.AdditionalRoots);
        Assert.Empty(captured.OriginalSelections ?? []);
        Assert.Equal(
            operation.OuterRootDirectory,
            captured.DestinationParentDirectory);
        Assert.Equal(
            Path.Combine(
                operation.OuterRootDirectory,
                "metadata-backup"),
            result.BackupDirectory);
    }

    [Fact]
    public async Task Missing_backup_operation_session_fails_before_engine_io()
    {
        var backup = new FakeBackupService();
        var expected = new UserDataProtectionBackupException(
            new UserDataProtectionBackupFailure(
                UserDataProtectionBackupErrorCode
                    .OperationSessionUnavailable,
                "operation-session",
                "fixture unavailable",
                OperationId: null,
                OuterRootDirectory: null,
                ReservationCommitted: null,
                PromotionCommitted: null,
                OperationReleased: null,
                KnownOwnedPaths: [],
                PrimaryFailure: null));
        var backupOperations = new FakeBackupOperationFactory
        {
            AcquireException = expected
        };
        UserDataProtectionService service = CreateService(
            backup,
            backupOperations: backupOperations);

        UserDataProtectionBackupException actual =
            await Assert.ThrowsAsync<UserDataProtectionBackupException>(() =>
                service.CreateBackupAsync(
                    new UserDataProtectionBackupRequest(
                        Path.Combine(
                            Path.GetTempPath(),
                            "tracefold-backup-parent"),
                        "metadata-backup"),
                    TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(1, backupOperations.AcquireCalls);
        Assert.Equal(0, backup.CreateCalls);
    }

    [Fact]
    public async Task Precanceled_backup_rejects_before_mint_or_engine_io()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var backup = new FakeBackupService();
        var backupOperations = new FakeBackupOperationFactory();
        UserDataProtectionService service = CreateService(
            backup,
            backupOperations: backupOperations);

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.CreateBackupAsync(
                    new UserDataProtectionBackupRequest(
                        Path.Combine(
                            Path.GetTempPath(),
                            "tracefold-backup-parent"),
                        "metadata-backup"),
                    cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(0, backupOperations.AcquireCalls);
        Assert.Null(backupOperations.LastOperation);
        Assert.Equal(0, backup.CreateCalls);
        Assert.True(
            UserDataProtectionBackupCancellation.TryGetFailure(
                exception,
                out UserDataProtectionBackupFailure? failure));
        Assert.Equal(
            UserDataProtectionBackupErrorCode.Cancelled,
            failure!.Code);
        Assert.Null(failure.OperationId);
        Assert.Empty(failure.KnownOwnedPaths);
    }

    [Fact]
    public async Task Engine_failure_preserves_write_phase_owned_paths_and_cap_release()
    {
        var primary = new UserDataBackupException(
            "backup.database_backup",
            "fixture engine failure");
        UserDataBackupWriteFailure? writeFailure = null;
        var backup = new FakeBackupService();
        var backupOperations = new FakeBackupOperationFactory();
        backup.BeforeCreate = () =>
        {
            FakeBackupOperation operation =
                Assert.IsType<FakeBackupOperation>(
                    backupOperations.LastOperation);
            writeFailure = new UserDataBackupWriteFailure(
                "database-backup",
                Guid.Parse(
                    "12121212-1212-4212-8212-121212121212"),
                operation.OuterRootDirectory,
                Path.Combine(
                    operation.OuterRootDirectory,
                    ".partial"),
                Path.Combine(
                    operation.OuterRootDirectory,
                    "metadata-backup"),
                StagingDirectoryCreated: true,
                FinalPublished: false);
            UserDataBackupWriteFailureData.Attach(
                primary,
                writeFailure);
            backup.CreateException = primary;
        };
        UserDataProtectionService service = CreateService(
            backup,
            backupOperations: backupOperations);

        UserDataProtectionBackupException exception =
            await Assert.ThrowsAsync<UserDataProtectionBackupException>(() =>
                service.CreateBackupAsync(
                    new UserDataProtectionBackupRequest(
                        Path.Combine(
                            Path.GetTempPath(),
                            "tracefold-backup-parent"),
                        "metadata-backup"),
                    TestContext.Current.CancellationToken));

        Assert.Equal("backup.database_backup", exception.Failure.Code);
        Assert.Equal("database-backup", exception.Failure.Phase);
        FakeBackupOperation operation =
            Assert.IsType<FakeBackupOperation>(
                backupOperations.LastOperation);
        UserDataBackupWriteFailure expectedWriteFailure =
            Assert.IsType<UserDataBackupWriteFailure>(
                writeFailure);
        Assert.Equal(
            operation.OperationId,
            exception.Failure.OperationId);
        Assert.True(exception.Failure.OperationReleased);
        Assert.Same(primary, exception.Failure.PrimaryFailure);
        Assert.Same(
            expectedWriteFailure,
            exception.Failure.WriteFailure);
        Assert.Contains(
            operation.OuterRootDirectory,
            exception.Failure.KnownOwnedPaths);
        Assert.Contains(
            expectedWriteFailure.StagingDirectory,
            exception.Failure.KnownOwnedPaths);
        Assert.DoesNotContain(
            expectedWriteFailure.FinalDirectory,
            exception.Failure.KnownOwnedPaths);
        Assert.Null(exception.Failure.CleanupFailure);
        Assert.True(operation.Closed);
    }

    [Fact]
    public async Task Backup_cancellation_keeps_oce_and_reports_unknown_release()
    {
        using var cancellation = new CancellationTokenSource();
        var cleanupPrimary = new IOException(
            "fixture release failure");
        var cleanup = new UserDataProtectionBackupCleanupFailure(
            UserDataProtectionBackupErrorCode.OperationReleaseFailed,
            "operation-release",
            cleanupPrimary.Message,
            cleanupPrimary.GetType().FullName!,
            cleanupPrimary);
        var backup = new FakeBackupService();
        var backupOperations = new FakeBackupOperationFactory();
        backup.BeforeCreate = () =>
        {
            backupOperations.LastOperation!.CleanupFailure = cleanup;
            cancellation.Cancel();
        };
        UserDataProtectionService service = CreateService(
            backup,
            backupOperations: backupOperations);

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.CreateBackupAsync(
                    new UserDataProtectionBackupRequest(
                        Path.Combine(
                            Path.GetTempPath(),
                            "tracefold-backup-parent"),
                        "metadata-backup"),
                    cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.True(
            UserDataProtectionBackupCancellation.TryGetFailure(
                exception,
                out UserDataProtectionBackupFailure? failure));
        Assert.Equal(
            UserDataProtectionBackupErrorCode.Cancelled,
            failure!.Code);
        Assert.Equal("backup-create", failure.Phase);
        Assert.Null(failure.OperationReleased);
        Assert.Same(cleanup, failure.CleanupFailure);
        Assert.Same(cleanupPrimary, failure.CleanupFailure!.PrimaryFailure);
        Assert.True(backupOperations.LastOperation!.Closed);
    }

    [Fact]
    public async Task Release_failure_after_publish_preserves_created_backup()
    {
        var cleanupPrimary = new IOException(
            "fixture release after publish");
        var cleanup = new UserDataProtectionBackupCleanupFailure(
            UserDataProtectionBackupErrorCode.OperationReleaseFailed,
            "operation-release",
            cleanupPrimary.Message,
            cleanupPrimary.GetType().FullName!,
            cleanupPrimary);
        var backup = new FakeBackupService();
        var backupOperations = new FakeBackupOperationFactory();
        backup.BeforeCreate = () =>
            backupOperations.LastOperation!.CleanupFailure = cleanup;
        UserDataProtectionService service = CreateService(
            backup,
            backupOperations: backupOperations);

        UserDataProtectionBackupException exception =
            await Assert.ThrowsAsync<UserDataProtectionBackupException>(() =>
                service.CreateBackupAsync(
                    new UserDataProtectionBackupRequest(
                        Path.Combine(
                            Path.GetTempPath(),
                            "tracefold-backup-parent"),
                        "metadata-backup"),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionBackupErrorCode.OperationReleaseFailed,
            exception.Failure.Code);
        Assert.Equal("operation-release", exception.Failure.Phase);
        Assert.Null(exception.Failure.OperationReleased);
        UserDataBackupCreationResult createdBackup =
            Assert.IsType<UserDataBackupCreationResult>(
                exception.Failure.CreatedBackup);
        Assert.Contains(
            createdBackup.BackupDirectory,
            exception.Failure.KnownOwnedPaths);
        Assert.Same(cleanup, exception.Failure.CleanupFailure);
        Assert.Same(cleanupPrimary, exception.Failure.PrimaryFailure);
    }

    [Fact]
    public void Backup_request_defaults_to_metadata_only()
    {
        var request = new UserDataProtectionBackupRequest(
            Path.Combine(Path.GetTempPath(), "tracefold-backup-parent"),
            "metadata-backup");

        Assert.Equal(UserDataBackupIntent.MetadataOnly, request.Intent);
        Assert.Null(request.SelectedAssetIds);
    }

    [Fact]
    public async Task Selected_originals_map_requested_asset_ids_to_existing_selection_contract()
    {
        Guid assetId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var selection = new UserDataBackupOriginalSelection(
            UserDataBackupOriginalRootKey.Library,
            "photos/photo.jpg",
            "7",
            456,
            new string('A', 64));
        var candidates = new FakeCandidateStore
        {
            Resolution = new UserDataBackupOriginalSelectionResolution(
                [selection],
                [])
        };
        var backup = new FakeBackupService();
        var admission = new ReadyAdmissionGate();
        bool sealedDuringResolve = false;
        bool sealedDuringBackup = false;
        candidates.BeforeResolve = () =>
            sealedDuringResolve = admission.ActiveLeases == 1;
        backup.BeforeCreate = () =>
            sealedDuringBackup = admission.ActiveLeases == 1;
        UserDataProtectionService service = CreateService(
            backup,
            candidates,
            launchAdmission: admission);

        await service.CreateBackupAsync(
            new UserDataProtectionBackupRequest(
                Path.Combine(Path.GetTempPath(), "tracefold-backup-parent"),
                "selected-originals",
                UserDataBackupIntent.SelectedOriginals,
                [assetId]),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, candidates.ResolveCalls);
        Assert.Equal(assetId, Assert.Single(candidates.LastResolveIds));
        UserDataBackupCreateRequest captured =
            Assert.IsType<UserDataBackupCreateRequest>(backup.LastCreate);
        Assert.True(captured.IncludeOriginals);
        Assert.Equal(
            selection,
            Assert.Single(captured.OriginalSelections!));
        Assert.True(sealedDuringResolve);
        Assert.True(sealedDuringBackup);
        Assert.Equal(0, admission.ActiveLeases);
        Assert.Equal(1, admission.ReleasedLeases);
    }

    [Theory]
    [InlineData(
        SoftwareLaunchAdmissionErrorCode.LedgerBlocked,
        "backup.software_launch_active")]
    [InlineData(
        SoftwareLaunchAdmissionErrorCode.LedgerUnknown,
        "backup.software_launch_unknown")]
    public async Task Backup_rejects_a_nonready_software_launch_gate(
        SoftwareLaunchAdmissionErrorCode admissionError,
        string expectedCode)
    {
        var backup = new FakeBackupService();
        var candidates = new FakeCandidateStore();
        var admission = new RejectingAdmissionGate(
            new SoftwareLaunchAdmissionException(admissionError));
        UserDataProtectionService service = CreateService(
            backup,
            candidates,
            launchAdmission: admission);

        UserDataProtectionBackupException exception =
            await Assert.ThrowsAsync<UserDataProtectionBackupException>(() =>
                service.CreateBackupAsync(
                    new UserDataProtectionBackupRequest(
                        Path.Combine(
                            Path.GetTempPath(),
                            "tracefold-backup-parent"),
                        "metadata-backup",
                        UserDataBackupIntent.MetadataOnly),
                    TestContext.Current.CancellationToken));

        Assert.Equal(expectedCode, exception.Failure.Code);
        Assert.Equal(
            "software-launch-admission",
            exception.Failure.Phase);
        Assert.Equal(0, candidates.ResolveCalls);
        Assert.Equal(0, backup.CreateCalls);
    }

    [Fact]
    public async Task Missing_selected_asset_id_rejects_backup_before_service_call()
    {
        Guid missingId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var candidates = new FakeCandidateStore
        {
            Resolution = new UserDataBackupOriginalSelectionResolution(
                [],
                [missingId])
        };
        var backup = new FakeBackupService();
        UserDataProtectionService service = CreateService(backup, candidates);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.CreateBackupAsync(
                    new UserDataProtectionBackupRequest(
                        Path.Combine(Path.GetTempPath(), "tracefold-backup-parent"),
                        "missing-selection",
                        UserDataBackupIntent.SelectedOriginals,
                        [missingId]),
                    TestContext.Current.CancellationToken));

        Assert.Equal("backup.original_candidate_missing", exception.Code);
        Assert.Equal(0, backup.CreateCalls);
    }

    [Fact]
    public async Task Metadata_only_backup_rejects_selected_asset_ids()
    {
        var candidates = new FakeCandidateStore();
        var backup = new FakeBackupService();
        UserDataProtectionService service = CreateService(backup, candidates);

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                service.CreateBackupAsync(
                    new UserDataProtectionBackupRequest(
                        Path.Combine(Path.GetTempPath(), "tracefold-backup-parent"),
                        "metadata-only",
                        UserDataBackupIntent.MetadataOnly,
                        [Guid.Parse("99999999-9999-4999-8999-999999999999")]),
                    TestContext.Current.CancellationToken));

        Assert.Equal("backup.originals_selection_without_intent", exception.Code);
        Assert.Equal(0, candidates.ResolveCalls);
        Assert.Equal(0, backup.CreateCalls);
    }

    [Fact]
    public async Task Prepare_exposes_staged_preview_and_warnings_before_apply()
    {
        var backup = new FakeBackupService();
        UserDataBackupManifest manifest = Fixtures.Manifest() with
        {
            Completeness =
                UserDataBackupCompleteness.PartialPersistentMetadata
        };
        backup.Inspection = Fixtures.Inspection() with
        {
            Manifest = manifest,
            Database = manifest.Database
        };
        UserDataRestorePreview warningPreview = Fixtures.Preview() with
        {
            Manifest = manifest,
            RequiresReconfirmation = true,
            SanitizationState =
                UserDataRestoreSanitizationState.SanitizedNeedsReconfirmation,
            Sanitization = Fixtures.Preview().Sanitization with
            {
                State =
                    UserDataRestoreSanitizationState.SanitizedNeedsReconfirmation,
                RequiresReconfirmation =
                [
                    new UserDataRestoreReconfirmation(
                        UserDataRestoreReconfirmationKind.ProcessingItem,
                        Guid.Parse("AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA"),
                        "running",
                        "processing.interrupted",
                        null)
                ]
            }
        };
        var stager = new FakeRestoreStager { Preview = warningPreview };
        var preparer = new FakeRestorePreparer
        {
            OriginalCompleteness = "not-included"
        };
        UserDataProtectionService service = CreateService(
            backup,
            stager: stager,
            preparer: preparer);

        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        Assert.Equal(1, backup.InspectCalls);
        Assert.Equal(1, stager.StageCalls);
        Assert.Equal(1, preparer.PrepareCalls);
        Assert.Equal(0, preparer.ApplyCalls);
        Assert.Equal(UserDataRestoreStageState.PreviewReady, review.Preview.State);
        Assert.True(review.Preview.RequiresReconfirmation);
        Assert.Equal(1, review.ReconfirmationCount);
        Assert.Equal(0, review.OriginalIssueCount);
        Assert.Equal("not-included", review.OriginalCompleteness);
        Assert.Contains(
            review.Warnings,
            warning => warning.Code == "restore.partial_data");
        Assert.Contains(
            review.Warnings,
            warning => warning.Code
                == "restore.reconfirmation_required.processing-item");
        Assert.Equal(
            UserDataProtectionSourceContextTestPaths.TargetParent,
            review.Target.ParentDirectory);
        Assert.NotEmpty(review.ReviewFingerprint);
    }

    [Fact]
    public async Task Prepare_and_apply_retain_one_private_operation_ticket()
    {
        var operations = new FakeRestoreOperationFactory();
        var stager = new FakeRestoreStager();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            stager: stager,
            preparer: preparer,
            restoreOperations: operations);

        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        FakeRestoreOperation operation =
            Assert.IsType<FakeRestoreOperation>(operations.LastOperation);
        Assert.Equal(1, operations.AcquireCalls);
        Assert.Equal(
            operation.StagingParentDirectory,
            stager.LastStageRequest!.StagingParentDirectory);
        Assert.Equal("contents", stager.LastStageRequest.StagingDirectoryName);
        Assert.Equal(
            operation.StagingDirectory,
            review.Preview.StagingDirectory);
        Assert.False(operation.Closed);

        await service.ApplyReviewedRestoreToNewSpaceAsync(
            review,
            review.CreateConfirmation(confirmRestore: true),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, operation.BeginApplyCalls);
        Assert.Equal(1, operation.CloseCalls);
        Assert.True(operation.Closed);
    }

    [Fact]
    public async Task Unavailable_managed_operation_session_fails_before_backup_io()
    {
        var backup = new FakeBackupService();
        var stager = new FakeRestoreStager();
        UserDataProtectionService service = CreateService(
            backup,
            stager: stager,
            restoreOperations: new ThrowingRestoreOperationFactory(
                new UserDataBackupException(
                    UserDataProtectionRestoreErrorCode
                        .OperationSessionUnavailable,
                    "fixture unavailable")));

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.PrepareRestoreToNewSpaceAsync(
                    PreviewRequest(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.OperationSessionUnavailable,
            exception.Failure.Code);
        Assert.Equal("operation-session", exception.Failure.Phase);
        Assert.Equal(0, backup.InspectCalls);
        Assert.Equal(0, stager.StageCalls);
    }

    [Fact]
    public async Task Stage_failure_releases_the_private_operation_ticket()
    {
        var operations = new FakeRestoreOperationFactory();
        var stager = new FakeRestoreStager
        {
            StageException = new UserDataBackupException(
                "restore.fixture_stage_failure",
                "fixture stage failure")
        };
        UserDataProtectionService service = CreateService(
            stager: stager,
            restoreOperations: operations);

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.PrepareRestoreToNewSpaceAsync(
                    PreviewRequest(),
                    TestContext.Current.CancellationToken));

        Assert.Equal("restore.fixture_stage_failure", exception.Failure.Code);
        FakeRestoreOperation operation =
            Assert.IsType<FakeRestoreOperation>(operations.LastOperation);
        Assert.Equal(1, operation.CloseCalls);
        Assert.True(operation.Closed);
    }

    [Fact]
    public async Task Operation_creation_failure_preserves_owned_reservation_facts()
    {
        string owned = Path.Combine(
            Path.GetTempPath(),
            "tracefold-operation-owned");
        UserDataProtectionService service = CreateService(
            restoreOperations: new ThrowingRestoreOperationFactory(
                new UserDataProtectionRestoreOperationException(
                    UserDataProtectionRestoreErrorCode.OperationCreateFailed,
                    "work_reservation_commit",
                    true,
                    false,
                    [owned],
                    new IOException("fixture"))));

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.PrepareRestoreToNewSpaceAsync(
                    PreviewRequest(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.OperationCreateFailed,
            exception.Failure.Code);
        Assert.Equal(
            "work_reservation_commit",
            exception.Failure.Phase);
        Assert.Equal(
            "reservation-committed",
            exception.Failure.RegistrationState);
        Assert.Contains(owned, exception.Failure.KnownOwnedPaths);
    }

    [Fact]
    public async Task Operation_creation_failure_preserves_typed_spaces_facts()
    {
        var primary = new InvalidOperationException("fixture primary");
        var cleanup = new IOException("fixture cleanup");
        var facts = new SpacesFailureFacts(
            primary,
            [cleanup],
            SpacesFailurePhase.OperationPromotion,
            "writer.work_root_failed",
            "writer.work_reservation_commit");
        UserDataProtectionService service = CreateService(
            restoreOperations: new ThrowingRestoreOperationFactory(
                new UserDataProtectionRestoreOperationException(
                    UserDataProtectionRestoreErrorCode.OperationCreateFailed,
                    "promotion",
                    true,
                    false,
                    [],
                    primary,
                    facts)));

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.PrepareRestoreToNewSpaceAsync(
                    PreviewRequest(),
                    TestContext.Current.CancellationToken));

        Assert.Same(facts, exception.Failure.SpacesFailureFacts);
        Assert.Same(primary, exception.Failure.SpacesFailureFacts!.PrimaryFailure);
        Assert.Same(
            cleanup,
            Assert.Single(
                exception.Failure.SpacesFailureFacts.CleanupFailures));
        Assert.Equal(
            SpacesFailurePhase.OperationPromotion,
            exception.Failure.SpacesFailureFacts.BoundaryPhase);
    }

    [Fact]
    public async Task Cancel_closes_the_operation_once_and_prevents_apply()
    {
        var operations = new FakeRestoreOperationFactory();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            preparer: preparer,
            restoreOperations: operations);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        FakeRestoreOperation operation =
            Assert.IsType<FakeRestoreOperation>(operations.LastOperation);

        UserDataProtectionRestoreCleanupFailure? cleanup =
            await service.CancelRestoreToNewSpaceAsync(
                review,
                TestContext.Current.CancellationToken);

        Assert.Null(cleanup);
        Assert.Equal(1, operation.CloseCalls);
        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    TestContext.Current.CancellationToken));
        Assert.Equal(
            UserDataProtectionRestoreErrorCode.OperationTicketConsumed,
            exception.Failure.Code);
        Assert.Equal(0, preparer.ApplyCalls);
    }

    [Fact]
    public async Task Service_disposal_ends_an_active_review_ticket_before_parent_owner()
    {
        var operations = new FakeRestoreOperationFactory();
        UserDataProtectionService service = CreateService(
            restoreOperations: operations);
        await service.PrepareRestoreToNewSpaceAsync(
            PreviewRequest(),
            TestContext.Current.CancellationToken);
        FakeRestoreOperation operation =
            Assert.IsType<FakeRestoreOperation>(operations.LastOperation);

        service.Dispose();

        Assert.Equal(1, operation.CloseCalls);
        Assert.True(operation.Closed);
    }

    [Fact]
    public async Task Stale_review_cancel_does_not_close_a_newer_review_ticket()
    {
        var operations = new FakeRestoreOperationFactory();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            preparer: preparer,
            restoreOperations: operations);
        UserDataProtectionRestoreReview staleReview =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        FakeRestoreOperation staleOperation =
            Assert.IsType<FakeRestoreOperation>(operations.LastOperation);
        UserDataProtectionRestoreReview currentReview =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        FakeRestoreOperation currentOperation =
            Assert.IsType<FakeRestoreOperation>(operations.LastOperation);

        UserDataProtectionRestoreCleanupFailure? cleanup =
            await service.CancelRestoreToNewSpaceAsync(
                staleReview,
                TestContext.Current.CancellationToken);
        UserDataProtectionRestoreResult result =
            await service.ApplyReviewedRestoreToNewSpaceAsync(
                currentReview,
                currentReview.CreateConfirmation(confirmRestore: true),
                TestContext.Current.CancellationToken);

        Assert.Null(cleanup);
        Assert.True(staleOperation.Closed);
        Assert.True(currentOperation.Closed);
        Assert.Equal(UserDataRestoreNewSpaceState.Applied, result.State);
        Assert.Equal(1, preparer.ApplyCalls);
    }

    [Fact]
    public async Task A_review_ticket_can_apply_only_once()
    {
        var preparer = new FakeRestorePreparer();
        var operations = new FakeRestoreOperationFactory();
        UserDataProtectionService service = CreateService(
            preparer: preparer,
            restoreOperations: operations);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        await service.ApplyReviewedRestoreToNewSpaceAsync(
            review,
            review.CreateConfirmation(confirmRestore: true),
            TestContext.Current.CancellationToken);
        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.OperationTicketConsumed,
            exception.Failure.Code);
        Assert.Equal(1, preparer.ApplyCalls);
        Assert.Equal(1, operations.LastOperation!.CloseCalls);
    }

    [Fact]
    public async Task Apply_requires_explicit_confirmation_before_any_apply_work()
    {
        var backup = new FakeBackupService();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            backup,
            preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: false),
                    TestContext.Current.CancellationToken));

        Assert.Equal("restore.confirmation_required", exception.Failure.Code);
        Assert.Equal(1, backup.InspectCalls);
        Assert.Equal(0, preparer.ApplyCalls);
    }

    [Fact]
    public async Task Apply_uses_only_the_reviewed_prepared_plan()
    {
        var backup = new FakeBackupService();
        var stager = new FakeRestoreStager();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            backup,
            stager: stager,
            preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        UserDataProtectionRestoreResult result =
            await service.ApplyReviewedRestoreToNewSpaceAsync(
                review,
                review.CreateConfirmation(confirmRestore: true),
                TestContext.Current.CancellationToken);

        Assert.Same(review, result.Review);
        Assert.Same(review.Preview, preparer.LastApplied!.Preview);
        Assert.Equal(1, stager.StageCalls);
        Assert.Equal(1, preparer.PrepareCalls);
        Assert.Equal(1, preparer.ApplyCalls);
        Assert.Equal(UserDataRestoreNewSpaceState.Applied, result.State);
        Assert.Equal(preparer.Applied.SpaceId, result.SpaceId);
    }

    [Fact]
    public async Task Apply_result_exposes_final_restore_warnings()
    {
        UserDataBackupManifest manifest = Fixtures.Manifest() with
        {
            Completeness = UserDataBackupCompleteness.PartialWithOriginals
        };
        var backup = new FakeBackupService
        {
            Inspection = Fixtures.Inspection() with
            {
                Manifest = manifest,
                Database = manifest.Database
            }
        };
        var stager = new FakeRestoreStager
        {
            Preview = Fixtures.Preview() with { Manifest = manifest }
        };
        var preparer = new FakeRestorePreparer
        {
            Applied = Fixtures.Applied() with
            {
                OriginalCompleteness =
                    UserDataBackupCompleteness.PartialWithOriginals,
                OriginalIssues =
                [
                    new UserDataBackupOriginalIssue(
                        UserDataBackupOriginalRootKey.Library,
                        "changed.jpg",
                        "original.changed",
                        "The selected original changed after selection.")
                ],
                Reconfirmations =
                [
                    new UserDataRestoreReconfirmation(
                        UserDataRestoreReconfirmationKind.IngestOperation,
                        Guid.Parse("BBBBBBBB-BBBB-4BBB-8BBB-BBBBBBBBBBBB"),
                        "cleanup-pending",
                        "ingest.cleanup_pending",
                        "cleanup-pending")
                ]
            }
        };
        UserDataProtectionService service = CreateService(
            backup,
            stager: stager,
            preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        UserDataProtectionRestoreResult result =
            await service.ApplyReviewedRestoreToNewSpaceAsync(
                review,
                review.CreateConfirmation(confirmRestore: true),
                TestContext.Current.CancellationToken);

        Assert.Contains(
            result.Warnings,
            warning => warning.Code == "restore.partial_data");
        Assert.Contains(
            result.Warnings,
            warning => warning.Code == "restore.original_issue.original.changed");
        Assert.Contains(
            result.Warnings,
            warning => warning.Code
                == "restore.reconfirmation_required.ingest-operation");
    }

    [Fact]
    public async Task Apply_rejects_changed_review_identity_without_apply()
    {
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        var confirmation = new UserDataProtectionRestoreConfirmation(
            review.ReviewId,
            new string('0', 64),
            review.Target,
            ConfirmRestore: true);

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    confirmation,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.ReviewIdentityMismatch,
            exception.Failure.Code);
        Assert.Equal(0, preparer.ApplyCalls);
    }

    [Fact]
    public async Task Apply_rejects_a_changed_target_until_it_is_reviewed_again()
    {
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        var confirmation = new UserDataProtectionRestoreConfirmation(
            review.ReviewId,
            review.ReviewFingerprint,
            review.Target with { DirectoryName = "different-space" },
            ConfirmRestore: true);

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    confirmation,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.TargetConfirmationMismatch,
            exception.Failure.Code);
        Assert.Equal(0, preparer.ApplyCalls);
    }

    [Fact]
    public async Task Apply_rejects_changed_stage_from_existing_preparer_checks()
    {
        var preparer = new FakeRestorePreparer
        {
            ApplyException = new UserDataRestoreNewSpaceApplyException(
                UserDataRestoreNewSpaceErrorCode.SourceChanged,
                "pre-source-validation",
                "not-committed",
                spaceId: null,
                [],
                new IOException("fixture"))
        };
        UserDataProtectionService service = CreateService(preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataRestoreNewSpaceErrorCode.SourceChanged,
            exception.Failure.Code);
        Assert.Equal("pre-source-validation", exception.Failure.Phase);
        Assert.Equal("not-committed", exception.Failure.RegistrationState);
        Assert.Equal(1, preparer.ApplyCalls);
    }

    [Fact]
    public async Task Apply_rejects_a_changed_source_manifest_before_apply()
    {
        var backup = new FakeBackupService();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            backup,
            preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        backup.SubsequentInspection = Fixtures.Inspection() with
        {
            ManifestSha256 = new string('E', 64)
        };

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.ReviewedSourceChanged,
            exception.Failure.Code);
        Assert.Equal(2, backup.InspectCalls);
        Assert.Equal(0, preparer.ApplyCalls);
    }

    [Fact]
    public async Task Apply_does_not_treat_context_staging_path_as_authority()
    {
        UserDataProtectionSourceContext source = SourceContext();
        var accessor = new MutableContextAccessor(source);
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            preparer: preparer,
            contextAccessor: accessor);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        accessor.Context = new UserDataProtectionSourceContext(
            source.SourceDataRoot,
            source.SourceDatabasePath,
            source.SourceSpaceState,
            source.SourceSpaceId,
            source.ProductVersion,
            Path.Combine(
                Path.GetTempPath(),
                "tracefold-non-authoritative-staging"));

        UserDataProtectionRestoreResult result =
            await service.ApplyReviewedRestoreToNewSpaceAsync(
                review,
                review.CreateConfirmation(confirmRestore: true),
                TestContext.Current.CancellationToken);

        Assert.Equal(UserDataRestoreNewSpaceState.Applied, result.State);
        Assert.Equal(1, preparer.ApplyCalls);
    }

    [Fact]
    public async Task Apply_rejects_current_context_switch_before_apply()
    {
        var accessor = new MutableContextAccessor(SourceContext());
        var backup = new FakeBackupService();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            backup,
            preparer: preparer,
            contextAccessor: accessor);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        accessor.Context = new UserDataProtectionSourceContext(
            Path.Combine(Path.GetTempPath(), "tracefold-other-source"),
            Path.Combine(
                Path.GetTempPath(),
                "tracefold-other-source",
                "database",
                "space.db"),
            UserDataBackupSourceSpaceState.Assigned,
            "99999999-9999-4999-8999-999999999999",
            "test-product",
            UserDataProtectionSourceContextTestPaths.StagingParent);

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.CurrentContextChanged,
            exception.Failure.Code);
        Assert.Equal(1, backup.InspectCalls);
        Assert.Equal(0, preparer.ApplyCalls);
    }

    [Fact]
    public async Task Prepare_failure_preserves_the_staged_preview_facts()
    {
        var stager = new FakeRestoreStager();
        var preparer = new FakeRestorePreparer
        {
            PrepareException = new UserDataBackupException(
                "restore.newspace_prepare_failed",
                "fixture")
        };
        UserDataProtectionService service = CreateService(
            stager: stager,
            preparer: preparer);

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.PrepareRestoreToNewSpaceAsync(
                    PreviewRequest(),
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "restore.newspace_prepare_failed",
            exception.Failure.Code);
        UserDataRestorePreview preview =
            Assert.IsType<UserDataRestorePreview>(exception.Failure.Preview);
        Assert.Null(exception.Failure.Review);
        string expectedStagingDirectory = Path.GetFullPath(Path.Combine(
            stager.LastStageRequest!.StagingParentDirectory,
            stager.LastStageRequest.StagingDirectoryName));
        Assert.Equal(expectedStagingDirectory, preview.StagingDirectory);
        Assert.Contains(
            exception.Failure.KnownOwnedPaths,
            path => StringComparer.OrdinalIgnoreCase.Equals(
                path,
                preview.StagingDirectory));
    }

    [Fact]
    public async Task Prepare_pre_canceled_at_gate_starts_no_restore_operation_or_io()
    {
        using var tokenSource = new CancellationTokenSource();
        tokenSource.Cancel();
        var backup = new FakeBackupService();
        var stager = new FakeRestoreStager();
        var preparer = new FakeRestorePreparer();
        var operations = new FakeRestoreOperationFactory();
        UserDataProtectionService service = CreateService(
            backup,
            stager: stager,
            preparer: preparer,
            restoreOperations: operations);

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.PrepareRestoreToNewSpaceAsync(
                    PreviewRequest(),
                    tokenSource.Token));

        Assert.Equal(tokenSource.Token, exception.CancellationToken);
        Assert.False(
            UserDataProtectionRestoreCancellation.TryGetFailure(
                exception,
                out _));
        Assert.Equal(0, operations.AcquireCalls);
        Assert.Equal(0, backup.InspectCalls);
        Assert.Equal(0, stager.StageCalls);
        Assert.Equal(0, preparer.PrepareCalls);
    }

    [Fact]
    public async Task Apply_pre_canceled_at_gate_does_not_consume_review_and_can_apply_later()
    {
        using var tokenSource = new CancellationTokenSource();
        var operations = new FakeRestoreOperationFactory();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            preparer: preparer,
            restoreOperations: operations);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        FakeRestoreOperation operation =
            Assert.IsType<FakeRestoreOperation>(operations.LastOperation);
        tokenSource.Cancel();

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    tokenSource.Token));

        Assert.Equal(tokenSource.Token, exception.CancellationToken);
        Assert.False(
            UserDataProtectionRestoreCancellation.TryGetFailure(
                exception,
                out _));
        Assert.Equal(0, operation.BeginApplyCalls);
        Assert.Equal(0, operation.CloseCalls);
        Assert.Equal(0, preparer.ApplyCalls);
        Assert.False(operation.Closed);

        await service.ApplyReviewedRestoreToNewSpaceAsync(
            review,
            review.CreateConfirmation(confirmRestore: true),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, operation.BeginApplyCalls);
        Assert.Equal(1, operation.CloseCalls);
        Assert.Equal(1, preparer.ApplyCalls);
        Assert.True(operation.Closed);
    }

    [Fact]
    public async Task Queued_prepare_cancel_does_not_reach_backend_and_review_remains_usable()
    {
        using var queuedCancellation = new CancellationTokenSource();
        var acquireRelease = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new BlockingRestoreOperationFactory(acquireRelease.Task);
        var backup = new FakeBackupService();
        var stager = new FakeRestoreStager();
        var preparer = new FakeRestorePreparer();
        UserDataProtectionService service = CreateService(
            backup,
            stager: stager,
            preparer: preparer,
            restoreOperations: operations);

        Task<UserDataProtectionRestoreReview> admitted =
            service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);
        await operations.AcquireStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task<UserDataProtectionRestoreReview> queued =
            service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                queuedCancellation.Token);
        queuedCancellation.Cancel();
        Exception? testFailure = null;
        OperationCanceledException? canceled = null;
        try
        {
            canceled =
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => queued.WaitAsync(
                        TimeSpan.FromSeconds(5),
                        TestContext.Current.CancellationToken));
        }
        catch (Exception exception)
        {
            testFailure = exception;
        }
        finally
        {
            acquireRelease.TrySetResult(true);
            try
            {
                await Task.WhenAll(
                        ObserveCompletionAsync(admitted),
                        ObserveCompletionAsync(queued))
                    .WaitAsync(
                        TimeSpan.FromSeconds(5),
                        TestContext.Current.CancellationToken);
            }
            catch (Exception exception) when (testFailure is not null)
            {
                _ = exception;
            }
        }

        if (testFailure is not null)
        {
            ExceptionDispatchInfo.Capture(testFailure).Throw();
        }

        canceled = Assert.IsType<OperationCanceledException>(canceled);
        UserDataProtectionRestoreReview review =
            await admitted.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(queuedCancellation.Token, canceled.CancellationToken);
        Assert.False(
            UserDataProtectionRestoreCancellation.TryGetFailure(
                canceled,
                out _));
        Assert.Equal(1, operations.AcquireCalls);
        Assert.Equal(1, backup.InspectCalls);
        Assert.Equal(1, stager.StageCalls);
        Assert.Equal(1, preparer.PrepareCalls);

        await service.ApplyReviewedRestoreToNewSpaceAsync(
            review,
            review.CreateConfirmation(confirmRestore: true),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, preparer.ApplyCalls);
    }

    private static async Task ObserveCompletionAsync(Task task)
    {
        try
        {
            await task.WaitAsync(
                TimeSpan.FromSeconds(5),
                CancellationToken.None);
        }
        catch (OperationCanceledException) when (task.IsCanceled)
        {
            _ = task.Exception;
        }
    }

    [Fact]
    public async Task Prepare_cancellation_during_stage_preserves_created_stage_and_oce()
    {
        var tokenSource = new CancellationTokenSource();
        string stagingParent = Path.Combine(
            Path.GetTempPath(),
            $"tracefold-stage-cancel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingParent);
        var stager = new FakeRestoreStager
        {
            CreateStageBeforeFailure = true,
            BeforeStageFailure = tokenSource.Cancel,
            StageException = new OperationCanceledException(
                "stage canceled",
                tokenSource.Token)
        };
        try
        {
            UserDataProtectionSourceContext context = SourceContext(stagingParent);
            UserDataProtectionService service = CreateService(
                stager: stager,
                context: context);

            OperationCanceledException exception =
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    service.PrepareRestoreToNewSpaceAsync(
                        PreviewRequest(),
                        tokenSource.Token));

            Assert.Equal(tokenSource.Token, exception.CancellationToken);
            Assert.True(
                UserDataProtectionRestoreCancellation.TryGetFailure(
                    exception,
                    out UserDataProtectionRestoreFailure? failure));
            UserDataProtectionRestoreFailure failureFacts =
                Assert.IsType<UserDataProtectionRestoreFailure>(failure);
            Assert.Equal("restore.cancelled", failureFacts.Code);
            Assert.Equal("stage", failureFacts.Phase);
            Assert.Null(failureFacts.Preview);
            Assert.Equal(
                stager.LastStageRequest!.StagingDirectoryName,
                Path.GetFileName(Assert.Single(failureFacts.KnownOwnedPaths)));
        }
        finally
        {
            if (Directory.Exists(stagingParent))
            {
                Directory.Delete(stagingParent, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Prepare_cancellation_after_stage_preserves_preview_facts_and_oce()
    {
        var tokenSource = new CancellationTokenSource();
        var preparer = new FakeRestorePreparer
        {
            BeforePrepareFailure = tokenSource.Cancel,
            PrepareException = new OperationCanceledException(
                "prepare canceled",
                tokenSource.Token)
        };
        UserDataProtectionService service = CreateService(preparer: preparer);

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.PrepareRestoreToNewSpaceAsync(
                    PreviewRequest(),
                    tokenSource.Token));

        Assert.Equal(tokenSource.Token, exception.CancellationToken);
        Assert.True(
            UserDataProtectionRestoreCancellation.TryGetFailure(
                exception,
                out UserDataProtectionRestoreFailure? failure));
        UserDataProtectionRestoreFailure failureFacts =
            Assert.IsType<UserDataProtectionRestoreFailure>(failure);
        Assert.Equal("restore.cancelled", failureFacts.Code);
        Assert.Equal("prepare", failureFacts.Phase);
        UserDataRestorePreview preview =
            Assert.IsType<UserDataRestorePreview>(failureFacts.Preview);
        Assert.Equal(
            preview.StagingDirectory,
            Assert.Single(failureFacts.KnownOwnedPaths));
    }

    [Fact]
    public async Task Apply_cancellation_preserves_review_facts_and_oce()
    {
        var tokenSource = new CancellationTokenSource();
        var preparer = new FakeRestorePreparer
        {
            BeforeApplyFailure = tokenSource.Cancel,
            ApplyException = new OperationCanceledException(
                "apply canceled",
                tokenSource.Token)
        };
        UserDataProtectionService service = CreateService(preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    tokenSource.Token));

        Assert.Equal(tokenSource.Token, exception.CancellationToken);
        Assert.True(
            UserDataProtectionRestoreCancellation.TryGetFailure(
                exception,
                out UserDataProtectionRestoreFailure? failure));
        UserDataProtectionRestoreFailure failureFacts =
            Assert.IsType<UserDataProtectionRestoreFailure>(failure);
        Assert.Equal("restore.cancelled", failureFacts.Code);
        Assert.Equal("apply", failureFacts.Phase);
        Assert.Same(review, failureFacts.Review);
        Assert.Same(review.Preview, failureFacts.Preview);
        Assert.Null(failureFacts.Applied);
    }

    [Fact]
    public async Task Apply_cancellation_merges_preparer_target_facts_without_overwrite()
    {
        var tokenSource = new CancellationTokenSource();
        var canceled = new OperationCanceledException(
            "database copy canceled",
            tokenSource.Token);
        var spaceId = new SpaceId(
            Guid.Parse("CCCCCCCC-CCCC-4CCC-8CCC-CCCCCCCCCCCC"));
        string targetPath = Path.Combine(
            Path.GetTempPath(),
            "tracefold-cancel-owned-target");
        UserDataProtectionRestoreCancellation.AttachFailure(
            canceled,
            new UserDataProtectionRestoreFailure(
                UserDataProtectionRestoreErrorCode.Cancelled,
                "database-copy",
                canceled.Message,
                Fixtures.BackupId,
                StagingDirectory: null,
                RegistrationState: "committed",
                SpaceId: spaceId,
                KnownOwnedPaths: [targetPath],
                Preview: null));
        var preparer = new FakeRestorePreparer
        {
            BeforeApplyFailure = tokenSource.Cancel,
            ApplyException = canceled
        };
        UserDataProtectionService service = CreateService(preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    tokenSource.Token));

        Assert.Same(canceled, exception);
        Assert.True(
            UserDataProtectionRestoreCancellation.TryGetFailure(
                exception,
                out UserDataProtectionRestoreFailure? failure));
        UserDataProtectionRestoreFailure failureFacts =
            Assert.IsType<UserDataProtectionRestoreFailure>(failure);
        Assert.Equal("database-copy", failureFacts.Phase);
        Assert.Equal("committed", failureFacts.RegistrationState);
        Assert.Equal(spaceId, failureFacts.SpaceId!.Value);
        Assert.Same(review, failureFacts.Review);
        Assert.Same(review.Preview, failureFacts.Preview);
        Assert.Equal(
            review.Preview.StagingDirectory,
            failureFacts.StagingDirectory);
        Assert.Contains(
            failureFacts.KnownOwnedPaths,
            path => StringComparer.OrdinalIgnoreCase.Equals(
                path,
                targetPath));
        Assert.Contains(
            failureFacts.KnownOwnedPaths,
            path => StringComparer.OrdinalIgnoreCase.Equals(
                path,
                review.Preview.StagingDirectory));
    }

    [Fact]
    public async Task Restore_failure_preserves_registration_state_and_known_owned_paths()
    {
        Guid spaceGuid =
            Guid.Parse("44444444-4444-4444-8444-444444444444");
        var spaceId = new SpaceId(spaceGuid);
        UserDataRestoreAppliedNewSpace applied = Fixtures.Applied() with
        {
            SpaceId = spaceId
        };
        var primary = new IOException("fixture");
        var cleanup = new IOException("cleanup fixture");
        var facts = new SpacesFailureFacts(
            primary,
            [cleanup],
            SpacesFailurePhase.InitializationComplete,
            "writer.initialization_failed",
            "writer.final_identity");
        var preparer = new FakeRestorePreparer
        {
            ApplyException = new UserDataRestoreNewSpaceApplyException(
                UserDataRestoreNewSpaceErrorCode.ApplyFailed,
                "final-identity",
                "committed",
                spaceId,
                [Path.Combine(Path.GetTempPath(), "tracefold-owned-target")],
                primary,
                applied,
                cleanup,
                facts)
        };
        UserDataProtectionService service = CreateService(preparer: preparer);
        UserDataProtectionRestoreReview review =
            await service.PrepareRestoreToNewSpaceAsync(
                PreviewRequest(),
                TestContext.Current.CancellationToken);

        UserDataProtectionRestoreException exception =
            await Assert.ThrowsAsync<UserDataProtectionRestoreException>(() =>
                service.ApplyReviewedRestoreToNewSpaceAsync(
                    review,
                    review.CreateConfirmation(confirmRestore: true),
                    TestContext.Current.CancellationToken));

        Assert.Equal(UserDataRestoreNewSpaceErrorCode.ApplyFailed, exception.Failure.Code);
        Assert.Equal("final-identity", exception.Failure.Phase);
        Assert.Equal("committed", exception.Failure.RegistrationState);
        Assert.Equal(spaceId, exception.Failure.SpaceId!.Value);
        Assert.Equal(2, exception.Failure.KnownOwnedPaths.Count);
        Assert.NotNull(exception.Failure.Preview);
        Assert.Same(review, exception.Failure.Review);
        Assert.Same(applied, exception.Failure.Applied);
        Assert.Same(facts, exception.Failure.SpacesFailureFacts);
        Assert.Equal(
            "cleanup fixture",
            Assert.IsType<UserDataProtectionRestoreCleanupFailure>(
                exception.Failure.CleanupFailure).Message);
    }

    private static UserDataProtectionService CreateService(
        FakeBackupService? backup = null,
        FakeCandidateStore? candidates = null,
        FakeRestoreStager? stager = null,
        FakeRestorePreparer? preparer = null,
        UserDataProtectionSourceContext? context = null,
        IUserDataProtectionContextAccessor? contextAccessor = null,
        IUserDataProtectionRestoreOperationFactory? restoreOperations = null,
        IUserDataProtectionBackupOperationFactory? backupOperations = null,
        ISoftwareLaunchAdmissionGate? launchAdmission = null) =>
        new(
            backup ?? new FakeBackupService(),
            candidates ?? new FakeCandidateStore(),
            stager ?? new FakeRestoreStager(),
            preparer ?? new FakeRestorePreparer(),
            contextAccessor
                ?? new FixedContextAccessor(context ?? SourceContext()),
            restoreOperations ?? new FakeRestoreOperationFactory(),
            backupOperations ?? new FakeBackupOperationFactory(),
            launchAdmission ?? new ReadyAdmissionGate());

    private static UserDataProtectionRestorePreviewRequest PreviewRequest() =>
        new(
            UserDataProtectionSourceContextTestPaths.BackupManifest,
            UserDataProtectionSourceContextTestPaths.TargetParent,
            "restored-space",
            "Restored space",
            UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace);

    private static UserDataProtectionSourceContext SourceContext() =>
        SourceContext(UserDataProtectionSourceContextTestPaths.StagingParent);

    private static UserDataProtectionSourceContext SourceContext(
        string stagingParent) =>
        new(
            UserDataProtectionSourceContextTestPaths.SourceRoot,
            UserDataProtectionSourceContextTestPaths.SourceDatabase,
            UserDataBackupSourceSpaceState.Assigned,
            "55555555-5555-4555-8555-555555555555",
            "test-product",
            stagingParent);

    private sealed class FixedContextAccessor(
        UserDataProtectionSourceContext context)
        : IUserDataProtectionContextAccessor
    {
        public UserDataProtectionSourceContext GetRequiredContext() => context;
    }

    private sealed class MutableContextAccessor(
        UserDataProtectionSourceContext context)
        : IUserDataProtectionContextAccessor
    {
        public UserDataProtectionSourceContext Context { get; set; } = context;

        public UserDataProtectionSourceContext GetRequiredContext() => Context;
    }

    private sealed class FakeRestoreOperationFactory
        : IUserDataProtectionRestoreOperationFactory
    {
        public int AcquireCalls { get; private set; }

        public FakeRestoreOperation? LastOperation { get; private set; }

        public ValueTask<IUserDataProtectionRestoreOperation> AcquireAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AcquireCalls++;
            LastOperation = new FakeRestoreOperation(
                Path.Combine(
                    Path.GetTempPath(),
                    "tracefold-operation-" + Guid.NewGuid().ToString("N")),
                Guid.NewGuid());
            return ValueTask.FromResult<
                IUserDataProtectionRestoreOperation>(LastOperation);
        }
    }

    private sealed class ThrowingRestoreOperationFactory(
        Exception exception) : IUserDataProtectionRestoreOperationFactory
    {
        public ValueTask<IUserDataProtectionRestoreOperation> AcquireAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromException<IUserDataProtectionRestoreOperation>(
                exception);
        }
    }

    private sealed class BlockingRestoreOperationFactory(Task release)
        : IUserDataProtectionRestoreOperationFactory
    {
        private readonly Task _release = release
            ?? throw new ArgumentNullException(nameof(release));

        public int AcquireCalls { get; private set; }

        public TaskCompletionSource<bool> AcquireStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<IUserDataProtectionRestoreOperation>
            AcquireAsync(CancellationToken cancellationToken)
        {
            AcquireCalls++;
            AcquireStarted.TrySetResult(true);
            await _release.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            string stagingParent = Path.Combine(
                Path.GetTempPath(),
                "tracefold-operation-" + Guid.NewGuid().ToString("N"));
            return new FakeRestoreOperation(
                stagingParent,
                Guid.NewGuid());
        }
    }

    private sealed class FakeRestoreOperation(
        string stagingParent,
        Guid operationId) : IUserDataProtectionRestoreOperation
    {
        private bool _applied;
        private bool _closed;
        private bool _closeStarted;

        public Guid OperationId { get; } = operationId;

        public string StagingParentDirectory { get; } = stagingParent;

        public string StagingDirectory { get; } =
            Path.Combine(stagingParent, "contents");

        public int BeginApplyCalls { get; private set; }

        public int CloseCalls { get; private set; }

        public bool Closed => _closed;

        public bool Applied => _applied;

        public UserDataProtectionRestoreCleanupFailure? CleanupFailure
        {
            get;
            set;
        }

        public void BeginApply()
        {
            BeginApplyCalls++;
            if (_applied || _closed)
            {
                throw new UserDataBackupException(
                    UserDataProtectionRestoreErrorCode.OperationTicketConsumed,
                    "fixture operation was already consumed");
            }

            _applied = true;
        }

        public UserDataProtectionRestoreCleanupFailure? Close()
        {
            if (_closeStarted)
            {
                return CleanupFailure;
            }

            _closeStarted = true;
            CloseCalls++;
            _closed = true;
            if (CleanupFailure is null && Directory.Exists(StagingDirectory))
            {
                try
                {
                    Directory.Delete(StagingDirectory, recursive: true);
                }
                catch (Exception exception)
                {
                    CleanupFailure =
                        new UserDataProtectionRestoreCleanupFailure(
                            UserDataProtectionRestoreErrorCode
                                .OperationCleanupFailed,
                            "release-operation",
                            exception.Message,
                            exception.GetType().FullName
                            ?? exception.GetType().Name);
                }
            }

            return CleanupFailure;
        }

        public void Dispose() => Close();
    }

    private sealed class FakeCandidateStore
        : IUserDataBackupOriginalCandidateStore
    {
        public UserDataBackupOriginalCandidatePage Page { get; set; } =
            new([], 0, null);

        public UserDataBackupOriginalSelectionResolution Resolution { get; set; } =
            new([], []);

        public UserDataBackupOriginalCandidateRequest? LastSearch { get; private set; }

        public IReadOnlyList<Guid> LastResolveIds { get; private set; } = [];

        public int ResolveCalls { get; private set; }

        public Action? BeforeResolve { get; set; }

        public Task<UserDataBackupOriginalCandidatePage> SearchAsync(
            UserDataBackupOriginalCandidateRequest request,
            CancellationToken cancellationToken)
        {
            LastSearch = request;
            return Task.FromResult(Page);
        }

        public Task<UserDataBackupOriginalSelectionResolution> ResolveAsync(
            IReadOnlyList<Guid> assetIds,
            CancellationToken cancellationToken)
        {
            BeforeResolve?.Invoke();
            ResolveCalls++;
            LastResolveIds = assetIds;
            return Task.FromResult(Resolution);
        }
    }

    private sealed class FakeBackupOperationFactory
        : IUserDataProtectionBackupOperationFactory
    {
        public int AcquireCalls { get; private set; }

        public string? LastDestinationParent { get; private set; }

        public FakeBackupOperation? LastOperation { get; private set; }

        public Exception? AcquireException { get; set; }

        public ValueTask<IUserDataProtectionBackupOperation> AcquireAsync(
            string existingDestinationParent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AcquireCalls++;
            LastDestinationParent = existingDestinationParent;
            if (AcquireException is not null)
            {
                return ValueTask.FromException<
                    IUserDataProtectionBackupOperation>(AcquireException);
            }

            LastOperation = new FakeBackupOperation(
                Path.Combine(
                    existingDestinationParent,
                    ".tracefold-backup-" + Guid.NewGuid().ToString("N")));
            return ValueTask.FromResult<
                IUserDataProtectionBackupOperation>(LastOperation);
        }
    }

    private sealed class FakeBackupOperation(
        string outerRootDirectory)
        : IUserDataProtectionBackupOperation
    {
        private int _closeStarted;

        public Guid OperationId { get; } = Guid.NewGuid();

        public string OuterRootDirectory { get; } = outerRootDirectory;

        public int CloseCalls { get; private set; }

        public bool Closed => _closeStarted != 0;

        public UserDataProtectionBackupCleanupFailure? CleanupFailure
        {
            get;
            set;
        }

        public UserDataProtectionBackupCleanupFailure? Close()
        {
            if (Interlocked.Exchange(ref _closeStarted, 1) != 0)
            {
                return CleanupFailure;
            }

            CloseCalls++;
            return CleanupFailure;
        }

        public void Dispose() => Close();
    }

    private sealed class FakeBackupService : IUserDataBackupService
    {
        public int CreateCalls { get; private set; }

        public int InspectCalls { get; private set; }

        public UserDataBackupInspection Inspection { get; set; } =
            Fixtures.Inspection();

        public UserDataBackupInspection? SubsequentInspection { get; set; }

        public UserDataBackupCreateRequest? LastCreate { get; private set; }

        public Exception? CreateException { get; set; }

        public Action? BeforeCreate { get; set; }

        public Task<UserDataBackupCreationResult> CreateAsync(
            UserDataBackupCreateRequest request,
            CancellationToken cancellationToken)
        {
            CreateCalls++;
            LastCreate = request;
            BeforeCreate?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (CreateException is not null)
            {
                return Task.FromException<UserDataBackupCreationResult>(
                    CreateException);
            }

            var manifest = Fixtures.Manifest();
            return Task.FromResult(new UserDataBackupCreationResult(
                Path.Combine(
                    request.DestinationParentDirectory,
                    request.BackupDirectoryName),
                Path.Combine(
                    request.DestinationParentDirectory,
                    request.BackupDirectoryName,
                    "manifest.json"),
                Path.Combine(
                    request.DestinationParentDirectory,
                    request.BackupDirectoryName,
                    "manifest.sha256"),
                new string('A', 64),
                manifest));
        }

        public Task<UserDataBackupInspection> InspectAsync(
            string backupManifestPath,
            CancellationToken cancellationToken)
        {
            InspectCalls++;
            return Task.FromResult(
                InspectCalls > 1 && SubsequentInspection is not null
                    ? SubsequentInspection
                    : Inspection);
        }
    }

    private sealed class FakeRestoreStager : IUserDataRestoreStager
    {
        public int StageCalls { get; private set; }

        public UserDataRestorePreview Preview { get; set; } = Fixtures.Preview();

        public Exception? StageException { get; set; }

        public Action? BeforeStageFailure { get; set; }

        public bool CreateStageBeforeFailure { get; set; }

        public UserDataRestoreStageRequest? LastStageRequest { get; private set; }

        public Task<UserDataRestorePreview> StageAsync(
            UserDataRestoreStageRequest request,
            CancellationToken cancellationToken)
        {
            StageCalls++;
            LastStageRequest = request;
            Exception? failure = StageException;
            if (failure is not null)
            {
                BeforeStageFailure?.Invoke();
                if (CreateStageBeforeFailure)
                {
                    Directory.CreateDirectory(
                        Path.Combine(
                            request.StagingParentDirectory,
                            request.StagingDirectoryName));
                }

                return Task.FromException<UserDataRestorePreview>(failure);
            }

            string stagingDirectory = Path.GetFullPath(Path.Combine(
                request.StagingParentDirectory,
                request.StagingDirectoryName));
            string stagedDatabaseRelativePath =
                Preview.Manifest.Database.RelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar);
            UserDataRestoreDurableMember[] durableMembers =
                Preview.DurableMembers.Select(member => member with
                {
                    StagedPath = Path.Combine(
                        stagingDirectory,
                        "restore",
                        member.RestoreRelativePath.Replace(
                            '/',
                            Path.DirectorySeparatorChar))
                }).ToArray();
            return Task.FromResult(Preview with
            {
                StagingDirectory = stagingDirectory,
                StagedManifestPath = Path.Combine(
                    stagingDirectory,
                    "backup",
                    "manifest.json"),
                StagedManifestChecksumPath = Path.Combine(
                    stagingDirectory,
                    "backup",
                    "manifest.sha256"),
                StagedDatabasePath = Path.Combine(
                    stagingDirectory,
                    stagedDatabaseRelativePath),
                DurableMembers = durableMembers,
                ManagedSpaceRoot = Path.Combine(stagingDirectory, "restore")
            });
        }
    }

    private sealed class FakeRestorePreparer : IUserDataRestoreNewSpacePreparer
    {
        public int PrepareCalls { get; private set; }

        public int ApplyCalls { get; private set; }

        public UserDataRestoreAppliedNewSpace Applied { get; set; } =
            Fixtures.Applied();

        public Exception? ApplyException { get; set; }

        public Exception? PrepareException { get; set; }

        public Action? BeforePrepareFailure { get; set; }

        public Action? BeforeApplyFailure { get; set; }

        public string OriginalCompleteness { get; set; } =
            UserDataBackupCompleteness.CompletePersistentMetadata;

        public UserDataBackupOriginalIssue[] OriginalIssues { get; set; } = [];

        public UserDataRestorePreparedNewSpace? LastApplied { get; private set; }

        public Task<UserDataRestorePreparedNewSpace> PrepareAsync(
            UserDataRestoreNewSpaceRequest request,
            CancellationToken cancellationToken)
        {
            PrepareCalls++;
            Exception? failure = PrepareException;
            if (failure is not null)
            {
                BeforePrepareFailure?.Invoke();
            }

            return failure is null
                ? Task.FromResult(
                    Fixtures.Prepared(request) with
                    {
                        OriginalCompleteness = OriginalCompleteness,
                        OriginalIssues = OriginalIssues
                    })
                : Task.FromException<UserDataRestorePreparedNewSpace>(
                    failure);
        }

        public Task<UserDataRestoreAppliedNewSpace> ApplyNewAsync(
            UserDataRestorePreparedNewSpace prepared,
            CancellationToken cancellationToken)
        {
            ApplyCalls++;
            LastApplied = prepared;
            Exception? failure = ApplyException;
            if (failure is not null)
            {
                BeforeApplyFailure?.Invoke();
            }

            return failure is null
                ? Task.FromResult(Applied)
                : Task.FromException<UserDataRestoreAppliedNewSpace>(
                    failure);
        }
    }

    private sealed class ReadyAdmissionGate :
        ISoftwareLaunchAdmissionGate
    {
        public int BeginStartupCalls { get; private set; }
        public int ActiveStartupLeases { get; private set; }
        public int ReleasedStartupLeases { get; private set; }
        public int MaintenanceSealCalls { get; private set; }
        public int ReleasedLeases { get; private set; }
        public int ActiveLeases { get; private set; }

        public ISoftwareLaunchStartupAdmissionLease BeginStartup(
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BeginStartupCalls++;
            ActiveStartupLeases++;
            return new StartupLease(this, request, cancellationToken);
        }

        public ISoftwareLaunchAdmissionLease BeginAttempt(
            SoftwareLaunchLedgerIntent intent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AttemptLease(intent, cancellationToken);
        }

        public Task<ISoftwareLaunchMaintenanceLease>
            SealForMaintenanceAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MaintenanceSealCalls++;
            ActiveLeases++;
            return Task.FromResult<ISoftwareLaunchMaintenanceLease>(
                new MaintenanceLease(this));
        }

        public Task<SoftwareLaunchAdmissionSealObservation>
            SealForShutdownAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SoftwareLaunchAdmissionSealObservation(
                    SoftwareLaunchAdmissionState.Ready,
                    new SoftwareLaunchLedgerBlockerProjection(
                        SoftwareLaunchLedgerActivityState.Clear,
                        [])));
        }

        private sealed class AttemptLease(
            SoftwareLaunchLedgerIntent intent,
            CancellationToken cancellationToken)
            : ISoftwareLaunchAdmissionLease
        {
            private readonly CancellationToken _cancellationToken =
                cancellationToken;

            public SoftwareLaunchLedgerIntent Intent { get; } = intent;
            public CancellationToken CancellationToken =>
                _cancellationToken;
            public void EnsureActive() =>
                _cancellationToken.ThrowIfCancellationRequested();
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class StartupLease(
            ReadyAdmissionGate owner,
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken)
            : ISoftwareLaunchStartupAdmissionLease
        {
            private readonly CancellationToken _cancellationToken =
                cancellationToken;
            private int _disposed;

            public SoftwareLaunchAdmissionRequest Request { get; } = request;
            public CancellationToken CancellationToken =>
                _cancellationToken;

            public void EnsureActive()
            {
                _cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(
                    Volatile.Read(ref _disposed) != 0,
                    this);
            }

            public ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    owner.ActiveStartupLeases--;
                    owner.ReleasedStartupLeases++;
                }
                return ValueTask.CompletedTask;
            }
        }

        private sealed class MaintenanceLease(
            ReadyAdmissionGate owner)
            : ISoftwareLaunchMaintenanceLease
        {
            public SoftwareLaunchAdmissionSealObservation Observation
            { get; } = new(
                SoftwareLaunchAdmissionState.Ready,
                new SoftwareLaunchLedgerBlockerProjection(
                    SoftwareLaunchLedgerActivityState.Clear,
                    []));

            public ValueTask DisposeAsync()
            {
                owner.ActiveLeases--;
                owner.ReleasedLeases++;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class RejectingAdmissionGate(
        SoftwareLaunchAdmissionException exception)
        : ISoftwareLaunchAdmissionGate
    {
        public ISoftwareLaunchStartupAdmissionLease BeginStartup(
            SoftwareLaunchAdmissionRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ISoftwareLaunchAdmissionLease BeginAttempt(
            SoftwareLaunchLedgerIntent intent,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ISoftwareLaunchMaintenanceLease>
            SealForMaintenanceAsync(CancellationToken cancellationToken) =>
            Task.FromException<ISoftwareLaunchMaintenanceLease>(exception);

        public Task<SoftwareLaunchAdmissionSealObservation>
            SealForShutdownAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static class Fixtures
    {
        public static readonly Guid BackupId =
            Guid.Parse("66666666-6666-4666-8666-666666666666");

        public static UserDataBackupManifest Manifest() =>
            new(
                UserDataBackupSchema.Name,
                UserDataBackupSchema.Version,
                BackupId,
                UserDataBackupCompleteness.CompletePersistentMetadata,
                OriginalsIncluded: false,
                DateTimeOffset.Parse("2026-10-25T12:00:00Z"),
                "test",
                "test-product",
                "assigned",
                "77777777-7777-4777-8777-777777777777",
                new UserDataBackupDatabaseManifest(
                    SpaceDescriptorContract.DatabaseRelativePath,
                    1,
                    new string('B', 64),
                    ["media_assets"],
                    ["migration"]),
                [
                    new UserDataBackupRootMapping(
                        "library",
                        Path.Combine(Path.GetTempPath(), "tracefold-library"),
                        UserDataBackupRootState.Available,
                        OriginalsIncluded: false)
                ],
                [],
                ["logs"],
                [],
                new UserDataBackupCheckResult("integrity_check", true, "ok"),
                new UserDataBackupCheckResult("foreign_key_check", true, "ok"));

        public static UserDataBackupInspection Inspection()
        {
            UserDataBackupManifest manifest = Manifest();
            return new UserDataBackupInspection(
                "backup",
                "manifest.json",
                "manifest.sha256",
                new string('A', 64),
                manifest,
                "database/space.db",
                manifest.Database,
                []);
        }

        public static UserDataRestorePreview Preview()
        {
            UserDataBackupManifest manifest = Manifest();
            return new UserDataRestorePreview(
                UserDataRestoreStageState.PreviewReady,
                UserDataProtectionSourceContextTestPaths.StagingLeaf,
                "manifest.json",
                "manifest.sha256",
                "database/space.db",
                new string('B', 64),
                1,
                new string('B', 64),
                1,
                manifest,
                [],
                RequiresSanitization: false,
                ApplyBlocked: false,
                SanitizationDetails: "sanitized",
                DurableMembers: [],
                ManagedSpaceRoot: Path.Combine(
                    UserDataProtectionSourceContextTestPaths.StagingLeaf,
                    "restore"),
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
        }

        public static UserDataRestorePreparedNewSpace Prepared(
            UserDataRestoreNewSpaceRequest request) =>
            new(
                UserDataRestoreNewSpaceState.Prepared,
                request.Preview,
                request.DescriptorTemplate,
                request.ParentDirectory,
                request.DirectoryName,
                request.CreationMode,
                request.Preview.StagedDatabasePath,
                request.Preview.StagedDatabaseSha256,
                request.Preview.StagedDatabaseByteLength,
                SourceDescriptor: null,
                UiPreferences: null,
                Originals: [],
                OriginalIssues: [],
                OriginalCompleteness: UserDataBackupCompleteness.CompletePersistentMetadata,
                PriorRoots: [],
                Reconfirmations:
                    request.Preview.Sanitization.RequiresReconfirmation.ToArray());

        public static UserDataRestoreAppliedNewSpace Applied() =>
            new(
                UserDataRestoreNewSpaceState.Applied,
                BackupId,
                new SpaceId(Guid.Parse("88888888-8888-4888-8888-888888888888")),
                Path.Combine(Path.GetTempPath(), "tracefold-restored-space"),
                new string('C', 64),
                "database/space.db",
                new string('D', 64),
                1,
                [],
                new UserDataRestorePathRebaseResult(0, 0, 0, 0),
                SourceDescriptor: null,
                UiPreferences: null,
                Originals: [],
                OriginalIssues: [],
                OriginalCompleteness: UserDataBackupCompleteness.CompletePersistentMetadata,
                Reconfirmations: []);
    }

    private static class UserDataProtectionSourceContextTestPaths
    {
        public static readonly string SourceRoot =
            Path.Combine(Path.GetTempPath(), "tracefold-protection-source");

        public static readonly string SourceDatabase =
            Path.Combine(SourceRoot, "database", "space.db");

        public static readonly string StagingParent =
            Path.Combine(Path.GetTempPath(), "tracefold-protection-staging");

        public static readonly string StagingLeaf =
            Path.Combine(StagingParent, "restore-leaf");

        public static readonly string TargetParent =
            Path.Combine(Path.GetTempPath(), "tracefold-protection-target");

        public static readonly string BackupManifest =
            Path.Combine(Path.GetTempPath(), "tracefold-backup", "manifest.json");
    }
}

