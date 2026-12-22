using System.Security.Cryptography;
using TraceFold.Media.Application.Backup;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class UserDataBackupOriginalFileCollector
{
    public async Task<UserDataBackupOriginalCollection> CollectAsync(
        string stagingDirectory,
        IReadOnlyDictionary<string, string?> availableRoots,
        IReadOnlyList<UserDataBackupOriginalSelection> selections,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(availableRoots);
        UserDataBackupOriginalSelectionPolicy.Validate(selections);
        string stagingRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                stagingDirectory,
                nameof(stagingDirectory));
        if (!Directory.Exists(stagingRoot))
        {
            throw new UserDataBackupException(
                "backup.originals_staging_missing",
                "The owned originals staging directory does not exist.");
        }

        RejectReparseAncestors(
            stagingRoot,
            "backup.originals_staging_reparse");
        var members = new List<UserDataBackupOriginalMember>();
        var issues = new List<UserDataBackupOriginalIssue>();
        foreach (UserDataBackupOriginalSelection selection in selections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!availableRoots.TryGetValue(
                    selection.RootKey,
                    out string? rootPath)
                || string.IsNullOrWhiteSpace(rootPath))
            {
                issues.Add(Issue(
                    selection,
                    "backup.original_root_unavailable",
                    "The selected root has no available canonical path."));
                continue;
            }

            string canonicalRoot;
            string? ownedDestination = null;
            bool keepDestination = false;
            try
            {
                canonicalRoot =
                    UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                        rootPath,
                        nameof(availableRoots));
            }
            catch (ArgumentException exception)
            {
                issues.Add(Issue(
                    selection,
                    "backup.original_root_invalid",
                    exception.Message));
                continue;
            }

            if (!Directory.Exists(canonicalRoot))
            {
                issues.Add(Issue(
                    selection,
                    "backup.original_root_missing",
                    "The selected root does not exist."));
                continue;
            }

            try
            {
                RejectReparseAncestors(
                    canonicalRoot,
                    "backup.original_root_reparse");
                string sourcePath =
                    UserDataBackupOwnedPathPolicy.RequireContainedFile(
                        canonicalRoot,
                        Path.Combine(
                            canonicalRoot,
                            selection.RelativePath),
                        nameof(selection.RelativePath));
                RejectReparseAncestors(
                    sourcePath,
                    "backup.original_reparse");
                if (!File.Exists(sourcePath)
                    || File.GetAttributes(sourcePath)
                        .HasFlag(FileAttributes.Directory))
                {
                    issues.Add(Issue(
                        selection,
                        "backup.original_missing",
                        "The selected original is not a regular file."));
                    continue;
                }

                var sourceInfo = new FileInfo(sourcePath);
                if (sourceInfo.Length != selection.ExpectedByteLength)
                {
                    issues.Add(Issue(
                        selection,
                        "backup.original_size_mismatch",
                        "The selected original size changed."));
                    continue;
                }

                string sourceSha256 = await ComputeSha256Async(
                    sourcePath,
                    cancellationToken);
                if (!StringComparer.OrdinalIgnoreCase.Equals(
                        sourceSha256,
                        selection.ExpectedSha256))
                {
                    issues.Add(Issue(
                        selection,
                        "backup.original_hash_mismatch",
                        "The selected original SHA-256 changed."));
                    continue;
                }

                string storedRelativePath =
                    UserDataBackupOriginalSelectionPolicy.BuildStoredRelativePath(
                        selection.RootKey,
                        selection.RelativePath);
                string destinationPath =
                    UserDataBackupOwnedPathPolicy.RequireContainedFile(
                        stagingRoot,
                        Path.Combine(
                            stagingRoot,
                            storedRelativePath.Replace(
                                '/',
                                Path.DirectorySeparatorChar)),
                        nameof(storedRelativePath));
                string? destinationDirectory =
                    Path.GetDirectoryName(destinationPath);
                if (destinationDirectory is null)
                {
                    throw new UserDataBackupException(
                        "backup.originals_destination_invalid");
                }

                RejectReparseAncestors(
                    destinationDirectory,
                    "backup.originals_destination_reparse");
                Directory.CreateDirectory(destinationDirectory);
                RejectReparseAncestors(
                    destinationDirectory,
                    "backup.originals_destination_reparse");
                await CopyFileAsync(
                    sourcePath,
                    destinationPath,
                    cancellationToken);
                ownedDestination = destinationPath;
                var destinationInfo = new FileInfo(destinationPath);
                string destinationSha256 = await ComputeSha256Async(
                    destinationPath,
                    cancellationToken);
                if (destinationInfo.Length != selection.ExpectedByteLength
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        destinationSha256,
                        selection.ExpectedSha256))
                {
                    issues.Add(Issue(
                        selection,
                        "backup.original_copy_verification_failed",
                        "The copied original no longer matches its requested identity."));
                    continue;
                }

                members.Add(new UserDataBackupOriginalMember(
                    selection.RootKey,
                    UserDataBackupOriginalSelectionPolicy
                        .NormalizeRelativePath(selection.RelativePath),
                    selection.Version,
                    destinationInfo.Length,
                    destinationSha256.ToUpperInvariant()));
                keepDestination = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UserDataBackupException exception) when (
                StringComparer.Ordinal.Equals(
                    exception.Code,
                    "backup.original_cleanup_failed"))
            {
                throw;
            }
            catch (Exception exception) when (
                exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or UserDataBackupException)
            {
                issues.Add(Issue(
                    selection,
                    exception is UserDataBackupException backup
                        ? backup.Code
                        : "backup.original_unreadable",
                    exception.Message));
            }
            finally
            {
                if (!keepDestination && ownedDestination is not null)
                {
                    try
                    {
                        File.Delete(ownedDestination);
                    }
                    catch (Exception exception) when (
                        exception is IOException
                        or UnauthorizedAccessException
                        or NotSupportedException)
                    {
                        throw new UserDataBackupException(
                            "backup.original_cleanup_failed",
                            "A failed original copy could not be removed from staging.",
                            exception);
                    }
                }
            }
        }

        return new UserDataBackupOriginalCollection(
            members
                .OrderBy(member => member.RootKey, StringComparer.Ordinal)
                .ThenBy(member => member.RelativePath, StringComparer.Ordinal)
                .ToArray(),
            issues
                .OrderBy(issue => issue.RootKey, StringComparer.Ordinal)
                .ThenBy(issue => issue.RelativePath, StringComparer.Ordinal)
                .ThenBy(issue => issue.Code, StringComparer.Ordinal)
                .ToArray());
    }

    private static UserDataBackupOriginalIssue Issue(
        UserDataBackupOriginalSelection selection,
        string code,
        string details) =>
        new(
            selection.RootKey,
            UserDataBackupOriginalSelectionPolicy.NormalizeRelativePath(
                selection.RelativePath),
            code,
            details);

    private static async Task CopyFileAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            });
        bool destinationCreated = false;
        try
        {
            await using var destination = new FileStream(
                destinationPath,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    Options = FileOptions.Asynchronous
                        | FileOptions.SequentialScan
                });
            destinationCreated = true;
            await source.CopyToAsync(destination, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }
        catch
        {
            if (destinationCreated)
            {
                try
                {
                    File.Delete(destinationPath);
                }
                catch (Exception exception) when (
                    exception is IOException
                    or UnauthorizedAccessException
                    or NotSupportedException)
                {
                    throw new UserDataBackupException(
                        "backup.original_cleanup_failed",
                        "A failed original copy could not be removed from staging.",
                        exception);
                }
            }

            throw;
        }
    }

    private static async Task<string> ComputeSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            });
        byte[] hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken);
        return Convert.ToHexString(hash);
    }

    private static void RejectReparseAncestors(string path, string errorCode)
    {
        try
        {
            if (HasReparsePoint(path))
            {
                throw new UserDataBackupException(
                    errorCode,
                    "The original backup path has a reparse-point ancestor.");
            }
        }
        catch (UserDataBackupException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new UserDataBackupException(
                errorCode,
                "The original backup path is unavailable.",
                exception);
        }
    }

    private static bool HasReparsePoint(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? volumeRoot = Path.GetPathRoot(fullPath);
        string? current = fullPath;
        while (current is not null)
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                if (File.GetAttributes(current)
                    .HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
            }

            if (volumeRoot is not null
                && StringComparer.OrdinalIgnoreCase.Equals(
                    Path.TrimEndingDirectorySeparator(current),
                    Path.TrimEndingDirectorySeparator(volumeRoot)))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }

        return false;
    }
}
