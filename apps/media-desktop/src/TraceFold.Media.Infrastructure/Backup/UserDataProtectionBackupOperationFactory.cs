using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class ManagedUserDataProtectionBackupOperationFactory(
    IManagedSpaceOperations operations,
    ISpaceRootIdentityResolver? rootIdentities = null)
    : IUserDataProtectionBackupOperationFactory
{
    private readonly IManagedSpaceOperations _operations = operations
        ?? throw new ArgumentNullException(nameof(operations));
    private readonly ISpaceRootIdentityResolver _rootIdentities =
        rootIdentities ?? new Win32RootIdentityResolver();

    public async ValueTask<IUserDataProtectionBackupOperation> AcquireAsync(
        string existingDestinationParent,
        CancellationToken cancellationToken)
    {
        IManagedSpaceOperation? operation = null;
        try
        {
            string admittedParent =
                UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                    existingDestinationParent,
                    nameof(existingDestinationParent));
            using IRootIdentityHandle parentIdentity =
                UserDataProtectionBackupOperationFactorySupport
                    .ResolveExistingParent(_rootIdentities, admittedParent);
            operation = await _operations.CreateOwnedBackupRootAsync(
                admittedParent,
                cancellationToken);
            return CreateBackupOperation(
                admittedParent,
                parentIdentity.Snapshot,
                operation,
                ManagedWorkRootPurpose.BackupDestination);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ManagedWorkRootCreationException exception)
        {
            throw CreateCreationFailure(
                exception.Stage,
                exception.ReservationCommitted,
                exception.PromotionCommitted,
                exception.KnownOwnedPaths,
                exception,
                operation,
                exception.FailureFacts);
        }
        catch (Exception exception)
        {
            throw CreateCreationFailure(
                "operation-create",
                reservationCommitted: null,
                promotionCommitted: null,
                knownOwnedPaths: [],
                exception,
                operation,
                SpacesFailureFacts.TryRead(
                    exception,
                    out SpacesFailureFacts? known)
                    ? known
                    : SpacesFailureFacts.Unknown(exception));
        }
    }

    private static IUserDataProtectionBackupOperation CreateBackupOperation(
        string admittedParent,
        RootIdentitySnapshot parentIdentity,
        IManagedSpaceOperation operation,
        ManagedWorkRootPurpose expectedPurpose) =>
        UserDataProtectionBackupOperationFactorySupport.Create(
            admittedParent,
            parentIdentity,
            operation.OperationId,
            operation.Purpose,
            expectedPurpose,
            operation.Root,
            operation.Dispose);

    private static UserDataProtectionBackupException
        CreateCreationFailure(
            string phase,
            bool? reservationCommitted,
            bool? promotionCommitted,
            IEnumerable<string> knownOwnedPaths,
            Exception primary,
            IManagedSpaceOperation? operation,
            SpacesFailureFacts failureFacts) =>
        UserDataProtectionBackupOperationFactorySupport
            .CreateFactoryFailure(
                phase,
                reservationCommitted,
                promotionCommitted,
                knownOwnedPaths,
                primary,
                operation?.OperationId,
                operation?.Root.CanonicalPath,
                () => operation?.Dispose(),
                failureFacts);
}

