using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator : IManagedSpaceOpener
{
    /// <summary>
    /// Existing ID lookup only. The short existing registry lock gives a
    /// consistent read; no generation/claim/journal/bootstrap or DB changes.
    /// Temporary identity handles are released before this snapshot is returned:
    /// its validity must be rechecked by primary Acquire, never used as a lease.
    /// </summary>
    public ValueTask<SpaceContext> ResolveRegisteredReadyAsync(
        SpaceId spaceId, CancellationToken cancellationToken)
    {
        if (!spaceId.IsAssigned)
        {
            throw new ArgumentException("space.resolve_assigned_id_required", nameof(spaceId));
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using SpaceRegistryFile.Session session =
                _registry.OpenAdmissionSession(cancellationToken);
            if (session.Document.CatalogState != WriterCatalogState.Initialized)
                throw new ManagedSpaceResolutionException("space.catalog_not_initialized");
            SpaceRootRegistration? registration = session.Document.Ownerships
                .SingleOrDefault(o => o.SpaceId == spaceId);
            if (registration is null)
            {
                throw new ManagedSpaceResolutionException("space.registration_missing");
            }

            using IRootIdentityHandle guard = _resolver.Resolve(registration.CanonicalPath);
            RootIdentitySnapshot root = guard.Snapshot;
            if (!root.AncestryVerified || root.Identity != registration.Identity)
            {
                throw new ManagedSpaceResolutionException("space.resolve_physical_identity_unknown_or_changed");
            }

            if (Overlaps(root, session.NamespaceSnapshot))
            {
                throw new ManagedSpaceResolutionException("space.resolve_namespace_overlap");
            }

            SpaceContext context = ReadContext(root);
            if (context.SpaceId != spaceId || context.DescriptorSha256 != registration.DescriptorSha256)
            {
                throw new ManagedSpaceResolutionException("space.resolve_descriptor_identity_or_hash_conflict");
            }

            SpaceCreationIntent.RequireReady(context);
            RequireObservedWriterSeparation(context.SpaceId, root, session.Document, session.NamespaceSnapshot, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<SpaceContext>(context);
        }
        catch (SpaceClaimException exception)
        {
            throw new ManagedSpaceResolutionException(exception.Code, exception);
        }
        catch (Exception exception) when (exception is IOException or AggregateException or UnauthorizedAccessException
            or ArgumentException or PlatformNotSupportedException or System.ComponentModel.Win32Exception
            or DllNotFoundException or EntryPointNotFoundException)
        {
            throw new ManagedSpaceResolutionException("space.resolve_unavailable", exception);
        }
    }

    private void RequireObservedWriterSeparation(SpaceId selected, RootIdentitySnapshot root,
        SpaceRegistryDocument document, RootIdentitySnapshot namespaceRoot, CancellationToken token)
    {
        var guards = new List<IRootIdentityHandle>();
        Exception? primary = null;
        try
        {
            foreach (WriterSessionRegistration writer in document.WriterSessions)
            foreach (WriterRootRegistration reference in writer.Roots)
            {
                token.ThrowIfCancellationRequested();
                WriterRootReservation fresh = RefreshRootReservation(reference, guards);
                if (reference.Purpose != WriterRootPurpose.General)
                {
                    if (writer.Reference.Kind == WriterOwnerKind.Managed)
                    {
                        SpaceRootRegistration owner = document.Ownerships.Single(o => o.SpaceId == writer.Reference.ManagedSpaceId);
                        RootIdentitySnapshot ownerRoot = Resolve(owner.CanonicalPath, guards);
                        SpaceContext ownerContext = ReadContext(ownerRoot);
                        if (ownerRoot.Identity != owner.Identity || ownerContext.SpaceId != owner.SpaceId
                            || ownerContext.DescriptorSha256 != owner.DescriptorSha256)
                            throw new SpaceClaimException("space.observation_work_owner_changed");
                        ValidateManagedWorkRoot(reference, fresh, ownerContext, guards);
                    }
                    else
                    {
                        WriterRootReservation source = RefreshRootReservation(writer.Roots[0], guards);
                        if (source.Kind != WriterRootReservationKind.ExistingDirectory)
                            throw new SpaceClaimException("space.observation_legacy_source_missing");
                        ValidateLegacyWorkRoot(reference, fresh, source.Anchor, writer.Roots, guards);
                    }
                }
                if (fresh.RelateTo(WriterRootReservation.Existing(namespaceRoot)) != WriterRootRelation.Disjoint)
                    throw new SpaceClaimException("space.observation_writer_namespace_conflict");
                WriterRootRelation relation = WriterRootReservation.Existing(root).RelateTo(fresh);
                bool own = writer.Reference.ManagedSpaceId == selected;
                if (own && writer.Phase != WriterRegistrationPhase.Registered)
                    throw new SpaceInitializationException("space.initialization_incomplete");
                if (own ? relation is not (WriterRootRelation.Same or WriterRootRelation.Contains)
                        && !(relation == WriterRootRelation.Disjoint && fresh.IsOperationRoot && fresh.OperationId != Guid.Empty)
                    : relation != WriterRootRelation.Disjoint)
                    throw new SpaceClaimException("space.observation_writer_root_conflict_or_unknown");
            }
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (IRootIdentityHandle guard in guards) DisposeCreationResource(guard, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "space.observation_owned_cleanup_failed");
        // No lease file is probed, no claim is pruned, and the result is never a grant.
    }
}

/// <summary>UI can map Code; no global registry/private descriptor listing is returned.</summary>
public sealed class ManagedSpaceResolutionException : InvalidOperationException
{
    internal ManagedSpaceResolutionException(string code) : base(code) => Code = code;
    internal ManagedSpaceResolutionException(string code, Exception innerException) : base(code, innerException) => Code = code;
    public string Code { get; }
}
