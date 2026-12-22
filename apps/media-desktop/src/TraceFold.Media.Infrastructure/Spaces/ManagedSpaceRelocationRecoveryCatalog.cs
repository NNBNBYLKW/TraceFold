using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>Explicit current-namespace discovery only. Construction has no filesystem/SID/native work.</summary>
public sealed class ManagedSpaceRelocationRecoveryCatalog : IManagedSpaceRelocationRecoveryCatalog
{
    private readonly JsonRootClaimCoordinator _coordinator;
    public ManagedSpaceRelocationRecoveryCatalog(JsonRootClaimCoordinator coordinator)
        => _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

    public ValueTask<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>> ListAsync(CancellationToken cancellationToken)
        => _coordinator.ListRelocationRecoveryAsync(cancellationToken);
}

public sealed partial class JsonRootClaimCoordinator
{
    internal async ValueTask<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>> ListRelocationRecoveryAsync(CancellationToken token)
        => await Task.Run<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>(() =>
        {
            token.ThrowIfCancellationRequested();
            var result = new List<ManagedSpaceRelocationRecoverySummary>();
            var guards = new List<IRootIdentityHandle>();
            Exception? primary = null;
            try
            {
                SpaceRegistryV3Document? document;
                RootIdentity namespaceIdentity;
                string registrySha;
                using (SpaceRegistryFile.Session locked =
                    _registry.OpenAdmissionSession(token))
                {
                    document = locked.Version3;
                    if (document is null) { token.ThrowIfCancellationRequested(); return Array.Empty<ManagedSpaceRelocationRecoverySummary>(); }
                    namespaceIdentity = locked.NamespaceIdentity;
                    registrySha = locked.RegistryRawSha256;
                    guards.Add(locked.DetachNamespaceGuard());
                }
                // Native root observations are outside the short registry lock. Selection
                // remains bound to this one immutable registry snapshot and is not a grant.
                foreach (ManagedRelocationJournal journal in document.Relocations.Where(item => item.IsActive))
                {
                    token.ThrowIfCancellationRequested();
                    var blocks = new List<ManagedSpaceRecoveryBlock>();
                    if (journal.NamespaceIdentity != namespaceIdentity)
                        blocks.Add(new(ManagedSpaceRecoveryErrorCode.IdentityMismatch, "namespace_identity_changed"));
                    SpaceContext? source = Observe(journal.Source, "source", blocks);
                    SpaceContext? target = journal.Target is null ? null : Observe(journal.Target, "target", blocks);
                    SpaceRootRegistration? owner = document.Registry.Ownerships.SingleOrDefault(item => item.SpaceId == journal.Source.SpaceId);
                    ManagedSpaceMaintenanceOwnership ownership = owner is null ? ManagedSpaceMaintenanceOwnership.Missing
                        : owner.Identity == journal.Source.Identity && owner.DescriptorSha256 == journal.Source.DescriptorSha256
                            ? ManagedSpaceMaintenanceOwnership.Old
                        : journal.Target is not null && owner.Identity == journal.Target.Identity
                            && owner.DescriptorSha256 == journal.Target.DescriptorSha256
                            ? ManagedSpaceMaintenanceOwnership.New : ManagedSpaceMaintenanceOwnership.Unknown;
                    if (ownership is ManagedSpaceMaintenanceOwnership.Missing or ManagedSpaceMaintenanceOwnership.Unknown)
                        blocks.Add(new(ownership == ManagedSpaceMaintenanceOwnership.Missing
                            ? ManagedSpaceRecoveryErrorCode.OwnershipMissing : ManagedSpaceRecoveryErrorCode.OwnershipUnknown,
                            "current_ownership_unconfirmed"));
                    if (!journal.SourceHostClosed)
                        blocks.Add(new(ManagedSpaceRecoveryErrorCode.IoUnknown, "source_host_close_not_recorded"));
                    if (journal.CurrentOwnerWriterReference is not null && !journal.CurrentOwnerHostClosed)
                        blocks.Add(new(ManagedSpaceRecoveryErrorCode.IoUnknown, "issued_owner_host_close_not_recorded"));
                    if (journal.PublicationUnknown)
                        blocks.Add(new(ManagedSpaceRecoveryErrorCode.OwnershipUnknown, "publication_outcome_unconfirmed"));
                    result.Add(new(journal.MigrationId, journal.MaintenanceEpoch, journal.Source.SpaceId, ownership,
                        journal.Checkpoint, document.Registry.Generation, registrySha, source, target,
                        journal.SourceHostClosed, journal.PublicationUnknown, Array.AsReadOnly(blocks.ToArray())));
                }
            }
            catch (Exception error) { primary = error; }
            var cleanup = new List<Exception>();
            foreach (IRootIdentityHandle guard in guards) DisposeCreationResource(guard, cleanup);
            ThrowOwnedOperationFailures(primary, cleanup, "migration.recovery_catalog_cleanup_failed", SpacesFailurePhase.Unknown);
            token.ThrowIfCancellationRequested();
            return Array.AsReadOnly(result.ToArray());

            SpaceContext? Observe(SpaceRootRegistration registration, string role, List<ManagedSpaceRecoveryBlock> blocks)
            {
                try
                {
                    RootIdentitySnapshot root = Resolve(registration.CanonicalPath, guards);
                    SpaceContext context = ReadContext(root);
                    if (!root.AncestryVerified || root.Identity != registration.Identity || context.SpaceId != registration.SpaceId
                        || context.DescriptorSha256 != registration.DescriptorSha256)
                        throw new SpaceClaimException("migration.registered_root_changed");
                    return context;
                }
                catch (Exception error) when (error is IOException or SpaceClaimException or UnauthorizedAccessException
                    or ArgumentException or PlatformNotSupportedException)
                {
                    blocks.Add(new(ManagedSpaceRecoveryErrorCode.IdentityMismatch, role + "_identity_or_descriptor_unavailable"));
                    return null;
                }
            }
        }, CancellationToken.None).ConfigureAwait(false);
}
