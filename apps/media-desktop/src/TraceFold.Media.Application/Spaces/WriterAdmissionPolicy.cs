namespace TraceFold.Media.Application.Spaces;

public enum WriterAdmissionDecision
{
    Unknown, AllowedByPureModel, ControlUnavailable, UnsupportedProtocol, CatalogUnavailable,
    CatalogNotInitialized, StaleGeneration, SnapshotInconsistent, InvalidRequest,
    UnknownPhysicalIdentity, UnknownRootRelationship, SessionIdentityConflict, SessionNotActive,
    QuiescenceUnconfirmed, StaleRevision, UsedRootUnionWouldShrink, WriteRootConflict,
    PersistentOwnershipConflict, ManagedOwnershipMissing, ManagedOwnershipAlreadyExists,
    SameIdClone, ExternalManagedWriteRootUnsupported
}

/// <summary>
/// Pure necessary preconditions only. AllowedByPureModel is NOT readiness,
/// a created directory, an OS lease, a live private session or proof of child
/// quiescence. Runtime v2 must mint sessions, atomically read/check/publish all
/// roots, preserve descriptor authority and retain guards for the writer lifetime.
/// This class neither changes v1 policy nor enables production admission.
/// </summary>
public static class WriterAdmissionPolicy
{
    public static WriterAdmissionDecision Evaluate(WriterAdmissionRequest request,
        WriterAdmissionSnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot.ControlState != WriterControlState.Healthy)
            return WriterAdmissionDecision.ControlUnavailable;
        if (snapshot.ProtocolVersion != WriterAdmissionProtocol.Version)
            return WriterAdmissionDecision.UnsupportedProtocol;
        if (snapshot.CatalogState is not (WriterCatalogState.NotInitialized or WriterCatalogState.Initialized))
            return WriterAdmissionDecision.CatalogUnavailable;
        if (request.ExpectedGeneration != snapshot.Generation)
            return WriterAdmissionDecision.StaleGeneration;
        if (!ValidPurpose(request)) return WriterAdmissionDecision.InvalidRequest;
        if (request.UsedRootUnion.Any(root => root.IsOperationRoot)
            && (request.Purpose != WriterAdmissionPurpose.ReenterSession
                || request.UsedRootUnion.Any(root => root.IsOperationRoot && !root.IsForOwner(request.Reference.Kind))))
            return WriterAdmissionDecision.InvalidRequest;
        if (request.Reference.Kind == WriterOwnerKind.Managed
            && snapshot.CatalogState != WriterCatalogState.Initialized)
            return WriterAdmissionDecision.CatalogNotInitialized;
        if (request.UsedRootUnion.Any(root => !root.HasVerifiedAncestry)
            || snapshot.ManagedOwnerships.Any(owner => !owner.Root.AncestryVerified)
            || snapshot.ProtectedRoots.Any(root => !root.HasVerifiedAncestry)
            || snapshot.Sessions.Any(session => session.UsedRootUnion.Any(root => !root.HasVerifiedAncestry)))
            return WriterAdmissionDecision.UnknownPhysicalIdentity;
        if (!IsConsistent(snapshot, cancellationToken)) return WriterAdmissionDecision.SnapshotInconsistent;

        foreach (WriterRootReservation root in request.UsedRootUnion)
        foreach (WriterRootReservation protectedRoot in snapshot.ProtectedRoots)
        {
            WriterRootRelation relation = root.RelateTo(protectedRoot);
            if (relation == WriterRootRelation.Unknown)
                return WriterAdmissionDecision.UnknownRootRelationship;
            if (relation != WriterRootRelation.Disjoint)
                return WriterAdmissionDecision.WriteRootConflict;
        }

        WriterSessionFootprint? current = snapshot.Sessions.SingleOrDefault(session => session.Reference == request.Reference);
        if (current is null)
        {
            if (request.Purpose == WriterAdmissionPurpose.ReenterSession || request.ExpectedRevision != 0)
                return WriterAdmissionDecision.StaleRevision;
        }
        else
        {
            if (current.State == WriterSessionState.CrashedUnconfirmed
                || current.LeaseObservation != WriterLeaseObservation.HeldBySession)
                return WriterAdmissionDecision.QuiescenceUnconfirmed;
            if (current.State != WriterSessionState.Active) return WriterAdmissionDecision.SessionNotActive;
            if (current.Phase == WriterSessionPhase.Creating) return WriterAdmissionDecision.SessionNotActive;
            if (request.Purpose is WriterAdmissionPurpose.CreateManaged or WriterAdmissionPurpose.OpenManaged)
                return WriterAdmissionDecision.InvalidRequest; // A new acquire is not private-session reentry.
            if (request.ExpectedRevision != current.Revision) return WriterAdmissionDecision.StaleRevision;
            if (current.UsedRootUnion.Any(oldRoot => !request.UsedRootUnion.Any(
                root => oldRoot.SameReservationAs(root))))
                return WriterAdmissionDecision.UsedRootUnionWouldShrink;
        }

