using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Search;

internal sealed class SearchSubmissionCoordinator(
    ISearchNavigationAdapter navigation,
    SearchPageViewModel search,
    ShellViewModel shell)
{
    private readonly ISearchNavigationAdapter _navigation =
        navigation ?? throw new ArgumentNullException(nameof(navigation));
    private readonly SearchPageViewModel _search =
        search ?? throw new ArgumentNullException(nameof(search));
    private readonly ShellViewModel _shell =
        shell ?? throw new ArgumentNullException(nameof(shell));
    private CancellationTokenSource? _active;
    private long _generation;

    internal static LibrarySearchScope ResolveShellLibrarySearchScope(
        string? selectedPageKey,
        LibrarySearchScope requestedLibrarySearchScope) =>
        string.Equals(
            selectedPageKey,
            "search",
            StringComparison.Ordinal)
            ? requestedLibrarySearchScope
            : LibrarySearchScope.Names;

    public Task RetryAsync(CancellationToken cancellationToken)
    {
        if (_shell.SelectedPageKey != "search"
            || Volatile.Read(ref _active) is not null
            || cancellationToken.IsCancellationRequested
            || _search.RetryRequest is not { } request)
        {
            return Task.CompletedTask;
        }

        return SubmitCapturedAsync(request.Text, request.LibrarySearchScope, cancellationToken);
    }

    public async Task SubmitCapturedAsync(
        string? queryText,
        CancellationToken cancellationToken) =>
        await SubmitCapturedAsync(
            queryText,
            LibrarySearchScope.Names,
            cancellationToken);

    public async Task SubmitCapturedAsync(
        string? queryText,
        LibrarySearchScope librarySearchScope,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(librarySearchScope))
            throw new ArgumentOutOfRangeException(nameof(librarySearchScope));
        long hostGeneration = _shell.HostBindingGeneration;
        long generation = Interlocked.Increment(ref _generation);
        CancellationTokenSource? previous =
            Interlocked.Exchange(ref _active, null);
        previous?.Cancel();

        var operation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Interlocked.Exchange(ref _active, operation);
        try
        {
            _search.SetSubmissionPending(true);
            if (string.IsNullOrWhiteSpace(queryText))
            {
                await _search.SubmitAsync(
                    queryText,
                    librarySearchScope,
                    operation.Token);
                return;
            }

            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                _search.ReportStartupUnavailable();
                return;
            }

            SearchNavigationResult navigation;
            try
            {
                navigation = await _navigation.OpenSearchPageAsync(operation.Token);
            }
            catch (Exception) when (!operation.IsCancellationRequested)
            {
                navigation = new(
                    SearchNavigationOutcome.Failed, "desktop.search.navigation_failed");
            }
            if (generation != Volatile.Read(ref _generation)
                || operation.IsCancellationRequested)
            {
                return;
            }

            // Navigation may finish after the Host left Ready and became Ready again.
            if (hostGeneration != _shell.HostBindingGeneration)
            {
                _search.ReportHostChanged();
                return;
            }

            if (navigation.Outcome != SearchNavigationOutcome.Opened)
            {
                _search.ReportNavigationResult(navigation);
                return;
            }

            await _search.SubmitAsync(
                queryText,
                librarySearchScope,
                operation.Token);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch when (operation.IsCancellationRequested
            || generation != Volatile.Read(ref _generation))
        {
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _active, null, operation), operation))
                _search.SetSubmissionPending(false);
            operation.Dispose();
        }
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _generation);
        CancellationTokenSource? active =
            Interlocked.Exchange(ref _active, null);
        active?.Cancel();
        if (Volatile.Read(ref _active) is null)
            _search.SetSubmissionPending(false);
    }
}
