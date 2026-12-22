using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Spaces;

/// <summary>Coordination envelope protocol, independent of the v1 space.json format.</summary>
public static class WriterAdmissionProtocol
{
    public const int Version = 2;
    public const int MaximumSessions = 1024;
    public const int MaximumRootsPerSession = 128;
    public const int MaximumProtectedRoots = 1024;
}

public enum WriterControlState { Unknown, Healthy, Missing, Corrupt, Unsupported }
public enum WriterCatalogState { Unknown, NotInitialized, Initialized }
public enum WriterOwnerKind { Unknown, Legacy, Managed }
public enum WriterSessionState { Unknown, Active, Closing, CrashedUnconfirmed }
public enum WriterSessionPhase { Unknown, Creating, Initializing, Registered }

/// <summary>ParentLeaseAvailable does NOT prove that child writers have stopped.</summary>
public enum WriterLeaseObservation { Unknown, HeldBySession, ParentLeaseAvailable }
public enum WriterAdmissionPurpose { Unknown, LegacyWrite, CreateManaged, OpenManaged, ReenterSession }

/// <summary>A session identity; never a logical SpaceId or an AppInstance routing key.</summary>
public readonly record struct LegacyOwnerInstanceId
{
    public LegacyOwnerInstanceId(Guid value)
    {
        if (value == Guid.Empty)
            throw new ArgumentException("writer.legacy_owner_required", nameof(value));
        Value = value;
    }

    public Guid Value { get; }
    public bool IsAssigned => Value != Guid.Empty;
}

/// <summary>
/// Untrusted model data, not a minted session or an OS lease. Runtime admission
/// must mint/retain a private session and verify this entire tuple, including kind.
/// No process discovery, paths, native calls or initialization occurs here.
/// </summary>
public sealed record WriterSessionReference
{
    private WriterSessionReference(WriterOwnerKind kind, LegacyOwnerInstanceId? legacyOwner,
        SpaceId? managedSpaceId, Guid processEpoch, Guid leaseId)
    {
        if (processEpoch == Guid.Empty || leaseId == Guid.Empty)
            throw new ArgumentException("writer.epoch_and_lease_required");
        Kind = kind;
        LegacyOwnerInstanceId = legacyOwner;
        ManagedSpaceId = managedSpaceId;
        ProcessEpoch = processEpoch;
        LeaseId = leaseId;
    }

    public static WriterSessionReference ForLegacy(LegacyOwnerInstanceId owner,
        Guid processEpoch, Guid leaseId)
    {
        if (!owner.IsAssigned)
            throw new ArgumentException("writer.legacy_owner_required", nameof(owner));
        return new(WriterOwnerKind.Legacy, owner, null, processEpoch, leaseId);
    }

    public static WriterSessionReference ForManaged(SpaceId spaceId, Guid processEpoch, Guid leaseId)
    {
        if (!spaceId.IsAssigned)
            throw new ArgumentException("writer.managed_space_required", nameof(spaceId));
        return new(WriterOwnerKind.Managed, null, spaceId, processEpoch, leaseId);
    }

    public WriterOwnerKind Kind { get; }
    public LegacyOwnerInstanceId? LegacyOwnerInstanceId { get; }
    public SpaceId? ManagedSpaceId { get; }
    public Guid ProcessEpoch { get; }
    public Guid LeaseId { get; }
}

/// <summary>
/// A copied, monotonic used-root union. Neither a constructor nor an observation
/// proves liveness/quiescence. There is deliberately no stale/removal shortcut.
/// Both managed and legacy uncertain epochs continue to reserve their roots.
/// </summary>
public sealed class WriterSessionFootprint
{
    public WriterSessionFootprint(WriterSessionReference reference, WriterSessionState state,
        WriterLeaseObservation leaseObservation, long revision,
        IEnumerable<WriterRootReservation> usedRootUnion, WriterSessionPhase phase = WriterSessionPhase.Registered)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentOutOfRangeException.ThrowIfLessThan(revision, 1);
        Reference = reference;
        State = state;
        LeaseObservation = leaseObservation;
        Revision = revision;
        Phase = phase;
        UsedRootUnion = CopyRoots(usedRootUnion);
    }

    public WriterSessionReference Reference { get; }
    public WriterSessionState State { get; }
    public WriterLeaseObservation LeaseObservation { get; }
    public long Revision { get; }
    public WriterSessionPhase Phase { get; }
    public ReadOnlyCollection<WriterRootReservation> UsedRootUnion { get; }

    public WriterSessionFootprint WithAdditionalUsedRoots(IEnumerable<WriterRootReservation> additionalRoots)
    {
        if (State != WriterSessionState.Active || Phase == WriterSessionPhase.Creating
            || LeaseObservation != WriterLeaseObservation.HeldBySession)
            throw new InvalidOperationException("writer.active_session_required");
        ReadOnlyCollection<WriterRootReservation> additions = CopyRoots(additionalRoots);
        var union = UsedRootUnion.ToList();
        foreach (WriterRootReservation root in additions)
            if (!union.Any(existing => existing.SameReservationAs(root)))
                union.Add(root);
        return new(Reference, State, LeaseObservation, checked(Revision + 1), union, Phase);
    }

    internal static ReadOnlyCollection<WriterRootReservation> CopyRoots(
        IEnumerable<WriterRootReservation> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        WriterRootReservation[] copy = roots.ToArray();
        if (copy.Length is 0 or > WriterAdmissionProtocol.MaximumRootsPerSession
            || copy.Any(root => root is null))
            throw new ArgumentException("writer.root_union_required_and_bounded", nameof(roots));
        return Array.AsReadOnly(copy);
    }
}

