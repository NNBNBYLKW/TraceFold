using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private IRootIdentityHandle CreateContainedLegacyRoot(LegacySession own, string parentDirectory,
        string directoryName, CancellationToken token)
    {
        OwnedSpaceDirectory.RequireLeaf(directoryName);
        _ = LegacyPaths([parentDirectory]);
        token.ThrowIfCancellationRequested();
        SpaceRegistryFile.Session? locked = null;
        var temporary = new List<IRootIdentityHandle>();
        var stale = new List<FileStream>();
        IRootIdentityHandle? result = null;
        Exception? primary = null;
        try
        {
            locked = _registry.OpenAdmissionSession();
            RequireLegacyRecord(locked, own);
            AdmissionView view = RefreshAdmission(locked, own.Reference, temporary, stale, token);
            WriterSessionFootprint active = view.Snapshot.Sessions.Single(s => s.Reference == own.Reference);
            RootIdentitySnapshot parent = Resolve(parentDirectory, temporary);
            if (!active.UsedRootUnion.Any(scope => scope.Kind == WriterRootReservationKind.ExistingDirectory
                && scope.RelateTo(WriterRootReservation.Existing(parent)) is WriterRootRelation.Same or WriterRootRelation.Contains))
                throw new SpaceClaimException("writer.created_leaf_must_be_inside_admitted_root");
            RejectLegacyDescriptorBoundary(parent);
            var prospective = new WriterRootRegistration(parent.CanonicalPath, parent.Identity, [directoryName]);
            WriterRootReservation missing = RequireFreshLeaf(prospective, temporary, locked.NamespaceSnapshot);
            RequireAdmission(new WriterAdmissionRequest(own.Reference, WriterAdmissionPurpose.ReenterSession,
                locked.Document.Generation, own.Revision, active.UsedRootUnion), view.Snapshot, token);
            string target = Path.Combine(missing.Anchor.CanonicalPath, directoryName);
            if (!OwnedSpaceDirectory.TryCreate(target, new List<string>()))
                throw new SpaceClaimException("space.creation_target_already_exists");
            result = _resolver.Resolve(target);
            if (!result.Snapshot.AncestryVerified || !result.Snapshot.AncestorIdentities.Contains(parent.Identity))
                throw new SpaceClaimException("writer.created_leaf_parent_changed");
            RequireDirectCreatedParent(result.Snapshot, parent.Identity, temporary);
            // The already durable whole-root claim covers this contained mkdir.
            // It is not an external root/adoption, so no union entry is removed
            // or prospective ownership invented. The returned use pins the leaf.
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        foreach (IRootIdentityHandle guard in temporary) DisposeCreationResource(guard, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        if (primary is not null || cleanup.Count != 0)
        {
            if (result is not null) DisposeCreationResource(result, cleanup);
            ThrowOwnedOperationFailures(primary, cleanup, "writer.contained_creation_cleanup_failed");
        }
        return result ?? throw new SpaceClaimException("writer.created_leaf_missing");
    }

    private WriterRootReservation RefreshRootReservation(WriterRootRegistration registration,
        List<IRootIdentityHandle> guards)
    {
        RootIdentitySnapshot current = Resolve(registration.AnchorPath, guards);
        if (current.Identity != registration.AnchorIdentity)
            throw new SpaceClaimException("writer.reservation_anchor_changed");
        for (int i = 0; i < registration.UnresolvedComponents.Count; i++)
        {
            string candidate = Path.Combine(current.CanonicalPath, registration.UnresolvedComponents[i]);
            IRootIdentityHandle? child = null;
            try { child = _resolver.Resolve(candidate); }
            catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found") { }
            if (child is null)
            {
                // Initial 2/3 is only absence evidence. Re-open the pinned parent
                // AFTER that observation so offline/changed identity is not missing.
                RootIdentitySnapshot online = Resolve(current.CanonicalPath, guards);
                if (online.Identity != current.Identity)
                    throw new SpaceClaimException("writer.missing_parent_changed");
                return WithRootPurpose(WriterRootReservation.Prospective(online,
                    registration.UnresolvedComponents.Skip(i), firstMissingComponentVerified: true), registration);
            }
            guards.Add(child);
            RootIdentitySnapshot next = child.Snapshot;
            if (!next.AncestryVerified || !next.AncestorIdentities.Contains(current.Identity))
                throw new SpaceClaimException("writer.prospective_alias_outside_anchor");
            current = next;
        }
        // Observation for conflict checks ONLY. This never promotes/adopts the
        // persisted reservation or manufactures a private creation proof.
        return WithRootPurpose(WriterRootReservation.Existing(current), registration);
    }

    private static WriterRootReservation WithRootPurpose(WriterRootReservation root, WriterRootRegistration registration) =>
        registration.Purpose == WriterRootPurpose.General ? root : root.WithOperationPurpose(registration.Purpose, registration.OperationId);

    private void RequireDirectCreatedParent(RootIdentitySnapshot child, RootIdentity parent,
        List<IRootIdentityHandle> guards)
    {
        string path = Path.GetDirectoryName(child.CanonicalPath)
            ?? throw new SpaceClaimException("writer.created_parent_unknown");
        if (Resolve(path, guards).Identity != parent)
            throw new SpaceClaimException("writer.created_direct_parent_changed");
    }

    private RootCreation StartRootCreation(SpaceDescriptor? descriptor, string parentDirectory,
        string directoryName, bool initializeCatalog, CreationProgress progress, CancellationToken token)
    {
        OwnedSpaceDirectory.RequireLeaf(directoryName);
        ArgumentException.ThrowIfNullOrWhiteSpace(parentDirectory);
        if (!Path.IsPathFullyQualified(parentDirectory)) throw new ArgumentException("writer.creation_parent_absolute");
        token.ThrowIfCancellationRequested();
        SpaceRegistryFile.Session? locked = null;
        var retained = new List<IRootIdentityHandle>();
        var temporary = new List<IRootIdentityHandle>();
        var stale = new List<FileStream>();
        FileStream? file = null;
        RootCreation? result = null;
        Exception? primary = null;
        try
        {
            locked = descriptor is null || initializeCatalog
                ? _registry.EnsureAdmissionSession(progress.KnownOwnedPaths) : _registry.OpenAdmissionSession();
            if (descriptor is not null && (initializeCatalog
                ? locked.Document.CatalogState != WriterCatalogState.NotInitialized
                : locked.Document.CatalogState != WriterCatalogState.Initialized))
                throw new SpaceClaimException(initializeCatalog ? "space.catalog_already_initialized" : "space.catalog_not_initialized");
            AdmissionView view = RefreshAdmission(locked, null, temporary, stale, token);
            RootIdentitySnapshot parent = Resolve(parentDirectory, retained);
            RejectLegacyDescriptorBoundary(parent);
            if (parent.Identity == locked.NamespaceIdentity || parent.AncestorIdentities.Contains(locked.NamespaceIdentity))
                throw new SpaceClaimException("writer.creation_parent_inside_namespace");
            var reservation = new WriterRootRegistration(parent.CanonicalPath, parent.Identity, [directoryName]);
            WriterRootReservation candidate = RequireFreshLeaf(reservation, temporary, locked.NamespaceSnapshot);
            WriterSessionReference reference = descriptor is null
                ? WriterSessionReference.ForLegacy(new LegacyOwnerInstanceId(Guid.NewGuid()), _processEpoch, Guid.NewGuid())
                : WriterSessionReference.ForManaged(descriptor.SpaceId, _processEpoch, Guid.NewGuid());
            WriterCatalogState catalog = descriptor is null ? locked.Document.CatalogState : WriterCatalogState.Initialized;
            var proposedView = new WriterAdmissionSnapshot(WriterControlState.Healthy, catalog, WriterAdmissionProtocol.Version,
                view.Snapshot.Generation, view.Snapshot.ManagedOwnerships, view.Snapshot.Sessions, view.Snapshot.ProtectedRoots);
            RequireAdmission(new WriterAdmissionRequest(reference, descriptor is null ? WriterAdmissionPurpose.LegacyWrite
                : WriterAdmissionPurpose.CreateManaged, locked.Document.Generation, 0, [candidate]), proposedView, token);
            var creating = new WriterSessionRegistration(reference, WriterSessionState.Active,
                WriterRegistrationPhase.Creating, 1, 2, [reservation]);
            file = locked.CreateWriterLease(creating, progress.KnownOwnedPaths);
            retained.Add(locked.DetachNamespaceGuard());
            result = new RootCreation(this, creating, locked.NamespaceIdentity, checked(locked.Document.Generation + 1),
                file, retained, progress);
            var next = new SpaceRegistryDocument(locked.Document.UserScope, checked(locked.Document.Generation + 1),
                catalog, locked.Document.Ownerships, view.Observed.Append(creating));
            progress.Stage = "creating_registration_commit";
            try { locked.Commit(next); progress.CreatingReservationCommitted = true; }
            catch (SpaceMetadataPublicationException publication)
            {
                progress.CreatingReservationCommitted = PublicationCommitted(publication);
                throw;
            }
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        foreach (IRootIdentityHandle guard in temporary) DisposeCreationResource(guard, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        if (primary is not null || cleanup.Count != 0 || result is null)
        {
            if (file is not null) DisposeCreationResource(file, cleanup);
            foreach (IRootIdentityHandle guard in retained) DisposeCreationResource(guard, cleanup);
            ThrowOwnedOperationFailures(primary, cleanup, "writer.creating_registration_cleanup_failed", SpacesFailurePhase.OperationReservation);
            throw new SpaceClaimException("writer.creating_registration_incomplete");
        }
        return result;
    }

    private WriterRootReservation RequireFreshLeaf(WriterRootRegistration root, List<IRootIdentityHandle> guards,
        RootIdentitySnapshot namespaceRoot)
    {
        WriterRootReservation fresh = RefreshRootReservation(root, guards);
        if (fresh.Kind != WriterRootReservationKind.ProspectiveDirectory
            || fresh.UnresolvedComponents.Count != 1 || fresh.Anchor.Identity != root.AnchorIdentity)
            throw new SpaceClaimException("space.creation_target_already_exists");
        if (fresh.RelateTo(WriterRootReservation.Existing(namespaceRoot)) != WriterRootRelation.Disjoint)
            throw new SpaceClaimException("writer.new_root_overlaps_namespace");
        return fresh;
    }

    private void PromoteCreatedRoot(RootCreation own, SpaceDescriptor? descriptor, CancellationToken token)
    {
        SpaceRegistryFile.Session? locked = null;
        var temporary = new List<IRootIdentityHandle>();
        var stale = new List<FileStream>();
        Exception? primary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration old = RequireRootCreation(locked, own);
            if (old.Phase != WriterRegistrationPhase.Creating || old.Roots.Count != 1)
                throw new SpaceClaimException("writer.creating_phase_required");
            AdmissionView view = RefreshAdmission(locked, own.Reference, temporary, stale, token);
            WriterRootRegistration reserved = old.Roots[0];
            WriterRootReservation candidate = RequireFreshLeaf(reserved, temporary, locked.NamespaceSnapshot);
            RequireCreationCandidate(own.Reference, [candidate], view, token);
            long generation = locked.Document.Generation;
            string target = Path.Combine(candidate.Anchor.CanonicalPath, candidate.UnresolvedComponents[0]);
            own.Progress.Stage = "owned_root_creation";
            if (!OwnedSpaceDirectory.TryCreate(target, own.Progress.KnownOwnedPaths))
                throw new SpaceClaimException("space.creation_target_already_exists");
            IRootIdentityHandle targetGuard = _resolver.Resolve(target);
            own.Guards.Add(targetGuard);
            RootIdentitySnapshot root = targetGuard.Snapshot;
            if (root.Identity == candidate.Anchor.Identity || !root.AncestorIdentities.Contains(candidate.Anchor.Identity))
                throw new SpaceClaimException("writer.created_root_parent_changed");
            RequireDirectCreatedParent(root, candidate.Anchor.Identity, temporary);
            // Only this constructor call site follows an actual successful mkdir,
            // fresh target/parent resolution and an already durable reservation.
            var proof = new OwnedRootCreationProof(this, own.Reference, old.Revision, generation,
                locked.NamespaceIdentity, reserved, candidate.Anchor.Identity, targetGuard);
            RootIdentitySnapshot parentAgain = Resolve(reserved.AnchorPath, temporary);
            if (parentAgain.Identity != proof.ParentIdentity) throw new SpaceClaimException("writer.creation_parent_changed");
            AdmissionView afterCreation = RefreshAdmission(locked, own.Reference, temporary, stale, token, view);
            RequireCreationCandidate(own.Reference, [WriterRootReservation.Existing(root)], afterCreation, token);
            SpaceRootRegistration? ownership = null;
            if (descriptor is not null)
            {
                foreach (string relative in new[] { SpaceDescriptorContract.DatabaseDirectory, SpaceDescriptorContract.LibraryDirectory,
                    SpaceDescriptorContract.InboxDirectory, SpaceDescriptorContract.WorkDirectory, SpaceDescriptorContract.SoftwareDirectory,
                    SpaceDescriptorContract.CacheDirectory, SpaceDescriptorContract.LogsDirectory })
                {
                    token.ThrowIfCancellationRequested();
                    string path = Path.Combine(root.CanonicalPath, relative);
                    if (!OwnedSpaceDirectory.TryCreate(path, own.Progress.KnownOwnedPaths))
                        throw new SpaceClaimException("space.new_managed_directory_already_exists");
                    RootIdentitySnapshot role = Resolve(path, own.Guards);
                    if (!role.AncestorIdentities.Contains(root.Identity)) throw new SpaceClaimException("writer.created_role_outside_root");
                }
                byte[] bytes = SpaceDescriptorCodec.Serialize(descriptor);
                var reference = new RootClaimLeaseReference(own.Reference.LeaseId, own.Reference.ProcessEpoch, descriptor.SpaceId, root.Identity);
                SpaceCreationIntent.CreateIncomplete(root, reference, SpaceDescriptorCodec.ComputeRawSha256(bytes), own.Progress.KnownOwnedPaths);
                string descriptorPath = Path.Combine(root.CanonicalPath, SpaceDescriptorContract.RelativeFileName);
                using (var stream = new FileStream(descriptorPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    own.Progress.KnownOwnedPaths.Add(descriptorPath);
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                SpaceContext context = ReadContext(root);
                if (context.Descriptor != descriptor || context.DescriptorSha256 != SpaceDescriptorCodec.ComputeRawSha256(bytes))
                    throw new SpaceClaimException("space.new_descriptor_changed");
                own.Context = context;
                ownership = new SpaceRootRegistration(context.SpaceId, root.CanonicalPath, root.Identity, context.DescriptorSha256);
            }
            RootIdentitySnapshot finalIdentity = Resolve(root.CanonicalPath, temporary);
            if (finalIdentity.Identity != root.Identity || !finalIdentity.AncestorIdentities.Contains(proof.ParentIdentity))
                throw new SpaceClaimException("writer.created_root_changed_before_promotion");
            proof.Require(this, own, locked);
            var promoted = new WriterSessionRegistration(old.Reference, WriterSessionState.Active,
                descriptor is null ? WriterRegistrationPhase.Registered : WriterRegistrationPhase.Initializing,
                checked(old.Revision + 1), 2, [new WriterRootRegistration(root.CanonicalPath, root.Identity, [])]);
            var next = new SpaceRegistryDocument(locked.Document.UserScope, checked(generation + 1), locked.Document.CatalogState,
                ownership is null ? locked.Document.Ownerships : locked.Document.Ownerships.Append(ownership),
                afterCreation.Observed.Select(record => record.Reference == own.Reference ? promoted : record));
            own.Progress.Stage = "promotion_commit";
            try
            {
                locked.CommitPromotion(next, own.Reference, old.Revision, 0, ownership, own.Progress.KnownOwnedPaths);
                own.Advance(promoted, checked(generation + 1));
                own.Progress.PromotionCommitted = true;
                own.Progress.RegistrationCommitted = descriptor is not null;
            }
            catch (SpaceMetadataPublicationException publication)
            {
                if (publication.CurrentState == SpaceMetadataCurrentState.NewCurrent) own.Advance(promoted, checked(generation + 1));
                own.Progress.PromotionCommitted = PublicationCommitted(publication);
                own.Progress.RegistrationCommitted = descriptor is null ? false : PublicationCommitted(publication);
                throw;
            }
            own.Root = root;
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        foreach (IRootIdentityHandle guard in temporary) DisposeCreationResource(guard, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.promotion_cleanup_failed", SpacesFailurePhase.OperationPromotion);
    }

    private static void RequireCreationCandidate(WriterSessionReference reference, WriterRootReservation[] roots,
        AdmissionView view, CancellationToken token)
    {
        // The private proof path re-evaluates ALL other claims. Omitting exactly
        // its own reservation is not a general same-Space or same-owner bypass.
        var others = new WriterAdmissionSnapshot(view.Snapshot.ControlState, view.Snapshot.CatalogState,
            view.Snapshot.ProtocolVersion, view.Snapshot.Generation, view.Snapshot.ManagedOwnerships,
            view.Snapshot.Sessions.Where(record => record.Reference != reference));
        RequireAdmission(new WriterAdmissionRequest(reference, reference.Kind == WriterOwnerKind.Managed
            ? WriterAdmissionPurpose.CreateManaged : WriterAdmissionPurpose.LegacyWrite,
            others.Generation, 0, roots), others, token);
    }

    private WriterSessionRegistration RequireRootCreation(SpaceRegistryFile.Session locked, RootCreation own)
    {
        WriterSessionRegistration? record = locked.Document.WriterSessions.SingleOrDefault(s => s.Reference == own.Reference);
        bool retainedClosingSource = record?.State == WriterSessionState.Closing
            && locked.Version3?.ActiveRelocation is ManagedRelocationJournal journal
            && journal.Checkpoint == ManagedSpaceRelocationCheckpoint.SourceReserved
            && journal.SourceWriter.Reference == own.Reference && own.Registration.State == WriterSessionState.Closing;
        if (!ReferenceEquals(own.Owner, this) || !own.File.CanRead || locked.NamespaceIdentity != own.NamespaceIdentity
            || locked.Document.Generation < own.Generation || record is null
            || record.State != WriterSessionState.Active && !retainedClosingSource
            || record.Revision != own.Registration.Revision || record.Phase != own.Registration.Phase
            || record.LeaseHeaderVersion != 2 || !SameRootReferences(record.Roots, own.Registration.Roots))
            throw new SpaceClaimException("writer.private_creation_tuple_or_generation_changed");
        return record;
    }

    private static bool SameRootReferences(IReadOnlyList<WriterRootRegistration> first, IReadOnlyList<WriterRootRegistration> second) =>
        first.Count == second.Count && first.Select((root, i) => root.AnchorIdentity == second[i].AnchorIdentity
            && root.AnchorPath == second[i].AnchorPath
            && root.OriginParentPath == second[i].OriginParentPath && root.OriginParentIdentity == second[i].OriginParentIdentity
            && root.Purpose == second[i].Purpose && root.OperationId == second[i].OperationId
            && root.UnresolvedComponents.SequenceEqual(second[i].UnresolvedComponents, StringComparer.Ordinal)).All(equal => equal);

    private void FinishRootCreation(RootCreation own, bool drained)
    {
        SpaceRegistryFile.Session? locked = null;
        var temporary = new List<IRootIdentityHandle>();
        Exception? primary = null;
        try
        {
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration old = RequireRootCreation(locked, own);
            if (drained && old.Phase != WriterRegistrationPhase.Registered)
                throw new SpaceClaimException("writer.initialization_not_completed");
            if (drained && own.Context is SpaceContext context)
            {
                RootIdentitySnapshot root = Resolve(context.DataRoot.CanonicalPath, temporary);
                SpaceContext fresh = ReadContext(root);
                if (root.Identity != context.DataRoot.Identity || fresh.Descriptor != context.Descriptor
                    || fresh.DescriptorSha256 != context.DescriptorSha256
                    || !locked.Document.Ownerships.Any(o => o.SpaceId == context.SpaceId
                        && o.Identity == root.Identity && o.DescriptorSha256 == fresh.DescriptorSha256))
                    throw new SpaceClaimException("writer.completed_root_changed");
            }
            locked.Commit(locked.Document.WithWriterSessions(drained
                ? locked.Document.WriterSessions.Where(s => s.Reference != own.Reference)
                : locked.Document.WriterSessions.Select(s => s.Reference == own.Reference
                    ? old.WithState(WriterSessionState.CrashedUnconfirmed) : s)));
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (IRootIdentityHandle guard in temporary) DisposeCreationResource(guard, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.creation_finish_cleanup_failed", SpacesFailurePhase.SessionRelease);
    }

    private static bool? PublicationCommitted(SpaceMetadataPublicationException publication) => publication.CurrentState switch
    {
        SpaceMetadataCurrentState.NewCurrent => true,
        SpaceMetadataCurrentState.OldCurrent => false,
        _ => null
    };

    private sealed class RootCreation(JsonRootClaimCoordinator owner, WriterSessionRegistration registration,
        RootIdentity namespaceIdentity, long generation, FileStream file, List<IRootIdentityHandle> guards, CreationProgress progress)
    {
        private bool _ended;
        public JsonRootClaimCoordinator Owner => owner;
        public bool IsActive => !_ended;
        public WriterSessionReference Reference => Registration.Reference;
        public WriterSessionRegistration Registration { get; private set; } = registration;
        public RootIdentity NamespaceIdentity => namespaceIdentity;
        public long Generation { get; private set; } = generation;
        public FileStream File => file;
        public List<IRootIdentityHandle> Guards => guards;
        public CreationProgress Progress => progress;
        public SpaceContext? Context { get; set; }
        public RootIdentitySnapshot? Root { get; set; }
        public WriterRootReservation[]? ModelUnion { get; set; }
        public void Advance(WriterSessionRegistration next, long nextGeneration)
        {
            Registration = next;
            Generation = nextGeneration;
        }
        public void End(bool drained)
        {
            if (_ended) return;
            _ended = true;
            Exception? primary = null;
            try { owner.FinishRootCreation(this, drained); }
            catch (Exception exception) { primary = exception; }
            var cleanup = new List<Exception>();
            DisposeCreationResource(file, cleanup);
            foreach (IRootIdentityHandle guard in guards) DisposeCreationResource(guard, cleanup);
            ThrowOwnedOperationFailures(primary, cleanup, "writer.creation_owned_cleanup_failed", SpacesFailurePhase.SessionRelease);
        }
    }

    private sealed class OwnedRootCreationProof(JsonRootClaimCoordinator owner, WriterSessionReference reference,
        long revision, long generation, RootIdentity namespaceIdentity, WriterRootRegistration reserved,
        RootIdentity parentIdentity, IRootIdentityHandle targetGuard, int rootSlot = 0)
    {
        public RootIdentity ParentIdentity => parentIdentity;
        public void Require(JsonRootClaimCoordinator caller, RootCreation session, SpaceRegistryFile.Session locked)
        {
            RootIdentitySnapshot root = targetGuard.Snapshot;
            if (!ReferenceEquals(owner, caller) || !session.IsActive || session.Reference != reference || session.Registration.Revision != revision
                || locked.Document.Generation != generation || locked.NamespaceIdentity != namespaceIdentity
                || rootSlot < 0 || rootSlot >= session.Registration.Roots.Count
                || !SameRootReferences([session.Registration.Roots[rootSlot]], [reserved])
                || !session.File.CanRead || !session.Guards.Any(guard => ReferenceEquals(guard, targetGuard))
                || !root.AncestryVerified || !root.AncestorIdentities.Contains(parentIdentity))
                throw new SpaceClaimException("writer.live_owned_creation_proof_required");
        }
    }
}
