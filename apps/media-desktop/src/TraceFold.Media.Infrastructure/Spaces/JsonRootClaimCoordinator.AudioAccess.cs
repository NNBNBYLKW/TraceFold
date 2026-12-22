using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    // No public path/binding grant. Only this coordinator's real private parent
    // can mint a counted use; no temporary/incoming directory is created to read audio.
    internal AdmittedAudioUse RetainAudioUse(AppDataPaths paths, IRootClaimLease? managed,
        ILegacyWriterSession? legacy, string? library, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (managed is not null && legacy is null && managed is CreatedManagedLease actualManaged
            && actualManaged.BelongsTo(this)) return actualManaged.RetainAudioUse(paths, library, token);
        if (legacy is not null && managed is null && legacy is LegacySession actualLegacy
            && actualLegacy.BelongsTo(this)) return actualLegacy.RetainAudioUse(paths, library, token);
        throw new AudioException(AudioErrorCode.ContextMismatch);
    }

    private AdmittedAudioUse CaptureAudioUse(AppDataPaths paths, RootIdentitySnapshot expectedRoot,
        SpaceContext? managed, LibraryRootRole? legacyRole, string? libraryPath,
        Func<SpaceRegistryFile.Session, WriterSessionRegistration> requireOwner,
        Action verifyOwner, Action releaseOwner, CancellationToken token, Action<Exception>? closeUncertain = null)
    {
        var retained = new List<IRootIdentityHandle>();
        SpaceRegistryFile.Session? locked = null;
        Exception? primary = null;
        WriterSessionReference? reference = null;
        RootIdentitySnapshot? root = null, library = null;
        string? database = null;
        try
        {
            token.ThrowIfCancellationRequested();
            locked = _registry.OpenAdmissionSession();
            WriterSessionRegistration record = requireOwner(locked);
            reference = record.Reference;
            root = Resolve(paths.RootDirectory, retained);
            if (root.Identity != expectedRoot.Identity || record.Roots[0].IsProspective
                || record.Roots[0].AnchorIdentity != root.Identity)
                throw new AudioException(AudioErrorCode.ContextMismatch);
            if (managed is not null)
            {
                SpaceContext observed = ReadContext(root);
                if (observed.SpaceId != managed.SpaceId || observed.DescriptorSha256 != managed.DescriptorSha256)
                    throw new AudioException(AudioErrorCode.ContextMismatch);
                SpaceCreationIntent.RequireReady(observed);
            }
            else RejectLegacyDescriptorBoundary(root);
            database = Path.Combine(root.CanonicalPath, managed is null ? "media-desktop.db"
                : SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(paths.DatabasePath), database))
                throw new AudioException(AudioErrorCode.ContextMismatch);
            RequireRegularLibraryPath(Path.GetDirectoryName(database)!);
            FileAttributes databaseAttributes = File.GetAttributes(database);
            if ((databaseAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new AudioException(AudioErrorCode.ContextMismatch);
            if (libraryPath is not null)
            {
                library = Resolve(libraryPath, retained);
                RequireRegularLibraryPath(libraryPath);
                if (managed is not null)
                {
                    RootIdentitySnapshot fixedLibrary = Resolve(Path.Combine(root.CanonicalPath,
                        SpaceDescriptorContract.LibraryDirectory), retained);
                    RequireDirectCreatedParent(fixedLibrary, root.Identity, retained);
                    if (library.Identity != fixedLibrary.Identity) throw new AudioException(AudioErrorCode.ContextMismatch);
                }
                else if (legacyRole is null || legacyRole.Reference != reference
                    || legacyRole.Root.Identity != library.Identity
                    || !record.Roots.Any(candidate => candidate.Purpose == WriterRootPurpose.General
                        && !candidate.IsProspective && candidate.AnchorIdentity == library.Identity))
                    throw new AudioException(AudioErrorCode.ContextMismatch);
            }
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error) { primary = error; }
        var cleanup = new List<Exception>();
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        if (primary is not null || cleanup.Count != 0 || reference is null || root is null || database is null)
        {
            foreach (IRootIdentityHandle guard in retained) DisposeCreationResource(guard, cleanup);
            ThrowOwnedOperationFailures(primary, cleanup, "audio.owner_capture_failed");
            throw new AudioException(AudioErrorCode.ContextMismatch);
        }
        return new AdmittedAudioUse(reference, root, database, library, retained, verifyOwner, releaseOwner, closeUncertain);
    }
}