/// <summary>
/// Complete supplied union, not just the newest settings snapshot. A new session
/// uses expectedRevision=0; reentry must match the current revision and retain
/// every previous root. The future runtime must reserve BEFORE probes/DB saves.
/// For managed requests, item zero is the whole dataRoot; all other writable
/// reservations must be contained there. Adding roots preserves that order.
/// </summary>
public sealed class WriterAdmissionRequest
{
    public WriterAdmissionRequest(WriterSessionReference reference, WriterAdmissionPurpose purpose,
        long expectedGeneration, long expectedRevision, IEnumerable<WriterRootReservation> usedRootUnion)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedGeneration);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        Reference = reference;
        Purpose = purpose;
        ExpectedGeneration = expectedGeneration;
        ExpectedRevision = expectedRevision;
        UsedRootUnion = WriterSessionFootprint.CopyRoots(usedRootUnion);
    }

    public WriterSessionReference Reference { get; }
    public WriterAdmissionPurpose Purpose { get; }
    public long ExpectedGeneration { get; }
    public long ExpectedRevision { get; }
    public ReadOnlyCollection<WriterRootReservation> UsedRootUnion { get; }
}

/// <summary>
/// One already-read control envelope. Healthy control + NotInitialized catalog
/// can admit legacy; Unknown/Missing is never replaced with empty Healthy.
/// Persistent managed ownership remains separate from all process footprints.
/// The coordinator must refresh evidence under its one short registry lock.
/// This model implements neither serialization nor registry/lease acquisition.
/// </summary>
public sealed class WriterAdmissionSnapshot
{
    public WriterAdmissionSnapshot(WriterControlState controlState, WriterCatalogState catalogState,
        int protocolVersion, long generation, IEnumerable<SpaceRootOwnership> managedOwnerships,
        IEnumerable<WriterSessionFootprint> sessions,
        IEnumerable<WriterRootReservation>? protectedRoots = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        ArgumentNullException.ThrowIfNull(managedOwnerships);
        ArgumentNullException.ThrowIfNull(sessions);
        SpaceRootOwnership[] owners = managedOwnerships.ToArray();
        WriterSessionFootprint[] footprints = sessions.ToArray();
        WriterRootReservation[] protectedRootCopies =
            CopyProtectedRoots(protectedRoots);
        if (owners.Length > WriterAdmissionProtocol.MaximumSessions
            || footprints.Length > WriterAdmissionProtocol.MaximumSessions
            || owners.Any(owner => owner is null) || footprints.Any(session => session is null))
            throw new ArgumentException("writer.snapshot_entries");
        ControlState = controlState;
        CatalogState = catalogState;
        ProtocolVersion = protocolVersion;
        Generation = generation;
        ManagedOwnerships = Array.AsReadOnly(owners);
        Sessions = Array.AsReadOnly(footprints);
        ProtectedRoots = Array.AsReadOnly(protectedRootCopies);
    }

    public WriterControlState ControlState { get; }
    public WriterCatalogState CatalogState { get; }
    public int ProtocolVersion { get; }
    public long Generation { get; }
    public ReadOnlyCollection<SpaceRootOwnership> ManagedOwnerships { get; }
    public ReadOnlyCollection<WriterSessionFootprint> Sessions { get; }
    public ReadOnlyCollection<WriterRootReservation> ProtectedRoots { get; }

    private static WriterRootReservation[] CopyProtectedRoots(
        IEnumerable<WriterRootReservation>? roots)
    {
        if (roots is null)
        {
            return [];
        }

        WriterRootReservation[] copy = roots.ToArray();
        if (copy.Length > WriterAdmissionProtocol.MaximumProtectedRoots
            || copy.Any(root => root is null))
        {
            throw new ArgumentException(
                "writer.protected_roots_bounded",
                nameof(roots));
        }

        return copy;
    }
}
