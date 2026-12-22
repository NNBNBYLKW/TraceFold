namespace TraceFold.Media.Desktop.Pages;

internal static class InboxPageCleanup
{
    internal static async Task<Exception?> RunAsync(
        Func<Task> stopPageSession,
        Func<Task> stopPreview,
        Func<Task> flushMetadata)
    {
        ArgumentNullException.ThrowIfNull(stopPageSession);
        ArgumentNullException.ThrowIfNull(stopPreview);
        ArgumentNullException.ThrowIfNull(flushMetadata);

        Exception? firstFailure = null;
        await Invoke(stopPageSession);
        await Invoke(stopPreview);
        await Invoke(flushMetadata);
        return firstFailure;

        async Task Invoke(Func<Task> operation)
        {
            try
            {
                await operation();
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
    }
}
