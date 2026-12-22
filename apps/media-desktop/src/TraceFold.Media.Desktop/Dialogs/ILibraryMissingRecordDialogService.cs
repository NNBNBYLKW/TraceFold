using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Dialogs;

public interface ILibraryMissingRecordDialogService
{
    Task<bool> ConfirmRemovalAsync(
        LibraryMissingRecordDto record,
        CancellationToken cancellationToken);

    Task<bool> ConfirmReassociationAsync(
        LibraryMissingReassociationProposal proposal,
        CancellationToken cancellationToken);
}
