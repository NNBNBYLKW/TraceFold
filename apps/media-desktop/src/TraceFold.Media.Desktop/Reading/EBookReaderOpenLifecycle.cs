namespace TraceFold.Media.Desktop.Reading;

public sealed class EBookReaderOpenLifecycle
{
    private int _shutdownSealed;

    public bool CanOpen =>
        Volatile.Read(ref _shutdownSealed) == 0;

    public void SealForShutdown() =>
        Interlocked.Exchange(ref _shutdownSealed, 1);
}
