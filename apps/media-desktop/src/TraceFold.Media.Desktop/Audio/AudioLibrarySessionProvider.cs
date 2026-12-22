using TraceFold.Media.Application.Audio;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Audio;

/// <summary>
/// Adapts the selected host's source/store factories to one application-owned
/// session. Page navigation reuses that session; it never creates a second queue.
/// </summary>
public sealed class AudioLibrarySessionProvider
    : IAudioLibrarySessionProvider, IDisposable, IAsyncDisposable
{
    private readonly Lazy<IAudioSourceAccessFactory> _sourceFactory;
    private readonly Lazy<IAudioQueueProgressStoreFactory> _storeFactory;
    private readonly Lazy<AudioSessionHub> _hub;
    private readonly IUiDispatcher _dispatcher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lifecycleSync = new();
    private readonly List<IAudioSourceAccess> _uncertainAccesses = [];
    private AudioPlaybackSession? _session;
    private Task? _disposeTask;
    private bool _stopping;
    private bool _disposeConfirmed;

    public AudioLibrarySessionProvider(
        Lazy<IAudioSourceAccessFactory> sourceFactory,
        Lazy<IAudioQueueProgressStoreFactory> storeFactory,
        Lazy<AudioSessionHub> hub,
        IUiDispatcher dispatcher)
    {
        _sourceFactory = sourceFactory
            ?? throw new ArgumentNullException(nameof(sourceFactory));
        _storeFactory = storeFactory
            ?? throw new ArgumentNullException(nameof(storeFactory));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _dispatcher = dispatcher
            ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public async Task<AudioPlaybackSession> GetOrCreateAsync(
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            await ReleaseUncertainAccessesAsync();
            if (_session is { } current)
            {
                if (!current.GetState().IsClosed)
                    return current;
                _session = null;
            }

            IAudioSourceAccess access = await _sourceFactory.Value.CreateAsync(
                cancellationToken);
            bool accessNeedsRelease = true;
            try
            {
                IAudioQueueProgressStore store = await _storeFactory.Value.CreateAsync(
                    cancellationToken);
                if (!access.Binding.Matches(store.Binding))
                    throw new AudioException(AudioErrorCode.ContextMismatch);

                AudioPlaybackSession session = _hub.Value.GetOrCreate(
                    access,
                    () => new WindowsMediaPlaybackAdapter(_dispatcher),
                    out bool sourceOwnedBySession,
                    store);
                if (sourceOwnedBySession)
                {
                    accessNeedsRelease = false;
                }
                else
                {
                    try
                    {
                        await ReleaseFreshAccessAsync(access);
                    }
                    catch (Exception cleanup)
                    {
                        _uncertainAccesses.Add(access);
                        accessNeedsRelease = false;
                        throw new AudioException(
                            AudioErrorCode.ReleaseUnknown,
                            cleanup);
                    }
                    accessNeedsRelease = false;
                }

                _session = session;
                return session;
            }
            catch (Exception primary) when (accessNeedsRelease)
            {
                try
                {
                    await ReleaseFreshAccessAsync(access);
                }
                catch (Exception cleanup)
                {
                    _uncertainAccesses.Add(access);
                    throw new AudioException(
                        AudioErrorCode.ReleaseUnknown,
                        new AggregateException(primary, cleanup));
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task disposal;
        TaskCompletionSource? start = null;
        lock (_lifecycleSync)
        {
            if (_disposeConfirmed)
                return;
            _stopping = true;
            if (_disposeTask is null)
            {
                start = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _disposeTask = start.Task;
            }
            disposal = _disposeTask;
        }
        if (start is not null)
            _ = RunDisposeAsync(start);
        await disposal;
    }

    public void Dispose() =>
        DisposeAsync().AsTask().GetAwaiter().GetResult();

    private async Task RunDisposeAsync(TaskCompletionSource completion)
    {
        try
        {
            await DisposeCoreAsync();
            completion.TrySetResult();
        }
        catch (Exception failure)
        {
            lock (_lifecycleSync)
            {
                if (ReferenceEquals(_disposeTask, completion.Task))
                    _disposeTask = null;
            }
            completion.TrySetException(failure);
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _gate.WaitAsync();
        bool completed = false;
        try
        {
            await ReleaseUncertainAccessesAsync();
            completed = true;
        }
        finally
        {
            if (completed)
            {
                _gate.Dispose();
                _disposeConfirmed = true;
            }
            else
            {
                _gate.Release();
            }
        }
    }

    private async Task ReleaseUncertainAccessesAsync()
    {
        if (_uncertainAccesses.Count == 0)
            return;
        var failures = new List<Exception>();
        foreach (IAudioSourceAccess access in _uncertainAccesses.ToArray())
        {
            try
            {
                await ReleaseFreshAccessAsync(access);
                _uncertainAccesses.Remove(access);
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }
        if (failures.Count != 0)
            throw new AudioException(
                AudioErrorCode.ReleaseUnknown,
                new AggregateException(failures));
    }

    private static async ValueTask ReleaseFreshAccessAsync(
        IAudioSourceAccess access)
    {
        if (access is not IAsyncDisposable disposable)
        {
            throw new AudioException(
                AudioErrorCode.ReleaseUnknown,
                new InvalidOperationException(
                    "audio.fresh_access_release_unavailable"));
        }
        await disposable.DisposeAsync();
    }

}
