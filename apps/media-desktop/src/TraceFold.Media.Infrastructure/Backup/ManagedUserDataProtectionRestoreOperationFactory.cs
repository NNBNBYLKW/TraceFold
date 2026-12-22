using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class ManagedUserDataProtectionRestoreOperationFactory(
    IManagedSpaceOperations operations)
    : IUserDataProtectionRestoreOperationFactory
{
    private readonly IManagedSpaceOperations _operations = operations
        ?? throw new ArgumentNullException(nameof(operations));

    public async ValueTask<IUserDataProtectionRestoreOperation> AcquireAsync(
        CancellationToken cancellationToken)
    {
        IManagedSpaceOperation? operation = null;
        try
        {
            operation = await _operations.CreateOwnedWorkRootAsync(
                ManagedWorkRootPurpose.RestoreStaging,
                cancellationToken);
            return new ManagedUserDataProtectionRestoreOperation(operation);
        }
        catch (ManagedWorkRootCreationException exception)
        {
            Exception failure =
                OwnedRestoreOperationCleanup.PreserveFactoryFailure(
                    exception,
                    () => operation?.Dispose());
            throw new UserDataProtectionRestoreOperationException(
                UserDataProtectionRestoreErrorCode.OperationCreateFailed,
                exception.Stage,
                exception.ReservationCommitted,
                exception.PromotionCommitted,
                exception.KnownOwnedPaths,
                failure,
                exception.FailureFacts);
        }
        catch (Exception exception) when (exception
            is not OperationCanceledException)
        {
            Exception failure =
                OwnedRestoreOperationCleanup.PreserveFactoryFailure(
                    exception,
                    () => operation?.Dispose());
            throw new UserDataProtectionRestoreOperationException(
                UserDataProtectionRestoreErrorCode.OperationCreateFailed,
                "operation-create",
                null,
                null,
                [],
                failure,
                SpacesFailureFacts.TryRead(
                    failure,
                    out SpacesFailureFacts? known)
                    ? known
                    : SpacesFailureFacts.Unknown(failure));
        }
    }
}

public sealed class LegacyUserDataProtectionRestoreOperationFactory(
    ILegacySpaceOperations operations)
    : IUserDataProtectionRestoreOperationFactory
{
    private readonly ILegacySpaceOperations _operations = operations
        ?? throw new ArgumentNullException(nameof(operations));

    public async ValueTask<IUserDataProtectionRestoreOperation> AcquireAsync(
        CancellationToken cancellationToken)
    {
        ILegacySpaceOperation? operation = null;
        try
        {
            operation = await _operations.CreateOwnedWorkRootAsync(
                LegacyWorkRootPurpose.RestoreStaging,
                cancellationToken);
            return new LegacyUserDataProtectionRestoreOperation(operation);
        }
        catch (LegacyWriterCreationException exception)
        {
            Exception failure =
                OwnedRestoreOperationCleanup.PreserveFactoryFailure(
                    exception,
                    () => operation?.Dispose());
            throw new UserDataProtectionRestoreOperationException(
                UserDataProtectionRestoreErrorCode.OperationCreateFailed,
                exception.Stage,
                exception.CreatingReservationCommitted,
                exception.PromotionCommitted,
                exception.KnownOwnedPaths,
                failure,
                exception.FailureFacts);
        }
        catch (Exception exception) when (exception
            is not OperationCanceledException)
        {
            Exception failure =
                OwnedRestoreOperationCleanup.PreserveFactoryFailure(
                    exception,
                    () => operation?.Dispose());
            throw new UserDataProtectionRestoreOperationException(
                UserDataProtectionRestoreErrorCode.OperationCreateFailed,
                "operation-create",
                null,
                null,
                [],
                failure,
                SpacesFailureFacts.TryRead(
                    failure,
                    out SpacesFailureFacts? known)
                    ? known
                    : SpacesFailureFacts.Unknown(failure));
        }
    }
}

public sealed class UnavailableUserDataProtectionRestoreOperationFactory(
    string errorCode)
    : IUserDataProtectionRestoreOperationFactory
{
    private readonly string _errorCode =
        string.IsNullOrWhiteSpace(errorCode)
            ? throw new ArgumentException(
                "An unavailable operation error code is required.",
                nameof(errorCode))
            : errorCode;

    public ValueTask<IUserDataProtectionRestoreOperation> AcquireAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new UserDataBackupException(
            _errorCode,
            "No live managed-space or legacy writer operation session is available.");
    }
}

