namespace TraceFold.Media.Desktop.Controls;

internal static class MediaPreviewReleaseSequence
{
    internal static bool Release(
        Action clearElementSource,
        Action detachElementPlayer,
        Action disposeSource,
        Action disposePlayer,
        Action<Exception> recordFailure)
    {
        ArgumentNullException.ThrowIfNull(clearElementSource);
        ArgumentNullException.ThrowIfNull(detachElementPlayer);
        ArgumentNullException.ThrowIfNull(disposeSource);
        ArgumentNullException.ThrowIfNull(disposePlayer);
        ArgumentNullException.ThrowIfNull(recordFailure);

        return Try(clearElementSource)
            && Try(detachElementPlayer)
            && Try(disposeSource)
            && Try(disposePlayer);

        bool Try(Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception exception)
            {
                recordFailure(exception);
                return false;
            }
        }
    }
}
