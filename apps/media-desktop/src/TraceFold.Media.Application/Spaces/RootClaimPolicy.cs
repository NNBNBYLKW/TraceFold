namespace TraceFold.Media.Application.Spaces;

public enum RootClaimDecision
{
    Unknown,
    AllowedByPureModel,
    RegistryUnavailable,
    RegistryInconsistent,
    InvalidOperation,
    UnsupportedWriterBoundary,
    UnknownPhysicalIdentity,
    ExternalWriteRootUnsupported,
    SameIdClone,
    PersistentOwnershipConflict,
    OwnershipMissing,
    OwnershipAlreadyExists,
    DescriptorHashMismatch,
    ActiveWriterConflict
}

/// <summary>
/// Pure preflight over supplied evidence, not acquisition or proof of OS locks.
/// AllowedByPureModel never authorizes storage access without an actual lease.
/// Old nonparticipating binaries cannot be excluded by this protocol alone.
/// </summary>
public static class RootClaimPolicy
{
    public static RootClaimDecision Evaluate(RootClaimRequest request, RootClaimRegistrySnapshot registry)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(registry);
        if (registry.State != RootClaimRegistryState.Ready)
        {
            return RootClaimDecision.RegistryUnavailable;
        }

        if (request.Operation is not (RootClaimOperation.CreateManagedSpace or RootClaimOperation.OpenExistingSpace))
        {
            return RootClaimDecision.InvalidOperation;
        }

        if (request.WriterBoundary != RootWriterBoundary.CooperatingManagedWritersOnly)
        {
            return RootClaimDecision.UnsupportedWriterBoundary;
        }

        RootIdentitySnapshot root = request.Context.DataRoot;
        if (!root.AncestryVerified
            || request.WriteRoots.Any(r => !r.AncestryVerified)
            || registry.Ownerships.Any(o => !o.Root.AncestryVerified))
        {
            return RootClaimDecision.UnknownPhysicalIdentity;
        }

        if (request.WriteRoots.Any(r => !Contains(root, r)))
        {
            return RootClaimDecision.ExternalWriteRootUnsupported;
        }

        // Inspect every ownership, even when another record has the same ID.
        for (int i = 0; i < registry.Ownerships.Count; i++)
        {
            SpaceRootOwnership owner = registry.Ownerships[i];
            for (int j = i + 1; j < registry.Ownerships.Count; j++)
            {
                SpaceRootOwnership other = registry.Ownerships[j];
                if (owner.SpaceId == other.SpaceId || Overlaps(owner.Root, other.Root))
                {
                    return RootClaimDecision.RegistryInconsistent;
                }
            }
        }

        var claimIds = new HashSet<Guid>();
        var claimedSpaces = new HashSet<SpaceId>();
        foreach (RootClaimLeaseReference claim in registry.LiveClaims)
        {
            if (!claimIds.Add(claim.ClaimId) || !claimedSpaces.Add(claim.SpaceId)
                || !registry.Ownerships.Any(o => o.SpaceId == claim.SpaceId && o.Root.Identity == claim.RootIdentity))
            {
                return RootClaimDecision.RegistryInconsistent;
            }
        }

        SpaceRootOwnership? matching = null;
        foreach (SpaceRootOwnership owner in registry.Ownerships)
        {
            if (owner.SpaceId == request.Context.SpaceId)
            {
                if (owner.Root.Identity != root.Identity)
                {
                    return RootClaimDecision.SameIdClone;
                }

                matching = owner;
            }
            else if (Overlaps(owner.Root, root))
            {
                return RootClaimDecision.PersistentOwnershipConflict;
            }
        }

        // No same-Space exception for another live acquisition/process.
        if (registry.LiveClaims.Any(c => c.SpaceId == request.Context.SpaceId || c.RootIdentity == root.Identity))
        {
            return RootClaimDecision.ActiveWriterConflict;
        }

        if (request.Operation == RootClaimOperation.OpenExistingSpace && matching is null)
        {
            return RootClaimDecision.OwnershipMissing;
        }

        if (request.Operation == RootClaimOperation.CreateManagedSpace && matching is not null)
        {
            return RootClaimDecision.OwnershipAlreadyExists;
        }

        if (matching is not null && matching.DescriptorSha256 != request.Context.DescriptorSha256)
        {
            return RootClaimDecision.DescriptorHashMismatch;
        }

        return RootClaimDecision.AllowedByPureModel;
    }

    private static bool Contains(RootIdentitySnapshot parent, RootIdentitySnapshot child) =>
        parent.Identity == child.Identity || child.AncestorIdentities.Contains(parent.Identity);

    private static bool Overlaps(RootIdentitySnapshot first, RootIdentitySnapshot second) =>
        Contains(first, second) || Contains(second, first);
}
