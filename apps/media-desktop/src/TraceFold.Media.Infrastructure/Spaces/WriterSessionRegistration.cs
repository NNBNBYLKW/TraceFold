using System.Collections.ObjectModel;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public enum WriterRegistrationPhase { Creating, Initializing, Registered }

/// <summary>Persisted references only. Cached ancestry/liveness is never an authority.</summary>
public sealed class WriterRootRegistration
{
    public WriterRootRegistration(string anchorPath, RootIdentity anchorIdentity,
        IEnumerable<string> unresolvedComponents, WriterRootPurpose purpose = WriterRootPurpose.General, Guid operationId = default,
        string? originParentPath = null, RootIdentity? originParentIdentity = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(anchorPath);
        ArgumentNullException.ThrowIfNull(anchorIdentity);
        ArgumentNullException.ThrowIfNull(unresolvedComponents);
        if (!Path.IsPathFullyQualified(anchorPath)) throw new ArgumentException("writer.root_absolute_required");
        if (!Enum.IsDefined(purpose) || (purpose == WriterRootPurpose.General ? operationId != Guid.Empty : operationId == Guid.Empty))
            throw new ArgumentException("writer.root_purpose_or_operation_id");
        bool explicitParent = purpose is WriterRootPurpose.ManagedBackupDestination or WriterRootPurpose.LegacyBackupDestination
            or WriterRootPurpose.ManagedLibraryIncoming or WriterRootPurpose.LegacyLibraryIncoming;
        if ((originParentPath is null) != (originParentIdentity is null)
            || (originParentPath is not null && !Path.IsPathFullyQualified(originParentPath))
            || (purpose == WriterRootPurpose.General && originParentPath is not null)
            || (explicitParent && originParentPath is null)) throw new ArgumentException("writer.operation_origin_required");
        string[] components = unresolvedComponents.ToArray();
        // Reuse the one component contract; this synthetic snapshot proves NOTHING.
        if (components.Length != 0)
            _ = WriterRootReservation.Prospective(new RootIdentitySnapshot(anchorIdentity, anchorPath, [], false), components);
        AnchorPath = anchorPath;
        AnchorIdentity = anchorIdentity;
        UnresolvedComponents = Array.AsReadOnly(components);
        Purpose = purpose;
        OperationId = operationId;
        OriginParentPath = originParentPath;
        OriginParentIdentity = originParentIdentity;
    }

    public string AnchorPath { get; }
    public RootIdentity AnchorIdentity { get; }
    public ReadOnlyCollection<string> UnresolvedComponents { get; }
    public bool IsProspective => UnresolvedComponents.Count != 0;
    public WriterRootPurpose Purpose { get; }
    public Guid OperationId { get; }
    public string? OriginParentPath { get; }
    public RootIdentity? OriginParentIdentity { get; }
}

/// <summary>
/// Creating may have no target identity, descriptor or ownership yet. Header1
/// compatibility is strictly the old producer's single existing managed dataRoot
/// in Registered phase; it cannot represent extra or prospective reservations.
/// </summary>
public sealed class WriterSessionRegistration
{
    public WriterSessionRegistration(WriterSessionReference reference, WriterSessionState state,
        WriterRegistrationPhase phase, long revision, int leaseHeaderVersion,
        IEnumerable<WriterRootRegistration> roots)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentOutOfRangeException.ThrowIfLessThan(revision, 1);
        WriterRootRegistration[] copy = roots.ToArray();
        if (state is not (WriterSessionState.Active or WriterSessionState.Closing or WriterSessionState.CrashedUnconfirmed)
            || !Enum.IsDefined(phase) || leaseHeaderVersion is not (1 or 2)
            || copy.Length is 0 or > WriterAdmissionProtocol.MaximumRootsPerSession || copy.Any(root => root is null)
            || (leaseHeaderVersion == 1 && (reference.Kind != WriterOwnerKind.Managed
                || phase != WriterRegistrationPhase.Registered || copy.Length != 1 || copy[0].IsProspective
                || copy[0].Purpose != WriterRootPurpose.General))
            || copy[0].Purpose != WriterRootPurpose.General
            || copy.Any(root => root.Purpose != WriterRootPurpose.General && (!WriterRootReservation.PurposeMatchesOwner(root.Purpose, reference.Kind)
                || phase != WriterRegistrationPhase.Registered || leaseHeaderVersion != 2))
            || copy.Where(root => root.Purpose != WriterRootPurpose.General).Select(root => root.OperationId).Distinct().Count()
                != copy.Count(root => root.Purpose != WriterRootPurpose.General)
            || (phase == WriterRegistrationPhase.Creating && !copy[0].IsProspective))
            throw new ArgumentException("writer.registration_shape");
        Reference = reference;
        State = state;
        Phase = phase;
        Revision = revision;
        LeaseHeaderVersion = leaseHeaderVersion;
        Roots = Array.AsReadOnly(copy);
    }

    public WriterSessionReference Reference { get; }
    public WriterSessionState State { get; }
    public WriterRegistrationPhase Phase { get; }
    public long Revision { get; }
    public int LeaseHeaderVersion { get; }
    public ReadOnlyCollection<WriterRootRegistration> Roots { get; }

    public WriterSessionRegistration WithState(WriterSessionState state) =>
        new(Reference, state, Phase, Revision, LeaseHeaderVersion, Roots);
}
