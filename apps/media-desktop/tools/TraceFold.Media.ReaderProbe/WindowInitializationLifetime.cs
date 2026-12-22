namespace TraceFold.Media.ReaderProbe;

/// <summary>
/// Guards UI publication after an awaited window initialization.
/// Close and the awaited continuation are serialized by the window UI thread;
/// this state is not a general cross-thread synchronization primitive.
/// </summary>
internal sealed class WindowInitializationLifetime
{
    private int closed;

    internal bool IsOpen => Volatile.Read(ref closed) == 0;

    internal bool Close() => Interlocked.Exchange(ref closed, 1) == 0;

    internal bool TryPublish(Action publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        if (!IsOpen)
        {
            return false;
        }

        publish();
        return true;
    }
}
