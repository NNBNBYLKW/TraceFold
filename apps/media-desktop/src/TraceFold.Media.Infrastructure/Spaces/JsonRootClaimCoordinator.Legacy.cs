using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator : ILegacyWriterAdmission
{
    public ValueTask<ILegacyWriterSession> BeginLegacyCreatingAsync(string existingParentDirectory,
        string directoryName, CancellationToken cancellationToken)
    {
        var progress = new CreationProgress();
        RootCreation? own = null;
        Exception? primary = null;
        ILegacyWriterSession? result = null;
        try
        {
            own = StartRootCreation(null, existingParentDirectory, directoryName, initializeCatalog: false, progress, cancellationToken);
            PromoteCreatedRoot(own, null, cancellationToken);
            RootIdentitySnapshot root = own.Root ?? throw new SpaceClaimException("writer.created_root_missing");
            result = new LegacySession(this, own.Reference, own.NamespaceIdentity, own.File, own.Guards,
                [WriterRootReservation.Existing(root)], own.Registration.Revision);
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        if (primary is not null && own is not null)
        {
            try { own.End(drained: false); }
            catch (Exception exception) { cleanup.Add(exception); }
        }
        SpacesFailureFacts failureFacts = CaptureSpacesFailure(primary, cleanup, SpacesFailurePhase.Unknown, "writer.legacy_creation_failed");
        try { ThrowOwnedOperationFailures(primary, cleanup, "writer.legacy_creation_cleanup_failed"); }
        catch (Exception exception)
        {
            throw new LegacyWriterCreationException(progress.Stage, progress.CreatingReservationCommitted,
                progress.PromotionCommitted, progress.KnownOwnedPaths, exception, failureFacts);
        }
        return new ValueTask<ILegacyWriterSession>(result ?? throw new SpaceClaimException("writer.creation_result_missing"));
    }

    public ValueTask<ILegacyWriterSession> BeginLegacyAsync(IEnumerable<string> existingWriteRoots,
        CancellationToken cancellationToken)
    {
        string[] paths = LegacyPaths(existingWriteRoots);
        cancellationToken.ThrowIfCancellationRequested();
        var retained = new List<IRootIdentityHandle>();
        var transient = new List<IRootIdentityHandle>();
        var stale = new List<FileStream>();
        SpaceRegistryFile.Session? locked = null;
        FileStream? file = null;
        LegacySession? result = null;
        Exception? primary = null;
        try
        {
            locked = _registry.EnsureAdmissionSession(new List<string>());
            AdmissionView view = RefreshAdmission(locked, null, transient, stale, cancellationToken);
            WriterRootRegistration[] roots = ResolveLegacyRoots(paths, retained, locked.NamespaceSnapshot);
            var reference = WriterSessionReference.ForLegacy(new LegacyOwnerInstanceId(Guid.NewGuid()),
                _processEpoch, Guid.NewGuid());
            WriterRootReservation[] union = retained.Select(h => WriterRootReservation.Existing(h.Snapshot))
                .DistinctBy(root => root.Anchor.Identity).ToArray();
            RequireAdmission(new WriterAdmissionRequest(reference, WriterAdmissionPurpose.LegacyWrite,
                locked.Document.Generation, 0, union), view.Snapshot, cancellationToken);
            var registration = new WriterSessionRegistration(reference, WriterSessionState.Active,
                WriterRegistrationPhase.Registered, 1, 2, roots);
            file = locked.CreateWriterLease(registration);
            RootIdentity namespaceIdentity = locked.NamespaceIdentity;
            retained.Add(locked.DetachNamespaceGuard());
            result = new LegacySession(this, reference, namespaceIdentity, file, retained, union);
            locked.Commit(locked.Document.WithWriterSessions(view.Observed.Append(registration)));
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        foreach (IRootIdentityHandle handle in transient) DisposeCreationResource(handle, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        if (primary is not null || cleanup.Count != 0 || result is null)
        {
            if (file is not null) DisposeCreationResource(file, cleanup);
            foreach (IRootIdentityHandle handle in retained) DisposeCreationResource(handle, cleanup);
            ThrowOwnedOperationFailures(primary, cleanup, "writer.begin_cleanup_failed");
            throw new SpaceClaimException("writer.begin_incomplete");
        }
        return new ValueTask<ILegacyWriterSession>(result);
    }

    private void ReserveLegacy(LegacySession own, string[] paths, CancellationToken cancellationToken)
    {
        var added = new List<IRootIdentityHandle>();
        var transient = new List<IRootIdentityHandle>();
        var stale = new List<FileStream>();
        SpaceRegistryFile.Session? locked = null;
        Exception? primary = null;
        bool committed = false;
        WriterRootReservation[]? union = null;
        long nextRevision = 0;
        try
        {
            locked = _registry.OpenAdmissionSession();
            RequireLegacyRecord(locked, own);
            AdmissionView view = RefreshAdmission(locked, own.Reference, transient, stale, cancellationToken);
            WriterRootRegistration[] additions = ResolveLegacyRoots(paths, added, locked.NamespaceSnapshot);
            WriterSessionRegistration old = locked.Document.WriterSessions.Single(s => s.Reference == own.Reference);
            var all = old.Roots.ToList();
            foreach (WriterRootRegistration root in additions)
                if (!all.Any(existing => existing.AnchorIdentity == root.AnchorIdentity && !existing.IsProspective)) all.Add(root);
            WriterSessionFootprint refreshedOwn = view.Snapshot.Sessions.Single(s => s.Reference == own.Reference);
            var evidence = refreshedOwn.UsedRootUnion.ToList();
            foreach (IRootIdentityHandle handle in added)
                if (!evidence.Any(root => root.Anchor.Identity == handle.Snapshot.Identity))
                    evidence.Add(WriterRootReservation.Existing(handle.Snapshot));
            union = evidence.ToArray();
            RequireAdmission(new WriterAdmissionRequest(own.Reference, WriterAdmissionPurpose.ReenterSession,
                locked.Document.Generation, own.Revision, union), view.Snapshot, cancellationToken);
            nextRevision = checked(old.Revision + 1);
            var replacement = new WriterSessionRegistration(old.Reference, WriterSessionState.Active,
                old.Phase, nextRevision, old.LeaseHeaderVersion, all);
            locked.Commit(locked.Document.WithWriterSessions(view.Observed.Select(s => s.Reference == own.Reference ? replacement : s)));
            committed = true;
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        foreach (IRootIdentityHandle handle in transient) DisposeCreationResource(handle, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        if (committed)
        {
            var unique = new List<IRootIdentityHandle>();
            foreach (IRootIdentityHandle handle in added)
                if (own.HoldsRoot(handle.Snapshot.Identity) || unique.Any(h => h.Snapshot.Identity == handle.Snapshot.Identity))
                    DisposeCreationResource(handle, cleanup);
                else unique.Add(handle);
            own.Update(nextRevision, union!, unique);
            added.Clear();
        }
        foreach (IRootIdentityHandle handle in added) DisposeCreationResource(handle, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.reserve_cleanup_failed", SpacesFailurePhase.OperationReservation);
    }

    private void FinishLegacy(LegacySession own, bool drained, CancellationToken cancellationToken)
    {
        SpaceRegistryFile.Session? locked = null;
        Exception? primary = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration old = RequireLegacyRecord(locked, own);
            var freshHandles = new List<IRootIdentityHandle>();
            try
            {
                foreach (WriterRootRegistration root in old.Roots)
                    if (Resolve(root.AnchorPath, freshHandles).Identity != root.AnchorIdentity)
                        throw new SpaceClaimException("writer.release_root_changed");
            }
            catch (Exception exception)
            {
                var errors = new List<Exception>();
                foreach (IRootIdentityHandle handle in freshHandles) DisposeCreationResource(handle, errors);
                ThrowOwnedOperationFailures(exception, errors, "writer.release_probe_cleanup_failed", SpacesFailurePhase.SessionRelease);
                throw;
            }
            var probeCleanup = new List<Exception>();
            foreach (IRootIdentityHandle handle in freshHandles) DisposeCreationResource(handle, probeCleanup);
            ThrowOwnedOperationFailures(null, probeCleanup, "writer.release_probe_cleanup_failed", SpacesFailurePhase.SessionRelease);
            // The private object retains the exact file and guards until after commit.
            IEnumerable<WriterSessionRegistration> next = drained
                ? locked.Document.WriterSessions.Where(s => s.Reference != own.Reference)
                : locked.Document.WriterSessions.Select(s => s.Reference == own.Reference
                    ? old.WithState(WriterSessionState.CrashedUnconfirmed) : s);
            locked.Commit(locked.Document.WithWriterSessions(next));
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.finish_cleanup_failed", SpacesFailurePhase.SessionRelease);
    }

    private static WriterSessionRegistration RequireLegacyRecord(SpaceRegistryFile.Session locked, LegacySession own)
    {
        WriterSessionRegistration? record = locked.Document.WriterSessions.SingleOrDefault(s => s.Reference == own.Reference);
        if (locked.NamespaceIdentity != own.NamespaceIdentity || record is null || record.Revision != own.Revision
            || !own.FileHeld || record.Phase != WriterRegistrationPhase.Registered
            || record.State != WriterSessionState.Active || record.LeaseHeaderVersion != 2
            || record.Roots.Count != own.UsedRootUnion.Count
            || record.Roots.Any(root => !own.UsedRootUnion.Any(expected =>
                expected.Anchor.Identity == root.AnchorIdentity
                && StringComparer.OrdinalIgnoreCase.Equals(expected.Anchor.CanonicalPath, root.AnchorPath)
                && expected.Purpose == root.Purpose && expected.OperationId == root.OperationId
                && expected.UnresolvedComponents.SequenceEqual(root.UnresolvedComponents, StringComparer.Ordinal))))
            throw new SpaceClaimException("writer.private_session_or_revision_changed");
        return record;
    }

    private AdmissionView RefreshAdmission(SpaceRegistryFile.Session locked, WriterSessionReference? heldReference,
        List<IRootIdentityHandle> transient, List<FileStream> stale, CancellationToken cancellationToken,
        AdmissionView? previous = null)
    {
        if (locked.Version3?.ActiveRelocation is ManagedRelocationJournal maintenance)
        {
            bool sourceUse = maintenance.Checkpoint == ManagedSpaceRelocationCheckpoint.SourceReserved
                && heldReference == maintenance.SourceWriter.Reference;
            bool targetUse = (int)maintenance.Checkpoint >= (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred
                && heldReference is not null && locked.Document.WriterSessions.Any(session => session.Reference == heldReference
                    && session.Reference.ManagedSpaceId == maintenance.Source.SpaceId
                    && session.Roots[0].AnchorIdentity == (maintenance.Checkpoint == ManagedSpaceRelocationCheckpoint.Aborted
                        ? maintenance.Source.Identity : maintenance.Target?.Identity));
            if (!sourceUse && !targetUse)
                throw new SpaceClaimException("migration.namespace_maintenance_active");
        }
        var protectedRoots = new List<WriterRootReservation>();
        foreach (SpaceRootRegistration retired in (IEnumerable<SpaceRootRegistration>?)locked.Version3?.RetiredRoots
                     ?? Array.Empty<SpaceRootRegistration>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            RootIdentitySnapshot fresh = Resolve(retired.CanonicalPath, transient);
            if (fresh.Identity != retired.Identity || !fresh.AncestryVerified)
                throw new SpaceClaimException("migration.retired_root_identity_unknown");
            protectedRoots.Add(WriterRootReservation.Existing(fresh));
        }
        var owners = new List<SpaceRootOwnership>();
        var contexts = new Dictionary<SpaceId, SpaceContext>();
        foreach (SpaceRootRegistration registration in locked.Document.Ownerships)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RootIdentitySnapshot fresh = Resolve(registration.CanonicalPath, transient);
            SpaceContext context = ReadContext(fresh);
            if (fresh.Identity != registration.Identity || context.SpaceId != registration.SpaceId
                || Overlaps(fresh, locked.NamespaceSnapshot))
                throw new SpaceClaimException("writer.managed_owner_changed");
            if (context.DescriptorSha256 != registration.DescriptorSha256)
            {
                if (!HasRecoverableRenameIntent(
                        locked,
                        registration,
                        fresh))
                {
                    throw new SpaceClaimException(
                        "writer.managed_owner_changed");
                }
                owners.Add(new SpaceRootOwnership(
                    registration.SpaceId,
                    fresh,
                    registration.DescriptorSha256));
                continue;
            }
            owners.Add(new SpaceRootOwnership(registration.SpaceId, fresh, context.DescriptorSha256));
            contexts.Add(registration.SpaceId, context);
        }
        var footprints = new List<WriterSessionFootprint>();
        var observed = new List<WriterSessionRegistration>();
        foreach (WriterSessionRegistration registration in locked.Document.WriterSessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var roots = new List<WriterRootReservation>();
            foreach (WriterRootRegistration root in registration.Roots)
            {
                WriterRootReservation fresh = RefreshRootReservation(root, transient);
                if (root.Purpose != WriterRootPurpose.General)
                {
                    if (registration.Reference.Kind == WriterOwnerKind.Managed)
                    {
                        if (registration.Reference.ManagedSpaceId is not SpaceId id || !contexts.TryGetValue(id, out SpaceContext? context))
                            throw new SpaceClaimException("writer.operation_owner_missing");
                        ValidateManagedWorkRoot(root, fresh, context, transient);
                    }
                    else
                    {
                        if (roots.Count == 0 || roots[0].Kind != WriterRootReservationKind.ExistingDirectory)
                            throw new SpaceClaimException("writer.legacy_operation_source_missing");
                        ValidateLegacyWorkRoot(root, fresh, roots[0].Anchor, registration.Roots, transient);
                    }
                }
                if (fresh.RelateTo(WriterRootReservation.Existing(locked.NamespaceSnapshot)) != WriterRootRelation.Disjoint)
                    throw new SpaceClaimException("writer.registered_root_overlaps_namespace");
                roots.Add(fresh);
            }
            WriterSessionFootprint? prior = previous?.Snapshot.Sessions.SingleOrDefault(s => s.Reference == registration.Reference);
            if (previous is not null && previous.Snapshot.Generation != locked.Document.Generation)
                throw new SpaceClaimException("writer.observation_generation_changed");
            FileStream? releasedParent = heldReference == registration.Reference || prior is not null
                ? null : locked.OpenStaleWriterLease(registration);
            if (releasedParent is not null) stale.Add(releasedParent);
            bool parentAvailable = releasedParent is not null || prior?.LeaseObservation == WriterLeaseObservation.ParentLeaseAvailable;
            WriterSessionRegistration actual = parentAvailable ? registration.WithState(WriterSessionState.CrashedUnconfirmed) : registration;
            observed.Add(actual);
            footprints.Add(new WriterSessionFootprint(actual.Reference, actual.State,
                parentAvailable ? WriterLeaseObservation.ParentLeaseAvailable : WriterLeaseObservation.HeldBySession,
                actual.Revision, roots, actual.Phase switch
                {
                    WriterRegistrationPhase.Creating => WriterSessionPhase.Creating,
                    WriterRegistrationPhase.Initializing => WriterSessionPhase.Initializing,
                    _ => WriterSessionPhase.Registered
                }));
        }
        return new AdmissionView(new WriterAdmissionSnapshot(WriterControlState.Healthy,
            locked.Document.CatalogState, WriterAdmissionProtocol.Version, locked.Document.Generation, owners, footprints,
            protectedRoots), observed);
    }

    private WriterRootRegistration[] ResolveLegacyRoots(string[] paths, List<IRootIdentityHandle> retained,
        RootIdentitySnapshot namespaceRoot)
    {
        var roots = new List<WriterRootRegistration>();
        foreach (string path in paths)
        {
            RootIdentitySnapshot fresh = Resolve(path, retained);
            if (Overlaps(fresh, namespaceRoot)) throw new SpaceClaimException("writer.namespace_overlaps_write_root");
            RejectLegacyDescriptorBoundary(fresh);
            if (Resolve(fresh.CanonicalPath, retained).Identity != fresh.Identity)
                throw new SpaceClaimException("writer.root_changed_after_marker_check");
            if (!roots.Any(root => root.AnchorIdentity == fresh.Identity))
                roots.Add(new WriterRootRegistration(fresh.CanonicalPath, fresh.Identity, []));
        }
        return roots.ToArray();
    }

    private static void RejectLegacyDescriptorBoundary(RootIdentitySnapshot root)
    {
        // Bounded ancestor checks only, never a recursive data/disk scan. Missing
        // registry metadata cannot silently turn a known managed boundary legacy.
        string? current = root.CanonicalPath;
        for (int depth = 0; current is not null; depth++)
        {
            if (depth >= 256) throw new SpaceClaimException("writer.ancestor_limit");
            try
            {
                _ = File.GetAttributes(Path.Combine(current, SpaceDescriptorContract.RelativeFileName));
                throw new SpaceClaimException("writer.legacy_managed_descriptor_boundary");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            string? parent = Path.GetDirectoryName(current);
            if (StringComparer.OrdinalIgnoreCase.Equals(parent, current)) break;
            current = parent;
        }
    }

    private static string[] LegacyPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string[] copy = paths.ToArray();
        if (copy.Length is 0 or > WriterAdmissionProtocol.MaximumRootsPerSession
            || copy.Any(path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.Contains('\0')))
            throw new ArgumentException("writer.existing_roots_required");
        return copy;
    }

    private static void RequireAdmission(WriterAdmissionRequest request, WriterAdmissionSnapshot snapshot, CancellationToken token)
    {
        WriterAdmissionDecision decision = WriterAdmissionPolicy.Evaluate(request, snapshot, token);
        if (decision != WriterAdmissionDecision.AllowedByPureModel)
            throw new SpaceClaimException("writer.admission_denied:" + decision);
    }

    private sealed record AdmissionView(WriterAdmissionSnapshot Snapshot, List<WriterSessionRegistration> Observed);

    private sealed partial class LegacySession(JsonRootClaimCoordinator coordinator, WriterSessionReference reference,
        RootIdentity namespaceIdentity, FileStream file, List<IRootIdentityHandle> guards,
        WriterRootReservation[] initialUnion, long initialRevision = 1) : ILegacyStartupSession,
            TraceFold.Media.Application.Settings.ICurrentLibraryRootRoleBinder
    {
        private readonly object _sync = new();
        private IReadOnlyList<WriterRootReservation> _union = Array.AsReadOnly(initialUnion);
        private long _revision = initialRevision;
        private int _uses;
        private bool _closing;
        private bool _ended;
        private bool _operationFaulted;
        private LibraryRootRole? _libraryRole;
        private long _libraryRoleEpoch;
        private TraceFold.Media.Application.Common.AppDataPaths? _startupPaths;
        public TraceFold.Media.Application.Common.AppDataPaths StartupPaths => _startupPaths
            ?? throw new SpaceClaimException("writer.not_a_completed_startup_session");
        public FileStream File => file;
        public List<IRootIdentityHandle> Guards => guards;
        public void SetStartupPaths(TraceFold.Media.Application.Common.AppDataPaths paths) => _startupPaths = paths;
        public TraceFold.Media.Application.Common.AppDataPaths? StartupPathsOrNull => _startupPaths;
        public WriterSessionReference Reference => reference;
        public RootIdentity NamespaceIdentity => namespaceIdentity;
        public bool FileHeld => file.CanRead;
        public bool BelongsTo(JsonRootClaimCoordinator owner) => ReferenceEquals(coordinator, owner);
        public TraceFold.Media.Infrastructure.Audio.AdmittedAudioUse RetainAudioUse(
            TraceFold.Media.Application.Common.AppDataPaths paths, string? library, CancellationToken token)
        {
            lock (_sync)
            {
                RequireActive();
                if (_uses == int.MaxValue) throw new SpaceClaimException("audio.owner_use_capacity");
                LibraryRootRole? role = library is null ? null : RequireLibraryRole();
                void Verify()
                {
                    lock (_sync)
                    {
                        RequireActive();
                        if (!file.CanRead || role is not null && (RequireLibraryRole().Epoch != role.Epoch
                            || RequireLibraryRole().Root.Identity != role.Root.Identity))
                            throw new SpaceClaimException("audio.legacy_owner_or_role_changed");
                    }
                }
                var use = coordinator.CaptureAudioUse(paths, _union[0].Anchor, null, role, library,
                    locked => RequireLegacyRecord(locked, this), Verify,
                    () => { lock (_sync) _uses--; }, token);
                _uses++;
                return use;
            }
        }
        public bool HoldsRoot(RootIdentity identity) => guards.Any(guard => guard.Snapshot.Identity == identity);
        public long Revision { get { lock (_sync) return _revision; } }
        public IReadOnlyList<WriterRootReservation> UsedRootUnion { get { lock (_sync) return _union; } }

        public ValueTask BindCurrentLibraryRootAsync(string configuredLibraryDirectory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                RequireActive();
                try
                {
                    RootIdentitySnapshot root = coordinator.BindLegacyLibraryRole(this, configuredLibraryDirectory, token);
                    if (_libraryRole is null || _libraryRole.Root.Identity != root.Identity
                        || !StringComparer.OrdinalIgnoreCase.Equals(_libraryRole.Root.CanonicalPath, root.CanonicalPath))
                        _libraryRole = new LibraryRootRole(root, reference, checked(++_libraryRoleEpoch));
                    return ValueTask.CompletedTask;
                }
                catch
                {
                    _libraryRole = null;
                    _libraryRoleEpoch = checked(_libraryRoleEpoch + 1);
                    _operationFaulted = true; // An ambiguous role/admission never leaves an old incoming grant live.
                    throw;
                }
            }
        }

        public LibraryRootRole RequireLibraryRole()
        {
            RequireActive();
            return _libraryRole is { } role && role.Reference == reference
                ? role : throw new SpaceClaimException("writer.library_role_unbound");
        }

        public ValueTask ReserveExistingRootsAsync(IEnumerable<string> paths, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                RequireActive();
                coordinator.ReserveLegacy(this, LegacyPaths(paths), cancellationToken);
                return ValueTask.CompletedTask;
            }
        }

        public ValueTask<ILegacyWriterUse> BeginUseAsync(IEnumerable<string> paths, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                RequireActive();
                coordinator.ReserveLegacy(this, LegacyPaths(paths), cancellationToken);
                _uses = checked(_uses + 1);
                return new ValueTask<ILegacyWriterUse>(new Use(this));
            }
        }

        public ValueTask<ILegacySpaceOperation> CreateOwnedWorkRootAsync(LegacyWorkRootPurpose purpose, CancellationToken token)
        {
            if (purpose is not (LegacyWorkRootPurpose.RestoreStaging or LegacyWorkRootPurpose.TemporaryWork))
                throw new ArgumentException("writer.unknown_legacy_work_purpose", nameof(purpose));
            return CreateOperation(purpose, null, token);
        }

        public ValueTask<ILegacySpaceOperation> CreateOwnedBackupRootAsync(string existingDestinationParent, CancellationToken token)
        {
            _ = LegacyPaths([existingDestinationParent]);
            return CreateOperation(LegacyWorkRootPurpose.BackupDestination, existingDestinationParent, token);
        }

        public ValueTask<ILegacySpaceOperation> CreateOwnedLibraryIncomingRootAsync(string existingLibraryRoot, CancellationToken token)
        {
            _ = LegacyPaths([existingLibraryRoot]);
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                _ = RequireLibraryRole(); // An unbound caller has no authority and has not started a creation.
                return CreateOperation(LegacyWorkRootPurpose.LibraryIncoming, existingLibraryRoot, token);
            }
        }

        private void ValidateIncomingUse(CreatedWorkRoot created) => coordinator.ValidateLegacyIncomingUse(this, created);

        private ValueTask<ILegacySpaceOperation> CreateOperation(LegacyWorkRootPurpose purpose, string? parent, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                RequireActive();
                if (_operationFaulted) throw new SpaceClaimException("writer.legacy_operation_uncertain");
                try
                {
                    CreatedWorkRoot root = coordinator.CreateLegacyWorkRoot(this, purpose, parent, token);
                    _uses = checked(_uses + 1);
                    return new ValueTask<ILegacySpaceOperation>(new LegacyOperation(this, root));
                }
                catch (LegacyWriterCreationException exception)
                {
                    if (exception.CreatingReservationCommitted != false || exception.PromotionCommitted != false)
                        _operationFaulted = true;
                    throw;
                }
                catch { _operationFaulted = true; throw; }
            }
        }

        public ValueTask<ILegacyCreatedRootUse> CreateContainedRootAsync(string existingParentDirectory,
            string directoryName, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                RequireActive();
                IRootIdentityHandle handle = coordinator.CreateContainedLegacyRoot(this, existingParentDirectory, directoryName, cancellationToken);
                try
                {
                    _uses = checked(_uses + 1);
                    return new ValueTask<ILegacyCreatedRootUse>(new CreatedUse(this, handle));
                }
                catch { handle.Dispose(); throw; }
            }
        }

        public async ValueTask CompleteDrainAsync(CancellationToken cancellationToken)
        {
            Task lifecycle;
            lock (_sync)
            {
                if (_ended) throw new ObjectDisposedException(nameof(ILegacyWriterSession));
                _closing = true;
                lifecycle = _lifecyclePins.Count == 0 ? Task.CompletedTask : _lifecycleDrained.Task;
            }
            // A genuine retained lifecycle use owns its root resources until
            // closure; await that memory signal without holding the parent lock.
            await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                if (_ended) throw new ObjectDisposedException(nameof(ILegacyWriterSession));
                if (_uses != 0) throw new SpaceClaimException("writer.outstanding_uses");
                if (_operationFaulted)
                {
                    End(drained: false, cancellationToken);
                    throw new SpaceClaimException("writer.legacy_operation_uncertain");
                }
                End(drained: true, cancellationToken);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (!_ended && DeferLifecycleDispose()) return;
                if (!_ended) End(drained: false, default);
            }
        }

        public async ValueTask DisposeAsync()
        {
            Dispose();
            Task? pending;
            lock (_sync) pending = _lifecycleCloseTask;
            if (pending is not null) await pending.ConfigureAwait(false);
        }

        public void Update(long revision, WriterRootReservation[] union, List<IRootIdentityHandle> added)
        {
            _revision = revision;
            _union = Array.AsReadOnly(union);
            guards.AddRange(added);
        }

        private void RequireActive()
        {
            if (_ended || _closing || _operationFaulted) throw new SpaceClaimException("writer.session_not_active");
        }

        private void End(bool drained, CancellationToken cancellationToken)
        {
            _closing = true;
            _ended = true;
            Exception? primary = null;
            try { coordinator.FinishLegacy(this, drained, cancellationToken); }
            catch (Exception exception) { primary = exception; }
            var cleanup = new List<Exception>();
            DisposeCreationResource(file, cleanup);
            foreach (IRootIdentityHandle guard in guards) DisposeCreationResource(guard, cleanup);
            ThrowOwnedOperationFailures(primary, cleanup, "writer.owned_session_cleanup_failed", SpacesFailurePhase.SessionRelease);
        }

        private sealed class Use(LegacySession owner) : ILegacyWriterUse
        {
            private LegacySession? _owner = owner;
            public void Dispose()
            {
                LegacySession? current = Interlocked.Exchange(ref _owner, null);
                if (current is not null) lock (current._sync) current._uses--;
            }
        }

        private sealed class CreatedUse(LegacySession owner, IRootIdentityHandle handle) : ILegacyCreatedRootUse
        {
            private LegacySession? _owner = owner;
            public RootIdentitySnapshot Root => handle.Snapshot;
            public void Dispose()
            {
                LegacySession? current = Interlocked.Exchange(ref _owner, null);
                if (current is null) return;
                lock (current._sync)
                {
                    try { handle.Dispose(); }
                    finally { current._uses--; }
                }
            }
        }

        private sealed class LegacyOperation(LegacySession owner, CreatedWorkRoot created) : ILegacySpaceOperation
        {
            private LegacySession? _owner = owner;
            public Guid OperationId => created.OperationId;
            public LegacyWorkRootPurpose Purpose => created.Purpose switch
            {
                WriterRootPurpose.LegacyRestoreStaging => LegacyWorkRootPurpose.RestoreStaging,
                WriterRootPurpose.LegacyTemporaryWork => LegacyWorkRootPurpose.TemporaryWork,
                WriterRootPurpose.LegacyBackupDestination => LegacyWorkRootPurpose.BackupDestination,
                WriterRootPurpose.LegacyLibraryIncoming => LegacyWorkRootPurpose.LibraryIncoming,
                _ => throw new InvalidOperationException("writer.wrong_legacy_operation_kind")
            };
            public RootIdentitySnapshot Root
            {
                get
                {
                    LegacySession current = _owner ?? throw new ObjectDisposedException(nameof(ILegacySpaceOperation));
                    lock (current._sync)
                    {
                        if (current._ended) throw new ObjectDisposedException(nameof(ILegacyWriterSession));
                        if (created.Purpose == WriterRootPurpose.LegacyLibraryIncoming)
                        {
                            LibraryRootRole role = current.RequireLibraryRole();
                            if (role.Epoch != created.LibraryRoleEpoch || role.Root.Identity != created.LibraryIdentity)
                                throw new SpaceClaimException("writer.library_role_epoch_changed");
                            current.ValidateIncomingUse(created);
                        }
                        return created.Root;
                    }
                }
            }
            public void Dispose()
            {
                LegacySession? current = Interlocked.Exchange(ref _owner, null);
                if (current is not null) lock (current._sync) current._uses--;
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
