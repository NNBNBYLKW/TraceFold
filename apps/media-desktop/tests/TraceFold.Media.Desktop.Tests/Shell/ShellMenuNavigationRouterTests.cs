using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Shell;

public sealed class ShellMenuNavigationRouterTests
{
    [Fact]
    public void Direct_navigation_commits_the_view_model_before_showing_one_page()
    {
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var router = new ShellMenuNavigationRouter(shell);
        var shown = new List<string>();
        string? selectedMenu = "inbox";
        string? content = "inbox";
        ShellMenuNavigationInvocation invocation =
            router.BeginInvocation("library");

        bool committed = router.CommitDirect(
            invocation,
            key =>
            {
                Assert.Equal("library", shell.SelectedPageKey);
                selectedMenu = key;
                content = key;
                shown.Add(key);
            });

        Assert.True(committed);
        Assert.Equal("library", shell.SelectedPageKey);
        Assert.Equal("library", selectedMenu);
        Assert.Equal("library", content);
        Assert.Equal(["library"], shown);
    }

    [Fact]
    public async Task Current_special_navigation_commits_and_shows_the_exact_page()
    {
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var router = new ShellMenuNavigationRouter(shell);
        var shown = new List<string>();
        string? selectedMenu = "inbox";
        string? content = "inbox";
        ShellMenuNavigationInvocation invocation =
            router.BeginInvocation("activity");

        SearchNavigationResult? result = await router.CommitSpecialAsync(
            invocation,
            _ =>
            {
                long pageVersion = shell.BeginPageNavigation();
                Assert.True(shell.TryCommitPageNavigation(
                    pageVersion,
                    "activity"));
                return Task.FromResult<SearchNavigationResult?>(
                    new(
                        SearchNavigationOutcome.Opened,
                        NavigationVersion: pageVersion));
            },
            key =>
            {
                selectedMenu = key;
                content = key;
                shown.Add(key);
            },
            _ => Assert.Fail("Unexpected navigation failure."),
            _ => Assert.Fail("Unexpected navigation restore."),
            "desktop.activity.navigation_failed");

        Assert.NotNull(result);
        Assert.Equal(SearchNavigationOutcome.Opened, result!.Outcome);
        Assert.Equal("activity", shell.SelectedPageKey);
        Assert.Equal("activity", selectedMenu);
        Assert.Equal("activity", content);
        Assert.Equal(["activity"], shown);
    }

    [Fact]
    public async Task Earlier_activity_completion_cannot_replace_a_newer_library_click()
    {
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        var router = new ShellMenuNavigationRouter(shell);
        var activityStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var activityRelease = new TaskCompletionSource<SearchNavigationResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var shown = new List<string>();
        string? selectedMenu = "inbox";
        string? content = "inbox";
        int reportedFailures = 0;
        int restoredPages = 0;
        ShellMenuNavigationInvocation activity =
            router.BeginInvocation("activity");

        Task<SearchNavigationResult?> pendingActivity =
            router.CommitSpecialAsync(
                activity,
                async _ =>
                {
                    long pageVersion =
                        shell.BeginPageNavigation();
                    activityStarted.TrySetResult();
                    SearchNavigationResult result =
                        await activityRelease.Task;
                    return result.Outcome == SearchNavigationOutcome.Opened
                        && shell.TryCommitPageNavigation(
                            pageVersion,
                            "activity")
                        ? result with
                        {
                            NavigationVersion = pageVersion
                        }
                        : new SearchNavigationResult(
                            SearchNavigationOutcome.Superseded,
                            "desktop.search.navigation_superseded",
                            pageVersion);
                },
                key =>
                {
                    selectedMenu = key;
                    content = key;
                    shown.Add(key);
                },
                _ => reportedFailures++,
                _ => restoredPages++,
                "desktop.activity.navigation_failed");
        await activityStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        ShellMenuNavigationInvocation library =
            router.BeginInvocation("library");
        Assert.True(router.CommitDirect(
            library,
            key =>
            {
                selectedMenu = key;
                content = key;
                shown.Add(key);
            }));
        activityRelease.TrySetResult(
            new SearchNavigationResult(SearchNavigationOutcome.Opened));

        Assert.Null(await pendingActivity.WaitAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal("library", shell.SelectedPageKey);
        Assert.Equal("library", selectedMenu);
        Assert.Equal("library", content);
        Assert.Equal(["library"], shown);
        Assert.Equal(0, reportedFailures);
        Assert.Equal(0, restoredPages);
    }

    [Fact]
    public async Task Current_special_failure_reports_and_restores_its_previous_page()
    {
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "inbox";
        var router = new ShellMenuNavigationRouter(shell);
        SearchNavigationResult? reported = null;
        string? restored = null;
        ShellMenuNavigationInvocation invocation =
            router.BeginInvocation("search");
        long pageVersion = shell.BeginPageNavigation();
        var failure = new SearchNavigationResult(
            SearchNavigationOutcome.Failed,
            "adapter.failed",
            pageVersion);

        SearchNavigationResult? result = await router.CommitSpecialAsync(
            invocation,
            _ => Task.FromResult<SearchNavigationResult?>(failure),
            _ => Assert.Fail("A failed route must not show its page."),
            value => reported = value,
            key => restored = key,
            "desktop.search.navigation_failed");

        Assert.Same(failure, result);
        Assert.Same(failure, reported);
        Assert.Equal("inbox", restored);
    }

    [Fact]
    public async Task External_navigation_prevents_an_older_special_failure_from_restoring()
    {
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        shell.SelectedPageKey = "inbox";
        var router = new ShellMenuNavigationRouter(shell);
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<SearchNavigationResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int reportedFailures = 0;
        int restoredPages = 0;
        ShellMenuNavigationInvocation invocation =
            router.BeginInvocation("activity");

        Task<SearchNavigationResult?> pending =
            router.CommitSpecialAsync(
                invocation,
                async _ =>
                {
                    long pageVersion =
                        shell.BeginPageNavigation();
                    started.TrySetResult();
                    SearchNavigationResult result = await release.Task;
                    return result with
                    {
                        NavigationVersion = pageVersion
                    };
                },
                _ => Assert.Fail("A stale route must not show its page."),
                _ => reportedFailures++,
                _ => restoredPages++,
                "desktop.activity.navigation_failed");
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        long externalVersion = shell.BeginPageNavigation();
        Assert.True(shell.TryCommitPageNavigation(
            externalVersion,
            "library"));
        release.TrySetResult(new SearchNavigationResult(
            SearchNavigationOutcome.Failed,
            "adapter.failed"));

        Assert.Null(await pending.WaitAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal("library", shell.SelectedPageKey);
        Assert.Equal(0, reportedFailures);
        Assert.Equal(0, restoredPages);
    }
}
