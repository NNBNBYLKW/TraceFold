using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Windows.Storage;
using Windows.System;

namespace TraceFold.Media.Desktop.Services;

public enum CreatedBackupFolderOpenOutcome
{
    Requested,
    Unavailable,
    Rejected,
    Failed
}

/// <summary>
/// Requested means Windows accepted the shell request. It does not prove that
/// an Explorer window was created, activated, or observed.
/// </summary>
public sealed record CreatedBackupFolderOpenResult(
    CreatedBackupFolderOpenOutcome Outcome,
    string? FailureCode = null);

public interface ICreatedBackupFolderOpener
{
    Task<CreatedBackupFolderOpenResult> OpenAsync(
        UserDataBackupCreationResult createdBackup,
        CancellationToken cancellationToken);
}

internal static class CreatedBackupFolderIdentity
{
    internal static bool MatchesCurrentHost(
        UserDataBackupManifest? manifest,
        DesktopSpaceIdentity hostIdentity)
    {
        if (manifest is null || hostIdentity is null)
            return false;

        if (hostIdentity.ManagedContext is { } managed)
        {
            return StringComparer.Ordinal.Equals(
                    manifest.SourceSpaceState,
                    "assigned")
                && StringComparer.Ordinal.Equals(
                    manifest.SourceSpaceId,
                    managed.SpaceId.ToString());
        }

        return StringComparer.Ordinal.Equals(
                manifest.SourceSpaceState,
                "legacy-unassigned")
            && manifest.SourceSpaceId is null;
    }
}

internal interface ICreatedBackupFolderHandle
{
    string Path { get; }
}

internal interface ICreatedBackupFolderPlatform
{
    Task<ICreatedBackupFolderHandle> GetFolderAsync(
        string backupDirectory,
        CancellationToken cancellationToken);

    Task<bool> LaunchFolderAsync(
        ICreatedBackupFolderHandle folder);
}

