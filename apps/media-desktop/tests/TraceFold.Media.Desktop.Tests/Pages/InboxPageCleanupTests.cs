using TraceFold.Media.Desktop.Pages;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class InboxPageCleanupTests
{
    [Fact]
    public async Task Every_cleanup_step_runs_and_the_first_failure_is_returned()
    {
        var events = new List<string>();
        var first = new InvalidOperationException("preview");

        Exception? failure = await InboxPageCleanup.RunAsync(
            () =>
            {
                events.Add("session");
                throw first;
            },
            () =>
            {
                events.Add("preview");
                throw new InvalidOperationException("later");
            },
            () =>
            {
                events.Add("metadata");
                return Task.CompletedTask;
            });

        Assert.Same(first, failure);
        Assert.Equal(["session", "preview", "metadata"], events);
    }

    [Fact]
    public async Task Successful_cleanup_returns_no_failure()
    {
        int calls = 0;

        Exception? failure = await InboxPageCleanup.RunAsync(
            () =>
            {
                calls++;
                return Task.CompletedTask;
            },
            () =>
            {
                calls++;
                return Task.CompletedTask;
            },
            () =>
            {
                calls++;
                return Task.CompletedTask;
            });

        Assert.Null(failure);
        Assert.Equal(3, calls);
    }
}
