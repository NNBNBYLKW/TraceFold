using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class UserDataBackupSpaceDescriptorCollector
{
    public async Task<UserDataBackupDurableMember> CaptureAsync(
        string sourceDataRoot,
        string stagingDirectory,
        SpaceId expectedSpaceId,
        CancellationToken cancellationToken)
    {
        string sourceRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                sourceDataRoot,
                nameof(sourceDataRoot));
        string sourcePath =
            UserDataBackupOwnedPathPolicy.RequireContainedFile(
                sourceRoot,
                Path.Combine(
                    sourceRoot,
                    SpaceDescriptorContract.RelativeFileName),
                nameof(sourceDataRoot));
        RejectReparseAncestors(
            sourcePath,
            "backup.space_descriptor_reparse");
        if (!File.Exists(sourcePath))
        {
            throw new UserDataBackupException(
                "backup.space_descriptor_missing",
                "An assigned backup source must contain space.json.");
        }

        byte[] bytes = await ReadBoundedAsync(
            sourcePath,
            cancellationToken);
        SpaceDescriptor descriptor;
        try
        {
            descriptor = SpaceDescriptorCodec.Deserialize(bytes);
        }
        catch (InvalidDataException exception)
        {
            throw new UserDataBackupException(
                "backup.space_descriptor_invalid",
                "The source space.json is invalid.",
                exception);
        }

        if (descriptor.SpaceId != expectedSpaceId)
        {
            throw new UserDataBackupException(
                "backup.space_descriptor_identity",
                "The source space.json SpaceId does not match the request.");
        }

        string stagingRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                stagingDirectory,
                nameof(stagingDirectory));
        string destinationPath =
            UserDataBackupOwnedPathPolicy.RequireContainedFile(
                stagingRoot,
                Path.Combine(
                    stagingRoot,
                    UserDataBackupDurableStoredPath.SpaceDescriptor.Replace(
                        '/',
                        Path.DirectorySeparatorChar)),
                nameof(stagingDirectory));
        string? destinationDirectory = Path.GetDirectoryName(destinationPath)
            ?? throw new UserDataBackupException(
                "backup.space_descriptor_destination");
        RejectReparseAncestors(
            destinationDirectory,
            "backup.space_descriptor_destination_reparse");
        Directory.CreateDirectory(destinationDirectory);
        RejectReparseAncestors(
            destinationDirectory,
            "backup.space_descriptor_destination_reparse");
        await using (var destination = new FileStream(
            destinationPath,
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous
            }))
        {
            await destination.WriteAsync(bytes, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }

        byte[] written = await File.ReadAllBytesAsync(
            destinationPath,
            cancellationToken);
        if (!bytes.AsSpan().SequenceEqual(written))
        {
            throw new UserDataBackupException(
                "backup.space_descriptor_copy_identity",
                "The staged space.json bytes do not match the source.");
        }

        return new UserDataBackupDurableMember(
            UserDataBackupDurableRole.SpaceDescriptor,
            UserDataBackupDurableStoredPath.SpaceDescriptor,
            UserDataBackupDurableRestorePath.SpaceDescriptor,
            bytes.LongLength,
            SpaceDescriptorCodec.ComputeRawSha256(bytes));
    }

    private static async Task<byte[]> ReadBoundedAsync(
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
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            });
        if (stream.Length <= 0
            || stream.Length > SpaceDescriptorContract.MaximumByteLength)
        {
            throw new UserDataBackupException(
                "backup.space_descriptor_size");
        }

        byte[] bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        if (await stream.ReadAsync(
                new byte[1],
                cancellationToken) != 0)
        {
            throw new UserDataBackupException(
                "backup.space_descriptor_size");
        }

        return bytes;
    }

    private static void RejectReparseAncestors(
        string path,
        string errorCode)
    {
        try
        {
            if (HasReparsePoint(path))
            {
                throw new UserDataBackupException(
                    errorCode,
                    "The space descriptor path has a reparse-point ancestor.");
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
                "The space descriptor path is unavailable.",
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
