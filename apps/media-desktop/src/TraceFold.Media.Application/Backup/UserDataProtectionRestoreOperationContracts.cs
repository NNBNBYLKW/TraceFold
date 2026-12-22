namespace TraceFold.Media.Application.Backup;

/// <summary>
/// Acquires D1's private, purpose-bound restore operation from the current live
/// managed-space session. Callers cannot choose a parent, directory name,
/// SpaceId or arbitrary existing path.
/// </summary>
public interface IUserDataProtectionRestoreOperationFactory
{
    ValueTask<IUserDataProtectionRestoreOperation> AcquireAsync(
        CancellationToken cancellationToken);
}

/// <summary>
/// Retains the live operation use across Stage, reviewed UI state and Apply or
/// Cancel. BeginApply is single-use; Close releases only the consumer-owned
/// staging child before ending the private operation use.
/// </summary>
public interface IUserDataProtectionRestoreOperation : IDisposable
{
    Guid OperationId { get; }

    string StagingParentDirectory { get; }

    string StagingDirectory { get; }

    void BeginApply();

    UserDataProtectionRestoreCleanupFailure? Close();
}
