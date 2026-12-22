using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private void CompleteCreatedManaged(RootCreation own, SpaceContext context, RootClaimLeaseReference reference,
        CancellationToken token)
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
            if (old.Phase is not (WriterRegistrationPhase.Initializing or WriterRegistrationPhase.Registered))
                throw new SpaceInitializationException("space.live_initializer_lease_required");
            AdmissionView view = RefreshAdmission(locked, own.Reference, temporary, stale, token);
            WriterSessionFootprint current = view.Snapshot.Sessions.Single(s => s.Reference == own.Reference);
            RequireAdmission(new WriterAdmissionRequest(own.Reference, WriterAdmissionPurpose.ReenterSession,
                locked.Document.Generation, own.Registration.Revision, current.UsedRootUnion), view.Snapshot, token);
            RootIdentitySnapshot freshRoot = Resolve(context.DataRoot.CanonicalPath, temporary);
            SpaceContext fresh = ReadContext(freshRoot);
            if (freshRoot.Identity != context.DataRoot.Identity || fresh.Descriptor != context.Descriptor
                || fresh.DescriptorSha256 != context.DescriptorSha256
                || !locked.Document.Ownerships.Any(owner => owner.SpaceId == context.SpaceId
                    && owner.Identity == freshRoot.Identity && owner.DescriptorSha256 == fresh.DescriptorSha256))
                throw new SpaceInitializationException("space.initializer_registration_changed");
            token.ThrowIfCancellationRequested();
            SpaceCreationIntent.MarkReady(fresh, reference);
            if (old.Phase == WriterRegistrationPhase.Initializing)
            {
                var ready = new WriterSessionRegistration(old.Reference, WriterSessionState.Active,
                    WriterRegistrationPhase.Registered, checked(old.Revision + 1), 2, old.Roots);
                var next = locked.Document.WithWriterSessions(view.Observed.Select(s =>
                    s.Reference == own.Reference ? ready : s));
                try
                {
                    locked.Commit(next);
                    own.Advance(ready, next.Generation);
                }
                catch (SpaceMetadataPublicationException publication)
                {
                    if (publication.CurrentState == SpaceMetadataCurrentState.NewCurrent) own.Advance(ready, next.Generation);
                    throw;
                }
            }
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        foreach (IRootIdentityHandle guard in temporary) DisposeCreationResource(guard, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "space.created_initialization_cleanup_failed", SpacesFailurePhase.InitializationComplete);
    }

    private sealed partial class CreatedManagedLease : IRootClaimLease, IManagedSpaceOperations
    {
        private readonly object _sync = new();
        private readonly JsonRootClaimCoordinator _coordinator;
        private readonly RootCreation _own;
        private readonly bool _isInitializer;
        private bool _completed;
        private bool _ended;
        private bool _operationFaulted;
        private int _activeOperations;

        public CreatedManagedLease(JsonRootClaimCoordinator coordinator, RootCreation own,
            SpaceContext context, bool isInitializer = true)
        {
            _coordinator = coordinator;
            _own = own;
            _isInitializer = isInitializer;
            _completed = !isInitializer;
            Context = context;
            Reference = new RootClaimLeaseReference(own.Reference.LeaseId, own.Reference.ProcessEpoch,
                context.SpaceId, context.DataRoot.Identity);
        }

        public SpaceContext Context { get; }
        public RootClaimLeaseReference Reference { get; }
        public bool BelongsTo(JsonRootClaimCoordinator owner) => ReferenceEquals(_coordinator, owner);
        public TraceFold.Media.Infrastructure.Audio.AdmittedAudioUse RetainAudioUse(
            TraceFold.Media.Application.Common.AppDataPaths paths, string? library, CancellationToken token)
        {
            lock (_sync)
            {
                if (_lifecycleClosing) throw new SpaceClaimException("library.lifecycle.host_closing");
                if (_relocationSealed) throw new SpaceClaimException("migration.source_admission_sealed");
                RequireAudioOwner();
                if (_activeOperations == int.MaxValue) throw new SpaceClaimException("audio.owner_use_capacity");
                var use = _coordinator.CaptureAudioUse(paths, Context.DataRoot, Context, null, library,
                    locked => _coordinator.RequireRootCreation(locked, _own), RequireAudioOwner,
                    () => { lock (_sync) _activeOperations--; }, token);
                _activeOperations++;
                return use;
            }
        }
        private void RequireAudioOwner()
        {
            lock (_sync)
                if (_ended || !_completed || _operationFaulted || !_own.File.CanRead)
                    throw new SpaceClaimException("audio.managed_owner_not_live");
        }
        public ValueTask<IManagedSpaceOperation> CreateOwnedWorkRootAsync(ManagedWorkRootPurpose purpose, CancellationToken token)
        {
            if (purpose is not (ManagedWorkRootPurpose.RestoreStaging or ManagedWorkRootPurpose.TemporaryWork))
                throw new ArgumentException("writer.unknown_work_purpose", nameof(purpose));
            return CreateOperation(purpose, null, token);
        }

        public ValueTask<IManagedSpaceOperation> CreateOwnedBackupRootAsync(string existingDestinationParent, CancellationToken token)
        {
            _ = LegacyPaths([existingDestinationParent]);
            return CreateOperation(ManagedWorkRootPurpose.BackupDestination, existingDestinationParent, token);
        }

        public ValueTask<IManagedSpaceOperation> CreateOwnedLibraryIncomingRootAsync(string existingLibraryRoot, CancellationToken token)
        {
            _ = LegacyPaths([existingLibraryRoot]);
            return CreateOperation(ManagedWorkRootPurpose.LibraryIncoming, existingLibraryRoot, token);
        }

        private ValueTask<IManagedSpaceOperation> CreateOperation(ManagedWorkRootPurpose purpose, string? destinationParent, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_ended || !_completed || _operationFaulted || _relocationSealed || _lifecycleClosing)
                    throw new SpaceClaimException("writer.ready_live_operations_owner_required");
                try
                {
                    CreatedWorkRoot created = _coordinator.CreateManagedWorkRoot(_own, Context, purpose, token, destinationParent);
                    _activeOperations = checked(_activeOperations + 1);
                    return new ValueTask<IManagedSpaceOperation>(new OperationUse(this, created));
                }
                catch (ManagedWorkRootCreationException exception)
                {
                    if (exception.ReservationCommitted != false || exception.PromotionCommitted != false)
                        _operationFaulted = true; // Keep ambiguous/committed failed operation reservations.
                    throw;
                }
                catch
                {
                    _operationFaulted = true;
                    throw;
                }
            }
        }
        public void CompleteInitialization(CancellationToken token)
        {
            lock (_sync)
            {
                if (_ended || !_isInitializer || _relocationSealed) throw new SpaceInitializationException("space.live_initializer_lease_required");
                _coordinator.CompleteCreatedManaged(_own, Context, Reference, token);
                _completed = true;
            }
        }
        public void Dispose()
        {
            lock (_sync)
            {
                if (_ended) return;
                if (DeferLifecycleDispose()) return;
                if (_relocationOwner is not null)
                {
                    // The maintenance borrow owns a release barrier, not a second stream. An
                    // old Host/session Dispose cannot close the one actual source lease here.
                    _relocationDisposeRequested = true;
                    return;
                }
                _ended = true;
                Exception? primary = null;
                try { _own.End(drained: _completed && !_operationFaulted && _activeOperations == 0); }
                catch (Exception exception) { primary = exception; }
                var cleanup = new List<Exception>();
                if (_activeOperations != 0) cleanup.Add(new SpaceClaimException("writer.operations_not_drained"));
                ThrowOwnedOperationFailures(primary, cleanup, "writer.managed_session_cleanup_failed", SpacesFailurePhase.SessionRelease);
            }
        }
        public async ValueTask DisposeAsync()
        {
            Dispose();
            Task? pending;
            lock (_sync) pending = _lifecycleCloseTask;
            if (pending is not null) await pending.ConfigureAwait(false);
        }

        private sealed class OperationUse(CreatedManagedLease owner, CreatedWorkRoot created) : IManagedSpaceOperation
        {
            private CreatedManagedLease? _owner = owner;
            public Guid OperationId => created.OperationId;
            public ManagedWorkRootPurpose Purpose => created.Purpose switch
            {
                WriterRootPurpose.ManagedRestoreStaging => ManagedWorkRootPurpose.RestoreStaging,
                WriterRootPurpose.ManagedTemporaryWork => ManagedWorkRootPurpose.TemporaryWork,
                WriterRootPurpose.ManagedBackupDestination => ManagedWorkRootPurpose.BackupDestination,
                WriterRootPurpose.ManagedLibraryIncoming => ManagedWorkRootPurpose.LibraryIncoming,
                _ => throw new InvalidOperationException("writer.wrong_managed_operation_kind")
            };
            public RootIdentitySnapshot Root
            {
                get
                {
                    CreatedManagedLease current = _owner ?? throw new ObjectDisposedException(nameof(IManagedSpaceOperation));
                    lock (current._sync)
                    {
                        if (!ReferenceEquals(_owner, current) || current._ended)
                            throw new ObjectDisposedException(nameof(IRootClaimLease));
                        if (created.Purpose == WriterRootPurpose.ManagedLibraryIncoming)
                        {
                            if (!current._completed || current._operationFaulted)
                                throw new SpaceClaimException("writer.ready_live_operations_owner_required");
                            current._coordinator.ValidateManagedIncomingUse(current._own, current.Context, created);
                        }
                        return created.Root;
                    }
                }
            }
            internal CreatedWorkRoot RequireSoftwareSource(CreatedManagedLease expectedOwner)
            {
                // Caller holds this same parent's lock through capture. A DTO or
                // another parent's real operation cannot be substituted here.
                if (!ReferenceEquals(_owner, expectedOwner) || created.Purpose != WriterRootPurpose.ManagedTemporaryWork)
                    throw new SpaceClaimException("software.publication.same_parent_temporary_source_required");
                return created;
            }
            public void Dispose()
            {
                CreatedManagedLease? current = Volatile.Read(ref _owner);
                if (current is not null) lock (current._sync)
                {
                    if (ReferenceEquals(_owner, current)) { _owner = null; current._activeOperations--; }
                }
                // Keep root reservation AND pin in the session union until parent drain.
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
