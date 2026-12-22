using System.Collections.ObjectModel;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

// Input-envelope references precede publication of the reviewed checkpoint. The live owner
// must bind its returned review to the subsequently read current envelope's generation/raw SHA;
// embedding a hash of the enclosing JSON in that JSON would be circular and is not attempted.
internal sealed record ManagedRelocationEvidence(
    string? InventorySha256 = null,
    string? SourceDatabaseSha256 = null, long? SourceDatabaseLength = null,
    string? TargetDatabaseSha256 = null, long? TargetDatabaseLength = null,
    long? ReviewInputRegistryGeneration = null, string? ReviewInputRegistrySha256 = null,
    string? ReviewSha256 = null, string? SourceSnapshotRelativePath = null,
    IReadOnlyList<string>? AppliedMigrations = null,
    string? SourceMainSha256 = null, long? SourceMainLength = null,
    IReadOnlyList<ManagedRelocationTargetArtifact>? RetainedTargetArtifacts = null)
{
    internal ManagedRelocationEvidence BindObservedMigrations(IEnumerable<string> observed)
    {
        ArgumentNullException.ThrowIfNull(observed);
        string[] values = observed.ToArray();
        if (values.Length is 0 or > 256 || values.Any(string.IsNullOrWhiteSpace)
            || values.Distinct(StringComparer.Ordinal).Count() != values.Length
            || AppliedMigrations is { Count: > 0 } && !AppliedMigrations.SequenceEqual(values, StringComparer.Ordinal))
            throw new InvalidDataException(ManagedSpaceRecoveryErrorCode.EvidenceMismatch);
        return this with { AppliedMigrations = Array.AsReadOnly(values) };
    }
}

internal sealed record ManagedRelocationTargetArtifact
{
    public ManagedRelocationTargetArtifact(string relativePath, long length, string sha256)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        string[] parts = relativePath.Split('/');
        int prefixLength = ".relocation-".Length;
        if (parts.Length != 2 || parts[0] != SpaceDescriptorContract.DatabaseDirectory
            || !parts[1].StartsWith(".relocation-", StringComparison.Ordinal)
            || !parts[1].EndsWith(".partial.backup", StringComparison.Ordinal)
            || parts[1].Length != prefixLength + 32 + 1 + 32 + 15
            || !Guid.TryParseExact(parts[1].AsSpan(prefixLength, 32), "N", out Guid migration) || migration == Guid.Empty
            || parts[1][prefixLength + 32] != '.'
            || !Guid.TryParseExact(parts[1].AsSpan(prefixLength + 33, 32), "N", out Guid epoch) || epoch == Guid.Empty)
            throw new ArgumentException("migration.retained_target_artifact_path");
        RelativePath = relativePath; Length = length; Sha256 = ManagedRelocationJournal.Hash(sha256);
    }
    public string RelativePath { get; }
    public long Length { get; }
    public string Sha256 { get; }
}