public sealed class LegacyUserDataProtectionBackupOperationFactory(
    ILegacySpaceOperations operations,
    ISpaceRootIdentityResolver? rootIdentities = null)
    : IUserDataProtectionBackupOperationFactory
{
    private readonly ILegacySpaceOperations _operations = operations
        ?? throw new ArgumentNullException(nameof(operations));
    private readonly ISpaceRootIdentityResolver _rootIdentities =
        rootIdentities ?? new Win32RootIdentityResolver();

    public async ValueTask<IUserDataProtectionBackupOperation> AcquireAsync(
        string existingDestinationParent,
        CancellationToken cancellationToken)
    {
        ILegacySpaceOperation? operation = null;
        try
        {
            string admittedParent =
                UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                    existingDestinationParent,
                    nameof(existingDestinationParent));
            using IRootIdentityHandle parentIdentity =
                UserDataProtectionBackupOperationFactorySupport
                    .ResolveExistingParent(_rootIdentities, admittedParent);
            operation = await _operations.CreateOwnedBackupRootAsync(
                admittedParent,
                cancellationToken);
            return UserDataProtectionBackupOperationFactorySupport.Create(
                admittedParent,
                parentIdentity.Snapshot,
                operation.OperationId,
                operation.Purpose,
                LegacyWorkRootPurpose.BackupDestination,
                operation.Root,
                operation.Dispose);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LegacyWriterCreationException exception)
        {
            throw UserDataProtectionBackupOperationFactorySupport
                .CreateFactoryFailure(
                    exception.Stage,
                    exception.CreatingReservationCommitted,
                    exception.PromotionCommitted,
                    exception.KnownOwnedPaths,
                    exception,
                    operation?.OperationId,
                    operation?.Root.CanonicalPath,
                    () => operation?.Dispose(),
                    exception.FailureFacts);
        }
        catch (Exception exception)
        {
            throw UserDataProtectionBackupOperationFactorySupport
                .CreateFactoryFailure(
                    "operation-create",
                    reservationCommitted: null,
                    promotionCommitted: null,
                    knownOwnedPaths: [],
                    exception,
                    operation?.OperationId,
                    operation?.Root.CanonicalPath,
                    () => operation?.Dispose(),
                    SpacesFailureFacts.TryRead(
                        exception,
                        out SpacesFailureFacts? known)
                        ? known
                        : SpacesFailureFacts.Unknown(exception));
        }
    }

}

public sealed class UnavailableUserDataProtectionBackupOperationFactory(
    string errorCode)
    : IUserDataProtectionBackupOperationFactory
{
    private readonly string _errorCode =
        string.IsNullOrWhiteSpace(errorCode)
            ? throw new ArgumentException(
                "An unavailable operation error code is required.",
                nameof(errorCode))
            : errorCode;

    public ValueTask<IUserDataProtectionBackupOperation> AcquireAsync(
        string existingDestinationParent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new UserDataProtectionBackupException(
            new UserDataProtectionBackupFailure(
                _errorCode,
                "operation-session",
                "No live managed-space or legacy writer operation session is available.",
                OperationId: null,
                OuterRootDirectory: null,
                ReservationCommitted: null,
                PromotionCommitted: null,
                OperationReleased: null,
                KnownOwnedPaths: [],
                PrimaryFailure: null));
    }
}