internal sealed class WindowsCreatedBackupFolderPlatform
    : ICreatedBackupFolderPlatform
{
    public async Task<ICreatedBackupFolderHandle> GetFolderAsync(
        string backupDirectory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StorageFolder folder =
            await StorageFolder.GetFolderFromPathAsync(backupDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        return new StorageFolderHandle(folder);
    }

    public async Task<bool> LaunchFolderAsync(
        ICreatedBackupFolderHandle folder)
    {
        if (folder is not StorageFolderHandle native)
        {
            throw new InvalidOperationException(
                "backup_folder.untrusted_storage_handle");
        }

        return await Launcher.LaunchFolderAsync(native.Folder);
    }

    private sealed class StorageFolderHandle(StorageFolder folder)
        : ICreatedBackupFolderHandle
    {
        internal StorageFolder Folder { get; } = folder;

        public string Path => Folder.Path;
    }
}

/// <summary>
/// Explicit user action only. The captured creation result is the sole path
/// authority; this service is separate from configured storage-usage roles.
/// It verifies the exact direct manifest.json, pins local directory/manifest
/// identity while the Windows folder object is acquired, and rechecks before
/// the final UI-operation gate. It never reads database/originals or executes
/// anything inside the folder. The original canonical volume directory and
/// manifest handle remain the identity baseline; only the path handed to
/// StorageFolder acquisition may use a DOS drive alias derived from and
/// revalidated against that pinned directory.
/// </summary>
internal sealed class WindowsCreatedBackupFolderOpener
    : ICreatedBackupFolderOpener
{
    internal const string ManifestFileName = "manifest.json";
    private const string UnavailableCode =
        "backup_folder.unavailable";
    private const string RejectedCode =
        "backup_folder.request_rejected";
    private const string FailedCode =
        "backup_folder.launch_failed";
    private const uint DirectoryAttribute = 0x10;
    private const uint ReparsePointAttribute = 0x400;
    private const int AttributeTagInformationClass = 9;
    private const uint FileReadAttributes = 0x80;
    private const uint ShareReadWriteDelete = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint DosNormalizedName = 0;
    private const uint VolumeGuidName = 1;
    private const int MaximumManifestBytes =
        UserDataBackupManifestJson.MaximumSerializedBytes;
    private readonly IRootIdentityProbe _rootIdentityProbe;
    private readonly DesktopSpaceIdentity _hostIdentity;
    private readonly IUiWriteGate _uiWrites;
    private readonly ICreatedBackupFolderPlatform _platform;
    private readonly Func<string, System.IO.FileAttributes> _readAttributes;
    private readonly Func<string, string> _resolveStorageFolderAlias;

    internal WindowsCreatedBackupFolderOpener(
        IRootIdentityProbe rootIdentityProbe,
        DesktopSpaceIdentity hostIdentity,
        IUiWriteGate uiWrites,
        ICreatedBackupFolderPlatform? platform = null,
        Func<string, System.IO.FileAttributes>? readAttributes = null,
        Func<string, string>? resolveStorageFolderAlias = null)
    {
        _rootIdentityProbe = rootIdentityProbe
            ?? throw new ArgumentNullException(nameof(rootIdentityProbe));
        _hostIdentity = hostIdentity
            ?? throw new ArgumentNullException(nameof(hostIdentity));
        _uiWrites = uiWrites
            ?? throw new ArgumentNullException(nameof(uiWrites));
        _platform = platform
            ?? new WindowsCreatedBackupFolderPlatform();
        _readAttributes = readAttributes
            ?? System.IO.File.GetAttributes;
        _resolveStorageFolderAlias = resolveStorageFolderAlias
            ?? ResolvePinnedDirectoryDosPath;
    }

    public async Task<CreatedBackupFolderOpenResult> OpenAsync(
        UserDataBackupCreationResult createdBackup,
        CancellationToken cancellationToken)
    {
        if (createdBackup is null)
            return Unavailable();

        string backupDirectory;
        string manifestPath;
        string expectedManifestSha256;
        Guid expectedBackupId;
        try
        {
            UserDataBackupManifest expected = createdBackup.Manifest;
            if (expected is null
                || expected.BackupId == Guid.Empty
                || !CreatedBackupFolderIdentity.MatchesCurrentHost(
                    expected,
                    _hostIdentity))
            {
                throw UnavailableException();
            }

            expectedBackupId = expected.BackupId;
            expectedManifestSha256 = RequireSha256(
                createdBackup.ManifestSha256);
            backupDirectory = RequireCanonicalLocalDirectory(
                createdBackup.BackupDirectory);
            manifestPath = RequireDirectManifestPath(
                backupDirectory,
                createdBackup.ManifestPath);
        }
        catch (Exception exception) when (IsValidationFailure(exception))
        {
            return Unavailable();
        }

        cancellationToken.ThrowIfCancellationRequested();
        RootIdentityProbeResult? pinnedDirectory = null;
        try
        {
            ValidateLocalDirectoryChain(backupDirectory);
            EnsureRegularNonReparseManifest(manifestPath);
            pinnedDirectory = RequirePinnedDirectory(backupDirectory);
            string expectedCanonicalManifest = Path.Combine(
                pinnedDirectory.Handle!.Snapshot.CanonicalPath,
                ManifestFileName);

            using SafeFileHandle manifestHandle =
                File.OpenHandle(
                    manifestPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
            ValidateManifestHandle(
                manifestHandle,
                expectedCanonicalManifest);
            await ValidateManifestContentAsync(
                manifestHandle,
                expectedManifestSha256,
                expectedBackupId,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            string storageFolderPath = ResolveStorageFolderPath(
                backupDirectory,
                pinnedDirectory);
            ICreatedBackupFolderHandle folder;
            try
            {
                folder = await _platform.GetFolderAsync(
                    storageFolderPath,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
                when (IsValidationFailure(exception))
            {
                return Unavailable();
            }
            catch (Exception)
            {
                return Unavailable();
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (folder is null
                || string.IsNullOrWhiteSpace(folder.Path))
            {
                return Unavailable();
            }

            string folderPath;
            try
            {
                folderPath = RequireCanonicalLocalDirectory(
                    folder.Path);
                ValidateLocalDirectoryChain(backupDirectory);
                ValidateLocalDirectoryChain(folderPath);
            }
            catch (Exception exception)
                when (IsValidationFailure(exception))
            {
                return Unavailable();
            }

            using RootIdentityProbeResult currentDirectory =
                RequirePinnedDirectory(backupDirectory);
            if (!SamePhysicalDirectory(
                    pinnedDirectory,
                    currentDirectory))
            {
                return Unavailable();
            }

            using RootIdentityProbeResult folderDirectory =
                RequirePinnedDirectory(folderPath);
            if (!SamePhysicalDirectory(
                    pinnedDirectory,
                    folderDirectory))
            {
                return Unavailable();
            }

            EnsureRegularNonReparseManifest(manifestPath);
            ValidateManifestHandle(
                manifestHandle,
                expectedCanonicalManifest);
            await ValidateManifestContentAsync(
                manifestHandle,
                expectedManifestSha256,
                expectedBackupId,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return await LaunchUnderUiGateAsync(
                folder,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
            when (IsValidationFailure(exception))
        {
            return Unavailable();
        }
        finally
        {
            pinnedDirectory?.Dispose();
        }
    }

    private async Task<CreatedBackupFolderOpenResult>
        LaunchUnderUiGateAsync(
            ICreatedBackupFolderHandle folder,
            CancellationToken cancellationToken)
    {
        IMediaOperationLease? lease = null;
        CancellationToken leaseToken = default;
        try
        {
            lease = _uiWrites.Begin(cancellationToken);
            leaseToken = lease.CancellationToken;
            if (cancellationToken.IsCancellationRequested
                || leaseToken.IsCancellationRequested)
            {
                return new(
                    CreatedBackupFolderOpenOutcome.Rejected,
                    RejectedCode);
            }

            bool accepted = await _platform.LaunchFolderAsync(folder);
            return accepted
                ? new(CreatedBackupFolderOpenOutcome.Requested)
                : Failed();
        }
        catch (MediaOperationRejectedException)
        {
            return new(
                CreatedBackupFolderOpenOutcome.Rejected,
                RejectedCode);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || leaseToken.IsCancellationRequested)
        {
            return new(
                CreatedBackupFolderOpenOutcome.Rejected,
                RejectedCode);
        }
        catch (Exception)
        {
            return Failed();
        }
        finally
        {
            if (lease is not null)
            {
                await lease.DisposeAsync();
            }
        }
    }

    private static string RequireCanonicalLocalDirectory(
        string? path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path)
            || path.Contains('\0'))
        {
            throw UnavailableException();
        }

        string trimmed = Path.TrimEndingDirectorySeparator(path);
        string full = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(path));
        if (!PathEquals(trimmed, full))
            throw UnavailableException();

        bool drive = full.Length >= 3
            && char.IsAsciiLetter(full[0])
            && full[1] == ':'
            && full[2] is '\\' or '/';
        bool volume = full.StartsWith(
            @"\\?\Volume{",
            StringComparison.OrdinalIgnoreCase);
        if (!drive && !volume)
            throw UnavailableException();

        if (drive)
        {
            string root = Path.GetPathRoot(full)
                ?? throw UnavailableException();
            DriveType type = new DriveInfo(root).DriveType;
            if (type is DriveType.Network
                or DriveType.NoRootDirectory
                or DriveType.Unknown)
            {
                throw UnavailableException();
            }
        }

        string pathRoot = Path.GetPathRoot(full)
            ?? throw UnavailableException();
        if (PathEquals(full, pathRoot))
            throw UnavailableException();
        return full;
    }

    private static string RequireDirectManifestPath(
        string backupDirectory,
        string? manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath)
            || !Path.IsPathFullyQualified(manifestPath)
            || manifestPath.Contains('\0'))
        {
            throw UnavailableException();
        }

        string trimmed = Path.TrimEndingDirectorySeparator(manifestPath);
        string full = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(manifestPath));
        if (!PathEquals(trimmed, full)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFileName(full),
                ManifestFileName)
            || !PathEquals(
                Path.GetDirectoryName(full)
                    ?? string.Empty,
                backupDirectory))
        {
            throw UnavailableException();
        }

        return Path.Combine(backupDirectory, ManifestFileName);
    }

    private static string RequireSha256(string? value)
    {
        if (value is not { Length: 64 }
            || !value.All(Uri.IsHexDigit))
        {
            throw UnavailableException();
        }

        return value.ToUpperInvariant();
    }

    private RootIdentityProbeResult RequirePinnedDirectory(
        string directoryPath)
    {
        RootIdentityProbeResult result =
            _rootIdentityProbe.Probe(directoryPath);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is not { } handle
            || !handle.Snapshot.AncestryVerified)
        {
            result.Dispose();
            throw UnavailableException();
        }

        return result;
    }

    private string ResolveStorageFolderPath(
        string backupDirectory,
        RootIdentityProbeResult pinnedDirectory)
    {
        if (!backupDirectory.StartsWith(
                @"\\?\Volume{",
                StringComparison.OrdinalIgnoreCase))
        {
            return backupDirectory;
        }

        if (pinnedDirectory.Handle is not { } pinnedHandle)
            throw UnavailableException();

        string alias = _resolveStorageFolderAlias(
            pinnedHandle.Snapshot.CanonicalPath);
        string drivePath = RequireCanonicalDriveDirectory(alias);
        ValidateLocalDirectoryChain(drivePath);
        using RootIdentityProbeResult aliasDirectory =
            RequirePinnedDirectory(drivePath);
        if (!SamePhysicalDirectory(pinnedDirectory, aliasDirectory))
            throw UnavailableException();
        return drivePath;
    }

    private static string ResolvePinnedDirectoryDosPath(
        string canonicalDirectory)
    {
        string normalized = RequireCanonicalLocalDirectory(canonicalDirectory);
        using SafeFileHandle handle = OpenDirectoryHandle(normalized);
        ValidateDirectoryHandle(handle);
        var buffer = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(
            handle,
            buffer,
            (uint)buffer.Capacity,
            DosNormalizedName);
        if (length == 0 || length >= buffer.Capacity)
            throw UnavailableException();
        string path = buffer.ToString();
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path[4..];
        return RequireCanonicalDriveDirectory(path);
    }

    private static string RequireCanonicalDriveDirectory(string? path)
    {
        string full = RequireCanonicalLocalDirectory(path);
        if (full.Length < 3
            || !char.IsAsciiLetter(full[0])
            || full[1] != ':'
            || full[2] is not ('\\' or '/'))
        {
            throw UnavailableException();
        }

        return full;
    }

    private static SafeFileHandle OpenDirectoryHandle(string path)
    {
        SafeFileHandle handle = CreateFileW(
            path,
            FileReadAttributes,
            ShareReadWriteDelete,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw UnavailableException();
        }

        return handle;
    }

    private static void ValidateDirectoryHandle(SafeFileHandle handle)
    {
        if (handle.IsClosed
            || handle.IsInvalid
            || !GetFileInformationByHandleEx(
                handle,
                AttributeTagInformationClass,
                out FileAttributeTagInfo info,
                8)
            || (info.FileAttributes & DirectoryAttribute) == 0
            || (info.FileAttributes & ReparsePointAttribute) != 0)
        {
            throw UnavailableException();
        }
    }

    private static bool SamePhysicalDirectory(
        RootIdentityProbeResult expected,
        RootIdentityProbeResult actual)
    {
        if (expected.State
                != RootIdentityProbeState.VerifiedExistingDirectory
            || actual.State
                != RootIdentityProbeState.VerifiedExistingDirectory
            || expected.Handle is not { } expectedHandle
            || actual.Handle is not { } actualHandle)
        {
            return false;
        }

        RootIdentitySnapshot left = expectedHandle.Snapshot;
        RootIdentitySnapshot right = actualHandle.Snapshot;
        return left.AncestryVerified
            && right.AncestryVerified
            && left.Identity == right.Identity
            && PathEquals(left.CanonicalPath, right.CanonicalPath);
    }

    private void ValidateLocalDirectoryChain(string path)
    {
        string normalized = RequireCanonicalLocalDirectory(path);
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

    private void EnsureDirectoryWithoutReparse(string path)
    {
        System.IO.FileAttributes attributes =
            _readAttributes(path);
        if ((attributes & System.IO.FileAttributes.Directory) == 0
            || (attributes
                & System.IO.FileAttributes.ReparsePoint) != 0)
        {
            throw UnavailableException();
        }
    }

    private void EnsureRegularNonReparseManifest(string path)
    {
        System.IO.FileAttributes attributes =
            _readAttributes(path);
        if ((attributes & System.IO.FileAttributes.Directory) != 0
            || (attributes
                & System.IO.FileAttributes.ReparsePoint) != 0)
        {
            throw UnavailableException();
        }
    }

    private static void ValidateManifestHandle(
        SafeFileHandle handle,
        string expectedCanonicalManifestPath)
    {
        if (handle.IsClosed
            || handle.IsInvalid
            || !GetFileInformationByHandleEx(
                handle,
                AttributeTagInformationClass,
                out FileAttributeTagInfo info,
                8)
            || (info.FileAttributes
                & (DirectoryAttribute | ReparsePointAttribute)) != 0)
        {
            throw UnavailableException();
        }

        var buffer = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(
            handle,
            buffer,
            (uint)buffer.Capacity,
            VolumeGuidName);
        if (length == 0 || length >= buffer.Capacity)
            throw UnavailableException();
        if (!PathEquals(
                buffer.ToString(),
                expectedCanonicalManifestPath))
        {
            throw UnavailableException();
        }
    }

    private async Task ValidateManifestContentAsync(
        SafeFileHandle handle,
        string expectedSha256,
        Guid expectedBackupId,
        CancellationToken cancellationToken)
    {
        long length = RandomAccess.GetLength(handle);
        if (length <= 0 || length > MaximumManifestBytes)
            throw UnavailableException();

        byte[] bytes = new byte[checked((int)length)];
        int total = 0;
        while (total < bytes.Length)
        {
            int read = await RandomAccess.ReadAsync(
                handle,
                bytes.AsMemory(total),
                total,
                cancellationToken);
            if (read <= 0)
                throw UnavailableException();
            total += read;
        }

        byte[] trailing = new byte[1];
        if (await RandomAccess.ReadAsync(
                handle,
                trailing,
                length,
                cancellationToken) != 0)
        {
            throw UnavailableException();
        }

        byte[] actualHash = SHA256.HashData(bytes);
        byte[] expectedHash = Convert.FromHexString(expectedSha256);
        if (!CryptographicOperations.FixedTimeEquals(
                actualHash,
                expectedHash))
        {
            throw UnavailableException();
        }

        UserDataBackupManifest manifest =
            UserDataBackupManifestJson.Deserialize(bytes);
        if (manifest.BackupId != expectedBackupId
            || !CreatedBackupFolderIdentity.MatchesCurrentHost(
                manifest,
                _hostIdentity))
        {
            throw UnavailableException();
        }
    }

    private static bool PathEquals(string left, string right) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(left),
            Path.TrimEndingDirectorySeparator(right));

    private static bool IsValidationFailure(Exception exception) =>
        exception is CreatedBackupFolderUnavailableException
            or ArgumentException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or PathTooLongException
            or FileNotFoundException
            or DirectoryNotFoundException
            or System.Text.Json.JsonException
            or CryptographicException
            or System.ComponentModel.Win32Exception
            or COMException;

    private static CreatedBackupFolderOpenResult Unavailable() =>
        new(
            CreatedBackupFolderOpenOutcome.Unavailable,
            UnavailableCode);

    private static CreatedBackupFolderOpenResult Failed() =>
        new(
            CreatedBackupFolderOpenOutcome.Failed,
            FailedCode);

    private static CreatedBackupFolderUnavailableException
        UnavailableException() =>
        new();

    private sealed class CreatedBackupFolderUnavailableException()
        : IOException(UnavailableCode);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [DllImport(
        "kernel32.dll",
        EntryPoint = "GetFileInformationByHandleEx",
        ExactSpelling = true,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int fileInformationClass,
        out FileAttributeTagInfo information,
        uint bufferSize);

    [DllImport(
        "kernel32.dll",
        CharSet = CharSet.Unicode,
        ExactSpelling = true,
        SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport(
        "kernel32.dll",
        EntryPoint = "GetFinalPathNameByHandleW",
        CharSet = CharSet.Unicode,
        ExactSpelling = true,
        SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle file,
        StringBuilder buffer,
        uint bufferLength,
        uint flags);
}