// Only namespace-owned references. A decoded value is never a retained handle
// or a capability. IoActive surviving a crash deliberately blocks reacquisition.
internal sealed record ManagedRelocationRecoveryReference
{
    public ManagedRelocationRecoveryReference(Guid epoch, Guid leaseId, string selectedRegistrySha256,
        string headerSha256, bool ioActive = false, bool released = false,
        string? artifactPath = null, RootIdentity? artifactIdentity = null)
    {
        if (epoch == Guid.Empty || leaseId == Guid.Empty || released && ioActive
            || (artifactPath is null) != (artifactIdentity is null)
            || artifactPath is not null && (!Path.IsPathFullyQualified(artifactPath)
                || Path.GetFileName(Path.TrimEndingDirectorySeparator(artifactPath)) is not string leaf
                || !leaf.StartsWith("recovery-", StringComparison.Ordinal)
                || !Guid.TryParseExact(leaf[9..], "N", out Guid artifactEpoch) || artifactEpoch == Guid.Empty))
            throw new ArgumentException("migration.recovery_reference_binding");
        Epoch = epoch; LeaseId = leaseId;
        SelectedRegistrySha256 = ManagedRelocationJournal.Hash(selectedRegistrySha256);
        HeaderSha256 = ManagedRelocationJournal.Hash(headerSha256);
        IoActive = ioActive; Released = released;
        ArtifactPath = artifactPath; ArtifactIdentity = artifactIdentity;
    }
    public Guid Epoch { get; }
    public Guid LeaseId { get; }
    public string SelectedRegistrySha256 { get; }
    public string HeaderSha256 { get; }
    public bool IoActive { get; }
    public bool Released { get; }
    public string? ArtifactPath { get; }
    public RootIdentity? ArtifactIdentity { get; }
    public ManagedRelocationRecoveryReference WithIo(bool active) => new(Epoch, LeaseId,
        SelectedRegistrySha256, HeaderSha256, active, Released, ArtifactPath, ArtifactIdentity);
    public ManagedRelocationRecoveryReference WithArtifact(string path, RootIdentity identity) => new(Epoch, LeaseId,
        SelectedRegistrySha256, HeaderSha256, IoActive, Released, path, identity);
    public ManagedRelocationRecoveryReference WithReleased() => new(Epoch, LeaseId,
        SelectedRegistrySha256, HeaderSha256, released: true, artifactPath: ArtifactPath, artifactIdentity: ArtifactIdentity);
}

