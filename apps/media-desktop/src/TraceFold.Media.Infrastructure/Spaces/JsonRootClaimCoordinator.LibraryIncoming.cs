using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private sealed record LibraryRootRole(RootIdentitySnapshot Root, WriterSessionReference Reference, long Epoch);

    private static bool IsLibraryIncoming(WriterRootPurpose purpose) =>
        purpose is WriterRootPurpose.ManagedLibraryIncoming or WriterRootPurpose.LegacyLibraryIncoming;

    private RootIdentitySnapshot BindLegacyLibraryRole(LegacySession own, string configuredLibraryDirectory, CancellationToken token)
    {
        _ = LegacyPaths([configuredLibraryDirectory]);
        var temporary = new List<IRootIdentityHandle>();
        RootIdentitySnapshot? result = null;
        Exception? primary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            RootIdentitySnapshot library = Resolve(configuredLibraryDirectory, temporary);
            RequireRegularLibraryPath(configuredLibraryDirectory);
            // The trusted settings consumer, not an incoming caller, invokes this
            // boundary. Reuse the full existing exact/ancestor/alias admission and
            // atomic used-union publication; do not grant from a path DTO.
            ReserveLegacy(own, [library.CanonicalPath], token);
            if (!own.UsedRootUnion.Any(root => root.Purpose == WriterRootPurpose.General
                    && root.Kind == WriterRootReservationKind.ExistingDirectory && root.Anchor.Identity == library.Identity)
                || Resolve(library.CanonicalPath, temporary).Identity != library.Identity)
                throw new SpaceClaimException("writer.library_role_not_admitted");
            result = library;
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (IRootIdentityHandle handle in temporary) DisposeCreationResource(handle, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.library_role_binding_failed", SpacesFailurePhase.OperationReservation);
        return result ?? throw new SpaceClaimException("writer.library_role_unbound");
    }

    private RootIdentitySnapshot LibraryIncomingParent(WorkRootSource source, WriterRootPurpose purpose,
        List<IRootIdentityHandle> guards, string? locator)
    {
        if (string.IsNullOrWhiteSpace(locator)) throw new SpaceClaimException("writer.library_role_required");
        RootIdentitySnapshot candidate = Resolve(locator, guards);
        RequireRegularLibraryPath(locator);
        if (purpose == WriterRootPurpose.LegacyLibraryIncoming && source.LibraryRole is null)
            throw new SpaceClaimException("writer.library_role_unbound");
        ValidateIncomingLibraryRole(source, purpose, candidate, guards);
        return candidate;
    }

    private void ValidateIncomingLibraryRole(WorkRootSource source, WriterRootPurpose purpose,
        RootIdentitySnapshot library, List<IRootIdentityHandle> guards)
    {
        RequireRegularLibraryPath(library.CanonicalPath);
        if (purpose == WriterRootPurpose.ManagedLibraryIncoming)
        {
            if (source.Managed is null) throw new SpaceClaimException("writer.library_role_owner_mismatch");
            RootIdentitySnapshot fixedLibrary = Resolve(Path.Combine(source.Root.CanonicalPath,
                SpaceDescriptorContract.LibraryDirectory), guards);
            RequireDirectCreatedParent(fixedLibrary, source.Root.Identity, guards);
            if (fixedLibrary.Identity != library.Identity)
                throw new SpaceClaimException("writer.library_role_mismatch");
        }
        else
        {
            if (source.Managed is not null || !source.GeneralRoots.Any(root => root.Purpose == WriterRootPurpose.General
                && !root.IsProspective && root.AnchorIdentity == library.Identity))
                throw new SpaceClaimException("writer.library_role_not_admitted");
            // Live creation supplies the private role/epoch. Refreshing retained
            // metadata (including crashed sessions) checks its exact admitted
            // origin without pretending to reconstruct a live private role.
            if (source.LibraryRole is { } role && role.Root.Identity != library.Identity)
                throw new SpaceClaimException("writer.library_role_mismatch");
        }
    }

    private void ValidateManagedIncomingUse(RootCreation own, SpaceContext context, CreatedWorkRoot created) =>
        ValidateIncomingUse(created, locked => RequireRootCreation(locked, own),
            new WorkRootSource(context.DataRoot, context, null, own.Registration.Roots));

    private void ValidateLegacyIncomingUse(LegacySession own, CreatedWorkRoot created) =>
        ValidateIncomingUse(created, locked => RequireLegacyRecord(locked, own),
            new WorkRootSource(own.UsedRootUnion[0].Anchor, null, null,
                own.UsedRootUnion.Where(root => root.Purpose == WriterRootPurpose.General)
                    .Select(root => new WriterRootRegistration(root.Anchor.CanonicalPath, root.Anchor.Identity, [])).ToArray(),
                own.RequireLibraryRole()));

    private void ValidateIncomingUse(CreatedWorkRoot created,
        Func<SpaceRegistryFile.Session, WriterSessionRegistration> requireOwner, WorkRootSource source)
    {
        SpaceRegistryFile.Session? locked = null;
        var temporary = new List<IRootIdentityHandle>();
        Exception? primary = null;
        try
        {
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration record = requireOwner(locked);
            WriterRootRegistration? root = record.Roots.SingleOrDefault(candidate =>
                candidate.OperationId == created.OperationId && candidate.Purpose == created.Purpose);
            if (root is null || root.IsProspective || root.AnchorIdentity != created.Root.Identity
                || root.OriginParentIdentity != created.LibraryIdentity || !IsLibraryIncoming(root.Purpose))
                throw new SpaceClaimException("writer.incoming_claim_changed");
            RootIdentitySnapshot actual = Resolve(created.Root.CanonicalPath, temporary);
            if (actual.Identity != created.Root.Identity) throw new SpaceClaimException("writer.incoming_identity_changed");
            ValidateWorkRoot(root, WriterRootReservation.Existing(actual)
                .WithOperationPurpose(root.Purpose, root.OperationId), source, temporary);
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (IRootIdentityHandle handle in temporary) DisposeCreationResource(handle, cleanup);
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.incoming_use_validation_failed");
    }

    private static void RequireRegularLibraryPath(string path)
    {
        string? current = Path.GetFullPath(path);
        for (int depth = 0; current is not null; depth++)
        {
            if (depth >= 256) throw new SpaceClaimException("writer.library_ancestor_limit");
            FileAttributes attributes = File.GetAttributes(current); // Unknown/denied/missing never becomes allowed.
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new SpaceClaimException("writer.library_reparse_or_not_directory");
            string? parent = Path.GetDirectoryName(current);
            if (StringComparer.OrdinalIgnoreCase.Equals(parent, current)) break;
            current = parent;
        }
    }
}
