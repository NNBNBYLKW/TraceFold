using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

internal sealed partial class SpaceRegistryFile
{
    // These bytes bind a newly created recovery resource to one selection, not
    // to a caller path or a PID. They do not replace either original header.
    internal static byte[] RecoveryLeaseHeader(ManagedRelocationJournal journal,
        ManagedSpaceRecoverySelector selector, Guid recoveryEpoch, Guid recoveryLeaseId)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(selector);
        if (journal.MigrationId != selector.MigrationId
            || journal.MaintenanceEpoch != selector.MaintenanceEpoch
            || recoveryEpoch == Guid.Empty || recoveryLeaseId == Guid.Empty
            || recoveryEpoch == journal.MaintenanceEpoch
            || recoveryLeaseId == journal.MaintenanceLeaseId
            || recoveryLeaseId == journal.SourceWriter.Reference.LeaseId)
            throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.InvalidSelector, "recovery_resource_binding");
        return Encoding.UTF8.GetBytes(string.Join('\n',
            "tracefold-managed-recovery-lease:3", journal.MigrationId.ToString("D"),
            journal.MaintenanceEpoch.ToString("D"), recoveryEpoch.ToString("D"), recoveryLeaseId.ToString("D"),
            journal.NamespaceIdentity.VolumeSerialNumber.ToString("X16", CultureInfo.InvariantCulture),
            journal.NamespaceIdentity.FileId, journal.Source.SpaceId.ToString(),
            journal.SourceWriter.Reference.LeaseId.ToString("D"), journal.SourceLeaseSha256,
            journal.MaintenanceLeaseId.ToString("D"), journal.MaintenanceLeaseSha256,
            selector.RegistryRawSha256, ""));
    }

    internal static ManagedRelocationJournal RequireRecoverySelection(SpaceRegistryV3Document? document,
        RootIdentity namespaceIdentity, string registryRawSha256, ManagedSpaceRecoverySelector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ManagedRelocationJournal journal = document?.Relocations.SingleOrDefault(item => item.MigrationId == selector.MigrationId)
            ?? throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.NotFound, "registered_migration_missing");
        if (journal.MaintenanceEpoch != selector.MaintenanceEpoch
            || registryRawSha256 != selector.RegistryRawSha256)
            throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "selection_changed");
        if (journal.NamespaceIdentity != namespaceIdentity)
            throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.IdentityMismatch, "namespace_identity_changed");
        if (!journal.IsActive || !journal.SourceHostClosed || journal.PublicationUnknown
            || journal.CurrentOwnerWriterReference is not null && !journal.CurrentOwnerHostClosed
            || journal.Recovery?.IoActive == true)
            throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.IoUnknown, "prior_io_close_unconfirmed");
        // A recorded Host-close is required in addition to exclusive file opens.
        // No stale/PID/TTL inference can convert an unconfirmed Host into a grant.
        if (document!.Registry.WriterSessions.Any(writer => writer.Reference != journal.CurrentOwnerWriterReference))
            throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.LiveForeignWriter, "other_session_present");
        return journal;
    }

    private static ManagedSpaceRelocationRecoveryException RecoveryDenied(ManagedSpaceRecoverySelector selector,
        string code, string detail) => new(code, selector, null, retryable: false, blocks: [new(code, detail)]);

    internal sealed partial class Session
    {
        /// <summary>
        /// Provisional resource acquisition only, under this one short registry
        /// session. It neither publishes a recovery epoch nor grants DB/root I/O.
        /// The receiver must retain these exact handles while it publishes and
        /// validates its recovery registration before exposing any use token.
        /// </summary>
        internal RecoveryLeaseSet OpenRecoveryLeases(ManagedSpaceRecoverySelector selector,
            Guid recoveryEpoch, Guid recoveryLeaseId, ICollection<string> knownOwnedPaths)
        {
            ArgumentNullException.ThrowIfNull(knownOwnedPaths);
            ManagedRelocationJournal journal = RequireRecoverySelection(Version3, NamespaceIdentity, RegistryRawSha256, selector);
            byte[] header = RecoveryLeaseHeader(journal, selector, recoveryEpoch, recoveryLeaseId);
            var owned = new List<IDisposable>();
            Exception? primary = null;
            try
            {
                FileStream source = OpenStaleWriterLease(journal.SourceWriter)
                    ?? throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.LiveForeignWriter, "source_lease_held");
                owned.Add(source);
                FileStream maintenance = OpenExistingRecoveryResource(MaintenancePath(journal), selector);
                owned.Add(maintenance);
                RequireHeldRelocationLeases(journal, source, maintenance);
                FileStream? previousRecovery = null;
                if (journal.Recovery is not null)
                {
                    ManagedRelocationRecoveryReference previous = journal.Recovery;
                    if (previous.Epoch == recoveryEpoch || previous.LeaseId == recoveryLeaseId)
                        throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.InvalidSelector, "fresh_recovery_epoch_required");
                    previousRecovery = OpenExistingRecoveryResource(RecoveryPath(previous.LeaseId), selector);
                    owned.Add(previousRecovery);
                    byte[] previousHeader = RecoveryLeaseHeader(journal,
                        new(selector.MigrationId, selector.MaintenanceEpoch, previous.SelectedRegistrySha256),
                        previous.Epoch, previous.LeaseId);
                    RequireHeldStream(previousRecovery, RecoveryPath(previous.LeaseId), previousHeader, previous.HeaderSha256);
                }

                // An exact issued current-owner lease is a third independent
                // resource. Closed-Host metadata alone does not prove it free.
                FileStream? currentOwner = null;
                if (journal.CurrentOwnerWriterReference is not null)
                {
                    WriterSessionRegistration? writer = Document.WriterSessions.SingleOrDefault(item =>
                        item.Reference == journal.CurrentOwnerWriterReference);
                    if (writer is null)
                    {
                        SpaceRootRegistration root = journal.Checkpoint == ManagedSpaceRelocationCheckpoint.Aborted
                            ? journal.Source : journal.Target
                                ?? throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "target_reference_missing");
                        writer = new(journal.CurrentOwnerWriterReference, WriterSessionState.Closing,
                            WriterRegistrationPhase.Registered, 1, 2,
                            [new WriterRootRegistration(root.CanonicalPath, root.Identity, [])]);
                    }
                    if (writer.LeaseHeaderVersion != 2 || writer.Phase != WriterRegistrationPhase.Registered
                        || writer.Roots.Any(root => root.IsProspective))
                        throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "current_owner_protocol_changed");
                    currentOwner = OpenStaleWriterLease(writer)
                        ?? throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.LiveForeignWriter, "current_owner_lease_held");
                    owned.Add(currentOwner);
                }
                string path = Path.Combine(DirectoryPath, "recovery-" + recoveryLeaseId.ToString("N") + ".lease");
                var recovery = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                owned.Add(recovery);
                knownOwnedPaths.Add(path);
                recovery.Write(header);
                recovery.Flush(flushToDisk: true);
                RequireHeldStream(recovery, path, header, SpaceDescriptorCodec.ComputeRawSha256(header));
                IRootIdentityHandle guard = DetachNamespaceGuard();
                owned.Insert(0, guard); // Namespace identity outlives every retained lease file.
                return new RecoveryLeaseSet(journal, selector, recoveryEpoch, recoveryLeaseId, DirectoryPath,
                    source, maintenance, currentOwner, previousRecovery, recovery, guard, header, owned);
            }
            catch (Exception error) { primary = error; }
            var failures = new List<Exception>();
            for (int index = owned.Count - 1; index >= 0; index--)
                try { owned[index].Dispose(); } catch (Exception error) { failures.Add(error); }
            if (failures.Count != 0)
                throw new SpacesFailureAggregateException(new(primary, failures, SpacesFailurePhase.Unknown,
                    "space.recovery.resource_acquisition_cleanup_failed"));
            ExceptionDispatchInfo.Capture(primary!).Throw();
            throw new InvalidOperationException("space.recovery.resource_result_missing");
        }

        private static FileStream OpenExistingRecoveryResource(string path, ManagedSpaceRecoverySelector selector)
        {
            RequireRegularFile(path); // Missing, denied or unknown is never a stale resource.
            try { return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            { throw RecoveryDenied(selector, ManagedSpaceRecoveryErrorCode.LiveForeignWriter, "maintenance_lease_held"); }
        }

        internal void RequireRecoveryLeases(RecoveryLeaseSet held)
        {
            ArgumentNullException.ThrowIfNull(held);
            if (held.IsClosed || held.NamespaceIdentity != NamespaceIdentity
                || !StringComparer.OrdinalIgnoreCase.Equals(held.DirectoryPath, DirectoryPath))
                throw RecoveryDenied(held.Selector, ManagedSpaceRecoveryErrorCode.IdentityMismatch, "held_namespace_changed");
            RequireHeldRelocationLeases(held.Journal, held.Source, held.Maintenance);
            RequireHeldStream(held.Recovery, Path.Combine(DirectoryPath, "recovery-" + held.RecoveryLeaseId.ToString("N") + ".lease"),
                held.Header, SpaceDescriptorCodec.ComputeRawSha256(held.Header));
            if (held.CurrentOwner is not null)
            {
                // The original exact current-owner header was checked on open;
                // keep it held even when its business session was already ended.
                RequireHeldStream(held.CurrentOwner, LeasePath(held.Journal.CurrentOwnerWriterReference!.LeaseId),
                    held.CurrentOwnerHeader!, SpaceDescriptorCodec.ComputeRawSha256(held.CurrentOwnerHeader!));
            }
        }

        private string RecoveryPath(Guid leaseId) => Path.Combine(DirectoryPath, "recovery-" + leaseId.ToString("N") + ".lease");

        internal void CommitRecoveryRegistration(RecoveryLeaseSet held, ICollection<string> knownOwnedPaths)
        {
            ManagedRelocationJournal before = RequireRecoverySelection(Version3, NamespaceIdentity, RegistryRawSha256, held.Selector);
            RequireRecoveryLeases(held);
            if (before.Recovery is not null && held.PreviousRecovery is null)
                throw RecoveryDenied(held.Selector, ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "previous_recovery_resource_required");
            var reference = new ManagedRelocationRecoveryReference(held.RecoveryEpoch, held.RecoveryLeaseId,
                held.Selector.RegistryRawSha256, SpaceDescriptorCodec.ComputeRawSha256(held.Header),
                ioActive: true, artifactPath: before.Recovery?.ArtifactPath, artifactIdentity: before.Recovery?.ArtifactIdentity);
            ManagedRelocationJournal after = before.WithRecovery(reference);
            var next = new SpaceRegistryV3Document(Document.WithWriterSessions(Document.WriterSessions),
                Version3!.Relocations.Select(item => item.MigrationId == before.MigrationId ? after : item), Version3.RetiredRoots);
            PublishCore(next.Registry, SpaceRegistryV3Codec.Serialize(next), knownOwnedPaths);
        }

        internal void RequireRegisteredRecovery(RecoveryLeaseSet held)
        {
            RequireRecoveryLeases(held);
            ManagedRelocationJournal? journal = Version3?.ActiveRelocation;
            ManagedRelocationRecoveryReference? recovery = journal?.Recovery;
            if (journal?.MigrationId != held.Selector.MigrationId || recovery is null
                || recovery.Epoch != held.RecoveryEpoch || recovery.LeaseId != held.RecoveryLeaseId
                || recovery.SelectedRegistrySha256 != held.Selector.RegistryRawSha256
                || recovery.HeaderSha256 != SpaceDescriptorCodec.ComputeRawSha256(held.Header) || recovery.Released || !recovery.IoActive)
                throw RecoveryDenied(held.Selector, ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "registered_recovery_changed");
        }

        internal void CommitRecoveryState(RecoveryLeaseSet held, ManagedRelocationJournal after,
            ICollection<string> knownOwnedPaths)
        {
            RequireRegisteredRecovery(held);
            ManagedRelocationJournal before = Version3!.ActiveRelocation!;
            if (after.Recovery is null || after.Recovery.Epoch != held.RecoveryEpoch
                || after.Recovery.LeaseId != held.RecoveryLeaseId
                || after.Recovery.SelectedRegistrySha256 != before.Recovery!.SelectedRegistrySha256
                || after.Recovery.HeaderSha256 != before.Recovery.HeaderSha256
                || before.Recovery.ArtifactIdentity is not null && (after.Recovery.ArtifactIdentity != before.Recovery.ArtifactIdentity
                    || after.Recovery.ArtifactPath != before.Recovery.ArtifactPath)
                || !SpaceRegistryV3Codec.SerializeJournal(before.WithRecovery(null), Document.UserScope).AsSpan()
                    .SequenceEqual(SpaceRegistryV3Codec.SerializeJournal(after.WithRecovery(null), Document.UserScope)))
                throw RecoveryDenied(held.Selector, ManagedSpaceRecoveryErrorCode.EvidenceMismatch, "recovery_state_transition_changed_journal");
            var next = new SpaceRegistryV3Document(Document.WithWriterSessions(Document.WriterSessions),
                Version3.Relocations.Select(item => item.MigrationId == before.MigrationId ? after : item), Version3.RetiredRoots);
            PublishCore(next.Registry, SpaceRegistryV3Codec.Serialize(next), knownOwnedPaths);
        }

        internal void ReleaseRecoveryResources(RecoveryLeaseSet held, bool releaseMigrationFence,
            Action closeOwnedResources, ICollection<string> knownOwnedPaths)
        {
            RequireRegisteredRecovery(held);
            ManagedRelocationJournal before = Version3!.ActiveRelocation!;
            ManagedRelocationJournal after = before.WithRecovery(before.Recovery!.WithReleased());
            if (releaseMigrationFence) after = after.WithFenceReleased();
            var next = new SpaceRegistryV3Document(Document.WithWriterSessions(Document.WriterSessions),
                Version3.Relocations.Select(item => item.MigrationId == before.MigrationId ? after : item), Version3.RetiredRoots);
            // Only fully joined caller-owned work may reach this synchronous
            // close/publication boundary. Do not remove the fence on unknown close.
            closeOwnedResources();
            held.Dispose();
            if (!held.IsClosed) throw RecoveryDenied(held.Selector, ManagedSpaceRecoveryErrorCode.IoUnknown, "recovery_close_unconfirmed");
            PublishCore(next.Registry, SpaceRegistryV3Codec.Serialize(next), knownOwnedPaths);
        }
    }

    /// <summary>
    /// Internal, non-authorizing retained resources. It has no root/context/use
    /// accessors and cannot be constructed from public selector or receipt data.
    /// Failed/unpublished recovery preserves all physical files; Dispose only
    /// releases these exact resources and does not remove ownership or sessions.
    /// </summary>
    internal sealed class RecoveryLeaseSet : IDisposable
    {
        private readonly List<IDisposable> _owned;
        internal RecoveryLeaseSet(ManagedRelocationJournal journal, ManagedSpaceRecoverySelector selector,
            Guid recoveryEpoch, Guid recoveryLeaseId, string directoryPath, FileStream source, FileStream maintenance,
            FileStream? currentOwner, FileStream? previousRecovery, FileStream recovery, IRootIdentityHandle namespaceGuard, byte[] header,
            List<IDisposable> owned)
        {
            Journal = journal; Selector = selector; RecoveryEpoch = recoveryEpoch; RecoveryLeaseId = recoveryLeaseId;
            DirectoryPath = directoryPath; Source = source; Maintenance = maintenance; CurrentOwner = currentOwner;
            Recovery = recovery; NamespaceSnapshot = namespaceGuard.Snapshot;
            NamespaceIdentity = NamespaceSnapshot.Identity; Header = header; _owned = owned;
            PreviousRecovery = previousRecovery;
            if (currentOwner is not null)
            {
                long position = currentOwner.Position;
                try { currentOwner.Position = 0; CurrentOwnerHeader = ReadStream(currentOwner, 4096); }
                finally { currentOwner.Position = position; }
            }
        }
        internal ManagedRelocationJournal Journal { get; }
        internal ManagedSpaceRecoverySelector Selector { get; }
        internal Guid RecoveryEpoch { get; }
        internal Guid RecoveryLeaseId { get; }
        internal string DirectoryPath { get; }
        internal RootIdentity NamespaceIdentity { get; }
        internal RootIdentitySnapshot NamespaceSnapshot { get; }
        internal FileStream Source { get; }
        internal FileStream Maintenance { get; }
        internal FileStream? CurrentOwner { get; }
        internal FileStream? PreviousRecovery { get; }
        internal FileStream Recovery { get; }
        internal byte[] Header { get; }
        internal byte[]? CurrentOwnerHeader { get; }
        internal bool IsClosed { get; private set; }

        public void Dispose()
        {
            if (IsClosed) return;
            var failures = new List<Exception>();
            for (int index = _owned.Count - 1; index >= 0; index--)
                try { _owned[index].Dispose(); _owned.RemoveAt(index); }
                catch (Exception error) { failures.Add(error); }
            IsClosed = _owned.Count == 0;
            if (failures.Count != 0)
                throw new SpacesFailureAggregateException(new(null, failures, SpacesFailurePhase.Unknown,
                    "space.recovery.resource_release_unconfirmed"));
        }
    }
}
