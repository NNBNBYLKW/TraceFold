namespace TraceFold.Media.Application.Audio;

public static class AudioRelativeSeekPolicy
{
    public static readonly TimeSpan Interval =
        TimeSpan.FromSeconds(10);

    public static bool CanSeek(
        TimeSpan position,
        TimeSpan duration,
        TimeSpan offset) =>
        TryGetTarget(position, duration, offset, out _);

    public static bool TryGetTarget(
        TimeSpan position,
        TimeSpan duration,
        TimeSpan offset,
        out TimeSpan target)
    {
        target = default;
        if (offset != Interval && offset != -Interval)
            return false;
        if (duration <= TimeSpan.Zero
            || position < TimeSpan.Zero
            || position > duration)
        {
            return false;
        }

        if (offset < TimeSpan.Zero)
        {
            if (position == TimeSpan.Zero)
                return false;

            target = position <= Interval
                ? TimeSpan.Zero
                : position - Interval;
            return true;
        }

        TimeSpan remaining = duration - position;
        if (remaining <= Interval)
            return false;

        target = position + Interval;
        return target < duration;
    }
}
