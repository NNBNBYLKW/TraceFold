namespace TraceFold.Media.Desktop.Reading;

internal sealed class EBookBookmarkOpenScope : IDisposable
{
    private readonly CancellationTokenSource _searchCancellation;
    private CancellationTokenSource? _readerCancellation;
    private int _disposed;

    public EBookBookmarkOpenScope(CancellationToken pageCancellation)
    {
        _searchCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                pageCancellation);
    }

    public CancellationToken SearchToken => _searchCancellation.Token;

    public CancellationToken BeginReaderOpen()
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        var cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(SearchToken);
        CancellationTokenSource? previous =
            Interlocked.CompareExchange(
                ref _readerCancellation,
                cancellation,
                null);
        if (previous is not null)
        {
            cancellation.Dispose();
            throw new InvalidOperationException(
                "ebook.bookmark_open.reader_already_started");
        }
        return cancellation.Token;
    }

    public void CancelSearch()
    {
        Cancel(_searchCancellation);
        CancellationTokenSource? reader =
            Volatile.Read(ref _readerCancellation);
        if (reader is not null)
        {
            Cancel(reader);
        }
    }

    public void CancelReaderOpen()
    {
        CancellationTokenSource? reader =
            Volatile.Read(ref _readerCancellation);
        if (reader is not null)
        {
            Cancel(reader);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        Cancel(_searchCancellation);
        CancellationTokenSource? reader =
            Interlocked.Exchange(ref _readerCancellation, null);
        if (reader is not null)
        {
            Cancel(reader);
            reader.Dispose();
        }
        _searchCancellation.Dispose();
    }

    private static void Cancel(CancellationTokenSource cancellation)
    {
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
