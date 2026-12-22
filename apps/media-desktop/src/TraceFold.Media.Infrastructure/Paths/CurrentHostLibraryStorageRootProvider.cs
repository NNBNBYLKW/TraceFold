using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Paths;

/// <summary>Current-Host path observation only; the returned path is not a grant.</summary>
public sealed class CurrentHostLibraryStorageRootProvider(
    IDirectorySettingsStore settingsStore,
    IRootClaimLease? managedLease = null) : ILibraryStorageRootProvider
{
    private readonly IDirectorySettingsStore _settingsStore =
        settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
    private readonly IRootClaimLease? _managedLease = managedLease;

    public async ValueTask<string?> GetRootDirectoryAsync(
        LibraryStorageRoot root,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return root switch
        {
            LibraryStorageRoot.Library =>
                (await _settingsStore.LoadAsync(cancellationToken)
                    .ConfigureAwait(false))?.LibraryDirectory,
            LibraryStorageRoot.Software when
                _managedLease?.Context is { } context =>
                Path.GetFullPath(Path.Combine(
                    context.DataRoot.CanonicalPath,
                    SpaceDescriptorContract.SoftwareDirectory)),
            LibraryStorageRoot.Software => null,
            _ => throw new ArgumentOutOfRangeException(nameof(root))
        };
    }
}
