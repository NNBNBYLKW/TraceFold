using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator : IManagedSpaceCatalog
{
    /// <summary>
    /// Capture under short existing-namespace lock, then observe only registered
    /// roots outside the lock. Codec caps the snapshot at 1024 entries/1MiB;
    /// root/descriptor reads are bounded and cancellation checked between entries.
    /// Recheck namespace/registry after observations. No writes/lease probes/disk
    /// enumeration/bootstrap/DB/Host, and no claim of lasting snapshot validity.
    /// </summary>
    public ValueTask<SpaceCatalogSnapshot> ReadCatalogAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CatalogRead initial = CaptureCatalog(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (initial.Document is null)
        {
            return new ValueTask<SpaceCatalogSnapshot>(new SpaceCatalogSnapshot(initial.State,
                initial.Reason, null, null, []));
        }

        var entries = new List<SpaceCatalogEntry>();
        foreach (SpaceRootRegistration registration in initial.Document.Ownerships)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(ObserveCatalogEntry(registration, initial.Namespace!, initial.Document, cancellationToken));
        }
        cancellationToken.ThrowIfCancellationRequested();
        CatalogRead current = CaptureCatalog(cancellationToken);
        bool stable = current.Document is not null
            && current.Document.Generation == initial.Document.Generation
            && current.Hash == initial.Hash
            && current.Namespace!.Identity == initial.Namespace!.Identity
            && StringComparer.Ordinal.Equals(current.Namespace.CanonicalPath, initial.Namespace.CanonicalPath);
        cancellationToken.ThrowIfCancellationRequested();
        if (!stable)
        {
            // Keep every observed entry, including healthy names, but no stale
            // Ready state is presented as current/openable after detected change.
            return new ValueTask<SpaceCatalogSnapshot>(new SpaceCatalogSnapshot(
                current.Document is null ? current.State : SpaceCatalogNamespaceState.Changed,
                current.Document is null ? current.Reason : "space.catalog_namespace_changed_during_observation",
                initial.Document.Generation, initial.Hash,
                entries.Select(e => new SpaceCatalogEntry(e.SpaceId, e.RegisteredRoot,
                    e.VerifiedDisplayName, e.ObservedCanonicalRoot,
                    SpaceCatalogEntryState.Unknown, "space.catalog_snapshot_changed",
                    e.PendingRename))));
        }

        return new ValueTask<SpaceCatalogSnapshot>(new SpaceCatalogSnapshot(
            SpaceCatalogNamespaceState.Healthy, "space.catalog_snapshot_observed",
            initial.Document.Generation, initial.Hash, entries));
    }

    private CatalogRead CaptureCatalog(CancellationToken cancellationToken)
    {
        try
        {
            using SpaceRegistryFile.Session session =
                _registry.OpenAdmissionSession(cancellationToken);
            if (session.Document.CatalogState == WriterCatalogState.NotInitialized)
                return CatalogRead.Failure(SpaceCatalogNamespaceState.NotInitialized, "space.catalog_not_initialized");
            if (session.Document.Ownerships.Count == 0 && session.Document.WriterSessions.Any(s => s.Phase == WriterRegistrationPhase.Creating))
                return CatalogRead.Failure(SpaceCatalogNamespaceState.Incomplete, "space.catalog_creation_pending");
            return new CatalogRead(SpaceCatalogNamespaceState.Healthy, "space.catalog_snapshot_captured",
                session.Document, session.NamespaceSnapshot, session.RegistryRawSha256);
        }
        catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found")
        {
            return CatalogRead.Failure(SpaceCatalogNamespaceState.Missing, "space.catalog_namespace_missing_observed");
        }
        catch (FileNotFoundException)
        {
            return CatalogRead.Failure(SpaceCatalogNamespaceState.Incomplete, "space.catalog_registry_component_missing");
        }
        catch (DirectoryNotFoundException)
        {
            return CatalogRead.Failure(SpaceCatalogNamespaceState.Incomplete, "space.catalog_registry_component_missing");
        }
        catch (InvalidDataException exception)
        {
            return CatalogRead.Failure(exception.Message == "space.registry_unsupported_protocol"
                ? SpaceCatalogNamespaceState.Unsupported : SpaceCatalogNamespaceState.Corrupt,
                exception.Message == "space.registry_unsupported_protocol"
                    ? "space.catalog_registry_unsupported" : "space.catalog_registry_corrupt");
        }
        catch (Exception exception) when (IsCatalogObservationFailure(exception))
        {
            return CatalogRead.Failure(SpaceCatalogNamespaceState.Unknown, "space.catalog_namespace_unavailable_or_unknown");
        }
    }

    private SpaceCatalogEntry ObserveCatalogEntry(SpaceRootRegistration registration, RootIdentitySnapshot ns,
        SpaceRegistryDocument document, CancellationToken cancellationToken)
    {
        string? name = null;
        string? canonical = null;
        PendingManagedSpaceRename? pendingRename = null;
        try
        {
            string intentPath =
                ManagedSpaceRenameIntent.PathFor(
                    ns.CanonicalPath,
                    registration.SpaceId);
            ManagedSpaceRenameIntent? intent;
            try
            {
                intent =
                    ManagedSpaceRenameIntent.TryRead(
                        intentPath);
            }
            catch (InvalidDataException)
            {
                return Entry(
                    SpaceCatalogEntryState.Unknown,
                    "space.catalog_rename_intent_invalid");
            }
            if (intent is not null)
            {
                if (intent.TargetSpaceId
                    != registration.SpaceId)
                {
                    return Entry(
                        SpaceCatalogEntryState.Unknown,
                        "space.catalog_rename_intent_identity_mismatch");
                }
                pendingRename = intent.ToPending();
            }
            using IRootIdentityHandle guard = _resolver.Resolve(registration.CanonicalPath);
            RootIdentitySnapshot root = guard.Snapshot;
            if (!root.AncestryVerified)
                return Entry(SpaceCatalogEntryState.Unknown, "space.catalog_physical_identity_unknown");
            if (root.Identity != registration.Identity || Overlaps(root, ns))
                return Entry(SpaceCatalogEntryState.Unavailable, "space.catalog_physical_identity_changed_or_overlap");
            canonical = root.CanonicalPath;
            SpaceContext first = ReadContext(root);
            if (first.SpaceId != registration.SpaceId || first.DescriptorSha256 != registration.DescriptorSha256)
                return Entry(SpaceCatalogEntryState.Unavailable, "space.catalog_descriptor_id_or_hash_conflict");
            name = first.Descriptor.DisplayName;
            SpaceCreationIntent.RequireReady(first);
            SpaceContext second = ReadContext(root);
            if (first.Descriptor != second.Descriptor || first.DescriptorSha256 != second.DescriptorSha256)
                return Entry(SpaceCatalogEntryState.Unknown, "space.catalog_descriptor_changed_during_observation");
            SpaceCreationIntent.RequireReady(second);
            RequireObservedWriterSeparation(registration.SpaceId, root, document, ns, cancellationToken);
            if (pendingRename is not null)
            {
                return Entry(
                    SpaceCatalogEntryState.Unavailable,
                    "space.catalog_rename_pending");
            }
            return Entry(SpaceCatalogEntryState.Ready, "space.catalog_ready_observed");
        }
        catch (SpaceInitializationException exception)
        {
            return Entry(exception.Code == "space.initialization_incomplete"
                ? SpaceCatalogEntryState.Unavailable : SpaceCatalogEntryState.Unknown, exception.Code);
        }
        catch (InvalidDataException)
        {
            return Entry(SpaceCatalogEntryState.Unavailable, "space.catalog_descriptor_invalid_or_unsupported");
        }
        catch (Exception exception) when (IsCatalogObservationFailure(exception))
        {
            return Entry(SpaceCatalogEntryState.Unknown, "space.catalog_root_unavailable_or_unknown");
        }

        SpaceCatalogEntry Entry(SpaceCatalogEntryState state, string code) =>
            new(registration.SpaceId, registration.CanonicalPath, name, canonical, state, code,
                pendingRename);
    }

    private static bool IsCatalogObservationFailure(Exception exception) => exception is IOException or AggregateException
        or UnauthorizedAccessException or SpaceClaimException or ArgumentException or PlatformNotSupportedException
        or System.ComponentModel.Win32Exception or System.Security.SecurityException
        or DllNotFoundException or EntryPointNotFoundException or AggregateException;

    private sealed record CatalogRead(SpaceCatalogNamespaceState State, string Reason,
        SpaceRegistryDocument? Document, RootIdentitySnapshot? Namespace, string? Hash)
    {
        public static CatalogRead Failure(SpaceCatalogNamespaceState state, string reason) =>
            new(state, reason, null, null, null);
    }
}
