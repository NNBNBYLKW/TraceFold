using System.Security.Cryptography;
using System.Text.Json;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private sealed partial class RelocationRecovery
    {
        private bool _writerReturned;

        public async ValueTask<ManagedSpaceOwnershipTransferReceipt> ResumeNewAsync(
            ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
            => await Run(async () =>
            {
                RequireMintedFacts(expected);
                if (_child is not null && !_child.TargetClosed)
                    throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "maintenance_child_not_closed");
                ManagedSpaceRelocationRecoveryFacts fresh = await VerifyCheckpoint(token).ConfigureAwait(false);
                if (fresh.Ownership != ManagedSpaceMaintenanceOwnership.New)
                    throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "new_ownership_required");
                _actionCommitted = true; return OwnershipReceipt();
            }, token).ConfigureAwait(false);

        public async ValueTask<ManagedSpaceOwnershipTransferReceipt> ResumeOldAsync(
            ManagedSpaceRelocationRecoveryFacts expected, ManagedSpaceRecoveryOldAction action, CancellationToken token)
            => await Run(async () =>
            {
                RequireMintedFacts(expected);
                if (_unregisteredTargetCreated || _child is not null && !_child.TargetClosed)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "owned_target_work_not_closed");
                ManagedSpaceRelocationRecoveryFacts fresh = await VerifyCheckpoint(token).ConfigureAwait(false);
                if (fresh.Ownership != ManagedSpaceMaintenanceOwnership.Old || action == ManagedSpaceRecoveryOldAction.Unknown
                    || !Enum.IsDefined(action)) throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "explicit_old_action_required");
                if (action == ManagedSpaceRecoveryOldAction.ReopenSource)
                {
                    if (_journal!.Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted)
                    {
                        if (!SourceSnapshotRequired(_journal.Checkpoint)) await CaptureOldSourceSnapshot(token).ConfigureAwait(false);
                        IEnumerable<SpaceRootRegistration> retired;
                        using (SpaceRegistryFile.Session locked = Current())
                            retired = locked.Version3!.RetiredRoots.ToArray();
                        if (_journal.Target is not null) retired = retired.Append(_journal.Target).Distinct();
                        SaveJournal(_journal.AbortKnownOld(), retired: retired);
                    }
                }
                else
                {
                    if (_journal!.Checkpoint is not (ManagedSpaceRelocationCheckpoint.TargetVerified or ManagedSpaceRelocationCheckpoint.Reviewed))
                        throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "target_copy_or_verification_not_complete");
                    if (_journal.Checkpoint == ManagedSpaceRelocationCheckpoint.TargetVerified)
                    {
                        ManagedRelocationEvidence evidence = _journal.Evidence with
                        {
                            ReviewInputRegistryGeneration = _generation, ReviewInputRegistrySha256 = _raw,
                            ReviewSha256 = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
                                { _journal.MigrationId, _journal.MaintenanceEpoch, _journal.Source, _journal.Target, _journal.Evidence })))
                        };
                        SaveJournal(_journal.Advance(ManagedSpaceRelocationCheckpoint.Reviewed, evidence: evidence));
                    }
                    using SpaceRegistryFile.Session locked = Current();
                    SpaceRootRegistration target = _journal.Target!;
                    var next = new SpaceRegistryDocument(locked.Document.UserScope, checked(locked.Document.Generation + 1),
                        locked.Document.CatalogState, locked.Document.Ownerships.Select(item => item == _journal.Source ? target : item), []);
                    PublishJournal(locked, _journal.Advance(ManagedSpaceRelocationCheckpoint.OwnershipTransferred), next,
                        locked.Version3!.RetiredRoots.Append(_journal.Source).Distinct());
                }
                _actionCommitted = true;
                return OwnershipReceipt();
            }, token).ConfigureAwait(false);

        public ValueTask<IManagedSpaceRelocationMaintenance> ResumeMigrationAsync(
            ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
            => ResumeMaintenanceChild(expected, token);

        private async Task CaptureOldSourceSnapshot(CancellationToken token)
        {
            ManagedRelocationJournal before = _journal!;
            if (before.Checkpoint is not (ManagedSpaceRelocationCheckpoint.SourceDrained or ManagedSpaceRelocationCheckpoint.TargetCreated))
                throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "early_old_snapshot_checkpoint_required");
            if (before.Recovery!.ArtifactIdentity is not null)
                throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "partial_snapshot_artifact_requires_explicit_recovery");
            string path = Path.Combine(_held!.DirectoryPath, "recovery-" + _epoch.ToString("N"));
            if (!OwnedSpaceDirectory.TryCreate(path, _known))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "snapshot_artifact_already_exists");
            RootIdentitySnapshot root = owner.Resolve(path, _guards);
            if (!root.AncestorIdentities.Contains(_held.NamespaceIdentity))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "snapshot_artifact_outside_namespace");
            using (IRootIdentityHandle parent = owner._resolver.Resolve(Path.GetDirectoryName(root.CanonicalPath)!))
                if (parent.Snapshot.Identity != _held.NamespaceIdentity)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "snapshot_artifact_parent_changed");
            ManagedRelocationJournal referenced = before.WithRecovery(before.Recovery.WithArtifact(root.CanonicalPath, root.Identity));
            SaveRecoveryState(referenced); // Exclusive physical creation is durable BEFORE the snapshot payload.
            string snapshot = Path.Combine(root.CanonicalPath, ManagedRelocationJournal.SnapshotName(selector.MigrationId));
            _facts = Facts(false);
            var data = new RecoveryData(this, _facts, snapshot, null);
            _data = data;
            UserDataRelocationRecoverySourceSnapshotEvidence evidence;
            await using (IManagedSpaceRecoveryUse use = data.RetainUse())
            {
                evidence = await verifier.CaptureSourceSnapshotAsync(use, data, token).ConfigureAwait(false);
                use.EnsureActive();
            }
            await data.DisposeAsync().ConfigureAwait(false); _data = null;
            RecoveryInventory inventory = await Inventory(_source!, false, token).ConfigureAwait(false);
            var sourceMain = await PinFingerprint(Database(_source!), token).ConfigureAwait(false);
            var actualSnapshot = await PinFingerprint(snapshot, token).ConfigureAwait(false);
            if (actualSnapshot.Length != evidence.Length || actualSnapshot.Sha != evidence.Sha256)
                throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "captured_snapshot_changed");
            _known.Add(snapshot);
            var updated = _journal!.Evidence with { InventorySha256 = inventory.Sha256,
                SourceDatabaseLength = evidence.Length, SourceDatabaseSha256 = evidence.Sha256,
                SourceSnapshotRelativePath = ManagedRelocationJournal.SnapshotName(selector.MigrationId),
                SourceMainLength = sourceMain.Length, SourceMainSha256 = sourceMain.Sha,
                AppliedMigrations = Array.AsReadOnly(evidence.AppliedMigrations.ToArray()) };
            SaveJournal(_journal.WithEvidence(updated));
            _snapshotPath = snapshot;
        }

        private void SaveRecoveryState(ManagedRelocationJournal after)
        {
            using SpaceRegistryFile.Session locked = Current();
            var next = new SpaceRegistryV3Document(locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                locked.Version3!.Relocations.Select(item => item.MigrationId == after.MigrationId ? after : item), locked.Version3.RetiredRoots);
            try { locked.CommitRecoveryState(_held!, after, _known); Applied(); }
            catch (SpaceMetadataPublicationException error)
            {
                if (error.CurrentState == SpaceMetadataCurrentState.NewCurrent) Applied();
                else if (error.CurrentState is SpaceMetadataCurrentState.Missing or SpaceMetadataCurrentState.Unknown) _publicationUnknown = true;
                throw;
            }
            void Applied() { _journal = after; _generation = next.Registry.Generation;
                _raw = SpaceDescriptorCodec.ComputeRawSha256(SpaceRegistryV3Codec.Serialize(next)); _validated = false; }
        }

        public async ValueTask<IRootClaimLease> CreateCurrentOwnerWriterLeaseAsync(
            ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
            => await Run(() =>
            {
                RequireMintedFacts(expected); RequireNoUses();
                if (_child is not null && !_child.TargetClosed)
                    throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "maintenance_child_not_closed");
                if (!_actionCommitted) throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "explicit_recovery_action_required");
                if (_writer is not null) return Task.FromResult<IRootClaimLease>(_writer);
                ClosePins(); // The target must not inherit any maintenance read pins that deny DB writes.
                SpaceContext context = _ownership == ManagedSpaceMaintenanceOwnership.New ? _target! : _source!;
                var guards = new List<IRootIdentityHandle>();
                FileStream? file = null;
                bool attached = false;
                Exception? primary = null;
                try
                {
                    RootIdentitySnapshot root = owner.Resolve(context.DataRoot.CanonicalPath, guards);
                    if (root.Identity != context.DataRoot.Identity
                        || JsonRootClaimCoordinator.ReadContext(root).DescriptorSha256 != context.DescriptorSha256)
                        throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "current_owner_root_changed");
                    using SpaceRegistryFile.Session locked = Current();
                    token.ThrowIfCancellationRequested();
                    if (locked.Document.WriterSessions.Any(item => item.Reference != _journal!.CurrentOwnerWriterReference)
                        || _journal!.CurrentOwnerWriterReference is not null && !_journal.CurrentOwnerHostClosed)
                        throw Denied(ManagedSpaceRecoveryErrorCode.LiveForeignWriter, "current_owner_not_closed");
                    if (_ownership == ManagedSpaceMaintenanceOwnership.New)
                        SpaceCreationIntent.MarkReady(context, SpaceCreationIntent.ReadInitializerReference(context));
                    else SpaceCreationIntent.RequireReady(context);
                    var reference = WriterSessionReference.ForManaged(context.SpaceId, owner._processEpoch, Guid.NewGuid());
                    var registration = new WriterSessionRegistration(reference, WriterSessionState.Active,
                        WriterRegistrationPhase.Registered, 1, 2, [new WriterRootRegistration(root.CanonicalPath, root.Identity, [])]);
                    file = locked.CreateWriterLease(registration, _known);
                    var next = locked.Document.WithWriterSessions([registration]);
                    try { PublishJournal(locked, _journal.WithCurrentOwnerWriter(reference), next); Attach(); }
                    catch (SpaceMetadataPublicationException error)
                    { if (error.CurrentState == SpaceMetadataCurrentState.NewCurrent) Attach(); throw; }
                    _writerReturned = true; _validated = true;
                    return Task.FromResult<IRootClaimLease>(_writer!);

                    void Attach()
                    {
                        if (attached) return;
                        guards.Add(locked.DetachNamespaceGuard());
                        var own = new RootCreation(owner, registration, locked.NamespaceIdentity, next.Generation, file!, guards,
                            new CreationProgress { RegistrationCommitted = true }) { Context = context, Root = root };
                        _writer = new CreatedManagedLease(owner, own, context, isInitializer: false);
                        attached = true;
                    }
                }
                catch (Exception error) { primary = error; }
                var cleanup = new List<Exception>();
                if (!attached)
                {
                    if (file is not null) DisposeCreationResource(file, cleanup);
                    foreach (IRootIdentityHandle guard in guards) DisposeCreationResource(guard, cleanup);
                }
                ThrowOwnedOperationFailures(primary, cleanup, "space.recovery.writer_creation_cleanup_failed");
                throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "writer_result_missing");
            }, token).ConfigureAwait(false);

        public async ValueTask ConfirmActivatedAsync(IRootClaimLease exactCurrentOwner, CancellationToken token)
            => _ = await Run(() =>
            {
                if (!ReferenceEquals(exactCurrentOwner, _writer) || _writer is null || !_writerReturned || !_actionCommitted)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "exact_issued_owner_required");
                RootCreation own = _writer.CaptureNormalRelocationTarget();
                using SpaceRegistryFile.Session locked = Current(acceptOwnPublication: true);
                owner.RequireRootCreation(locked, own);
                token.ThrowIfCancellationRequested();
                if (_ownership == ManagedSpaceMaintenanceOwnership.New && _journal!.Checkpoint == ManagedSpaceRelocationCheckpoint.OwnershipTransferred)
                    PublishJournal(locked, _journal.Advance(ManagedSpaceRelocationCheckpoint.Activated));
                _activated = true; _validated = true;
                return Task.FromResult(true);
            }, token).ConfigureAwait(false);

        public async ValueTask ConfirmUnactivatedHostClosedAsync(IRootClaimLease exactCurrentOwner, CancellationToken token)
            => _ = await Run(() =>
            {
                if (!ReferenceEquals(exactCurrentOwner, _writer) || _writer is null || _activated)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "exact_unactivated_owner_required");
                _writer.RequireRelocationTargetUsesDrained(); RequireNoUses();
                using SpaceRegistryFile.Session locked = Current(acceptOwnPublication: true);
                token.ThrowIfCancellationRequested();
                PublishJournal(locked, _journal!.WithCurrentOwnerHostClosed());
                return Task.FromResult(true);
            }, token).ConfigureAwait(false);

        public async ValueTask CompleteAsync(CancellationToken token)
            => _ = await Run(() =>
            {
                if (_closed) return Task.FromResult(true);
                if (!_activated || _writer is null || !_actionCommitted)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "activation_unconfirmed");
                RootCreation own = _writer.CaptureNormalRelocationTarget();
                using (SpaceRegistryFile.Session locked = Current(acceptOwnPublication: true))
                {
                    owner.RequireRootCreation(locked, own); token.ThrowIfCancellationRequested();
                    if (_ownership == ManagedSpaceMaintenanceOwnership.New && _journal!.Checkpoint == ManagedSpaceRelocationCheckpoint.Activated)
                        PublishJournal(locked, _journal.Advance(ManagedSpaceRelocationCheckpoint.Finalized));
                }
                ReleaseResources(releaseMigrationFence: true); _validated = true;
                return Task.FromResult(true);
            }, token).ConfigureAwait(false);

        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (_closed) return;
                if (_child is not null) await _child.DisposeAsync().ConfigureAwait(false);
                if (_data is not null) await _data.DisposeAsync().ConfigureAwait(false);
                RequireNoUses();
                if (!_registered && !_publicationUnknown)
                {
                    CloseLocalResources(); _held?.Dispose(); _closed = true; released(); return;
                }
                if (_writer is not null && !_writerReturned && !_activated)
                {
                    _writer.RequireRelocationTargetUsesDrained();
                    _writer.Dispose(); // No Host could have received this exact object.
                    using SpaceRegistryFile.Session locked = Current(acceptOwnPublication: true);
                    PublishJournal(locked, _journal!.WithCurrentOwnerHostClosed());
                }
                if (_writer is not null && !_activated && _journal?.CurrentOwnerHostClosed != true)
                    throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "issued_owner_host_close_unconfirmed");
                if (_activated)
                    throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "complete_required_after_activation");
                ReleaseResources(releaseMigrationFence: false);
            }
            finally { UpdateReceipt(); _gate.Release(); }
        }

        private void ReleaseResources(bool releaseMigrationFence)
        {
            RequireNoUses();
            if (_unregisteredTargetCreated)
                throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "unregistered_owned_target_creation");
            if (_releaseAttempted || _publicationUnknown) throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "release_requires_reobservation");
            bool notify = false;
            try
            {
                using SpaceRegistryFile.Session locked = Current(acceptOwnPublication: true);
                ManagedRelocationJournal after = _journal!.WithRecovery(_journal.Recovery!.WithReleased());
                if (releaseMigrationFence) after = after.WithFenceReleased();
                var next = new SpaceRegistryV3Document(locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                    locked.Version3!.Relocations.Select(item => item.MigrationId == after.MigrationId ? after : item), locked.Version3.RetiredRoots);
                _releaseAttempted = true;
                try { locked.ReleaseRecoveryResources(_held!, releaseMigrationFence, CloseLocalResources, _known); Applied(); }
                catch (SpaceMetadataPublicationException error)
                {
                    if (error.CurrentState == SpaceMetadataCurrentState.NewCurrent) Applied();
                    else _publicationUnknown = true;
                    throw;
                }
                void Applied() { _journal = after; _generation = next.Registry.Generation;
                    _raw = SpaceDescriptorCodec.ComputeRawSha256(SpaceRegistryV3Codec.Serialize(next)); _closed = true; notify = true; }
            }
            finally { if (notify) released(); }
        }

        private void ClosePins()
        {
            var failures = new List<Exception>();
            for (int index = _pins.Count - 1; index >= 0; index--)
                try { _pins[index].Dispose(); _pins.RemoveAt(index); } catch (Exception error) { failures.Add(error); }
            ThrowOwnedOperationFailures(null, failures, "space.recovery.read_pin_close_unconfirmed");
        }
        private void CloseLocalResources()
        {
            ClosePins();
            var failures = new List<Exception>();
            for (int index = _guards.Count - 1; index >= 0; index--)
                try { _guards[index].Dispose(); _guards.RemoveAt(index); } catch (Exception error) { failures.Add(error); }
            ThrowOwnedOperationFailures(null, failures, "space.recovery.root_guard_close_unconfirmed");
        }
        private ManagedSpaceOwnershipTransferReceipt OwnershipReceipt()
            => new(_ownership, _generation, _raw, Array.AsReadOnly(_known.ToArray()));
    }
}
