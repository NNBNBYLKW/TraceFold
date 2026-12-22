using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Spaces;

public enum WriterRootReservationKind { ExistingDirectory, ProspectiveDirectory }
public enum WriterRootRelation { Unknown, Disjoint, Same, Contains, ContainedBy }
public enum WriterRootPurpose
{
    General, ManagedRestoreStaging, ManagedTemporaryWork, ManagedBackupDestination,
    ManagedLibraryIncoming,
    LegacyRestoreStaging, LegacyTemporaryWork, LegacyBackupDestination,
    LegacyLibraryIncoming
}

/// <summary>
/// Supplied physical evidence only, never a native proof, directory creation or
/// writer grant. Existing roots use their real identity. Prospective roots have
/// NO identity yet: only a retained verified ancestor and unresolved components.
/// A runtime must freshly prove absence/identity and refresh every reservation
/// under its global lock. NotFound, a path hash or this DTO is not that proof.
/// </summary>
public sealed class WriterRootReservation
{
    private WriterRootReservation(WriterRootReservationKind kind, RootIdentitySnapshot anchor,
        string[] unresolvedComponents, bool firstMissingComponentVerified = false,
        WriterRootPurpose purpose = WriterRootPurpose.General, Guid operationId = default)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        Kind = kind;
        Anchor = anchor;
        UnresolvedComponents = Array.AsReadOnly(unresolvedComponents);
        FirstMissingComponentVerified = firstMissingComponentVerified;
        Purpose = purpose;
        OperationId = operationId;
    }

    public static WriterRootReservation Existing(RootIdentitySnapshot root) =>
        new(WriterRootReservationKind.ExistingDirectory, root, []);

    public static WriterRootReservation Prospective(RootIdentitySnapshot nearestExistingAncestor,
        IEnumerable<string> unresolvedComponents, bool firstMissingComponentVerified = false)
    {
        ArgumentNullException.ThrowIfNull(unresolvedComponents);
        string[] components = unresolvedComponents.ToArray();
        if (components.Length is 0 or > 128 || components.Any(component => !IsStrictComponent(component)))
            throw new ArgumentException("writer.strict_unresolved_components_required", nameof(unresolvedComponents));
        return new(WriterRootReservationKind.ProspectiveDirectory, nearestExistingAncestor, components, firstMissingComponentVerified);
    }

    public WriterRootReservationKind Kind { get; }
    public RootIdentitySnapshot Anchor { get; }
    public ReadOnlyCollection<string> UnresolvedComponents { get; }
    public bool HasVerifiedAncestry => Anchor.AncestryVerified;
    public WriterRootPurpose Purpose { get; }
    public Guid OperationId { get; }
    public bool IsOperationRoot => Purpose != WriterRootPurpose.General;
    public bool IsForOwner(WriterOwnerKind kind) => PurposeMatchesOwner(Purpose, kind);
    public static bool PurposeMatchesOwner(WriterRootPurpose purpose, WriterOwnerKind kind) => kind == WriterOwnerKind.Managed
        ? purpose is WriterRootPurpose.ManagedRestoreStaging
            or WriterRootPurpose.ManagedTemporaryWork
            or WriterRootPurpose.ManagedBackupDestination
            or WriterRootPurpose.ManagedLibraryIncoming
        : kind == WriterOwnerKind.Legacy
            && purpose is WriterRootPurpose.LegacyRestoreStaging
                or WriterRootPurpose.LegacyTemporaryWork
                or WriterRootPurpose.LegacyBackupDestination
                or WriterRootPurpose.LegacyLibraryIncoming;

    /// <summary>Pure supplied intent, not proof that the private runtime created/owns this root.</summary>
    public WriterRootReservation WithOperationPurpose(WriterRootPurpose purpose, Guid operationId)
    {
        if (!Enum.IsDefined(purpose) || purpose == WriterRootPurpose.General
            || operationId == Guid.Empty) throw new ArgumentException("writer.operation_purpose_and_id_required");
        return new(Kind, Anchor, UnresolvedComponents.ToArray(), FirstMissingComponentVerified, purpose, operationId);
    }

    public bool SameReservationAs(WriterRootReservation other) =>
        Purpose == other.Purpose && OperationId == other.OperationId && RelateTo(other) == WriterRootRelation.Same;
    /// <summary>
    /// Supplied observation, not an identity or grant. Runtime must freshly prove
    /// the FIRST missing component, pin the ancestor, recheck it online, and hold
    /// every compared existing chain under the same short coordination lock.
    /// Never persist/reuse this flag as proof after reading registry metadata.
    /// </summary>
    public bool FirstMissingComponentVerified { get; }

    /// <summary>
    /// Components are compared only AFTER a matching physical anchor. We cannot
    /// locate a different existing descendant relative to an unresolved suffix;
    /// that relationship stays Unknown, never guessed from a path prefix.
    /// </summary>
    public WriterRootRelation RelateTo(WriterRootReservation other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!HasVerifiedAncestry || !other.HasVerifiedAncestry)
            return WriterRootRelation.Unknown;
        if (Anchor.Identity == other.Anchor.Identity)
        {
            if (IsComponentPrefix(UnresolvedComponents, other.UnresolvedComponents))
                return UnresolvedComponents.Count == other.UnresolvedComponents.Count
                    ? WriterRootRelation.Same : WriterRootRelation.Contains;
            if (IsComponentPrefix(other.UnresolvedComponents, UnresolvedComponents)) return WriterRootRelation.ContainedBy;
            // A not-yet-created short spelling cannot predict a future 8.3 alias.
            return UnresolvedComponents.Concat(other.UnresolvedComponents).Any(component => component.Contains('~'))
                ? WriterRootRelation.Unknown : WriterRootRelation.Disjoint;
        }

        // The same observed canonical anchor cannot have two fresh identities.
        if (StringComparer.OrdinalIgnoreCase.Equals(Anchor.CanonicalPath, other.Anchor.CanonicalPath))
            return WriterRootRelation.Unknown;
        bool firstIsAncestor = other.Anchor.AncestorIdentities.Contains(Anchor.Identity);
        bool secondIsAncestor = Anchor.AncestorIdentities.Contains(other.Anchor.Identity);
        if (firstIsAncestor && secondIsAncestor) return WriterRootRelation.Unknown;
        if (firstIsAncestor)
            return UnresolvedComponents.Count == 0 ? WriterRootRelation.Contains
                : FirstMissingComponentVerified ? WriterRootRelation.Disjoint : WriterRootRelation.Unknown;
        if (secondIsAncestor)
            return other.UnresolvedComponents.Count == 0 ? WriterRootRelation.ContainedBy
                : other.FirstMissingComponentVerified ? WriterRootRelation.Disjoint : WriterRootRelation.Unknown;
        return WriterRootRelation.Disjoint;
    }

    private static bool IsComponentPrefix(IReadOnlyList<string> parent, IReadOnlyList<string> child)
    {
        if (parent.Count > child.Count) return false;
        for (int i = 0; i < parent.Count; i++)
            if (!StringComparer.OrdinalIgnoreCase.Equals(parent[i], child[i])) return false;
        return true;
    }

    private static bool IsStrictComponent(string? component)
    {
        if (string.IsNullOrWhiteSpace(component) || component.Length > 255
            || component is "." or ".." || component.EndsWith(' ') || component.EndsWith('.')
            || component.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c)))
            return false;
        for (int i = 0; i < component.Length; i++)
        {
            if (!char.IsSurrogate(component[i])) continue;
            if (!char.IsHighSurrogate(component[i]) || i + 1 >= component.Length
                || !char.IsLowSurrogate(component[++i])) return false;
        }
        string stem = component.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
            || stem.StartsWith("LPT", StringComparison.Ordinal))
            && (stem[3] is >= '1' and <= '9' or '\u00b9' or '\u00b2' or '\u00b3'));
    }
}
