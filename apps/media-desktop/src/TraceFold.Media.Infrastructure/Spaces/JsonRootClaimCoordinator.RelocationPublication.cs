using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private sealed partial class RelocationMaintenance
    {
        private bool _releaseAttempted;
        private FileStream? _pendingTargetFile;

        public async ValueTask<ManagedSpaceOwnershipTransferReceipt> PublishOwnershipAsync(ManagedSpaceOwnershipTransferFacts facts,
            CancellationToken token) => await RunIo(async () =>
            {
                if (_publishedNew) { ObserveOwnership(); return OwnershipReceipt(); }
                RequireClosedSource();
                if (_review is null || !SameReview(_review, facts) || _targetContext is null || _inventory is null)
                    throw new SpaceClaimException("migration.review_binding_mismatch");
                await VerifyCopiedFiles(token).ConfigureAwait(false);
                await RequireSourceMainUnchanged(token).ConfigureAwait(false);
                if ((await CaptureInventory(SourceContext, token).ConfigureAwait(false)).Sha256 != _inventory.Sha256)
                    throw new SpaceClaimException("migration.source_inventory_changed");
                (long length, string sha) = await Fingerprint(DatabasePath(_targetContext), token).ConfigureAwait(false);
                if (length != facts.TargetDatabaseLength || sha != facts.TargetDatabaseSha256)
                    throw new SpaceClaimException("migration.target_database_changed");
                try
                {
                    using SpaceRegistryFile.Session locked = RequireCurrent();
                    if (locked.Document.Generation != facts.RegistryGeneration || locked.RegistryRawSha256 != facts.RegistryRawSha256)
                        throw new SpaceClaimException("migration.review_stale");
                    ValidateContexts();
                    var next = new SpaceRegistryDocument(locked.Document.UserScope, checked(locked.Document.Generation + 1),
                        locked.Document.CatalogState, locked.Document.Ownerships.Select(owner =>
                            owner.SpaceId == SourceContext.SpaceId ? _journal!.Target! : owner), locked.Document.WriterSessions);
                    Save(locked, next, _journal!.Advance(ManagedSpaceRelocationCheckpoint.OwnershipTransferred),
                        locked.Version3!.RetiredRoots.Append(_journal.Source));
                }
                catch { ObserveOwnership(); throw; }
                return OwnershipReceipt();
            }, token).ConfigureAwait(false);

        public async ValueTask<IRootClaimLease> CreateTargetWriterLeaseAsync(CancellationToken token)
            => await Run(() =>
            {
                if (!_publishedNew || _targetContext is null || _targetReference is null || _targetFacade?.IsClosed != true)
                    throw new SpaceClaimException("migration.committed_closed_target_required");
                if (_targetLease is not null) return (IRootClaimLease)_targetLease;
                using SpaceRegistryFile.Session locked = RequireCurrent(allowPostTransferChanges: true);
                if (locked.Document.WriterSessions.Count != 0 || _journal!.CurrentOwnerWriterReference is not null)
                    throw new SpaceClaimException("migration.current_owner_writer_already_issued");
                token.ThrowIfCancellationRequested();
                ValidateContexts();
                SpaceCreationIntent.MarkReady(_targetContext, _targetReference);
                var reference = WriterSessionReference.ForManaged(_targetContext.SpaceId,
                    _targetReference.ProcessEpoch, _targetReference.ClaimId);
                var registration = new WriterSessionRegistration(reference, WriterSessionState.Active,
                    WriterRegistrationPhase.Registered, 1, 2,
                    [new WriterRootRegistration(_targetContext.DataRoot.CanonicalPath, _targetContext.DataRoot.Identity, [])]);
                _pendingTargetFile = locked.CreateWriterLease(registration, _knownPaths);
                var next = locked.Document.WithWriterSessions([registration]);
                bool committed = false;
                try
                {
                    Save(locked, next, _journal.WithCurrentOwnerWriter(reference));
                    committed = true;
                }
                catch (SpaceMetadataPublicationException publication)
                {
                    committed = publication.CurrentState == SpaceMetadataCurrentState.NewCurrent;
                    if (committed) AttachTarget();
                    throw;
                }
                if (committed) AttachTarget();
                return (IRootClaimLease)(_targetLease ?? throw new SpaceClaimException("migration.target_writer_not_created"));

                void AttachTarget()
                {
                    if (_targetLease is not null) return;
                    var guards = new List<IRootIdentityHandle>(_targetGuards) { locked.DetachNamespaceGuard() };
                    var own = new RootCreation(_owner, registration, locked.NamespaceIdentity, next.Generation,
                        _pendingTargetFile!, guards, new CreationProgress { RegistrationCommitted = true })
                    { Context = _targetContext, Root = _targetContext.DataRoot };
                    _targetLease = new CreatedManagedLease(_owner, own, _targetContext, isInitializer: false);
                    _targetGuards.Clear(); // Exactly one release owner: the new lease/Host.
                    _pendingTargetFile = null;
                }
            }, token).ConfigureAwait(false);

        public async ValueTask ConfirmActivatedAsync(IRootClaimLease actualTarget, CancellationToken token)
            => _ = await Run(() =>
            {
                if (!ReferenceEquals(actualTarget, _targetLease) || _targetLease is null || !_publishedNew)
                    throw new SpaceClaimException("migration.exact_current_owner_lease_required");
                RootCreation targetOwn = _targetLease.CaptureNormalRelocationTarget();
                using SpaceRegistryFile.Session locked = RequireCurrent(allowPostTransferChanges: true);
                _owner.RequireRootCreation(locked, targetOwn);
                token.ThrowIfCancellationRequested();
                if (!_activated)
                {
                    Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                        _journal!.Advance(ManagedSpaceRelocationCheckpoint.Activated));
                    _activated = true;
                }
                UpdateReceipt();
                return true;
            }, token).ConfigureAwait(false);

        public async ValueTask ConfirmUnactivatedTargetHostClosedAsync(IRootClaimLease exactTarget, CancellationToken token)
            => _ = await Run(() =>
            {
                if (!ReferenceEquals(exactTarget, _targetLease) || _targetLease is null || _activated)
                    throw new SpaceClaimException("migration.exact_unactivated_target_required");
                _targetLease.RequireRelocationTargetUsesDrained();
                using SpaceRegistryFile.Session locked = RequireCurrent(allowPostTransferChanges: true);
                token.ThrowIfCancellationRequested();
                Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions), _journal!.WithCurrentOwnerHostClosed());
                UpdateReceipt();
                return true;
            }, token).ConfigureAwait(false);

        public async ValueTask CompleteAsync(CancellationToken token)
            => _ = await Run(() => { CompleteCore(token); return true; }, token).ConfigureAwait(false);

        private void CompleteCore(CancellationToken token)
        {
            if (_closed) return;
            if (!_activated || !_publishedNew || _targetLease is null || _targetFacade?.IsClosed != true)
                throw new SpaceClaimException("migration.activation_unconfirmed_fence_retained");
            RootCreation targetOwn = _targetLease.CaptureNormalRelocationTarget();
            using (SpaceRegistryFile.Session locked = RequireCurrent(allowPostTransferChanges: true))
            {
                _owner.RequireRootCreation(locked, targetOwn);
                token.ThrowIfCancellationRequested();
                if (_journal!.Checkpoint == ManagedSpaceRelocationCheckpoint.Activated)
                    Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                        _journal.Advance(ManagedSpaceRelocationCheckpoint.Finalized));
            }
            ReleaseFence();
        }

        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (_closed) return;
                if (_targetFacade is not null) await _targetFacade.DisposeAsync().ConfigureAwait(false);
                if (_journal is null && _beginKnownOld)
                {
                    if (_maintenanceFile is not null) { _maintenanceFile.Dispose(); _maintenanceReleased = true; }
                    _source.ReturnUnbegunRelocationBorrow(this);
                    CloseGuards(_guards);
                    _closed = true;
                    UpdateReceipt();
                    _released();
                    return; // Borrowed source was not disposed.
                }
                if (_publishedNew)
                {
                    if (_activated && !_releaseAttempted) { CompleteCore(CancellationToken.None); return; }
                    throw new SpaceClaimException("migration.new_owner_recovery_required_fence_retained");
                }
                if (!_hostClosed || !_handedOff || _journal is null || _ownership != ManagedSpaceMaintenanceOwnership.Old)
                    throw new SpaceClaimException("migration.source_close_or_ownership_unknown_fence_retained");
                using (SpaceRegistryFile.Session locked = RequireCurrent())
                {
                    if (_createdTarget && _journal.Target is null)
                        throw new SpaceClaimException("migration.partial_creation_recovery_required");
                    ManagedRelocationJournal aborted = _journal.AbortKnownOld();
                    IEnumerable<SpaceRootRegistration> retired = locked.Version3!.RetiredRoots;
                    if (aborted.Target is not null) retired = retired.Append(aborted.Target);
                    Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions), aborted, retired);
                }
                ReleaseFence();
            }
            finally { UpdateReceipt(); _gate.Release(); }
        }

        private void ReleaseFence()
        {
            if (_releaseAttempted) throw new SpaceClaimException("migration.release_publication_requires_reobservation");
            bool notifyReleased = false;
            try
            {
                using SpaceRegistryFile.Session locked = RequireCurrent(allowPostTransferChanges: _publishedNew);
                ManagedRelocationJournal released = _journal!.WithFenceReleased();
                var next = new SpaceRegistryV3Document(locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                    locked.Version3!.Relocations.Select(item => item.MigrationId == MigrationId ? released : item), locked.Version3.RetiredRoots);
                _releaseAttempted = true;
                try
                {
                    locked.ReleaseRelocationFence(next, released, _sourceOwn.File, _maintenanceFile!, CloseOwnedResources, _knownPaths);
                    Released();
                }
                catch (SpaceMetadataPublicationException publication)
                {
                    if (publication.CurrentState == SpaceMetadataCurrentState.NewCurrent) Released();
                    throw;
                }
                void Released()
                {
                    _journal = released;
                    _expectedGeneration = next.Registry.Generation;
                    _expectedSha = SpaceDescriptorCodec.ComputeRawSha256(SpaceRegistryV3Codec.Serialize(next));
                    _closed = true;
                    notifyReleased = true;
                    UpdateReceipt();
                }
            }
            finally
            {
                // Never call the App-root/factory owner while holding the namespace lock.
                if (notifyReleased) _released();
            }
        }

        private void CloseOwnedResources()
        {
            var failures = new List<Exception>();
            foreach (FileStream stream in _trackedStreams)
                try { stream.Dispose(); } catch (Exception error) { failures.Add(error); }
            if (failures.Count != 0) throw new AggregateException("migration.data_stream_close_unknown", failures);
            _trackedStreams.Clear();
            try { _sourceOwn.File.Dispose(); _sourceReleased = true; }
            catch { _sourceReleased = null; throw; }
            CloseGuards(_sourceOwn.Guards);
            CloseGuards(_targetGuards);
            CloseGuards(_guards);
            try { _maintenanceFile!.Dispose(); _maintenanceReleased = true; }
            catch { _maintenanceReleased = null; throw; }
        }

        private static void CloseGuards(List<IRootIdentityHandle> guards)
        {
            var failures = new List<Exception>();
            for (int index = guards.Count - 1; index >= 0; index--)
                try { guards[index].Dispose(); guards.RemoveAt(index); }
                catch (Exception error) { failures.Add(error); }
            if (failures.Count != 0) throw new AggregateException("migration.guard_close_unknown", failures);
        }

        private void ValidateContexts()
        {
            using IRootIdentityHandle source = RequireDirectory(SourceContext, "");
            SpaceContext freshSource = JsonRootClaimCoordinator.ReadContext(source.Snapshot);
            if (freshSource.DescriptorSha256 != SourceContext.DescriptorSha256)
                throw new SpaceClaimException("migration.source_descriptor_changed");
            if (_targetContext is not null)
            {
                using IRootIdentityHandle target = RequireDirectory(_targetContext, "");
                SpaceContext freshTarget = JsonRootClaimCoordinator.ReadContext(target.Snapshot);
                if (freshTarget.DescriptorSha256 != _targetContext.DescriptorSha256)
                    throw new SpaceClaimException("migration.target_descriptor_changed");
            }
        }

        private void ObserveOwnership()
        {
            try
            {
                using SpaceRegistryFile.Session locked = _owner._registry.OpenAdmissionSession();
                SpaceRootRegistration? owner = locked.Document.Ownerships.SingleOrDefault(item => item.SpaceId == SourceContext.SpaceId);
                _ownership = owner is null ? ManagedSpaceMaintenanceOwnership.Missing
                    : _targetContext is not null && owner.Identity == _targetContext.DataRoot.Identity
                        && owner.DescriptorSha256 == _targetContext.DescriptorSha256 ? ManagedSpaceMaintenanceOwnership.New
                    : owner.Identity == SourceContext.DataRoot.Identity && owner.DescriptorSha256 == SourceContext.DescriptorSha256
                        ? ManagedSpaceMaintenanceOwnership.Old : ManagedSpaceMaintenanceOwnership.Unknown;
                _publishedNew |= _ownership == ManagedSpaceMaintenanceOwnership.New;
            }
            catch { _ownership = ManagedSpaceMaintenanceOwnership.Unknown; }
            UpdateReceipt();
        }
        private ManagedSpaceOwnershipTransferReceipt OwnershipReceipt() => new(_ownership, _expectedGeneration,
            string.IsNullOrEmpty(_expectedSha) ? null : _expectedSha, Array.AsReadOnly(_knownPaths.ToArray()));

        private static bool SameReview(ManagedSpaceOwnershipTransferFacts expected, ManagedSpaceOwnershipTransferFacts supplied)
            => expected.MigrationId == supplied.MigrationId && expected.SpaceId == supplied.SpaceId
                && expected.SourceRoot.Identity == supplied.SourceRoot.Identity && expected.SourceRoot.CanonicalPath == supplied.SourceRoot.CanonicalPath
                && expected.TargetRoot.Identity == supplied.TargetRoot.Identity && expected.TargetRoot.CanonicalPath == supplied.TargetRoot.CanonicalPath
                && expected.SourceDescriptorSha256 == supplied.SourceDescriptorSha256 && expected.TargetDescriptorSha256 == supplied.TargetDescriptorSha256
                && expected.RegistryGeneration == supplied.RegistryGeneration && expected.RegistryRawSha256 == supplied.RegistryRawSha256
                && expected.InventorySha256 == supplied.InventorySha256 && expected.SourceDatabaseLength == supplied.SourceDatabaseLength
                && expected.SourceDatabaseSha256 == supplied.SourceDatabaseSha256 && expected.TargetDatabaseLength == supplied.TargetDatabaseLength
                && expected.TargetDatabaseSha256 == supplied.TargetDatabaseSha256 && expected.MaintenanceEpoch == supplied.MaintenanceEpoch
                && expected.AppliedMigrations.SequenceEqual(supplied.AppliedMigrations, StringComparer.Ordinal);
    }

    private sealed partial class CreatedManagedLease
    {
        public RootCreation CaptureNormalRelocationTarget()
        {
            lock (_sync)
            {
                if (_ended || !_completed || _operationFaulted) throw new SpaceClaimException("migration.target_writer_not_live");
                return _own;
            }
        }
        public void RequireRelocationTargetUsesDrained()
        { lock (_sync) if (_activeOperations != 0) throw new SpaceClaimException("migration.target_uses_not_drained"); }
    }
}
