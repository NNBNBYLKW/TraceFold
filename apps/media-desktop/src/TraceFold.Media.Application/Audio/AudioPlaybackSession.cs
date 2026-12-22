using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;

namespace TraceFold.Media.Application.Audio;

/// <summary>One admitted space's application-lifetime queue. Construction performs no source/player I/O.</summary>
public sealed class AudioPlaybackSession : IAsyncDisposable
{
    public const int MaximumQueueEntries = 512;
    private readonly IAudioSourceAccess _access;
    private readonly IAudioPlaybackAdapter _player;
    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly SemaphoreSlim _volumeCommands = new(1, 1);
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly IAudioQueueProgressStore? _store;
    private readonly Random _shuffleRandom;
    private List<AudioQueueEntry> _queue = [];
    private readonly Dictionary<Guid, AudioSavedProgress> _progress = [];
    private readonly Dictionary<Guid, string> _blockedEntries = [];
    private int _index = -1;
    private IAudioSourceLease? _source;
    private AudioSourceVersion? _version;
    private Guid _playbackId;
    private long _commandRevision;
    private long _selectionEpoch;
    private bool _prepared, _playIntent, _closing, _closed;
    private AudioPlaybackState _state = AudioPlaybackState.Stopped;
    private TimeSpan? _position, _duration;
    private string? _error;
    private AudioRepeatMode _repeatMode;
    private bool _shuffle;
    private List<Guid> _playbackOrder = [];
    private long _storedRevision, _snapshotRevision;
    private bool _storeLoaded, _dirty, _saveQueued;
    private AudioQueueEntryRemoval? _pendingQueueEntryRemoval;
    private AudioPersistenceStatus _persistence;
    private Exception? _observerFailure;
    private double _volume = 1.0;
    private bool _isMuted;
    private double? _playbackRate =
        AudioPlaybackRateOptions.Default;
#if TRACEFOLD_AUTO03_AUDIO_METERING
    private readonly AudioAcceptanceMeter? _acceptanceMeter;
#endif

    public AudioPlaybackSession(IAudioSourceAccess access, IAudioPlaybackAdapter player,
        IAudioQueueProgressStore? store = null, Random? shuffleRandom = null)
    {
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        Binding = access.Binding ?? throw new AudioException(AudioErrorCode.ContextMismatch);
        if (store is not null && !Binding.Matches(store.Binding)) throw new AudioException(AudioErrorCode.ContextMismatch);
        _store = store; _shuffleRandom = shuffleRandom ?? Random.Shared;
        _persistence = store is null ? AudioPersistenceStatus.Unavailable : AudioPersistenceStatus.NotLoaded;
        _lifetimeToken = _lifetime.Token;
        _player.PlaybackChanged += OnPlaybackChanged;
#if TRACEFOLD_AUTO03_AUDIO_METERING
        _acceptanceMeter =
            AudioAcceptanceMeter.TryAttach(this);
#endif
    }
    public AudioSpaceBinding Binding { get; }
    public bool SupportsVolume =>
        _player is IAudioPlaybackVolumeAdapter;
    public bool SupportsPlaybackRate =>
        _player is IAudioPlaybackRateAdapter;
    public bool CanSetPlaybackRate
    {
        get
        {
            lock (_sync)
            {
                return SupportsPlaybackRate
                    && !_closing
                    && !_closed
                    && _source is not null
                    && _prepared
                    && _playbackId != Guid.Empty
                    && _state is AudioPlaybackState.Playing
                        or AudioPlaybackState.Paused;
            }
        }
    }
    /// <summary>Pure notification; UI subscribers marshal themselves. Subscriber errors cannot break playback/cleanup.</summary>
    public event Action? StateChanged;
    public Exception? LastObserverFailure { get { lock (_sync) return _observerFailure; } }
    internal bool HasStateStore => _store is not null;
    internal bool OwnsSourceAccess(IAudioSourceAccess access) => ReferenceEquals(_access, access);

    public AudioSessionState GetState()
    {
        lock (_sync)
            return SnapshotLocked();
    }

    /// <summary>
    /// Captures one UI publication and its opaque target ticket under the same
    /// session lock. The ticket therefore cannot describe a later selection,
    /// playback generation or same-entry restart than the published state.
    /// </summary>
    public AudioStateTransportPublication
        CaptureStateWithTransportTicket()
    {
        lock (_sync)
        {
            return new(
                SnapshotLocked(),
                TryCreateTransportTicketLocked());
        }
    }

    /// <summary>
    /// Captures an opaque request target without loading the store, opening a source
    /// or invoking the adapter. Null means startup is not ready or no entry is selected.
    /// </summary>
    public AudioTransportTicket? TryCreateTransportTicket()
    {
        lock (_sync)
            return TryCreateTransportTicketLocked();
    }

    private AudioTransportTicket? TryCreateTransportTicketLocked()
    {
        AudioQueueEntry? entry = CurrentLocked();
        if (_closing || _closed || entry is null
            || _store is not null && !_storeLoaded)
        {
            return null;
        }

        return new AudioTransportTicket(
            this,
            Binding,
            entry,
            _selectionEpoch,
            _playbackId);
    }

    private AudioSessionState SnapshotLocked() =>
        new(
            new(
                Binding,
                Array.AsReadOnly(_queue.ToArray()),
                CurrentLocked()?.EntryId,
                new ReadOnlyDictionary<Guid, AudioSavedProgress>(
                    new Dictionary<Guid, AudioSavedProgress>(_progress)),
                _repeatMode,
                _shuffle,
                Array.AsReadOnly(_playbackOrder.ToArray()),
                new ReadOnlyDictionary<Guid, string>(
                    new Dictionary<Guid, string>(_blockedEntries))),
            _state,
            _position,
            _duration,
            _version,
            _error,
            _closing,
            _closed,
            _persistence,
            _storedRevision,
            _selectionEpoch,
            _volume,
            _isMuted,
            _playbackRate);

