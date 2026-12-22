namespace TraceFold.Media.Desktop.Search;

internal sealed class ShellSearchMenuCoordinator(
    ISearchNavigationAdapter navigation)
{
    private readonly ISearchNavigationAdapter _navigation =
        navigation ?? throw new ArgumentNullException(nameof(navigation));
    private CancellationTokenSource? _active;
    private long _generation;

    public async Task<SearchNavigationResult?> NavigateAsync(
        CancellationToken cancellationToken) =>
        await NavigateCoreAsync(
            _navigation.OpenSearchPageAsync,
            cancellationToken);

    public Task<SearchNavigationResult?> NavigateActivityAsync(
        CancellationToken cancellationToken) =>
        NavigateCoreAsync(
            _navigation.OpenActivityPageAsync,
            cancellationToken);

    private async Task<SearchNavigationResult?> NavigateCoreAsync(
        Func<CancellationToken, Task<SearchNavigationResult>> open,
        CancellationToken cancellationToken)
    {
        long generation = Interlocked.Increment(ref _generation);
        CancellationTokenSource? previous =
            Interlocked.Exchange(ref _active, null);
        previous?.Cancel();

        var operation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Interlocked.Exchange(ref _active, operation);
        try
        {
            SearchNavigationResult result =
                await open(operation.Token);
            return generation == Volatile.Read(ref _generation)
                ? result
                : null;
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
            return null;
        }
        catch when (operation.IsCancellationRequested
            || generation != Volatile.Read(ref _generation))
        {
            return null;
        }
        finally
        {
            Interlocked.CompareExchange(
                ref _active,
                null,
                operation);
            operation.Dispose();
        }
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _generation);
        CancellationTokenSource? active =
            Interlocked.Exchange(ref _active, null);
        active?.Cancel();
    }
}