internal static class UserDataProtectionBackupOperationFactorySupport
{
    public static IRootIdentityHandle ResolveExistingParent(
        ISpaceRootIdentityResolver rootIdentities,
        string parentDirectory)
    {
        ArgumentNullException.ThrowIfNull(rootIdentities);
        string parent =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                parentDirectory,
                nameof(parentDirectory));
        string pathRoot = Path.GetPathRoot(parent)
            ?? throw new UserDataBackupException(
                "backup.operation_root_outside_parent",
                "The selected backup parent has no filesystem root.");
        ControlledReparseGuard.RejectPath(
            pathRoot,
            parent,
            includeCandidate: true);
        return rootIdentities.Resolve(parent);
    }

    public static IUserDataProtectionBackupOperation Create<TPurpose>(
        string admittedParent,
        RootIdentitySnapshot selectedParentIdentity,
        Guid operationId,
        TPurpose actualPurpose,
        TPurpose expectedPurpose,
        RootIdentitySnapshot outerRootIdentity,
        Action release)
        where TPurpose : struct, Enum
    {
        if (!EqualityComparer<TPurpose>.Default.Equals(
                actualPurpose,
                expectedPurpose))
        {
            throw new UserDataBackupException(
                "backup.operation_purpose_invalid",
                "The live operation did not provide a backup-destination root.");
        }

        string parent =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                admittedParent,
                nameof(admittedParent));
        string outerRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                outerRootIdentity.CanonicalPath,
                nameof(outerRootIdentity));
        string parentCanonical =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                selectedParentIdentity.CanonicalPath,
                nameof(selectedParentIdentity));
        if (!selectedParentIdentity.AncestryVerified
            || !outerRootIdentity.AncestryVerified
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetDirectoryName(outerRoot),
                parentCanonical)
            || !outerRootIdentity.AncestorIdentities.Contains(
                selectedParentIdentity.Identity))
        {
            throw new UserDataBackupException(
                "backup.operation_root_outside_parent",
                "The live operation returned a backup root outside the selected parent.");
        }

        if (!Directory.Exists(outerRoot))
        {
            throw new UserDataBackupException(
                "backup.operation_root_missing",
                "The live operation did not create its owned backup root.");
        }

        return new OwnedUserDataProtectionBackupOperation(
            operationId,
            parent,
            selectedParentIdentity,
            outerRoot,
            outerRootIdentity,
            release);
    }

    public static UserDataProtectionBackupException CreateFactoryFailure(
        string phase,
        bool? reservationCommitted,
        bool? promotionCommitted,
        IEnumerable<string> knownOwnedPaths,
        Exception primary,
        Guid? operationId,
        string? outerRootDirectory,
        Action releaseOperation,
        SpacesFailureFacts failureFacts)
    {
        UserDataProtectionBackupCleanupFailure? cleanup =
            ReleaseAfterFactoryFailure(releaseOperation);
        var paths = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (string path in knownOwnedPaths)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                paths.Add(path);
            }
        }

        if (!string.IsNullOrWhiteSpace(outerRootDirectory))
        {
            paths.Add(outerRootDirectory);
        }

        Exception? attributedPrimary =
            failureFacts.PrimaryAttributionKnown
                ? failureFacts.PrimaryFailure
                : null;
        return new UserDataProtectionBackupException(
            new UserDataProtectionBackupFailure(
                Code: UserDataProtectionBackupErrorCode
                    .OperationCreateFailed,
                Phase: phase,
                Message: primary.Message,
                OperationId: operationId,
                OuterRootDirectory: outerRootDirectory,
                ReservationCommitted: reservationCommitted,
                PromotionCommitted: promotionCommitted,
                OperationReleased:
                    cleanup is null && operationId is not null
                        ? true
                        : null,
                KnownOwnedPaths: paths.ToArray(),
                PrimaryFailure: attributedPrimary,
                CleanupFailure: cleanup,
                SpacesFailureFacts: failureFacts),
            primary);
    }

    private static UserDataProtectionBackupCleanupFailure?
        ReleaseAfterFactoryFailure(Action releaseOperation)
    {
        try
        {
            releaseOperation();
            return null;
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

}

internal sealed class OwnedUserDataProtectionBackupOperation
    : IUserDataProtectionBackupOperation
{
    private readonly Action _release;
    private UserDataProtectionBackupCleanupFailure? _cleanup;
    private int _closed;

    public OwnedUserDataProtectionBackupOperation(
        Guid operationId,
        string selectedParentDirectory,
        RootIdentitySnapshot selectedParentIdentity,
        string outerRootDirectory,
        RootIdentitySnapshot outerRootIdentity,
        Action release)
    {
        OperationId = operationId;
        SelectedParentDirectory =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                selectedParentDirectory,
                nameof(selectedParentDirectory));
        SelectedParentIdentity = selectedParentIdentity
            ?? throw new ArgumentNullException(nameof(selectedParentIdentity));
        OuterRootDirectory =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                outerRootDirectory,
                nameof(outerRootDirectory));
        OuterRootIdentity = outerRootIdentity
            ?? throw new ArgumentNullException(nameof(outerRootIdentity));
        _release = release
            ?? throw new ArgumentNullException(nameof(release));
    }

    public Guid OperationId { get; }

    public string OuterRootDirectory { get; }

    public string SelectedParentDirectory { get; }

    public RootIdentitySnapshot SelectedParentIdentity { get; }

    public RootIdentitySnapshot OuterRootIdentity { get; }

    public UserDataProtectionBackupCleanupFailure? Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return _cleanup;
        }

        try
        {
            _release();
            return null;
        }
        catch (Exception exception)
        {
            _cleanup = new UserDataProtectionBackupCleanupFailure(
                UserDataProtectionBackupErrorCode.OperationReleaseFailed,
                "operation-release",
                exception.Message,
                exception.GetType().FullName
                    ?? exception.GetType().Name,
                exception);
            return _cleanup;
        }
    }

    public void Dispose()
    {
        UserDataProtectionBackupCleanupFailure? failure = Close();
        if (failure is not null)
        {
            throw new InvalidOperationException(
                $"{failure.Code}:{failure.Phase}:{failure.Message}",
                failure.PrimaryFailure);
        }
    }
}
