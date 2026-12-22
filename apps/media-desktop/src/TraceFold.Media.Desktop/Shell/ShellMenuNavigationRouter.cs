using TraceFold.Media.Desktop.Search;

namespace TraceFold.Media.Desktop.Shell;

internal readonly record struct ShellMenuNavigationInvocation(
    long Version,
    string PageKey,
    string PreviousPageKey);

internal sealed class ShellMenuNavigationRouter(ShellViewModel shell)
{
    private readonly ShellViewModel _shell =
        shell ?? throw new ArgumentNullException(nameof(shell));
    private long _invocationVersion;

    public ShellMenuNavigationInvocation BeginInvocation(string pageKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageKey);
        string previousPageKey = _shell.SelectedPageKey;
        _shell.InvalidatePageNavigation();
        return new(
            Interlocked.Increment(ref _invocationVersion),
            pageKey,
            previousPageKey);
    }

    public bool CommitDirect(
        ShellMenuNavigationInvocation invocation,
        Action<string> showPage)
    {
        ArgumentNullException.ThrowIfNull(showPage);
        if (!IsCurrent(invocation))
            return false;

        long pageVersion = _shell.BeginPageNavigation();
        if (!_shell.TryCommitPageNavigation(
                pageVersion,
                invocation.PageKey))
        {
            return false;
        }

        showPage(invocation.PageKey);
        return true;
    }

    public async Task<SearchNavigationResult?> CommitSpecialAsync(
        ShellMenuNavigationInvocation invocation,
        Func<CancellationToken, Task<SearchNavigationResult?>> open,
        Action<string> showPage,
        Action<SearchNavigationResult> reportFailure,
        Action<string> restorePage,
        string failureErrorCode)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(showPage);
        ArgumentNullException.ThrowIfNull(reportFailure);
        ArgumentNullException.ThrowIfNull(restorePage);
        ArgumentException.ThrowIfNullOrWhiteSpace(failureErrorCode);

        SearchNavigationResult? result;
        try
        {
            result = await open(CancellationToken.None);
        }
        catch
        {
            if (!IsCurrent(invocation))
                return null;

            var failure = new SearchNavigationResult(
                SearchNavigationOutcome.Failed,
                failureErrorCode);
            reportFailure(failure);
            restorePage(invocation.PreviousPageKey);
            return failure;
        }

        if (!IsCurrent(invocation)
            || result is null
            || result.Outcome == SearchNavigationOutcome.Superseded)
        {
            return null;
        }

        if (result.NavigationVersion != 0
            && !_shell.IsPageNavigationCurrent(
                result.NavigationVersion))
        {
            return null;
        }

        if (result.Outcome != SearchNavigationOutcome.Opened)
        {
            reportFailure(result);
            restorePage(invocation.PreviousPageKey);
            return result;
        }

        if (!string.Equals(
                _shell.SelectedPageKey,
                invocation.PageKey,
                StringComparison.Ordinal))
        {
            var failure = new SearchNavigationResult(
                SearchNavigationOutcome.Failed,
                failureErrorCode);
            reportFailure(failure);
            restorePage(invocation.PreviousPageKey);
            return failure;
        }

        showPage(invocation.PageKey);
        return result;
    }

    private bool IsCurrent(ShellMenuNavigationInvocation invocation) =>
        invocation.Version == Volatile.Read(ref _invocationVersion);
}