        foreach (WriterSessionFootprint session in snapshot.Sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (session.Reference == request.Reference) continue;
            if (session.Reference.LeaseId == request.Reference.LeaseId
                || SameLogicalOwner(session.Reference, request.Reference))
                return session.State == WriterSessionState.CrashedUnconfirmed
                    || session.LeaseObservation != WriterLeaseObservation.HeldBySession
                    ? WriterAdmissionDecision.QuiescenceUnconfirmed : WriterAdmissionDecision.SessionIdentityConflict;
            foreach (WriterRootReservation root in request.UsedRootUnion)
            foreach (WriterRootReservation reserved in session.UsedRootUnion)
            {
                WriterRootRelation relation = root.RelateTo(reserved);
                if (relation == WriterRootRelation.Unknown) return WriterAdmissionDecision.UnknownRootRelationship;
                if (relation != WriterRootRelation.Disjoint)
                    return session.State == WriterSessionState.CrashedUnconfirmed
                        || session.LeaseObservation != WriterLeaseObservation.HeldBySession
                        ? WriterAdmissionDecision.QuiescenceUnconfirmed : WriterAdmissionDecision.WriteRootConflict;
            }
        }

        SpaceRootOwnership? matching = null;
        foreach (SpaceRootOwnership owner in snapshot.ManagedOwnerships)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Reference.ManagedSpaceId == owner.SpaceId)
            {
                matching = owner;
                continue;
            }
            foreach (WriterRootReservation root in request.UsedRootUnion)
            {
                WriterRootRelation relation = WriterRootReservation.Existing(owner.Root).RelateTo(root);
                if (relation == WriterRootRelation.Unknown) return WriterAdmissionDecision.UnknownRootRelationship;
                if (relation != WriterRootRelation.Disjoint) return WriterAdmissionDecision.PersistentOwnershipConflict;
            }
        }

        if (request.Reference.Kind == WriterOwnerKind.Managed)
        {
            WriterRootReservation dataRoot = request.UsedRootUnion[0];
            if (dataRoot.Purpose != WriterRootPurpose.General || dataRoot.OperationId != Guid.Empty)
                return WriterAdmissionDecision.InvalidRequest;
            if (matching is not null && WriterRootReservation.Existing(matching.Root).RelateTo(dataRoot) != WriterRootRelation.Same)
                return WriterAdmissionDecision.SameIdClone;
            if (request.Purpose == WriterAdmissionPurpose.CreateManaged && matching is not null)
                return WriterAdmissionDecision.ManagedOwnershipAlreadyExists;
            if ((request.Purpose is WriterAdmissionPurpose.OpenManaged or WriterAdmissionPurpose.ReenterSession) && matching is null)
                return WriterAdmissionDecision.ManagedOwnershipMissing;
            foreach (WriterRootReservation root in request.UsedRootUnion)
            {
                WriterRootRelation relation = dataRoot.RelateTo(root);
                if (relation == WriterRootRelation.Unknown) return WriterAdmissionDecision.UnknownRootRelationship;
                if (relation is not (WriterRootRelation.Same or WriterRootRelation.Contains)
                    && !(relation == WriterRootRelation.Disjoint && root.IsOperationRoot && root.OperationId != Guid.Empty))
                    return WriterAdmissionDecision.ExternalManagedWriteRootUnsupported;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return WriterAdmissionDecision.AllowedByPureModel;
    }

    private static bool ValidPurpose(WriterAdmissionRequest request) => request.Reference.Kind switch
    {
        WriterOwnerKind.Legacy => request.Purpose is WriterAdmissionPurpose.LegacyWrite or WriterAdmissionPurpose.ReenterSession,
        WriterOwnerKind.Managed => request.Purpose is WriterAdmissionPurpose.CreateManaged
            or WriterAdmissionPurpose.OpenManaged or WriterAdmissionPurpose.ReenterSession,
        _ => false
    };

    private static bool SameLogicalOwner(WriterSessionReference first, WriterSessionReference second) =>
        first.Kind == second.Kind && (first.Kind == WriterOwnerKind.Legacy
            ? first.LegacyOwnerInstanceId == second.LegacyOwnerInstanceId : first.ManagedSpaceId == second.ManagedSpaceId);

    private static bool IsConsistent(WriterAdmissionSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (snapshot.CatalogState == WriterCatalogState.NotInitialized
            && (snapshot.ManagedOwnerships.Count != 0 || snapshot.Sessions.Any(s => s.Reference.Kind == WriterOwnerKind.Managed)))
            return false;
        for (int i = 0; i < snapshot.ProtectedRoots.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriterRootReservation protectedRoot = snapshot.ProtectedRoots[i];
            if (protectedRoot.Purpose != WriterRootPurpose.General
                || protectedRoot.OperationId != Guid.Empty)
                return false;
            for (int j = i + 1; j < snapshot.ProtectedRoots.Count; j++)
            {
                WriterRootRelation relation = protectedRoot.RelateTo(
                    snapshot.ProtectedRoots[j]);
                if (relation != WriterRootRelation.Disjoint)
                    return false;
            }
            foreach (SpaceRootOwnership owner in snapshot.ManagedOwnerships)
            {
                WriterRootRelation relation = protectedRoot.RelateTo(
                    WriterRootReservation.Existing(owner.Root));
                if (relation != WriterRootRelation.Disjoint)
                    return false;
            }
        }
        for (int i = 0; i < snapshot.ManagedOwnerships.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SpaceRootOwnership owner = snapshot.ManagedOwnerships[i];
            for (int j = i + 1; j < snapshot.ManagedOwnerships.Count; j++)
                if (owner.SpaceId == snapshot.ManagedOwnerships[j].SpaceId
                    || WriterRootReservation.Existing(owner.Root).RelateTo(
                        WriterRootReservation.Existing(snapshot.ManagedOwnerships[j].Root)) != WriterRootRelation.Disjoint)
                    return false;
        }
        for (int i = 0; i < snapshot.Sessions.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriterSessionFootprint session = snapshot.Sessions[i];
            if (session.State is not (WriterSessionState.Active or WriterSessionState.Closing or WriterSessionState.CrashedUnconfirmed)
                || session.LeaseObservation is not (WriterLeaseObservation.HeldBySession or WriterLeaseObservation.ParentLeaseAvailable)
                || session.Phase is not (WriterSessionPhase.Creating or WriterSessionPhase.Initializing or WriterSessionPhase.Registered))
                return false;
            if (session.UsedRootUnion[0].Purpose != WriterRootPurpose.General
                || session.UsedRootUnion.Any(root => root.IsOperationRoot
                    && (root.OperationId == Guid.Empty || !root.IsForOwner(session.Reference.Kind)
                        || session.Phase != WriterSessionPhase.Registered))) return false;
            foreach (WriterRootReservation protectedRoot in snapshot.ProtectedRoots)
            {
                foreach (WriterRootReservation root in session.UsedRootUnion)
                    if (root.RelateTo(protectedRoot) != WriterRootRelation.Disjoint)
                        return false;
            }
            foreach (SpaceRootOwnership owner in snapshot.ManagedOwnerships)
            {
                bool ownManaged = session.Reference.ManagedSpaceId == owner.SpaceId;
                if (ownManaged && session.Phase == WriterSessionPhase.Creating) return false;
                foreach (WriterRootReservation root in session.UsedRootUnion)
                {
                    WriterRootRelation relation = WriterRootReservation.Existing(owner.Root).RelateTo(root);
                    if (ownManaged ? relation is not (WriterRootRelation.Same or WriterRootRelation.Contains)
                            && !(relation == WriterRootRelation.Disjoint && root.IsOperationRoot && root.OperationId != Guid.Empty)
                        : relation != WriterRootRelation.Disjoint) return false;
                }
            }
            if (session.Reference.Kind == WriterOwnerKind.Managed
                && session.Phase != WriterSessionPhase.Creating
                && !snapshot.ManagedOwnerships.Any(owner => owner.SpaceId == session.Reference.ManagedSpaceId)) return false;
            for (int j = i + 1; j < snapshot.Sessions.Count; j++)
            {
                WriterSessionFootprint other = snapshot.Sessions[j];
                if (session.Reference.LeaseId == other.Reference.LeaseId || SameLogicalOwner(session.Reference, other.Reference))
                    return false;
                foreach (WriterRootReservation root in session.UsedRootUnion)
                foreach (WriterRootReservation otherRoot in other.UsedRootUnion)
                    if (root.RelateTo(otherRoot) != WriterRootRelation.Disjoint) return false;
            }
        }
        return true;
    }
}
