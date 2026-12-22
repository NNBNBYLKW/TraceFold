namespace TraceFold.Media.Infrastructure.Software;

internal sealed class SoftwarePendingClose(
    string label,
    Func<ValueTask> close,
    Func<string, Exception?>? faultForFixture,
    Func<bool>? isClosed = null) : IAsyncDisposable
{
    private readonly Func<ValueTask> _close = close
        ?? throw new ArgumentNullException(nameof(close));
    private readonly Func<string, Exception?>? _faultForFixture =
        faultForFixture;
    private readonly Func<bool>? _isClosed = isClosed;

    public string Label { get; } = label;
    public bool Closed { get; private set; }

    public async ValueTask CloseAsync()
    {
        if (Closed) return;
        try
        {
            if (_faultForFixture?.Invoke(Label) is Exception fault)
                throw fault;
            await _close().ConfigureAwait(false);
            if (HadFailure && (_isClosed is null || !_isClosed()))
                throw new IOException("software.staging.close_unknown");
            Closed = true;
        }
        catch
        {
            HadFailure = true;
            throw;
        }
    }

    public ValueTask DisposeAsync() => CloseAsync();

    public bool HadFailure { get; private set; }
}
