using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Desktop.Services;

public sealed record ManagedSpaceRenameNameRequest(
    string CurrentSpaceName,
    SpaceId CurrentSpaceId,
    string TargetDisplayName,
    SpaceId TargetSpaceId,
    string TargetRoot);

public interface IManagedSpaceRenameDialogService
{
    Task<string?> PromptDisplayNameAsync(
        ManagedSpaceRenameNameRequest request,
        CancellationToken cancellationToken);

    Task<bool> ConfirmRenameAsync(
        ManagedSpaceRenamePreview preview,
        string currentSpaceName,
        CancellationToken cancellationToken);

    Task<bool> ConfirmRecoveryAsync(
        ManagedSpaceRenameRecoveryPreview preview,
        string currentSpaceName,
        CancellationToken cancellationToken);
}