internal sealed class LegacyUserDataProtectionRestoreOperation
    : IUserDataProtectionRestoreOperation
{
    private const int Reviewing = 0;
    private const int Applying = 1;
    private const int Closed = 2;

    private readonly ILegacySpaceOperation _operation;
    private int _state = Reviewing;
    private int _closeStarted;

    public LegacyUserDataProtectionRestoreOperation(
        ILegacySpaceOperation operation)
    {
        _operation = operation
            ?? throw new ArgumentNullException(nameof(operation));
        if (operation.Purpose != LegacyWorkRootPurpose.RestoreStaging)
        {
            throw new ArgumentException(
                "D1 requires a legacy restore-staging operation.",
                nameof(operation));
        }

        StagingParentDirectory = operation.Root.CanonicalPath;
        StagingDirectory =
            UserDataBackupOwnedPathPolicy.RequireDirectChild(
                StagingParentDirectory,
                "contents",
                nameof(StagingDirectory));
    }

    public Guid OperationId => _operation.OperationId;

    public string StagingParentDirectory { get; }

    public string StagingDirectory { get; }

    public void BeginApply()
    {
        if (Interlocked.CompareExchange(
                ref _state,
                Applying,
                Reviewing) != Reviewing)
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.OperationTicketConsumed,
                "The legacy restore operation ticket is not available for another apply.");
        }
    }

    public UserDataProtectionRestoreCleanupFailure? Close()
    {
        if (Interlocked.Exchange(ref _closeStarted, 1) != 0)
        {
            return null;
        }

        Interlocked.Exchange(ref _state, Closed);
        Exception? cleanupFailure = null;
        try
        {
            OwnedRestoreOperationCleanup.DeleteOwnedPayload(
                StagingParentDirectory,
                StagingDirectory);
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }

        try
        {
            _operation.Dispose();
        }
        catch (Exception exception)
        {
            cleanupFailure = cleanupFailure is null
                ? exception
                : new AggregateException(cleanupFailure, exception);
        }

        return cleanupFailure is null
            ? null
            : new UserDataProtectionRestoreCleanupFailure(
                UserDataProtectionRestoreErrorCode.OperationCleanupFailed,
                "release-operation",
                cleanupFailure.Message,
                cleanupFailure.GetType().FullName
                ?? cleanupFailure.GetType().Name);
    }

    public void Dispose()
    {
        UserDataProtectionRestoreCleanupFailure? failure = Close();
        if (failure is not null)
        {
            throw new InvalidOperationException(
                $"{failure.Code}:{failure.Phase}:{failure.Message}");
        }
    }
}

internal sealed class ManagedUserDataProtectionRestoreOperation
    : IUserDataProtectionRestoreOperation
{
    private const int Reviewing = 0;
    private const int Applying = 1;
    private const int Closed = 2;

    private readonly IManagedSpaceOperation _operation;
    private int _state = Reviewing;
    private int _closeStarted;

    public ManagedUserDataProtectionRestoreOperation(
        IManagedSpaceOperation operation)
    {
        _operation = operation
            ?? throw new ArgumentNullException(nameof(operation));
        if (operation.Purpose != ManagedWorkRootPurpose.RestoreStaging)
        {
            throw new ArgumentException(
                "D1 requires a restore-staging operation.",
                nameof(operation));
        }

        StagingParentDirectory = operation.Root.CanonicalPath;
        StagingDirectory =
            UserDataBackupOwnedPathPolicy.RequireDirectChild(
                StagingParentDirectory,
                "contents",
                nameof(StagingDirectory));
    }

    public Guid OperationId => _operation.OperationId;

    public string StagingParentDirectory { get; }

    public string StagingDirectory { get; }

    public void BeginApply()
    {
        if (Interlocked.CompareExchange(
                ref _state,
                Applying,
                Reviewing) != Reviewing)
        {
            throw new UserDataBackupException(
                UserDataProtectionRestoreErrorCode.OperationTicketConsumed,
                "The restore operation ticket is not available for another apply.");
        }
    }

    public UserDataProtectionRestoreCleanupFailure? Close()
    {
        if (Interlocked.Exchange(ref _closeStarted, 1) != 0)
        {
            return null;
        }

        Interlocked.Exchange(ref _state, Closed);
        Exception? cleanupFailure = null;
        try
        {
            OwnedRestoreOperationCleanup.DeleteOwnedPayload(
                StagingParentDirectory,
                StagingDirectory);
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }

        try
        {
            _operation.Dispose();
        }
        catch (Exception exception)
        {
            cleanupFailure = cleanupFailure is null
                ? exception
                : new AggregateException(cleanupFailure, exception);
        }

        return cleanupFailure is null
            ? null
            : new UserDataProtectionRestoreCleanupFailure(
                UserDataProtectionRestoreErrorCode.OperationCleanupFailed,
                "release-operation",
                cleanupFailure.Message,
                cleanupFailure.GetType().FullName
                ?? cleanupFailure.GetType().Name);
    }

    public void Dispose()
    {
        UserDataProtectionRestoreCleanupFailure? failure = Close();
        if (failure is not null)
        {
            throw new InvalidOperationException(
                $"{failure.Code}:{failure.Phase}:{failure.Message}");
        }
    }

}

internal static class OwnedRestoreOperationCleanup
{
    public static Exception PreserveFactoryFailure(
        Exception primary,
        Action dispose)
    {
        try
        {
            dispose();
            return primary;
        }
        catch (Exception cleanup)
        {
            return new AggregateException(primary, cleanup);
        }
    }

    public static void DeleteOwnedPayload(
        string stagingParentDirectory,
        string stagingDirectory)
    {
        if (!Directory.Exists(stagingDirectory))
        {
            if (File.Exists(stagingDirectory))
            {
                throw new IOException(
                    "The owned staging child is unexpectedly a file.");
            }

            return;
        }

        string root = UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
            stagingParentDirectory,
            nameof(stagingParentDirectory));
        string child = UserDataBackupOwnedPathPolicy.RequireDirectChild(
            root,
            "contents",
            nameof(stagingDirectory));
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                child,
                stagingDirectory))
        {
            throw new IOException(
                "The restore cleanup target changed after ticket acquisition.");
        }

        if (File.GetAttributes(child)
            .HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException(
                "The owned staging child is a reparse point.");
        }

        RejectReparseDescendants(child);
        Directory.Delete(child, recursive: true);
        if (Directory.Exists(child) || File.Exists(child))
        {
            throw new IOException(
                "The owned staging child remained after cleanup.");
        }
    }

    private static void RejectReparseDescendants(string directory)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count != 0)
        {
            string current = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(
                         current))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new IOException(
                        "The owned staging payload contains a reparse point.");
                }

                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    pending.Push(entry);
                }
            }
        }
    }
}
