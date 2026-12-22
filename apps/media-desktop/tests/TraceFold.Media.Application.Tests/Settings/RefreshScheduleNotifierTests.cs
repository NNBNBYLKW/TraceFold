using TraceFold.Media.Application.Settings;
using Xunit;

namespace TraceFold.Media.Application.Tests.Settings;

public sealed class RefreshScheduleNotifierTests
{
    [Fact]
    public async Task Publish_releases_every_waiter_observing_the_previous_version()
    {
        var notifier = new RefreshScheduleNotifier();
        long observedVersion = notifier.Version;
        Task first = notifier.WaitForChangeAsync(
            observedVersion,
            TestContext.Current.CancellationToken);
        Task second = notifier.WaitForChangeAsync(
            observedVersion,
            TestContext.Current.CancellationToken);

        notifier.Publish();

        await Task.WhenAll(first, second)
            .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.True(notifier.Version > observedVersion);
    }
}
