using TraceFold.Media.Desktop.Lifecycle;

namespace TraceFold.Media.Desktop.Reading;

public interface IEBookReaderShutdown
{
    Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken);
}

public sealed class EBookPdfReaderShutdown(
    EBookPdfReaderViewModel reader) : IEBookReaderShutdown
{
    public Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken) =>
        reader.CloseForShutdownAsync(cancellationToken);
}

public sealed class CompositeReaderShutdown(
    IComicReaderShutdown comicReader,
    IEBookReaderShutdown ebookReader) : IComicReaderShutdown
{
    public async Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool ebookClosed = false;
        Exception? firstFailure = null;
        try
        {
            ebookClosed = await ebookReader.CloseForShutdownAsync(
                cancellationToken);
        }
        catch (Exception exception)
        {
            firstFailure = exception;
        }

        bool comicClosed = false;
        try
        {
            comicClosed = await comicReader.CloseForShutdownAsync(
                cancellationToken);
        }
        catch (Exception exception)
        {
            firstFailure ??= exception;
        }

        if (firstFailure is not null)
            throw firstFailure;
        return ebookClosed && comicClosed;
    }
}
