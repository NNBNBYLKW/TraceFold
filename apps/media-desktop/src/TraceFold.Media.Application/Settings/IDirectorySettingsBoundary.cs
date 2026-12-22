namespace TraceFold.Media.Application.Settings;

/// <summary>
/// Checks the configured write roots before any writable probe. A successful
/// result may replace aliases with canonical folders. Retain the check until
/// the probe or store operation completes; disposal releases identity guards.
/// </summary>
public interface IDirectorySettingsBoundary
{
    DirectorySettingsBoundaryCheck Check(
        LibraryFolders folders,
        CancellationToken cancellationToken);
}

public sealed class DirectorySettingsBoundaryCheck : IDisposable
{
    private IDisposable? _guard;

    public DirectorySettingsBoundaryCheck(DirectorySettingsResult result, IDisposable? guard = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        Result = result;
        _guard = guard;
    }

    public DirectorySettingsResult Result { get; }

    public void Dispose() => Interlocked.Exchange(ref _guard, null)?.Dispose();
}
