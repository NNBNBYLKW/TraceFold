namespace TraceFold.Media.Application.Settings;

public interface IRefreshScheduleNotifier
{
    long Version { get; }

    void Publish();

    Task WaitForChangeAsync(
        long observedVersion,
        CancellationToken cancellationToken);
}

public sealed class RefreshScheduleNotifier : IRefreshScheduleNotifier
{
    private TaskCompletionSource _changed = CreateSignal();
    private long _version;

    public long Version => Volatile.Read(ref _version);

    public void Publish()
    {
        Interlocked.Increment(ref _version);
        TaskCompletionSource previous = Interlocked.Exchange(
            ref _changed,
            CreateSignal());
        previous.TrySetResult();
    }

    public Task WaitForChangeAsync(
        long observedVersion,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            TaskCompletionSource signal = Volatile.Read(ref _changed);
            if (Version != observedVersion)
            {
                return Task.CompletedTask;
            }

            Task wait = signal.Task.WaitAsync(cancellationToken);
            if (Version != observedVersion)
            {
                return Task.CompletedTask;
            }

            return wait;
        }
    }

    private static TaskCompletionSource CreateSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
