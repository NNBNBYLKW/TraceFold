using TraceFold.Media.Desktop.Controls;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Controls;

public sealed class MediaPreviewReleaseSequenceTests
{
    [Fact]
    public void Success_releases_in_the_documented_order()
    {
        var events = new List<string>();

        bool released = MediaPreviewReleaseSequence.Release(
            () => events.Add("source.null"),
            () => events.Add("player.detach"),
            () => events.Add("source.dispose"),
            () => events.Add("player.dispose"),
            _ => throw new Xunit.Sdk.XunitException(
                "No release step should fail."));

        Assert.True(released);
        Assert.Equal(
            [
                "source.null",
                "player.detach",
                "source.dispose",
                "player.dispose"
            ],
            events);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Failure_stops_before_a_later_unsafe_step_is_reached(
        int failingStep)
    {
        var events = new List<string>();
        var failure = new InvalidOperationException($"step-{failingStep}");
        var failures = new List<Exception>();
        Action[] steps =
        [
            () => Record(0, "source.null"),
            () => Record(1, "player.detach"),
            () => Record(2, "source.dispose"),
            () => Record(3, "player.dispose")
        ];

        bool released = MediaPreviewReleaseSequence.Release(
            steps[0],
            steps[1],
            steps[2],
            steps[3],
            failures.Add);

        Assert.False(released);
        Assert.Same(failure, Assert.Single(failures));
        Assert.Equal(failingStep + 1, events.Count);

        void Record(int step, string name)
        {
            events.Add(name);
            if (step == failingStep)
                throw failure;
        }
    }
}
