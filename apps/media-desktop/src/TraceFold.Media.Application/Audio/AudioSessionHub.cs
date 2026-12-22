namespace TraceFold.Media.Application.Audio;

/// <summary>Application-owned sessions, keyed by admitted space rather than a mutable global current space.</summary>
public sealed class AudioSessionHub : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly List<AudioPlaybackSession> _sessions = [];
    private bool _closing;

    public AudioPlaybackSession GetOrCreate(IAudioSourceAccess access, Func<IAudioPlaybackAdapter> createAdapter,
        IAudioQueueProgressStore? stateStore = null) => GetOrCreate(access, createAdapter, out _, stateStore);

    /// <summary>False retains caller ownership of the supplied access, including all failure paths.</summary>
    public AudioPlaybackSession GetOrCreate(IAudioSourceAccess access, Func<IAudioPlaybackAdapter> createAdapter,
        out bool sourceOwnedBySession, IAudioQueueProgressStore? stateStore = null)
    {
        sourceOwnedBySession = false;
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(createAdapter);
        if (stateStore is not null && !access.Binding.Matches(stateStore.Binding))
            throw new AudioException(AudioErrorCode.ContextMismatch);
        lock (_sync)
        {
            if (_closing) throw new AudioException(AudioErrorCode.Closed);
            AudioPlaybackSession? existing = _sessions.SingleOrDefault(session => session.Binding.SameSpace(access.Binding));
            if (existing is not null && existing.GetState().IsClosed) { _sessions.Remove(existing); existing = null; }
            if (existing is not null)
            {
                if (!existing.Binding.Matches(access.Binding)) throw new AudioException(AudioErrorCode.ContextMismatch);
                if (existing.HasStateStore != (stateStore is not null)) throw new AudioException(AudioErrorCode.ContextMismatch);
                sourceOwnedBySession = existing.OwnsSourceAccess(access);
                return existing; // Changing pages does not recreate a player, lease or queue.
            }
            var created = new AudioPlaybackSession(access, createAdapter(), stateStore);
            _sessions.Add(created);
            sourceOwnedBySession = true;
            return created;
        }
    }

    public async Task CloseSpaceAsync(AudioSpaceBinding binding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
        AudioPlaybackSession? session;
        // A delayed close belongs to that exact admitted epoch/library, not a
        // replacement session which happens to have the same stable space key.
        lock (_sync) session = _sessions.SingleOrDefault(value => value.Binding.Matches(binding));
        if (session is null) return;
        try { await session.CloseAsync(cancellationToken); }
        finally { if (session.GetState().IsClosed) lock (_sync) _sessions.Remove(session); }
        // A failed/unknown close retains the exact session for retry.
    }

    public async ValueTask DisposeAsync()
    {
        AudioPlaybackSession[] sessions;
        lock (_sync) { _closing = true; sessions = _sessions.ToArray(); }
        var failures = new List<Exception>();
        foreach (AudioPlaybackSession session in sessions)
        {
            try
            {
                await session.CloseAsync(CancellationToken.None);
            }
            catch (Exception failure) { failures.Add(failure); }
            finally { if (session.GetState().IsClosed) lock (_sync) _sessions.Remove(session); }
        }
        if (failures.Count != 0) throw new AggregateException("audio.sessions_release_unknown", failures);
    }
}
