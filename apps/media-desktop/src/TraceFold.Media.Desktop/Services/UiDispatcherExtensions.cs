namespace TraceFold.Media.Desktop.Services;

public static class UiDispatcherExtensions
{
    public static async Task InvokeAsync(
        this IUiDispatcher dispatcher,
        Func<Task> callback)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(callback);
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            dispatcher.Enqueue(async () =>
            {
                try
                {
                    await callback();
                    completion.TrySetResult();
                }
                catch (Exception error)
                {
                    completion.TrySetException(error);
                }
            });
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }

        await completion.Task;
    }
}
