using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private static string WorkRootLeaf(WriterRootPurpose purpose, Guid operationId) => purpose switch
    {
        WriterRootPurpose.ManagedRestoreStaging or WriterRootPurpose.LegacyRestoreStaging => ".tracefold-restore-" + operationId.ToString("N"),
        WriterRootPurpose.ManagedTemporaryWork or WriterRootPurpose.LegacyTemporaryWork => ".tracefold-work-" + operationId.ToString("N"),
        WriterRootPurpose.ManagedBackupDestination or WriterRootPurpose.LegacyBackupDestination => ".tracefold-backup-" + operationId.ToString("N"),
        WriterRootPurpose.ManagedLibraryIncoming or WriterRootPurpose.LegacyLibraryIncoming => ".tracefold-incoming-" + operationId.ToString("N"),
        _ => throw new ArgumentException("writer.unknown_work_purpose")
    };

    private RootIdentitySnapshot WorkRootParent(WorkRootSource source, WriterRootPurpose purpose,
        List<IRootIdentityHandle> guards, string? selectedParent = null)
    {
        if (IsLibraryIncoming(purpose)) return LibraryIncomingParent(source, purpose, guards, selectedParent);
        string path = purpose switch
        {
            WriterRootPurpose.ManagedRestoreStaging or WriterRootPurpose.LegacyRestoreStaging => Path.GetDirectoryName(source.Root.CanonicalPath)
                ?? throw new SpaceClaimException("writer.work_parent_unknown"),
            WriterRootPurpose.ManagedTemporaryWork => Path.Combine(source.Root.CanonicalPath, SpaceDescriptorContract.WorkDirectory),
            WriterRootPurpose.LegacyTemporaryWork => source.LegacyWorkPath ?? Path.Combine(source.Root.CanonicalPath, "work"),
            WriterRootPurpose.ManagedBackupDestination or WriterRootPurpose.LegacyBackupDestination => selectedParent
                ?? throw new ArgumentException("writer.existing_backup_parent_required"),
            _ => throw new ArgumentException("writer.unknown_work_purpose")
        };
        RootIdentitySnapshot parent = Resolve(path, guards);
        if (purpose == WriterRootPurpose.ManagedTemporaryWork)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(parent.CanonicalPath), SpaceDescriptorContract.WorkDirectory))
                throw new SpaceClaimException("writer.work_role_alias_changed");
            RequireDirectCreatedParent(parent, source.Root.Identity, guards);
        }
        return parent;
    }

    private void ValidateManagedWorkRoot(WriterRootRegistration reference, WriterRootReservation fresh,
        SpaceContext context, List<IRootIdentityHandle> guards)
        => ValidateWorkRoot(reference, fresh, new WorkRootSource(context.DataRoot, context, null, []), guards);

    private void ValidateWorkRoot(WriterRootRegistration reference, WriterRootReservation fresh,
        WorkRootSource source, List<IRootIdentityHandle> guards)
    {
        if (reference.OperationId == Guid.Empty) throw new SpaceClaimException("writer.work_operation_id_missing");
        if (source.Managed is not null) SpaceCreationIntent.RequireReady(source.Managed);
        bool explicitOrigin = reference.Purpose is WriterRootPurpose.ManagedBackupDestination or WriterRootPurpose.LegacyBackupDestination
            or WriterRootPurpose.LegacyTemporaryWork || IsLibraryIncoming(reference.Purpose);
        RootIdentitySnapshot expected;
        if (explicitOrigin)
        {
            if (reference.OriginParentPath is null || reference.OriginParentIdentity is null)
                throw new SpaceClaimException("writer.work_origin_missing");
            expected = Resolve(reference.OriginParentPath, guards);
            if (expected.Identity != reference.OriginParentIdentity) throw new SpaceClaimException("writer.work_origin_changed");
            if (IsLibraryIncoming(reference.Purpose)) ValidateIncomingLibraryRole(source, reference.Purpose, expected, guards);
            if (reference.Purpose == WriterRootPurpose.LegacyTemporaryWork
                && expected.Identity != source.Root.Identity && !expected.AncestorIdentities.Contains(source.Root.Identity)
                && !source.GeneralRoots.Any(root => root.Purpose == WriterRootPurpose.General && root.AnchorIdentity == expected.Identity))
                throw new SpaceClaimException("writer.legacy_work_parent_not_admitted");
        }
        else expected = WorkRootParent(source, reference.Purpose, guards);
        if (reference.OriginParentIdentity is not null && reference.OriginParentIdentity != expected.Identity)
            throw new SpaceClaimException("writer.work_origin_scope_changed");
        string leaf = WorkRootLeaf(reference.Purpose, reference.OperationId);
        if (fresh.Kind == WriterRootReservationKind.ProspectiveDirectory)
        {
            if (fresh.Anchor.Identity != expected.Identity || fresh.UnresolvedComponents.Count != 1
                || !StringComparer.OrdinalIgnoreCase.Equals(fresh.UnresolvedComponents[0], leaf))
                throw new SpaceClaimException("writer.work_reservation_scope_changed");
        }
        else
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(fresh.Anchor.CanonicalPath), leaf))
                throw new SpaceClaimException("writer.work_root_name_changed");
            RequireDirectCreatedParent(fresh.Anchor, expected.Identity, guards);
        }
        if ((reference.Purpose is WriterRootPurpose.ManagedBackupDestination or WriterRootPurpose.LegacyBackupDestination)
            && WriterRootReservation.Existing(source.Root).RelateTo(fresh) != WriterRootRelation.Disjoint)
            throw new SpaceClaimException("writer.backup_output_must_be_outside_source");
    }

    private CreatedWorkRoot CreateManagedWorkRoot(RootCreation own, SpaceContext context,
        ManagedWorkRootPurpose requestedPurpose, CancellationToken token, string? destinationParent = null)
    {
        WriterRootPurpose purpose = requestedPurpose switch
        {
            ManagedWorkRootPurpose.RestoreStaging => WriterRootPurpose.ManagedRestoreStaging,
            ManagedWorkRootPurpose.TemporaryWork => WriterRootPurpose.ManagedTemporaryWork,
            ManagedWorkRootPurpose.BackupDestination => WriterRootPurpose.ManagedBackupDestination,
            ManagedWorkRootPurpose.LibraryIncoming => WriterRootPurpose.ManagedLibraryIncoming,
            _ => throw new ArgumentException("writer.unknown_work_purpose", nameof(requestedPurpose))
        };
        return CreateWorkRoot(own, new WorkRootSource(context.DataRoot, context, null, own.Registration.Roots), purpose, destinationParent, token);
    }

    private CreatedWorkRoot CreateWorkRoot(RootCreation own, WorkRootSource source, WriterRootPurpose purpose,
        string? destinationParent, CancellationToken token)
    {
        var progress = new WorkCreationProgress();
        Guid operationId = Guid.NewGuid();
        try
        {
            WriterRootRegistration reserved = ReserveManagedWorkRoot(own, source, purpose, operationId, progress, token, destinationParent);
            RootIdentitySnapshot root = PromoteManagedWorkRoot(own, source, reserved, progress, token);
            return new CreatedWorkRoot(operationId, purpose, root,
                IsLibraryIncoming(purpose) ? reserved.OriginParentIdentity : null, source.LibraryRole?.Epoch ?? 0);
        }
        catch (Exception exception)
        {
            SpacesFailureFacts facts = (exception as ISpacesFailureFacts)?.FailureFacts
                ?? CaptureSpacesFailure(exception, [], progress.Phase, "writer.work_root_failed");
            throw new ManagedWorkRootCreationException(progress.Stage, progress.Reserved, progress.Promoted, progress.Paths, exception, facts);
        }
    }

    private WriterRootRegistration ReserveManagedWorkRoot(RootCreation own, WorkRootSource source,
        WriterRootPurpose purpose, Guid operationId, WorkCreationProgress progress, CancellationToken token, string? destinationParent)
    {
        token.ThrowIfCancellationRequested();
        SpaceRegistryFile.Session? locked = null;
        var temporary = new List<IRootIdentityHandle>();
        var retained = new List<IRootIdentityHandle>();
        var stale = new List<FileStream>();
        WriterRootRegistration? reserved = null;
        Exception? primary = null;
        try
        {
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration old = RequireRootCreation(locked, own);
            if (old.Phase != WriterRegistrationPhase.Registered || old.Roots.Count >= WriterAdmissionProtocol.MaximumRootsPerSession)
                throw new SpaceClaimException("writer.work_session_not_ready_or_capacity");
            if (source.Managed is not null) SpaceCreationIntent.RequireReady(source.Managed);
            AdmissionView view = RefreshAdmission(locked, own.Reference, temporary, stale, token);
            if (locked.Document.WriterSessions.Any(s => s.Roots.Any(root => root.OperationId == operationId)))
                throw new SpaceClaimException("writer.work_id_collision");
            RootIdentitySnapshot parent = WorkRootParent(source, purpose, retained, destinationParent);
            reserved = new WriterRootRegistration(parent.CanonicalPath, parent.Identity,
                [WorkRootLeaf(purpose, operationId)], purpose, operationId, parent.CanonicalPath, parent.Identity);
            WriterRootReservation candidate = RequireFreshLeaf(reserved, temporary, locked.NamespaceSnapshot);
            ValidateWorkRoot(reserved, candidate, source, temporary);
            WriterSessionFootprint current = view.Snapshot.Sessions.Single(s => s.Reference == own.Reference);
            RequireAdmission(new WriterAdmissionRequest(own.Reference, WriterAdmissionPurpose.ReenterSession,
                locked.Document.Generation, old.Revision, current.UsedRootUnion.Append(candidate)), view.Snapshot, token);
            var creating = new WriterSessionRegistration(old.Reference, WriterSessionState.Active, old.Phase,
                checked(old.Revision + 1), 2, old.Roots.Append(reserved));
            var next = locked.Document.WithWriterSessions(view.Observed.Select(s => s.Reference == own.Reference ? creating : s));
            progress.Stage = "work_reservation_commit";
            try
            {
                locked.Commit(next);
                own.Advance(creating, next.Generation);
                own.ModelUnion = current.UsedRootUnion.Append(candidate).ToArray();
                progress.Reserved = true;
            }
            catch (SpaceMetadataPublicationException publication)
            {
                if (publication.CurrentState == SpaceMetadataCurrentState.NewCurrent)
                {
                    own.Advance(creating, next.Generation);
                    own.ModelUnion = current.UsedRootUnion.Append(candidate).ToArray();
                }
                progress.Reserved = PublicationCommitted(publication);
                throw;
            }
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        if (progress.Reserved == true)
        {
            own.Guards.AddRange(retained);
            retained.Clear();
        }
        foreach (IRootIdentityHandle guard in retained) DisposeCreationResource(guard, cleanup);
        foreach (IRootIdentityHandle guard in temporary) DisposeCreationResource(guard, cleanup);
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.work_reservation_cleanup_failed", SpacesFailurePhase.OperationReservation);
        return reserved ?? throw new SpaceClaimException("writer.work_reservation_missing");
    }

    private RootIdentitySnapshot PromoteManagedWorkRoot(RootCreation own, WorkRootSource source,
        WriterRootRegistration reserved, WorkCreationProgress progress, CancellationToken token)
    {
        progress.Phase = SpacesFailurePhase.OperationPromotion;
        SpaceRegistryFile.Session? locked = null;
        var temporary = new List<IRootIdentityHandle>();
        var stale = new List<FileStream>();
        RootIdentitySnapshot? result = null;
        Exception? primary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration old = RequireRootCreation(locked, own);
            int slot = old.Roots.ToList().FindIndex(root => root.OperationId == reserved.OperationId && root.Purpose == reserved.Purpose);
            if (old.Phase != WriterRegistrationPhase.Registered || slot <= 0
                || !SameRootReferences([old.Roots[slot]], [reserved]))
                throw new SpaceClaimException("writer.work_slot_changed");
            AdmissionView before = RefreshAdmission(locked, own.Reference, temporary, stale, token);
            WriterRootReservation candidate = RequireFreshLeaf(reserved, temporary, locked.NamespaceSnapshot);
            ValidateWorkRoot(reserved, candidate, source, temporary);
            WriterSessionFootprint current = before.Snapshot.Sessions.Single(s => s.Reference == own.Reference);
            RequireAdmission(new WriterAdmissionRequest(own.Reference, WriterAdmissionPurpose.ReenterSession,
                locked.Document.Generation, old.Revision, current.UsedRootUnion), before.Snapshot, token);
            string target = Path.Combine(candidate.Anchor.CanonicalPath, candidate.UnresolvedComponents[0]);
            progress.Stage = "work_owned_mkdir";
            if (!OwnedSpaceDirectory.TryCreate(target, progress.Paths)) throw new SpaceClaimException("writer.work_target_already_exists");
            IRootIdentityHandle handle = _resolver.Resolve(target);
            own.Guards.Add(handle);
            RootIdentitySnapshot root = handle.Snapshot;
            RequireDirectCreatedParent(root, candidate.Anchor.Identity, temporary);
            var proof = new OwnedRootCreationProof(this, own.Reference, old.Revision, locked.Document.Generation,
                locked.NamespaceIdentity, reserved, candidate.Anchor.Identity, handle, slot);
            AdmissionView after = RefreshAdmission(locked, own.Reference, temporary, stale, token, before);
            WriterSessionFootprint post = after.Snapshot.Sessions.Single(s => s.Reference == own.Reference);
            RequireAdmission(new WriterAdmissionRequest(own.Reference, WriterAdmissionPurpose.ReenterSession,
                locked.Document.Generation, old.Revision, post.UsedRootUnion), after.Snapshot, token);
            var fresh = WriterRootReservation.Existing(root).WithOperationPurpose(reserved.Purpose, reserved.OperationId);
            ValidateWorkRoot(reserved, fresh, source, temporary);
            if (Resolve(root.CanonicalPath, temporary).Identity != root.Identity)
                throw new SpaceClaimException("writer.work_identity_changed_before_promotion");
            proof.Require(this, own, locked);
            WriterRootRegistration[] roots = old.Roots.ToArray();
            roots[slot] = new WriterRootRegistration(root.CanonicalPath, root.Identity, [], reserved.Purpose, reserved.OperationId,
                reserved.OriginParentPath, reserved.OriginParentIdentity);
            var promoted = new WriterSessionRegistration(old.Reference, WriterSessionState.Active, old.Phase,
                checked(old.Revision + 1), 2, roots);
            var next = locked.Document.WithWriterSessions(after.Observed.Select(s => s.Reference == own.Reference ? promoted : s));
            progress.Stage = "work_promotion_commit";
            try
            {
                locked.CommitPromotion(next, own.Reference, old.Revision, slot, null, progress.Paths);
                own.Advance(promoted, next.Generation);
                own.ModelUnion = post.UsedRootUnion.ToArray();
                progress.Promoted = true;
            }
            catch (SpaceMetadataPublicationException publication)
            {
                if (publication.CurrentState == SpaceMetadataCurrentState.NewCurrent)
                {
                    own.Advance(promoted, next.Generation);
                    own.ModelUnion = post.UsedRootUnion.ToArray();
                }
                progress.Promoted = PublicationCommitted(publication);
                throw;
            }
            result = root;
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (IRootIdentityHandle guard in temporary) DisposeCreationResource(guard, cleanup);
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.work_promotion_cleanup_failed", SpacesFailurePhase.OperationPromotion);
        return result ?? throw new SpaceClaimException("writer.work_root_missing");
    }

    private sealed record WorkRootSource(RootIdentitySnapshot Root, SpaceContext? Managed, string? LegacyWorkPath,
        IReadOnlyList<WriterRootRegistration> GeneralRoots, LibraryRootRole? LibraryRole = null);
    private sealed record CreatedWorkRoot(Guid OperationId, WriterRootPurpose Purpose, RootIdentitySnapshot Root,
        RootIdentity? LibraryIdentity = null, long LibraryRoleEpoch = 0);
    private sealed class WorkCreationProgress
    {
        public string Stage { get; set; } = "work_validate";
        public SpacesFailurePhase Phase { get; set; } = SpacesFailurePhase.OperationReservation;
        public bool? Reserved { get; set; } = false;
        public bool? Promoted { get; set; } = false;
        public List<string> Paths { get; } = [];
    }
}
