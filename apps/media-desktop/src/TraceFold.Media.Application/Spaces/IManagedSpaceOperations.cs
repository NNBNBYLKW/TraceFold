namespace TraceFold.Media.Application.Spaces;

public enum ManagedWorkRootPurpose
{
    Unknown,
    RestoreStaging,
    TemporaryWork,
    BackupDestination,
    LibraryIncoming
}

/// <summary>
/// Obtain from the genuine live IRootClaimLease returned by the coordinator,
/// using an interface cast. A context/SpaceId/path is never an operation grant.
/// The private lease chooses parent/name and mints every operation ID. Restore
/// staging is a fresh sibling of dataRoot; temporary work is inside fixed work.
/// DI must retain this same lease/operations object, not create another owner.
/// </summary>
public interface IManagedSpaceOperations
{
    ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(ManagedWorkRootPurpose purpose,
        CancellationToken cancellationToken);
    ValueTask<IManagedSpaceOperation> CreateOwnedLibraryIncomingRootAsync(
        string existingLibraryRoot,
        CancellationToken cancellationToken) =>
        ValueTask.FromException<IManagedSpaceOperation>(
            new NotSupportedException(
                "Library-incoming roots are not supported by this operation owner."));
    /// <summary>Fresh owned container below an explicitly selected existing parent; never opens/adopts that parent as a work root.</summary>
    ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(string existingDestinationParent,
        CancellationToken cancellationToken);
}

/// <summary>
/// Retain through copy, validation, cancellation and owned-content cleanup. Put
/// actual staging beneath this outer root; cleanup can remove those children,
/// not the pinned admission root. Dispose ends the use but preserves the used
/// root in its parent session's union. The empty outer leaf is retained until
/// separately authorized cleanup; no automatic user-data deletion is implied.
/// Parent lease disposal with an outstanding use preserves uncertain claims.
/// </summary>
public interface IManagedSpaceOperation : IDisposable, IAsyncDisposable
{
    Guid OperationId { get; }
    ManagedWorkRootPurpose Purpose { get; }
    RootIdentitySnapshot Root { get; }
}

public sealed class ManagedWorkRootCreationException : InvalidOperationException, ISpacesFailureFacts
{
    public ManagedWorkRootCreationException(string stage, bool? reservationCommitted, bool? promotionCommitted,
        IEnumerable<string> knownOwnedPaths, Exception innerException, SpacesFailureFacts? failureFacts = null) : base("space.work_root_failed:" + stage, innerException)
    {
        Stage = stage;
        ReservationCommitted = reservationCommitted;
        PromotionCommitted = promotionCommitted;
        KnownOwnedPaths = Array.AsReadOnly(knownOwnedPaths.ToArray());
        FailureFacts = failureFacts ?? (SpacesFailureFacts.TryRead(innerException, out SpacesFailureFacts? known)
            ? known : SpacesFailureFacts.Unknown(innerException));
    }
    public string Stage { get; }
    public bool? ReservationCommitted { get; }
    public bool? PromotionCommitted { get; }
    public IReadOnlyList<string> KnownOwnedPaths { get; }
    public SpacesFailureFacts FailureFacts { get; }
}