/// <summary>Registry/journal references only. No descriptor copy, filesystem probing or writer grant.</summary>
internal sealed class ManagedRelocationJournal
{
    public ManagedRelocationJournal(Guid migrationId, Guid maintenanceEpoch, Guid maintenanceLeaseId,
        RootIdentity namespaceIdentity, SpaceRootRegistration source, WriterSessionRegistration sourceWriter,
        string sourceLeaseSha256, string maintenanceLeaseSha256, string targetParentPath,
        RootIdentity targetParentIdentity, IEnumerable<string> targetSuffix, long baseGeneration,
        string baseRegistrySha256, ManagedSpaceRelocationCheckpoint checkpoint,
        SpaceRootRegistration? target = null, ManagedRelocationEvidence? evidence = null,
        bool publicationUnknown = false, bool sourceHostClosed = false, bool fenceReleased = false,
        WriterSessionReference? currentOwnerWriterReference = null, bool currentOwnerHostClosed = false,
        ManagedRelocationRecoveryReference? recovery = null)
    {
        ArgumentNullException.ThrowIfNull(namespaceIdentity);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sourceWriter);
        ArgumentNullException.ThrowIfNull(targetParentIdentity);
        ArgumentNullException.ThrowIfNull(targetSuffix);
        ArgumentOutOfRangeException.ThrowIfNegative(baseGeneration);
        string[] suffix = targetSuffix.ToArray();
        if (migrationId == Guid.Empty || maintenanceEpoch == Guid.Empty || maintenanceLeaseId == Guid.Empty
            || !Enum.IsDefined(checkpoint) || string.IsNullOrWhiteSpace(targetParentPath)
            || !Path.IsPathFullyQualified(targetParentPath)
            || suffix.Length is 0 or > 128
            || sourceWriter.Reference.Kind != WriterOwnerKind.Managed
            || sourceWriter.Reference.ManagedSpaceId != source.SpaceId
            || sourceWriter.LeaseHeaderVersion != 2 || sourceWriter.Phase != WriterRegistrationPhase.Registered
            || sourceWriter.State != WriterSessionState.Closing || sourceWriter.Roots.Any(root => root.IsProspective)
            || sourceWriter.Roots[0].AnchorIdentity != source.Identity
            || !StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(sourceWriter.Roots[0].AnchorPath),
                Path.TrimEndingDirectorySeparator(source.CanonicalPath))
            || sourceWriter.Reference.LeaseId == maintenanceLeaseId
            || publicationUnknown && checkpoint is (ManagedSpaceRelocationCheckpoint.Finalized or ManagedSpaceRelocationCheckpoint.Aborted)
            || fenceReleased && checkpoint is not (ManagedSpaceRelocationCheckpoint.Finalized or ManagedSpaceRelocationCheckpoint.Aborted)
            || !sourceHostClosed && checkpoint is not (ManagedSpaceRelocationCheckpoint.SourceReserved or ManagedSpaceRelocationCheckpoint.SourceDrained))
            throw new ArgumentException("migration.registry_journal_binding");
        if (currentOwnerWriterReference is not null && (currentOwnerWriterReference.Kind != WriterOwnerKind.Managed
            || currentOwnerWriterReference.ManagedSpaceId != source.SpaceId
            || currentOwnerWriterReference.LeaseId == sourceWriter.Reference.LeaseId
            || currentOwnerWriterReference.LeaseId == maintenanceLeaseId
            || (int)checkpoint < (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred)
            || currentOwnerHostClosed && currentOwnerWriterReference is null)
            throw new ArgumentException("migration.current_owner_writer_binding");
        if (recovery is not null && (!sourceHostClosed || recovery.Epoch == maintenanceEpoch
            || recovery.LeaseId == maintenanceLeaseId || recovery.LeaseId == sourceWriter.Reference.LeaseId
            || fenceReleased && !recovery.Released))
            throw new ArgumentException("migration.recovery_reference_binding");

        // Reuse the existing one component contract. This deliberately unverified metadata
        // snapshot proves neither ancestry nor an exclusive creation/maintenance capability.
        _ = WriterRootReservation.Prospective(
            new RootIdentitySnapshot(targetParentIdentity, targetParentPath, [], false), suffix);

        string targetPath = Path.GetFullPath(Path.Combine(new[] { targetParentPath }.Concat(suffix).ToArray()));
        if (target is not null && (target.SpaceId != source.SpaceId || target.Identity == source.Identity
            || !StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(target.CanonicalPath),
                Path.TrimEndingDirectorySeparator(targetPath))))
            throw new ArgumentException("migration.registry_target_binding");
        if (checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
            && ((int)checkpoint >= (int)ManagedSpaceRelocationCheckpoint.TargetCreated && target is null
                || (int)checkpoint < (int)ManagedSpaceRelocationCheckpoint.TargetCreated && target is not null))
            throw new ArgumentException("migration.registry_target_phase");

        evidence ??= new();
        if (evidence.AppliedMigrations is not null)
            evidence = evidence with { AppliedMigrations = Array.AsReadOnly(evidence.AppliedMigrations.ToArray()) };
        if (evidence.RetainedTargetArtifacts is not null)
        {
            var artifacts = evidence.RetainedTargetArtifacts.ToArray();
            if (artifacts.Length > 0 && (target is null || recovery is null)
                || artifacts.Length > 128 || artifacts.Any(item => item is null
                    || !item.RelativePath.StartsWith(SpaceDescriptorContract.DatabaseDirectory + "/.relocation-"
                        + migrationId.ToString("N") + ".", StringComparison.Ordinal))
                || artifacts.Select(item => item.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != artifacts.Length)
                throw new ArgumentException("migration.retained_target_artifact_binding");
            evidence = evidence with { RetainedTargetArtifacts = Array.AsReadOnly(artifacts) };
        }
        if (evidence.SourceSnapshotRelativePath is not null && evidence.SourceSnapshotRelativePath != SnapshotName(migrationId))
            throw new ArgumentException("migration.snapshot_relative_path");
        ValidateEvidence(evidence, checkpoint);
        MigrationId = migrationId;
        MaintenanceEpoch = maintenanceEpoch;
        MaintenanceLeaseId = maintenanceLeaseId;
        NamespaceIdentity = namespaceIdentity;
        Source = source;
        SourceWriter = sourceWriter;
        SourceLeaseSha256 = Hash(sourceLeaseSha256);
        MaintenanceLeaseSha256 = Hash(maintenanceLeaseSha256);
        TargetParentPath = Path.GetFullPath(targetParentPath);
        TargetParentIdentity = targetParentIdentity;
        TargetSuffix = Array.AsReadOnly(suffix);
        BaseGeneration = baseGeneration;
        BaseRegistrySha256 = Hash(baseRegistrySha256);
        Checkpoint = checkpoint;
        Target = target;
        Evidence = evidence;
        PublicationUnknown = publicationUnknown;
        SourceHostClosed = sourceHostClosed;
        FenceReleased = fenceReleased;
        CurrentOwnerWriterReference = currentOwnerWriterReference;
        CurrentOwnerHostClosed = currentOwnerHostClosed;
        Recovery = recovery;
    }

    public Guid MigrationId { get; }
    public ManagedSpaceMaintenancePurpose Purpose => ManagedSpaceMaintenancePurpose.Relocate;
    public Guid MaintenanceEpoch { get; }
    public Guid MaintenanceLeaseId { get; }
    public RootIdentity NamespaceIdentity { get; }
    public SpaceRootRegistration Source { get; }
    public WriterSessionRegistration SourceWriter { get; }
    public string SourceLeaseSha256 { get; }
    public string MaintenanceLeaseSha256 { get; }
    public string TargetParentPath { get; }
    public RootIdentity TargetParentIdentity { get; }
    public ReadOnlyCollection<string> TargetSuffix { get; }
    public long BaseGeneration { get; }
    public string BaseRegistrySha256 { get; }
    public ManagedSpaceRelocationCheckpoint Checkpoint { get; }
    public SpaceRootRegistration? Target { get; }
    public ManagedRelocationEvidence Evidence { get; }
    public bool PublicationUnknown { get; }
    public bool SourceHostClosed { get; }
    public bool FenceReleased { get; }
    public WriterSessionReference? CurrentOwnerWriterReference { get; }
    public bool CurrentOwnerHostClosed { get; }
    public ManagedRelocationRecoveryReference? Recovery { get; }
    public bool IsActive => !FenceReleased;
    public static string SnapshotName(Guid migrationId) => ".relocation-" + migrationId.ToString("N") + ".snapshot.db";

    // Pure transition validation. The native/registry owner must additionally prove its live cap.
    public ManagedRelocationJournal Advance(ManagedSpaceRelocationCheckpoint next, SpaceRootRegistration? target = null,
        ManagedRelocationEvidence? evidence = null)
    {
        if (PublicationUnknown || next == ManagedSpaceRelocationCheckpoint.Aborted
            || Checkpoint is ManagedSpaceRelocationCheckpoint.Aborted or ManagedSpaceRelocationCheckpoint.Finalized
            || (int)next != checked((int)Checkpoint + 1))
            throw new InvalidOperationException("migration.checkpoint_transition_blocked");
        return new(MigrationId, MaintenanceEpoch, MaintenanceLeaseId, NamespaceIdentity, Source, SourceWriter,
            SourceLeaseSha256, MaintenanceLeaseSha256, TargetParentPath, TargetParentIdentity, TargetSuffix,
            BaseGeneration, BaseRegistrySha256, next, target ?? Target, evidence ?? Evidence,
            sourceHostClosed: SourceHostClosed, currentOwnerWriterReference: CurrentOwnerWriterReference,
            currentOwnerHostClosed: CurrentOwnerHostClosed, recovery: Recovery);
    }

    public ManagedRelocationJournal WithSourceHostClosed()
    {
        if (Checkpoint != ManagedSpaceRelocationCheckpoint.SourceDrained || PublicationUnknown)
            throw new InvalidOperationException("migration.host_close_requires_handoff");
        return new(MigrationId, MaintenanceEpoch, MaintenanceLeaseId, NamespaceIdentity, Source, SourceWriter,
            SourceLeaseSha256, MaintenanceLeaseSha256, TargetParentPath, TargetParentIdentity, TargetSuffix,
            BaseGeneration, BaseRegistrySha256, Checkpoint, Target, Evidence, sourceHostClosed: true,
            currentOwnerWriterReference: CurrentOwnerWriterReference, currentOwnerHostClosed: CurrentOwnerHostClosed,
            recovery: Recovery);
    }

    public ManagedRelocationJournal WithEvidence(ManagedRelocationEvidence evidence) => new(MigrationId,
        MaintenanceEpoch, MaintenanceLeaseId, NamespaceIdentity, Source, SourceWriter, SourceLeaseSha256,
        MaintenanceLeaseSha256, TargetParentPath, TargetParentIdentity, TargetSuffix, BaseGeneration,
        BaseRegistrySha256, Checkpoint, Target, evidence, PublicationUnknown, SourceHostClosed, FenceReleased,
        CurrentOwnerWriterReference, CurrentOwnerHostClosed, Recovery);

    public ManagedRelocationJournal WithRecovery(ManagedRelocationRecoveryReference? recovery) => new(MigrationId,
        MaintenanceEpoch, MaintenanceLeaseId, NamespaceIdentity, Source, SourceWriter, SourceLeaseSha256,
        MaintenanceLeaseSha256, TargetParentPath, TargetParentIdentity, TargetSuffix, BaseGeneration,
        BaseRegistrySha256, Checkpoint, Target, Evidence, PublicationUnknown, SourceHostClosed, FenceReleased,
        CurrentOwnerWriterReference, CurrentOwnerHostClosed, recovery);

    public ManagedRelocationJournal WithFenceReleased()
    {
        if (PublicationUnknown || Checkpoint is not (ManagedSpaceRelocationCheckpoint.Finalized or ManagedSpaceRelocationCheckpoint.Aborted))
            throw new InvalidOperationException("migration.fence_release_requires_terminal_checkpoint");
        return new(MigrationId, MaintenanceEpoch, MaintenanceLeaseId, NamespaceIdentity, Source, SourceWriter,
            SourceLeaseSha256, MaintenanceLeaseSha256, TargetParentPath, TargetParentIdentity, TargetSuffix,
            BaseGeneration, BaseRegistrySha256, Checkpoint, Target, Evidence, sourceHostClosed: SourceHostClosed, fenceReleased: true,
            currentOwnerWriterReference: CurrentOwnerWriterReference, currentOwnerHostClosed: CurrentOwnerHostClosed,
            recovery: Recovery);
    }

    public ManagedRelocationJournal WithCurrentOwnerWriter(WriterSessionReference reference)
    {
        if (PublicationUnknown || (int)Checkpoint < (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred
            || CurrentOwnerWriterReference is not null && !CurrentOwnerHostClosed)
            throw new InvalidOperationException("migration.current_owner_writer_already_issued");
        return new(MigrationId, MaintenanceEpoch, MaintenanceLeaseId, NamespaceIdentity, Source, SourceWriter,
            SourceLeaseSha256, MaintenanceLeaseSha256, TargetParentPath, TargetParentIdentity, TargetSuffix,
            BaseGeneration, BaseRegistrySha256, Checkpoint, Target, Evidence, sourceHostClosed: SourceHostClosed,
            currentOwnerWriterReference: reference, recovery: Recovery);
    }

    public ManagedRelocationJournal WithCurrentOwnerHostClosed()
    {
        if (CurrentOwnerWriterReference is null || PublicationUnknown)
            throw new InvalidOperationException("migration.current_owner_writer_not_issued");
        return new(MigrationId, MaintenanceEpoch, MaintenanceLeaseId, NamespaceIdentity, Source, SourceWriter,
            SourceLeaseSha256, MaintenanceLeaseSha256, TargetParentPath, TargetParentIdentity, TargetSuffix,
            BaseGeneration, BaseRegistrySha256, Checkpoint, Target, Evidence, sourceHostClosed: SourceHostClosed,
            currentOwnerWriterReference: CurrentOwnerWriterReference, currentOwnerHostClosed: true, recovery: Recovery);
    }

    public ManagedRelocationJournal AbortKnownOld()
    {
        if (PublicationUnknown || !SourceHostClosed || Checkpoint is ManagedSpaceRelocationCheckpoint.Aborted or ManagedSpaceRelocationCheckpoint.Finalized
            || (int)Checkpoint >= (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred)
            throw new InvalidOperationException("migration.abort_requires_known_old");
        return new(MigrationId, MaintenanceEpoch, MaintenanceLeaseId, NamespaceIdentity, Source, SourceWriter,
            SourceLeaseSha256, MaintenanceLeaseSha256, TargetParentPath, TargetParentIdentity, TargetSuffix,
            BaseGeneration, BaseRegistrySha256, ManagedSpaceRelocationCheckpoint.Aborted, Target, Evidence,
            sourceHostClosed: true, recovery: Recovery);
    }

    private static void ValidateEvidence(ManagedRelocationEvidence evidence, ManagedSpaceRelocationCheckpoint checkpoint)
    {
        foreach (string? value in new[] { evidence.InventorySha256, evidence.SourceDatabaseSha256,
                     evidence.TargetDatabaseSha256, evidence.ReviewInputRegistrySha256, evidence.ReviewSha256, evidence.SourceMainSha256 })
            if (value is not null) _ = Hash(value);
        bool staged = checkpoint != ManagedSpaceRelocationCheckpoint.Aborted;
        if (evidence.SourceDatabaseLength < 0 || evidence.TargetDatabaseLength < 0 || evidence.ReviewInputRegistryGeneration < 0
            || evidence.SourceMainLength < 0 || (evidence.SourceMainLength is null) != (evidence.SourceMainSha256 is null)
            || evidence.AppliedMigrations is not null && (evidence.AppliedMigrations.Count > 256
                || evidence.AppliedMigrations.Any(string.IsNullOrWhiteSpace)
                || evidence.AppliedMigrations.Distinct(StringComparer.Ordinal).Count() != evidence.AppliedMigrations.Count)
            || (staged && (int)checkpoint >= (int)ManagedSpaceRelocationCheckpoint.SnapshotFixed
                && (evidence.InventorySha256 is null || evidence.SourceDatabaseSha256 is null || evidence.SourceDatabaseLength is null
                    || evidence.SourceSnapshotRelativePath is null || evidence.SourceMainSha256 is null))
            || (staged && (int)checkpoint >= (int)ManagedSpaceRelocationCheckpoint.TargetVerified
                && (evidence.TargetDatabaseSha256 is null || evidence.TargetDatabaseLength is null || evidence.AppliedMigrations is null))
            || (staged && (int)checkpoint >= (int)ManagedSpaceRelocationCheckpoint.Reviewed
                && (evidence.ReviewInputRegistryGeneration is null || evidence.ReviewInputRegistrySha256 is null || evidence.ReviewSha256 is null)))
            throw new ArgumentException("migration.registry_evidence_phase");
    }

    internal static string Hash(string value)
    {
        if (value is null || value.Length != 64 || !value.All(Uri.IsHexDigit))
            throw new ArgumentException("migration.sha256_required");
        return value.ToUpperInvariant();
    }

}

/// <summary>
/// Version-3 wire envelope. Registry is a common metadata projection, serialized once at the
/// top level; its version-2 DTO does not imply a second persisted registry or descriptor.
/// </summary>
internal sealed class SpaceRegistryV3Document
{
    public const int SchemaVersion = 3;
    public const int WriterProtocolVersion = 3;

    public SpaceRegistryV3Document(SpaceRegistryDocument registry, IEnumerable<ManagedRelocationJournal> relocations,
        IEnumerable<SpaceRootRegistration> retiredRoots)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(relocations);
        ArgumentNullException.ThrowIfNull(retiredRoots);
        ManagedRelocationJournal[] journals = relocations.ToArray();
        SpaceRootRegistration[] retired = retiredRoots.ToArray();
        if (journals.Length > 128 || retired.Length > 1024 || journals.Any(item => item is null)
            || retired.Any(item => item is null) || journals.Select(item => item.MigrationId).Distinct().Count() != journals.Length
            || retired.Select(item => item.Identity).Distinct().Count() != retired.Length
            || retired.Any(item => registry.Ownerships.Any(owner => owner.Identity == item.Identity)))
            throw new ArgumentException("migration.registry_v3_shape");
        ManagedRelocationJournal[] active = journals.Where(item => item.IsActive).ToArray();
        if (active.Length > 1) throw new ArgumentException("migration.namespace_maintenance_busy");
        foreach (ManagedRelocationJournal journal in journals)
        {
            if (registry.Generation <= journal.BaseGeneration)
                throw new ArgumentException("migration.registry_generation");
            if (journal.Evidence.ReviewInputRegistryGeneration >= registry.Generation)
                throw new ArgumentException("migration.registry_review_generation");
            if (journal.Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
                && (int)journal.Checkpoint >= (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred
                && !retired.Contains(journal.Source))
                throw new ArgumentException("migration.retired_source_required");
            if (journal.Checkpoint == ManagedSpaceRelocationCheckpoint.Aborted && journal.Target is not null
                && !retired.Contains(journal.Target))
                throw new ArgumentException("migration.aborted_target_protection_required");
        }
        if (active.Length == 1)
        {
            ManagedRelocationJournal journal = active[0];
            SpaceRootRegistration owner = journal.Checkpoint != ManagedSpaceRelocationCheckpoint.Aborted
                && (int)journal.Checkpoint >= (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred
                ? journal.Target! : journal.Source;
            if (!registry.Ownerships.Contains(owner) || registry.CatalogState != WriterCatalogState.Initialized)
                throw new ArgumentException("migration.current_ownership_mismatch");
            if (journal.Checkpoint == ManagedSpaceRelocationCheckpoint.SourceReserved)
            {
                if (registry.WriterSessions.Count != 1 || registry.WriterSessions[0].Reference != journal.SourceWriter.Reference
                    || registry.WriterSessions[0].State != WriterSessionState.Closing
                    || registry.WriterSessions[0].Revision != journal.SourceWriter.Revision
                    || !SameWriter(registry.WriterSessions[0], journal.SourceWriter))
                    throw new ArgumentException("migration.source_session_handoff");
            }
            else if ((int)journal.Checkpoint < (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred
                && registry.WriterSessions.Count != 0)
                throw new ArgumentException("migration.source_not_drained");
            else if ((int)journal.Checkpoint >= (int)ManagedSpaceRelocationCheckpoint.OwnershipTransferred
                && (registry.WriterSessions.Count > 1 || registry.WriterSessions.Any(session =>
                    session.Reference.Kind != WriterOwnerKind.Managed || session.Reference.ManagedSpaceId != owner.SpaceId
                    || session.Roots[0].AnchorIdentity != owner.Identity
                    || session.Reference != journal.CurrentOwnerWriterReference)))
                throw new ArgumentException("migration.target_writer_mismatch");
        }
        Registry = registry;
        Relocations = Array.AsReadOnly(journals);
        RetiredRoots = Array.AsReadOnly(retired);
    }

    public SpaceRegistryDocument Registry { get; }
    public ReadOnlyCollection<ManagedRelocationJournal> Relocations { get; }
    public ReadOnlyCollection<SpaceRootRegistration> RetiredRoots { get; }
    public ManagedRelocationJournal? ActiveRelocation => Relocations.SingleOrDefault(item => item.IsActive);

    internal static bool SameWriter(WriterSessionRegistration first, WriterSessionRegistration second)
    {
        if (first.Reference != second.Reference || first.State != second.State || first.Phase != second.Phase
            || first.Revision != second.Revision || first.LeaseHeaderVersion != second.LeaseHeaderVersion
            || first.Roots.Count != second.Roots.Count) return false;
        return first.Roots.Zip(second.Roots).All(pair => pair.First.AnchorPath == pair.Second.AnchorPath
            && pair.First.AnchorIdentity == pair.Second.AnchorIdentity && pair.First.Purpose == pair.Second.Purpose
            && pair.First.OperationId == pair.Second.OperationId && pair.First.OriginParentPath == pair.Second.OriginParentPath
            && pair.First.OriginParentIdentity == pair.Second.OriginParentIdentity
            && pair.First.UnresolvedComponents.SequenceEqual(pair.Second.UnresolvedComponents, StringComparer.Ordinal));
    }
}
