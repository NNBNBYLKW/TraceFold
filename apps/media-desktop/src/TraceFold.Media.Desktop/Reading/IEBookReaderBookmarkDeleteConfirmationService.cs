namespace TraceFold.Media.Desktop.Reading;

public sealed record EBookReaderBookmarkDeletePrompt(
    string BookTitle,
    string BookmarkLabel,
    string PositionText);

public interface IEBookReaderBookmarkDeleteConfirmationService
{
    Task<bool> ConfirmAsync(
        EBookReaderBookmarkDeletePrompt prompt,
        CancellationToken cancellationToken);
}

internal sealed class UnavailableEBookReaderBookmarkDeleteConfirmationService
    : IEBookReaderBookmarkDeleteConfirmationService
{
    public Task<bool> ConfirmAsync(
        EBookReaderBookmarkDeletePrompt prompt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }
}
