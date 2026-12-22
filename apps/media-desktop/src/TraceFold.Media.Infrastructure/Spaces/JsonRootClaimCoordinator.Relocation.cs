using System.Security.Cryptography;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    /// <summary>
    /// Read-only begin eligibility observation for the exact retained source.
    /// This opens no maintenance lease and never seals source admission.
    /// </summary>
    public ValueTask<ManagedSpaceRelocationBeginEligibility>
        InspectRelocationBeginEligibilityAsync(
            IRootClaimLease source,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is not CreatedManagedLease actual
            || !actual.BelongsTo(this))
        {
            return ValueTask.FromResult(
                ManagedSpaceRelocationBeginEligibility
                    .SourceWriterUnavailable);
        }

        WriterSessionReference sourceReference;
        try
        {
            sourceReference =
                actual.CaptureRelocationBeginReference();
        }
        catch (SpaceClaimException)
        {
            return ValueTask.FromResult(
                ManagedSpaceRelocationBeginEligibility
                    .SourceWriterUnavailable);
        }

        using SpaceRegistryFile.Session locked =
            _registry.OpenAdmissionSession();
        return ValueTask.FromResult(ClassifyBeginEligibility(
            locked,
            sourceReference));
    }

    internal IManagedSpaceRelocationMaintenance CreateRelocationMaintenance(IRootClaimLease source,
        ManagedSpaceRelocationIntent intent, Action released)
    {
        if (source is not CreatedManagedLease actual || !actual.BelongsTo(this))
            throw new SpaceClaimException("migration.compatible_private_source_required");
        OwnedSpaceDirectory.RequireLeaf(intent.DirectoryName);
        return new RelocationMaintenance(this, actual, intent, released);
    }

    private static ManagedSpaceRelocationBeginEligibility
        ClassifyBeginEligibility(
            SpaceRegistryFile.Session locked,
            WriterSessionReference sourceReference)
    {
        if (locked.Version3?.ActiveRelocation is not null)
        {
            return ManagedSpaceRelocationBeginEligibility
                .ActiveRelocation;
        }

        IReadOnlyList<WriterSessionRegistration> writers =
            locked.Document.WriterSessions;
        if (writers.Count > 1)
        {
            return ManagedSpaceRelocationBeginEligibility
                .OtherWriterPresent;
        }
        if (writers.Count != 1
            || writers[0].Reference != sourceReference
            || writers[0].LeaseHeaderVersion != 2
            || writers[0].Phase
                != WriterRegistrationPhase.Registered)
        {
            return ManagedSpaceRelocationBeginEligibility
                .SourceWriterUnavailable;
        }

        return ManagedSpaceRelocationBeginEligibility.Ready;
    }

    private sealed partial class RelocationMaintenance
        : IManagedSpaceRelocationMaintenance,
          IManagedSpaceRelocationBeginPreflight
    {
        private readonly JsonRootClaimCoordinator _owner;
        private readonly CreatedManagedLease _source;
        private readonly RootCreation _sourceOwn;
        private readonly ManagedSpaceRelocationIntent _intent;
        private readonly Action _released;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly List<string> _knownPaths = [];
        private readonly List<IRootIdentityHandle> _guards = [];
        private readonly List<IRootIdentityHandle> _targetGuards = [];
        private readonly Guid _epoch = Guid.NewGuid();
        private readonly Guid _maintenanceId = Guid.NewGuid();
        private FileStream? _maintenanceFile;
        private FileStream? _sourceDatabasePin;
        private ManagedRelocationJournal? _journal;
        private SpaceContext? _targetContext;
        private RelocationTarget? _targetFacade;
        private CreatedManagedLease? _targetLease;
        private RootClaimLeaseReference? _targetReference;
        private byte[]? _descriptorBytes;
        private bool _beginKnownOld = true;
        private bool _handedOff;
        private bool _hostClosed;
        private bool _createdTarget;
        private bool _targetCreationAttempted;
        private bool _publishedNew;
        private bool _activated;
        private bool _closed;
        private bool? _sourceReleased = false;
        private bool? _maintenanceReleased = true;
        private long _expectedGeneration;
        private string _expectedSha = "";
        private ManagedSpaceOwnershipTransferFacts? _review;
        private ManagedSpaceMaintenanceOwnership _ownership = ManagedSpaceMaintenanceOwnership.Unknown;
        private ManagedSpaceMaintenanceReceipt _receipt;

        public RelocationMaintenance(JsonRootClaimCoordinator owner, CreatedManagedLease source,
            ManagedSpaceRelocationIntent intent, Action released)
        {
            _owner = owner;
            _source = source;
            _intent = intent;
            _released = released;
            MigrationId = Guid.NewGuid();
            SourceContext = source.Context;
            _sourceOwn = source.ReserveRelocationSource(this);
            _receipt = new(MigrationId, _ownership, SourceContext, null, false, false, null, null,
                true, false, Array.Empty<string>());
        }

        public Guid MigrationId { get; }
        public SpaceContext SourceContext { get; }
        public ManagedSpaceMaintenancePurpose Purpose => ManagedSpaceMaintenancePurpose.Relocate;
        public long ExpectedRegistryGeneration => _expectedGeneration;
        public string ExpectedRegistryRawSha256 => _expectedSha;
        public ManagedSpaceMaintenanceReceipt ReadReceipt() => Volatile.Read(ref _receipt);

        public ValueTask<ManagedSpaceRelocationBeginEligibility>
            InspectBeginEligibilityAsync(
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_closed)
            {
                return ValueTask.FromResult(
                    ManagedSpaceRelocationBeginEligibility
                        .SourceWriterUnavailable);
            }

            using SpaceRegistryFile.Session locked =
                _owner._registry.OpenAdmissionSession();
            return ValueTask.FromResult(ClassifyBeginEligibility(
                locked,
                _sourceOwn.Reference));
        }

        public async ValueTask BeginAsync(CancellationToken token)
            => _ = await Run(() => { BeginCore(token); return true; }, token).ConfigureAwait(false);

        private void BeginCore(CancellationToken token)
        {
            if (_journal is not null)
            {
                using SpaceRegistryFile.Session existing = RequireCurrent();
                return;
            }
            try
            {
                _source.SealRelocationSource(this);
            }
            catch (SpaceClaimException exception)
            {
                throw new ManagedSpaceRelocationBeginConflictException(
                    ManagedSpaceRelocationBeginEligibility
                        .SourceWriterUnavailable,
                    exception);
            }
            using SpaceRegistryFile.Session locked = _owner._registry.OpenAdmissionSession();
            token.ThrowIfCancellationRequested();
            ManagedSpaceRelocationBeginEligibility eligibility =
                ClassifyBeginEligibility(locked, _sourceOwn.Reference);
            if (eligibility
                != ManagedSpaceRelocationBeginEligibility.Ready)
            {
                throw new ManagedSpaceRelocationBeginConflictException(
                    eligibility);
            }
            WriterSessionRegistration before = _owner.RequireRootCreation(locked, _sourceOwn);
            RootIdentitySnapshot fresh = _owner.Resolve(SourceContext.DataRoot.CanonicalPath, _guards);
            SpaceContext context = JsonRootClaimCoordinator.ReadContext(fresh);
            SpaceCreationIntent.RequireReady(context);
            if (fresh.Identity != SourceContext.DataRoot.Identity || context.DescriptorSha256 != SourceContext.DescriptorSha256)
                throw new SpaceClaimException("migration.source_context_changed");
            SpaceRootRegistration sourceOwner = locked.Document.Ownerships.SingleOrDefault(item => item.SpaceId == context.SpaceId
                && item.Identity == fresh.Identity && item.DescriptorSha256 == context.DescriptorSha256)
                ?? throw new SpaceClaimException("migration.source_ownership_changed");
            RootIdentitySnapshot parent = _owner.Resolve(_intent.DestinationParentDirectory, _guards);
            var reservation = new WriterRootRegistration(parent.CanonicalPath, parent.Identity, [_intent.DirectoryName]);
            WriterRootReservation candidate = _owner.RequireFreshLeaf(reservation, _guards, locked.NamespaceSnapshot);
            RequireDisjointCandidate(candidate, locked, before);
            _descriptorBytes = SpaceRegistryFile.ReadFile(Path.Combine(fresh.CanonicalPath, SpaceDescriptorContract.RelativeFileName),
                SpaceDescriptorContract.MaximumByteLength);
            if (SpaceDescriptorCodec.ComputeRawSha256(_descriptorBytes) != context.DescriptorSha256)
                throw new SpaceClaimException("migration.source_descriptor_changed");
            var closing = new WriterSessionRegistration(before.Reference, WriterSessionState.Closing, before.Phase,
                checked(before.Revision + 1), before.LeaseHeaderVersion, before.Roots);
            string sourceHeaderHash = HashHeldStream(_sourceOwn.File);
            var seed = new ManagedRelocationJournal(MigrationId, _epoch, _maintenanceId, locked.NamespaceIdentity,
                sourceOwner, closing, sourceHeaderHash, new string('0', 64), parent.CanonicalPath, parent.Identity,
                [_intent.DirectoryName], locked.Document.Generation, locked.RegistryRawSha256, ManagedSpaceRelocationCheckpoint.SourceReserved);
            string maintenanceHash = SpaceDescriptorCodec.ComputeRawSha256(SpaceRegistryFile.MaintenanceLeaseHeader(seed));
            var journal = new ManagedRelocationJournal(MigrationId, _epoch, _maintenanceId, locked.NamespaceIdentity,
                sourceOwner, closing, sourceHeaderHash, maintenanceHash, parent.CanonicalPath, parent.Identity,
                [_intent.DirectoryName], locked.Document.Generation, locked.RegistryRawSha256, ManagedSpaceRelocationCheckpoint.SourceReserved);
            _maintenanceFile = locked.CreateMaintenanceLease(journal, _knownPaths);
            _maintenanceReleased = false;
            var next = new SpaceRegistryDocument(locked.Document.UserScope, checked(locked.Document.Generation + 1),
                locked.Document.CatalogState, locked.Document.Ownerships, [closing]);
            try { Save(locked, next, journal); }
            finally
            {
                if (_journal is not null) _sourceOwn.Advance(closing, _expectedGeneration);
                UpdateReceipt();
            }
        }

        public async ValueTask HandoffDrainedSourceAsync(CancellationToken token)
            => _ = await Run(() =>
            {
                if (_handedOff) { using var current = RequireCurrent(); return true; }
                _source.RequireRelocationSourceDrained(this);
                Exception? primary = null;
                try
                {
                    using SpaceRegistryFile.Session locked = RequireCurrent();
                    token.ThrowIfCancellationRequested();
                    if (_journal!.Checkpoint != ManagedSpaceRelocationCheckpoint.SourceDrained)
                    {
                        var next = locked.Document.WithWriterSessions(locked.Document.WriterSessions.Where(writer =>
                            writer.Reference != _sourceOwn.Reference));
                        Save(locked, next, _journal.Advance(ManagedSpaceRelocationCheckpoint.SourceDrained));
                    }
                }
                catch (Exception error) { primary = error; }
                var cleanup = new List<Exception>();
                if (_journal?.Checkpoint == ManagedSpaceRelocationCheckpoint.SourceDrained)
                    try
                    {
                        RootCreation transferred = _source.HandoffRelocationSource(this);
                        if (!ReferenceEquals(transferred, _sourceOwn)) throw new SpaceClaimException("migration.source_owner_slot_changed");
                        _handedOff = true;
                        _sourceReleased = true;
                    }
                    catch (Exception error) { cleanup.Add(error); }
                UpdateReceipt();
                ThrowOwnedOperationFailures(primary, cleanup, "migration.source_handoff_failed", SpacesFailurePhase.Unknown);
                return true;
            }, token).ConfigureAwait(false);

        public async ValueTask ConfirmSourceHostClosedAsync(IRootClaimLease exactSource, CancellationToken token)
            => _ = await Run(() =>
            {
                if (!ReferenceEquals(exactSource, _source) || !_handedOff)
                    throw new SpaceClaimException("migration.exact_handed_off_source_required");
                _source.RequireRelocationOwner(this, handedOff: true);
                using SpaceRegistryFile.Session locked = RequireCurrent();
                token.ThrowIfCancellationRequested();
                if (!_hostClosed)
                {
                    Save(locked, locked.Document.WithWriterSessions(locked.Document.WriterSessions), _journal!.WithSourceHostClosed());
                    _hostClosed = true;
                }
                UpdateReceipt();
                return true;
            }, token).ConfigureAwait(false);

        private void RequireDisjointCandidate(WriterRootReservation candidate, SpaceRegistryFile.Session locked,
            WriterSessionRegistration sourceWriter)
        {
            foreach (SpaceRootRegistration owner in locked.Document.Ownerships.Concat(
                         (IEnumerable<SpaceRootRegistration>?)locked.Version3?.RetiredRoots ?? Array.Empty<SpaceRootRegistration>()))
            {
                RootIdentitySnapshot actual = _owner.Resolve(owner.CanonicalPath, _guards);
                if (actual.Identity != owner.Identity || candidate.RelateTo(WriterRootReservation.Existing(actual)) != WriterRootRelation.Disjoint)
                    throw new SpaceClaimException("migration.target_root_conflict_or_unknown");
            }
            foreach (WriterRootRegistration root in sourceWriter.Roots)
                if (candidate.RelateTo(_owner.RefreshRootReservation(root, _guards)) != WriterRootRelation.Disjoint)
                    throw new SpaceClaimException("migration.target_overlaps_source_union");
        }

        private SpaceRegistryFile.Session RequireCurrent(bool allowPostTransferChanges = false)
        {
            if (_closed || _journal is null || _maintenanceFile is null)
                throw new SpaceClaimException("migration.live_maintenance_required");
            _source.RequireRelocationOwner(this, _handedOff);
            SpaceRegistryFile.Session locked = _owner._registry.OpenAdmissionSession();
            try
            {
                locked.RequireHeldRelocationLeases(_journal, _sourceOwn.File, _maintenanceFile);
                ManagedRelocationJournal stored = locked.Version3?.Relocations.SingleOrDefault(item => item.MigrationId == MigrationId)
                    ?? throw new SpaceClaimException("migration.journal_missing");
                if (!SpaceRegistryV3Codec.SerializeJournal(stored, locked.Document.UserScope).AsSpan()
                    .SequenceEqual(SpaceRegistryV3Codec.SerializeJournal(_journal, locked.Document.UserScope)))
                    throw new SpaceClaimException("migration.journal_changed");
                if (!allowPostTransferChanges && (locked.Document.Generation != _expectedGeneration || locked.RegistryRawSha256 != _expectedSha))
                    throw new SpaceClaimException("migration.review_stale");
                if (allowPostTransferChanges)
                { _expectedGeneration = locked.Document.Generation; _expectedSha = locked.RegistryRawSha256; }
                return locked;
            }
            catch { locked.Dispose(); throw; }
        }

        private void Save(SpaceRegistryFile.Session locked, SpaceRegistryDocument next, ManagedRelocationJournal journal,
            IEnumerable<SpaceRootRegistration>? retired = null)
        {
            var envelope = new SpaceRegistryV3Document(next,
                ((IEnumerable<ManagedRelocationJournal>?)locked.Version3?.Relocations ?? Array.Empty<ManagedRelocationJournal>())
                    .Where(item => item.MigrationId != MigrationId).Append(journal),
                retired ?? ((IEnumerable<SpaceRootRegistration>?)locked.Version3?.RetiredRoots ?? Array.Empty<SpaceRootRegistration>()));
            try
            {
                if (_journal is null) _beginKnownOld = false;
                locked.CommitRelocation(envelope, journal, _sourceOwn.File,
                    _maintenanceFile ?? throw new SpaceClaimException("migration.maintenance_lease_missing"), _knownPaths);
                Applied();
            }
            catch (SpaceMetadataPublicationException publication)
            {
                _beginKnownOld = publication.CurrentState == SpaceMetadataCurrentState.OldCurrent && _journal is null;
                if (publication.CurrentState == SpaceMetadataCurrentState.NewCurrent) Applied();
                else if (publication.CurrentState is SpaceMetadataCurrentState.Unknown or SpaceMetadataCurrentState.Missing)
                    _ownership = publication.CurrentState == SpaceMetadataCurrentState.Missing
                        ? ManagedSpaceMaintenanceOwnership.Missing : ManagedSpaceMaintenanceOwnership.Unknown;
                UpdateReceipt();
                throw;
            }
            catch
            {
                if (_journal is null) _beginKnownOld = !locked.PublicationAttempted;
                if (locked.PublicationAttempted) _ownership = ManagedSpaceMaintenanceOwnership.Unknown;
                UpdateReceipt();
                throw;
            }
            void Applied()
            {
                _journal = journal;
                _beginKnownOld = false;
                _expectedGeneration = next.Generation;
                _expectedSha = SpaceDescriptorCodec.ComputeRawSha256(SpaceRegistryV3Codec.Serialize(envelope));
                _publishedNew |= journal.Checkpoint is ManagedSpaceRelocationCheckpoint.OwnershipTransferred
                    or ManagedSpaceRelocationCheckpoint.Activated or ManagedSpaceRelocationCheckpoint.Finalized;
                _ownership = _publishedNew ? ManagedSpaceMaintenanceOwnership.New : ManagedSpaceMaintenanceOwnership.Old;
                UpdateReceipt();
            }
        }

        private static string HashHeldStream(FileStream stream)
        {
            long position = stream.Position;
            try { stream.Position = 0; return Convert.ToHexString(SHA256.HashData(stream)); }
            finally { stream.Position = position; }
        }

        private async ValueTask<T> Run<T>(Func<T> work, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try { return await Task.Run(work, CancellationToken.None).ConfigureAwait(false); }
            finally { _gate.Release(); }
        }

        private async ValueTask<T> RunIo<T>(Func<Task<T>> work, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try { return await Task.Run(work, CancellationToken.None).ConfigureAwait(false); }
            finally { _gate.Release(); }
        }

        private void UpdateReceipt() => Volatile.Write(ref _receipt, new(MigrationId, _ownership,
            SourceContext, _targetContext, _handedOff, _sourceReleased, _targetFacade?.IsClosed,
            _activated, _maintenanceReleased, _journal?.FenceReleased == true,
            Array.AsReadOnly(_knownPaths.ToArray()), _hostClosed));
    }
}
