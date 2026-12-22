using TraceFold.Media.Application.Common;

namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// Explicit control-plane entry before any data/log/DB/Host I/O. Existing roots
/// are physically verified; new leaves use a durable creating reservation and
/// private creation proof. Neither entry adopts unknown managed directories.
/// Control-plane initialization does not initialize a managed catalog.
/// </summary>
public interface ILegacyWriterAdmission
{
    ValueTask<ILegacyWriterSession> BeginLegacyAsync(IEnumerable<string> existingWriteRoots,
        CancellationToken cancellationToken);
    /// <summary>Fresh leaf only; durable Creating precedes mkdir. Existing targets are never adopted.</summary>
    ValueTask<ILegacyWriterSession> BeginLegacyCreatingAsync(string existingParentDirectory,
        string directoryName, CancellationToken cancellationToken);
    /// <summary>Admits/creates the requested legacy dataRoot and default roles before returning canonical startup paths. No DB open/migration.</summary>
    ValueTask<ILegacyStartupSession> BeginLegacyStartupAsync(string requestedDataRoot, CancellationToken cancellationToken);
}

/// <summary>
/// Only a private coordinator-minted instance is authoritative. Reserve before
/// write probes/settings save, and retain an operation use through every writer,
/// cancellation and cleanup path. Use returned canonical roots for actual I/O.
/// CompleteDrain is an explicit trusted-owner attestation: all host/child/DB/log
/// writers must already have stopped. It also requires no outstanding uses.
/// Dispose WITHOUT successful CompleteDrain preserves an uncertain footprint.
/// Neither method deletes any user directory or persistent managed ownership.
/// </summary>
public interface ILegacyWriterSession : IDisposable, IAsyncDisposable, ILegacySpaceOperations
{
    WriterSessionReference Reference { get; }
    long Revision { get; }
    IReadOnlyList<WriterRootReservation> UsedRootUnion { get; }
    ValueTask ReserveExistingRootsAsync(IEnumerable<string> existingWriteRoots, CancellationToken cancellationToken);
    ValueTask<ILegacyWriterUse> BeginUseAsync(IEnumerable<string> existingWriteRoots, CancellationToken cancellationToken);
    /// <summary>Creates only inside an existing admitted root; returned use retains the fresh directory handle.</summary>
    ValueTask<ILegacyCreatedRootUse> CreateContainedRootAsync(string existingParentDirectory,
        string directoryName, CancellationToken cancellationToken);
    ValueTask CompleteDrainAsync(CancellationToken cancellationToken);
}

public interface ILegacyStartupSession : ILegacyWriterSession { AppDataPaths StartupPaths { get; } }

public sealed class LegacyStartupException : InvalidOperationException, ISpacesFailureFacts
{
    public LegacyStartupException(string code, string stage, WriterSessionReference? registeredSession, Exception innerException,
        SpacesFailureFacts? failureFacts = null)
        : base(code, innerException)
    {
        Code = code; Stage = stage; RegisteredSession = registeredSession;
        FailureFacts = failureFacts ?? (SpacesFailureFacts.TryRead(innerException, out SpacesFailureFacts? known)
            ? known : SpacesFailureFacts.Unknown(innerException));
    }
    public string Code { get; }
    public string Stage { get; }
    /// <summary>Actual partial session only; never an assigned SpaceId or proof of successful startup/drain.</summary>
    public WriterSessionReference? RegisteredSession { get; }
    public SpacesFailureFacts FailureFacts { get; }
}

public interface ILegacyWriterUse : IDisposable { }
public interface ILegacyCreatedRootUse : ILegacyWriterUse { RootIdentitySnapshot Root { get; } }

/// <summary>Partial files/reservations are retained. Commit facts never mean a returned live session or Ready.</summary>
public sealed class LegacyWriterCreationException : InvalidOperationException, ISpacesFailureFacts
{
    public LegacyWriterCreationException(string stage, bool? creatingCommitted, bool? promotionCommitted,
        IEnumerable<string> knownOwnedPaths, Exception innerException, SpacesFailureFacts? failureFacts = null) : base("writer.legacy_creation_failed:" + stage, innerException)
    {
        Stage = stage;
        CreatingReservationCommitted = creatingCommitted;
        PromotionCommitted = promotionCommitted;
        KnownOwnedPaths = Array.AsReadOnly(knownOwnedPaths.ToArray());
        FailureFacts = failureFacts ?? (SpacesFailureFacts.TryRead(innerException, out SpacesFailureFacts? known)
            ? known : SpacesFailureFacts.Unknown(innerException));
    }
    public string Stage { get; }
    public bool? CreatingReservationCommitted { get; }
    public bool? PromotionCommitted { get; }
    public IReadOnlyList<string> KnownOwnedPaths { get; }
    public SpacesFailureFacts FailureFacts { get; }
}
