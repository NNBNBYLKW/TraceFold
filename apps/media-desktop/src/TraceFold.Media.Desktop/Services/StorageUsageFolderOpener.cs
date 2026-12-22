using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.StorageUsage;
using Windows.Storage;
using Windows.System;

namespace TraceFold.Media.Desktop.Services;

public enum StorageUsageFolderOpenOutcome
{
    Opened,
    Unavailable,
    Rejected,
    Failed
}

public sealed record StorageUsageFolderOpenResult(
    StorageUsageFolderOpenOutcome Outcome,
    StorageUsageRole Role,
    string? FailureCode = null);

public interface IStorageUsageFolderOpener
{
    Task<StorageUsageFolderOpenResult> OpenAsync(
        StorageUsageRole role,
        string expectedPath,
        CancellationToken cancellationToken);
}

/// <summary>
/// Explicit user action only. A row path is used to detect a stale row, never
/// as launch authority: the current Host provider must still return the same
/// configured directory immediately before the final UI-operation gate.
/// </summary>
public sealed class WindowsStorageUsageFolderOpener(
    IStorageUsageTargetProvider targets,
    IUiWriteGate uiWrites) : IStorageUsageFolderOpener
{
    private const string UnavailableCode =
        "storage_usage.folder_unavailable";
    private const string RejectedCode =
        "storage_usage.folder_open_rejected";
    private const string FailedCode =
        "storage_usage.folder_launch_failed";
    private readonly IStorageUsageTargetProvider _targets =
        targets ?? throw new ArgumentNullException(nameof(targets));
    private readonly IUiWriteGate _uiWrites =
        uiWrites ?? throw new ArgumentNullException(nameof(uiWrites));

    public async Task<StorageUsageFolderOpenResult> OpenAsync(
        StorageUsageRole role,
        string expectedPath,
        CancellationToken cancellationToken)
    {
        if (!IsDirectoryRole(role))
        {
            return Unavailable(role);
        }

        string expected;
        try
        {
            expected = NormalizeTrustedLocalPath(expectedPath);
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return Unavailable(role);
        }

        StorageFolder folder;
        string firstApprovedPath;
        try
        {
            firstApprovedPath = await ResolveCurrentDirectoryAsync(
                role,
                expected,
                cancellationToken);
            folder = await StorageFolder.GetFolderFromPathAsync(
                firstApprovedPath);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return Unavailable(role);
        }
        catch (Exception)
        {
            return Failed(role);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // StorageFolder resolution is asynchronous. Re-resolve the same Host
        // provider and row identity after it returns, before admitting the
        // final launch under the shared UI-operation gate.
        string secondApprovedPath;
        try
        {
            secondApprovedPath = await ResolveCurrentDirectoryAsync(
                role,
                expected,
                cancellationToken);
            if (!PathEquals(firstApprovedPath, secondApprovedPath))
            {
                return Unavailable(role);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return Unavailable(role);
        }
        catch (Exception)
        {
            return Failed(role);
        }

        try
        {
            // Final metadata check is complete before holding the short
            // shutdown/migration handoff gate.
            ValidateDirectoryChain(secondApprovedPath);
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return Unavailable(role);
        }
        catch (Exception)
        {
            return Failed(role);
        }

        IMediaOperationLease? lease = null;
        try
        {
            // This is the final admission gate. It closes during shutdown and
            // root migration and supplies the shared cancellation lease.
            lease = _uiWrites.Begin(cancellationToken);
            CancellationToken operationToken = lease.CancellationToken;
            operationToken.ThrowIfCancellationRequested();

            bool launched = await Launcher.LaunchFolderAsync(folder);
            return launched
                ? new(StorageUsageFolderOpenOutcome.Opened, role)
                : Failed(role);
        }
        catch (MediaOperationRejectedException)
        {
            return new(
                StorageUsageFolderOpenOutcome.Rejected,
                role,
                RejectedCode);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || lease?.CancellationToken.IsCancellationRequested == true)
        {
            return new(
                StorageUsageFolderOpenOutcome.Rejected,
                role,
                RejectedCode);
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return Unavailable(role);
        }
        catch (Exception)
        {
            return Failed(role);
        }
        finally
        {
            if (lease is not null)
            {
                await lease.DisposeAsync();
            }
        }
    }

    private async Task<string> ResolveCurrentDirectoryAsync(
        StorageUsageRole role,
        string expectedPath,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<StorageUsageTarget> all =
            await _targets.LoadCurrentAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        StorageUsageTarget[] matches = all
            .Where(target => target.Role == role)
            .ToArray();
        if (matches.Length != 1)
        {
            throw UnavailableException();
        }

        StorageUsageTarget target = matches[0];
        if (target.Kind != StorageUsageTargetKind.Directory
            || target.State != StorageUsageTargetState.Configured
            || string.IsNullOrWhiteSpace(target.FullPath))
        {
            throw UnavailableException();
        }

        string currentPath = NormalizeTrustedLocalPath(target.FullPath);
        if (!PathEquals(currentPath, expectedPath))
        {
            throw UnavailableException();
        }

        ValidateDirectoryChain(currentPath);
        return currentPath;
    }

    private static void ValidateDirectoryChain(string path)
    {
        string normalized = NormalizeTrustedLocalPath(path);
        string root = Path.GetPathRoot(normalized)
            ?? throw UnavailableException();
        string current = root;
        EnsureDirectoryWithoutReparse(current);

        string relative = normalized[root.Length..];
        foreach (string part in relative.Split(
                     [Path.DirectorySeparatorChar,
                         Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            EnsureDirectoryWithoutReparse(current);
        }
    }

    private static void EnsureDirectoryWithoutReparse(string path)
    {
        System.IO.FileAttributes attributes =
            System.IO.File.GetAttributes(path);
        if ((attributes & System.IO.FileAttributes.Directory) == 0
            || (attributes
                & System.IO.FileAttributes.ReparsePoint) != 0)
        {
            throw UnavailableException();
        }
    }

    private static string NormalizeTrustedLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path)
            || path.Contains('\0'))
        {
            throw UnavailableException();
        }

        bool drive = path.Length >= 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && path[2] is '/' or '\\';
        bool volume = path.StartsWith(
            @"\\?\Volume{",
            StringComparison.OrdinalIgnoreCase);
        if (!drive && !volume)
        {
            throw UnavailableException();
        }

        string normalized = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(path));
        if (drive)
        {
            string root = Path.GetPathRoot(normalized)
                ?? throw UnavailableException();
            DriveType type = new DriveInfo(root).DriveType;
            if (type is DriveType.Network
                or DriveType.NoRootDirectory
                or DriveType.Unknown)
            {
                throw UnavailableException();
            }
        }

        return normalized;
    }

    private static bool PathEquals(string left, string right) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(left),
            Path.TrimEndingDirectorySeparator(right));

    private static bool IsDirectoryRole(StorageUsageRole role) =>
        role is StorageUsageRole.Inbox
            or StorageUsageRole.Library
            or StorageUsageRole.Work
            or StorageUsageRole.Logs
            or StorageUsageRole.Software
            or StorageUsageRole.Cache;

    private static bool IsUnavailable(Exception exception) =>
        exception is StorageUsageFolderUnavailableException
            or ArgumentException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or PathTooLongException
            or FileNotFoundException
            or DirectoryNotFoundException;

    private static StorageUsageFolderOpenResult Unavailable(
        StorageUsageRole role) =>
        new(StorageUsageFolderOpenOutcome.Unavailable, role, UnavailableCode);

    private static StorageUsageFolderOpenResult Failed(
        StorageUsageRole role) =>
        new(StorageUsageFolderOpenOutcome.Failed, role, FailedCode);

    private static StorageUsageFolderUnavailableException
        UnavailableException() =>
        new();

    private sealed class StorageUsageFolderUnavailableException()
        : IOException("storage_usage.folder_unavailable");
}
