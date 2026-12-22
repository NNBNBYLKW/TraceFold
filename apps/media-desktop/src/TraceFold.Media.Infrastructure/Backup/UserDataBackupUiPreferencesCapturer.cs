using System.Security.Cryptography;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Preferences;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class UserDataBackupUiPreferencesCapturer
{
    private const long MaximumPreferencesBytes = 64 * 1024;

    public async Task<UserDataBackupUiPreferencesManifest> CaptureAsync(
        string sourceDataRoot,
        string stagingDirectory,
        CancellationToken cancellationToken)
    {
        string sourceRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                sourceDataRoot,
                nameof(sourceDataRoot));
        string stagingRoot =
            UserDataBackupOwnedPathPolicy.RequireNormalizedRoot(
                stagingDirectory,
                nameof(stagingDirectory));
        string sourcePath =
            UserDataBackupOwnedPathPolicy.RequireContainedFile(
                sourceRoot,
                Path.Combine(
                    sourceRoot,
                    UiPreferencesContract.RelativeFileName),
                nameof(sourceDataRoot));
        RejectReparseAncestors(
            sourcePath,
            "backup.ui_preferences_source_reparse");

        byte[] bytes;
        try
        {
            await using var stream = new FileStream(
                sourcePath,
                new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.ReadWrite | FileShare.Delete,
                    Options = FileOptions.Asynchronous
                        | FileOptions.SequentialScan
                });
            if (stream.Length > MaximumPreferencesBytes)
            {
                return Unavailable(
                    UserDataBackupUiPreferencesState.Oversized,
                    "ui_preferences.too_large");
            }

            var buffer = new byte[MaximumPreferencesBytes + 1];
            int total = 0;
            while (total < buffer.Length)
            {
                int read = await stream.ReadAsync(
                    buffer.AsMemory(total, buffer.Length - total),
                    cancellationToken);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            if (total > MaximumPreferencesBytes)
            {
                return Unavailable(
                    UserDataBackupUiPreferencesState.Oversized,
                    "ui_preferences.too_large");
            }

            bytes = buffer[..total];
        }
        catch (Exception exception) when (
            exception is FileNotFoundException
            or DirectoryNotFoundException)
        {
            return new UserDataBackupUiPreferencesManifest(
                UserDataBackupUiPreferencesStoredPath.RelativePath,
                UserDataBackupUiPreferencesState.Missing,
                UserDataBackupUiPreferencesValidity.Defaults,
                ByteLength: null,
                Sha256: null,
                ErrorCode: "ui_preferences.missing");
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return Unavailable(
                UserDataBackupUiPreferencesState.Unreadable,
                "ui_preferences.unreadable");
        }

        string validity;
        string? errorCode;
        switch (UiPreferencesDocumentCodec.Classify(bytes))
        {
            case UiPreferencesDocumentClassification.Valid:
                validity = UserDataBackupUiPreferencesValidity.Valid;
                errorCode = null;
                break;
            case UiPreferencesDocumentClassification.UnsupportedSchema:
                validity = UserDataBackupUiPreferencesValidity.Unsupported;
                errorCode = "ui_preferences.unsupported_schema";
                break;
            default:
                validity = UserDataBackupUiPreferencesValidity.Invalid;
                errorCode = "ui_preferences.invalid";
                break;
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
        string destinationPath =
            UserDataBackupOwnedPathPolicy.RequireContainedFile(
                stagingRoot,
                Path.Combine(
                    stagingRoot,
                    UserDataBackupUiPreferencesStoredPath.RelativePath
                        .Replace(
                            '/',
                            Path.DirectorySeparatorChar)),
                nameof(stagingDirectory));
        string? destinationDirectory =
            Path.GetDirectoryName(destinationPath)
            ?? throw new UserDataBackupException(
                "backup.ui_preferences_destination");
        RejectReparseAncestors(
            destinationDirectory,
            "backup.ui_preferences_destination_reparse");
        Directory.CreateDirectory(destinationDirectory);
        RejectReparseAncestors(
            destinationDirectory,
            "backup.ui_preferences_destination_reparse");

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
            await destination.WriteAsync(bytes, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException)
        {
            throw new UserDataBackupException(
                "backup.ui_preferences_copy",
                "The UI preferences file could not be copied.",
                exception);
        }

        byte[] copiedBytes = await File.ReadAllBytesAsync(
            destinationPath,
            cancellationToken);
        if (copiedBytes.Length != bytes.Length
            || !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(copiedBytes),
                SHA256.HashData(bytes)))
        {
            throw new UserDataBackupException(
                "backup.ui_preferences_copy_verify");
        }

        return new UserDataBackupUiPreferencesManifest(
            UserDataBackupUiPreferencesStoredPath.RelativePath,
            UserDataBackupUiPreferencesState.Included,
            validity,
            bytes.LongLength,
            sha256,
            errorCode);
    }

    private static UserDataBackupUiPreferencesManifest Unavailable(
        string state,
        string errorCode) =>
        new(
            UserDataBackupUiPreferencesStoredPath.RelativePath,
            state,
            UserDataBackupUiPreferencesValidity.Unknown,
            ByteLength: null,
            Sha256: null,
            errorCode);

    private static void RejectReparseAncestors(string path, string errorCode)
    {
        try
        {
            if (HasReparsePoint(path))
            {
                throw new UserDataBackupException(
                    errorCode,
                    "The UI preferences path has a reparse-point ancestor.");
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
                "The UI preferences path is unavailable.",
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
