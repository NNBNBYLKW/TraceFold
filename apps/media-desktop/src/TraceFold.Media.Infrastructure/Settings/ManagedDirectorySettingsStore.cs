using TraceFold.Media.Application.Settings;

namespace TraceFold.Media.Infrastructure.Settings;

/// <summary>
/// Guards every settings load used by background consumers as well as every save.
/// Construction is inert. Missing/unconfigured folders are not initialized here.
/// </summary>
public sealed class ManagedDirectorySettingsStore : IDirectorySettingsStore
{
    private readonly IDirectorySettingsStore _inner;
    private readonly IDirectorySettingsBoundary _boundary;

    public ManagedDirectorySettingsStore(IDirectorySettingsStore inner, IDirectorySettingsBoundary boundary)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(boundary);
        _inner = inner;
        _boundary = boundary;
    }

    public async Task<LibraryFolders?> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LibraryFolders? folders = await _inner.LoadAsync(cancellationToken);
        if (folders is null || (string.IsNullOrWhiteSpace(folders.InboxDirectory)
            && string.IsNullOrWhiteSpace(folders.LibraryDirectory)
            && string.IsNullOrWhiteSpace(folders.WorkDirectory)))
        {
            return null;
        }
        using DirectorySettingsBoundaryCheck check = _boundary.Check(folders, cancellationToken);
        return RequireFolders(check);
    }

    public async Task SaveAsync(LibraryFolders folders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folders);
        cancellationToken.ThrowIfCancellationRequested();
        using DirectorySettingsBoundaryCheck check = _boundary.Check(folders, cancellationToken);
        await _inner.SaveAsync(RequireFolders(check), cancellationToken);
    }

    private static LibraryFolders RequireFolders(DirectorySettingsBoundaryCheck check)
    {
        if (check.Result.Succeeded && check.Result.Folders is { } folders)
        {
            return folders;
        }
        throw new ManagedDirectorySettingsException(check.Result.Errors.FirstOrDefault()
            ?? new SettingsError("directory.managed_identity_unknown", "root", "托管空间目录身份未知。"));
    }
}
