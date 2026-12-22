using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Desktop.Dialogs;

public interface ILibraryLifecycleActionDialogService
{
    Task<bool> ConfirmAsync(
        LibraryLifecyclePreview preview,
        string displayName,
        string actualFilename,
        CancellationToken cancellationToken);
}
