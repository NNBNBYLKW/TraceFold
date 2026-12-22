using TraceFold.Media.Application.Audio;
using Xunit;

namespace TraceFold.Media.Application.Tests.Audio;

public sealed class AudioRelativeSeekPolicyTests
{
    [Theory]
    [InlineData(5, 60, -10, 0)]
    [InlineData(10, 60, -10, 0)]
    [InlineData(11, 60, -10, 1)]
    [InlineData(60, 60, -10, 50)]
    public void Backward_targets_are_clamped_only_at_zero(
        int positionSeconds,
        int durationSeconds,
        int offsetSeconds,
        int expectedSeconds)
    {
        Assert.True(AudioRelativeSeekPolicy.TryGetTarget(
            TimeSpan.FromSeconds(positionSeconds),
            TimeSpan.FromSeconds(durationSeconds),
            TimeSpan.FromSeconds(offsetSeconds),
            out TimeSpan target));
        Assert.Equal(
            TimeSpan.FromSeconds(expectedSeconds),
            target);
    }

    [Fact]
    public void Backward_is_disabled_at_zero()
    {
        Assert.False(AudioRelativeSeekPolicy.CanSeek(
            TimeSpan.Zero,
            TimeSpan.FromSeconds(60),
            -AudioRelativeSeekPolicy.Interval));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(499_999_999, true)]
    [InlineData(500_000_000, false)]
    [InlineData(500_000_001, false)]
    [InlineData(600_000_000, false)]
    public void Forward_requires_more_than_ten_seconds_remaining(
        long positionTicks,
        bool expected)
    {
        TimeSpan duration = TimeSpan.FromSeconds(60);
        TimeSpan position = TimeSpan.FromTicks(positionTicks);

        bool actual = AudioRelativeSeekPolicy.TryGetTarget(
            position,
            duration,
            AudioRelativeSeekPolicy.Interval,
            out TimeSpan target);

        Assert.Equal(expected, actual);
        if (expected)
            Assert.True(target < duration);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(int.MaxValue)]
    public void Offset_is_limited_to_the_ten_second_commands(
        int offsetSeconds)
    {
        Assert.False(AudioRelativeSeekPolicy.CanSeek(
            TimeSpan.FromSeconds(20),
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(offsetSeconds)));
    }

    [Theory]
    [InlineData(-1, 60, 10)]
    [InlineData(61, 60, 10)]
    [InlineData(10, 0, 10)]
    [InlineData(10, -1, 10)]
    public void Invalid_position_or_duration_fails_closed(
        int positionSeconds,
        int durationSeconds,
        int offsetSeconds)
    {
        Assert.False(AudioRelativeSeekPolicy.CanSeek(
            TimeSpan.FromSeconds(positionSeconds),
            TimeSpan.FromSeconds(durationSeconds),
            TimeSpan.FromSeconds(offsetSeconds)));
    }

    [Fact]
    public void Maximum_duration_target_does_not_overflow()
    {
        TimeSpan duration = TimeSpan.FromTicks(
            TimeSpan.MaxValue.Ticks - 1);
        TimeSpan position = duration - TimeSpan.FromDays(1);
        Assert.True(AudioRelativeSeekPolicy.TryGetTarget(
            position,
            duration,
            AudioRelativeSeekPolicy.Interval,
            out TimeSpan target));
        Assert.Equal(
            position + AudioRelativeSeekPolicy.Interval,
            target);
        Assert.True(target < duration);
    }

    [Fact]
    public void Maximum_duration_near_end_fails_closed_without_overflow()
    {
        TimeSpan duration = TimeSpan.MaxValue;
        TimeSpan position = duration - TimeSpan.FromTicks(5);

        Assert.False(AudioRelativeSeekPolicy.TryGetTarget(
            position,
            duration,
            AudioRelativeSeekPolicy.Interval,
            out TimeSpan target));
        Assert.Equal(TimeSpan.Zero, target);
    }
}