    /// <summary>
    /// Runs one system transport request. The original ticket is validated inside
    /// the same command gate used by playback before any revision, store, source,
    /// queue or adapter effect. Stale requests return without failure cleanup.
    /// </summary>
    public async Task<AudioTransportCommandResult> ExecuteTransportCommandAsync(
        AudioTransportTicket ticket,
        AudioTransportAdmission admission,
        AudioTransportCommand command,
        TimeSpan? requestedPosition,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(admission);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            token,
            _lifetimeToken);
        try
        {
            await _commands.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException)
            when (_lifetimeToken.IsCancellationRequested
                && !token.IsCancellationRequested)
        {
            return new(AudioTransportCommandStatus.Unavailable, GetState());
        }
        try
        {
            AudioTransportCommandStatus validation;
            lock (_sync)
            {
                validation = ValidateTransportCommandLocked(
                    ticket,
                    command,
                    requestedPosition);
                if (validation == AudioTransportCommandStatus.Applied)
                {
                    if (!admission.Matches(ticket))
                    {
                        validation =
                            AudioTransportCommandStatus.StaleTarget;
                    }
                    else if (admission.TryCommit())
                    {
                        _commandRevision++;
                    }
                    else
                    {
                        validation =
                            AudioTransportCommandStatus.Unavailable;
                    }
                }
            }
            if (validation != AudioTransportCommandStatus.Applied)
            {
                return new(validation, GetState());
            }

            switch (command)
            {
                case AudioTransportCommand.Play:
                    await PlayCoreAsync(linked.Token);
                    break;
                case AudioTransportCommand.Pause:
                {
                    Guid pausePlaybackId;
                    lock (_sync)
                    {
                        _playIntent = false;
                        pausePlaybackId = _playbackId;
                    }
                    if (_source is not null)
                    {
                        Apply(await _player.PauseAsync(
                            pausePlaybackId,
                            linked.Token));
                    }
                    else
                    {
                        lock (_sync)
                        {
                            _state = AudioPlaybackState.Paused;
                        }
                    }
                    break;
                }
                case AudioTransportCommand.Next:
                {
                    int next;
                    bool playNext;
                    lock (_sync)
                    {
                        next = NextIndexLocked(automatic: false);
                        playNext = _playIntent;
                    }
                    await SelectCoreAsync(next, playNext, linked.Token);
                    break;
                }
                case AudioTransportCommand.Previous:
                {
                    int previous;
                    bool playPrevious;
                    lock (_sync)
                    {
                        int cursor = CurrentLocked() is { } current
                            ? _playbackOrder.IndexOf(current.EntryId)
                            : -1;
                        int target = cursor > 0
                            ? cursor - 1
                            : _repeatMode == AudioRepeatMode.All
                                && _playbackOrder.Count > 0
                                ? _playbackOrder.Count - 1
                                : 0;
                        previous = target >= 0 && target < _playbackOrder.Count
                            ? _queue.FindIndex(entry =>
                                entry.EntryId == _playbackOrder[target])
                            : -1;
                        playPrevious = _playIntent;
                    }
                    await SelectCoreAsync(previous, playPrevious, linked.Token);
                    break;
                }
                case AudioTransportCommand.Seek:
                {
                    Guid seekPlaybackId;
                    lock (_sync)
                    {
                        seekPlaybackId = _playbackId;
                    }
                    Apply(await _player.SeekAsync(
                        seekPlaybackId,
                        requestedPosition!.Value,
                        linked.Token));
                    break;
                }
                default:
                    return new(
                        AudioTransportCommandStatus.NoChange,
                        GetState());
            }

            await TryAutomaticSaveAsync();
            return new(AudioTransportCommandStatus.Applied, GetState());
        }
        catch (AudioException invalid) when (invalid.Code is AudioErrorCode.QueueInvalid
            or AudioErrorCode.QueueFull
            or AudioErrorCode.ProgressUnknown or AudioErrorCode.StateInvalid
            or AudioErrorCode.PersistenceUnavailable or AudioErrorCode.PersistenceFailed
            or AudioErrorCode.PersistenceConflict or AudioErrorCode.RestoreUnmapped)
        {
            throw;
        }
        catch (AudioException unknown)
            when (unknown.Code == AudioErrorCode.ReleaseUnknown)
        {
            lock (_sync)
            {
                _closing = true;
                _state = AudioPlaybackState.ReleaseUnknown;
                _error = AudioErrorCode.ReleaseUnknown;
            }
            throw;
        }
        catch (Exception primary)
        {
            bool releaseUnknown;
            lock (_sync)
            {
                releaseUnknown = _state == AudioPlaybackState.ReleaseUnknown;
            }
            if (!releaseUnknown)
            {
                try
                {
                    await ReleaseCurrentAsync();
                }
                catch (Exception cleanup)
                {
                    primary.Data["audio.source_cleanup_failure"] = cleanup;
                }
            }
            lock (_sync)
            {
                if (_state != AudioPlaybackState.ReleaseUnknown)
                {
                    _state = primary is OperationCanceledException
                        ? AudioPlaybackState.Paused
                        : AudioPlaybackState.Failed;
                    _error = primary is OperationCanceledException
                        ? null
                        : primary is AudioException audio
                            ? audio.Code
                            : AudioErrorCode.PlaybackFailed;
                }
            }
            throw;
        }
        finally
        {
            _commands.Release();
            NotifyChanged();
        }
    }

    /// <summary>
    /// Applies one visible-player relative seek without extending the external
    /// transport protocol. The opaque ticket and every boundary are rechecked
    /// inside the command gate before the command revision or adapter changes.
    /// </summary>
    public async Task<AudioTransportCommandResult> SeekRelativeAsync(
        AudioTransportTicket ticket,
        TimeSpan offset,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            token,
            _lifetimeToken);
        try
        {
            await _commands.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException)
            when (_lifetimeToken.IsCancellationRequested
                && !token.IsCancellationRequested)
        {
            return new(
                AudioTransportCommandStatus.Unavailable,
                GetState());
        }

        try
        {
            Guid playbackId;
            TimeSpan target;
            lock (_sync)
            {
                if (_closing || _closed)
                {
                    return new(
                        AudioTransportCommandStatus.Unavailable,
                        GetState());
                }
                if (!IsTransportTicketCurrentLocked(ticket))
                {
                    return new(
                        AudioTransportCommandStatus.StaleTarget,
                        GetState());
                }
                if (_source is null
                    || !_prepared
                    || _playbackId == Guid.Empty
                    || _state is not (AudioPlaybackState.Playing
                        or AudioPlaybackState.Paused)
                    || _position is not TimeSpan position
                    || _duration is not TimeSpan duration
                    || !AudioRelativeSeekPolicy.TryGetTarget(
                        position,
                        duration,
                        offset,
                        out target))
                {
                    return new(
                        AudioTransportCommandStatus.NoChange,
                        GetState());
                }

                _commandRevision++;
                playbackId = _playbackId;
            }

            Apply(await _player.SeekAsync(
                playbackId,
                target,
                linked.Token));
            await TryAutomaticSaveAsync();
            return new(
                AudioTransportCommandStatus.Applied,
                GetState());
        }
        catch (OperationCanceledException)
        {
            // A relative-seek cancellation must not release a correct playing
            // source or clear its playback generation.
            throw;
        }
        catch (AudioException invalid) when (invalid.Code is
            AudioErrorCode.QueueInvalid
            or AudioErrorCode.QueueFull
            or AudioErrorCode.ProgressUnknown
            or AudioErrorCode.StateInvalid
            or AudioErrorCode.PersistenceUnavailable
            or AudioErrorCode.PersistenceFailed
            or AudioErrorCode.PersistenceConflict
            or AudioErrorCode.RestoreUnmapped)
        {
            throw;
        }
        catch (AudioException unknown)
            when (unknown.Code == AudioErrorCode.ReleaseUnknown)
        {
            lock (_sync)
            {
                _closing = true;
                _state = AudioPlaybackState.ReleaseUnknown;
                _error = AudioErrorCode.ReleaseUnknown;
            }
            throw;
        }
        catch (Exception primary)
        {
            bool releaseUnknown;
            lock (_sync)
            {
                releaseUnknown =
                    _state == AudioPlaybackState.ReleaseUnknown;
            }
            if (!releaseUnknown)
            {
                try
                {
                    await ReleaseCurrentAsync();
                }
                catch (Exception cleanup)
                {
                    primary.Data["audio.source_cleanup_failure"] = cleanup;
                }
            }
            lock (_sync)
            {
                if (_state != AudioPlaybackState.ReleaseUnknown)
                {
                    _state = AudioPlaybackState.Failed;
                    _error = primary is AudioException audio
                        ? audio.Code
                        : AudioErrorCode.PlaybackFailed;
                }
            }
            throw;
        }
        finally
        {
            _commands.Release();
            NotifyChanged();
        }
    }

    private AudioTransportCommandStatus ValidateTransportCommandLocked(
        AudioTransportTicket ticket,
        AudioTransportCommand command,
        TimeSpan? requestedPosition)
    {
        if (_closing || _closed)
        {
            return AudioTransportCommandStatus.Unavailable;
        }

        AudioQueueEntry? current = CurrentLocked();
        if (current is null
            || !IsTransportTicketCurrentLocked(ticket))
        {
            return AudioTransportCommandStatus.StaleTarget;
        }

        if (!Enum.IsDefined(command))
        {
            return AudioTransportCommandStatus.NoChange;
        }

        if (_state is AudioPlaybackState.CodecUnknown
            or AudioPlaybackState.Unsupported
            or AudioPlaybackState.Unavailable
            or AudioPlaybackState.Blocked
            or AudioPlaybackState.Failed
            or AudioPlaybackState.ReleaseUnknown
            or AudioPlaybackState.Closed)
        {
            return AudioTransportCommandStatus.NoChange;
        }

        return command switch
        {
            AudioTransportCommand.Play
                when _blockedEntries.ContainsKey(current.EntryId) =>
                AudioTransportCommandStatus.NoChange,
            AudioTransportCommand.Play
                when _state is not (AudioPlaybackState.Paused
                    or AudioPlaybackState.Stopped
                    or AudioPlaybackState.Ended) =>
                AudioTransportCommandStatus.NoChange,
            AudioTransportCommand.Pause
                when _source is null || !_prepared || _playbackId == Guid.Empty
                    || _state is not (AudioPlaybackState.Playing
                        or AudioPlaybackState.Buffering
                        or AudioPlaybackState.Ended) =>
                AudioTransportCommandStatus.NoChange,
            AudioTransportCommand.Next
                when !HasNextLocked(current.EntryId) =>
                AudioTransportCommandStatus.NoChange,
            AudioTransportCommand.Previous
                when !HasPreviousLocked(current.EntryId) =>
                AudioTransportCommandStatus.NoChange,
            AudioTransportCommand.Seek
                when _source is null || !_prepared
                    || _duration is not TimeSpan seekDuration
                    || seekDuration <= TimeSpan.Zero
                    || _playbackId == Guid.Empty
                    || requestedPosition is not TimeSpan seekPosition
                    || seekPosition < TimeSpan.Zero
                    || seekPosition > seekDuration =>
                AudioTransportCommandStatus.NoChange,
            _ => AudioTransportCommandStatus.Applied
        };
    }

    private bool IsTransportTicketCurrentLocked(
        AudioTransportTicket ticket)
    {
        AudioQueueEntry? current = CurrentLocked();
        return current is not null
            && ReferenceEquals(ticket.Issuer, this)
            && ReferenceEquals(ticket.Binding, Binding)
            && ticket.Binding.Matches(Binding)
            && ticket.EntryId == current.EntryId
            && ticket.AssetId == current.Asset.AssetId
            && ticket.Entry.Asset.ExpectedMetadataVersion
                == current.Asset.ExpectedMetadataVersion
            && ticket.SelectionEpoch == _selectionEpoch
            && ticket.PlaybackId == _playbackId
            && (_store is null || _storeLoaded);
    }

    private bool HasNextLocked(Guid currentEntryId)
    {
        int index = _playbackOrder.IndexOf(currentEntryId);
        return index >= 0
            && (index < _playbackOrder.Count - 1
                || _repeatMode == AudioRepeatMode.All);
    }

    private bool HasPreviousLocked(Guid currentEntryId)
    {
        int index = _playbackOrder.IndexOf(currentEntryId);
        return index > 0
            || index == 0 && _repeatMode == AudioRepeatMode.All;
    }

    public Task SetQueueAsync(
        IReadOnlyList<AudioQueueEntry> entries,
        Guid? selectedEntryId,
        CancellationToken token,
        Func<bool>? canCommit = null) =>
        SetQueueCoreAsync(CopySelectedQueue(entries, selectedEntryId),
            selectedEntryId, token, canCommit, throwIfSuperseded: true);

    /// <summary>
    /// Binds playback to this library request and the actual queue it installed.
    /// False means playback was superseded. A completed queue write is not undone.
    /// </summary>
    public async Task<bool> SetQueueAndPlayIfCurrentAsync(
        IReadOnlyList<AudioQueueEntry> entries,
        Guid selectedEntryId,
        Func<bool> stillCurrent,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stillCurrent);
        if (!stillCurrent())
            return false;

        long? revision = await SetQueueCoreAsync(CopySelectedQueue(entries, selectedEntryId),
            selectedEntryId, token, stillCurrent, throwIfSuperseded: false);
        if (revision is null || !stillCurrent())
            return false;

        // Another command may enter the session while the queue save completes.
        // Never turn a later queue's current entry into the target of this Play.
        bool admitted = false;
        await ExecuteAsync(async ct =>
        {
            if (!stillCurrent())
                return;
            lock (_sync)
            {
                if (_closing || _closed || ct.IsCancellationRequested
                    || _selectionEpoch != revision || CurrentLocked()?.EntryId != selectedEntryId)
                {
                    return;
                }
                _commandRevision++;
                admitted = true;
            }
            await PlayCoreAsync(ct);
            await TryAutomaticSaveAsync();
        }, token, automatic: true, persistAfter: false);
        return admitted;
    }

    private static List<AudioQueueEntry> CopySelectedQueue(
        IReadOnlyList<AudioQueueEntry> entries, Guid? selectedEntryId)
    {
        List<AudioQueueEntry> next = CopyQueue(entries);
        if (selectedEntryId is Guid selected && !next.Any(entry => entry.EntryId == selected))
            throw new AudioException(AudioErrorCode.QueueInvalid);
        return next;
    }

    private async Task<long?> SetQueueCoreAsync(
        List<AudioQueueEntry> next,
        Guid? selectedEntryId,
        CancellationToken token,
        Func<bool>? canCommit,
        bool throwIfSuperseded)
    {
        long? revision = null;
        await ExecuteAsync(async cancellationToken =>
        {
            if (canCommit?.Invoke() == false)
            {
                if (!throwIfSuperseded)
                    return;
                throw new AudioException(AudioErrorCode.QueueInvalid);
            }
            bool preserve;
            int selectedIndex;
            lock (_sync)
            {
                if (canCommit is not null)
                {
                    // Rejected requests must not consume a pending natural advance.
                    // Past this point source release and queue replacement finish together.
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_closing || _closed)
                        throw new AudioException(AudioErrorCode.QueueInvalid);
                    _commandRevision++;
                }
                AudioQueueEntry? old = CurrentLocked();
                Guid? desired = selectedEntryId ?? (old is not null && next.Any(entry => entry.EntryId == old.EntryId)
                    ? old.EntryId : next.FirstOrDefault()?.EntryId);
                selectedIndex = desired is Guid id ? next.FindIndex(entry => entry.EntryId == id) : -1;
                preserve = old is not null && selectedIndex >= 0
                    && old == next[selectedIndex];
            }
            if (!preserve) await ReleaseCurrentAsync();
            lock (_sync)
            {
                _queue = next; _index = selectedIndex;
                revision = ++_selectionEpoch;
                RebuildPlaybackOrderLocked();
                foreach (Guid id in _progress.Keys.Where(id => !next.Any(entry => entry.EntryId == id)).ToArray())
                    _progress.Remove(id);
                foreach (Guid id in _blockedEntries.Keys.Where(id => !next.Any(entry => entry.EntryId == id)).ToArray())
                    _blockedEntries.Remove(id);
                if (!preserve) { _state = selectedIndex < 0 ? AudioPlaybackState.Stopped : AudioPlaybackState.Paused; _error = null; }
                MarkDirtyLocked();
            }
            await TryAutomaticSaveAsync();
        }, token, automatic: canCommit is not null, persistAfter: false, metadataOnly: canCommit is not null);
        return revision;
    }

    /// <summary>
    /// Moves one stable queue identity to the visible front or back only if the
    /// caller's queue revision is still current. The operation preserves the
    /// current source, playback state and position; shuffled playback order is
    /// left unchanged because this operation changes the base visible queue.
    /// </summary>
    public Task<AudioQueueBoundaryMoveResult> MoveQueueEntryToBoundaryAsync(
        Guid entryId,
        AudioQueueBoundary boundary,
        long expectedQueueRevision,
        CancellationToken token) =>
        MoveQueueEntryTowardsBoundaryAsync(
            entryId, boundary, singleStep: false, expectedQueueRevision, canCommit: null, token);

    /// <summary>
    /// Moves one row one step or all the way towards the requested edge. Recheck
    /// the owner's lifetime after waiting for storage, outside the session lock.
    /// </summary>
    public async Task<AudioQueueBoundaryMoveResult> MoveQueueEntryTowardsBoundaryAsync(
        Guid entryId,
        AudioQueueBoundary boundary,
        bool singleStep,
        long expectedQueueRevision,
        Func<bool>? canCommit,
        CancellationToken token)
    {
        if (entryId == Guid.Empty || !Enum.IsDefined(boundary))
        {
            throw new AudioException(AudioErrorCode.QueueInvalid);
        }
        if (expectedQueueRevision <= 0)
        {
            throw new AudioException(AudioErrorCode.StateInvalid);
        }

        AudioQueueBoundaryMoveResult result =
            new(
                AudioQueueBoundaryMoveStatus.Stale,
                entryId,
                boundary,
                OriginalIndex: null,
                ResultIndex: null,
                QueueRevisionAfterMove: GetState().QueueRevision);
        await ExecuteAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            bool currentOwner = canCommit?.Invoke() != false;
            lock (_sync)
            {
                ct.ThrowIfCancellationRequested();
                if (!currentOwner || _selectionEpoch != expectedQueueRevision)
                {
                    result = new(
                        AudioQueueBoundaryMoveStatus.Stale,
                        entryId,
                        boundary,
                        OriginalIndex: null,
                        ResultIndex: null,
                        _selectionEpoch);
                    return Task.CompletedTask;
                }

                int originalIndex = _queue.FindIndex(
                    entry => entry.EntryId == entryId);
                if (originalIndex < 0)
                {
                    result = new(
                        AudioQueueBoundaryMoveStatus.NotFound,
                        entryId,
                        boundary,
                        OriginalIndex: null,
                        ResultIndex: null,
                        _selectionEpoch);
                    return Task.CompletedTask;
                }

                int edge = boundary == AudioQueueBoundary.Start ? 0 : _queue.Count - 1;
                int targetIndex = singleStep
                    ? originalIndex + Math.Sign(edge - originalIndex)
                    : edge;
                if (originalIndex == targetIndex)
                {
                    result = new(
                        AudioQueueBoundaryMoveStatus.NoChange,
                        entryId,
                        boundary,
                        originalIndex,
                        targetIndex,
                        _selectionEpoch);
                    return Task.CompletedTask;
                }

                if (!PlaybackOrderMatchesQueueLocked(
                        _playbackOrder))
                {
                    throw new AudioException(
                        AudioErrorCode.StateInvalid);
                }

                Guid? currentEntryId =
                    CurrentLocked()?.EntryId;
                var next = _queue.ToList();
                AudioQueueEntry moved = next[originalIndex];
                next.RemoveAt(originalIndex);
                next.Insert(targetIndex, moved);
                _queue = next;
                _index = currentEntryId is Guid current
                    ? next.FindIndex(entry =>
                        entry.EntryId == current)
                    : -1;
                if (!_shuffle)
                {
                    _playbackOrder = next
                        .Select(entry => entry.EntryId)
                        .ToList();
                }
                _selectionEpoch++;
                MarkDirtyLocked();
                result = new(
                    AudioQueueBoundaryMoveStatus.Moved,
                    entryId,
                    boundary,
                    originalIndex,
                    targetIndex,
                    _selectionEpoch);
            }
            return Task.CompletedTask;
        }, token, automatic: true, metadataOnly: true);
        return result;
    }

    /// <summary>
    /// Removes one stable queue identity only if the queue revision still matches
    /// the caller's observed revision. The returned receipt is sufficient for one
    /// same-session conditional undo and never contains live source or progress.
    /// </summary>
    public async Task<AudioQueueEntryRemovalResult>
        RemoveQueueEntryAsync(
            Guid entryId,
            long expectedQueueRevision,
            CancellationToken token,
            Func<bool>? canCommit = null)
    {
        if (entryId == Guid.Empty)
        {
            throw new AudioException(AudioErrorCode.QueueInvalid);
        }
        if (expectedQueueRevision <= 0)
        {
            throw new AudioException(AudioErrorCode.StateInvalid);
        }

        AudioQueueEntryRemovalResult result =
            new(AudioQueueEntryRemovalStatus.Stale, Removal: null);
        await ExecuteAsync(async ct =>
        {
            ct.ThrowIfCancellationRequested();
            if (canCommit?.Invoke() == false)
                return;

            AudioQueueEntry entry;
            int originalIndex;
            int playbackIndex;
            Guid? previousPlaybackEntryId;
            Guid? nextPlaybackEntryId;
            Guid? selectedAfter;
            string? blockedReason;
            bool preserveCurrent;
            bool wasCurrent;
            lock (_sync)
            {
                ct.ThrowIfCancellationRequested();
                // A stale click can arrive after a newer removal. Its receipt
                // belongs to that newer action and must remain undoable.
                if (_selectionEpoch != expectedQueueRevision)
                    return;

                originalIndex = _queue.FindIndex(
                    item => item.EntryId == entryId);
                if (originalIndex < 0)
                {
                    result = new(
                        AudioQueueEntryRemovalStatus.NotFound,
                        Removal: null);
                    return;
                }

                entry = _queue[originalIndex];
                playbackIndex =
                    _playbackOrder.IndexOf(entryId);
                if (playbackIndex < 0
                    || playbackIndex
                        >= _playbackOrder.Count)
                {
                    result = new(
                        AudioQueueEntryRemovalStatus.Stale,
                        Removal: null);
                    return;
                }
                previousPlaybackEntryId =
                    _playbackOrder.Count <= 1
                        ? null
                        : _playbackOrder[
                            playbackIndex == 0
                                ? _playbackOrder.Count - 1
                                : playbackIndex - 1];
                nextPlaybackEntryId =
                    _playbackOrder.Count <= 1
                        ? null
                        : _playbackOrder[
                            playbackIndex
                                == _playbackOrder.Count - 1
                                ? 0
                                : playbackIndex + 1];
                Guid? currentBefore = CurrentLocked()?.EntryId;
                wasCurrent = currentBefore == entryId;
                preserveCurrent = currentBefore is Guid current
                    && current != entryId;
                selectedAfter = preserveCurrent
                    ? currentBefore
                    : _queue
                        .Where((_, index) => index != originalIndex)
                        .Select(item => (Guid?)item.EntryId)
                        .FirstOrDefault();
                blockedReason =
                    _blockedEntries.TryGetValue(
                        entryId,
                        out string? reason)
                        ? reason
                        : null;
            }

            if (!preserveCurrent)
            {
                await ReleaseCurrentAsync();
            }

            lock (_sync)
            {
                // No other session command can interleave while this async
                // command owns _commands; keep the guard local to the actual
                // mutation in case the source-release path changes state.
                if (_selectionEpoch != expectedQueueRevision)
                {
                    result = new(
                        AudioQueueEntryRemovalStatus.Stale,
                        Removal: null);
                    return;
                }

                List<AudioQueueEntry> next = _queue
                    .Where(item => item.EntryId != entryId)
                    .ToList();
                _queue = next;
                _index = selectedAfter is Guid selected
                    ? next.FindIndex(item =>
                        item.EntryId == selected)
                    : -1;
                _selectionEpoch++;
                UpdatePlaybackOrderAfterRemovalLocked(
                    entryId);
                _progress.Remove(entryId);
                _blockedEntries.Remove(entryId);
                if (!preserveCurrent)
                {
                    _state = _index < 0
                        ? AudioPlaybackState.Stopped
                        : AudioPlaybackState.Paused;
                    _error = null;
                }
                MarkDirtyLocked();
                AudioQueueEntryRemoval receipt =
                    new(
                        entry,
                        originalIndex,
                        wasCurrent,
                        selectedAfter,
                        next.Count == 0,
                        playbackIndex,
                        previousPlaybackEntryId,
                        nextPlaybackEntryId,
                        blockedReason,
                        _selectionEpoch);
                _pendingQueueEntryRemoval = receipt;
                result = new(
                    AudioQueueEntryRemovalStatus.Removed,
                    receipt);
            }
            await TryAutomaticSaveAsync();
        }, token, automatic: true, persistAfter: false, metadataOnly: true);
        return result;
    }

    public bool CanUndoQueueEntryRemoval(
        AudioQueueEntryRemoval removal)
    {
        ArgumentNullException.ThrowIfNull(removal);
        lock (_sync)
        {
            return CanUndoQueueEntryRemovalLocked(removal);
        }
    }

    /// <summary>
    /// Restores exactly one receipt while the same queue revision remains
    /// current. The operation never opens, prepares, plays or restores saved
    /// progress; an unchanged playing source remains untouched.
    /// </summary>
    public async Task<bool> UndoQueueEntryRemovalAsync(
        AudioQueueEntryRemoval removal,
        CancellationToken token,
        Func<bool>? canCommit = null)
    {
        ArgumentNullException.ThrowIfNull(removal);
        if (removal.QueueRevisionAfterRemoval <= 0
            || removal.OriginalIndex < 0
            || removal.OriginalIndex
                > AudioPlaybackSession.MaximumQueueEntries)
        {
            throw new AudioException(AudioErrorCode.StateInvalid);
        }

        bool restored = false;
        await ExecuteAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            if (canCommit?.Invoke() == false)
                return Task.CompletedTask;

            lock (_sync)
            {
                ct.ThrowIfCancellationRequested();
                if (!ReferenceEquals(
                        _pendingQueueEntryRemoval,
                        removal)
                    || !CanUndoQueueEntryRemovalLocked(removal)
                    || removal.OriginalIndex > _queue.Count)
                {
                    if (ReferenceEquals(
                            _pendingQueueEntryRemoval,
                            removal))
                    {
                        _pendingQueueEntryRemoval = null;
                    }
                    return Task.CompletedTask;
                }

                List<AudioQueueEntry> next = _queue.ToList();
                next.Insert(removal.OriginalIndex, removal.Entry);
                if (!TryCreatePlaybackOrderAfterUndoLocked(
                        removal,
                        next,
                        out List<Guid> restoredPlaybackOrder))
                {
                    _pendingQueueEntryRemoval = null;
                    return Task.CompletedTask;
                }
                bool restoreCurrent =
                    removal.WasCurrent
                    && removal.WasQueueEmptyAfterRemoval;
                Guid? selected = restoreCurrent
                    ? removal.Entry.EntryId
                    : removal.CurrentEntryIdAfterRemoval;
                _queue = next;
                _index = selected is Guid id
                    ? next.FindIndex(item => item.EntryId == id)
                    : -1;
                _selectionEpoch++;
                _playbackOrder = restoredPlaybackOrder;
                if (!string.IsNullOrWhiteSpace(
                        removal.BlockedReason))
                {
                    _blockedEntries[removal.Entry.EntryId] =
                        removal.BlockedReason;
                }
                if (restoreCurrent)
                {
                    _state = AudioPlaybackState.Paused;
                    _error = null;
                }
                MarkDirtyLocked();
                _pendingQueueEntryRemoval = null;
                restored = true;
            }
            return TryAutomaticSaveAsync();
        }, token, automatic: true, persistAfter: false, metadataOnly: true);
        return restored;
    }

    private bool CanUndoQueueEntryRemovalLocked(
        AudioQueueEntryRemoval removal)
    {
        if (_closing
            || _closed
            || !ReferenceEquals(
                _pendingQueueEntryRemoval,
                removal)
            || removal.QueueRevisionAfterRemoval
                != _selectionEpoch
            || removal.OriginalIndex < 0
            || removal.OriginalIndex > _queue.Count
            || removal.CurrentEntryIdAfterRemoval
                != CurrentLocked()?.EntryId
            || _queue.Any(item =>
                item.EntryId == removal.Entry.EntryId))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Appends new identities after the current queue without reopening or
    /// replacing the playing source. Existing identities are a no-op.
    /// </summary>
    public async Task<int> AppendQueueEntriesAsync(
        IReadOnlyList<AudioQueueEntry> entries,
        CancellationToken token)
    {
        AudioQueueAppendOutcome? outcome =
            await AppendQueueEntriesCoreAsync(entries, token);
        return outcome?.AddedCount ?? 0;
    }

    /// <summary>
    /// Appends only if the caller is still current after command/store waits
    /// and immediately before queue mutation. Null means the request was
    /// superseded; zero means every requested identity was already queued.
    /// </summary>
    public async Task<int?> AppendQueueEntriesIfAsync(
        IReadOnlyList<AudioQueueEntry> entries,
        Func<bool> stillCurrent,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stillCurrent);
        AudioQueueAppendOutcome? outcome =
            await AppendQueueEntriesWithOutcomeIfAsync(
                entries,
                stillCurrent,
                token);
        return outcome?.AddedCount;
    }

    /// <summary>
    /// Appends as one atomic batch and returns the exact added/duplicate counts
    /// plus whether the queue was empty at mutation time. Null means superseded.
    /// </summary>
    public async Task<AudioQueueAppendOutcome?> AppendQueueEntriesWithOutcomeIfAsync(
        IReadOnlyList<AudioQueueEntry> entries,
        Func<bool> stillCurrent,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(stillCurrent);
        List<AudioQueueEntry> additions =
            CopyQueue(entries, enforceMaximum: false);
        if (!stillCurrent())
        {
            return null;
        }

        AudioQueueAppendOutcome? outcome = null;
        await ExecuteAsync(
            async cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool mutated = false;
                lock (_sync)
                {
                    if (_closing || _closed)
                    {
                        throw new AudioException(
                            AudioErrorCode.Closed);
                    }
                    if (!stillCurrent() || _closing || _closed
                        || cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    var existing = _queue
                        .Select(entry => entry.EntryId)
                        .ToHashSet();
                    AudioQueueEntry[] pending = additions
                        .Where(entry =>
                            !existing.Contains(entry.EntryId))
                        .ToArray();
                    bool queueWasEmpty = _queue.Count == 0;
                    if (pending.Length != 0)
                    {
                        if (_queue.Count + pending.Length
                            > MaximumQueueEntries)
                        {
                            throw new AudioException(
                                AudioErrorCode.QueueFull);
                        }

                        _queue.AddRange(pending);
                        _playbackOrder.AddRange(
                            pending.Select(entry => entry.EntryId));
                        if (_index < 0)
                        {
                            _index = 0;
                            _state = AudioPlaybackState.Paused;
                            _error = null;
                        }
                        _selectionEpoch++;
                        _commandRevision++;
                        MarkDirtyLocked();
                        mutated = true;
                    }
                    outcome = new AudioQueueAppendOutcome(
                        pending.Length,
                        additions.Count - pending.Length,
                        queueWasEmpty,
                        _selectionEpoch);
                }
                if (mutated)
                {
                    await TryAutomaticSaveAsync();
                }
            },
            token,
            automatic: true,
            persistAfter: false,
            metadataOnly: true);
        return outcome;
    }

    private async Task<AudioQueueAppendOutcome?> AppendQueueEntriesCoreAsync(
        IReadOnlyList<AudioQueueEntry> entries,
        CancellationToken token)
    {
        List<AudioQueueEntry> additions = CopyQueue(entries, enforceMaximum: false);
        AudioQueueAppendOutcome? outcome = null;
        await ExecuteAsync(_ =>
        {
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                var existing = _queue
                    .Select(entry => entry.EntryId)
                    .ToHashSet();
                AudioQueueEntry[] pending = additions
                    .Where(entry => !existing.Contains(entry.EntryId))
                    .ToArray();
                bool queueWasEmpty = _queue.Count == 0;
                if (pending.Length != 0)
                {
                    if (_queue.Count + pending.Length
                        > MaximumQueueEntries)
                    {
                        throw new AudioException(
                            AudioErrorCode.QueueFull);
                    }

                    _queue.AddRange(pending);
                    _playbackOrder.AddRange(
                        pending.Select(entry => entry.EntryId));
                    if (_index < 0)
                    {
                        _index = 0;
                        _state = AudioPlaybackState.Paused;
                        _error = null;
                    }
                    _selectionEpoch++;
                    MarkDirtyLocked();
                }
                outcome = new AudioQueueAppendOutcome(
                    pending.Length,
                    additions.Count - pending.Length,
                    queueWasEmpty,
                    _selectionEpoch);
            }
            return Task.CompletedTask;
        }, token, metadataOnly: true);
        return outcome;
    }

    /// <summary>
    /// Moves or inserts one stable queue identity immediately after the current
    /// entry without replacing the current source or changing playback state.
    /// Shuffle and single-track repeat cannot make a next-track promise.
    /// </summary>
    public async Task<AudioQueueInsertionOutcome> MoveOrInsertAfterCurrentAsync(
        AudioQueueEntry entry,
        CancellationToken token)
    {
        List<AudioQueueEntry> validated = CopyQueue([entry]);
        AudioQueueEntry candidate = validated[0];
        AudioQueueInsertionOutcome outcome =
            AudioQueueInsertionOutcome.Unavailable;
        await ExecuteAsync(_ =>
        {
            lock (_sync)
            {
                if (_shuffle
                    || _repeatMode == AudioRepeatMode.One
                    || _index < 0
                    || CurrentLocked() is not AudioQueueEntry current)
                {
                    return Task.CompletedTask;
                }

                int currentIndex = _queue.FindIndex(
                    item => item.EntryId == current.EntryId);
                if (currentIndex < 0)
                {
                    return Task.CompletedTask;
                }

                int[] sameAssetIndices = _queue
                    .Select((item, index) => (item, index))
                    .Where(pair => pair.item.Asset.AssetId
                        == candidate.Asset.AssetId)
                    .Select(pair => pair.index)
                    .ToArray();
                if (sameAssetIndices.Length > 1)
                {
                    outcome = AudioQueueInsertionOutcome.Ambiguous;
                    return Task.CompletedTask;
                }
                int existingIndex = sameAssetIndices.Length == 0
                    ? -1
                    : sameAssetIndices[0];
                if (existingIndex == currentIndex)
                {
                    outcome = AudioQueueInsertionOutcome.NoChange;
                    return Task.CompletedTask;
                }

                AudioQueueEntry placement = existingIndex >= 0
                    ? _queue[existingIndex]
                    : candidate;
                if (existingIndex < 0)
                {
                    if (_queue.Any(item =>
                        item.EntryId == placement.EntryId))
                    {
                        throw new AudioException(
                            AudioErrorCode.QueueInvalid);
                    }
                    if (_queue.Count >= MaximumQueueEntries)
                    {
                        throw new AudioException(
                            AudioErrorCode.QueueFull);
                    }
                }

                if (existingIndex == currentIndex + 1)
                {
                    outcome = AudioQueueInsertionOutcome.NoChange;
                    return Task.CompletedTask;
                }

                var next = _queue.ToList();
                if (existingIndex >= 0)
                {
                    next.RemoveAt(existingIndex);
                }
                int insertionIndex = next.FindIndex(
                    item => item.EntryId == current.EntryId);
                if (insertionIndex < 0)
                {
                    outcome = AudioQueueInsertionOutcome.Unavailable;
                    return Task.CompletedTask;
                }
                next.Insert(insertionIndex + 1, placement);
                _queue = next;
                _index = next.FindIndex(
                    item => item.EntryId == current.EntryId);
                _selectionEpoch++;
                RebuildPlaybackOrderLocked();
                MarkDirtyLocked();
                outcome = existingIndex >= 0
                    ? AudioQueueInsertionOutcome.Moved
                    : AudioQueueInsertionOutcome.Inserted;
            }
            return Task.CompletedTask;
        }, token);
        return outcome;
    }

    /// <summary>
    /// A single-track play-next request bound to the queue the user saw.
    /// Null means the selection or queue was superseded. A current track
    /// or one already placed next is a no-op, even if the queue is full.
    /// </summary>
    public async Task<AudioQueueInsertionOutcome?> MoveOrInsertAfterCurrentIfAsync(
        AudioQueueEntry entry,
        long expectedQueueRevision,
        Guid expectedCurrentEntryId,
        Func<bool> stillCurrent,
        CancellationToken token)
    {
        AudioQueueBatchPlacementResult result = await PlaceAfterCurrentIfAsync(
            [entry], expectedQueueRevision, expectedCurrentEntryId,
            stillCurrent, singleTrack: true, token);
        return result.Outcome switch
        {
            AudioQueueBatchPlacementOutcome.Placed => result.AddedCount == 1
                ? AudioQueueInsertionOutcome.Inserted
                : AudioQueueInsertionOutcome.Moved,
            AudioQueueBatchPlacementOutcome.AlreadyPlaced => AudioQueueInsertionOutcome.NoChange,
            AudioQueueBatchPlacementOutcome.Superseded => null,
            AudioQueueBatchPlacementOutcome.Ambiguous => AudioQueueInsertionOutcome.Ambiguous,
            AudioQueueBatchPlacementOutcome.Unavailable => AudioQueueInsertionOutcome.Unavailable,
            AudioQueueBatchPlacementOutcome.QueueFull => throw new AudioException(AudioErrorCode.QueueFull),
            _ => throw new AudioException(AudioErrorCode.QueueInvalid)
        };
    }

    /// <summary>
    /// Moves and inserts one already display-ordered selection as a single
    /// contiguous block immediately after the current queue entry. Existing
    /// entries retain their exact EntryId, metadata and saved progress. The
    /// expected revision/current id and caller currentness are rechecked under
    /// the command gate before mutation; no-op and rejected batches do not
    /// advance the queue revision or save.
    /// </summary>
    public Task<AudioQueueBatchPlacementResult> PlaceBatchAfterCurrentIfAsync(
        IReadOnlyList<AudioQueueEntry> entries,
        long expectedQueueRevision,
        Guid expectedCurrentEntryId,
        Func<bool> stillCurrent,
        CancellationToken token) =>
        PlaceAfterCurrentIfAsync(
            entries, expectedQueueRevision, expectedCurrentEntryId,
            stillCurrent, singleTrack: false, token);

    private async Task<AudioQueueBatchPlacementResult> PlaceAfterCurrentIfAsync(
        IReadOnlyList<AudioQueueEntry> entries,
        long expectedQueueRevision,
        Guid expectedCurrentEntryId,
        Func<bool> stillCurrent,
        bool singleTrack,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(stillCurrent);
        List<AudioQueueEntry> candidates =
            CopyQueue(entries, enforceMaximum: false);
        if (singleTrack ? candidates.Count != 1 : candidates.Count < 2)
        {
            return new AudioQueueBatchPlacementResult(
                AudioQueueBatchPlacementOutcome.Invalid,
                0,
                0,
                false,
                GetState().QueueRevision);
        }
        if (!stillCurrent())
        {
            return new AudioQueueBatchPlacementResult(
                AudioQueueBatchPlacementOutcome.Superseded,
                0,
                0,
                false,
                GetState().QueueRevision);
        }

        AudioQueueBatchPlacementResult result =
            new(
                AudioQueueBatchPlacementOutcome.Superseded,
                0,
                0,
                false,
                0);
        await ExecuteAsync(
            async cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!stillCurrent())
                {
                    result = new AudioQueueBatchPlacementResult(
                        AudioQueueBatchPlacementOutcome.Superseded,
                        0,
                        0,
                        false,
                        GetState().QueueRevision);
                    return;
                }

                BatchPlacementPlan plan;
                lock (_sync)
                {
                    if (_closing || _closed)
                    {
                        result = new AudioQueueBatchPlacementResult(
                            AudioQueueBatchPlacementOutcome.Superseded,
                            0,
                            0,
                            false,
                            _selectionEpoch);
                        return;
                    }
                    plan = PlanBatchPlacementLocked(
                        candidates,
                        expectedQueueRevision,
                        expectedCurrentEntryId);
                }

                if (!stillCurrent())
                {
                    result = new AudioQueueBatchPlacementResult(
                        AudioQueueBatchPlacementOutcome.Superseded,
                        0,
                        0,
                        false,
                        GetState().QueueRevision);
                    return;
                }
                if (plan.Outcome != AudioQueueBatchPlacementOutcome.Placed)
                {
                    result = new AudioQueueBatchPlacementResult(
                        plan.Outcome,
                        0,
                        0,
                        plan.Outcome
                                == AudioQueueBatchPlacementOutcome.AlreadyPlaced
                            && plan.CurrentWasSelected,
                        plan.QueueRevision);
                    return;
                }

                bool mutated = false;
                lock (_sync)
                {
                    // The final caller callback runs outside this lock. CloseAsync
                    // marks closing/cancels lifetime before waiting for the command
                    // gate, and a callback may cancel its own token; neither may
                    // reach the mutation below.
                    if (_closing
                        || _closed
                        || cancellationToken.IsCancellationRequested)
                    {
                        result = new AudioQueueBatchPlacementResult(
                            AudioQueueBatchPlacementOutcome.Superseded,
                            0,
                            0,
                            false,
                            _selectionEpoch);
                        return;
                    }
                    if (_selectionEpoch != expectedQueueRevision
                        || CurrentLocked()?.EntryId
                            != expectedCurrentEntryId
                        || _shuffle
                        || _repeatMode == AudioRepeatMode.One)
                    {
                        result = new AudioQueueBatchPlacementResult(
                            AudioQueueBatchPlacementOutcome.Superseded,
                            0,
                            0,
                            false,
                            _selectionEpoch);
                        return;
                    }

                    List<AudioQueueEntry> next = plan.NextQueue!;
                    int currentIndex = next.FindIndex(entry =>
                        entry.EntryId == expectedCurrentEntryId);
                    if (currentIndex < 0)
                    {
                        result = new AudioQueueBatchPlacementResult(
                            AudioQueueBatchPlacementOutcome.Superseded,
                            0,
                            0,
                            false,
                            _selectionEpoch);
                        return;
                    }

                    _queue = next;
                    _index = currentIndex;
                    _selectionEpoch++;
                    _commandRevision++;
                    _playbackOrder = next
                        .Select(entry => entry.EntryId)
                        .ToList();
                    MarkDirtyLocked();
                    result = new AudioQueueBatchPlacementResult(
                        AudioQueueBatchPlacementOutcome.Placed,
                        plan.AddedCount,
                        plan.MovedCount,
                        plan.CurrentWasSelected,
                        _selectionEpoch);
                    mutated = true;
                }

                if (mutated)
                {
                    await TryAutomaticSaveAsync();
                }
            },
            token,
            automatic: true,
            persistAfter: false,
            metadataOnly: true);
        return result;
    }

    private BatchPlacementPlan PlanBatchPlacementLocked(
        List<AudioQueueEntry> candidates,
        long expectedQueueRevision,
        Guid expectedCurrentEntryId)
    {
        BatchPlacementPlan Failure(
            AudioQueueBatchPlacementOutcome outcome) =>
            new(outcome, 0, 0, false, _selectionEpoch, null);

        if (expectedQueueRevision <= 0
            || expectedCurrentEntryId == Guid.Empty)
        {
            return Failure(AudioQueueBatchPlacementOutcome.Invalid);
        }
        if (_selectionEpoch != expectedQueueRevision)
        {
            return Failure(AudioQueueBatchPlacementOutcome.Superseded);
        }

        AudioQueueEntry? current = CurrentLocked();
        if (current is null || current.EntryId != expectedCurrentEntryId)
        {
            return Failure(AudioQueueBatchPlacementOutcome.Superseded);
        }
        if (_shuffle || _repeatMode == AudioRepeatMode.One)
        {
            return Failure(AudioQueueBatchPlacementOutcome.Unavailable);
        }

        var assetIndices = new Dictionary<Guid, int>(_queue.Count);
        var ambiguousAssets = new HashSet<Guid>();
        var entryIndices = new Dictionary<Guid, int>(_queue.Count);
        for (int index = 0; index < _queue.Count; index++)
        {
            AudioQueueEntry queued = _queue[index];
            if (!assetIndices.TryAdd(queued.Asset.AssetId, index))
            {
                ambiguousAssets.Add(queued.Asset.AssetId);
            }
            entryIndices[queued.EntryId] = index;
        }

        var candidateAssets = new HashSet<Guid>();
        var block = new List<AudioQueueEntry>(candidates.Count);
        var movingExistingIds = new HashSet<Guid>();
        int addedCount = 0;
        int movedCount = 0;
        bool currentWasSelected = false;
        foreach (AudioQueueEntry candidate in candidates)
        {
            if (!candidateAssets.Add(candidate.Asset.AssetId))
            {
                return Failure(AudioQueueBatchPlacementOutcome.Conflict);
            }
            if (ambiguousAssets.Contains(candidate.Asset.AssetId))
            {
                return Failure(AudioQueueBatchPlacementOutcome.Ambiguous);
            }
            if (assetIndices.TryGetValue(
                    candidate.Asset.AssetId,
                    out int existingIndex))
            {
                AudioQueueEntry existing = _queue[existingIndex];
                if (existing.EntryId == current.EntryId)
                {
                    currentWasSelected = true;
                    continue;
                }
                block.Add(existing);
                movingExistingIds.Add(existing.EntryId);
                movedCount++;
            }
            else
            {
                if (entryIndices.ContainsKey(candidate.EntryId))
                {
                    return Failure(
                        AudioQueueBatchPlacementOutcome.Conflict);
                }
                block.Add(candidate);
                addedCount++;
            }
        }
        if (block.Count == 0)
        {
            return candidates.Count == 1 && currentWasSelected
                ? new BatchPlacementPlan(
                    AudioQueueBatchPlacementOutcome.AlreadyPlaced,
                    0, 0, true, _selectionEpoch, null)
                : Failure(AudioQueueBatchPlacementOutcome.Invalid);
        }
        if (_queue.Count + addedCount > MaximumQueueEntries)
        {
            return Failure(AudioQueueBatchPlacementOutcome.QueueFull);
        }

        var next = new List<AudioQueueEntry>(
            _queue.Count + addedCount);
        bool placed = false;
        foreach (AudioQueueEntry queued in _queue)
        {
            if (queued.EntryId == current.EntryId)
            {
                next.Add(queued);
                next.AddRange(block);
                placed = true;
            }
            else if (!movingExistingIds.Contains(queued.EntryId))
            {
                next.Add(queued);
            }
        }
        if (!placed || next.Count != _queue.Count + addedCount)
        {
            return Failure(AudioQueueBatchPlacementOutcome.Superseded);
        }
        if (next.SequenceEqual(_queue))
        {
            return new BatchPlacementPlan(
                AudioQueueBatchPlacementOutcome.AlreadyPlaced,
                0,
                0,
                currentWasSelected,
                _selectionEpoch,
                null);
        }
        return new BatchPlacementPlan(
            AudioQueueBatchPlacementOutcome.Placed,
            addedCount,
            movedCount,
            currentWasSelected,
            _selectionEpoch,
            next);
    }

    /// <summary>Restores only same-space metadata, always paused, without opening a source or invoking Play.</summary>
    public async Task RestoreAsync(
        AudioQueueSnapshot snapshot,
        CancellationToken token)
    {
        _ = await RestoreCoreAsync(
            snapshot,
            expectedQueueRevision: null,
            token);
    }

    public Task<bool> RestoreIfQueueRevisionAsync(
        AudioQueueSnapshot snapshot,
        long expectedQueueRevision,
        CancellationToken token) =>
        RestoreCoreAsync(snapshot, expectedQueueRevision, token);

    private async Task<bool> RestoreCoreAsync(
        AudioQueueSnapshot snapshot,
        long? expectedQueueRevision,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (expectedQueueRevision is <= 0)
        {
            throw new AudioException(AudioErrorCode.StateInvalid);
        }
        if (snapshot.Space is null || !Binding.SameSpace(snapshot.Space)) throw new AudioException(AudioErrorCode.ContextMismatch);
        List<AudioQueueEntry> entries = CopyQueue(snapshot.Entries);
        List<Guid> order = ValidatePlaybackOrder(entries, snapshot.PlaybackOrder);
        Dictionary<Guid, string> blocked = CopyBlocked(entries, snapshot.BlockedEntries);
        if (!Enum.IsDefined(snapshot.RepeatMode)) throw new AudioException(AudioErrorCode.StateInvalid);
        if (!snapshot.Shuffle && !order.SequenceEqual(entries.Select(entry => entry.EntryId)))
            throw new AudioException(AudioErrorCode.StateInvalid);
        if (snapshot.CurrentEntryId is Guid selected && !entries.Any(entry => entry.EntryId == selected)
            || snapshot.Progress.Count > entries.Count) throw new AudioException(AudioErrorCode.QueueInvalid);
        var progress = new Dictionary<Guid, AudioSavedProgress>();
        foreach (AudioQueueEntry entry in entries)
            if (snapshot.Progress.TryGetValue(entry.EntryId, out AudioSavedProgress? saved))
            {
                if (saved is null || saved.Source is null || saved.Source.AssetId != entry.Asset.AssetId || saved.Position < TimeSpan.Zero
                    || saved.Duration < TimeSpan.Zero || saved.Duration is TimeSpan duration && saved.Position > duration)
                    throw new AudioException(AudioErrorCode.ProgressUnknown);
                progress.Add(entry.EntryId, saved);
            }
        if (progress.Count != snapshot.Progress.Count) throw new AudioException(AudioErrorCode.QueueInvalid);
        bool restored = false;
        await ExecuteAsync(async _ =>
        {
            lock (_sync)
            {
                if (expectedQueueRevision is long expected
                    && (_selectionEpoch != expected
                        || _queue.Count != 0))
                {
                    return;
                }
            }
            await ReleaseCurrentAsync();
            lock (_sync)
            {
                _queue = entries;
                _index = snapshot.CurrentEntryId is Guid id ? entries.FindIndex(entry => entry.EntryId == id)
                    : entries.Count == 0 ? -1 : 0;
                _selectionEpoch++;
                _progress.Clear(); foreach (var pair in progress) _progress.Add(pair.Key, pair.Value);
                _blockedEntries.Clear(); foreach (var pair in blocked) _blockedEntries.Add(pair.Key, pair.Value);
                _repeatMode = snapshot.RepeatMode; _shuffle = snapshot.Shuffle; _playbackOrder = order;
                _state = _index < 0 ? AudioPlaybackState.Stopped : AudioPlaybackState.Paused;
                _position = null; _duration = null; _error = null; _playIntent = false;
                MarkDirtyLocked();
            }
            restored = true;
        }, token);
        return restored;
    }

    public Task PlayAsync(CancellationToken token) => ExecuteAsync(PlayCoreAsync, token);
    public Task PauseAsync(CancellationToken token) => ExecuteAsync(async ct =>
    {
        Guid id;
        lock (_sync) { _playIntent = false; id = _playbackId; }
        if (_source is null) { lock (_sync) _state = AudioPlaybackState.Paused; return; }
        Apply(await _player.PauseAsync(id, ct));
    }, token);

    /// <summary>
    /// Selects one exact queued entry only when the caller's queue revision and
    /// currentness guard still match inside the session command gate. By default
    /// an already-current request has no effect. Only explicit row selection
    /// opts in to reselecting the current entry.
    /// </summary>
    public async Task<AudioQueueEntrySelectionResult>
        SelectQueueEntryIfQueueRevisionAsync(
            AudioQueueEntry expectedEntry,
            long expectedQueueRevision,
            CancellationToken token,
            Func<bool>? canCommit = null,
            bool reselectCurrent = false)
    {
        ArgumentNullException.ThrowIfNull(expectedEntry);
        if (expectedEntry.EntryId == Guid.Empty
            || expectedEntry.Asset is null)
        {
            throw new AudioException(AudioErrorCode.QueueInvalid);
        }
        if (expectedQueueRevision <= 0)
        {
            throw new AudioException(AudioErrorCode.StateInvalid);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            token,
            _lifetimeToken);
        bool acquired = false;
        bool committed = false;
        try
        {
            await _commands.WaitAsync(linked.Token);
            acquired = true;
            if (linked.IsCancellationRequested)
            {
                if (_lifetimeToken.IsCancellationRequested
                    && !token.IsCancellationRequested)
                {
                    return new(
                        AudioQueueEntrySelectionStatus.Closed,
                        expectedEntry.EntryId,
                        GetState().QueueRevision);
                }
                linked.Token.ThrowIfCancellationRequested();
            }

            int next;
            lock (_sync)
            {
                if (_closing || _closed)
                {
                    return new(
                        AudioQueueEntrySelectionStatus.Closed,
                        expectedEntry.EntryId,
                        _selectionEpoch);
                }
                if (_selectionEpoch != expectedQueueRevision)
                {
                    return new(
                        AudioQueueEntrySelectionStatus.Stale,
                        expectedEntry.EntryId,
                        _selectionEpoch);
                }
                next = FindExpectedQueueEntryLocked(expectedEntry);
                if (next < 0)
                {
                    return new(
                        _queue.Any(entry =>
                            entry.EntryId == expectedEntry.EntryId)
                                ? AudioQueueEntrySelectionStatus.Stale
                                : AudioQueueEntrySelectionStatus.NotFound,
                        expectedEntry.EntryId,
                        _selectionEpoch);
                }
            }

            if (canCommit is not null && !canCommit())
            {
                return new(
                    AudioQueueEntrySelectionStatus.Stale,
                    expectedEntry.EntryId,
                    GetState().QueueRevision);
            }

            bool play;
            lock (_sync)
            {
                if (_closing || _closed)
                {
                    return new(
                        AudioQueueEntrySelectionStatus.Closed,
                        expectedEntry.EntryId,
                        _selectionEpoch);
                }
                if (_selectionEpoch != expectedQueueRevision)
                {
                    return new(
                        AudioQueueEntrySelectionStatus.Stale,
                        expectedEntry.EntryId,
                        _selectionEpoch);
                }
                next = FindExpectedQueueEntryLocked(expectedEntry);
                if (next < 0)
                {
                    return new(
                        _queue.Any(entry =>
                            entry.EntryId == expectedEntry.EntryId)
                                ? AudioQueueEntrySelectionStatus.Stale
                                : AudioQueueEntrySelectionStatus.NotFound,
                        expectedEntry.EntryId,
                        _selectionEpoch);
                }
                linked.Token.ThrowIfCancellationRequested();
                if (_index == next && !reselectCurrent)
                {
                    return new(
                        AudioQueueEntrySelectionStatus.AlreadyCurrent,
                        expectedEntry.EntryId,
                        _selectionEpoch);
                }

                play = _state is AudioPlaybackState.Playing
                    or AudioPlaybackState.Buffering;
                _commandRevision++;
                committed = true;
            }

            await EnsureStoreLoadedAsync(linked.Token);
            await SelectCoreAsync(next, play, linked.Token);
            await TryAutomaticSaveAsync();
            return new(
                AudioQueueEntrySelectionStatus.Selected,
                expectedEntry.EntryId,
                GetState().QueueRevision);
        }
        catch (OperationCanceledException)
            when (!acquired
                && _lifetimeToken.IsCancellationRequested
                && !token.IsCancellationRequested)
        {
            return new(
                AudioQueueEntrySelectionStatus.Closed,
                expectedEntry.EntryId,
                GetState().QueueRevision);
        }
        catch (Exception) when (!committed)
        {
            throw;
        }
        catch (AudioException invalid) when (invalid.Code is AudioErrorCode.QueueInvalid
            or AudioErrorCode.QueueFull
            or AudioErrorCode.ProgressUnknown
            or AudioErrorCode.StateInvalid
            or AudioErrorCode.PersistenceUnavailable
            or AudioErrorCode.PersistenceFailed
            or AudioErrorCode.PersistenceConflict
            or AudioErrorCode.RestoreUnmapped)
        {
            throw;
        }
        catch (AudioException unknown)
            when (unknown.Code == AudioErrorCode.ReleaseUnknown)
        {
            lock (_sync)
            {
                _closing = true;
                _state = AudioPlaybackState.ReleaseUnknown;
                _error = AudioErrorCode.ReleaseUnknown;
            }
            throw;
        }
        catch (Exception primary)
        {
            bool releaseUnknown;
            lock (_sync)
            {
                releaseUnknown = _state == AudioPlaybackState.ReleaseUnknown;
            }
            if (!releaseUnknown)
            {
                try
                {
                    await ReleaseCurrentAsync();
                }
                catch (Exception cleanup)
                {
                    primary.Data["audio.source_cleanup_failure"] = cleanup;
                }
            }
            lock (_sync)
            {
                if (_state != AudioPlaybackState.ReleaseUnknown)
                {
                    _state = primary is OperationCanceledException
                        ? AudioPlaybackState.Paused
                        : AudioPlaybackState.Failed;
                    _error = primary is OperationCanceledException
                        ? null
                        : primary is AudioException audio
                            ? audio.Code
                            : AudioErrorCode.PlaybackFailed;
                }
            }
            throw;
        }
        finally
        {
            if (acquired)
            {
                _commands.Release();
                if (committed)
                {
                    NotifyChanged();
                }
            }
        }
    }

    private int FindExpectedQueueEntryLocked(
        AudioQueueEntry expectedEntry)
    {
        int index = _queue.FindIndex(entry =>
            entry.EntryId == expectedEntry.EntryId);
        return index >= 0 && _queue[index] == expectedEntry
            ? index
            : -1;
    }

    public Task SelectAsync(Guid entryId, bool play, CancellationToken token) => ExecuteAsync(async ct =>
    {
        int next;
        lock (_sync) next = _queue.FindIndex(entry => entry.EntryId == entryId);
        if (next < 0) throw new AudioException(AudioErrorCode.QueueInvalid);
        await SelectCoreAsync(next, play, ct);
    }, token);

    public Task NextAsync(CancellationToken token) => ExecuteAsync(async ct =>
    {
        int next; bool play;
        lock (_sync) { next = NextIndexLocked(automatic: false); play = _playIntent; }
        await SelectCoreAsync(next, play, ct);
    }, token);

    public Task PreviousAsync(CancellationToken token) => ExecuteAsync(async ct =>
    {
        int previous; bool play;
        lock (_sync)
        {
            int cursor = CurrentLocked() is { } current ? _playbackOrder.IndexOf(current.EntryId) : -1;
            int target = cursor > 0 ? cursor - 1 : _repeatMode == AudioRepeatMode.All ? _playbackOrder.Count - 1 : 0;
            previous = target >= 0 && target < _playbackOrder.Count
                ? _queue.FindIndex(entry => entry.EntryId == _playbackOrder[target]) : -1;
            play = _playIntent;
        }
        await SelectCoreAsync(previous, play, ct);
    }, token);

    public Task SetPlaybackOptionsAsync(AudioRepeatMode repeatMode, bool shuffle, CancellationToken token)
    {
        if (!Enum.IsDefined(repeatMode)) throw new AudioException(AudioErrorCode.QueueInvalid);
        return ExecuteAsync(_ =>
        {
            lock (_sync)
            {
                _repeatMode = repeatMode;
                if (_shuffle != shuffle) { _shuffle = shuffle; RebuildPlaybackOrderLocked(); }
                _selectionEpoch++;
                MarkDirtyLocked();
            }
            return Task.CompletedTask;
        }, token);
    }

    public Task SeekAsync(TimeSpan position, CancellationToken token)
    {
        if (position < TimeSpan.Zero) throw new AudioException(AudioErrorCode.ProgressUnknown);
        return ExecuteAsync(async ct =>
        {
            Guid id;
            lock (_sync)
            {
                if (_source is null || !_prepared || _duration is null || position > _duration)
                    throw new AudioException(AudioErrorCode.ProgressUnknown);
                id = _playbackId;
            }
            Apply(await _player.SeekAsync(id, position, ct));
        }, token);
    }

    public async Task SetVolumeAsync(
        double volume,
        bool isMuted,
        CancellationToken token)
    {
        if (!double.IsFinite(volume) || volume < 0 || volume > 1)
            throw new AudioException(AudioErrorCode.StateInvalid);
        if (_player is not IAudioPlaybackVolumeAdapter player)
            throw new AudioException(AudioErrorCode.PlaybackFailed);

        lock (_sync)
        {
            if (_closing || _closed)
                throw new AudioException(AudioErrorCode.Closed);
        }
        await _volumeCommands.WaitAsync(token);
        try
        {
            lock (_sync)
            {
                if (_closing || _closed)
                    throw new AudioException(AudioErrorCode.Closed);
            }
            AudioPlaybackSettings applied;
            try
            {
                applied = await player.SetVolumeAsync(
                    volume,
                    isMuted,
                    token);
            }
            catch (AudioException failure)
                when (failure.Data["audio.volume.safe_settings"]
                    is AudioPlaybackSettings safe)
            {
                bool notify = false;
                lock (_sync)
                {
                    if (!_closing && !_closed)
                    {
                        _volume = safe.Volume;
                        _isMuted = safe.IsMuted;
                        notify = true;
                    }
                }
                if (notify)
                    NotifyChanged();
                throw;
            }
            bool appliedNotify = false;
            lock (_sync)
            {
                if (_closing || _closed)
                    throw new AudioException(AudioErrorCode.Closed);
                _volume = applied.Volume;
                _isMuted = applied.IsMuted;
                appliedNotify = true;
            }
            if (appliedNotify)
                NotifyChanged();
        }
        finally
        {
            _volumeCommands.Release();
        }
    }

    public async Task SetPlaybackRateAsync(
        AudioTransportTicket ticket,
        double rate,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (!AudioPlaybackRateOptions.IsSupported(rate))
            throw new AudioException(AudioErrorCode.StateInvalid);
        if (_player is not IAudioPlaybackRateAdapter player)
            throw new AudioException(AudioErrorCode.PlaybackFailed);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            token,
            _lifetimeToken);
        await _commands.WaitAsync(linked.Token);
        try
        {
            Guid playbackId;
            lock (_sync)
            {
                if (_closing || _closed)
                    throw new AudioException(AudioErrorCode.Closed);
                if (!IsPlaybackRateTargetLocked(ticket))
                    throw new AudioException(AudioErrorCode.StateInvalid);
                playbackId = _playbackId;
            }

            AudioPlaybackRateSettings applied;
            try
            {
                applied = await player.SetPlaybackRateAsync(
                    playbackId,
                    rate,
                    linked.Token);
            }
            catch (Exception failure)
                when (failure.Data.Contains(
                        "audio.playback_rate.safe_settings")
                    || failure.Data.Contains(
                        "audio.playback_rate.safety_unknown"))
            {
                bool notify = false;
                lock (_sync)
                {
                    if (!_closing
                        && !_closed
                        && IsPlaybackRateTargetLocked(
                            ticket,
                            requireControllableState: false)
                        && failure.Data[
                            "audio.playback_rate.safe_settings"]
                            is AudioPlaybackRateSettings safe
                        && IsValidObservedPlaybackRate(safe.Rate))
                    {
                        _playbackRate = safe.Rate;
                        notify = true;
                    }
                    else if (!_closing
                        && !_closed
                        && IsPlaybackRateTargetLocked(
                            ticket,
                            requireControllableState: false)
                        && failure.Data[
                            "audio.playback_rate.safety_unknown"]
                            is true)
                    {
                        _playbackRate = null;
                        notify = true;
                    }
                }
                if (notify)
                    NotifyChanged();
                throw;
            }

            bool appliedNotify = false;
            lock (_sync)
            {
                if (_closing || _closed)
                    throw new AudioException(AudioErrorCode.Closed);
                if (!IsPlaybackRateTargetLocked(
                        ticket,
                        requireControllableState: false)
                    || !IsValidObservedPlaybackRate(applied.Rate))
                {
                    throw new AudioException(
                        AudioErrorCode.StateInvalid);
                }
                if (_playbackRate is not double confirmedRate
                    || Math.Abs(confirmedRate - applied.Rate)
                        > 0.0001)
                {
                    _playbackRate = applied.Rate;
                    appliedNotify = true;
                }
            }
            if (appliedNotify)
                NotifyChanged();
        }
        finally
        {
            _commands.Release();
        }
    }

    private async Task SelectCoreAsync(int next, bool play, CancellationToken token)
    {
        await ReleaseCurrentAsync();
        lock (_sync)
        {
            _index = next >= 0 && next < _queue.Count ? next : -1;
            _selectionEpoch++;
            _state = _index < 0 ? AudioPlaybackState.Stopped : AudioPlaybackState.Paused;
            _error = null;
            MarkDirtyLocked();
        }
        if (play && _index >= 0) await PlayCoreAsync(token);
    }

    private async Task PlayCoreAsync(CancellationToken token)
    {
#if TRACEFOLD_AUTO03_AUDIO_METERING
        _acceptanceMeter?.RecordPlayCoreEntered();
#endif
        AudioQueueEntry entry;
        AudioSavedProgress? priorProgress;
        lock (_sync)
        {
            entry = CurrentLocked() ?? throw new AudioException(AudioErrorCode.QueueInvalid);
            if (_blockedEntries.ContainsKey(entry.EntryId))
            {
                _state = AudioPlaybackState.Blocked; _error = AudioErrorCode.RestoreUnmapped;
                throw new AudioException(AudioErrorCode.RestoreUnmapped);
            }
            _progress.TryGetValue(entry.EntryId, out priorProgress);
        }
        if (_source is null)
        {
            if (!_access.Binding.Matches(Binding)) throw new AudioException(AudioErrorCode.ContextMismatch);
            bool rebound = false;
            try
            {
                _source = await _access.OpenAsync(entry.Asset, token)
                    ?? throw new AudioException(AudioErrorCode.SourceUnavailable);
            }
            catch (AudioException stale)
                when (stale.Code == AudioErrorCode.SourceChanged
                    && priorProgress is not null
                    && _access is IAudioSourceAccessSameContentRebind rebind)
            {
                AudioSourceVersion verifiedContent = priorProgress.Source;
                if (!CanRequestSameContentRebind(entry.Asset, verifiedContent))
                    throw;
                _source = await rebind.OpenSameContentAsync(
                    entry.Asset,
                    verifiedContent,
                    token)
                    ?? throw new AudioException(AudioErrorCode.SourceChanged);
                rebound = true;
            }
            AudioSourceVersion version = _source.Version;
            if (!_source.Binding.Matches(Binding)) throw new AudioException(AudioErrorCode.ContextMismatch);
            if (version.AssetId != entry.Asset.AssetId
                || version.MetadataVersion != entry.Asset.ExpectedMetadataVersion)
            {
                if (!rebound
                    || priorProgress is null
                    || !IsVerifiedSameContentRebind(
                        entry.Asset,
                        priorProgress.Source,
                        version))
                    throw new AudioException(AudioErrorCode.SourceChanged);
            }
            else if (rebound)
            {
                throw new AudioException(AudioErrorCode.SourceChanged);
            }
            if (!_source.Content.CanRead || !_source.Content.CanSeek || _source.Content.CanWrite)
                throw new AudioException(AudioErrorCode.SourceUnavailable);
            if (rebound)
            {
                entry = CommitSameContentRebind(
                    entry,
                    priorProgress!.Source,
                    version);
            }
            TimeSpan? resume = null;
            Guid id = Guid.NewGuid();
            lock (_sync)
            {
                _version = version; _playbackId = id; _state = AudioPlaybackState.Unknown;
                _position = null; _duration = null; _error = null;
                if (_progress.TryGetValue(entry.EntryId, out AudioSavedProgress? saved)
                    && !saved.Completed
                    && HasSameVerifiedContent(saved.Source, version))
                {
                    resume = saved.Position;
                }
            }
            token.ThrowIfCancellationRequested();
            _prepared = true; // A partially failed preparation must also be stopped before source release.
#if TRACEFOLD_AUTO03_AUDIO_METERING
            _acceptanceMeter?.RecordPrepareEntered();
#endif
            AudioPlaybackObservation prepared = await _player.PrepareAsync(id, _source, resume, token);
            if (prepared.PlaybackId != id) throw new AudioException(AudioErrorCode.ContextMismatch);
            Apply(prepared);
            if (prepared.State is not (AudioPlaybackState.Paused or AudioPlaybackState.Stopped))
            {
                await ReleaseCurrentAsync();
                lock (_sync) { _state = prepared.State == AudioPlaybackState.Playing ? AudioPlaybackState.Failed : prepared.State; _error = prepared.ErrorCode; }
                return;
            }
        }
        token.ThrowIfCancellationRequested();
        Guid playbackId;
        bool restart;
        lock (_sync) { _playIntent = true; playbackId = _playbackId; restart = _state == AudioPlaybackState.Ended; }
        if (restart) Apply(await _player.SeekAsync(playbackId, TimeSpan.Zero, token));
#if TRACEFOLD_AUTO03_AUDIO_METERING
        _acceptanceMeter?.RecordAdapterPlayEntered();
        AudioPlaybackObservation playback = await _player.PlayAsync(playbackId, token);
        _acceptanceMeter?.RecordAdapterPlayReturned();
        Apply(playback);
#else
        Apply(await _player.PlayAsync(playbackId, token)); // Only measured adapter facts can say Playing.
#endif
    }

    private AudioQueueEntry CommitSameContentRebind(
        AudioQueueEntry expected,
        AudioSourceVersion verifiedContent,
        AudioSourceVersion version)
    {
        lock (_sync)
        {
            AudioQueueEntry current = CurrentLocked()
                ?? throw new AudioException(AudioErrorCode.SourceChanged);
            if (current.EntryId != expected.EntryId
                || current.Asset != expected.Asset)
            {
                throw new AudioException(AudioErrorCode.SourceChanged);
            }
            if (!_progress.TryGetValue(
                    current.EntryId,
                    out AudioSavedProgress? saved)
                || saved.Source != verifiedContent
                || !HasSameVerifiedContent(saved.Source, version))
            {
                throw new AudioException(AudioErrorCode.SourceChanged);
            }

            AudioQueueEntry rebound = current with
            {
                Asset = new AudioAssetReference(
                    current.Asset.AssetId,
                    version.MetadataVersion)
            };
            _queue[_index] = rebound;
            _progress[current.EntryId] = saved with
            {
                Source = version
            };
            MarkDirtyLocked();
            return rebound;
        }
    }

    private static bool CanRequestSameContentRebind(
        AudioAssetReference staleAsset,
        AudioSourceVersion verifiedContent) =>
        verifiedContent.AssetId == staleAsset.AssetId
        && verifiedContent.MetadataVersion == staleAsset.ExpectedMetadataVersion;

    private static bool IsVerifiedSameContentRebind(
        AudioAssetReference staleAsset,
        AudioSourceVersion verifiedContent,
        AudioSourceVersion current) =>
        CanRequestSameContentRebind(staleAsset, verifiedContent)
        && current.AssetId == staleAsset.AssetId
        && current.MetadataVersion > staleAsset.ExpectedMetadataVersion
        && HasSameVerifiedContent(verifiedContent, current);

    private static bool HasSameVerifiedContent(
        AudioSourceVersion first,
        AudioSourceVersion second) =>
        first.AssetId == second.AssetId
        && StringComparer.OrdinalIgnoreCase.Equals(
            first.SourceSha256,
            second.SourceSha256)
        && first.SourceLength == second.SourceLength;

    private void Apply(AudioPlaybackObservation observation)
    {
        lock (_sync)
        {
            if (observation.PlaybackId != _playbackId || _playbackId == Guid.Empty || _closing || _closed) return;
            _state = Enum.IsDefined(observation.State) ? observation.State : AudioPlaybackState.Unknown;
            _position = observation.Position is TimeSpan position && position >= TimeSpan.Zero ? position : null;
            _duration = observation.Duration is TimeSpan duration && duration >= TimeSpan.Zero ? duration : null;
            if (_position > _duration) _position = null;
            _error = observation.ErrorCode;
            _playbackRate =
                observation.PlaybackRate is double measuredRate
                && IsValidObservedPlaybackRate(measuredRate)
                    ? measuredRate
                    : null;
            if (_version is not null && CurrentLocked() is { } entry
                && _version.AssetId == entry.Asset.AssetId && _version.MetadataVersion == entry.Asset.ExpectedMetadataVersion)
            {
                if (_position is TimeSpan actual)
                {
                    var measured = new AudioSavedProgress(_version, actual, _duration, _state == AudioPlaybackState.Ended);
                    if (!_progress.TryGetValue(entry.EntryId, out AudioSavedProgress? old) || old != measured)
                    { _progress[entry.EntryId] = measured; MarkDirtyLocked(); }
                }
                else if (_state == AudioPlaybackState.Ended
                    && _progress.TryGetValue(entry.EntryId, out AudioSavedProgress? saved)
                    && saved.Source == _version && !saved.Completed && saved.Position >= TimeSpan.Zero
                    && (saved.Duration is null || saved.Duration >= saved.Position))
                {
                    // A current-source terminal event is completion evidence even
                    // when its position is Unknown. Preserve the last measured values.
                    _progress[entry.EntryId] = saved with { Completed = true };
                    MarkDirtyLocked();
                }
            }
        }
    }

    private bool IsPlaybackRateTargetLocked(
        AudioTransportTicket ticket,
        bool requireControllableState = true) =>
        ReferenceEquals(ticket.Issuer, this)
        && ticket.Binding.Matches(Binding)
        && Binding.Matches(ticket.Binding)
        && CurrentLocked() is { } current
        && current.EntryId == ticket.EntryId
        && current.Asset.AssetId == ticket.AssetId
        && current.Asset.ExpectedMetadataVersion
            == ticket.Entry.Asset.ExpectedMetadataVersion
        && _selectionEpoch == ticket.SelectionEpoch
        && _playbackId == ticket.PlaybackId
        && _playbackId != Guid.Empty
        && _source is not null
        && _prepared
        && !_closing
        && !_closed
        && (!requireControllableState
            || _state is AudioPlaybackState.Playing
                or AudioPlaybackState.Paused);

    private static bool IsValidObservedPlaybackRate(double? rate) =>
        rate is double value
        && double.IsFinite(value)
        && value > 0;

    private void OnPlaybackChanged(AudioPlaybackObservation observation)
    {
        if (observation.Kind
            == AudioPlaybackObservationKind.PlaybackRateOnly)
        {
            if (ApplyPlaybackRateOnly(observation))
                NotifyChanged();
            return;
        }

        bool advance;
        long revision;
        lock (_sync)
        {
            Apply(observation);
            advance = !_closing && !_closed && observation.PlaybackId == _playbackId
                && _playbackId != Guid.Empty && observation.State == AudioPlaybackState.Ended && _playIntent;
            if (advance) _playIntent = false;
            revision = _commandRevision;
        }
        if (advance) _ = AdvanceAfterEndAsync(observation.PlaybackId, revision);
        NotifyChanged();
        QueueObservedSave();
    }

    private bool ApplyPlaybackRateOnly(
        AudioPlaybackObservation observation)
    {
        lock (_sync)
        {
            if (observation.PlaybackId != _playbackId
                || _playbackId == Guid.Empty
                || _closing
                || _closed)
            {
                return false;
            }

            double? next =
                observation.PlaybackRate is double measuredRate
                && IsValidObservedPlaybackRate(measuredRate)
                    ? measuredRate
                    : null;
            if (_playbackRate == next)
                return false;
            _playbackRate = next;
            return true;
        }
    }

    private async Task AdvanceAfterEndAsync(Guid endedId, long expectedRevision)
    {
        try
        {
            await ExecuteAsync(async ct =>
            {
                int next;
                lock (_sync)
                {
                    if (_playbackId != endedId || _commandRevision != expectedRevision
                        || _state != AudioPlaybackState.Ended) return;
                    next = NextIndexLocked(automatic: true);
                }
                await SelectCoreAsync(next, true, ct);
            }, _lifetimeToken, automatic: true);
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            lock (_sync) if (!_closing && !_closed)
            { _state = AudioPlaybackState.Failed; _error = error is AudioException audio ? audio.Code : AudioErrorCode.PlaybackFailed; }
        }
    }

    private async Task ExecuteAsync(Func<CancellationToken, Task> command, CancellationToken token, bool automatic = false,
        bool initializeStore = true, bool persistAfter = true, bool metadataOnly = false)
    {
        lock (_sync) if (_closing || _closed) throw new AudioException(AudioErrorCode.Closed);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetimeToken);
        await _commands.WaitAsync(linked.Token);
        try
        {
            lock (_sync)
            {
                if (_closing || _closed) throw new AudioException(AudioErrorCode.Closed);
                if (!automatic) _commandRevision++;
            }
            if (initializeStore) await EnsureStoreLoadedAsync(linked.Token);
            await command(linked.Token);
            if (persistAfter) await TryAutomaticSaveAsync();
        }
        catch (OperationCanceledException) when (metadataOnly) { throw; }
        catch (AudioException invalid) when (invalid.Code is AudioErrorCode.QueueInvalid or AudioErrorCode.QueueFull
            or AudioErrorCode.ProgressUnknown
            or AudioErrorCode.StateInvalid or AudioErrorCode.PersistenceUnavailable or AudioErrorCode.PersistenceFailed
            or AudioErrorCode.PersistenceConflict or AudioErrorCode.RestoreUnmapped)
        { throw; } // Invalid metadata commands do not stop a correctly owned playing source.
        catch (AudioException unknown) when (unknown.Code == AudioErrorCode.ReleaseUnknown)
        {
            lock (_sync) { _closing = true; _state = AudioPlaybackState.ReleaseUnknown; _error = AudioErrorCode.ReleaseUnknown; }
            throw; // The accessor can own resources even when Open never returned a lease.
        }
        catch (Exception primary)
        {
            bool releaseUnknown;
            lock (_sync) releaseUnknown = _state == AudioPlaybackState.ReleaseUnknown;
            if (!releaseUnknown)
                try { await ReleaseCurrentAsync(); }
                catch (Exception cleanup) { primary.Data["audio.source_cleanup_failure"] = cleanup; }
            lock (_sync) if (_state != AudioPlaybackState.ReleaseUnknown)
            {
                _state = primary is OperationCanceledException ? AudioPlaybackState.Paused : AudioPlaybackState.Failed;
                _error = primary is OperationCanceledException ? null
                    : primary is AudioException audio ? audio.Code : AudioErrorCode.PlaybackFailed;
            }
            throw;
        }
        finally { _commands.Release(); NotifyChanged(); }
    }

    private async Task ReleaseCurrentAsync()
    {
        lock (_sync) { _playbackId = Guid.Empty; _playIntent = false; }
        if (_source is null && !_prepared) return;
        try
        {
            // Stop is not cancellable by a page leaving; source closure follows confirmed stop.
#if TRACEFOLD_AUTO03_AUDIO_METERING
            _acceptanceMeter?.RecordStopEntered();
#endif
            await _player.StopAsync(CancellationToken.None);
            if (_source is not null) await _source.DisposeAsync();
            _source = null; _prepared = false;
            lock (_sync)
            {
                _version = null; _position = null; _duration = null;
                _state = CurrentLocked() is null ? AudioPlaybackState.Stopped : AudioPlaybackState.Paused;
            }
        }
        catch
        {
            lock (_sync) { _closing = true; _state = AudioPlaybackState.ReleaseUnknown; _error = AudioErrorCode.ReleaseUnknown; }
            throw; // Retain the exact player/source. Close may retry; no replacement session may hide it.
        }
    }

    public AudioPersistentSnapshot GetPersistentSnapshot()
    {
        lock (_sync) return PersistentSnapshotLocked();
    }
    private AudioPersistentSnapshot PersistentSnapshotLocked() => new(AudioPersistentSnapshot.CurrentSchemaVersion,
        AudioPersistentSpaceKey.FromBinding(Binding), Array.AsReadOnly(_queue.ToArray()), CurrentLocked()?.EntryId,
        new ReadOnlyDictionary<Guid, AudioSavedProgress>(new Dictionary<Guid, AudioSavedProgress>(_progress)),
        _repeatMode, _shuffle, Array.AsReadOnly(_playbackOrder.ToArray()),
        new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(_blockedEntries)));

    /// <summary>Explicit metadata restore, always paused. A saved key never supplies a live binding.</summary>
    public Task RestoreSavedAsync(CancellationToken token) => ExecuteAsync(async ct =>
    {
        if (_store is null) throw new AudioException(AudioErrorCode.PersistenceUnavailable);
        await ReleaseCurrentAsync();
        lock (_sync) _storeLoaded = false;
        await LoadStoreCoreAsync(restore: true, ct);
    }, token, initializeStore: false, persistAfter: false);

    public Task FlushAsync(CancellationToken token) => ExecuteAsync(PersistCoreAsync, token,
        automatic: true, persistAfter: false, metadataOnly: true);

    private Task EnsureStoreLoadedAsync(CancellationToken token) => _store is null || _storeLoaded
        ? Task.CompletedTask : LoadStoreCoreAsync(restore: true, token);

    private async Task LoadStoreCoreAsync(bool restore, CancellationToken token)
    {
        if (_store is null) throw new AudioException(AudioErrorCode.PersistenceUnavailable);
        if (!Binding.Matches(_store.Binding)) throw new AudioException(AudioErrorCode.ContextMismatch);
        try
        {
            AudioStoredSession? stored = await _store.LoadAsync(token);
            List<AudioQueueEntry> entries = [];
            List<Guid> order = [];
            var progress = new Dictionary<Guid, AudioSavedProgress>();
            var blocked = new Dictionary<Guid, string>();
            AudioPersistentSnapshot? snapshot = stored?.Snapshot;
            if (stored is not null)
            {
                if (stored.Revision <= 0 || snapshot is null
                    || !AudioPersistentSnapshot.SupportsSchema(snapshot.SchemaVersion)
                    || snapshot.Space is null || !snapshot.Space.Matches(Binding)
                    || !Enum.IsDefined(snapshot.RepeatMode))
                    throw new AudioException(AudioErrorCode.StateInvalid);
                entries = CopyQueue(snapshot.Entries);
                blocked = CopyBlocked(entries, snapshot.BlockedEntries);
                if (snapshot.SchemaVersion == 1 && blocked.Count != 0) throw new AudioException(AudioErrorCode.StateInvalid);
                order = ValidatePlaybackOrder(entries, snapshot.PlaybackOrder);
                if (!snapshot.Shuffle && !order.SequenceEqual(entries.Select(entry => entry.EntryId)))
                    throw new AudioException(AudioErrorCode.StateInvalid);
                if (snapshot.CurrentEntryId is Guid selected && !entries.Any(entry => entry.EntryId == selected)
                    || snapshot.Progress.Count > entries.Count) throw new AudioException(AudioErrorCode.StateInvalid);
                foreach (AudioQueueEntry entry in entries)
                    if (snapshot.Progress.TryGetValue(entry.EntryId, out AudioSavedProgress? saved))
                    {
                        if (saved is null || saved.Source is null || saved.Source.AssetId != entry.Asset.AssetId
                            || saved.Position < TimeSpan.Zero || saved.Duration < TimeSpan.Zero
                            || saved.Duration is TimeSpan duration && saved.Position > duration)
                            throw new AudioException(AudioErrorCode.StateInvalid);
                        progress.Add(entry.EntryId, saved);
                    }
                if (progress.Count != snapshot.Progress.Count) throw new AudioException(AudioErrorCode.StateInvalid);
            }
            lock (_sync)
            {
                if (restore)
                {
                    _queue = entries; _playbackOrder = order;
                    _index = snapshot?.CurrentEntryId is Guid id ? entries.FindIndex(entry => entry.EntryId == id)
                        : entries.Count == 0 ? -1 : 0;
                    _selectionEpoch++;
                    _progress.Clear(); foreach (var pair in progress) _progress.Add(pair.Key, pair.Value);
                    _blockedEntries.Clear(); foreach (var pair in blocked) _blockedEntries.Add(pair.Key, pair.Value);
                    _repeatMode = snapshot?.RepeatMode ?? AudioRepeatMode.Off; _shuffle = snapshot?.Shuffle ?? false;
                    _position = null; _duration = null; _version = null; _playIntent = false;
                    _state = _index < 0 ? AudioPlaybackState.Stopped : AudioPlaybackState.Paused;
                    _dirty = false; _snapshotRevision++;
                }
                _storedRevision = stored?.Revision ?? 0;
                _storeLoaded = true; _persistence = _dirty ? AudioPersistenceStatus.Dirty : AudioPersistenceStatus.Clean;
            }
        }
        catch (OperationCanceledException)
            when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            lock (_sync) _persistence = AudioPersistenceStatus.Failed;
            throw;
        }
    }

    private async Task PersistCoreAsync(CancellationToken token)
    {
        if (_store is null) throw new AudioException(AudioErrorCode.PersistenceUnavailable);
        if (!_storeLoaded || !Binding.Matches(_store.Binding)) throw new AudioException(AudioErrorCode.ContextMismatch);
        AudioPersistentSnapshot snapshot;
        long captured;
        lock (_sync) { snapshot = PersistentSnapshotLocked(); captured = _snapshotRevision; }
        try
        {
            AudioStateSaveResult result = await _store.SaveAsync(_storedRevision, snapshot, token);
            if (result.Status == AudioStateSaveStatus.VersionConflict)
            {
                lock (_sync) _persistence = AudioPersistenceStatus.Conflict;
                throw new AudioException(AudioErrorCode.PersistenceConflict);
            }
            if (result.Status != AudioStateSaveStatus.Saved || result.Revision <= _storedRevision)
                throw new AudioException(AudioErrorCode.StateInvalid);
            lock (_sync)
            {
                _storedRevision = result.Revision;
                _dirty = captured != _snapshotRevision;
                _persistence = _dirty ? AudioPersistenceStatus.Dirty : AudioPersistenceStatus.Clean;
            }
        }
        catch
        {
            lock (_sync) if (_persistence != AudioPersistenceStatus.Conflict) _persistence = AudioPersistenceStatus.Failed;
            throw;
        }
    }

    private async Task TryAutomaticSaveAsync()
    {
        bool save;
        lock (_sync) save = _store is not null && _storeLoaded && _dirty
            && _persistence is not (AudioPersistenceStatus.Conflict or AudioPersistenceStatus.Failed);
        if (!save) return;
        try { await PersistCoreAsync(CancellationToken.None); }
        catch
        {
            lock (_sync) if (_persistence != AudioPersistenceStatus.Conflict) _persistence = AudioPersistenceStatus.Failed;
            // In-memory queue remains authoritative; failure is observable, never a fake successful save.
        }
    }

    private void QueueObservedSave()
    {
        bool schedule;
        lock (_sync)
        {
            schedule = _store is not null && _storeLoaded && _dirty && !_saveQueued && !_closing && !_closed
                && _persistence is not (AudioPersistenceStatus.Conflict or AudioPersistenceStatus.Failed);
            if (schedule) _saveQueued = true;
        }
        if (schedule) _ = Task.Run(SaveObservedAsync); // One coalesced event-driven save, never a progress clock/poller.
    }

    private async Task SaveObservedAsync()
    {
        bool entered = false;
        try
        {
            await _commands.WaitAsync(_lifetimeToken); entered = true;
            lock (_sync) if (_closing || _closed) return;
            await TryAutomaticSaveAsync();
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        finally
        {
            lock (_sync) _saveQueued = false;
            if (entered) _commands.Release();
            NotifyChanged();
            QueueObservedSave(); // If an observation arrived during the write, persist its newer snapshot once.
        }
    }

    private void MarkDirtyLocked()
    {
        _dirty = true; _snapshotRevision++;
        if (_store is not null && _storeLoaded
            && _persistence is not (AudioPersistenceStatus.Conflict or AudioPersistenceStatus.Failed))
            _persistence = AudioPersistenceStatus.Dirty;
    }

    private void NotifyChanged()
    {
        Action? observers = StateChanged;
        if (observers is null) return;
        foreach (Action observer in observers.GetInvocationList().Cast<Action>())
            try { observer(); }
            catch (Exception failure) { lock (_sync) _observerFailure = failure; }
    }

    private void RebuildPlaybackOrderLocked()
    {
        _playbackOrder = _queue.Select(entry => entry.EntryId).ToList();
        if (!_shuffle) return;
        Guid? current = CurrentLocked()?.EntryId;
        if (current is Guid id) _playbackOrder.Remove(id);
        for (int index = _playbackOrder.Count - 1; index > 0; index--)
        {
            int other = _shuffleRandom.Next(index + 1);
            (_playbackOrder[index], _playbackOrder[other]) = (_playbackOrder[other], _playbackOrder[index]);
        }
        if (current is Guid active) _playbackOrder.Insert(0, active);
    }

    private void UpdatePlaybackOrderAfterRemovalLocked(
        Guid removedEntryId)
    {
        if (!_shuffle)
        {
            _playbackOrder = _queue
                .Select(entry => entry.EntryId)
                .ToList();
            return;
        }

        List<Guid> order = _playbackOrder.ToList();
        if (!order.Remove(removedEntryId))
        {
            throw new AudioException(
                AudioErrorCode.StateInvalid);
        }
        RotatePlaybackOrderToCurrentLocked(order);
        if (!PlaybackOrderMatchesQueueLocked(order))
        {
            throw new AudioException(
                AudioErrorCode.StateInvalid);
        }
        _playbackOrder = order;
    }

    private bool TryCreatePlaybackOrderAfterUndoLocked(
        AudioQueueEntryRemoval removal,
        IReadOnlyList<AudioQueueEntry> nextQueue,
        out List<Guid> order)
    {
        if (!_shuffle)
        {
            order = nextQueue
                .Select(entry => entry.EntryId)
                .ToList();
            return true;
        }

        order = _playbackOrder.ToList();
        if (order.Contains(removal.Entry.EntryId))
        {
            order = [];
            return false;
        }

        int? insertionIndex;
        if (order.Count == 0)
        {
            insertionIndex = 0;
        }
        else if (removal.PreviousPlaybackEntryId is Guid previous
            && order.IndexOf(previous) >= 0)
        {
            insertionIndex =
                order.IndexOf(previous) + 1;
        }
        else if (removal.NextPlaybackEntryId is Guid following
            && order.IndexOf(following) >= 0)
        {
            insertionIndex = order.IndexOf(following);
        }
        else
        {
            order = [];
            return false;
        }

        order.Insert(
            insertionIndex.Value,
            removal.Entry.EntryId);
        RotatePlaybackOrderToCurrentLocked(order);
        if (!PlaybackOrderMatchesQueueLocked(
                order,
                nextQueue))
        {
            order = [];
            return false;
        }
        return true;
    }

    private void RotatePlaybackOrderToCurrentLocked(
        List<Guid> order)
    {
        if (CurrentLocked() is not { } current)
        {
            return;
        }
        int index = order.IndexOf(current.EntryId);
        if (index < 0)
        {
            throw new AudioException(
                AudioErrorCode.StateInvalid);
        }
        if (index == 0)
        {
            return;
        }
        Guid[] rotated = order
            .Skip(index)
            .Concat(order.Take(index))
            .ToArray();
        order.Clear();
        order.AddRange(rotated);
    }

    private bool PlaybackOrderMatchesQueueLocked(
        IReadOnlyList<Guid> order,
        IReadOnlyList<AudioQueueEntry>? queue = null)
    {
        queue ??= _queue;
        if (order.Count != queue.Count
            || order.Distinct().Count() != order.Count)
        {
            return false;
        }
        HashSet<Guid> expected = queue
            .Select(entry => entry.EntryId)
            .ToHashSet();
        return expected.Count == queue.Count
            && order.All(expected.Contains);
    }

    private int NextIndexLocked(bool automatic)
    {
        if (_queue.Count == 0) return -1;
        if (automatic && _repeatMode == AudioRepeatMode.One && _index >= 0) return _index;
        int cursor = CurrentLocked() is { } current ? _playbackOrder.IndexOf(current.EntryId) : -1;
        int next = cursor + 1;
        if (next >= _playbackOrder.Count)
        {
            if (_repeatMode != AudioRepeatMode.All) return -1;
            Guid? previous = CurrentLocked()?.EntryId;
            RebuildPlaybackOrderLocked();
            if (_shuffle && _playbackOrder.Count > 1 && _playbackOrder[0] == previous)
                (_playbackOrder[0], _playbackOrder[1]) = (_playbackOrder[1], _playbackOrder[0]);
            next = 0;
        }
        return _queue.FindIndex(entry => entry.EntryId == _playbackOrder[next]);
    }

    private static List<Guid> ValidatePlaybackOrder(IReadOnlyList<AudioQueueEntry> entries, IReadOnlyList<Guid>? order)
    {
        if (order is null) return entries.Select(entry => entry.EntryId).ToList();
        int count = order.Count;
        if (count != entries.Count || count is < 0 or > MaximumQueueEntries) throw new AudioException(AudioErrorCode.StateInvalid);
        var result = new List<Guid>(count);
        var expected = entries.Select(entry => entry.EntryId).ToHashSet();
        for (int index = 0; index < count; index++)
        { Guid id = order[index]; if (!expected.Remove(id)) throw new AudioException(AudioErrorCode.StateInvalid); result.Add(id); }
        return result;
    }

    private static Dictionary<Guid, string> CopyBlocked(IReadOnlyList<AudioQueueEntry> entries, IReadOnlyDictionary<Guid, string>? blocked)
    {
        var result = new Dictionary<Guid, string>();
        if (blocked is null) return result;
        if (blocked.Count < 0 || blocked.Count > entries.Count) throw new AudioException(AudioErrorCode.StateInvalid);
        foreach (AudioQueueEntry entry in entries)
            if (blocked.TryGetValue(entry.EntryId, out string? reason))
            {
                if (!AudioRestoreMetadata.ValidReason(reason)) throw new AudioException(AudioErrorCode.StateInvalid);
                result.Add(entry.EntryId, reason);
            }
        if (result.Count != blocked.Count) throw new AudioException(AudioErrorCode.StateInvalid);
        return result;
    }

    public async Task CloseAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_sync) { if (_closed) return; _closing = true; }
        Exception? cancellationFailure = null;
        Exception? persistenceFailure = null;
        try { _lifetime.Cancel(); } catch (Exception failure) { cancellationFailure = failure; }
        // Once close begins, caller cancellation cannot bypass owned-resource drain.
        await _commands.WaitAsync(CancellationToken.None);
        await _volumeCommands.WaitAsync(CancellationToken.None);
        try
        {
            lock (_sync) if (_closed) return;
            await ReleaseCurrentAsync();
            if (_store is not null && _storeLoaded && _dirty)
            {
                try { await PersistCoreAsync(CancellationToken.None); }
                catch (Exception failure)
                {
                    persistenceFailure = failure;
                    failure.Data["audio.unsaved_snapshot"] = GetPersistentSnapshot();
                }
            }
            try
            {
                await _player.DisposeAsync();
                // The real accessor may own an Open failure's unreturned stream/use.
                // Normal lease disposal alone does not prove those resources drained.
                if (_access is IAsyncDisposable ownedAccess) await ownedAccess.DisposeAsync();
            }
            catch (Exception failure)
            {
                if (persistenceFailure is not null) failure.Data["audio.persistence_failure"] = persistenceFailure;
                lock (_sync) { _state = AudioPlaybackState.ReleaseUnknown; _error = AudioErrorCode.ReleaseUnknown; }
                throw;
            }
            _player.PlaybackChanged -= OnPlaybackChanged;
            lock (_sync)
            {
                _closed = true; _state = AudioPlaybackState.Closed;
                _error = persistenceFailure is null ? null : AudioErrorCode.PersistenceFailed;
            }
            _lifetime.Dispose();
        }
        catch (Exception cleanup) when (cancellationFailure is not null)
        {
            cancellationFailure.Data["audio.close_cleanup_failure"] = cleanup;
            ExceptionDispatchInfo.Capture(cancellationFailure).Throw();
            throw;
        }
        finally
        {
            _volumeCommands.Release();
            _commands.Release();
            NotifyChanged();
#if TRACEFOLD_AUTO03_AUDIO_METERING
            _acceptanceMeter?.Complete();
#endif
        }
        if (cancellationFailure is not null)
        {
            if (persistenceFailure is not null) cancellationFailure.Data["audio.close_persistence_failure"] = persistenceFailure;
            ExceptionDispatchInfo.Capture(cancellationFailure).Throw();
        }
        if (persistenceFailure is not null) ExceptionDispatchInfo.Capture(persistenceFailure).Throw();
    }
    public ValueTask DisposeAsync() => new(CloseAsync(CancellationToken.None));

    private sealed record BatchPlacementPlan(
        AudioQueueBatchPlacementOutcome Outcome,
        int AddedCount,
        int MovedCount,
        bool CurrentWasSelected,
        long QueueRevision,
        List<AudioQueueEntry>? NextQueue);
    private AudioQueueEntry? CurrentLocked() => _index >= 0 && _index < _queue.Count ? _queue[_index] : null;
    private static List<AudioQueueEntry> CopyQueue(
        IReadOnlyList<AudioQueueEntry> entries,
        bool enforceMaximum = true)
    {
        ArgumentNullException.ThrowIfNull(entries);
        int count = entries.Count;
        if (count < 0 || (enforceMaximum && count > MaximumQueueEntries))
            throw new AudioException(AudioErrorCode.QueueInvalid);
        var result = new List<AudioQueueEntry>(count);
        var ids = new HashSet<Guid>();
        for (int index = 0; index < count; index++)
        {
            AudioQueueEntry entry = entries[index];
            if (entry is null || entry.EntryId == Guid.Empty || entry.Asset is null || !ids.Add(entry.EntryId))
                throw new AudioException(AudioErrorCode.QueueInvalid);
            result.Add(entry);
        }
        return result;
    }
}
