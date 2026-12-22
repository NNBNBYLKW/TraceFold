using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    internal IManagedSpaceRelocationRecovery CreateRelocationRecovery(ManagedSpaceRecoverySelector selector,
        IUserDataRelocationRecoveryDatabaseVerifier verifier, Action released) => new RelocationRecovery(this, selector, verifier, released);

    private sealed partial class RelocationRecovery : IManagedSpaceRelocationRecovery
    {
        private readonly JsonRootClaimCoordinator owner;
        private readonly ManagedSpaceRecoverySelector selector;
        private readonly IUserDataRelocationRecoveryDatabaseVerifier verifier;
        private readonly Action released;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _sync = new();
        private readonly Guid _epoch = Guid.NewGuid();
        private readonly Guid _leaseId = Guid.NewGuid();
        private readonly List<string> _known = [];
        private readonly List<IRootIdentityHandle> _guards = [];
        private readonly List<FileStream> _pins = [];
        private SpaceRegistryFile.RecoveryLeaseSet? _held;
        private ManagedRelocationJournal? _journal;
        private SpaceRegistryV3Document? _document;
        private SpaceContext? _source;
        private SpaceContext? _target;
        private ManagedSpaceRelocationRecoveryFacts? _facts;
        private CreatedManagedLease? _writer;
        private RecoveryData? _data;
        private RecoveryMaintenanceChild? _child;
        private bool _unregisteredTargetCreated;
        private long _generation;
        private string _raw = "";
        private string? _snapshotPath;
        private bool _registered;
        private bool _publicationUnknown;
        private bool _validated;
        private bool _actionCommitted;
        private bool _activated;
        private bool _closed;
        private bool _releaseAttempted;
        private ManagedSpaceMaintenanceOwnership _ownership = ManagedSpaceMaintenanceOwnership.Unknown;
        private IReadOnlyList<ManagedSpaceRecoveryBlock> _blocks = Array.Empty<ManagedSpaceRecoveryBlock>();
        private ManagedSpaceRecoveryReceipt _receipt;

        public RelocationRecovery(JsonRootClaimCoordinator coordinator, ManagedSpaceRecoverySelector selection,
            IUserDataRelocationRecoveryDatabaseVerifier databaseVerifier, Action onReleased)
        {
            owner = coordinator; selector = selection; verifier = databaseVerifier; released = onReleased;
            _receipt = new(selector.MigrationId, selector.MaintenanceEpoch, Guid.Empty, null,
                ManagedSpaceMaintenanceOwnership.Unknown, null, null, null, null, null, false,
                false, false, Array.Empty<string>(), Array.Empty<ManagedSpaceRecoveryBlock>());
        }

        public ManagedSpaceRecoveryReceipt ReadReceipt() => Volatile.Read(ref _receipt);

        public async ValueTask<ManagedSpaceRelocationRecoveryFacts> BeginAsync(CancellationToken token)
            => await Run(async () =>
            {
                if (_closed) throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "receiver_closed");
                if (_held is null)
                {
                    using SpaceRegistryFile.Session locked = owner._registry.OpenAdmissionSession();
                    token.ThrowIfCancellationRequested();
                    _held = locked.OpenRecoveryLeases(selector, _epoch, _leaseId, _known);
                    try { locked.CommitRecoveryRegistration(_held, _known); }
                    catch (SpaceMetadataPublicationException error)
                    {
                        _registered = error.CurrentState == SpaceMetadataCurrentState.NewCurrent;
                        _publicationUnknown = error.CurrentState is SpaceMetadataCurrentState.Unknown or SpaceMetadataCurrentState.Missing;
                        UpdateReceipt();
                        throw;
                    }
                    _registered = true;
                }
                return await VerifyCheckpoint(token).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

        public async ValueTask<ManagedSpaceRelocationRecoveryFacts> RevalidateAsync(CancellationToken token)
            => await Run(() => VerifyCheckpoint(token), token).ConfigureAwait(false);

        public async ValueTask<ManagedSpaceRelocationRecoveryFacts> ReobserveOwnershipAsync(
            ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
            => await Run(async () =>
            {
                RequireMintedFacts(expected);
                var fresh = await VerifyCheckpoint(token).ConfigureAwait(false);
                if (fresh.RegistryGeneration != expected.RegistryGeneration || fresh.RegistryRawSha256 != expected.RegistryRawSha256)
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "review_generation_changed");
                return fresh;
            }, token).ConfigureAwait(false);

        private SpaceRegistryFile.Session Current(bool acceptOwnPublication = false)
        {
            if (_closed || !_registered || _held is null || _publicationUnknown)
                throw Denied(ManagedSpaceRecoveryErrorCode.IoUnknown, "live_registered_recovery_required");
            SpaceRegistryFile.Session locked = owner._registry.OpenAdmissionSession();
            try
            {
                locked.RequireRegisteredRecovery(_held);
                ManagedRelocationJournal actual = locked.Version3!.ActiveRelocation!;
                if (_journal is not null
                    && (!SpaceRegistryV3Codec.SerializeJournal(_journal, locked.Document.UserScope).AsSpan()
                            .SequenceEqual(SpaceRegistryV3Codec.SerializeJournal(actual, locked.Document.UserScope))
                        || !acceptOwnPublication && (_generation != locked.Document.Generation || _raw != locked.RegistryRawSha256)))
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "registered_checkpoint_changed");
                _journal = actual; _document = locked.Version3; _generation = locked.Document.Generation; _raw = locked.RegistryRawSha256;
                SpaceRootRegistration? current = locked.Document.Ownerships.SingleOrDefault(item => item.SpaceId == actual.Source.SpaceId);
                _ownership = current is null ? ManagedSpaceMaintenanceOwnership.Missing
                    : current == actual.Source ? ManagedSpaceMaintenanceOwnership.Old
                    : current == actual.Target ? ManagedSpaceMaintenanceOwnership.New : ManagedSpaceMaintenanceOwnership.Unknown;
                if (_ownership is not (ManagedSpaceMaintenanceOwnership.Old or ManagedSpaceMaintenanceOwnership.New))
                    throw Denied(ManagedSpaceRecoveryErrorCode.OwnershipUnknown, "ownership_not_old_or_new");
                return locked;
            }
            catch (Exception primary)
            {
                var cleanup = new List<Exception>(); DisposeCreationResource(locked, cleanup);
                ThrowOwnedOperationFailures(primary, cleanup, "space.recovery.registry_session_cleanup_failed");
                throw;
            }
        }

        private async Task<ManagedSpaceRelocationRecoveryFacts> VerifyCheckpoint(CancellationToken token)
        {
            RequireNoUses();
            if (_writer is not null) throw Denied(ManagedSpaceRecoveryErrorCode.ResumeNotAllowed, "writer_already_issued");
            CloseLocalResources();
            _blocks = Array.Empty<ManagedSpaceRecoveryBlock>();
            using (SpaceRegistryFile.Session locked = Current()) { }
            _validated = false;
            token.ThrowIfCancellationRequested();
            ManagedRelocationJournal journal = _journal!;
            SpaceContext source = ObserveRoot(journal.Source);
            SpaceCreationIntent.RequireReady(source);
            SpaceContext? target = journal.Target is null ? null : ObserveRoot(journal.Target);
            if (target is not null && Overlaps(source.DataRoot, target.DataRoot))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "source_target_roots_overlap");
            foreach (SpaceRootRegistration registration in _document!.Registry.Ownerships.Concat(_document.RetiredRoots))
            {
                if (registration == journal.Source || registration == journal.Target) continue;
                SpaceContext other = ObserveRoot(registration);
                if (Overlaps(source.DataRoot, other.DataRoot) || target is not null && Overlaps(target.DataRoot, other.DataRoot))
                    throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "registered_roots_overlap");
            }
            using IRootIdentityHandle parent = owner._resolver.Resolve(journal.TargetParentPath);
            if (!parent.Snapshot.AncestryVerified || parent.Snapshot.Identity != journal.TargetParentIdentity
                || target is not null && (!target.DataRoot.AncestorIdentities.Contains(parent.Snapshot.Identity)
                    || target.DataRoot.Identity == source.DataRoot.Identity))
                throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "target_parent_changed");
            _source = source; _target = target;
            if (target is not null) RequireTargetDatabaseParent();
            RecoveryInventory sourceInventory = await Inventory(source, false, token).ConfigureAwait(false);
            if (journal.Evidence.InventorySha256 is not null && journal.Evidence.InventorySha256 != sourceInventory.Sha256)
                throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "source_inventory_changed");
            (long mainLength, string mainSha) = await PinFingerprint(Database(source), token).ConfigureAwait(false);
            if (journal.Evidence.SourceMainSha256 is not null && (mainLength != journal.Evidence.SourceMainLength
                || mainSha != journal.Evidence.SourceMainSha256))
                throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "source_main_changed");
            _snapshotPath = null;
            if (SourceSnapshotRequired(journal.Checkpoint))
            {
                _snapshotPath = ResolveSnapshot(journal, target);
                var snapshot = await PinFingerprint(_snapshotPath, token).ConfigureAwait(false);
                if (snapshot.Length != journal.Evidence.SourceDatabaseLength || snapshot.Sha != journal.Evidence.SourceDatabaseSha256)
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "source_snapshot_changed");
            }
            bool requireTarget = TargetDatabaseRequired(journal.Checkpoint, _ownership);
            if (requireTarget)
            {
                if (target is null) throw Denied(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "target_missing");
                var actual = await PinFingerprint(Database(target), token).ConfigureAwait(false);
                if (actual.Length != journal.Evidence.TargetDatabaseLength || actual.Sha != journal.Evidence.TargetDatabaseSha256)
                    throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "target_database_changed");
                await RequireMatchingTargetInventory(sourceInventory, target, token).ConfigureAwait(false);
            }
            _facts = Facts(false);
            var access = new RecoveryData(this, _facts, _snapshotPath, requireTarget ? Database(target!) : null);
            _data = access;
            await using (IManagedSpaceRecoveryUse use = access.RetainUse())
            {
                if (journal.Checkpoint == ManagedSpaceRelocationCheckpoint.SnapshotFixed
                    && journal.Evidence.AppliedMigrations is not { Count: > 0 })
                {
                    UserDataRelocationRecoverySourceSnapshotEvidence evidence = await verifier.VerifySourceSnapshotAsync(use,
                        access, journal.Evidence.SourceDatabaseLength!.Value, journal.Evidence.SourceDatabaseSha256!, token).ConfigureAwait(false);
                    use.EnsureActive();
                    if (evidence.Length != journal.Evidence.SourceDatabaseLength || evidence.Sha256 != journal.Evidence.SourceDatabaseSha256)
                        throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "observed_snapshot_changed");
                    SaveJournal(journal.WithEvidence(journal.Evidence.BindObservedMigrations(evidence.AppliedMigrations)));
                }
                else
                {
                    UserDataRelocationRecoveryDatabaseEvidence evidence = await verifier.VerifyAsync(use, access, _facts, token).ConfigureAwait(false);
                    RequireEvidence(evidence, _facts);
                }
            }
            await access.DisposeAsync().ConfigureAwait(false);
            _data = null;
            // The long metadata/SQLite work ran outside the registry lock. Re-read
            // exact CAS/header state before returning any positive validation fact.
            using (SpaceRegistryFile.Session locked = Current()) { }
            _validated = true;
            _facts = Facts(true);
            UpdateReceipt();
            return _facts;
        }

        private ManagedSpaceRelocationRecoveryFacts Facts(bool validated)
        {
            ManagedRelocationJournal j = _journal!;
            ManagedRelocationEvidence e = j.Evidence;
            ManagedSpaceOwnershipTransferFacts? transfer = j.Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
                && (int)j.Checkpoint >= (int)ManagedSpaceRelocationCheckpoint.Reviewed && _source is not null && _target is not null
                ? new(j.MigrationId, j.Source.SpaceId, _source.DataRoot, _target.DataRoot,
                    j.Source.DescriptorSha256, j.Target!.DescriptorSha256, _generation, _raw,
                    e.InventorySha256!, e.SourceDatabaseLength!.Value, e.SourceDatabaseSha256!,
                    e.TargetDatabaseLength!.Value, e.TargetDatabaseSha256!, e.AppliedMigrations ?? [], j.MaintenanceEpoch) : null;
            return new ManagedSpaceRelocationRecoveryFacts(j.MigrationId, j.MaintenanceEpoch, _epoch, j.Source.SpaceId,
                _ownership, j.Checkpoint, _generation, _raw, _source, _target, e.InventorySha256,
                SourceSnapshotRequired(j.Checkpoint) ? e.SourceDatabaseLength : null,
                SourceSnapshotRequired(j.Checkpoint) ? e.SourceDatabaseSha256 : null,
                TargetDatabaseRequired(j.Checkpoint, _ownership) ? e.TargetDatabaseLength : null,
                TargetDatabaseRequired(j.Checkpoint, _ownership) ? e.TargetDatabaseSha256 : null,
                SourceSnapshotRequired(j.Checkpoint) || TargetDatabaseRequired(j.Checkpoint, _ownership)
                    ? Array.AsReadOnly((e.AppliedMigrations ?? []).ToArray()) : Array.Empty<string>(),
                j.SourceHostClosed, validated, _publicationUnknown, transfer, Array.Empty<ManagedSpaceRecoveryBlock>()).Validate();
        }

        private void RequireMintedFacts(ManagedSpaceRelocationRecoveryFacts expected)
        {
            if (!ReferenceEquals(expected, _facts) || !_validated || !expected.CanResume)
                throw Denied(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "fresh_private_facts_required");
            using SpaceRegistryFile.Session locked = Current();
        }

        private void SaveJournal(ManagedRelocationJournal after, SpaceRegistryDocument? registry = null,
            IEnumerable<SpaceRootRegistration>? retired = null)
        {
            using SpaceRegistryFile.Session locked = Current();
            PublishJournal(locked, after, registry, retired);
        }

        private void PublishJournal(SpaceRegistryFile.Session locked, ManagedRelocationJournal after,
            SpaceRegistryDocument? registry = null, IEnumerable<SpaceRootRegistration>? retired = null)
        {
            var next = new SpaceRegistryV3Document(registry ?? locked.Document.WithWriterSessions(locked.Document.WriterSessions),
                locked.Version3!.Relocations.Select(item => item.MigrationId == after.MigrationId ? after : item),
                retired ?? locked.Version3.RetiredRoots);
            try
            {
                locked.CommitRelocation(next, after, _held!.Source, _held.Maintenance, _known, _held);
                Applied();
            }
            catch (SpaceMetadataPublicationException error)
            {
                if (error.CurrentState == SpaceMetadataCurrentState.NewCurrent) Applied();
                else if (error.CurrentState is SpaceMetadataCurrentState.Missing or SpaceMetadataCurrentState.Unknown)
                    _publicationUnknown = true;
                UpdateReceipt(); throw;
            }
            void Applied()
            {
                _journal = after; _generation = next.Registry.Generation;
                _raw = SpaceDescriptorCodec.ComputeRawSha256(SpaceRegistryV3Codec.Serialize(next));
                _validated = false;
                _ownership = after.Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
                    && (int)after.Checkpoint >= (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred
                    ? ManagedSpaceMaintenanceOwnership.New : ManagedSpaceMaintenanceOwnership.Old;
            }
        }

        private async ValueTask<T> Run<T>(Func<Task<T>> work, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try { return await Task.Run(work, CancellationToken.None).ConfigureAwait(false); }
            finally { UpdateReceipt(); _gate.Release(); }
        }
        private ManagedSpaceRelocationRecoveryException Denied(string code, string detail)
        {
            _blocks = Array.AsReadOnly(new[] { new ManagedSpaceRecoveryBlock(code, detail) });
            _validated = false;
            return new(code, selector, _facts is null ? null : _facts with { Blocks = _blocks }, false, _blocks);
        }
        private static bool SourceSnapshotRequired(ManagedSpaceRelocationCheckpoint checkpoint)
            => checkpoint == ManagedSpaceRelocationCheckpoint.Aborted || (int)checkpoint >= (int)ManagedSpaceRelocationCheckpoint.SnapshotFixed;
        private static bool TargetDatabaseRequired(ManagedSpaceRelocationCheckpoint checkpoint, ManagedSpaceMaintenanceOwnership ownership)
            => checkpoint != ManagedSpaceRelocationCheckpoint.Aborted && (ownership == ManagedSpaceMaintenanceOwnership.New
                || (int)checkpoint >= (int)ManagedSpaceRelocationCheckpoint.TargetVerified);
        private void UpdateReceipt() => Volatile.Write(ref _receipt, new(selector.MigrationId, selector.MaintenanceEpoch,
            _registered ? _epoch : Guid.Empty, _registered ? _leaseId : null, _ownership, _journal?.Checkpoint,
            _facts is null ? null : _validated, _journal?.SourceHostClosed,
            _activated && _ownership == ManagedSpaceMaintenanceOwnership.Old,
            _activated && _ownership == ManagedSpaceMaintenanceOwnership.New, _closed,
            _journal?.FenceReleased, _publicationUnknown, Array.AsReadOnly(_known.ToArray()),
            _blocks));
    }
}
