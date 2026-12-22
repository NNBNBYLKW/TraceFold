using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// Not wired into startup. Acquire opens existing registered spaces only;
/// CreateManagedAsync explicitly bootstraps/registers only newly owned roots.
/// Transfer/migration/deletion and adopting unknown directories are unsupported.
/// Cooperating versions must use the same injected current-user namespace.
/// Legacy binaries ignoring this protocol are NOT excluded by these leases.
/// Constructors do not open roots, inspect the user or initialize native state.
/// The caller must retain the lease for the entire writer lifetime and stop all
/// consumers before disposal. No existing startup/worker enforces that contract
/// yet, and descendant-file/reparse protection remains a consumer responsibility.
/// </summary>
public sealed partial class JsonRootClaimCoordinator : IRootClaimCoordinator, IManagedSpaceCreator, IOfflineSpaceRootChecker
{
    private readonly ISpaceRootIdentityResolver _resolver;
    private readonly SpaceRegistryFile _registry;
    private readonly Guid _processEpoch;

    public JsonRootClaimCoordinator(
        SpaceRegistryLocation location,
        ISpaceRootIdentityResolver resolver,
        Guid processEpoch)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(resolver);
        if (processEpoch == Guid.Empty)
        {
            throw new ArgumentException("space.process_epoch_required", nameof(processEpoch));
        }

        _resolver = resolver;
        _registry = new SpaceRegistryFile(location, resolver);
        _processEpoch = processEpoch;
    }

    public ValueTask<IRootClaimLease> AcquireAsync(RootClaimRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Operation != RootClaimOperation.OpenExistingSpace)
            throw new SpaceClaimException("space.creation_or_adoption_not_supported");
        if (request.WriterBoundary != RootWriterBoundary.CooperatingManagedWritersOnly)
            throw new SpaceClaimException("space.uncontrolled_writer_boundary");
        if (request.WriteRoots.Count > 128) throw new SpaceClaimException("space.write_roots_limit");
        var retained = new List<IRootIdentityHandle>();
        var temporary = new List<IRootIdentityHandle>();
        var stale = new List<FileStream>();
        SpaceRegistryFile.Session? locked = null;
        FileStream? file = null;
        IRootClaimLease? result = null;
        Exception? primary = null;
        try
        {
            locked = _registry.OpenAdmissionSession(cancellationToken);
            if (locked.Document.CatalogState != WriterCatalogState.Initialized)
                throw new SpaceClaimException("space.catalog_not_initialized");
            if (HasRenameIntentForTarget(
                    locked,
                    request.Context.SpaceId))
            {
                throw new SpaceClaimException(
                    "space.rename.recovery_required");
            }
            RootIdentitySnapshot root = Resolve(request.Context.DataRoot.CanonicalPath, retained);
            if (root.Identity != request.Context.DataRoot.Identity) throw new SpaceClaimException("space.request_root_changed");
            SpaceContext context = ReadContext(root);
            SpaceCreationIntent.RequireReady(context);
            if (context.Descriptor != request.Context.Descriptor || context.DescriptorSha256 != request.Context.DescriptorSha256)
                throw new SpaceClaimException("space.request_descriptor_changed");
            if (Overlaps(root, locked.NamespaceSnapshot))
                throw new SpaceClaimException("space.registry_namespace_overlaps_data_root");
            var writeRoots = new List<RootIdentitySnapshot>();
            foreach (string relative in new[] { SpaceDescriptorContract.DatabaseDirectory, SpaceDescriptorContract.LibraryDirectory,
                SpaceDescriptorContract.InboxDirectory, SpaceDescriptorContract.WorkDirectory, SpaceDescriptorContract.SoftwareDirectory,
                SpaceDescriptorContract.CacheDirectory, SpaceDescriptorContract.LogsDirectory })
                writeRoots.Add(Resolve(Path.Combine(root.CanonicalPath, relative), retained));
            foreach (RootIdentitySnapshot expected in request.WriteRoots)
            {
                RootIdentitySnapshot actual = Resolve(expected.CanonicalPath, retained);
                if (actual.Identity != expected.Identity) throw new SpaceClaimException("space.write_root_changed");
                writeRoots.Add(actual);
            }
            AdmissionView view = RefreshAdmission(locked, null, temporary, stale, cancellationToken);
            var freshRequest = new RootClaimRequest(context, request.Operation, request.WriterBoundary, writeRoots);
            RootClaimDecision basic = RootClaimPolicy.Evaluate(freshRequest, new RootClaimRegistrySnapshot(
                RootClaimRegistryState.Ready, locked.Document.Generation, view.Snapshot.ManagedOwnerships, locked.Document.LiveClaims));
            if (basic != RootClaimDecision.AllowedByPureModel) throw new SpaceClaimException("space.claim_denied:" + basic);
            var reference = WriterSessionReference.ForManaged(context.SpaceId, _processEpoch, Guid.NewGuid());
            RequireAdmission(new WriterAdmissionRequest(reference, WriterAdmissionPurpose.OpenManaged,
                locked.Document.Generation, 0, [WriterRootReservation.Existing(root)]), view.Snapshot, cancellationToken);
            var registration = new WriterSessionRegistration(reference, WriterSessionState.Active, WriterRegistrationPhase.Registered,
                1, 2, [new WriterRootRegistration(root.CanonicalPath, root.Identity, [])]);
            file = locked.CreateWriterLease(registration);
            retained.Add(locked.DetachNamespaceGuard());
            var progress = new CreationProgress { RegistrationCommitted = true };
            var own = new RootCreation(this, registration, locked.NamespaceIdentity, checked(locked.Document.Generation + 1),
                file, retained, progress) { Context = context, Root = root };
            locked.Commit(locked.Document.WithWriterSessions(view.Observed.Append(registration)));
            result = new CreatedManagedLease(this, own, context, isInitializer: false);
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (FileStream stream in stale) DisposeCreationResource(stream, cleanup);
        foreach (IRootIdentityHandle handle in temporary) DisposeCreationResource(handle, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        if (primary is not null || cleanup.Count != 0 || result is null)
        {
            if (file is not null) DisposeCreationResource(file, cleanup);
            foreach (IRootIdentityHandle handle in retained) DisposeCreationResource(handle, cleanup);
            ThrowOwnedOperationFailures(primary, cleanup, "space.acquire_owned_cleanup_failed");
            throw new SpaceClaimException("space.acquisition_result_missing");
        }
        return new ValueTask<IRootClaimLease>(result);
    }
    private RootIdentitySnapshot Resolve(string path, List<IRootIdentityHandle> guards)
    {
        IRootIdentityHandle handle = _resolver.Resolve(path);
        guards.Add(handle);
        if (!handle.Snapshot.AncestryVerified)
        {
            throw new SpaceClaimException("space.physical_ancestry_unknown");
        }

        return handle.Snapshot;
    }

    private static SpaceContext ReadContext(RootIdentitySnapshot root)
    {
        byte[] bytes = SpaceRegistryFile.ReadFile(Path.Combine(root.CanonicalPath,
            SpaceDescriptorContract.RelativeFileName), SpaceDescriptorContract.MaximumByteLength);
        return new SpaceContext(SpaceDescriptorCodec.Deserialize(bytes), root,
            SpaceDescriptorCodec.ComputeRawSha256(bytes));
    }

    private static bool Overlaps(RootIdentitySnapshot first, RootIdentitySnapshot second) =>
        first.Identity == second.Identity || first.AncestorIdentities.Contains(second.Identity)
        || second.AncestorIdentities.Contains(first.Identity);

}
