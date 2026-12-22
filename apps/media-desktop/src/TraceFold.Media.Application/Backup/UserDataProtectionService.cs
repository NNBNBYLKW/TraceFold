using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Backup;

public sealed class UserDataProtectionService(
    IUserDataBackupService backupService,
    IUserDataBackupOriginalCandidateStore originalCandidateStore,
    IUserDataRestoreStager restoreStager,
    IUserDataRestoreNewSpacePreparer restorePreparer,
    IUserDataProtectionContextAccessor contextAccessor,
    IUserDataProtectionRestoreOperationFactory restoreOperations,
    IUserDataProtectionBackupOperationFactory backupOperations,
    ISoftwareLaunchAdmissionGate? softwareLaunchAdmission = null)
    : IUserDataProtectionService, IDisposable
{
    private readonly object _operationSync = new();
    private readonly SemaphoreSlim _restoreGate = new(1, 1);
    private readonly IUserDataBackupService _backupService = backupService
        ?? throw new ArgumentNullException(nameof(backupService));
    private readonly IUserDataBackupOriginalCandidateStore _originalCandidateStore =
        originalCandidateStore
        ?? throw new ArgumentNullException(nameof(originalCandidateStore));
    private readonly IUserDataRestoreStager _restoreStager = restoreStager
        ?? throw new ArgumentNullException(nameof(restoreStager));
    private readonly IUserDataRestoreNewSpacePreparer _restorePreparer =
        restorePreparer
        ?? throw new ArgumentNullException(nameof(restorePreparer));
    private readonly IUserDataProtectionContextAccessor _contextAccessor =
        contextAccessor
        ?? throw new ArgumentNullException(nameof(contextAccessor));
    private readonly IUserDataProtectionRestoreOperationFactory _restoreOperations =
        restoreOperations
        ?? throw new ArgumentNullException(nameof(restoreOperations));
    private readonly IUserDataProtectionBackupOperationFactory _backupOperations =
        backupOperations
        ?? throw new ArgumentNullException(nameof(backupOperations));
    private readonly ISoftwareLaunchAdmissionGate? _softwareLaunchAdmission =
        softwareLaunchAdmission;
    private IUserDataProtectionRestoreOperation? _activeOperation;
    private bool _disposed;

    public Task<UserDataBackupOriginalCandidatePage> SearchOriginalCandidatesAsync(
        UserDataBackupOriginalCandidateRequest request,
        CancellationToken cancellationToken)
    {
        ValidateCandidateRequest(request);
        return _originalCandidateStore.SearchAsync(request, cancellationToken);
    }

    public async Task<UserDataBackupCreationResult> CreateBackupAsync(
        UserDataProtectionBackupRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<Guid> selectedAssetIds =
            NormalizeSelectedAssetIds(request.SelectedAssetIds);
        bool includeOriginals = request.Intent switch
        {
            UserDataBackupIntent.MetadataOnly => false,
            UserDataBackupIntent.SelectedOriginals => true,
            _ => throw new UserDataBackupException(
                "backup.intent_invalid",
                "The requested backup intent is unknown.")
        };
        if (!includeOriginals && selectedAssetIds.Count != 0)
        {
            throw new UserDataBackupException(
                "backup.originals_selection_without_intent",
                "Metadata-only backup cannot carry selected asset ids.");
        }

        if (includeOriginals && selectedAssetIds.Count == 0)
        {
            throw new UserDataBackupException(
                "backup.originals_selection_empty",
                "Selected-original backup requires at least one asset id.");
        }

        if (_softwareLaunchAdmission is not { } launchAdmission)
        {
            throw CreateSoftwareLaunchFailure(
                "backup.software_launch_guard_unavailable",
                "The same-Host software launch admission gate is unavailable.",
                primaryFailure: null);
        }

        ISoftwareLaunchMaintenanceLease maintenance;
        try
        {
            maintenance = await launchAdmission
                .SealForMaintenanceAsync(cancellationToken);
        }
        catch (OperationCanceledException exception)
        {
            UserDataProtectionBackupFailure failure =
                CreateBackupFailure(
                    UserDataProtectionBackupErrorCode.Cancelled,
                    "software-launch-admission",
                    exception.Message,
                    operation: null,
                    exception,
                    operationReleased: null,
                    cleanupFailure: null,
                    createdBackup: null);
            UserDataProtectionBackupCancellation.AttachFailure(
                exception,
                failure);
            throw;
        }
        catch (SoftwareLaunchAdmissionException error)
        {
            throw CreateSoftwareLaunchFailure(
                error.Code
                    == SoftwareLaunchAdmissionErrorCode.LedgerBlocked
                    ? "backup.software_launch_active"
                    : "backup.software_launch_unknown",
                error.Code
                    == SoftwareLaunchAdmissionErrorCode.LedgerBlocked
                    ? "A nonterminal software launch must finish or be"
                        + " resolved before backup."
                    : "Software launch admission could not be sealed with"
                        + " a complete empty ledger.",
                error);
        }
        if (!maintenance.Observation.IsReady)
        {
            await maintenance.DisposeAsync();
            throw CreateSoftwareLaunchFailure(
                "backup.software_launch_unknown",
                "Software launch admission did not return a ready"
                + " maintenance observation.",
                primaryFailure: null);
        }

        bool releaseMaintenance = true;
        try
        {
            return await CreateBackupCoreAsync(
                request,
                selectedAssetIds,
                includeOriginals,
                cancellationToken);
        }
        catch (OperationCanceledException exception)
        {
            if (UserDataProtectionBackupCancellation.TryGetFailure(
                    exception,
                    out UserDataProtectionBackupFailure? failure)
                && failure is not null
                && failure.CleanupFailure is not null)
            {
                releaseMaintenance = false;
            }
            throw;
        }
        catch (UserDataProtectionBackupException exception)
        {
            if (exception.Failure.CleanupFailure is not null)
            {
                releaseMaintenance = false;
            }
            throw;
        }
        finally
        {
            if (releaseMaintenance)
            {
                await maintenance.DisposeAsync();
            }
        }
    }

    private async Task<UserDataBackupCreationResult>
        CreateBackupCoreAsync(
            UserDataProtectionBackupRequest request,
            IReadOnlyList<Guid> selectedAssetIds,
            bool includeOriginals,
            CancellationToken cancellationToken)
    {
        IReadOnlyList<UserDataBackupOriginalSelection> selections = [];
        if (includeOriginals)
        {
            UserDataBackupOriginalSelectionResolution resolution =
                await _originalCandidateStore.ResolveAsync(
                    selectedAssetIds,
                    cancellationToken);
            if (resolution.MissingAssetIds.Count != 0)
            {
                throw new UserDataBackupException(
                    "backup.original_candidate_missing",
                    "One or more selected library assets no longer exist.");
            }

            selections = resolution.Selections;
        }

        UserDataProtectionSourceContext context =
            _contextAccessor.GetRequiredContext()
            ?? throw new UserDataBackupException(
                "backup.current_context_missing",
                "The current space context is unavailable.");
        string selectedParent =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                request.DestinationParentDirectory,
                nameof(request.DestinationParentDirectory));
        _ = UserDataBackupOwnedPathPolicy.RequireDirectChild(
            selectedParent,
            request.BackupDirectoryName,
            nameof(request.BackupDirectoryName));

        IUserDataProtectionBackupOperation? operation = null;
        string phase = "operation-create";
        UserDataBackupCreationResult result;
        try
        {
            operation = await _backupOperations.AcquireAsync(
                selectedParent,
                cancellationToken);
            if (operation is null)
            {
                throw new UserDataProtectionBackupException(
                    new UserDataProtectionBackupFailure(
                        UserDataProtectionBackupErrorCode
                            .OperationSessionUnavailable,
                        phase,
                        "The live operation source returned no backup ticket.",
                        OperationId: null,
                        OuterRootDirectory: null,
                        ReservationCommitted: null,
                        PromotionCommitted: null,
                        OperationReleased: null,
                        KnownOwnedPaths: [],
                        PrimaryFailure: null));
            }

            string outerRoot = RequireOwnedBackupOuter(
                selectedParent,
                operation);
            phase = "backup-create";
            result = await _backupService.CreateAsync(
                new UserDataBackupCreateRequest(
                    context.SourceDatabasePath,
                    context.SourceDataRoot,
                    outerRoot,
                    request.BackupDirectoryName,
                    context.SourceSpaceState,
                    context.SourceSpaceId,
                    context.ProductVersion,
                    AdditionalRoots: [],
                    IncludeOriginals: includeOriginals,
                    OriginalSelections: selections),
                cancellationToken);
        }
        catch (OperationCanceledException exception)
        {
            UserDataProtectionBackupCleanupFailure? cleanup =
                CloseBackupOperation(operation);
            UserDataProtectionBackupFailure failure =
                CreateBackupFailure(
                    UserDataProtectionBackupErrorCode.Cancelled,
                    phase,
                    exception.Message,
                    operation,
                    exception,
                    operationReleased:
                        operation is not null && cleanup is null
                            ? true
                            : null,
                    cleanup,
                    createdBackup: null);
            UserDataProtectionBackupCancellation.AttachFailure(
                exception,
                failure);
            throw;
        }
        catch (UserDataProtectionBackupException exception)
        {
            UserDataProtectionBackupCleanupFailure? cleanup =
                CloseBackupOperation(operation);
            if (cleanup is null)
            {
                throw;
            }

            SpacesFailureFacts? cleanupFacts =
                cleanup.PrimaryFailure is not null
                && SpacesFailureFacts.TryRead(
                    cleanup.PrimaryFailure,
                    out SpacesFailureFacts? knownCleanupFacts)
                    ? knownCleanupFacts
                    : null;
            UserDataProtectionBackupFailure failure =
                exception.Failure with
                {
                    OperationReleased = null,
                    KnownOwnedPaths = MergeKnownOwnedPaths(
                        exception.Failure.KnownOwnedPaths,
                        KnownBackupOwnedPaths(
                            operation,
                            createdBackup: null)),
                    CleanupFailure = exception.Failure.CleanupFailure
                        ?? cleanup,
                    SpacesFailureFacts =
                        exception.Failure.SpacesFailureFacts
                        ?? cleanupFacts
                };
            throw new UserDataProtectionBackupException(
                failure,
                exception);
        }
        catch (Exception exception)
        {
            UserDataProtectionBackupCleanupFailure? cleanup =
                CloseBackupOperation(operation);
            string code = exception switch
            {
                UserDataProtectionBackupException backupOperation =>
                    backupOperation.Failure.Code,
                UserDataBackupException backupFailure => backupFailure.Code,
                _ => UserDataProtectionBackupErrorCode.WorkflowUnhandled
            };
            UserDataProtectionBackupFailure failure =
                CreateBackupFailure(
                    code,
                    phase,
                    exception.Message,
                    operation,
                    exception,
                    operationReleased:
                        operation is not null && cleanup is null
                            ? true
                            : null,
                    cleanup,
                    createdBackup: null);
            throw new UserDataProtectionBackupException(
                failure,
                exception);
        }

        UserDataProtectionBackupCleanupFailure? releaseFailure =
            CloseBackupOperation(operation);
        if (releaseFailure is not null)
        {
            UserDataProtectionBackupFailure failure =
                CreateBackupFailure(
                    UserDataProtectionBackupErrorCode.OperationReleaseFailed,
                    "operation-release",
                    releaseFailure.Message,
                    operation,
                    releaseFailure.PrimaryFailure,
                    operationReleased: null,
                    releaseFailure,
                    result);
            throw new UserDataProtectionBackupException(
                failure,
                releaseFailure.PrimaryFailure);
        }

        return result;
    }

    public Task<UserDataBackupInspection> InspectBackupAsync(
        string backupManifestPath,
        CancellationToken cancellationToken) =>
        _backupService.InspectAsync(backupManifestPath, cancellationToken);

    public async Task<UserDataProtectionRestoreReview>
        PrepareRestoreToNewSpaceAsync(
        UserDataProtectionRestorePreviewRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _restoreGate.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            UserDataProtectionRestoreCleanupFailure? previousCleanup =
                CloseActiveOperation();
            if (previousCleanup is not null)
            {
                throw new UserDataProtectionRestoreException(
                    new UserDataProtectionRestoreFailure(
                        UserDataProtectionRestoreErrorCode.OperationCleanupFailed,
                        previousCleanup.Phase,
                        previousCleanup.Message,
                        BackupId: null,
                        StagingDirectory: null,
                        RegistrationState: null,
                        SpaceId: null,
                        KnownOwnedPaths: [],
                        Preview: null,
                        CleanupFailure: previousCleanup),
                    new IOException(previousCleanup.Message));
            }

            UserDataBackupInspection? inspection = null;
            UserDataRestorePreview? preview = null;
            UserDataRestorePreparedNewSpace? prepared = null;
            IUserDataProtectionRestoreOperation? operation = null;
            UserDataProtectionSourceContext? context = null;
            string? stagingDirectory = null;
            string phase = "context";
            Guid? backupId = null;
            try
            {
                context = _contextAccessor.GetRequiredContext()
                    ?? throw new UserDataBackupException(
                        "restore.current_context_missing",
                        "The current space context is unavailable.");

                phase = "operation-session";
                operation = await _restoreOperations.AcquireAsync(
                    cancellationToken)
                    ?? throw new UserDataBackupException(
                        UserDataProtectionRestoreErrorCode.OperationSessionUnavailable,
                        "The live operation source returned no restore ticket.");
                SetActiveOperation(operation);

                phase = "inspect";
                inspection = await _backupService.InspectAsync(
                    request.BackupManifestPath,
                    cancellationToken);
                backupId = inspection.Manifest.BackupId;
                stagingDirectory = operation.StagingDirectory;

                phase = "stage";
                string stagingDirectoryName = Path.GetFileName(
                    operation.StagingDirectory);
                if (string.IsNullOrWhiteSpace(stagingDirectoryName))
                {
                    throw new UserDataBackupException(
                        UserDataProtectionRestoreErrorCode.OperationSessionUnavailable,
                        "The live operation did not provide an owned staging child.");
                }

                preview = await _restoreStager.StageAsync(
                    new UserDataRestoreStageRequest(
                        request.BackupManifestPath,
                        operation.StagingParentDirectory,
                        stagingDirectoryName),
                    cancellationToken);
                RequireOperationStageMatches(
                    operation,
                    preview);
                RequirePreviewMatchesInspection(preview, inspection);

                phase = "prepare";
                var descriptorTemplate = new SpaceDescriptor(
                    new SpaceId(Guid.NewGuid()),
                    request.NewSpaceDisplayName);
                prepared = await _restorePreparer.PrepareAsync(
                    new UserDataRestoreNewSpaceRequest(
                        preview,
                        descriptorTemplate,
                        request.TargetParentDirectory,
                        request.TargetDirectoryName,
                        request.CreationMode),
                    cancellationToken);
                RequirePreparedTargetMatchesRequest(
                    prepared,
                    preview,
                    request);

                phase = "review";
                UserDataProtectionRestoreReview review = CreateReview(
                    inspection,
                    preview,
                    prepared,
                    context,
                    operation);
                return review;
            }
            catch (OperationCanceledException exception)
            {
                UserDataProtectionRestoreFailure failure =
                    CreateCancellationFailure(
                        exception,
                        phase,
                        backupId,
                        stagingDirectory,
                        preview,
                        review: null);
                UserDataProtectionRestoreCleanupFailure? cleanup =
                    CloseOperation(operation);
                UserDataProtectionRestoreCancellation.AttachFailure(
                    exception,
                    WithCleanupFailure(failure, cleanup));
                throw;
            }
            catch (Exception exception)
            {
                UserDataProtectionRestoreFailure failure =
                    CreateRestoreFailure(
                        exception,
                        phase,
                        backupId,
                        stagingDirectory,
                        preview,
                        review: null);
                UserDataProtectionRestoreCleanupFailure? cleanup =
                    CloseOperation(operation);
                throw new UserDataProtectionRestoreException(
                    WithCleanupFailure(failure, cleanup),
                    exception);
            }
        }
        finally
        {
            _restoreGate.Release();
        }
    }

    public async Task<UserDataProtectionRestoreResult>
        ApplyReviewedRestoreToNewSpaceAsync(
        UserDataProtectionRestoreReview review,
        UserDataProtectionRestoreConfirmation confirmation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(confirmation);
        await _restoreGate.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            string phase = "confirmation";
            UserDataRestoreAppliedNewSpace? applied = null;
            try
            {
                RequireActiveOperation(review);
                RequireConfirmation(review, confirmation);
                review.Operation.BeginApply();
                UserDataProtectionSourceContext currentContext =
                    _contextAccessor.GetRequiredContext()
                    ?? throw new UserDataBackupException(
                        "restore.current_context_missing",
                        "The current space context is unavailable.");

                phase = "context-recheck";
                if (!SourceContextMatches(
                        review.SourceContext,
                        currentContext))
                {
                    throw new UserDataBackupException(
                        UserDataProtectionRestoreErrorCode.CurrentContextChanged,
                        "The current source context changed after the restore preview.");
                }

                phase = "source-recheck";
                UserDataBackupInspection currentInspection =
                    await _backupService.InspectAsync(
                        review.Inspection.ManifestPath,
                        cancellationToken);
                RequireInspectionMatchesReview(currentInspection, review);

                phase = "review-recheck";
                RequireReviewFingerprint(review);

                phase = "apply";
                applied = await _restorePreparer.ApplyNewAsync(
                    review.Prepared,
                    cancellationToken);
                if (!StringComparer.Ordinal.Equals(
                        applied.State,
                        UserDataRestoreNewSpaceState.Applied)
                    || !applied.SpaceId.IsAssigned
                    || string.IsNullOrWhiteSpace(applied.DataRoot))
                {
                    throw new UserDataBackupException(
                        UserDataProtectionRestoreErrorCode.AppliedStateInvalid,
                        "The new-space preparer did not return an applied identity.");
                }

                var result = new UserDataProtectionRestoreResult(
                    review,
                    review.Inspection,
                    review.Preview,
                    applied,
                    CreateWarnings(
                        review.Preview.Manifest.Completeness,
                        applied.OriginalIssues,
                        applied.Reconfirmations));

                phase = "operation-cleanup";
                UserDataProtectionRestoreCleanupFailure? cleanup =
                    CloseOperation(review.Operation);
                if (cleanup is not null)
                {
                    UserDataProtectionRestoreFailure cleanupFailure =
                        CreateOperationCleanupFailure(
                            cleanup,
                            review.Inspection.Manifest.BackupId,
                            review.Preview.StagingDirectory,
                            review.Preview,
                            review,
                            applied);
                    throw new UserDataProtectionRestoreException(
                        cleanupFailure,
                        new IOException(cleanup.Message));
                }

                return result;
            }
            catch (OperationCanceledException exception)
            {
                UserDataProtectionRestoreFailure failure =
                    CreateCancellationFailure(
                        exception,
                        phase,
                        review.Inspection.Manifest.BackupId,
                        review.Preview.StagingDirectory,
                        review.Preview,
                        review,
                        applied);
                UserDataProtectionRestoreCleanupFailure? cleanup =
                    CloseOperation(review.Operation);
                UserDataProtectionRestoreCancellation.AttachFailure(
                    exception,
                    WithCleanupFailure(failure, cleanup));
                throw;
            }
            catch (UserDataProtectionRestoreException)
            {
                throw;
            }
            catch (Exception exception)
            {
                UserDataProtectionRestoreFailure failure =
                    CreateRestoreFailure(
                        exception,
                        phase,
                        review.Inspection.Manifest.BackupId,
                        review.Preview.StagingDirectory,
                        review.Preview,
                        review,
                        applied);
                UserDataProtectionRestoreCleanupFailure? cleanup =
                    CloseOperation(review.Operation);
                throw new UserDataProtectionRestoreException(
                    WithCleanupFailure(failure, cleanup),
                    exception);
            }
        }
        finally
        {
            _restoreGate.Release();
        }
    }

    public async Task<UserDataProtectionRestoreCleanupFailure?>
        CancelRestoreToNewSpaceAsync(
            UserDataProtectionRestoreReview review,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        await _restoreGate.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            return CloseOperation(review.Operation);
        }
        finally
        {
            _restoreGate.Release();
        }
    }

    public void Dispose()
    {
        lock (_operationSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        UserDataProtectionRestoreCleanupFailure? cleanup =
            CloseActiveOperation();
        _restoreGate.Dispose();
        if (cleanup is not null)
        {
            throw new InvalidOperationException(
                $"{cleanup.Code}:{cleanup.Phase}:{cleanup.Message}");
        }
    }

    private void ThrowIfDisposed()
    {
        lock (_operationSync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(
                    nameof(UserDataProtectionService));
            }
        }
    }

    private static string RequireOwnedBackupOuter(
        string selectedParent,
        IUserDataProtectionBackupOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        string parent =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                selectedParent,
                nameof(selectedParent));
        string outerRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                operation.OuterRootDirectory,
                nameof(IUserDataProtectionBackupOperation
                    .OuterRootDirectory));
        bool hasPhysicalEvidence =
            operation.SelectedParentDirectory is not null
            || operation.SelectedParentIdentity is not null
            || operation.OuterRootIdentity is not null;
        if (hasPhysicalEvidence)
        {
            if (operation.SelectedParentDirectory is not { } admittedParent
                || operation.SelectedParentIdentity
                    is not { } selectedParentIdentity
                || operation.OuterRootIdentity is not { } outerRootIdentity
                || !selectedParentIdentity.AncestryVerified
                || !outerRootIdentity.AncestryVerified
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    parent,
                    UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                        admittedParent,
                        nameof(operation.SelectedParentDirectory)))
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    outerRoot,
                    UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                        outerRootIdentity.CanonicalPath,
                        nameof(operation.OuterRootIdentity)))
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetDirectoryName(outerRoot),
                    UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                        selectedParentIdentity.CanonicalPath,
                        nameof(operation.SelectedParentIdentity)))
                || !outerRootIdentity.AncestorIdentities.Contains(
                    selectedParentIdentity.Identity))
            {
                throw OutsideSelectedParent();
            }
        }
        else if (!StringComparer.OrdinalIgnoreCase.Equals(
                     Path.GetDirectoryName(outerRoot),
                     parent))
        {
            throw OutsideSelectedParent();
        }

        return outerRoot;

        static UserDataBackupException OutsideSelectedParent() =>
            new(
                "backup.operation_root_outside_parent",
                "The live operation returned a backup root outside the selected parent.");
    }

    private static UserDataProtectionBackupCleanupFailure?
        CloseBackupOperation(
            IUserDataProtectionBackupOperation? operation)
    {
        if (operation is null)
        {
            return null;
        }

        try
        {
            return operation.Close();
        }
        catch (Exception exception)
        {
            return new UserDataProtectionBackupCleanupFailure(
                UserDataProtectionBackupErrorCode.OperationReleaseFailed,
                "operation-release",
                exception.Message,
                exception.GetType().FullName
                    ?? exception.GetType().Name,
                exception);
        }
    }

    private static UserDataProtectionBackupException
        CreateSoftwareLaunchFailure(
            string code,
            string message,
            Exception? primaryFailure) =>
        new(
            new UserDataProtectionBackupFailure(
                code,
                "software-launch-admission",
                message,
                OperationId: null,
                OuterRootDirectory: null,
                ReservationCommitted: null,
                PromotionCommitted: null,
                OperationReleased: null,
                KnownOwnedPaths: [],
                PrimaryFailure: primaryFailure),
            primaryFailure);

    private static UserDataProtectionBackupFailure CreateBackupFailure(
        string code,
        string phase,
        string message,
        IUserDataProtectionBackupOperation? operation,
        Exception? primaryFailure,
        bool? operationReleased,
        UserDataProtectionBackupCleanupFailure? cleanupFailure,
        UserDataBackupCreationResult? createdBackup)
    {
        UserDataBackupWriteFailure? writeFailure = null;
        if (primaryFailure is not null
            && UserDataBackupWriteFailureData.TryGet(
                primaryFailure,
                out UserDataBackupWriteFailure? knownWriteFailure))
        {
            writeFailure = knownWriteFailure;
        }

        SpacesFailureFacts? failureFacts = null;
        if (primaryFailure is not null
            && SpacesFailureFacts.TryRead(
                primaryFailure,
                out SpacesFailureFacts? knownFacts))
        {
            failureFacts = knownFacts;
        }
        else if (cleanupFailure?.PrimaryFailure is not null
                 && SpacesFailureFacts.TryRead(
                     cleanupFailure.PrimaryFailure,
                     out knownFacts))
        {
            failureFacts = knownFacts;
        }

        return new UserDataProtectionBackupFailure(
            Code: code,
            Phase: writeFailure?.Phase ?? phase,
            Message: message,
            OperationId: operation?.OperationId,
            OuterRootDirectory: writeFailure?.OuterRootDirectory
                ?? operation?.OuterRootDirectory,
            ReservationCommitted: null,
            PromotionCommitted: null,
            OperationReleased: operationReleased,
            KnownOwnedPaths: KnownBackupOwnedPaths(
                operation,
                createdBackup,
                writeFailure),
            PrimaryFailure: primaryFailure,
            CreatedBackup: createdBackup,
            WriteFailure: writeFailure,
            CleanupFailure: cleanupFailure,
            SpacesFailureFacts: failureFacts);
    }

    private static string[] KnownBackupOwnedPaths(
        IUserDataProtectionBackupOperation? operation,
        UserDataBackupCreationResult? createdBackup,
        UserDataBackupWriteFailure? writeFailure = null)
    {
        var paths = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(operation?.OuterRootDirectory))
        {
            paths.Add(operation.OuterRootDirectory);
        }

        if (!string.IsNullOrWhiteSpace(createdBackup?.BackupDirectory))
        {
            paths.Add(createdBackup.BackupDirectory);
        }

        if (writeFailure?.StagingDirectoryCreated == true
            && !string.IsNullOrWhiteSpace(writeFailure.StagingDirectory))
        {
            paths.Add(writeFailure.StagingDirectory);
        }

        if (writeFailure?.FinalPublished == true
            && !string.IsNullOrWhiteSpace(writeFailure.FinalDirectory))
        {
            paths.Add(writeFailure.FinalDirectory);
        }

        return paths.ToArray();
    }

    private void SetActiveOperation(
        IUserDataProtectionRestoreOperation operation)
    {
        lock (_operationSync)
        {
            if (_activeOperation is not null)
            {
                throw new UserDataBackupException(
                    UserDataProtectionRestoreErrorCode.OperationTicketConsumed,
                    "A restore operation is already active.");
            }

            _activeOperation = operation;
        }
    }

    private void RequireActiveOperation(
        UserDataProtectionRestoreReview review)
    {
        lock (_operationSync)
        {
            if (!ReferenceEquals(
                    _activeOperation,
                    review.Operation))
            {
                throw new UserDataBackupException(
                    UserDataProtectionRestoreErrorCode.OperationTicketConsumed,
                    "The reviewed restore operation is no longer active.");
            }
        }
    }

    private UserDataProtectionRestoreCleanupFailure?
        CloseActiveOperation()
    {
        IUserDataProtectionRestoreOperation? operation;
        lock (_operationSync)
        {
            operation = _activeOperation;
            _activeOperation = null;
        }

        return CloseOperation(operation);
    }

    private UserDataProtectionRestoreCleanupFailure? CloseOperation(
        IUserDataProtectionRestoreOperation? operation)
    {
        if (operation is null)
        {
            return null;
        }

        lock (_operationSync)
        {
            if (ReferenceEquals(_activeOperation, operation))
            {
                _activeOperation = null;
            }
        }

        try
        {
            return operation.Close();
        }
        catch (Exception exception)
        {
            return new UserDataProtectionRestoreCleanupFailure(
                UserDataProtectionRestoreErrorCode.OperationCleanupFailed,
                "release-operation",
                exception.Message,
                exception.GetType().FullName ?? exception.GetType().Name);
        }
    }

    private static void RequireOperationStageMatches(
        IUserDataProtectionRestoreOperation operation,
        UserDataRestorePreview preview)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(operation.StagingParentDirectory),
                Path.GetFullPath(
                    Path.GetDirectoryName(preview.StagingDirectory)
                    ?? string.Empty))
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(operation.StagingDirectory),
                Path.GetFullPath(preview.StagingDirectory)))
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.OperationSessionUnavailable,
                "Restore staging did not remain inside the live operation ticket.");
        }
    }

    private static UserDataProtectionRestoreFailure WithCleanupFailure(
        UserDataProtectionRestoreFailure failure,
        UserDataProtectionRestoreCleanupFailure? cleanup)
    {
        if (cleanup is null)
        {
            return failure;
        }

        if (failure.CleanupFailure is null)
        {
            return failure with { CleanupFailure = cleanup };
        }

        return failure with
        {
            CleanupFailure = failure.CleanupFailure with
            {
                Message =
                    failure.CleanupFailure.Message
                    + " | "
                    + cleanup.Message
            }
        };
    }

    private static UserDataProtectionRestoreFailure
        CreateOperationCleanupFailure(
            UserDataProtectionRestoreCleanupFailure cleanup,
            Guid backupId,
            string stagingDirectory,
            UserDataRestorePreview preview,
            UserDataProtectionRestoreReview review,
            UserDataRestoreAppliedNewSpace applied) =>
        new(
            UserDataProtectionRestoreErrorCode.OperationCleanupFailed,
            cleanup.Phase,
            cleanup.Message,
            backupId,
            stagingDirectory,
            RegistrationState: "committed",
            SpaceId: applied.SpaceId,
            KnownOwnedPaths: KnownOwnedPaths(
                [stagingDirectory],
                stagingDirectory,
                stagingRequired: true),
            Preview: preview,
            Review: review,
            Applied: applied,
            CleanupFailure: cleanup);

    private static void ValidateCandidateRequest(
        UserDataBackupOriginalCandidateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Offset < 0
            || request.PageSize is < 1
                or > UserDataBackupOriginalCandidateLimits.MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Candidate pagination is outside the supported range.");
        }

        if (!Enum.IsDefined(request.Media)
            || request.SearchText is { Length: >
                UserDataBackupOriginalCandidateLimits.MaximumSearchLength })
        {
            throw new ArgumentException(
                "The original candidate filter is invalid.",
                nameof(request));
        }
    }

    private static IReadOnlyList<Guid> NormalizeSelectedAssetIds(
        IReadOnlyList<Guid>? assetIds)
    {
        if (assetIds is null || assetIds.Count == 0)
        {
            return [];
        }

        if (assetIds.Count > UserDataBackupOriginalCandidateLimits.MaximumSelectedAssets)
        {
            throw new UserDataBackupException(
                "backup.originals_selection_too_large",
                "Too many library assets were selected.");
        }

        var result = new Guid[assetIds.Count];
        var seen = new HashSet<Guid>();
        for (int index = 0; index < assetIds.Count; index++)
        {
            Guid id = assetIds[index];
            if (id == Guid.Empty)
            {
                throw new UserDataBackupException(
                    "backup.originals_selection_invalid",
                    "A selected asset id is empty.");
            }

            if (!seen.Add(id))
            {
                throw new UserDataBackupException(
                    "backup.originals_selection_duplicate",
                    "A selected asset id is duplicated.");
            }

            result[index] = id;
        }

        return result;
    }

    private static void RequireConfirmation(
        UserDataProtectionRestoreReview review,
        UserDataProtectionRestoreConfirmation confirmation)
    {
        if (!confirmation.ConfirmRestore)
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.ConfirmationRequired,
                "The user must explicitly confirm this restore preview and target.");
        }

        if (!StringComparer.Ordinal.Equals(
                review.ReviewId,
                confirmation.ReviewId)
            || !StringComparer.Ordinal.Equals(
                review.ReviewFingerprint,
                confirmation.ReviewFingerprint))
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.ReviewIdentityMismatch,
                "The restore confirmation does not identify the reviewed preview.");
        }

        if (!TargetMatches(review.Target, confirmation.Target))
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.TargetConfirmationMismatch,
                "The restore target differs from the reviewed target. Prepare and review the new target.");
        }
    }

    private static void RequirePreviewMatchesInspection(
        UserDataRestorePreview preview,
        UserDataBackupInspection inspection)
    {
        if (!StringComparer.Ordinal.Equals(
                preview.State,
                UserDataRestoreStageState.PreviewReady)
            || preview.Manifest.BackupId != inspection.Manifest.BackupId
            || !StringComparer.Ordinal.Equals(
                ManifestBindingSha256(preview.Manifest),
                ManifestBindingSha256(inspection.Manifest)))
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.ReviewedSourceChanged,
                "The staged restore preview does not identify the inspected backup.");
        }
    }

    private static void RequirePreparedTargetMatchesRequest(
        UserDataRestorePreparedNewSpace prepared,
        UserDataRestorePreview preview,
        UserDataProtectionRestorePreviewRequest request)
    {
        string parent = UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
            request.TargetParentDirectory,
            nameof(request.TargetParentDirectory));
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                parent,
                prepared.ParentDirectory)
            || !StringComparer.Ordinal.Equals(
                request.TargetDirectoryName,
                prepared.DirectoryName)
            || !StringComparer.Ordinal.Equals(
                request.NewSpaceDisplayName,
                prepared.DescriptorTemplate.DisplayName)
            || request.CreationMode != prepared.CreationMode
            || !StringComparer.Ordinal.Equals(
                prepared.Preview.StagingDirectory,
                preview.StagingDirectory)
            || !StringComparer.Ordinal.Equals(
                prepared.StagedDatabasePath,
                preview.StagedDatabasePath)
            || !StringComparer.Ordinal.Equals(
                prepared.StagedDatabaseSha256,
                preview.StagedDatabaseSha256.ToUpperInvariant())
            || prepared.StagedDatabaseByteLength
                != preview.StagedDatabaseByteLength)
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.TargetConfirmationMismatch,
                "The prepared restore plan does not match the reviewed target.");
        }
    }

    private static void RequireInspectionMatchesReview(
        UserDataBackupInspection current,
        UserDataProtectionRestoreReview review)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(current.BackupDirectory),
                Path.GetFullPath(review.Inspection.BackupDirectory))
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(current.ManifestPath),
                Path.GetFullPath(review.Inspection.ManifestPath))
            || !StringComparer.OrdinalIgnoreCase.Equals(
                current.ManifestSha256,
                review.Inspection.ManifestSha256)
            || current.Manifest.BackupId != review.Preview.Manifest.BackupId
            || !StringComparer.Ordinal.Equals(
                ManifestBindingSha256(current.Manifest),
                ManifestBindingSha256(review.Preview.Manifest)))
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.ReviewedSourceChanged,
                "The reviewed backup source changed. Prepare and review it again.");
        }
    }

    private static void RequireReviewFingerprint(
        UserDataProtectionRestoreReview review)
    {
        string actual = ReviewFingerprint(
            review.Inspection,
            review.Prepared,
            review.SourceContext,
            review.Target);
        if (!StringComparer.Ordinal.Equals(
                actual,
                review.ReviewFingerprint))
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.ReviewIdentityMismatch,
                "The reviewed preview or prepared stage changed after review.");
        }
    }

    private static UserDataProtectionRestoreReview CreateReview(
        UserDataBackupInspection inspection,
        UserDataRestorePreview preview,
        UserDataRestorePreparedNewSpace prepared,
        UserDataProtectionSourceContext context,
        IUserDataProtectionRestoreOperation operation)
    {
        var target = new UserDataProtectionRestoreTarget(
            prepared.ParentDirectory,
            prepared.DirectoryName,
            prepared.DescriptorTemplate.DisplayName,
            prepared.CreationMode);
        var source = new UserDataProtectionRestoreSourceIdentity(
            context.SourceDataRoot,
            context.SourceDatabasePath,
            context.SourceSpaceState,
            context.SourceSpaceId,
            context.ProductVersion,
            ComputeFingerprint(
                "source-v1",
                context.SourceDataRoot,
                context.SourceDatabasePath,
                context.SourceSpaceState.ToString(),
                context.SourceSpaceId,
                context.ProductVersion));
        var stage = new UserDataProtectionRestoreStageIdentity(
            inspection.Manifest.BackupId,
            inspection.ManifestSha256,
            ManifestBindingSha256(inspection.Manifest),
            preview.StagingDirectory,
            preview.StagedDatabaseSha256,
            preview.StagedDatabaseByteLength,
            preview.SanitizationState,
            preview.RequiresReconfirmation,
            StageBindingSha256(preview));
        string fingerprint = ReviewFingerprint(
            inspection,
            prepared,
            context,
            target);
        return new UserDataProtectionRestoreReview(
            Guid.NewGuid().ToString("N"),
            fingerprint,
            inspection,
            prepared,
            context,
            source,
            stage,
            target,
            CreateWarnings(
                prepared.Preview.Manifest.Completeness,
                prepared.OriginalIssues,
                prepared.Reconfirmations),
            operation);
    }

    private static string ReviewFingerprint(
        UserDataBackupInspection inspection,
        UserDataRestorePreparedNewSpace prepared,
        UserDataProtectionSourceContext context,
        UserDataProtectionRestoreTarget target) =>
        ComputeFingerprint(
            "restore-review-v1",
            inspection.ManifestSha256,
            ManifestBindingSha256(prepared.Preview.Manifest),
            StageBindingSha256(prepared.Preview),
            context.SourceDataRoot,
            context.SourceDatabasePath,
            context.SourceSpaceState.ToString(),
            context.SourceSpaceId,
            context.ProductVersion,
            target.ParentDirectory,
            target.DirectoryName,
            target.NewSpaceDisplayName,
            target.CreationMode.ToString(),
            prepared.OriginalCompleteness,
            string.Join(
                "\u001f",
                prepared.OriginalIssues.Select(issue =>
                    $"{issue.RootKey}\u001e{issue.RelativePath}\u001e"
                    + $"{issue.Code}\u001e{issue.Details}")),
            string.Join(
                "\u001f",
                prepared.Reconfirmations.Select(record =>
                    $"{record.Kind}\u001e{record.EntityId:D}\u001e"
                    + $"{record.PriorState}\u001e{record.PriorErrorCode}\u001e"
                    + record.PriorRecoveryBlockedFromStage)),
            prepared.SourceDescriptor?.StagedPath,
            prepared.SourceDescriptor?.Sha256,
            prepared.UiPreferences?.SourcePath,
            prepared.UiPreferences?.Sha256,
            string.Join(
                "\u001f",
                prepared.Originals.Select(original =>
                    $"{original.RootKey}\u001e{original.RelativePath}\u001e"
                    + $"{original.TargetRelativePath}\u001e"
                    + $"{original.Sha256}\u001e{original.ByteLength}")),
            string.Join(
                "\u001f",
                prepared.PriorRoots.Select(root =>
                    $"{root.Role}\u001e{root.PriorPath}")));

    private static string StageBindingSha256(UserDataRestorePreview preview) =>
        ComputeFingerprint(
            "restore-stage-v1",
            preview.StagingDirectory,
            preview.StagedManifestPath,
            preview.StagedManifestChecksumPath,
            preview.StagedDatabasePath,
            preview.SourceDatabaseSha256,
            preview.SourceDatabaseByteLength.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            preview.StagedDatabaseSha256,
            preview.StagedDatabaseByteLength.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            preview.ManagedSpaceRoot,
            preview.SanitizationState,
            preview.RequiresReconfirmation.ToString(),
            string.Join(
                "\u001f",
                preview.DurableMembers.Select(member =>
                    $"{member.Role}\u001e{member.RestoreRelativePath}\u001e"
                    + $"{member.Sha256}\u001e{member.ByteLength}")),
            string.Join(
                "\u001f",
                preview.Sanitization.RequiresReconfirmation.Select(record =>
                    $"{record.Kind}\u001e{record.EntityId:D}\u001e"
                    + $"{record.PriorState}\u001e{record.PriorErrorCode}\u001e"
                    + record.PriorRecoveryBlockedFromStage)));

    private static string ManifestBindingSha256(
        UserDataBackupManifest manifest) =>
        Convert.ToHexString(
            SHA256.HashData(
                UserDataBackupManifestJson.Serialize(manifest)));

    private static string ComputeFingerprint(params string?[] values)
    {
        using IncrementalHash hash =
            IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (string? value in values)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? "\u0000");
            BitConverter.TryWriteBytes(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool SourceContextMatches(
        UserDataProtectionSourceContext expected,
        UserDataProtectionSourceContext actual) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            expected.SourceDataRoot,
            actual.SourceDataRoot)
        && StringComparer.OrdinalIgnoreCase.Equals(
            expected.SourceDatabasePath,
            actual.SourceDatabasePath)
        && expected.SourceSpaceState == actual.SourceSpaceState
        && StringComparer.Ordinal.Equals(
            expected.SourceSpaceId,
            actual.SourceSpaceId)
        && StringComparer.Ordinal.Equals(
            expected.ProductVersion,
            actual.ProductVersion);

    private static bool TargetMatches(
        UserDataProtectionRestoreTarget expected,
        UserDataProtectionRestoreTarget? actual) =>
        actual is not null
        && StringComparer.OrdinalIgnoreCase.Equals(
            expected.ParentDirectory,
            actual.ParentDirectory)
        && StringComparer.Ordinal.Equals(
            expected.DirectoryName,
            actual.DirectoryName)
        && StringComparer.Ordinal.Equals(
            expected.NewSpaceDisplayName,
            actual.NewSpaceDisplayName)
        && expected.CreationMode == actual.CreationMode;

    private static UserDataProtectionRestoreWarning[] CreateWarnings(
        string manifestCompleteness,
        IReadOnlyList<UserDataBackupOriginalIssue> issues,
        IReadOnlyList<UserDataRestoreReconfirmation> reconfirmations)
    {
        var warnings = new List<UserDataProtectionRestoreWarning>();
        if (StringComparer.Ordinal.Equals(
                manifestCompleteness,
                UserDataBackupCompleteness.PartialPersistentMetadata)
            || StringComparer.Ordinal.Equals(
                manifestCompleteness,
                UserDataBackupCompleteness.PartialWithOriginals))
        {
            warnings.Add(new UserDataProtectionRestoreWarning(
                "restore.partial_data",
                "warning",
                "The backup did not capture every requested persistent member."));
        }

        foreach (UserDataRestoreReconfirmation record in reconfirmations)
        {
            warnings.Add(new UserDataProtectionRestoreWarning(
                $"restore.reconfirmation_required.{record.Kind}",
                "reconfirmation",
                $"The restored {record.Kind} remains neutralized for explicit review."));
        }

        foreach (UserDataBackupOriginalIssue issue in issues)
        {
            warnings.Add(new UserDataProtectionRestoreWarning(
                $"restore.original_issue.{issue.Code}",
                "warning",
                $"{issue.RootKey}/{issue.RelativePath}: {issue.Details}"));
        }

        return warnings.ToArray();
    }

    private static UserDataProtectionRestoreFailure CreateRestoreFailure(
        Exception exception,
        string phase,
        Guid? backupId,
        string? stagingDirectory,
        UserDataRestorePreview? preview,
        UserDataProtectionRestoreReview? review,
        UserDataRestoreAppliedNewSpace? applied = null)
    {
        if (exception is UserDataProtectionRestoreOperationException operation)
        {
            return new UserDataProtectionRestoreFailure(
                operation.Code,
                operation.Phase,
                operation.Message,
                backupId,
                stagingDirectory,
                OperationRegistrationState(operation),
                SpaceId: null,
                KnownOwnedPaths: KnownOwnedPaths(
                    operation.KnownOwnedPaths,
                    stagingDirectory,
                    stagingRequired: preview is not null),
                Preview: preview,
                Review: review,
                Applied: applied,
                SpacesFailureFacts: operation.FailureFacts);
        }

        if (exception is UserDataRestoreNewSpaceApplyException applyException)
        {
            return new UserDataProtectionRestoreFailure(
                applyException.Code,
                applyException.Phase,
                applyException.Message,
                backupId,
                stagingDirectory,
                applyException.RegistrationState,
                applyException.SpaceId,
                KnownOwnedPaths(
                    applyException.KnownOwnedPaths,
                    stagingDirectory,
                    stagingRequired: preview is not null),
                preview,
                review,
                applyException.Applied,
                MapCleanupFailure(applyException.CleanupException),
                applyException.FailureFacts);
        }

        string code = exception switch
        {
            OperationCanceledException =>
                "restore.cancelled",
            UserDataBackupException backupException =>
                backupException.Code,
            _ => "restore.workflow_unhandled"
        };
        return new UserDataProtectionRestoreFailure(
            code,
            phase,
            exception.Message,
            backupId,
            stagingDirectory,
            RegistrationState: null,
            SpaceId: applied?.SpaceId,
            KnownOwnedPaths: KnownOwnedPaths(
                [],
                stagingDirectory,
                stagingRequired: preview is not null),
            Preview: preview,
            Review: review,
            Applied: applied,
            SpacesFailureFacts: SpacesFailureFacts.TryRead(
                exception,
                out SpacesFailureFacts? facts)
                ? facts
                : null);
    }

    private static string OperationRegistrationState(
        UserDataProtectionRestoreOperationException operation)
    {
        if (operation.PromotionCommitted == true)
        {
            return "promotion-committed";
        }

        if (operation.ReservationCommitted == true)
        {
            return "reservation-committed";
        }

        if (operation.PromotionCommitted == false
            && operation.ReservationCommitted == false)
        {
            return "not-committed";
        }

        return "unknown";
    }

    private static UserDataProtectionRestoreFailure CreateCancellationFailure(
        OperationCanceledException exception,
        string phase,
        Guid? backupId,
        string? stagingDirectory,
        UserDataRestorePreview? preview,
        UserDataProtectionRestoreReview? review,
        UserDataRestoreAppliedNewSpace? applied = null)
    {
        UserDataProtectionRestoreFailure fallback = CreateRestoreFailure(
            exception,
            phase,
            backupId,
            stagingDirectory,
            preview,
            review,
            applied);
        if (!UserDataProtectionRestoreCancellation.TryGetFailure(
                exception,
                out UserDataProtectionRestoreFailure? existing)
            || existing is null)
        {
            return fallback;
        }

        return existing with
        {
            BackupId = existing.BackupId ?? fallback.BackupId,
            StagingDirectory =
                existing.StagingDirectory ?? fallback.StagingDirectory,
            Preview = existing.Preview ?? fallback.Preview,
            Review = existing.Review ?? fallback.Review,
            Applied = existing.Applied ?? fallback.Applied,
            CleanupFailure =
                existing.CleanupFailure ?? fallback.CleanupFailure,
            KnownOwnedPaths = MergeKnownOwnedPaths(
                existing.KnownOwnedPaths,
                fallback.KnownOwnedPaths)
        };
    }

    private static UserDataProtectionRestoreCleanupFailure? MapCleanupFailure(
        Exception? exception) =>
        exception is null
            ? null
            : new UserDataProtectionRestoreCleanupFailure(
                UserDataRestoreNewSpaceErrorCode.CleanupFailed,
                "release-lease",
                exception.Message,
                exception.GetType().FullName ?? exception.GetType().Name);

    private static string[] MergeKnownOwnedPaths(
        IEnumerable<string> first,
        IEnumerable<string> second)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in first.Concat(second))
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                paths.Add(path);
            }
        }

        return paths.ToArray();
    }

    private static string[] KnownOwnedPaths(
        IEnumerable<string> reportedPaths,
        string? stagingDirectory,
        bool stagingRequired)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in reportedPaths)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                paths.Add(path);
            }
        }

        if (!string.IsNullOrWhiteSpace(stagingDirectory)
            && (stagingRequired || Directory.Exists(stagingDirectory)))
        {
            paths.Add(stagingDirectory);
        }

        return paths.ToArray();
    }
}

