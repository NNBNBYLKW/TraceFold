using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.StorageUsage;

namespace TraceFold.Media.Infrastructure.Paths;

/// <summary>
/// Projects paths already bound to the current Host. The returned DTO is an
/// observation target, not a filesystem or writer capability.
/// </summary>
public sealed class CurrentHostStorageUsageTargetProvider(
    IAppDataPathProvider pathProvider,
    IDirectorySettingsStore settingsStore,
    IRootClaimLease? managedLease = null) : IStorageUsageTargetProvider
{
    public async Task<IReadOnlyList<StorageUsageTarget>> LoadCurrentAsync(
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pathProvider);
        ArgumentNullException.ThrowIfNull(settingsStore);
        cancellationToken.ThrowIfCancellationRequested();
        AppDataPaths appPaths = pathProvider.GetPaths();
        LibraryFolders? folders = null;
        bool folderSettingsKnown = true;
        try
        {
            folders = await settingsStore.LoadAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            folderSettingsKnown = false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        SpaceContext? managedContext = managedLease?.Context;
        string root = managedContext?.DataRoot.CanonicalPath
            ?? appPaths.RootDirectory;
        string databasePath = managedContext is null
            ? appPaths.DatabasePath
            : Path.Combine(
                root,
                SpaceDescriptorContract.DatabaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));
        string logsPath = managedContext is null
            ? appPaths.LogsDirectory
            : Path.Combine(root, SpaceDescriptorContract.LogsDirectory);
        var targets = new List<StorageUsageTarget>(9)
        {
            Folder(
                StorageUsageRole.Inbox,
                folders?.InboxDirectory,
                folderSettingsKnown),
            Folder(
                StorageUsageRole.Library,
                folders?.LibraryDirectory,
                folderSettingsKnown),
            Folder(
                StorageUsageRole.Work,
                folders?.WorkDirectory,
                folderSettingsKnown),
            Folder(StorageUsageRole.Logs, logsPath, true),
            managedContext is null
                ? NotConfigured(StorageUsageRole.Software)
                : Folder(
                    StorageUsageRole.Software,
                    Path.Combine(
                        root,
                        SpaceDescriptorContract.SoftwareDirectory),
                    true),
            managedContext is null
                ? NotConfigured(StorageUsageRole.Cache)
                : Folder(
                    StorageUsageRole.Cache,
                    Path.Combine(root, SpaceDescriptorContract.CacheDirectory),
                    true),
            File(StorageUsageRole.Database, databasePath),
            File(
                StorageUsageRole.DatabaseWal,
                databasePath + "-wal"),
            File(
                StorageUsageRole.DatabaseShm,
                databasePath + "-shm")
        };
        cancellationToken.ThrowIfCancellationRequested();
        return targets.AsReadOnly();
    }

    private static StorageUsageTarget Folder(
        StorageUsageRole role,
        string? path,
        bool known) =>
        Target(role, StorageUsageTargetKind.Directory, path, known);

    private static StorageUsageTarget File(
        StorageUsageRole role,
        string path) =>
        Target(role, StorageUsageTargetKind.File, path, true);

    private static StorageUsageTarget Target(
        StorageUsageRole role,
        StorageUsageTargetKind kind,
        string? path,
        bool known)
    {
        if (!known)
        {
            return new(role, kind, path, StorageUsageTargetState.Unknown);
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return new(
                role,
                kind,
                null,
                StorageUsageTargetState.NotConfigured);
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return new(
                role,
                kind,
                path,
                StorageUsageTargetState.Unknown);
        }

        try
        {
            return new(
                role,
                kind,
                Path.GetFullPath(path),
                StorageUsageTargetState.Configured);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return new(
                role,
                kind,
                path,
                StorageUsageTargetState.Unknown);
        }
    }

    private static StorageUsageTarget NotConfigured(
        StorageUsageRole role) =>
        new(
            role,
            StorageUsageTargetKind.Directory,
            null,
            StorageUsageTargetState.NotConfigured);
}
