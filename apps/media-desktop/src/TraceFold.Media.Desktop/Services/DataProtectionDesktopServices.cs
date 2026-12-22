using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Diagnostics;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Services;

public interface IDataProtectionBackend
{
    Task<UserDataBackupOriginalCandidatePage> SearchOriginalCandidatesAsync(
        UserDataBackupOriginalCandidateRequest request,
        CancellationToken cancellationToken);

    Task<UserDataBackupCreationResult> CreateBackupAsync(
        UserDataProtectionBackupRequest request,
        CancellationToken cancellationToken);

    Task<UserDataBackupInspection> InspectBackupAsync(
        string backupManifestPath,
        CancellationToken cancellationToken);

    Task<UserDataProtectionRestoreReview> PrepareRestoreAsync(
        UserDataProtectionRestorePreviewRequest request,
        CancellationToken cancellationToken);

    Task<UserDataProtectionRestoreResult> ApplyRestoreAsync(
        UserDataProtectionRestoreReview review,
        UserDataProtectionRestoreConfirmation confirmation,
        CancellationToken cancellationToken);

    Task<UserDataProtectionRestoreCleanupFailure?> CancelRestoreAsync(
        UserDataProtectionRestoreReview review,
        CancellationToken cancellationToken);
}

/// <summary>
/// Resolves the existing protection engine against the trusted current context
/// only when a protection operation is requested. Construction performs no
/// registry, staging, database, or filesystem I/O.
/// </summary>
public sealed class DataProtectionBackend(
    Lazy<JsonRootClaimCoordinator> spaceCoordinator,
    IRootIdentityProbe rootIdentityProbe,
    IUserDataBackupService backup,
    IUserDataBackupOriginalCandidateStore candidates,
    IUserDataRestoreStager stager,
    AppDataPaths paths,
    RuntimeDiagnosticOptions runtime,
    DesktopSpaceIdentity currentSpace,
    IUserDataProtectionRestoreOperationFactory restoreOperations,
    IUserDataProtectionBackupOperationFactory backupOperations,
    ISoftwareLaunchAdmissionGate softwareLaunchAdmission)
    : IDataProtectionBackend, IDisposable
{
    private readonly Lazy<IUserDataProtectionService> _service =
        new(
            () =>
            {
                var preparer = new UserDataRestoreNewSpacePreparer(
                    spaceCoordinator.Value,
                    rootIdentityProbe: rootIdentityProbe);
                var contextAccessor =
                    new DesktopUserDataProtectionContextAccessor(
                        paths,
                        runtime,
                        currentSpace.ManagedContext);
                return new UserDataProtectionService(
                    backup,
                    candidates,
                    stager,
                    preparer,
                    contextAccessor,
                    restoreOperations,
                    backupOperations,
                    softwareLaunchAdmission);
            },
            LazyThreadSafetyMode.ExecutionAndPublication);

    public Task<UserDataBackupOriginalCandidatePage>
        SearchOriginalCandidatesAsync(
            UserDataBackupOriginalCandidateRequest request,
            CancellationToken cancellationToken) =>
        _service.Value.SearchOriginalCandidatesAsync(
            request,
            cancellationToken);

    public Task<UserDataBackupCreationResult> CreateBackupAsync(
        UserDataProtectionBackupRequest request,
        CancellationToken cancellationToken) =>
        _service.Value.CreateBackupAsync(request, cancellationToken);

    public Task<UserDataBackupInspection> InspectBackupAsync(
        string backupManifestPath,
        CancellationToken cancellationToken) =>
        backup.InspectAsync(backupManifestPath, cancellationToken);

    public Task<UserDataProtectionRestoreReview> PrepareRestoreAsync(
        UserDataProtectionRestorePreviewRequest request,
        CancellationToken cancellationToken) =>
        _service.Value.PrepareRestoreToNewSpaceAsync(
            request,
            cancellationToken);

    public Task<UserDataProtectionRestoreResult> ApplyRestoreAsync(
        UserDataProtectionRestoreReview review,
        UserDataProtectionRestoreConfirmation confirmation,
        CancellationToken cancellationToken) =>
        _service.Value.ApplyReviewedRestoreToNewSpaceAsync(
            review,
            confirmation,
            cancellationToken);

    public Task<UserDataProtectionRestoreCleanupFailure?>
        CancelRestoreAsync(
            UserDataProtectionRestoreReview review,
            CancellationToken cancellationToken) =>
        _service.Value.CancelRestoreToNewSpaceAsync(
            review,
            cancellationToken);

    public void Dispose()
    {
        if (_service.IsValueCreated
            && _service.Value is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
