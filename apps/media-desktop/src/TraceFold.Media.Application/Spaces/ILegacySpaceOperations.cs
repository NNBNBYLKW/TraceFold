namespace TraceFold.Media.Application.Spaces;

public enum LegacyWorkRootPurpose
{
    Unknown,
    RestoreStaging,
    TemporaryWork,
    BackupDestination,
    LibraryIncoming
}

/// <summary>Implemented by the actual admitted legacy session, without any SpaceId or context-only factory.</summary>
public interface ILegacySpaceOperations
{
    ValueTask<ILegacySpaceOperation> CreateOwnedWorkRootAsync(LegacyWorkRootPurpose purpose,
        CancellationToken cancellationToken);
    ValueTask<ILegacySpaceOperation> CreateOwnedLibraryIncomingRootAsync(
        string existingLibraryRoot,
        CancellationToken cancellationToken) =>
        ValueTask.FromException<ILegacySpaceOperation>(
            new NotSupportedException(
                "Library-incoming roots are not supported by this operation owner."));
    ValueTask<ILegacySpaceOperation> CreateOwnedBackupRootAsync(string existingDestinationParent,
        CancellationToken cancellationToken);
}

public interface ILegacySpaceOperation : ILegacyWriterUse, IAsyncDisposable
{
    Guid OperationId { get; }
    LegacyWorkRootPurpose Purpose { get; }
    RootIdentitySnapshot Root { get; }
}
