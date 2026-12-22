namespace TraceFold.Media.Application.Settings;

/// <summary>
/// Invoked only by the settings consumer after it has loaded or persisted the
/// current directory settings. Implementations must be backed by the same live,
/// already-minted writer session; reserve/verify the exact library root into that
/// session's current used-root union under the global coordination lock; and
/// retain a private role identity/epoch for later descendant admission.
/// This call is not a grant from a caller-supplied path or data DTO.
/// </summary>
public interface ICurrentLibraryRootRoleBinder
{
    ValueTask BindCurrentLibraryRootAsync(
        string configuredLibraryDirectory,
        CancellationToken cancellationToken);
}
