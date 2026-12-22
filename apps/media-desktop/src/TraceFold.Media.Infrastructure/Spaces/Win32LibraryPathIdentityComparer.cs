using TraceFold.Media.Application.Library;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed class Win32LibraryPathIdentityComparer :
    ILibraryPathIdentityComparer
{
    public ValueTask<LibraryPathIdentityResult>
        CompareDirectChildAsync(
            string libraryDirectory,
            string candidatePath,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(libraryDirectory)
            || string.IsNullOrWhiteSpace(candidatePath))
        {
            return ValueTask.FromResult(new LibraryPathIdentityResult(
                false,
                null,
                LibraryMissingReassociationErrorCodes.InvalidRequest));
        }

        try
        {
            string root = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(libraryDirectory));
            string candidate = Path.GetFullPath(candidatePath);
            string? parent = Path.GetDirectoryName(candidate);
            if (parent is null)
            {
                return ValueTask.FromResult(
                    NotDirectChild(root, candidate));
            }

            var resolver = new Win32RootIdentityResolver();
            using IRootIdentityHandle rootGuard =
                resolver.Resolve(root);
            using IRootIdentityHandle parentGuard =
                resolver.Resolve(parent);
            if (rootGuard.Snapshot.Identity
                != parentGuard.Snapshot.Identity)
            {
                return ValueTask.FromResult(
                    NotDirectChild(root, candidate));
            }

            FileAttributes attributes = File.GetAttributes(candidate);
            if ((attributes & (FileAttributes.Directory
                    | FileAttributes.ReparsePoint)) != 0)
            {
                return ValueTask.FromResult(
                    new LibraryPathIdentityResult(
                        false,
                        null,
                        LibraryMissingReassociationErrorCodes
                            .CandidateUnavailable));
            }

            string filename = Path.GetFileName(candidate);
            return ValueTask.FromResult(
                new LibraryPathIdentityResult(
                    true,
                    filename,
                    ErrorCode: null,
                    Path.Combine(
                        parentGuard.Snapshot.CanonicalPath,
                        filename)));
        }
        catch (Exception error) when (error is
            SpaceClaimException
            or IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException
            or ArgumentException
            or System.ComponentModel.Win32Exception
            or DllNotFoundException
            or EntryPointNotFoundException)
        {
            return ValueTask.FromResult(
                new LibraryPathIdentityResult(
                    false,
                    null,
                    LibraryMissingReassociationErrorCodes
                        .CandidateUnavailable));
        }
    }

    private static LibraryPathIdentityResult NotDirectChild(
        string root,
        string candidate)
    {
        bool inside = candidate.StartsWith(
            root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
        return new(
            false,
            null,
            inside
                ? LibraryMissingReassociationErrorCodes
                    .TargetNotDirectChild
                : LibraryMissingReassociationErrorCodes
                    .TargetOutsideRoot);
    }
}
