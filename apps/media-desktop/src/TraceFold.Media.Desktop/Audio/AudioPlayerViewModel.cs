using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Audio;

/// <summary>
/// Owned by Desktop UI code. Infrastructure supplies the current admitted-space
/// session; this type never creates source access, leases or a second playlist.
/// </summary>
public interface IAudioLibrarySessionProvider
{
    Task<AudioPlaybackSession> GetOrCreateAsync(
        CancellationToken cancellationToken);
}

public sealed record AudioLibraryTrack(
    Guid AssetId,
    long MetadataVersion,
    string DisplayName,
    string? Artist,
    string? Album,
    TimeSpan? Duration,
    bool IsAvailable,
    string? AlbumArtist = null,
    string? TrackNumber = null,
    string? DiscNumber = null,
    string? Year = null,
    AudioMetadataOrigin? AlbumOrigin = null,
    AudioMetadataOrigin? AlbumArtistOrigin = null,
    AudioMetadataOrigin? TrackOrigin = null,
    AudioMetadataOrigin? DiscOrigin = null,
    bool QueueMetadataResolved = false,
    string? SongTitle = null,
    bool IsActive = true);

public enum AudioLibraryBatchAppendKind
{
    Added,
    AddedToEmptyQueue,
    AlreadyQueued,
    QueueFull,
    Unavailable,
    Failed
}

public sealed record AudioLibraryBatchAppendResult(
    AudioLibraryBatchAppendKind Kind,
    int AddedCount,
    int DuplicateCount,
    bool QueueWasEmpty,
    string Message);

public enum AudioLibraryBatchPlayNextKind
{
    Placed,
    AlreadyPlaced,
    QueueFull,
    Ambiguous,
    Conflict,
    Unavailable,
    Failed
}

public sealed record AudioLibraryBatchPlayNextResult(
    AudioLibraryBatchPlayNextKind Kind,
    int AddedCount,
    int MovedCount,
    bool CurrentWasSelected,
    long QueueRevision);

public sealed record AudioQueueRow(
    Guid EntryId,
    Guid AssetId,
    string Title,
    string Subtitle,
    string SearchText,
    string MoveUpName,
    string MoveDownName,
    string MoveToStartName,
    string MoveToEndName,
    string RemoveName,
    bool IsCurrent,
    bool CanMoveUp,
    bool CanMoveDown,
    bool CanMoveToStart,
    bool CanMoveToEnd,
    bool QueueMetadataResolved = false,
    string ShowInLibraryLabel = "",
    string ShowInLibraryName = "",
    string? SongTitle = null,
    string SongTitleText = "",
    string DurationText = "",
    string DurationAccessibleText = "")
{
    public Visibility CurrentVisibility =>
        IsCurrent ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MoveUpVisibility =>
        CanMoveUp ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MoveDownVisibility =>
        CanMoveDown ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MoveToStartVisibility =>
        CanMoveToStart ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MoveToEndVisibility =>
        CanMoveToEnd ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SongTitleVisibility =>
        string.IsNullOrWhiteSpace(SongTitleText)
            ? Visibility.Collapsed
            : Visibility.Visible;
}

internal sealed record AudioLibraryNavigationRequest(
    AudioPlaybackSession Session,
    AudioSpaceBinding Binding,
    Guid EntryId,
    Guid AssetId,
    long QueueRevision,
    long RequestVersion,
    bool RequiresCurrentEntry);

internal sealed record PendingClearQueueUndo(
    AudioPlaybackSession Session,
    AudioQueueSnapshot Queue,
    long QueueRevisionAfterClear);

internal sealed record PendingQueueEntryRemovalUndo(
    AudioPlaybackSession Session,
    AudioQueueEntryRemoval Removal,
    string DisplayName);

public sealed partial class AudioPlayerViewModel
    : ObservableObject, IAudioTransportSource
{
    private const string UnknownTimeText = "--:--";

    private readonly IUiDispatcher _dispatcher;
    private readonly IUiStringProvider _strings;
    private readonly IAudioLibrarySessionProvider? _provider;
    private readonly ILibraryQueryService? _queueMetadataQuery;
    private readonly ILibraryActivityNotifier? _libraryActivityNotifier;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly SemaphoreSlim _volumeCommandGate = new(1, 1);
    private readonly SemaphoreSlim _playbackRateCommandGate =
        new(1, 1);
    private readonly object _sync = new();
    private readonly object _initializationSync = new();
    private readonly HashSet<AudioQueueRow> _currentQueueRows =
        new(ReferenceEqualityComparer.Instance);
    private AudioPlaybackSession? _session;
    private AudioSessionState? _state;
    private AudioTransportTicket? _publishedTransportTicket;
    private bool _showRemainingDuration;
    private bool _positionScrubActive;
    private Task? _initializationTask;
    private IReadOnlyDictionary<Guid, AudioLibraryTrack> _tracks =
        new Dictionary<Guid, AudioLibraryTrack>();
    private IReadOnlyDictionary<Guid, AudioLibraryTrack>
        _queueTracks =
            new Dictionary<Guid, AudioLibraryTrack>();
    private IReadOnlyList<Guid> _libraryOrder = [];
    private Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
        _completeLibraryItemsLoader;
    private Func<bool>? _completeLibraryItemsCurrent;
    private Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
        _completeAlbumItemsLoader;
    private long _librarySelectionVersion;
    private AudioLibraryTrack? _selectedTrack;
    private string? _queueSignature;
    private string? _queueLimitNotice;
    private (long Revision, string Message)? _queueEditStatus;
    private long _statusMessageVersion;
    private string? _startupInitializationError;
    private string? _clearQueueStatusMessage;
    private PendingClearQueueUndo? _pendingClearQueueUndo;
    private PendingQueueEntryRemovalUndo?
        _pendingQueueEntryRemovalUndo;
    private bool _sessionClaimedByCommand;
    private bool _transportReady;
    private bool _transportPresentationSealed;
    private string? _transportStatusMessage;
    private bool _stateRefreshRunning;
    private Task? _stateRefreshTask;
    private int _stateRefreshPending;
    private CancellationTokenSource? _queueMetadataCancellation;
    private string? _queueMetadataLookupKey;
    private long _queueMetadataGeneration;
    private long _currentTrackLibraryIdentityVersion;
    private long _currentTrackLibraryRequestVersion;
    private long? _activeCurrentTrackLibraryRequest;
    private string? _currentTrackLibraryStatusMessage;
    private long _volumeCommandVersion;
    private double _desiredVolumePercent = 100;
    private bool _desiredMuted;
    private int _volumeIntentsPending;
    private long _playbackRateCommandVersion;
    private double _desiredPlaybackRate =
        AudioPlaybackRateOptions.Default;
    private int _playbackRateIntentsPending;
    private string? _playbackRateStatusMessage;

    public AudioPlayerViewModel(
        IUiDispatcher dispatcher,
        IUiStringProvider strings,
        IAudioLibrarySessionProvider? provider = null,
        ILibraryQueryService? queueMetadataQuery = null,
        ILibraryActivityNotifier? libraryActivityNotifier = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _provider = provider;
        _queueMetadataQuery = queueMetadataQuery;
        _libraryActivityNotifier = libraryActivityNotifier;
        if (_libraryActivityNotifier is not null)
            _libraryActivityNotifier.Changed += OnLibraryActivityChanged;
        PlayPauseLabel = _strings.Get(UiTextKey.AudioPlay);
        RepeatLabel = FormatRepeat(AudioRepeatMode.Off);
        ShuffleLabel = _strings.Get(UiTextKey.AudioShuffleOff);
        QueueHeading = FormatQueueHeading(_strings, queue: null);
        if (_provider is null)
            StatusMessage = _strings.Get(UiTextKey.AudioProviderUnavailable);
    }

    public event Action? TransportPresentationChanged;

    public ObservableCollection<AudioQueueRow> QueueRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayerVisibility))]
    [NotifyPropertyChangedFor(nameof(CanControlCurrent))]
    [NotifyPropertyChangedFor(nameof(CanShowCurrentTrackInLibrary))]
    public partial bool HasCurrentTrack { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLocateCurrentQueueItem))]
    [NotifyPropertyChangedFor(nameof(CanShowCurrentTrackInLibrary))]
    public partial Guid? CurrentEntryId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowCurrentTrackInLibrary))]
    public partial Guid? CurrentAssetId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeButtonLabel))]
    public partial double VolumePercent { get; private set; } = 100;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeButtonLabel))]
    [NotifyPropertyChangedFor(nameof(MuteLabel))]
    public partial bool IsMuted { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaybackRateButtonLabel))]
    [NotifyPropertyChangedFor(nameof(PlaybackRateAccessibleName))]
    public partial double PlaybackRate { get; private set; } =
        AudioPlaybackRateOptions.Default;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaybackRateButtonLabel))]
    [NotifyPropertyChangedFor(nameof(PlaybackRateAccessibleName))]
    public partial bool IsPlaybackRateKnown { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AudioInspectorVisibility))]
    [NotifyPropertyChangedFor(nameof(PlayerVisibility))]
    [NotifyPropertyChangedFor(nameof(CanPlayAlbum))]
    [NotifyPropertyChangedFor(nameof(CanAppendAlbum))]
    [NotifyPropertyChangedFor(nameof(CanAppendSelected))]
    public partial bool HasSelectedTrack { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanControlCurrent))]
    [NotifyPropertyChangedFor(nameof(CanPlaySelected))]
    [NotifyPropertyChangedFor(nameof(CanPlayAlbum))]
    [NotifyPropertyChangedFor(nameof(CanAppendAlbum))]
    [NotifyPropertyChangedFor(nameof(CanAppendSelected))]
    [NotifyPropertyChangedFor(nameof(CanPrevious))]
    [NotifyPropertyChangedFor(nameof(CanNext))]
    [NotifyPropertyChangedFor(nameof(CanSeek))]
    [NotifyPropertyChangedFor(nameof(CanSeekBackward))]
    [NotifyPropertyChangedFor(nameof(CanSeekForward))]
    [NotifyPropertyChangedFor(nameof(SeekBackwardHelpText))]
    [NotifyPropertyChangedFor(nameof(SeekForwardHelpText))]
    [NotifyPropertyChangedFor(nameof(CanShowCurrentTrackInLibrary))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string CurrentTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CurrentSubtitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CurrentSongTitle { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string CurrentSongTitleText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial Visibility CurrentSongTitleVisibility
    {
        get;
        private set;
    } = Visibility.Collapsed;

    [ObservableProperty]
    public partial string SelectedTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedSongTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedArtist { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedAlbum { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedAlbumArtist { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string SelectedTrackNumber { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string SelectedDiscNumber { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string SelectedYear { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string StateText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PositionText { get; private set; } = "0:00";

    [ObservableProperty]
    public partial string DurationText { get; private set; } = "0:00";

    [ObservableProperty]
    public partial string DurationDisplayText { get; private set; } = "0:00";

    [ObservableProperty]
    public partial double PositionSeconds { get; private set; }

    [ObservableProperty]
    public partial double DurationSeconds { get; private set; }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string QueueHeading { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueDurationSummaryVisibility))]
    public partial string QueueDurationSummary { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string PlayPauseLabel { get; private set; }

    [ObservableProperty]
    public partial string RepeatLabel { get; private set; }

    [ObservableProperty]
    public partial string ShuffleLabel { get; private set; }

    [ObservableProperty]
    public partial AudioRepeatMode RepeatMode { get; private set; }

    [ObservableProperty]
    public partial bool Shuffle { get; private set; }

    public bool ProviderAvailable => _provider is not null;

    public Visibility QueueDurationSummaryVisibility =>
        QueueRows.Count > 0
            && QueueDurationSummary.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanPlaySelected => CanUseSelectedTrack;

    public bool CanPlayAlbum =>
        CanUseSelectedTrack
        && _selectedTrack is
        {
            IsAvailable: true,
            Album: not null,
            AlbumArtist: not null
        } track
        && IsKnown(track.AlbumOrigin)
        && IsKnown(track.AlbumArtistOrigin);

    public bool CanAppendAlbum
    {
        get
        {
            lock (_sync)
            {
                return CanPlayAlbum
                    && _completeAlbumItemsLoader is not null;
            }
        }
    }

    public bool CanAppendSelected => CanUseSelectedTrack;

    private bool CanUseSelectedTrack
    {
        get
        {
            lock (_sync)
            {
                return ProviderAvailable && HasSelectedTrack && !IsBusy
                    && !_transportPresentationSealed
                    && (_state is null || !IsClosingOrClosed(_state))
                    && _selectedTrack is { IsActive: true, IsAvailable: true } selected
                    && _tracks.TryGetValue(selected.AssetId, out var visible)
                    && visible.MetadataVersion == selected.MetadataVersion
                    && visible.IsActive && visible.IsAvailable;
            }
        }
    }

    public bool CanPlayNextSelected =>
        CanAppendSelected
        && CanControlCurrent
        && !_transportPresentationSealed
        && _session is not null
        && _state is { } state
        && !IsClosingOrClosed(state)
        && state.Queue.CurrentEntryId is not null
        && !state.Queue.Shuffle
        && state.Queue.RepeatMode != AudioRepeatMode.One;

    public string AppendSelectedLabel =>
        _strings.Get(UiTextKey.AudioAppendSelected);
    public string AppendAlbumLabel =>
        _strings.Get(UiTextKey.AudioAppendAlbum);
    public string PlayNextSelectedLabel =>
        _strings.Get(UiTextKey.AudioPlayNextSelected);

    public bool CanClearQueue
    {
        get
        {
            lock (_sync)
            {
                return ProviderAvailable
                    && !IsBusy
                    && !_transportPresentationSealed
                    && _session is not null
                    && _state is { } state
                    && !IsClosingOrClosed(state)
                    && state.Queue.Entries.Count > 0;
            }
        }
    }

    public bool CanUndoClearQueue
    {
        get
        {
            lock (_sync)
            {
                return ProviderAvailable
                    && !IsBusy
                    && !_transportPresentationSealed
                    && _session is { } session
                    && _pendingClearQueueUndo is { } undo
                    && ReferenceEquals(session, undo.Session)
                    && _state is { } state
                    && !IsClosingOrClosed(state)
                    && state.Queue.Entries.Count == 0
                    && state.QueueRevision
                        == undo.QueueRevisionAfterClear;
            }
        }
    }

    public bool CanUndoQueueEntryRemoval
    {
        get
        {
            lock (_sync)
            {
                return ProviderAvailable
                    && !IsBusy
                    && !_transportPresentationSealed
                    && _session is { } session
                    && _pendingQueueEntryRemovalUndo is { } undo
                    && ReferenceEquals(session, undo.Session)
                    && _state is { } state
                    && !IsClosingOrClosed(state)
                    && QueueRemovalUndoMatches(state, undo);
            }
        }
    }

    public bool CanLocateCurrentQueueItem =>
        ProviderAvailable
        && !IsBusy
        && !_transportPresentationSealed
        && HasCurrentTrack
        && CurrentEntryId is not null
        && QueueRows.Count > 0;

    public bool CanControlCurrent =>
        ProviderAvailable && HasCurrentTrack && !IsBusy && !IsFailedState;

    public bool CanAdjustVolume =>
        ProviderAvailable
        && !IsBusy
        && !_transportPresentationSealed
        && _session?.SupportsVolume == true
        && _state is { IsClosing: false, IsClosed: false };

    public bool CanAdjustPlaybackRate
    {
        get
        {
            lock (_sync)
                return CanAdjustPlaybackRateLocked();
        }
    }

    private bool IsFailedState => _state?.State is
        AudioPlaybackState.CodecUnknown or
        AudioPlaybackState.Unsupported or
        AudioPlaybackState.Unavailable or
        AudioPlaybackState.Blocked or
        AudioPlaybackState.Failed or
        AudioPlaybackState.ReleaseUnknown or
        AudioPlaybackState.Closed;

    private bool CanSeekBy(TimeSpan offset)
    {
        lock (_sync)
        {
            AudioSessionState? state = _state;
            return ProviderAvailable
                && HasCurrentTrack
                && !IsBusy
                && !_positionScrubActive
                && _transportReady
                && !_transportPresentationSealed
                && _session is not null
                && _publishedTransportTicket is not null
                && state is
                {
                    IsClosing: false,
                    IsClosed: false,
                    State: AudioPlaybackState.Playing
                        or AudioPlaybackState.Paused,
                    Position: TimeSpan position,
                    Duration: TimeSpan duration
                }
                && AudioRelativeSeekPolicy.CanSeek(
                    position,
                    duration,
                    offset);
        }
    }

    private string RelativeSeekHelpText(TimeSpan offset)
    {
        lock (_sync)
        {
            AudioSessionState? state = _state;
            if (!ProviderAvailable
                || !HasCurrentTrack
                || !_transportReady
                || _transportPresentationSealed
                || _session is null
                || _publishedTransportTicket is null
                || state is null
                || state.IsClosing
                || state.IsClosed)
            {
                return _strings.Get(
                    UiTextKey.AudioSeekRelativeUnavailable);
            }
            if (_positionScrubActive)
            {
                return _strings.Get(
                    UiTextKey.AudioSeekRelativeScrubActiveHelp);
            }
            if (state.State is not (AudioPlaybackState.Playing
                or AudioPlaybackState.Paused))
            {
                return _strings.Get(
                    UiTextKey.AudioSeekRelativeStateUnavailable);
            }
            if (state.Position is not TimeSpan position
                || state.Duration is not TimeSpan duration
                || duration <= TimeSpan.Zero
                || position < TimeSpan.Zero
                || position > duration)
            {
                return _strings.Get(
                    UiTextKey.AudioSeekRelativePositionUnavailable);
            }
            if (AudioRelativeSeekPolicy.CanSeek(
                    position,
                    duration,
                    offset))
            {
                return _strings.Get(
                    offset < TimeSpan.Zero
                        ? UiTextKey.AudioSeekBackward10Help
                        : UiTextKey.AudioSeekForward10Help);
            }
            if (offset < TimeSpan.Zero)
            {
                return _strings.Get(
                    UiTextKey.AudioSeekBackward10AtStartHelp);
            }

            return _strings.Get(
                UiTextKey.AudioSeekForward10NearEndHelp);
        }
    }

    public bool CanPrevious
    {
        get
        {
            AudioSessionState? state = _state;
            if (!CanControlCurrent || state?.Queue.CurrentEntryId is not Guid current)
                return false;
            List<Guid> order = (state.Queue.PlaybackOrder
                ?? state.Queue.Entries.Select(entry => entry.EntryId).ToArray())
                .ToList();
            int index = order.IndexOf(current);
            return index > 0
                || index == 0 && state.Queue.RepeatMode == AudioRepeatMode.All;
        }
    }

    public bool CanNext
    {
        get
        {
            AudioSessionState? state = _state;
            if (!CanControlCurrent
                || state?.Queue.CurrentEntryId is not Guid current)
                return false;
            List<Guid> order = (state.Queue.PlaybackOrder
                ?? state.Queue.Entries.Select(entry => entry.EntryId).ToArray())
                .ToList();
            int index = order.IndexOf(current);
            return index >= 0 && (index < order.Count - 1
                || state.Queue.RepeatMode == AudioRepeatMode.All);
        }
    }

    public bool CanSeek =>
        CanControlCurrent && DurationSeconds > 0;

    public bool CanSeekBackward =>
        CanSeekBy(-AudioRelativeSeekPolicy.Interval);

    public bool CanSeekForward =>
        CanSeekBy(AudioRelativeSeekPolicy.Interval);

    public bool IsShowingRemainingDuration
    {
        get
        {
            lock (_sync)
                return _showRemainingDuration;
        }
    }

    public string DurationModeAccessibleName
        => _strings.Get(UiTextKey.AudioMiniPlayerDurationModeName);

    public string DurationModeHelpText
    {
        get
        {
            lock (_sync)
            {
                bool showRemaining = _showRemainingDuration;
                string displayValue = DurationDisplayText;
                if (showRemaining
                    && StringComparer.Ordinal.Equals(
                        displayValue,
                        UnknownTimeText))
                {
                    displayValue = string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey.AudioMiniPlayerRemainingFormat),
                        UnknownTimeText);
                }
                return string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        showRemaining
                            ? UiTextKey
                                .AudioMiniPlayerDurationModeRemainingFormat
                            : UiTextKey
                                .AudioMiniPlayerDurationModeTotalFormat),
                    displayValue);
            }
        }
    }

    public void ToggleDurationDisplayMode()
    {
        AudioSessionState? state;
        AudioTransportTicket? ticket;
        bool showRemaining;
        lock (_sync)
        {
            _showRemainingDuration = !_showRemainingDuration;
            showRemaining = _showRemainingDuration;
            state = _state;
            ticket = _publishedTransportTicket;
        }

        OnPropertyChanged(nameof(IsShowingRemainingDuration));
        OnPropertyChanged(nameof(DurationModeAccessibleName));
        DurationDisplayText = showRemaining
            ? FormatRemainingDuration(state, ticket)
            : DurationText;
        OnPropertyChanged(nameof(DurationModeHelpText));
    }

    public string SeekBackwardButtonText =>
        _strings.Get(UiTextKey.AudioSeekBackward10Button);

    public string SeekForwardButtonText =>
        _strings.Get(UiTextKey.AudioSeekForward10Button);

    public string SeekBackwardAccessibleName =>
        _strings.Get(UiTextKey.AudioSeekBackward10Label);

    public string SeekForwardAccessibleName =>
        _strings.Get(UiTextKey.AudioSeekForward10Label);

    public string SeekBackwardHelpText =>
        RelativeSeekHelpText(-AudioRelativeSeekPolicy.Interval);

    public string SeekForwardHelpText =>
        RelativeSeekHelpText(AudioRelativeSeekPolicy.Interval);

    internal void BeginPositionScrub()
    {
        lock (_sync)
        {
            if (_positionScrubActive)
                return;
            _positionScrubActive = true;
        }
        NotifyRelativeSeekStateChanged();
    }

    internal void EndPositionScrub()
    {
        lock (_sync)
        {
            if (!_positionScrubActive)
                return;
            _positionScrubActive = false;
        }
        NotifyRelativeSeekStateChanged();
    }

    public Visibility AudioInspectorVisibility =>
        HasSelectedTrack ? Visibility.Visible : Visibility.Collapsed;

    public Visibility PlayerVisibility
    {
        get
        {
            lock (_sync)
            {
                bool showEmptyFailure =
                    _clearQueueStatusMessage is not null
                    && _state is { } state
                    && state.Queue.Entries.Count == 0;
                bool showUndo =
                    _session is { } session
                    && _pendingClearQueueUndo is { } undo
                    && ReferenceEquals(session, undo.Session)
                    && _state is { } undoState
                    && !IsClosingOrClosed(undoState)
                    && undoState.QueueRevision
                        == undo.QueueRevisionAfterClear;
                bool showRemoveUndo =
                    _session is { } removalSession
                    && _pendingQueueEntryRemovalUndo is
                        { } removalUndo
                    && ReferenceEquals(
                        removalSession,
                        removalUndo.Session)
                    && _state is { } removalState
                    && !IsClosingOrClosed(removalState)
                    && QueueRemovalUndoMatches(
                        removalState,
                        removalUndo);
                return HasCurrentTrack
                    || showEmptyFailure
                    || showUndo
                    || showRemoveUndo
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }
    }

    public Visibility QueueListVisibility =>
        HasCurrentTrack ? Visibility.Visible : Visibility.Collapsed;

    public Visibility EmptyQueueVisibility =>
        HasCurrentTrack ? Visibility.Collapsed : Visibility.Visible;

    public Visibility UndoClearQueueVisibility =>
        CanUndoClearQueue ? Visibility.Visible : Visibility.Collapsed;

    public Visibility UndoQueueEntryRemovalVisibility =>
        CanUndoQueueEntryRemoval
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string PreviousLabel => _strings.Get(UiTextKey.AudioPrevious);
    public string NextLabel => _strings.Get(UiTextKey.AudioNext);
    public string EmptyQueueText => _strings.Get(UiTextKey.AudioQueueEmpty);
    public string MoveUpLabel => _strings.Get(UiTextKey.AudioMoveUp);
    public string MoveDownLabel => _strings.Get(UiTextKey.AudioMoveDown);
    public string RemoveLabel => _strings.Get(UiTextKey.AudioRemove);
    public string PlaySelectedLabel => _strings.Get(UiTextKey.AudioPlaySelected);
    public string PlayAlbumLabel => _strings.Get(UiTextKey.AudioPlayAlbum);
    public string UndoClearQueueLabel =>
        _strings.Get(UiTextKey.AudioUndoClearQueue);
    public string UndoQueueEntryRemovalLabel =>
        _strings.Get(UiTextKey.AudioUndoRemoveQueueEntry);
    public string LocateCurrentQueueItemLabel =>
        _strings.Get(UiTextKey.AudioLocateCurrentQueueItem);
    public string ShowCurrentTrackInLibraryLabel =>
        _strings.Get(UiTextKey.AudioShowCurrentTrackInLibrary);
    public string ShowCurrentTrackInLibraryAccessibleName =>
        _strings.Get(UiTextKey.AudioShowCurrentTrackInLibraryAccessibleName);
    public string VolumeButtonLabel =>
        IsMuted
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioVolumeMutedFormat),
                VolumePercent)
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioVolumeFormat),
                VolumePercent);
    public string MuteLabel =>
        _strings.Get(
            IsMuted
                ? UiTextKey.AudioUnmute
                : UiTextKey.AudioMute);
    public string PlaybackRateButtonLabel =>
        IsPlaybackRateKnown
            ? FormatPlaybackRate(PlaybackRate)
            : "?";
    public string PlaybackRateAccessibleName =>
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioPlaybackRateAccessibleFormat),
            PlaybackRateButtonLabel);
    public string PlaybackRateMenuTitle =>
        _strings.Get(UiTextKey.AudioPlaybackRateMenuTitle);
    public string PlaybackRateHelpText
    {
        get
        {
            bool unavailable;
            bool unsupported;
            bool unprepared;
            lock (_sync)
            {
                unavailable = !ProviderAvailable;
                unsupported = !unavailable
                    && _session is not null
                    && !_session.SupportsPlaybackRate;
                unprepared = !unavailable
                    && !unsupported
                    && !CanAdjustPlaybackRateLocked();
            }
            if (unavailable)
            {
                return _strings.Get(
                    UiTextKey.AudioPlaybackRateUnavailable);
            }
            if (unsupported)
            {
                return _strings.Get(
                    UiTextKey.AudioPlaybackRateUnsupported);
            }
            if (unprepared)
            {
                return _strings.Get(
                    UiTextKey.AudioPlaybackRateUnprepared);
            }
            return string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioPlaybackRateHelpFormat),
                PlaybackRateButtonLabel);
        }
    }
    public bool CanShowCurrentTrackInLibrary
    {
        get
        {
            lock (_sync)
            {
                return CanShowCurrentTrackInLibraryLocked();
            }
        }
    }

    /// <summary>
    /// Restores only the selected space's saved queue metadata after startup is Ready.
    /// Repeated calls share one result and never open a source or start playback.
    /// </summary>
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (_provider is null)
            return Task.CompletedTask;

        lock (_initializationSync)
        {
            return _initializationTask ??=
                InitializeCoreAsync(cancellationToken);
        }
    }

    public AudioTransportTicket? CaptureTransportTicket()
    {
        lock (_sync)
        {
            return _transportReady && !_transportPresentationSealed
                ? _session?.TryCreateTransportTicket()
                : null;
        }
    }

    public AudioTransportPresentation GetTransportPresentation()
    {
        AudioPlaybackSession? session;
        AudioSessionState? state;
        AudioLibraryTrack? currentTrack = null;
        bool ready;
        lock (_sync)
        {
            session = _session;
            state = _state;
            ready = _transportReady && !_transportPresentationSealed;
            AudioQueueEntry? current = state?.Queue.Entries.FirstOrDefault(
                entry => entry.EntryId == state.Queue.CurrentEntryId);
            if (current is not null)
            {
                currentTrack = FindTrackLocked(current);
            }
        }

        return BuildTransportPresentation(
            state,
            currentTrack,
            ready && session is not null);
    }

    public AudioTransportPublication CaptureTransportPublication()
    {
        lock (_sync)
        {
            AudioPlaybackSession? session = _session;
            if (!_transportReady || _transportPresentationSealed
                || session is null)
            {
                return new(
                    BuildTransportPresentation(
                        state: null,
                        currentTrack: null,
                        sessionAvailable: false),
                    Ticket: null);
            }

            AudioTransportTicket? first =
                session.TryCreateTransportTicket();
            AudioSessionState state = session.GetState();
            AudioTransportTicket? second =
                session.TryCreateTransportTicket();
            AudioLibraryTrack? currentTrack = null;
            if (first is not null && second is not null
                && first.MatchesTarget(second)
                && state.Queue.CurrentEntryId == first.EntryId)
            {
                AudioQueueEntry? current =
                    state.Queue.Entries.FirstOrDefault(
                        entry => entry.EntryId == first.EntryId);
                if (current is not null)
                    currentTrack = FindTrackLocked(current);
            }
            else
            {
                first = null;
                second = null;
            }

            return new(
                BuildTransportPresentation(
                    state,
                    currentTrack,
                    sessionAvailable: true,
                    targetAdmitted: first is not null),
                second);
        }
    }

    private AudioTransportPresentation BuildTransportPresentation(
        AudioSessionState? state,
        AudioLibraryTrack? currentTrack,
        bool sessionAvailable,
        bool? targetAdmitted = null)
    {
        bool isReady = sessionAvailable && state is not null
            && !state.IsClosing && !state.IsClosed;
        bool hasTarget = targetAdmitted
            ?? (isReady && state!.Queue.CurrentEntryId is not null);
        bool failed = state?.State is AudioPlaybackState.CodecUnknown
            or AudioPlaybackState.Unsupported
            or AudioPlaybackState.Unavailable
            or AudioPlaybackState.Blocked
            or AudioPlaybackState.Failed
            or AudioPlaybackState.ReleaseUnknown
            or AudioPlaybackState.Closed;
        bool canPlay = hasTarget && !failed
            && state!.State is AudioPlaybackState.Paused
                or AudioPlaybackState.Stopped
                or AudioPlaybackState.Ended;
        bool canPause = hasTarget && !failed
            && state!.State is AudioPlaybackState.Playing
                or AudioPlaybackState.Buffering
                or AudioPlaybackState.Ended;
        bool canNext = hasTarget && !failed && HasNext(state!);
        bool canPrevious = hasTarget && !failed && HasPrevious(state!);
        bool canSeek = hasTarget && !failed
            && state!.Duration is TimeSpan duration
            && duration > TimeSpan.Zero;

        return new(
            isReady,
            hasTarget,
            currentTrack?.DisplayName ?? _strings.Get(UiTextKey.AudioUnknownTrack),
            currentTrack?.Artist,
            currentTrack?.Album,
            state?.State ?? AudioPlaybackState.Unknown,
            state?.Position,
            state?.Duration,
            canPlay,
            canPause,
            canNext,
            canPrevious,
            canSeek);
    }

    public void SetTransportStatus(string? message)
    {
        lock (_sync)
        {
            if (_transportPresentationSealed)
            {
                return;
            }
            if (StringComparer.Ordinal.Equals(
                _transportStatusMessage,
                message))
            {
                return;
            }
            _transportStatusMessage = message;
        }
        RefreshStatusMessage();
        NotifyTransportPresentationChanged();
    }

    public void SealTransportPresentation()
    {
        AudioPlaybackSession? session;
        CancellationTokenSource? metadataCancellation;
        lock (_sync)
        {
            if (_transportPresentationSealed)
            {
                return;
            }
            _transportPresentationSealed = true;
            _queueEditStatus = null;
            _statusMessageVersion++;
            _transportReady = false;
            Interlocked.Exchange(ref _stateRefreshPending, 0);
            session = _session;
            metadataCancellation = _queueMetadataCancellation;
            _queueMetadataCancellation = null;
            _queueMetadataLookupKey = null;
            _queueMetadataGeneration++;
            _queueTracks =
                new Dictionary<Guid, AudioLibraryTrack>();
            _queueSignature = null;
            _queueLocateSnapshot = null;
            _queueLocatePending = null;
            _queueLocateResultVersion++;
            _activeQueueLocateResults.Clear();
        }
        metadataCancellation?.Cancel();
        if (_libraryActivityNotifier is not null)
            _libraryActivityNotifier.Changed -= OnLibraryActivityChanged;
        if (session is not null)
        {
            session.StateChanged -= OnSessionStateChanged;
        }
        UpdateCurrentSongTitle(null);
        AppendSelectedCommand.NotifyCanExecuteChanged();
        PlayNextSelectedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAppendSelected));
        OnPropertyChanged(nameof(CanPlayNextSelected));
        PlaySelectedCommand.NotifyCanExecuteChanged();
        PlayAlbumCommand.NotifyCanExecuteChanged();
        AppendAlbumCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanPlaySelected));
        OnPropertyChanged(nameof(CanPlayAlbum));
        OnPropertyChanged(nameof(CanAppendAlbum));
        ClearQueueCommand.NotifyCanExecuteChanged();
        UndoQueueEntryRemovalCommand
            .NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanClearQueue));
        OnPropertyChanged(
            nameof(CanUndoQueueEntryRemoval));
        OnPropertyChanged(
            nameof(UndoQueueEntryRemovalVisibility));
        OnPropertyChanged(nameof(CanShowCurrentTrackInLibrary));
        NotifyRelativeSeekStateChanged();
        OnPropertyChanged(nameof(CanAdjustPlaybackRate));
        OnPropertyChanged(nameof(PlaybackRateHelpText));
        NotifyClearQueueUndoStateChanged();
    }

    public Task DrainTransportPresentationAsync(
        CancellationToken cancellationToken)
    {
        Task? refresh;
        lock (_sync)
        {
            refresh = _stateRefreshTask;
        }
        return refresh is null
            ? Task.CompletedTask
            : refresh.WaitAsync(cancellationToken);
    }

    public async Task ExecuteTransportCommandAsync(
        AudioTransportTicket ticket,
        AudioTransportAdmission admission,
        AudioTransportRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(request);
        if (_provider is null || admission.IsRevoked)
        {
            return;
        }
        lock (_sync)
        {
            if (_transportPresentationSealed)
            {
                return;
            }
        }

        await _commandGate.WaitAsync(cancellationToken);
        IsBusy = true;
        try
        {
            AudioPlaybackSession? session;
            lock (_sync)
            {
                if (_transportPresentationSealed)
                {
                    return;
                }
                session = _session;
            }
            if (session is null)
            {
                return;
            }

            await session.ExecuteTransportCommandAsync(
                ticket,
                admission,
                request.Command,
                request.Position,
                cancellationToken);
            RefreshFromSession(session);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.AudioOperationCancelled);
        }
        catch (Exception error)
        {
            RefreshCachedState();
            StatusMessage = ErrorText(error);
        }
        finally
        {
            IsBusy = false;
            _commandGate.Release();
        }
    }

    public void UpdateLibrarySelection(
        LibraryAssetDetailsDto? selectedDetails,
        IReadOnlyList<LibraryAssetDto> libraryItems,
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeLibraryItemsLoader = null,
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeAlbumItemsLoader = null,
        Func<bool>? completeLibraryItemsCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(libraryItems);
        (Dictionary<Guid, AudioLibraryTrack> tracks,
            IReadOnlyList<Guid> order) =
            BuildLibraryTracks(libraryItems);

        AudioLibraryTrack? selected = null;
        if (selectedDetails is
                {
                    Card.MediaKind:
                        TraceFold.Media.Application.Intake.MediaKind.Audio
                } ownedDetails
            && (ownedDetails.Card.LifecycleState is null
                or LibraryLifecycleState.Active)
            && tracks.TryGetValue(
                ownedDetails.Card.Id,
                out AudioLibraryTrack? baseTrack)
            && baseTrack.IsActive
            && baseTrack.MetadataVersion == ownedDetails.Card.MetadataVersion)
        {
            AudioTechnicalMetadata? metadata =
                ownedDetails.AudioMetadata;
            selected = baseTrack with
            {
                Artist = metadata?.Artist?.Value,
                Album = metadata?.Album?.Value,
                Duration = metadata?.Duration is TimeSpan duration
                    && duration > TimeSpan.Zero
                    ? duration
                    : null,
                AlbumArtist = metadata?.AlbumArtist?.Value,
                TrackNumber = metadata?.Track?.Value,
                DiscNumber = metadata?.Disc?.Value,
                Year = metadata?.Year?.Value,
                SongTitle = metadata?.Title?.Value,
                AlbumOrigin = metadata?.Album?.Origin,
                AlbumArtistOrigin = metadata?.AlbumArtist?.Origin,
                TrackOrigin = metadata?.Track?.Origin,
                DiscOrigin = metadata?.Disc?.Origin
            };
            tracks[baseTrack.AssetId] = selected;
        }

        PublishLibrarySelection(
            tracks,
            order,
            selected,
            completeLibraryItemsLoader,
            completeLibraryItemsCurrent,
            completeAlbumItemsLoader,
            preserveAlbumLoader: false);
    }

    public void UpdateLibraryBrowseWindow(
        IReadOnlyList<LibraryAssetDto> libraryItems,
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeLibraryItemsLoader,
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeAlbumItemsLoader = null,
        Func<bool>? completeLibraryItemsCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(libraryItems);
        (Dictionary<Guid, AudioLibraryTrack> tracks,
            IReadOnlyList<Guid> order) =
            BuildLibraryTracks(libraryItems);
        AudioLibraryTrack? selected;
        lock (_sync)
        {
            selected = _selectedTrack;
        }
        if (selected is null
            || !tracks.TryGetValue(selected.AssetId, out var visible)
            || !visible.IsActive
            || visible.MetadataVersion != selected.MetadataVersion)
        {
            selected = null;
        }
        else
        {
            selected = selected with { IsAvailable = visible.IsAvailable };
            tracks[selected.AssetId] = selected;
        }

        PublishLibrarySelection(
            tracks,
            order,
            selected,
            completeLibraryItemsLoader,
            completeLibraryItemsCurrent,
            completeAlbumItemsLoader,
            preserveAlbumLoader: true);

        bool retryMetadata;
        lock (_sync)
        {
            retryMetadata = _queueMetadataLookupKey is not null;
            if (retryMetadata)
                _queueMetadataLookupKey = null;
        }
        if (retryMetadata)
            RefreshCachedState();
    }

    private void PublishLibrarySelection(
        IReadOnlyDictionary<Guid, AudioLibraryTrack> tracks,
        IReadOnlyList<Guid> order,
        AudioLibraryTrack? selected,
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeLibraryItemsLoader,
        Func<bool>? completeLibraryItemsCurrent,
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeAlbumItemsLoader,
        bool preserveAlbumLoader)
    {
        bool queuePresentationChanged =
            UpdateQueueTrackCache(tracks);
        IReadOnlyList<Guid> queueOrder = [];
        string? queueLimitNotice = null;
        if (completeLibraryItemsLoader is null)
        {
            (queueOrder, queueLimitNotice) =
                ApplyLibraryQueueLimit(order, selected);
        }

        lock (_sync)
        {
            bool selectionIdentityChanged =
                _selectedTrack?.AssetId != selected?.AssetId
                || _selectedTrack?.MetadataVersion
                    != selected?.MetadataVersion;
            _librarySelectionVersion++;
            _tracks = tracks;
            _libraryOrder = queueOrder;
            _completeLibraryItemsLoader =
                completeLibraryItemsLoader;
            _completeLibraryItemsCurrent =
                completeLibraryItemsLoader is null
                    ? null
                    : completeLibraryItemsCurrent;
            if (!preserveAlbumLoader
                || completeAlbumItemsLoader is not null)
            {
                _completeAlbumItemsLoader =
                    completeAlbumItemsLoader;
            }
            _selectedTrack = selected;
            _queueSignature = null;
            _queueLimitNotice = queueLimitNotice;
            if (selectionIdentityChanged)
            {
                _queueEditStatus = null;
                _statusMessageVersion++;
            }
        }

        HasSelectedTrack = selected is not null;
        SelectedTitle = selected?.DisplayName ?? string.Empty;
        SelectedArtist = selected?.Artist ?? string.Empty;
        SelectedAlbum = selected?.Album ?? string.Empty;
        string unknown = _strings.Get(UiTextKey.AudioMetadataUnknown);
        SelectedSongTitle = selected is null
            ? string.Empty
            : selected.SongTitle ?? unknown;
        SelectedAlbumArtist = selected is null
            ? string.Empty
            : selected.AlbumArtist ?? unknown;
        SelectedTrackNumber = selected is null
            ? string.Empty
            : selected.TrackNumber ?? unknown;
        SelectedDiscNumber = selected is null
            ? string.Empty
            : selected.DiscNumber ?? unknown;
        SelectedYear = selected is null
            ? string.Empty
            : selected.Year ?? unknown;
        string? transportStatus;
        lock (_sync)
        {
            transportStatus = _transportStatusMessage;
        }
        StatusMessage = !ProviderAvailable
            ? _strings.Get(UiTextKey.AudioProviderUnavailable)
            : !HasSelectedTrack
                ? transportStatus ?? string.Empty
                : selected is { IsAvailable: false }
                    ? _strings.Get(UiTextKey.AudioSourceUnavailable)
                    : transportStatus ?? queueLimitNotice ?? string.Empty;
        PlaySelectedCommand.NotifyCanExecuteChanged();
        PlayAlbumCommand.NotifyCanExecuteChanged();
        AppendAlbumCommand.NotifyCanExecuteChanged();
        AppendSelectedCommand.NotifyCanExecuteChanged();
        PlayNextSelectedCommand.NotifyCanExecuteChanged();
        RefreshPresentation();
        NotifyTransportPresentationChanged();
        if (queuePresentationChanged)
        {
            RefreshCachedState();
        }
    }

    private bool UpdateQueueTrackCache(
        IReadOnlyDictionary<Guid, AudioLibraryTrack> tracks)
    {
        lock (_sync)
        {
            return SyncQueueTrackCacheLocked(tracks);
        }
    }

    private bool SyncQueueTrackCacheLocked(
        IReadOnlyDictionary<Guid, AudioLibraryTrack>? visibleTracks)
    {
        IReadOnlyDictionary<Guid, HashSet<long>> expectedVersions =
            ExpectedQueueMetadataVersions(_state);
        var next = new Dictionary<Guid, AudioLibraryTrack>();
        foreach ((Guid assetId, AudioLibraryTrack track) in _queueTracks)
        {
            if (expectedVersions.TryGetValue(
                    assetId,
                    out HashSet<long>? versions)
                && versions.Contains(track.MetadataVersion))
            {
                next[assetId] = track;
            }
        }

        IReadOnlyDictionary<Guid, AudioLibraryTrack> source =
            visibleTracks ?? _tracks;
        foreach ((Guid assetId, HashSet<long> versions)
            in expectedVersions)
        {
            if (source.TryGetValue(assetId, out AudioLibraryTrack? track)
                && versions.Contains(track.MetadataVersion))
            {
                AudioLibraryTrack merged = next.TryGetValue(
                        assetId,
                        out AudioLibraryTrack? cached)
                    ? MergeTrackMetadata(track, cached)
                    : track;
                next[assetId] = merged;
            }
        }

        if (QueueTrackCachesEqual(_queueTracks, next))
            return false;

        _queueTracks = next;
        _queueSignature = null;
        return true;
    }

    private static IReadOnlyDictionary<Guid, HashSet<long>>
        ExpectedQueueMetadataVersions(AudioSessionState? state)
    {
        if (state is null)
            return new Dictionary<Guid, HashSet<long>>();
        return state.Queue.Entries
            .GroupBy(entry => entry.Asset.AssetId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(entry =>
                        entry.Asset.ExpectedMetadataVersion)
                    .ToHashSet());
    }

    private static bool QueueTrackCachesEqual(
        IReadOnlyDictionary<Guid, AudioLibraryTrack> left,
        IReadOnlyDictionary<Guid, AudioLibraryTrack> right)
    {
        if (left.Count != right.Count)
            return false;
        foreach ((Guid assetId, AudioLibraryTrack track) in left)
        {
            if (!right.TryGetValue(assetId, out AudioLibraryTrack? other)
                || track != other)
            {
                return false;
            }
        }

        return true;
    }

    [RelayCommand(CanExecute = nameof(CanExecutePlaySelected))]
    private Task PlaySelectedAsync(CancellationToken cancellationToken) =>
        ExecuteLibraryPlaybackAsync(album: false, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanExecutePlayAlbum))]
    private Task PlayAlbumAsync(CancellationToken cancellationToken) =>
        ExecuteLibraryPlaybackAsync(album: true, cancellationToken);

    private enum LibraryPlayResult { Admitted, Superseded, UntrustedAlbum }

    private async Task ExecuteLibraryPlaybackAsync(bool album, CancellationToken cancellationToken)
    {
        long version;
        lock (_sync)
        {
            if (!(album ? CanPlayAlbum : CanPlaySelected))
                return;
            version = _librarySelectionVersion;
        }

        AudioPlaybackSession? rejected = null;
        LibraryPlayResult result = LibraryPlayResult.Admitted;
        await ExecuteAsync(async (session, _, token) =>
        {
            result = album
                ? await PlayAlbumCoreAsync(session, version, token)
                : await PlaySelectedCoreAsync(session, version, token);
            if (result != LibraryPlayResult.Admitted)
                rejected = session;
        }, cancellationToken);

        if (rejected is not null)
            ShowLibraryPlayRejection(rejected, result, cancellationToken);
    }

    private void ShowLibraryPlayRejection(
        AudioPlaybackSession session, LibraryPlayResult result, CancellationToken cancellationToken)
    {
        string key = cancellationToken.IsCancellationRequested
            ? UiTextKey.AudioOperationCancelled
            : result == LibraryPlayResult.UntrustedAlbum
                ? UiTextKey.AudioPlayAlbumUnavailable
                : UiTextKey.AudioLibraryPlaySuperseded;
        ShowQueueEditStatus(session, session.GetState(), _strings.Get(key));
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAppendAlbum))]
    private Task AppendAlbumAsync(CancellationToken cancellationToken) =>
        AppendAlbumAndReportAsync(cancellationToken);

    [RelayCommand(CanExecute = nameof(CanExecuteAppendSelected))]
    private Task AppendSelectedAsync(CancellationToken cancellationToken) =>
        EditSelectedQueueAsync(playNext: false, cancellationToken);

    private async Task EditSelectedQueueAsync(bool playNext, CancellationToken cancellationToken)
    {
        AudioLibraryTrack selected;
        long selectionVersion;
        AudioPlaybackSession? owner;
        AudioSessionState? displayed;
        lock (_sync)
        {
            if (!(playNext ? CanPlayNextSelected : CanAppendSelected)
                || _selectedTrack is not { } track)
            {
                return;
            }
            selected = track;
            selectionVersion = _librarySelectionVersion;
            owner = _session;
            displayed = _state;
        }

        AudioPlaybackSession? completed = null;
        string? feedback = null;
        bool superseded = false;
        await ExecuteAsync(async (session, _, token) =>
        {
            if (owner is not null && !ReferenceEquals(owner, session))
                return;

            // Called from the session's commit path. Never take the VM lock here.
            bool Current() => IsQueueSelectionCurrent(session, selectionVersion);
            AudioQueueEntry candidate = CreateQueueEntry(selected);
            if (playNext)
            {
                if (displayed?.Queue.CurrentEntryId is not Guid current)
                    return;

                var outcome = await session.MoveOrInsertAfterCurrentIfAsync(
                    candidate, displayed.QueueRevision, current, Current, token);
                superseded = outcome is null;
                if (outcome is { } value)
                    feedback = PlayNextFeedback(value, selected);
            }
            else
            {
                int? added = await session.AppendQueueEntriesIfAsync([candidate], Current, token);
                superseded = added is null;
                if (added is { } count)
                    feedback = AppendFeedback(count, selected);
            }
            completed = session;
        }, cancellationToken);

        if (completed is null || _transportPresentationSealed
            || !ReferenceEquals(_session, completed)
            || (!superseded && !IsQueueSelectionCurrent(completed, selectionVersion)))
        {
            return;
        }

        var state = completed.GetState();
        if (IsClosingOrClosed(state))
            return;

        if (superseded)
        {
            feedback = _strings.Get(cancellationToken.IsCancellationRequested
                ? UiTextKey.AudioOperationCancelled
                : UiTextKey.AudioQueueEditSuperseded);
        }
        if (feedback is not null)
            ShowQueueEditStatus(completed, state, feedback);
    }

    private string AppendFeedback(int added, AudioLibraryTrack selected) =>
        added == 0
            ? _strings.Get(UiTextKey.AudioAppendAlreadyQueued)
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioAppendAddedFormat),
                selected.DisplayName);

    private string PlayNextFeedback(AudioQueueInsertionOutcome outcome, AudioLibraryTrack selected) =>
        outcome switch
        {
            AudioQueueInsertionOutcome.Inserted => string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioInsertedNextFormat),
                selected.DisplayName),
            AudioQueueInsertionOutcome.Moved => string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioMovedNextFormat),
                selected.DisplayName),
            AudioQueueInsertionOutcome.NoChange =>
                _strings.Get(UiTextKey.AudioInsertNextNoChange),
            AudioQueueInsertionOutcome.Ambiguous =>
                _strings.Get(UiTextKey.AudioInsertNextAmbiguous),
            _ => _strings.Get(UiTextKey.AudioInsertNextUnavailable)
        };

    /// <summary>
    /// Appends exactly the supplied currently selected audio tracks as one
    /// atomic batch. The session gate rechecks both the audio snapshot and
    /// the caller's page/selection currentness immediately before mutation.
    /// </summary>
    public async Task<AudioLibraryBatchAppendResult?>
        AppendLibrarySelectionToQueueAsync(
            IReadOnlyList<LibrarySelectionEntry> selection,
            Func<bool> stillCurrent,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(stillCurrent);
        if (_provider is null)
        {
            return CreateBatchAppendFailure(
                new AudioException(AudioErrorCode.PersistenceUnavailable));
        }
        if (selection.Count < 2 || !stillCurrent())
        {
            return selection.Count < 2
                ? CreateBatchAppendFailure(
                    new AudioException(AudioErrorCode.QueueInvalid))
                : null;
        }

        long selectionVersion;
        AudioQueueEntry[] entries;
        try
        {
            lock (_sync)
            {
                selectionVersion = _librarySelectionVersion;
                entries = BuildBatchQueueEntriesLocked(selection);
            }
        }
        catch (AudioException error)
        {
            return CreateBatchAppendFailure(error);
        }
        if (!stillCurrent())
        {
            return null;
        }

        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            IsBusy = true;
            lock (_sync)
            {
                _sessionClaimedByCommand = true;
                _startupInitializationError = null;
                _queueEditStatus = null;
                _statusMessageVersion++;
            }

            AudioPlaybackSession session;
            try
            {
                session = await EnsureSessionAsync(cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception error)
            {
                return CreateBatchAppendFailure(error);
            }

            if (!IsQueueSelectionCurrent(session, selectionVersion)
                || !stillCurrent())
            {
                return null;
            }

            AudioQueueAppendOutcome? outcome;
            try
            {
                outcome = await session
                    .AppendQueueEntriesWithOutcomeIfAsync(
                        entries,
                        () => IsQueueSelectionCurrent(
                                session,
                                selectionVersion)
                            && stillCurrent(),
                        cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception error)
            {
                return CreateBatchAppendFailure(error);
            }

            if (outcome is null)
            {
                return null;
            }

            bool presentationCurrent;
            lock (_sync)
            {
                presentationCurrent = !_transportPresentationSealed
                    && ReferenceEquals(_session, session);
            }
            string stateStatus = string.Empty;
            if (presentationCurrent)
            {
                AudioSessionState finalState = session.GetState();
                bool canPublish;
                lock (_sync)
                {
                    canPublish = !_transportPresentationSealed
                        && ReferenceEquals(_session, session);
                    if (canPublish
                        && !finalState.IsClosing
                        && !finalState.IsClosed
                        && finalState.Queue.CurrentEntryId is not null)
                    {
                        _transportReady = true;
                    }
                }
                if (canPublish)
                {
                    RefreshFromSession(session);
                    stateStatus = StateErrorText(finalState);
                }
            }
            string appendStatus = FormatBatchAppendStatus(outcome);
            var kind = outcome.AddedCount == 0
                ? AudioLibraryBatchAppendKind.AlreadyQueued
                : outcome.QueueWasEmpty
                    ? AudioLibraryBatchAppendKind.AddedToEmptyQueue
                    : AudioLibraryBatchAppendKind.Added;
            return new AudioLibraryBatchAppendResult(
                kind,
                outcome.AddedCount,
                outcome.DuplicateCount,
                outcome.QueueWasEmpty,
                JoinMessages([appendStatus, stateStatus]));
        }
        finally
        {
            IsBusy = false;
            _commandGate.Release();
            PlaySelectedCommand.NotifyCanExecuteChanged();
            PlayAlbumCommand.NotifyCanExecuteChanged();
            AppendAlbumCommand.NotifyCanExecuteChanged();
            AppendSelectedCommand.NotifyCanExecuteChanged();
            PlayNextSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Places exactly the supplied, display-ordered current selection as one
    /// contiguous block immediately after the current queue entry. The session
    /// command gate rechecks the captured queue revision, current EntryId and
    /// caller currentness before the single atomic mutation and save.
    /// </summary>
    public async Task<AudioLibraryBatchPlayNextResult?>
        PlaceLibrarySelectionAfterCurrentAsync(
            IReadOnlyList<LibrarySelectionEntry> selection,
            Func<bool> stillCurrent,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(stillCurrent);
        if (_provider is null)
        {
            return CreateBatchPlayNextFailure(
                AudioLibraryBatchPlayNextKind.Unavailable,
                0);
        }
        if (selection.Count < 2 || IsBusy)
        {
            return CreateBatchPlayNextFailure(
                AudioLibraryBatchPlayNextKind.Unavailable,
                0);
        }
        if (!stillCurrent())
        {
            return null;
        }

        long selectionVersion;
        AudioQueueEntry[] entries;
        AudioPlaybackSession? sessionSnapshot;
        try
        {
            lock (_sync)
            {
                if (_transportPresentationSealed)
                {
                    return null;
                }
                selectionVersion = _librarySelectionVersion;
                entries = BuildBatchPlayNextEntriesLocked(selection);
                sessionSnapshot = _session;
            }
        }
        catch (AudioException error)
        {
            return CreateBatchPlayNextFailure(error, 0);
        }

        AudioSessionState? initialQueueState = null;
        if (sessionSnapshot is not null)
        {
            if (!IsBatchPlayNextAudioCurrent(
                    sessionSnapshot,
                    selectionVersion))
            {
                return null;
            }
            try
            {
                initialQueueState = sessionSnapshot.GetState();
            }
            catch (Exception error)
            {
                return CreateBatchPlayNextFailure(error, 0);
            }
            if (!IsBatchPlayNextQueueEligible(initialQueueState))
            {
                return CreateBatchPlayNextFailure(
                    AudioLibraryBatchPlayNextKind.Unavailable,
                    initialQueueState.QueueRevision);
            }
            if (!stillCurrent())
            {
                return null;
            }
        }

        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            IsBusy = true;
            lock (_sync)
            {
                _sessionClaimedByCommand = true;
                _startupInitializationError = null;
            }

            AudioPlaybackSession session;
            if (sessionSnapshot is not null)
            {
                session = sessionSnapshot;
            }
            else
            {
                try
                {
                    session = await EnsureSessionAsync(
                        cancellationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
                catch (Exception error)
                {
                    return CreateBatchPlayNextFailure(error, 0);
                }
            }

            if (!IsBatchPlayNextAudioCurrent(session, selectionVersion)
                || !stillCurrent())
            {
                return null;
            }

            AudioSessionState queueState;
            if (initialQueueState is not null
                && ReferenceEquals(session, sessionSnapshot))
            {
                queueState = initialQueueState;
            }
            else
            {
                try
                {
                    queueState = session.GetState();
                }
                catch (Exception error)
                {
                    if (!IsBatchPlayNextAudioCurrent(
                            session,
                            selectionVersion))
                    {
                        return null;
                    }
                    return CreateBatchPlayNextFailure(error, 0);
                }
                if (!IsBatchPlayNextQueueEligible(queueState))
                {
                    return CreateBatchPlayNextFailure(
                        AudioLibraryBatchPlayNextKind.Unavailable,
                        queueState.QueueRevision);
                }
            }

            long expectedQueueRevision = queueState.QueueRevision;
            Guid expectedCurrentEntryId =
                queueState.Queue.CurrentEntryId!.Value;

            AudioQueueBatchPlacementResult outcome;
            try
            {
                outcome = await session
                    .PlaceBatchAfterCurrentIfAsync(
                        entries,
                        expectedQueueRevision,
                        expectedCurrentEntryId,
                        () => IsBatchPlayNextAudioCurrent(
                                session,
                                selectionVersion)
                            && stillCurrent(),
                        cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception error)
            {
                if (!IsBatchPlayNextAudioCurrent(
                        session,
                        selectionVersion))
                {
                    return null;
                }
                return CreateBatchPlayNextFailure(
                    error,
                    expectedQueueRevision);
            }

            if (outcome.Outcome
                == AudioQueueBatchPlacementOutcome.Superseded)
            {
                return null;
            }

            AudioLibraryBatchPlayNextResult mapped =
                MapBatchPlayNextOutcome(outcome);
            if (mapped.Kind is
                AudioLibraryBatchPlayNextKind.Placed
                    or AudioLibraryBatchPlayNextKind.AlreadyPlaced)
            {
                bool presentationCurrent;
                lock (_sync)
                {
                    presentationCurrent = !_transportPresentationSealed
                        && ReferenceEquals(_session, session);
                }
                if (presentationCurrent)
                {
                    RefreshFromSession(session);
                }
            }
            return mapped;
        }
        finally
        {
            IsBusy = false;
            _commandGate.Release();
            PlaySelectedCommand.NotifyCanExecuteChanged();
            PlayAlbumCommand.NotifyCanExecuteChanged();
            AppendAlbumCommand.NotifyCanExecuteChanged();
            AppendSelectedCommand.NotifyCanExecuteChanged();
            PlayNextSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    private AudioQueueEntry[] BuildBatchQueueEntriesLocked(
        IReadOnlyList<LibrarySelectionEntry> selection)
    {
        if (selection.Count < 2)
        {
            throw new AudioException(AudioErrorCode.QueueInvalid);
        }

        var ids = new HashSet<Guid>();
        var ordinals = new HashSet<int>();
        var entries = new List<AudioQueueEntry>(selection.Count);
        foreach (LibrarySelectionEntry item in selection
                     .OrderBy(entry => entry.Ordinal))
        {
            if (!ids.Add(item.AssetId) || !ordinals.Add(item.Ordinal))
            {
                throw new AudioException(AudioErrorCode.QueueInvalid);
            }
            if (!_tracks.TryGetValue(item.AssetId, out AudioLibraryTrack? track)
                || track.MetadataVersion != item.ExpectedMetadataVersion)
            {
                throw new AudioException(AudioErrorCode.SourceChanged);
            }
            if (!track.IsAvailable)
            {
                throw new AudioException(AudioErrorCode.SourceUnavailable);
            }
            entries.Add(CreateQueueEntry(track));
        }
        return entries.ToArray();
    }

    private AudioQueueEntry[] BuildBatchPlayNextEntriesLocked(
        IReadOnlyList<LibrarySelectionEntry> selection)
    {
        if (selection.Count < 2)
        {
            throw new AudioException(AudioErrorCode.QueueInvalid);
        }

        var ids = new HashSet<Guid>();
        var ordinals = new HashSet<int>();
        var entries = new List<AudioQueueEntry>(selection.Count);
        foreach (LibrarySelectionEntry item in selection
                     .OrderBy(entry => entry.Ordinal))
        {
            if (item.Ordinal < 0
                || !ids.Add(item.AssetId)
                || !ordinals.Add(item.Ordinal))
            {
                throw new AudioException(AudioErrorCode.QueueInvalid);
            }
            if (!_tracks.TryGetValue(
                    item.AssetId,
                    out AudioLibraryTrack? track)
                || track.MetadataVersion
                    != item.ExpectedMetadataVersion)
            {
                throw new AudioException(AudioErrorCode.SourceChanged);
            }
            if (!track.IsActive || !track.IsAvailable)
            {
                throw new AudioException(
                    AudioErrorCode.SourceUnavailable);
            }
            entries.Add(CreateQueueEntry(track));
        }
        return entries.ToArray();
    }

    private static bool IsBatchPlayNextQueueEligible(
        AudioSessionState state)
    {
        if (state.IsClosing
            || state.IsClosed
            || state.QueueRevision <= 0
            || state.Queue.Entries.Count == 0
            || state.Queue.CurrentEntryId is not Guid current
            || state.Queue.Shuffle
            || state.Queue.RepeatMode == AudioRepeatMode.One)
        {
            return false;
        }
        return state.Queue.Entries.Any(entry =>
            entry.EntryId == current);
    }

    private bool IsBatchPlayNextAudioCurrent(
        AudioPlaybackSession session,
        long selectionVersion) =>
        ProviderAvailable
        && ReferenceEquals(Volatile.Read(ref _session), session)
        && !Volatile.Read(ref _transportPresentationSealed)
        && Volatile.Read(ref _librarySelectionVersion)
            == selectionVersion;

    private static AudioLibraryBatchPlayNextResult
        MapBatchPlayNextOutcome(
            AudioQueueBatchPlacementResult outcome) =>
        outcome.Outcome switch
        {
            AudioQueueBatchPlacementOutcome.Placed =>
                new AudioLibraryBatchPlayNextResult(
                    AudioLibraryBatchPlayNextKind.Placed,
                    outcome.AddedCount,
                    outcome.MovedCount,
                    outcome.CurrentWasSelected,
                    outcome.QueueRevision),
            AudioQueueBatchPlacementOutcome.AlreadyPlaced =>
                new AudioLibraryBatchPlayNextResult(
                    AudioLibraryBatchPlayNextKind.AlreadyPlaced,
                    outcome.AddedCount,
                    outcome.MovedCount,
                    outcome.CurrentWasSelected,
                    outcome.QueueRevision),
            AudioQueueBatchPlacementOutcome.QueueFull =>
                CreateBatchPlayNextFailure(
                    AudioLibraryBatchPlayNextKind.QueueFull,
                    outcome.QueueRevision),
            AudioQueueBatchPlacementOutcome.Ambiguous =>
                CreateBatchPlayNextFailure(
                    AudioLibraryBatchPlayNextKind.Ambiguous,
                    outcome.QueueRevision),
            AudioQueueBatchPlacementOutcome.Conflict =>
                CreateBatchPlayNextFailure(
                    AudioLibraryBatchPlayNextKind.Conflict,
                    outcome.QueueRevision),
            _ => CreateBatchPlayNextFailure(
                AudioLibraryBatchPlayNextKind.Unavailable,
                outcome.QueueRevision)
        };

    private AudioLibraryBatchPlayNextResult
        CreateBatchPlayNextFailure(
            Exception error,
            long queueRevision)
    {
        if (error is AudioException
            {
                Code: AudioErrorCode.QueueFull
            })
        {
            return CreateBatchPlayNextFailure(
                AudioLibraryBatchPlayNextKind.QueueFull,
                queueRevision);
        }
        if (error is AudioException
            {
                Code: AudioErrorCode.SourceChanged
                    or AudioErrorCode.SourceUnavailable
                    or AudioErrorCode.QueueInvalid
                    or AudioErrorCode.StateInvalid
                    or AudioErrorCode.ContextMismatch
                    or AudioErrorCode.PersistenceUnavailable
                    or AudioErrorCode.Closed
            })
        {
            return CreateBatchPlayNextFailure(
                AudioLibraryBatchPlayNextKind.Unavailable,
                queueRevision);
        }
        return CreateBatchPlayNextFailure(
            AudioLibraryBatchPlayNextKind.Failed,
            queueRevision);
    }

    private static AudioLibraryBatchPlayNextResult
        CreateBatchPlayNextFailure(
            AudioLibraryBatchPlayNextKind kind,
            long queueRevision) =>
        new(kind, 0, 0, false, queueRevision);

    private bool IsQueueSelectionCurrent(
        AudioPlaybackSession session,
        long selectionVersion)
    {
        return ReferenceEquals(
                Volatile.Read(ref _session),
                session)
            && !Volatile.Read(ref _transportPresentationSealed)
            && Volatile.Read(ref _librarySelectionVersion)
                == selectionVersion;
    }

    private string FormatBatchAppendStatus(AudioQueueAppendOutcome outcome)
    {
        if (outcome.AddedCount == 0)
        {
            return string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioBatchAppendAlreadyQueuedFormat),
                outcome.DuplicateCount);
        }
        if (outcome.QueueWasEmpty)
        {
            return string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioBatchAppendAddedToEmptyFormat),
                outcome.AddedCount);
        }
        return string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioBatchAppendAddedFormat),
            outcome.AddedCount,
            outcome.DuplicateCount);
    }

    private AudioLibraryBatchAppendResult CreateBatchAppendFailure(
        Exception error)
    {
        if (error is AudioException { Code: AudioErrorCode.QueueFull })
        {
            return new AudioLibraryBatchAppendResult(
                AudioLibraryBatchAppendKind.QueueFull,
                0,
                0,
                false,
                _strings.Get(UiTextKey.AudioBatchAppendQueueFull));
        }
        if (error is AudioException
            {
                Code: AudioErrorCode.SourceChanged
                    or AudioErrorCode.SourceUnavailable
                    or AudioErrorCode.QueueInvalid
                    or AudioErrorCode.PersistenceUnavailable
            })
        {
            return new AudioLibraryBatchAppendResult(
                AudioLibraryBatchAppendKind.Unavailable,
                0,
                0,
                false,
                _strings.Get(UiTextKey.AudioBatchAppendUnavailable));
        }
        return new AudioLibraryBatchAppendResult(
            AudioLibraryBatchAppendKind.Failed,
            0,
            0,
            false,
            ErrorText(error));
    }

    private async Task AppendAlbumAndReportAsync(
        CancellationToken cancellationToken)
    {
        AudioLibraryTrack selected;
        long selectionVersion;
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>> albumLoader;
        Func<bool>? currentQuery;
        lock (_sync)
        {
            if (!CanAppendAlbum || _selectedTrack is not { } track
                || _completeAlbumItemsLoader is not { } loader)
            {
                return;
            }
            selected = track;
            selectionVersion = _librarySelectionVersion;
            albumLoader = loader;
            currentQuery = _completeLibraryItemsCurrent;
        }

        await ExecuteAsync(
            async (session, _, token) =>
            {
                // This callback also runs under the session lock before the mutation.
                bool Current() => IsQueueSelectionCurrent(session, selectionVersion)
                    && currentQuery?.Invoke() != false;

                if (!Current())
                    return;

                IReadOnlyList<LibraryAssetDto> completeItems;
                try
                {
                    completeItems = await albumLoader(token);
                }
                catch when (!Current())
                {
                    return;
                }
                if (!Current())
                    return;

                token.ThrowIfCancellationRequested();
                (Dictionary<Guid, AudioLibraryTrack> tracks,
                    IReadOnlyList<Guid> sourceOrder) =
                    BuildLibraryTracks(completeItems);
                if (!tracks.TryGetValue(
                        selected.AssetId,
                        out AudioLibraryTrack? latestSelected)
                    || !latestSelected.IsActive
                    || !latestSelected.IsAvailable
                    || latestSelected.MetadataVersion
                        != selected.MetadataVersion
                    || !IsSameAlbum(latestSelected, selected))
                {
                    throw new AudioException(
                        AudioErrorCode.SourceChanged);
                }

                AudioLibraryTrack[] albumTracks = sourceOrder
                    .Select(id => tracks[id])
                    .Where(track =>
                        track.IsActive && track.IsAvailable
                        && IsSameAlbum(track, selected))
                    .ToArray();
                Array.Sort(
                    albumTracks,
                    CompareAlbumTracks);
                if (!albumTracks.Any(track =>
                        track.AssetId == selected.AssetId))
                {
                    throw new AudioException(
                        AudioErrorCode.SourceChanged);
                }

                AudioQueueEntry[] entries = albumTracks
                    .Select(CreateQueueEntry)
                    .ToArray();
                var result = await session.AppendQueueEntriesWithOutcomeIfAsync(
                    entries, Current, token);
                if (result is null || !Current())
                    return;

                AudioSessionState state = session.GetState();
                if (state.QueueRevision != result.QueueRevision || IsClosingOrClosed(state))
                    return;

                lock (_sync)
                {
                    if (!IsQueueSelectionCurrent(session, selectionVersion))
                        return;

                    var mergedTracks = new Dictionary<Guid, AudioLibraryTrack>(_tracks);
                    foreach (var track in albumTracks)
                        mergedTracks[track.AssetId] = track;
                    _tracks = mergedTracks;
                    _queueEditStatus = (result.QueueRevision, FormatAppendAlbumStatus(result.AddedCount));
                    _playbackRateStatusMessage = null;
                    _statusMessageVersion++;
                }
            },
            cancellationToken,
            error => error is AudioException
            {
                Code: AudioErrorCode.QueueFull
            }
                ? _strings.Get(UiTextKey.AudioAppendAlbumQueueFull)
                : error is AudioException
                {
                    Code: AudioErrorCode.SourceChanged
                        or AudioErrorCode.SourceUnavailable
                        or AudioErrorCode.QueueInvalid
                }
                    ? _strings.Get(
                        UiTextKey.AudioAppendAlbumUnavailable)
                    : ErrorText(error));
    }

    private string FormatAppendAlbumStatus(int added) =>
        added == 0
            ? _strings.Get(UiTextKey.AudioAppendAlbumAlreadyQueued)
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioAppendAlbumAddedFormat),
                added);

    public Task TogglePlayPauseAsync(CancellationToken cancellationToken)
    {
        long selectionVersion = Volatile.Read(ref _librarySelectionVersion);
        return ExecuteAsync(async (session, state, token) =>
        {
            if (state.Queue.CurrentEntryId is null)
            {
                var result = await PlaySelectedCoreAsync(session, selectionVersion, token);
                if (result != LibraryPlayResult.Admitted)
                    ShowLibraryPlayRejection(session, result, token);
                return;
            }

            if (state.State is AudioPlaybackState.Playing
                or AudioPlaybackState.Buffering)
                await session.PauseAsync(token);
            else
                await session.PlayAsync(token);
        }, cancellationToken);
    }

    public Task NextAsync(CancellationToken cancellationToken) =>
        ExecuteAsync((session, state, token) =>
            state.Queue.Entries.Count == 0
                ? Task.CompletedTask
                : session.NextAsync(token),
            cancellationToken);

    public Task PreviousAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(async (session, state, token) =>
        {
            if (state.Queue.CurrentEntryId is not Guid current)
                return;
            List<Guid> order = (state.Queue.PlaybackOrder
                ?? state.Queue.Entries.Select(entry => entry.EntryId).ToArray())
                .ToList();
            int currentIndex = order.IndexOf(current);
            if (currentIndex < 0)
                return;
            int previousIndex = currentIndex > 0
                ? currentIndex - 1
                : state.Queue.RepeatMode == AudioRepeatMode.All
                    ? order.Count - 1
                    : -1;
            if (previousIndex < 0)
                return;
            bool play = state.State is AudioPlaybackState.Playing
                or AudioPlaybackState.Buffering;
            await session.SelectAsync(order[previousIndex], play, token);
        }, cancellationToken);

    public Task SeekAsync(double seconds, CancellationToken cancellationToken) =>
        ExecuteAsync(async (session, state, token) =>
        {
            if (state.Duration is not TimeSpan duration || duration <= TimeSpan.Zero)
                return;
            TimeSpan position = TimeSpan.FromSeconds(
                Math.Clamp(seconds, 0, duration.TotalSeconds));
            await session.SeekAsync(position, token);
        }, cancellationToken);

    public Task SeekBackward10Async(
        CancellationToken cancellationToken) =>
        SeekRelativeAsync(
            -AudioRelativeSeekPolicy.Interval,
            cancellationToken);

    public Task SeekForward10Async(
        CancellationToken cancellationToken) =>
        SeekRelativeAsync(
            AudioRelativeSeekPolicy.Interval,
            cancellationToken);

    private Task SeekRelativeAsync(
        TimeSpan offset,
        CancellationToken cancellationToken)
    {
        AudioPlaybackSession? expectedSession;
        AudioTransportTicket? ticket;
        lock (_sync)
        {
            expectedSession = _session;
            if (expectedSession is null
                || !CanSeekBy(offset))
            {
                return Task.CompletedTask;
            }

            ticket = _publishedTransportTicket;
            AudioSessionState? state = _state;
            AudioQueueEntry? current =
                state?.Queue.CurrentEntryId is Guid currentEntryId
                    ? state.Queue.Entries.FirstOrDefault(
                        entry => entry.EntryId == currentEntryId)
                    : null;
            if (ticket is null
                || current is null
                || ticket.EntryId != current.EntryId
                || ticket.AssetId != current.Asset.AssetId)
            {
                return Task.CompletedTask;
            }
        }

        return ExecuteAsync(
            async (session, state, token) =>
            {
                _ = state;
                if (!ReferenceEquals(session, expectedSession))
                    return;

                await expectedSession.SeekRelativeAsync(
                    ticket,
                    offset,
                    token);
            },
            cancellationToken);
    }

    public Task SelectQueueEntryAsync(
        Guid entryId,
        CancellationToken cancellationToken) =>
        QueueRows.FirstOrDefault(candidate => candidate.EntryId == entryId) is { } row
            ? SelectQueueEntryAsync(row, cancellationToken)
            : Task.CompletedTask;

    public async Task SelectQueueEntryAsync(
        AudioQueueRow row,
        CancellationToken cancellationToken)
    {
        if (CaptureQueueRow(row) is not { } target)
            return;

        var entry = target.State.Queue.Entries.FirstOrDefault(candidate =>
            candidate.EntryId == row.EntryId && candidate.Asset.AssetId == row.AssetId);
        if (entry is null)
            return;

        AudioQueueEntrySelectionResult? selection = null;
        await ExecuteAsync(async (session, _, token) =>
        {
            if (ReferenceEquals(session, target.Session))
            {
                selection = await session.SelectQueueEntryIfQueueRevisionAsync(
                    entry, target.State.QueueRevision, token, () => IsQueueSessionCurrent(session),
                    reselectCurrent: true);
            }
        }, cancellationToken);

        if (selection?.Status is AudioQueueEntrySelectionStatus.Stale or AudioQueueEntrySelectionStatus.NotFound
            && IsQueueSessionCurrent(target.Session))
        {
            ShowQueueEditStatus(target.Session, target.Session.GetState(),
                _strings.Get(UiTextKey.AudioQueueEditSuperseded));
        }
    }

    public Task MoveQueueEntryAsync(
        Guid entryId,
        int offset,
        CancellationToken cancellationToken) =>
        QueueRows.FirstOrDefault(candidate => candidate.EntryId == entryId) is { } row
            ? MoveQueueEntryAsync(row, offset, cancellationToken)
            : Task.CompletedTask;

    public Task MoveQueueEntryAsync(
        AudioQueueRow row,
        int offset,
        CancellationToken cancellationToken) =>
        offset is -1 or 1
            ? MoveQueueEntryCoreAsync(
                row, offset < 0 ? AudioQueueBoundary.Start : AudioQueueBoundary.End,
                singleStep: true, cancellationToken)
            : Task.CompletedTask;

    public Task MoveQueueEntryToBoundaryAsync(
        AudioQueueRow row,
        AudioQueueBoundary boundary,
        CancellationToken cancellationToken) =>
        MoveQueueEntryCoreAsync(row, boundary, singleStep: false, cancellationToken);

    private (AudioPlaybackSession Session, AudioSessionState State)? CaptureQueueRow(AudioQueueRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        lock (_sync)
        {
            if (IsBusy || _transportPresentationSealed || _session is null
                || _state is not { QueueRevision: > 0 } state || IsClosingOrClosed(state)
                || !_currentQueueRows.Contains(row)
                || !StringComparer.Ordinal.Equals(_queueSignature, QueueSignature(state)))
            {
                return null;
            }
            return (_session, state);
        }
    }

    private bool IsQueueSessionCurrent(AudioPlaybackSession session) =>
        ReferenceEquals(Volatile.Read(ref _session), session)
        && !Volatile.Read(ref _transportPresentationSealed);

    private async Task MoveQueueEntryCoreAsync(
        AudioQueueRow row,
        AudioQueueBoundary boundary,
        bool singleStep,
        CancellationToken cancellationToken)
    {
        if (CaptureQueueRow(row) is not { } target)
            return;

        AudioQueueBoundaryMoveResult? outcome = null;
        await ExecuteAsync(async (session, _, token) =>
        {
            if (ReferenceEquals(session, target.Session))
            {
                outcome = await session.MoveQueueEntryTowardsBoundaryAsync(
                    row.EntryId, boundary, singleStep, target.State.QueueRevision,
                    () => IsQueueSessionCurrent(session), token);
            }
        }, cancellationToken);
        if (outcome is null || !IsQueueSessionCurrent(target.Session))
            return;

        AudioSessionState finalState = target.Session.GetState();
        if (outcome.QueueRevisionAfterMove != finalState.QueueRevision)
            return;

        string message = outcome.Status switch
        {
            AudioQueueBoundaryMoveStatus.Moved when singleStep =>
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.AudioQueueMovedToPositionFormat),
                    row.Title, outcome.ResultIndex + 1),
            AudioQueueBoundaryMoveStatus.Moved =>
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        boundary == AudioQueueBoundary.Start
                            ? UiTextKey.AudioQueueMovedToStartFormat
                            : UiTextKey.AudioQueueMovedToEndFormat),
                    row.Title),
            AudioQueueBoundaryMoveStatus.NoChange =>
                _strings.Get(
                    boundary == AudioQueueBoundary.Start
                        ? UiTextKey.AudioQueueAlreadyAtStart
                        : UiTextKey.AudioQueueAlreadyAtEnd),
            AudioQueueBoundaryMoveStatus.Stale => _strings.Get(UiTextKey.AudioQueueEditSuperseded),
            _ => _strings.Get(UiTextKey.AudioQueueMoveUnavailable)
        };
        if (finalState.Queue.Shuffle
            && outcome.Status is AudioQueueBoundaryMoveStatus.Moved or AudioQueueBoundaryMoveStatus.NoChange)
        {
            message = JoinMessages([message, _strings.Get(UiTextKey.AudioQueueMoveShuffleNotice)]);
        }
        ShowQueueEditStatus(target.Session, finalState, message);
    }

    public Task RemoveQueueEntryAsync(
        Guid entryId,
        CancellationToken cancellationToken) =>
        QueueRows.FirstOrDefault(candidate => candidate.EntryId == entryId) is { } row
            ? RemoveQueueEntryAsync(row, cancellationToken)
            : Task.CompletedTask;

    public async Task RemoveQueueEntryAsync(
        AudioQueueRow row,
        CancellationToken cancellationToken)
    {
        if (CaptureQueueRow(row) is not { } target)
            return;

        AudioQueueEntryRemovalResult? removal = null;
        await ExecuteAsync(async (session, _, token) =>
        {
            if (!ReferenceEquals(session, target.Session))
                return;

            removal = await session.RemoveQueueEntryAsync(
                row.EntryId, target.State.QueueRevision, token, () => IsQueueSessionCurrent(session));
            if (removal.Removal is not { } receipt)
                return;

            lock (_sync)
            {
                if (_transportPresentationSealed || !ReferenceEquals(_session, session))
                    return;

                _pendingClearQueueUndo = null;
                _clearQueueStatusMessage = null;
                _pendingQueueEntryRemovalUndo = new PendingQueueEntryRemovalUndo(
                    session, receipt, row.Title);
            }
        }, cancellationToken);
        if (removal is null || !IsQueueSessionCurrent(target.Session))
            return;

        NotifyClearQueueUndoStateChanged();
        NotifyQueueEntryRemovalUndoStateChanged();
        AudioSessionState after = target.Session.GetState();
        if (removal.Removal is { } receipt)
        {
            if (after.QueueRevision == receipt.QueueRevisionAfterRemoval)
            {
                ShowQueueEditStatus(target.Session, after, string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.AudioQueueEntryRemovedFormat), row.Title));
            }
        }
        else
        {
            ShowQueueEditStatus(target.Session, after,
                _strings.Get(UiTextKey.AudioQueueEntryRemovalUnavailable));
        }
    }

    [RelayCommand(
        CanExecute = nameof(CanUndoQueueEntryRemoval))]
    private async Task UndoQueueEntryRemovalAsync(
        CancellationToken cancellationToken)
    {
        AudioPlaybackSession? expectedSession;
        PendingQueueEntryRemovalUndo? pending;
        lock (_sync)
        {
            expectedSession = _session;
            pending = _pendingQueueEntryRemovalUndo;
        }
        if (expectedSession is null || pending is null)
        {
            return;
        }

        try
        {
            await _commandGate.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(
                UiTextKey.AudioOperationCancelled);
            return;
        }

        try
        {
            AudioSessionState current =
                expectedSession.GetState();
            bool valid;
            lock (_sync)
            {
                valid = !_transportPresentationSealed
                    && ReferenceEquals(
                        _session,
                        expectedSession)
                    && ReferenceEquals(
                        _pendingQueueEntryRemovalUndo,
                        pending)
                    && ReferenceEquals(
                        pending.Session,
                        expectedSession)
                    && !IsClosingOrClosed(current)
                    && QueueRemovalUndoMatches(
                        current,
                        pending);
                if (!valid && ReferenceEquals(_pendingQueueEntryRemovalUndo, pending))
                    _pendingQueueEntryRemovalUndo = null;
                if (valid)
                {
                    _sessionClaimedByCommand = true;
                    _startupInitializationError = null;
                }
            }
            NotifyQueueEntryRemovalUndoStateChanged();
            if (!valid)
            {
                if (IsQueueSessionCurrent(expectedSession))
                {
                    RefreshFromSession(expectedSession);
                    ShowQueueEditStatus(expectedSession, current,
                        _strings.Get(UiTextKey.AudioQueueEntryRemovalUndoUnavailable));
                }
                return;
            }

            IsBusy = true;
            bool restored =
                await expectedSession
                    .UndoQueueEntryRemovalAsync(
                        pending.Removal, cancellationToken, () => IsQueueSessionCurrent(expectedSession));
            if (!IsQueueSessionCurrent(expectedSession))
                return;
            if (!restored)
            {
                AudioSessionState stale =
                    expectedSession.GetState();
                lock (_sync)
                {
                    if (ReferenceEquals(
                            _pendingQueueEntryRemovalUndo,
                            pending))
                    {
                        _pendingQueueEntryRemovalUndo = null;
                    }
                }
                NotifyQueueEntryRemovalUndoStateChanged();
                RefreshFromSession(expectedSession);
                ShowQueueEditStatus(expectedSession, stale,
                    _strings.Get(UiTextKey.AudioQueueEntryRemovalUndoUnavailable));
                return;
            }

            AudioSessionState after =
                expectedSession.GetState();
            lock (_sync)
            {
                if (ReferenceEquals(
                        _pendingQueueEntryRemovalUndo,
                        pending))
                {
                    _pendingQueueEntryRemovalUndo = null;
                }
            }
            NotifyQueueEntryRemovalUndoStateChanged();
            RefreshFromSession(expectedSession);
            if (after.QueueRevision == pending.Removal.QueueRevisionAfterRemoval + 1)
            {
                ShowQueueEditStatus(expectedSession, after, string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.AudioQueueEntryRemovalUndoneFormat), pending.DisplayName));
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(
                UiTextKey.AudioOperationCancelled);
        }
        catch (Exception error)
        {
            if (!IsQueueSessionCurrent(expectedSession))
                return;
            RefreshFromSession(expectedSession);
            StatusMessage = ErrorText(error);
        }
        finally
        {
            IsBusy = false;
            _commandGate.Release();
            NotifyQueueEntryRemovalUndoStateChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearQueue))]
    private async Task ClearQueueAsync(CancellationToken cancellationToken)
    {
        AudioPlaybackSession expectedSession;
        AudioSessionState before;
        lock (_sync)
        {
            if (!CanClearQueue || _session is null || _state is null)
                return;
            expectedSession = _session;
            before = _state;
        }
        bool superseded = false;
        bool StillOwnsPlayer() =>
            !Volatile.Read(ref _transportPresentationSealed)
            && ReferenceEquals(Volatile.Read(ref _session), expectedSession);

        // Invoked by SetQueueAsync after the session gate and storage waits,
        // before stopping the source. Capture undo data from this exact queue.
        bool CanCommit()
        {
            var current = expectedSession.GetState();
            if (!StillOwnsPlayer() || IsClosingOrClosed(current)
                || current.QueueRevision != before.QueueRevision
                || current.Queue.CurrentEntryId != before.Queue.CurrentEntryId
                || current.Queue.Entries.Count == 0)
            {
                superseded = true;
                return false;
            }
            before = current;
            return true;
        }

        try
        {
            await _commandGate.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage =
                _strings.Get(UiTextKey.AudioOperationCancelled);
            return;
        }
        try
        {
            lock (_sync)
            {
                if (_transportPresentationSealed
                    || !ReferenceEquals(_session, expectedSession))
                {
                    return;
                }
                _sessionClaimedByCommand = true;
                _startupInitializationError = null;
            }
            IsBusy = true;

            await expectedSession.SetQueueAsync(
                [],
                null,
                cancellationToken,
                CanCommit);
            if (!StillOwnsPlayer())
                return;
            AudioSessionState after = expectedSession.GetState();
            if (after.QueueRevision != before.QueueRevision + 1
                || after.Queue.Entries.Count != 0 || IsClosingOrClosed(after))
            {
                RefreshFromSession(expectedSession);
                return;
            }
            SetPendingClearQueueUndo(
                expectedSession,
                before,
                after);
            RefreshFromSession(expectedSession);
            SetClearQueueStatus(
                after,
                ClearQueueStatusText(after, error: null));
        }
        catch (AudioException error) when (superseded && error.Code == AudioErrorCode.QueueInvalid)
        {
            if (!StillOwnsPlayer())
                return;
            RefreshFromSession(expectedSession);
            var state = expectedSession.GetState();
            if (!IsClosingOrClosed(state))
            {
                ShowQueueEditStatus(expectedSession, state, _strings.Get(UiTextKey.AudioQueueEditSuperseded));
            }
        }
        catch (Exception error)
        {
            if (!StillOwnsPlayer())
                return;
            AudioSessionState state = expectedSession.GetState();
            RefreshFromSession(expectedSession);
            SetClearQueueStatus(
                state,
                ClearQueueStatusText(state, error));
        }
        finally
        {
            IsBusy = false;
            _commandGate.Release();
            ClearQueueCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanClearQueue));
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecutePlayNextSelected))]
    private Task PlayNextSelectedAsync(CancellationToken cancellationToken) =>
        EditSelectedQueueAsync(playNext: true, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanUndoClearQueue))]
    private async Task UndoClearQueueAsync(
        CancellationToken cancellationToken)
    {
        AudioPlaybackSession? expectedSession;
        PendingClearQueueUndo? pending;
        lock (_sync)
        {
            expectedSession = _session;
            pending = _pendingClearQueueUndo;
        }
        if (expectedSession is null || pending is null)
        {
            return;
        }

        try
        {
            await _commandGate.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(
                UiTextKey.AudioOperationCancelled);
            return;
        }

        try
        {
            AudioSessionState current = expectedSession.GetState();
            bool valid;
            lock (_sync)
            {
                valid = !_transportPresentationSealed
                    && ReferenceEquals(_session, expectedSession)
                    && ReferenceEquals(_pendingClearQueueUndo, pending)
                    && ReferenceEquals(pending.Session, expectedSession)
                    && !IsClosingOrClosed(current)
                    && current.Queue.Entries.Count == 0
                    && current.QueueRevision
                        == pending.QueueRevisionAfterClear;
                if (!valid)
                {
                    _pendingClearQueueUndo = null;
                }
                if (valid)
                {
                    _sessionClaimedByCommand = true;
                    _startupInitializationError = null;
                }
            }
            NotifyClearQueueUndoStateChanged();
            if (!valid)
            {
                RefreshFromSession(expectedSession);
                if (!IsClosingOrClosed(current))
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.AudioClearQueueUndoUnavailable);
                }
                return;
            }

            IsBusy = true;
            AudioQueueSnapshot restored = pending.Queue with
            {
                Progress = new Dictionary<Guid, AudioSavedProgress>()
            };
            bool restoredSuccessfully =
                await expectedSession.RestoreIfQueueRevisionAsync(
                restored,
                pending.QueueRevisionAfterClear,
                cancellationToken);
            if (!restoredSuccessfully)
            {
                AudioSessionState stale = expectedSession.GetState();
                lock (_sync)
                {
                    if (ReferenceEquals(
                            _pendingClearQueueUndo,
                            pending))
                    {
                        _pendingClearQueueUndo = null;
                    }
                }
                NotifyClearQueueUndoStateChanged();
                RefreshFromSession(expectedSession);
                if (!IsClosingOrClosed(stale))
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.AudioClearQueueUndoUnavailable);
                }
                return;
            }
            AudioSessionState after = expectedSession.GetState();
            lock (_sync)
            {
                if (ReferenceEquals(_pendingClearQueueUndo, pending))
                {
                    _pendingClearQueueUndo = null;
                }
            }
            RefreshFromSession(expectedSession);
            SetClearQueueStatus(
                after,
                _strings.Get(UiTextKey.AudioClearQueueUndone));
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(
                UiTextKey.AudioOperationCancelled);
        }
        catch (Exception error)
        {
            AudioSessionState state = expectedSession.GetState();
            RefreshFromSession(expectedSession);
            SetClearQueueStatus(
                state,
                ClearQueueStatusText(state, error));
        }
        finally
        {
            IsBusy = false;
            _commandGate.Release();
            NotifyClearQueueUndoStateChanged();
        }
    }

    public Task CycleRepeatAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(async (session, state, token) =>
        {
            AudioRepeatMode next = state.Queue.RepeatMode switch
            {
                AudioRepeatMode.Off => AudioRepeatMode.All,
                AudioRepeatMode.All => AudioRepeatMode.One,
                _ => AudioRepeatMode.Off
            };
            await session.SetPlaybackOptionsAsync(
                next, state.Queue.Shuffle, token);
        }, cancellationToken);

    public Task ToggleShuffleAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(async (session, state, token) =>
        {
            await session.SetPlaybackOptionsAsync(
                state.Queue.RepeatMode, !state.Queue.Shuffle, token);
        }, cancellationToken);

    public Task<bool> SetVolumePercentAsync(
        double percent,
        CancellationToken cancellationToken)
    {
        double normalized = Math.Clamp(
            Math.Round(percent, MidpointRounding.AwayFromZero),
            0,
            100);
        lock (_sync)
        {
            _desiredVolumePercent = normalized;
        }
        return SetVolumeCoreAsync(cancellationToken);
    }

    public async Task<bool> SetPlaybackRateAsync(
        double playbackRate,
        CancellationToken cancellationToken)
    {
        if (!AudioPlaybackRateOptions.IsSupported(playbackRate))
        {
            SetPlaybackRateStatus(
                _strings.Get(
                    UiTextKey.AudioPlaybackRateChangeFailed));
            return false;
        }
        if (_provider is null)
        {
            SetPlaybackRateStatus(
                _strings.Get(
                    UiTextKey.AudioPlaybackRateUnavailable));
            return false;
        }

        lock (_sync)
            _desiredPlaybackRate = playbackRate;
        long version = Interlocked.Increment(
            ref _playbackRateCommandVersion);
        Interlocked.Increment(
            ref _playbackRateIntentsPending);
        bool acquired = false;
        AudioPlaybackSession? targetSession;
        AudioTransportTicket? targetTicket;
        double desiredRate;
        string? unavailableMessage = null;
        lock (_sync)
        {
            if (!CanAdjustPlaybackRateLocked()
                || _session is not { } session
                || _publishedTransportTicket is not { } ticket)
            {
                targetSession = null;
                targetTicket = null;
                desiredRate = AudioPlaybackRateOptions.Default;
                unavailableMessage = _session is not null
                    && !_session.SupportsPlaybackRate
                        ? _strings.Get(
                            UiTextKey.AudioPlaybackRateUnsupported)
                        : _strings.Get(
                            UiTextKey.AudioPlaybackRateUnprepared);
            }
            else
            {
                targetSession = session;
                targetTicket = ticket;
                desiredRate = _desiredPlaybackRate;
            }
        }
        if (unavailableMessage is not null)
        {
            SetPlaybackRateStatus(unavailableMessage);
            Interlocked.Decrement(
                ref _playbackRateIntentsPending);
            return false;
        }
        try
        {
            await _playbackRateCommandGate.WaitAsync(
                cancellationToken);
            acquired = true;
            if (version != Volatile.Read(
                    ref _playbackRateCommandVersion))
            {
                return false;
            }
            bool targetCurrent;
            lock (_sync)
            {
                targetCurrent =
                    IsPlaybackRateTargetCurrentLocked(
                        targetSession,
                        targetTicket);
            }
            if (!targetCurrent)
                return false;
            if (targetSession is not {
                    } session
                || targetTicket is not {
                    } ticket)
            {
                return false;
            }

            await session.SetPlaybackRateAsync(
                ticket,
                desiredRate,
                cancellationToken);
            bool current;
            lock (_sync)
            {
                current = IsPlaybackRateTargetCurrentLocked(
                        session,
                        ticket)
                    && version == Volatile.Read(
                        ref _playbackRateCommandVersion);
                if (current)
                    _playbackRateStatusMessage = null;
            }
            if (!current)
                return false;

            RefreshFromSession(session);
            RefreshStatusMessage();
            return true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (version == Volatile.Read(
                    ref _playbackRateCommandVersion))
            {
                ResetDesiredPlaybackRateFromState();
                RefreshCachedState();
            }
            return false;
        }
        catch
        {
            bool current;
            lock (_sync)
            {
                current = IsPlaybackRateTargetCurrentLocked(
                    targetSession,
                    targetTicket);
                if (current)
                {
                    _playbackRateStatusMessage =
                        _strings.Get(
                            UiTextKey.AudioPlaybackRateChangeFailed);
                }
            }
            if (current
                && version == Volatile.Read(
                    ref _playbackRateCommandVersion))
            {
                ResetDesiredPlaybackRateFromState();
                RefreshCachedState();
                RefreshStatusMessage();
            }
            return false;
        }
        finally
        {
            Interlocked.Decrement(
                ref _playbackRateIntentsPending);
            if (acquired)
                _playbackRateCommandGate.Release();
        }
    }

    private bool CanAdjustPlaybackRateLocked() =>
        ProviderAvailable
        && !IsBusy
        && _transportReady
        && !_transportPresentationSealed
        && _session is { SupportsPlaybackRate: true } session
        && session.CanSetPlaybackRate
        && _publishedTransportTicket is not null
        && _state is
        {
            IsClosing: false,
            IsClosed: false,
            State: AudioPlaybackState.Playing
                or AudioPlaybackState.Paused
        };

    private bool IsPlaybackRateTargetCurrentLocked(
        AudioPlaybackSession? session,
        AudioTransportTicket? ticket)
    {
        if (session is null
            || ticket is null
            || _transportPresentationSealed
            || !ReferenceEquals(_session, session)
            || _publishedTransportTicket is not { } published
            || !ticket.MatchesTarget(published)
            || _state is not { } state)
        {
            return false;
        }
        return !IsClosingOrClosed(state)
            && state.State is AudioPlaybackState.Playing
                or AudioPlaybackState.Paused;
    }

    private void SetPlaybackRateStatus(string message)
    {
        lock (_sync)
            _playbackRateStatusMessage = message;
        RefreshStatusMessage();
    }

    private void ResetDesiredPlaybackRateFromState()
    {
        AudioSessionState? state = _state;
        double confirmed =
            state?.PlaybackRate is double observed
            && double.IsFinite(observed)
            && observed > 0
                ? observed
                : AudioPlaybackRateOptions.Default;
        lock (_sync)
            _desiredPlaybackRate = confirmed;
    }

    internal static string FormatPlaybackRate(double rate) =>
        (double.IsFinite(rate) && rate > 0
            ? rate
            : AudioPlaybackRateOptions.Default)
        .ToString(
            "0.##",
            System.Globalization.CultureInfo.InvariantCulture)
        + "×";

    public Task<bool> SetMutedAsync(
        bool isMuted,
        CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _desiredMuted = isMuted;
        }
        return SetVolumeCoreAsync(cancellationToken);
    }

    private async Task<bool> SetVolumeCoreAsync(
        CancellationToken cancellationToken)
    {
        if (_provider is null)
        {
            StatusMessage = _strings.Get(UiTextKey.AudioProviderUnavailable);
            return false;
        }

        long version = Interlocked.Increment(ref _volumeCommandVersion);
        Interlocked.Increment(ref _volumeIntentsPending);
        bool acquired = false;
        try
        {
            await _volumeCommandGate.WaitAsync(cancellationToken);
            acquired = true;
            if (_transportPresentationSealed)
            {
                StatusMessage = _strings.Get(
                    UiTextKey.AudioVolumeChangeFailed);
                return false;
            }
            double desiredPercent;
            bool desiredMuted;
            lock (_sync)
            {
                desiredPercent = _desiredVolumePercent;
                desiredMuted = _desiredMuted;
            }
            AudioPlaybackSession session =
                await EnsureSessionAsync(cancellationToken);
            await session.SetVolumeAsync(
                desiredPercent / 100.0,
                desiredMuted,
                cancellationToken);
            if (version == Volatile.Read(ref _volumeCommandVersion)
                && ReferenceEquals(_session, session))
            {
                RefreshFromSession(session);
            }
            return true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (version == Volatile.Read(ref _volumeCommandVersion))
            {
                ResetDesiredVolumeFromState();
                RefreshCachedState();
            }
            return false;
        }
        catch
        {
            if (version == Volatile.Read(ref _volumeCommandVersion))
            {
                ResetDesiredVolumeFromState();
                RefreshCachedState();
                StatusMessage = _strings.Get(
                    UiTextKey.AudioVolumeChangeFailed);
            }
            return false;
        }
        finally
        {
            Interlocked.Decrement(ref _volumeIntentsPending);
            if (acquired)
                _volumeCommandGate.Release();
        }
    }

    private void ResetDesiredVolumeFromState()
    {
        AudioSessionState? state = _state;
        lock (_sync)
        {
            _desiredVolumePercent = Math.Round(
                Math.Clamp(state?.Volume ?? 1, 0, 1) * 100,
                MidpointRounding.AwayFromZero);
            _desiredMuted = state?.IsMuted ?? false;
        }
    }

    public void ReportCurrentQueueItemLocated()
    {
        if (!CanLocateCurrentQueueItem)
        {
            return;
        }
        StatusMessage = _strings.Get(
            UiTextKey.AudioCurrentQueueItemLocated);
    }

    internal bool TryBeginCurrentTrackLibraryNavigation(
        out AudioLibraryNavigationRequest? request)
    {
        request = null;
        bool begun;
        lock (_sync)
        {
            if (!CanShowCurrentTrackInLibraryLocked()
                || _session is not AudioPlaybackSession session
                || _state is not AudioSessionState state)
            {
                return false;
            }
            AudioQueueEntry? current = state.Queue.Entries.FirstOrDefault(
                entry => entry.EntryId == state.Queue.CurrentEntryId);
            if (current is null)
            {
                return false;
            }
            begun = TryBeginAudioLibraryNavigationLocked(
                current.EntryId,
                current.Asset.AssetId,
                requiresCurrentEntry: true,
                out request);
        }
        if (begun)
        {
            OnPropertyChanged(nameof(CanShowCurrentTrackInLibrary));
            StatusMessage = _currentTrackLibraryStatusMessage
                ?? string.Empty;
        }
        return begun;
    }

    internal bool TryBeginQueueEntryLibraryNavigation(
        AudioQueueRow row,
        out AudioLibraryNavigationRequest? request)
    {
        ArgumentNullException.ThrowIfNull(row);
        request = null;
        bool begun;
        lock (_sync)
        {
            if (!_currentQueueRows.Contains(row))
                return false;
            begun = TryBeginAudioLibraryNavigationLocked(
                row.EntryId,
                row.AssetId,
                requiresCurrentEntry: false,
                out request);
        }
        if (begun)
        {
            OnPropertyChanged(nameof(CanShowCurrentTrackInLibrary));
            StatusMessage = _currentTrackLibraryStatusMessage
                ?? string.Empty;
        }
        return begun;
    }

    private bool TryBeginAudioLibraryNavigationLocked(
        Guid entryId,
        Guid assetId,
        bool requiresCurrentEntry,
        out AudioLibraryNavigationRequest? request)
    {
        request = null;
        if (!CanBeginAudioLibraryNavigationLocked()
            || _session is not AudioPlaybackSession session
            || _state is not AudioSessionState state)
        {
            return false;
        }
        AudioQueueEntry? entry = state.Queue.Entries.FirstOrDefault(
            candidate => candidate.EntryId == entryId
                && candidate.Asset.AssetId == assetId);
        if (entry is null
            || requiresCurrentEntry
                && state.Queue.CurrentEntryId != entryId)
        {
            return false;
        }
        AudioSpaceBinding binding = session.Binding;
        if (!binding.Matches(state.Queue.Space))
            return false;

        long requestVersion = Interlocked.Increment(
            ref _currentTrackLibraryRequestVersion);
        _activeCurrentTrackLibraryRequest = requestVersion;
        string openingKey = requiresCurrentEntry
            ? UiTextKey.AudioOpeningCurrentTrackInLibrary
            : UiTextKey.AudioOpeningQueueEntryInLibrary;
        _currentTrackLibraryStatusMessage = _strings.Get(openingKey);
        request = new AudioLibraryNavigationRequest(
            session,
            binding,
            entryId,
            assetId,
            state.QueueRevision,
            requestVersion,
            requiresCurrentEntry);
        return true;
    }

    internal bool ReportAudioLibraryNavigation(
        AudioLibraryNavigationRequest request,
        SearchNavigationResult result)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(result);
        AudioSessionState state = request.Session.GetState();
        string? statusMessage;
        lock (_sync)
        {
            if (_activeCurrentTrackLibraryRequest
                != request.RequestVersion)
            {
                return false;
            }

            _activeCurrentTrackLibraryRequest = null;
            if (!ReferenceEquals(_session, request.Session))
            {
                _currentTrackLibraryStatusMessage = null;
                return true;
            }
            bool identityCurrent = IsAudioLibraryNavigationIdentityCurrentLocked(
                request,
                state);
            SearchNavigationOutcome outcome = identityCurrent
                ? result.Outcome
                : SearchNavigationOutcome.Superseded;
            statusMessage = request.RequiresCurrentEntry
                ? outcome switch
                {
                    SearchNavigationOutcome.Opened => _strings.Get(
                        UiTextKey.AudioCurrentTrackShownInLibrary),
                    SearchNavigationOutcome.TargetMissing => _strings.Get(
                        UiTextKey.AudioCurrentTrackLibraryUnavailable),
                    SearchNavigationOutcome.ShuttingDown => _strings.Get(
                        UiTextKey.AudioCurrentTrackLibraryShuttingDown),
                    SearchNavigationOutcome.Failed => _strings.Get(
                        UiTextKey.AudioCurrentTrackLibraryFailed),
                    _ => null
                }
                : outcome switch
                {
                    SearchNavigationOutcome.Opened => _strings.Get(
                        UiTextKey.AudioQueueEntryShownInLibrary),
                    SearchNavigationOutcome.TargetMissing => _strings.Get(
                        UiTextKey.AudioQueueEntryLibraryUnavailable),
                    SearchNavigationOutcome.ShuttingDown => _strings.Get(
                        UiTextKey.AudioQueueEntryLibraryShuttingDown),
                    SearchNavigationOutcome.Failed => _strings.Get(
                        UiTextKey.AudioQueueEntryLibraryFailed),
                    _ => _strings.Get(
                        UiTextKey.AudioQueueEntryLibrarySuperseded)
                };
            _currentTrackLibraryStatusMessage = statusMessage;
        }

        OnPropertyChanged(nameof(CanShowCurrentTrackInLibrary));
        if (statusMessage is not null)
        {
            StatusMessage = statusMessage;
        }
        else if (state is not null)
        {
            RefreshFromSession(request.Session);
        }
        return true;
    }

    internal bool ReportCurrentTrackLibraryNavigation(
        AudioLibraryNavigationRequest request,
        SearchNavigationResult result) =>
        ReportAudioLibraryNavigation(request, result);

    internal void ReportQueueEntryLibraryNavigationUnavailable() =>
        StatusMessage = _strings.Get(
            UiTextKey.AudioQueueEntryLibraryUnavailable);

    internal bool IsAudioLibraryNavigationRequestCurrent(
        AudioLibraryNavigationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        bool ownsRequest;
        lock (_sync)
        {
            ownsRequest = _activeCurrentTrackLibraryRequest
                    == request.RequestVersion
                && ReferenceEquals(_session, request.Session);
        }
        return ownsRequest
            && IsAudioLibraryNavigationIdentityCurrentLocked(
                request,
                request.Session.GetState());
    }

    private bool IsAudioLibraryNavigationIdentityCurrentLocked(
        AudioLibraryNavigationRequest request,
        AudioSessionState? state) =>
        state is not null
        && !state.IsClosing
        && !state.IsClosed
        && request.Binding.Matches(request.Session.Binding)
        && request.Binding.Matches(state.Queue.Space)
        && state.QueueRevision == request.QueueRevision
        && state.Queue.Entries.Any(entry =>
            entry.EntryId == request.EntryId
            && entry.Asset.AssetId == request.AssetId)
        && (!request.RequiresCurrentEntry
            || state.Queue.CurrentEntryId == request.EntryId);

    private bool CanBeginAudioLibraryNavigationLocked() =>
        ProviderAvailable
        && !IsBusy
        && !_transportPresentationSealed
        && _session is not null
        && _state is { } state
        && !state.IsClosing
        && !state.IsClosed
        && _activeCurrentTrackLibraryRequest is null;

    private bool CanShowCurrentTrackInLibraryLocked() =>
        CanBeginAudioLibraryNavigationLocked()
        && _state?.Queue.CurrentEntryId is Guid current
        && _state.Queue.Entries.Any(entry => entry.EntryId == current);

    private async Task<LibraryPlayResult> PlaySelectedCoreAsync(
        AudioPlaybackSession session,
        long selectionVersion,
        CancellationToken cancellationToken)
    {
        AudioLibraryTrack selected;
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeLoader;
        Func<bool>? completeLoaderCurrent;
        AudioQueueEntry[] entries;
        lock (_sync)
        {
            if (!IsQueueSelectionCurrent(session, selectionVersion))
                return LibraryPlayResult.Superseded;
            selected = _selectedTrack
                ?? throw new AudioException(AudioErrorCode.QueueInvalid);
            completeLoader = _completeLibraryItemsLoader;
            completeLoaderCurrent = _completeLibraryItemsCurrent;
        }

        bool IsQueueRequestCurrent() =>
            IsQueueSelectionCurrent(session, selectionVersion)
            && completeLoaderCurrent?.Invoke() != false;

        if (completeLoader is not null)
        {
            IReadOnlyList<LibraryAssetDto> completeItems =
                await completeLoader(cancellationToken);
            if (!IsQueueRequestCurrent())
                return LibraryPlayResult.Superseded;
            (Dictionary<Guid, AudioLibraryTrack> tracks,
                IReadOnlyList<Guid> order) =
                BuildLibraryTracks(completeItems);
            if (!tracks.TryGetValue(
                    selected.AssetId,
                    out AudioLibraryTrack? latestSelected)
                || !latestSelected.IsActive || !latestSelected.IsAvailable
                || latestSelected.MetadataVersion
                    != selected.MetadataVersion)
            {
                throw new AudioException(
                    AudioErrorCode.SourceChanged);
            }
            (IReadOnlyList<Guid> limitedOrder,
                string? queueLimitNotice) =
                ApplyLibraryQueueLimit(order, selected);
            tracks[selected.AssetId] = selected;
            entries = limitedOrder
                .Select(id => CreateQueueEntry(tracks[id]))
                .ToArray();
            if (!await session.SetQueueAndPlayIfCurrentAsync(
                entries, selected.AssetId, IsQueueRequestCurrent, cancellationToken))
            {
                return LibraryPlayResult.Superseded;
            }
            lock (_sync)
            {
                if (selectionVersion == _librarySelectionVersion
                    && ReferenceEquals(_selectedTrack, selected))
                {
                    _tracks = tracks;
                    _libraryOrder = limitedOrder;
                    _completeLibraryItemsLoader = null;
                    _completeLibraryItemsCurrent = null;
                    _queueLimitNotice = queueLimitNotice;
                }
            }
            return LibraryPlayResult.Admitted;
        }

        lock (_sync)
        {
            if (!IsQueueSelectionCurrent(session, selectionVersion))
                return LibraryPlayResult.Superseded;
            entries = _libraryOrder
                .Select(id => _tracks[id])
                .Select(CreateQueueEntry)
                .ToArray();
        }
        return await session.SetQueueAndPlayIfCurrentAsync(
            entries, selected.AssetId, IsQueueRequestCurrent, cancellationToken)
            ? LibraryPlayResult.Admitted : LibraryPlayResult.Superseded;
    }

    private async Task<LibraryPlayResult> PlayAlbumCoreAsync(
        AudioPlaybackSession session,
        long selectionVersion,
        CancellationToken cancellationToken)
    {
        AudioLibraryTrack selected;
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>? albumLoader;
        Func<bool>? currentQuery;
        Dictionary<Guid, AudioLibraryTrack> tracks;
        IReadOnlyList<Guid> order;
        lock (_sync)
        {
            if (!IsQueueSelectionCurrent(session, selectionVersion) || _selectedTrack is null)
                return LibraryPlayResult.Superseded;
            selected = _selectedTrack;
            albumLoader = _completeAlbumItemsLoader;
            currentQuery = _completeLibraryItemsCurrent;
            tracks = new Dictionary<Guid, AudioLibraryTrack>(_tracks);
            order = _libraryOrder;
        }

        bool StillCurrent() =>
            IsQueueSelectionCurrent(session, selectionVersion) && currentQuery?.Invoke() != false;

        if (!IsTrustedAlbumIdentity(selected))
            return LibraryPlayResult.UntrustedAlbum;
        if (albumLoader is not null)
        {
            var items = await albumLoader(cancellationToken);
            if (!StillCurrent())
                return LibraryPlayResult.Superseded;
            (tracks, order) = BuildLibraryTracks(items);
            if (!tracks.TryGetValue(selected.AssetId, out var latest)
                || latest.MetadataVersion != selected.MetadataVersion
                || !IsSameAlbum(latest, selected))
            {
                return LibraryPlayResult.UntrustedAlbum;
            }
            if (!latest.IsActive || !latest.IsAvailable)
                throw new AudioException(AudioErrorCode.SourceUnavailable);
            selected = latest;
        }

        AudioLibraryTrack[] album = order
            .Select(id => tracks[id])
            .Where(track => track.IsActive && track.IsAvailable && IsSameAlbum(track, selected))
            .ToArray();
        Array.Sort(album, CompareAlbumTracks);
        if (!album.Any(track => track.AssetId == selected.AssetId))
            return LibraryPlayResult.UntrustedAlbum;

        var (limitedOrder, notice) = ApplyLibraryQueueLimit(
            album.Select(track => track.AssetId).ToArray(), selected);
        var entries = limitedOrder.Select(id => CreateQueueEntry(tracks[id])).ToArray();
        if (!await session.SetQueueAndPlayIfCurrentAsync(
            entries, selected.AssetId, StillCurrent, cancellationToken))
        {
            return LibraryPlayResult.Superseded;
        }
        lock (_sync)
        {
            if (IsQueueSelectionCurrent(session, selectionVersion))
            {
                if (albumLoader is not null)
                {
                    var merged = new Dictionary<Guid, AudioLibraryTrack>(_tracks);
                    foreach (var track in album)
                        merged[track.AssetId] = track;
                    _tracks = merged;
                }
                _queueLimitNotice = notice;
            }
        }
        return LibraryPlayResult.Admitted;
    }

    private static (
        Dictionary<Guid, AudioLibraryTrack> Tracks,
        IReadOnlyList<Guid> Order) BuildLibraryTracks(
            IReadOnlyList<LibraryAssetDto> libraryItems)
    {
        var tracks = new Dictionary<Guid, AudioLibraryTrack>();
        var order = new List<Guid>();
        foreach (LibraryAssetDto item in libraryItems)
        {
            if (item.MediaKind
                != TraceFold.Media.Application.Intake.MediaKind.Audio)
            {
                continue;
            }
            tracks[item.Id] = new AudioLibraryTrack(
                item.Id,
                item.MetadataVersion,
                item.DisplayName,
                Artist: item.AudioMetadata?.Artist?.Value,
                Album: item.AudioMetadata?.Album?.Value,
                Duration: item.AudioMetadata?.Duration
                    is TimeSpan duration
                    && duration > TimeSpan.Zero
                        ? duration
                        : null,
                IsAvailable: item.Availability
                    is null or LibraryAssetAvailability.Available,
                AlbumArtist:
                    item.AudioMetadata?.AlbumArtist?.Value,
                TrackNumber: item.AudioMetadata?.Track?.Value,
                DiscNumber: item.AudioMetadata?.Disc?.Value,
                Year: item.AudioMetadata?.Year?.Value,
                AlbumOrigin: item.AudioMetadata?.Album?.Origin,
                AlbumArtistOrigin:
                    item.AudioMetadata?.AlbumArtist?.Origin,
                TrackOrigin: item.AudioMetadata?.Track?.Origin,
                DiscOrigin: item.AudioMetadata?.Disc?.Origin,
                SongTitle: item.AudioMetadata?.Title?.Value,
                QueueMetadataResolved:
                    item.AudioMetadata?.Artist is not null
                    || item.AudioMetadata?.Album is not null
                    || item.AudioMetadata?.Title is not null,
                IsActive: item.LifecycleState
                    is null or LibraryLifecycleState.Active);
            order.Add(item.Id);
        }
        return (tracks, order);
    }

    private static AudioLibraryTrack MergeTrackMetadata(
        AudioLibraryTrack primary,
        AudioLibraryTrack fallback)
    {
        if (primary.AssetId != fallback.AssetId
            || primary.MetadataVersion != fallback.MetadataVersion)
        {
            return primary;
        }

        string? artist = PreferText(primary.Artist, fallback.Artist);
        string? album = PreferText(primary.Album, fallback.Album);
        string? albumArtist =
            PreferText(primary.AlbumArtist, fallback.AlbumArtist);
        string? trackNumber =
            PreferText(primary.TrackNumber, fallback.TrackNumber);
        string? discNumber =
            PreferText(primary.DiscNumber, fallback.DiscNumber);
        string? year = PreferText(primary.Year, fallback.Year);
        string? songTitle =
            PreferText(primary.SongTitle, fallback.SongTitle);
        return primary with
        {
            DisplayName = PreferText(
                    primary.DisplayName,
                    fallback.DisplayName)
                ?? primary.DisplayName,
            Artist = artist,
            Album = album,
            Duration = primary.Duration ?? fallback.Duration,
            AlbumArtist = albumArtist,
            TrackNumber = trackNumber,
            DiscNumber = discNumber,
            Year = year,
            SongTitle = songTitle,
            AlbumOrigin = primary.Album is not null
                ? primary.AlbumOrigin
                : fallback.AlbumOrigin,
            AlbumArtistOrigin = primary.AlbumArtist is not null
                ? primary.AlbumArtistOrigin
                : fallback.AlbumArtistOrigin,
            TrackOrigin = primary.TrackNumber is not null
                ? primary.TrackOrigin
                : fallback.TrackOrigin,
            DiscOrigin = primary.DiscNumber is not null
                ? primary.DiscOrigin
                : fallback.DiscOrigin,
            QueueMetadataResolved =
                primary.QueueMetadataResolved
                || fallback.QueueMetadataResolved
        };
    }

    private static string? PreferText(
        string? primary,
        string? fallback) =>
        string.IsNullOrWhiteSpace(primary) ? fallback : primary;

    private static AudioQueueEntry CreateQueueEntry(
        AudioLibraryTrack track) =>
        new(
            track.AssetId,
            new AudioAssetReference(
                track.AssetId,
                track.MetadataVersion));

    private static bool IsTrustedAlbumIdentity(
        AudioLibraryTrack track) =>
        !string.IsNullOrWhiteSpace(track.Album)
        && !string.IsNullOrWhiteSpace(track.AlbumArtist)
        && IsKnown(track.AlbumOrigin)
        && IsKnown(track.AlbumArtistOrigin);

    private static bool IsSameAlbum(
        AudioLibraryTrack left,
        AudioLibraryTrack right) =>
        IsTrustedAlbumIdentity(left)
        && IsTrustedAlbumIdentity(right)
        && AudioAlbumIdentity.Equals(
            left.Album,
            right.Album)
        && AudioAlbumIdentity.Equals(
            left.AlbumArtist,
            right.AlbumArtist);

    private static bool IsKnown(AudioMetadataOrigin? origin) =>
        origin is AudioMetadataOrigin.FfprobeStreamTags
            or AudioMetadataOrigin.FfprobeFormatTags;

    private static int CompareAlbumTracks(
        AudioLibraryTrack left,
        AudioLibraryTrack right)
    {
        long? leftDisc = KnownOrdinal(
            left.DiscNumber,
            left.DiscOrigin);
        long? rightDisc = KnownOrdinal(
            right.DiscNumber,
            right.DiscOrigin);
        int comparison = CompareNullableOrdinal(leftDisc, rightDisc);
        if (comparison != 0)
            return comparison;

        long? leftTrack = KnownOrdinal(
            left.TrackNumber,
            left.TrackOrigin);
        long? rightTrack = KnownOrdinal(
            right.TrackNumber,
            right.TrackOrigin);
        comparison = CompareNullableOrdinal(leftTrack, rightTrack);
        if (comparison != 0)
            return comparison;

        comparison = StringComparer.OrdinalIgnoreCase.Compare(
            left.DisplayName,
            right.DisplayName);
        return comparison != 0
            ? comparison
            : left.AssetId.CompareTo(right.AssetId);
    }

    private static int CompareNullableOrdinal(
        long? left,
        long? right)
    {
        if (left.HasValue != right.HasValue)
            return left.HasValue ? -1 : 1;
        return left.GetValueOrDefault().CompareTo(
            right.GetValueOrDefault());
    }

    private static long? KnownOrdinal(
        string? value,
        AudioMetadataOrigin? origin) =>
        IsKnown(origin)
            ? ParseAudioOrdinal(value)
            : null;

    private static long? ParseAudioOrdinal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
        int slash = trimmed.IndexOf('/');
        if (slash < 0)
        {
            return TryParsePositiveOrdinal(
                trimmed,
                out long single)
                    ? single
                    : null;
        }
        long ordinal;
        if (trimmed[(slash + 1)..].IndexOf('/') >= 0
            || !TryParsePositiveOrdinal(
                trimmed[..slash],
                out ordinal)
            || !TryParsePositiveOrdinal(
                trimmed[(slash + 1)..],
                out _))
        {
            return null;
        }
        return ordinal;
    }

    private static bool TryParsePositiveOrdinal(
        ReadOnlySpan<char> value,
        out long ordinal)
    {
        ordinal = 0;
        if (value.IsEmpty)
            return false;
        foreach (char character in value)
        {
            if (character is < '0' or > '9')
                return false;
        }
        return long.TryParse(
                value,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out ordinal)
            && ordinal > 0;
    }

    private (
        IReadOnlyList<Guid> Order,
        string? QueueLimitNotice) ApplyLibraryQueueLimit(
            IReadOnlyList<Guid> order,
            AudioLibraryTrack? selected)
    {
        if (selected is null)
        {
            return (order, null);
        }

        int selectedIndex = Array.IndexOf(
            order.ToArray(),
            selected.AssetId);
        if (selectedIndex < 0)
        {
            throw new AudioException(AudioErrorCode.QueueInvalid);
        }
        if (order.Count <= AudioPlaybackSession.MaximumQueueEntries)
        {
            return (order, null);
        }

        int suffixCount = Math.Min(
            AudioPlaybackSession.MaximumQueueEntries,
            order.Count - selectedIndex);
        int prefixCount =
            AudioPlaybackSession.MaximumQueueEntries - suffixCount;
        int start = selectedIndex - prefixCount;
        IReadOnlyList<Guid> limited = order
            .Skip(start)
            .Take(AudioPlaybackSession.MaximumQueueEntries)
            .ToArray();
        string? notice = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioQueueLimitedFormat),
            limited.Count,
            order.Count,
            AudioPlaybackSession.MaximumQueueEntries);
        return (limited, notice);
    }

    private async Task ExecuteAsync(
        Func<AudioPlaybackSession, AudioSessionState, CancellationToken, Task> action,
        CancellationToken cancellationToken,
        Func<Exception, string>? failureText = null)
    {
        if (_provider is null)
        {
            StatusMessage = _strings.Get(UiTextKey.AudioProviderUnavailable);
            return;
        }

        await _commandGate.WaitAsync(cancellationToken);
        lock (_sync)
        {
            _sessionClaimedByCommand = true;
            _startupInitializationError = null;
            _queueEditStatus = null;
            _statusMessageVersion++;
        }
        IsBusy = true;
        try
        {
            AudioPlaybackSession session = await EnsureSessionAsync(cancellationToken);
            await action(session, session.GetState(), cancellationToken);
            AudioSessionState state = session.GetState();
            lock (_sync)
            {
                if (!_transportPresentationSealed
                    && !state.IsClosing
                    && !state.IsClosed
                    && state.Queue.CurrentEntryId is not null)
                {
                    _transportReady = true;
                }
            }
            RefreshFromSession(session);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.AudioOperationCancelled);
        }
        catch (Exception error)
        {
            RefreshCachedState();
            StatusMessage = failureText?.Invoke(error)
                ?? ErrorText(error);
        }
        finally
        {
            IsBusy = false;
            _commandGate.Release();
            PlaySelectedCommand.NotifyCanExecuteChanged();
            PlayAlbumCommand.NotifyCanExecuteChanged();
            AppendAlbumCommand.NotifyCanExecuteChanged();
            AppendSelectedCommand.NotifyCanExecuteChanged();
            PlayNextSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        AudioPlaybackSession? session = null;
        await _commandGate.WaitAsync(cancellationToken);
        IsBusy = true;
        try
        {
            bool commandClaimed;
            lock (_sync)
            {
                commandClaimed = _sessionClaimedByCommand;
                session = _session;
            }
            if (commandClaimed)
            {
                if (session is null
                    || IsClosingOrClosed(session.GetState()))
                {
                    return;
                }
                lock (_sync)
                {
                    _transportReady = true;
                }
                RefreshFromSession(session);
                return;
            }

            session = await EnsureSessionAsync(cancellationToken);
            if (IsClosingOrClosed(session.GetState()))
                return;
            await session.RestoreSavedAsync(cancellationToken);
            if (IsClosingOrClosed(session.GetState()))
                return;
            lock (_sync)
            {
                _transportReady = true;
            }
            RefreshFromSession(session);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_sync) _transportReady = false;
            StatusMessage = _strings.Get(UiTextKey.AudioOperationCancelled);
        }
        catch (Exception error) when (
            IsExpectedStartupShutdownFailure(
                error,
                session,
                cancellationToken))
        {
            lock (_sync) _transportReady = false;
            RefreshCachedState();
        }
        catch (Exception error)
        {
            lock (_sync) _transportReady = false;
            RefreshCachedState();
            string stateError = session is null
                ? string.Empty
                : StateErrorText(session.GetState());
            _startupInitializationError = stateError.Length != 0
                ? stateError
                : ErrorText(error);
            StatusMessage = _startupInitializationError;
        }
        finally
        {
            IsBusy = false;
            _commandGate.Release();
            PlaySelectedCommand.NotifyCanExecuteChanged();
            PlayAlbumCommand.NotifyCanExecuteChanged();
            AppendAlbumCommand.NotifyCanExecuteChanged();
            AppendSelectedCommand.NotifyCanExecuteChanged();
            PlayNextSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    private static bool IsClosingOrClosed(AudioSessionState state) =>
        state.IsClosing || state.IsClosed;

    private static bool IsExpectedStartupShutdownFailure(
        Exception error,
        AudioPlaybackSession? session,
        CancellationToken cancellationToken)
    {
        AudioSessionState? state = session?.GetState();
        if (state?.State == AudioPlaybackState.ReleaseUnknown
            || string.Equals(
                state?.ErrorCode,
                AudioErrorCode.ReleaseUnknown,
                StringComparison.Ordinal)
            || error is AudioException
            {
                Code: AudioErrorCode.ReleaseUnknown
            })
        {
            return false;
        }

        bool closing =
            state?.IsClosing == true || state?.IsClosed == true;
        bool closeShaped = error is OperationCanceledException
            or ObjectDisposedException
            or AudioException { Code: AudioErrorCode.Closed };
        return closeShaped
            && (closing || cancellationToken.IsCancellationRequested);
    }

    private bool CanExecutePlaySelected() => CanPlaySelected;
    private bool CanExecutePlayAlbum() => CanPlayAlbum;
    private bool CanExecuteAppendAlbum() => CanAppendAlbum;
    private bool CanExecuteAppendSelected() => CanAppendSelected;
    private bool CanExecutePlayNextSelected() => CanPlayNextSelected;

    private void RefreshCachedState()
    {
        AudioPlaybackSession? session;
        lock (_sync)
            session = _session;
        if (session is not null)
            RefreshFromSession(session);
    }

    private async Task<AudioPlaybackSession> EnsureSessionAsync(
        CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_session is not null)
                return _session;
        }

        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            lock (_sync)
            {
                if (_session is not null)
                    return _session;
            }

            IAudioLibrarySessionProvider provider = _provider
                ?? throw new AudioException(AudioErrorCode.PersistenceUnavailable);
            AudioPlaybackSession created = await provider.GetOrCreateAsync(
                cancellationToken);
            CancellationTokenSource? staleMetadata;
            lock (_sync)
            {
                if (_session is not null)
                    return _session;
                if (_transportPresentationSealed)
                {
                    throw new AudioException(AudioErrorCode.Closed);
                }
                _session = created;
                created.StateChanged += OnSessionStateChanged;
                staleMetadata = _queueMetadataCancellation;
                _queueMetadataCancellation = null;
                _queueMetadataLookupKey = null;
                _queueMetadataGeneration++;
                _queueTracks =
                    new Dictionary<Guid, AudioLibraryTrack>();
                _queueSignature = null;
            }
            staleMetadata?.Cancel();
            RefreshFromSession(created);
            return created;
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private void OnSessionStateChanged()
    {
        TaskCompletionSource completion;
        lock (_sync)
        {
            if (_transportPresentationSealed)
            {
                return;
            }
            Interlocked.Exchange(ref _stateRefreshPending, 1);
            if (_stateRefreshRunning)
            {
                return;
            }
            _stateRefreshRunning = true;
            completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _stateRefreshTask = completion.Task;
        }
        _ = RunStateRefreshPumpAsync(completion);
    }

    private void OnLibraryActivityChanged(
        object? sender,
        LibraryActivityEventArgs args)
    {
        _ = sender;
        AudioPlaybackSession? session = null;
        CancellationTokenSource? cancellation = null;
        lock (_sync)
        {
            if (_transportPresentationSealed)
            {
                return;
            }

            HashSet<Guid>? declaredIds = args.AssetIds.Count == 0
                ? null
                : args.AssetIds.ToHashSet();
            bool libraryTracksChanged = declaredIds is null
                ? _tracks.Count != 0
                : _tracks.Keys.Any(declaredIds.Contains);
            if (libraryTracksChanged)
            {
                _tracks = declaredIds is null
                    ? new Dictionary<Guid, AudioLibraryTrack>()
                    : _tracks
                        .Where(pair => !declaredIds.Contains(pair.Key))
                        .ToDictionary(
                            pair => pair.Key,
                            pair => pair.Value);
                _librarySelectionVersion++;
            }
            if (_session is not { } currentSession)
            {
                return;
            }

            HashSet<Guid> queueAssetIds =
                currentSession.GetState().Queue.Entries
                    .Select(entry => entry.Asset.AssetId)
                    .ToHashSet();
            Guid[] affected = declaredIds is null
                ? queueAssetIds.ToArray()
                : declaredIds
                    .Where(queueAssetIds.Contains)
                    .ToArray();
            if (affected.Length == 0)
                return;

            var affectedSet = affected.ToHashSet();
            if (_queueTracks.Keys.Any(affectedSet.Contains))
            {
                _queueTracks = _queueTracks
                    .Where(pair =>
                        !affectedSet.Contains(pair.Key))
                    .ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value);
            }

            cancellation = _queueMetadataCancellation;
            _queueMetadataCancellation = null;
            _queueMetadataLookupKey = null;
            _queueMetadataGeneration++;
            _queueSignature = null;
            session = currentSession;
        }

        cancellation?.Cancel();
        try
        {
            _dispatcher.Enqueue(() =>
            {
                lock (_sync)
                {
                    if (_transportPresentationSealed
                        || !ReferenceEquals(_session, session))
                    {
                        return;
                    }
                }
                RefreshFromSession(session);
            });
        }
        catch
        {
            // Activity expiry cannot break playback or library metadata writes.
        }
    }

    private async Task RunStateRefreshPumpAsync(
        TaskCompletionSource completion)
    {
        try
        {
            while (true)
            {
                lock (_sync)
                {
                    if (Volatile.Read(ref _stateRefreshPending) == 0)
                    {
                        _stateRefreshRunning = false;
                        return;
                    }
                    Volatile.Write(ref _stateRefreshPending, 0);
                }

                try
                {
                    await _dispatcher.InvokeAsync(async () =>
                    {
                        AudioPlaybackSession? session;
                        lock (_sync)
                        {
                            session = _session;
                        }
                        if (session is not null)
                        {
                            RefreshFromSession(session);
                        }
                        await Task.CompletedTask;
                    });
                }
                catch (Exception error)
                {
                    StatusMessage = ErrorText(error);
                }
            }
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_stateRefreshTask, completion.Task))
                {
                    _stateRefreshRunning = false;
                }
            }
            completion.TrySetResult();
        }
    }

    private void NotifyRelativeSeekStateChanged()
    {
        OnPropertyChanged(nameof(CanSeekBackward));
        OnPropertyChanged(nameof(CanSeekForward));
        OnPropertyChanged(nameof(SeekBackwardHelpText));
        OnPropertyChanged(nameof(SeekForwardHelpText));
    }

    private void RefreshPresentation()
    {
        PlaySelectedCommand.NotifyCanExecuteChanged();
        PlayAlbumCommand.NotifyCanExecuteChanged();
        AppendAlbumCommand.NotifyCanExecuteChanged();
        AppendSelectedCommand.NotifyCanExecuteChanged();
        PlayNextSelectedCommand.NotifyCanExecuteChanged();
        ClearQueueCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanClearQueue));
        OnPropertyChanged(nameof(CanPlaySelected));
        OnPropertyChanged(nameof(CanPlayAlbum));
        OnPropertyChanged(nameof(CanAppendAlbum));
        OnPropertyChanged(nameof(CanAppendSelected));
        OnPropertyChanged(nameof(CanPlayNextSelected));
        OnPropertyChanged(nameof(CanControlCurrent));
        OnPropertyChanged(nameof(CanAdjustVolume));
        OnPropertyChanged(nameof(CanAdjustPlaybackRate));
        OnPropertyChanged(nameof(PlaybackRateHelpText));
        OnPropertyChanged(nameof(CanShowCurrentTrackInLibrary));
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
        OnPropertyChanged(nameof(CanSeek));
        NotifyRelativeSeekStateChanged();
        OnPropertyChanged(nameof(AudioInspectorVisibility));
        OnPropertyChanged(nameof(PlayerVisibility));
        OnPropertyChanged(nameof(QueueListVisibility));
        OnPropertyChanged(nameof(EmptyQueueVisibility));
    }

    private void ShowQueueEditStatus(
        AudioPlaybackSession session, AudioSessionState state, string message)
    {
        lock (_sync)
        {
            if (_transportPresentationSealed || !ReferenceEquals(_session, session)
                || _state?.QueueRevision != state.QueueRevision || IsClosingOrClosed(state))
            {
                return;
            }

            _queueEditStatus = (state.QueueRevision, message);
            _playbackRateStatusMessage = null;
            _statusMessageVersion++;
        }
        RefreshStatusMessage();
    }

    private void RefreshStatusMessage()
    {
        AudioSessionState? state;
        string? startupError;
        string? clearQueueStatus;
        string? transportStatus;
        string? queueLimitNotice;
        string? queueEditStatus;
        string? currentTrackLibraryStatus;
        string? playbackRateStatus;
        long statusVersion;
        lock (_sync)
        {
            statusVersion = ++_statusMessageVersion;
            state = _state;
            startupError = _startupInitializationError;
            clearQueueStatus = _clearQueueStatusMessage;
            transportStatus = _transportStatusMessage;
            queueLimitNotice = _queueLimitNotice;
            queueEditStatus = _queueEditStatus?.Message;
            currentTrackLibraryStatus =
                _currentTrackLibraryStatusMessage;
            playbackRateStatus =
                _playbackRateStatusMessage;
        }

        if (!ProviderAvailable)
        {
            StatusMessage = _strings.Get(UiTextKey.AudioProviderUnavailable);
            return;
        }

        string stateError = state is null
            ? string.Empty
            : StateErrorText(state);
        if (!string.IsNullOrWhiteSpace(playbackRateStatus))
        {
            if (System.Threading.Volatile.Read(
                    ref _statusMessageVersion)
                == statusVersion)
            {
                StatusMessage = JoinMessages(
                    [playbackRateStatus, stateError]);
            }
            return;
        }
        if (!string.IsNullOrWhiteSpace(queueEditStatus))
        {
            if (System.Threading.Volatile.Read(
                    ref _statusMessageVersion)
                == statusVersion)
            {
                StatusMessage = JoinMessages(
                    [queueEditStatus, stateError]);
            }
            return;
        }
        string nextStatus = startupError
            ?? (clearQueueStatus
                ?? (stateError.Length != 0
                    ? stateError
                    : currentTrackLibraryStatus
                        ?? transportStatus
                            ?? queueLimitNotice
                            ?? string.Empty));
        if (System.Threading.Volatile.Read(
                ref _statusMessageVersion)
            == statusVersion)
        {
            StatusMessage = nextStatus;
        }
    }

    private void NotifyTransportPresentationChanged()
    {
        lock (_sync)
        {
            if (_transportPresentationSealed)
            {
                return;
            }
        }
        Action? observers = TransportPresentationChanged;
        if (observers is null)
        {
            return;
        }

        foreach (Action observer in observers
            .GetInvocationList()
            .Cast<Action>())
        {
            try
            {
                observer();
            }
            catch
            {
                // Presentation observers cannot break playback or command cleanup.
            }
        }
    }

    private static bool HasNext(AudioSessionState state)
    {
        if (state.Queue.CurrentEntryId is not Guid current)
        {
            return false;
        }
        List<Guid> order = (state.Queue.PlaybackOrder
            ?? state.Queue.Entries.Select(entry => entry.EntryId).ToArray())
            .ToList();
        int index = order.IndexOf(current);
        return index >= 0 && (index < order.Count - 1
            || state.Queue.RepeatMode == AudioRepeatMode.All);
    }

    private static bool HasPrevious(AudioSessionState state)
    {
        if (state.Queue.CurrentEntryId is not Guid current)
        {
            return false;
        }
        List<Guid> order = (state.Queue.PlaybackOrder
            ?? state.Queue.Entries.Select(entry => entry.EntryId).ToArray())
            .ToList();
        int index = order.IndexOf(current);
        return index > 0
            || index == 0 && state.Queue.RepeatMode == AudioRepeatMode.All;
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        PlaySelectedCommand.NotifyCanExecuteChanged();
        PlayAlbumCommand.NotifyCanExecuteChanged();
        AppendAlbumCommand.NotifyCanExecuteChanged();
        AppendSelectedCommand.NotifyCanExecuteChanged();
        PlayNextSelectedCommand.NotifyCanExecuteChanged();
        ClearQueueCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanPlayNextSelected));
        OnPropertyChanged(nameof(CanClearQueue));
        OnPropertyChanged(nameof(CanLocateCurrentQueueItem));
        OnPropertyChanged(nameof(CanAdjustPlaybackRate));
        OnPropertyChanged(nameof(PlaybackRateHelpText));
        OnPropertyChanged(nameof(CanShowCurrentTrackInLibrary));
        OnPropertyChanged(nameof(UndoClearQueueVisibility));
        OnPropertyChanged(
            nameof(CanUndoQueueEntryRemoval));
        OnPropertyChanged(
            nameof(UndoQueueEntryRemovalVisibility));
        UndoQueueEntryRemovalCommand
            .NotifyCanExecuteChanged();
        SearchQueueLocateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSearchQueueLocate));
        ShowMoreQueueLocateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanShowMoreQueueLocate));
        OnPropertyChanged(nameof(QueueLocateShowMoreVisibility));
    }

    private void RefreshFromState(
        AudioSessionState state,
        AudioTransportTicket? publishedTicket)
    {
        lock (_sync)
        {
            if (_queueEditStatus is { } edit
                && (edit.Revision != state.QueueRevision || IsClosingOrClosed(state)))
            {
                _queueEditStatus = null;
                _statusMessageVersion++;
            }
            _state = state;
            _publishedTransportTicket = publishedTicket;
            SyncQueueTrackCacheLocked(visibleTracks: null);
            if (state.Queue.Entries.Count > 0
                || state.Persistence == AudioPersistenceStatus.Clean)
            {
                _clearQueueStatusMessage = null;
            }
            if (state.IsClosing || state.IsClosed)
            {
                _transportReady = false;
            }
        }
        AudioQueueEntry? current = state.Queue.Entries.FirstOrDefault(
            entry => entry.EntryId == state.Queue.CurrentEntryId);
        AudioLibraryTrack? currentTrack = current is null
            ? null
            : FindTrack(current);
        Guid? currentAssetId = current?.Asset.AssetId;
        if (CurrentEntryId != current?.EntryId
            || CurrentAssetId != currentAssetId)
        {
            lock (_sync)
            {
                Interlocked.Increment(
                    ref _currentTrackLibraryIdentityVersion);
                Interlocked.Increment(
                    ref _currentTrackLibraryRequestVersion);
                _activeCurrentTrackLibraryRequest = null;
                _currentTrackLibraryStatusMessage = null;
                _playbackRateStatusMessage = null;
            }
        }
        CurrentEntryId = current?.EntryId;
        CurrentAssetId = currentAssetId;
        HasCurrentTrack = current is not null;
        CurrentTitle = currentTrack is not null
            ? currentTrack.DisplayName
            : HasCurrentTrack ? _strings.Get(UiTextKey.AudioUnknownTrack) : string.Empty;
        CurrentSubtitle = currentTrack is not null
            ? FormatTrackSubtitle(currentTrack)
            : string.Empty;
        UpdateCurrentSongTitle(currentTrack);
        StateText = StateTextFor(state.State);
        PositionSeconds = state.Position?.TotalSeconds ?? 0;
        DurationSeconds = state.Duration?.TotalSeconds ?? 0;
        PositionText = FormatTime(state.Position, HasCurrentTrack);
        DurationText = FormatTime(state.Duration, HasCurrentTrack);
        bool showRemainingDuration;
        lock (_sync)
            showRemainingDuration = _showRemainingDuration;
        string? priorDurationDisplayText = DurationDisplayText;
        DurationDisplayText = showRemainingDuration
            ? FormatRemainingDuration(state, publishedTicket)
            : DurationText;
        if (!StringComparer.Ordinal.Equals(
                priorDurationDisplayText,
                DurationDisplayText))
        {
            OnPropertyChanged(nameof(DurationModeHelpText));
        }
        PlayPauseLabel = state.State is AudioPlaybackState.Playing
            or AudioPlaybackState.Buffering
                ? _strings.Get(UiTextKey.AudioPause)
                : _strings.Get(UiTextKey.AudioPlay);
        RepeatMode = state.Queue.RepeatMode;
        Shuffle = state.Queue.Shuffle;
        RepeatLabel = FormatRepeat(state.Queue.RepeatMode);
        ShuffleLabel = state.Queue.Shuffle
            ? _strings.Get(UiTextKey.AudioShuffleOn)
            : _strings.Get(UiTextKey.AudioShuffleOff);
        VolumePercent = Math.Round(
            Math.Clamp(state.Volume, 0, 1) * 100,
            MidpointRounding.AwayFromZero);
        IsMuted = state.IsMuted;
        if (state.PlaybackRate is double confirmedRate
            && double.IsFinite(confirmedRate)
            && confirmedRate > 0)
        {
            PlaybackRate = confirmedRate;
            IsPlaybackRateKnown = true;
        }
        else
        {
            PlaybackRate = AudioPlaybackRateOptions.Default;
            IsPlaybackRateKnown = false;
        }
        if (Volatile.Read(ref _volumeIntentsPending) == 0)
        {
            lock (_sync)
            {
                _desiredVolumePercent = VolumePercent;
                _desiredMuted = IsMuted;
            }
        }
        if (Volatile.Read(
                ref _playbackRateIntentsPending) == 0)
        {
            lock (_sync)
                _desiredPlaybackRate = PlaybackRate;
        }
        bool clearQueueUndoInvalidated;
        bool queueRemovalUndoInvalidated;
        lock (_sync)
        {
            clearQueueUndoInvalidated =
                _pendingClearQueueUndo is { } undo
                && (_session is null
                    || !ReferenceEquals(_session, undo.Session)
                    || IsClosingOrClosed(state)
                    || state.QueueRevision
                        != undo.QueueRevisionAfterClear
                    || state.Queue.Entries.Count > 0);
            if (clearQueueUndoInvalidated)
            {
                _pendingClearQueueUndo = null;
            }
            queueRemovalUndoInvalidated =
                _pendingQueueEntryRemovalUndo is { } removal
                && (_session is null
                    || !ReferenceEquals(
                        _session,
                        removal.Session)
                    || IsClosingOrClosed(state)
                    || !QueueRemovalUndoMatches(
                        state,
                        removal));
            if (queueRemovalUndoInvalidated)
            {
                _pendingQueueEntryRemovalUndo = null;
            }
        }
        if (clearQueueUndoInvalidated)
        {
            NotifyClearQueueUndoStateChanged();
        }
        if (queueRemovalUndoInvalidated)
        {
            NotifyQueueEntryRemovalUndoStateChanged();
        }
        RefreshStatusMessage();
        string signature = QueueSignature(state);
        if (!StringComparer.Ordinal.Equals(signature, _queueSignature))
        {
            string heading = FormatQueueHeading(_strings, state.Queue);
            RebuildQueueRows(state);
            if (!StringComparer.Ordinal.Equals(QueueHeading, heading))
            {
                QueueHeading = heading;
            }
            _queueSignature = signature;
        }
        RefreshPresentation();
        NotifyTransportPresentationChanged();
        QueueQueueMetadataResolution(state);
    }

    private void RefreshFromSession(
        AudioPlaybackSession session)
    {
        AudioStateTransportPublication publication =
            session.CaptureStateWithTransportTicket();
        RefreshFromState(
            publication.State,
            publication.Ticket);
    }

    private void UpdateCurrentSongTitle(
        AudioLibraryTrack? currentTrack)
    {
        if (_transportPresentationSealed
            || _state is
            {
                IsClosing: true
            } or
            {
                IsClosed: true
            })
        {
            currentTrack = null;
        }

        string displayName =
            currentTrack?.DisplayName ?? string.Empty;
        string title = currentTrack?.SongTitle is { } candidate
            && !string.IsNullOrWhiteSpace(candidate)
            && !StringComparer.Ordinal.Equals(
                candidate,
                displayName)
                ? candidate
                : string.Empty;
        if (title.Length == 0)
        {
            if (CurrentSongTitle.Length == 0
                && CurrentSongTitleText.Length == 0
                && CurrentSongTitleVisibility
                    == Visibility.Collapsed)
            {
                return;
            }

            CurrentSongTitle = string.Empty;
            CurrentSongTitleText = string.Empty;
            CurrentSongTitleVisibility = Visibility.Collapsed;
            return;
        }

        if (StringComparer.Ordinal.Equals(
                CurrentSongTitle,
                title)
            && CurrentSongTitleVisibility == Visibility.Visible)
        {
            return;
        }

        CurrentSongTitle = title;
        CurrentSongTitleText = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioQueueSongTitleFormat),
            title);
        CurrentSongTitleVisibility = Visibility.Visible;
    }

    internal static string FormatQueueHeading(
        IUiStringProvider strings,
        AudioQueueSnapshot? queue)
    {
        ArgumentNullException.ThrowIfNull(strings);
        int total = queue?.Entries.Count ?? 0;
        if (queue?.CurrentEntryId is Guid current)
        {
            for (int index = 0; index < queue.Entries.Count; index++)
            {
                if (queue.Entries[index].EntryId != current)
                {
                    continue;
                }

                return string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    strings.Get(UiTextKey.AudioQueueHeadingPositionFormat),
                    index + 1,
                    total);
            }
        }

        return string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.AudioQueueHeadingCountFormat),
            total);
    }

    private static string QueueSignature(AudioSessionState state) =>
        state.Queue.CurrentEntryId?.ToString("N")
        + "|"
        + string.Join(
            ",",
            state.Queue.Entries.Select(entry =>
                entry.EntryId.ToString("N")
                + ":"
                + entry.Asset.AssetId.ToString("N")
                + ":"
                + entry.Asset.ExpectedMetadataVersion
                    .ToString(
                        System.Globalization.CultureInfo
                            .InvariantCulture)));

    private static bool QueueRemovalUndoMatches(
        AudioSessionState state,
        PendingQueueEntryRemovalUndo undo)
    {
        AudioQueueEntryRemoval removal = undo.Removal;
        return state.QueueRevision
                == removal.QueueRevisionAfterRemoval
            && state.Queue.CurrentEntryId
                == removal.CurrentEntryIdAfterRemoval
            && !state.Queue.Entries.Any(entry =>
                entry.EntryId == removal.Entry.EntryId);
    }

    private void RebuildQueueRows(AudioSessionState state)
    {
        ClearQueueLocateResultsForQueueChange();
        IReadOnlyList<Guid> order = state.Queue.Entries
            .Select(entry => entry.EntryId)
            .ToArray();
        HashSet<Guid> entries = state.Queue.Entries
            .Select(entry => entry.EntryId)
            .ToHashSet();
        IReadOnlyDictionary<Guid, AudioQueueEntry> entriesById =
            state.Queue.Entries.ToDictionary(
                entry => entry.EntryId);
        List<AudioQueueRow> rows = [];
        Int128 knownDurationTicks = 0;
        int unknownDurationCount = 0;
        for (int index = 0; index < order.Count; index++)
        {
            Guid id = order[index];
            if (!entries.Contains(id)
                || !entriesById.TryGetValue(
                    id,
                    out AudioQueueEntry? entry))
                continue;
            AudioLibraryTrack? track = FindTrack(entry);
            string title = track is not null
                ? track.DisplayName
                : _strings.Get(UiTextKey.AudioUnknownTrack);
            string subtitle = track is not null
                ? FormatTrackSubtitle(track)
                : string.Empty;
            string songTitleText = track?.SongTitle is { } songTitle
                && !string.IsNullOrWhiteSpace(songTitle)
                && !StringComparer.Ordinal.Equals(
                    songTitle,
                    track.DisplayName)
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.AudioQueueSongTitleFormat),
                        songTitle)
                    : string.Empty;
            string searchText = track is null
                ? string.Empty
                : string.Join(
                    " ",
                    new[]
                    {
                        track.DisplayName,
                        track.Artist,
                        track.Album
                    }.Where(value => !string.IsNullOrWhiteSpace(value)));
            TimeSpan? duration = track?.Duration is { } candidate
                && candidate > TimeSpan.Zero
                    ? candidate
                    : null;
            if (duration is { } knownDuration)
            {
                knownDurationTicks += knownDuration.Ticks;
            }
            else
            {
                unknownDurationCount++;
            }
            string durationText = FormatQueueDuration(duration);
            string durationAccessibleText =
                FormatQueueDurationAccessible(duration);
            rows.Add(new(
                id,
                entry.Asset.AssetId,
                title,
                subtitle,
                searchText,
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.AudioMoveUpFormat),
                    title),
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.AudioMoveDownFormat),
                    title),
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.AudioMoveToStartFormat),
                    title,
                    id.ToString("D")),
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.AudioMoveToEndFormat),
                    title,
                    id.ToString("D")),
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.AudioRemoveFormat),
                    title),
                state.Queue.CurrentEntryId == id,
                index > 0,
                index < order.Count - 1,
                index > 0,
                index < order.Count - 1,
                track?.QueueMetadataResolved == true,
                _strings.Get(UiTextKey.AudioShowQueueEntryInLibrary),
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.AudioShowQueueEntryInLibraryFormat),
                    title,
                    id.ToString("D")),
                track?.SongTitle,
                songTitleText,
                durationText,
                durationAccessibleText));
        }
        lock (_sync)
        {
            _currentQueueRows.Clear();
            foreach (AudioQueueRow row in rows)
                _currentQueueRows.Add(row);
        }
        QueueRows.Clear();
        foreach (AudioQueueRow row in rows)
            QueueRows.Add(row);
        SetQueueDurationSummary(
            rows.Count,
            knownDurationTicks,
            unknownDurationCount);
        OnPropertyChanged(nameof(CanLocateCurrentQueueItem));
        RefreshPendingQueueLocateAfterQueueRowsChanged();
    }

    private void SetQueueDurationSummary(
        int totalCount,
        Int128 knownDurationTicks,
        int unknownDurationCount)
    {
        if (totalCount == 0)
        {
            QueueDurationSummary = string.Empty;
            return;
        }

        if (unknownDurationCount == totalCount)
        {
            QueueDurationSummary = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.AudioQueueDurationAllUnknownFormat),
                totalCount);
            return;
        }

        string knownText =
            FormatQueueDurationTicks(knownDurationTicks);
        QueueDurationSummary = unknownDurationCount > 0
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.AudioQueueKnownDurationPartialFormat),
                knownText,
                unknownDurationCount)
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.AudioQueueKnownDurationFormat),
                knownText);
    }

    private string FormatQueueDurationAccessible(
        TimeSpan? duration) =>
        duration is { } known && known > TimeSpan.Zero
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.AudioQueueItemDurationAccessibleFormat),
                FormatQueueDuration(known))
            : _strings.Get(
                UiTextKey.AudioQueueItemDurationUnknownAccessible);

    private static string FormatQueueDuration(
        TimeSpan? duration) =>
        duration is { } known && known > TimeSpan.Zero
            ? FormatQueueDurationTicks(known.Ticks)
            : UnknownTimeText;

    private static string FormatQueueDurationTicks(Int128 ticks)
    {
        Int128 totalSeconds = ticks <= 0
            ? 0
            : ticks / TimeSpan.TicksPerSecond;
        Int128 hours = totalSeconds / 3600;
        Int128 minutes = totalSeconds % 3600 / 60;
        Int128 seconds = totalSeconds % 60;
        var culture =
            System.Globalization.CultureInfo.CurrentCulture;
        return hours > 0
            ? hours.ToString(culture)
                + ":"
                + minutes.ToString("00", culture)
                + ":"
                + seconds.ToString("00", culture)
            : minutes.ToString(culture)
                + ":"
                + seconds.ToString("00", culture);
    }

    private void QueueQueueMetadataResolution(
        AudioSessionState state)
    {
        if (_queueMetadataQuery is null)
            return;

        AudioPlaybackSession? session;
        CancellationTokenSource? previous;
        CancellationTokenSource? cancellation = null;
        long generation = 0;
        string queueIdentity = string.Empty;
        Guid[] missingAssetIds;
        lock (_sync)
        {
            if (_transportPresentationSealed
                || _session is not { } currentSession)
            {
                return;
            }
            session = currentSession;
            HashSet<Guid> missing = state.Queue.Entries
                .Where(entry =>
                    FindTrackLocked(entry) is not
                    {
                        QueueMetadataResolved: true
                    })
                .Select(entry => entry.Asset.AssetId)
                .ToHashSet();
            if (missing.Count == 0)
            {
                previous = _queueMetadataCancellation;
                _queueMetadataCancellation = null;
                _queueMetadataLookupKey = null;
                _queueMetadataGeneration++;
                missingAssetIds = [];
            }
            else
            {
                missingAssetIds = missing
                    .OrderBy(id => id)
                    .Take(
                        LibraryAudioQueueMetadataLimits
                            .MaximumEntries)
                    .ToArray();
                queueIdentity = QueueSignature(state);
                string key = queueIdentity
                    + "|"
                    + string.Join(
                        ",",
                        missingAssetIds.Select(id =>
                            id.ToString("N")));
                if (StringComparer.Ordinal.Equals(
                    _queueMetadataLookupKey,
                    key))
                {
                    return;
                }
                previous = _queueMetadataCancellation;
                cancellation =
                    new CancellationTokenSource();
                _queueMetadataCancellation = cancellation;
                _queueMetadataLookupKey = key;
                generation = ++_queueMetadataGeneration;
            }
        }

        previous?.Cancel();
        if (cancellation is null)
            return;
        _ = ResolveQueueMetadataAsync(
            session,
            queueIdentity,
            generation,
            missingAssetIds,
            cancellation);
    }

    private async Task ResolveQueueMetadataAsync(
        AudioPlaybackSession session,
        string queueIdentity,
        long generation,
        IReadOnlyList<Guid> missingAssetIds,
        CancellationTokenSource cancellation)
    {
        CancellationToken cancellationToken = cancellation.Token;
        try
        {
            IReadOnlyList<LibraryAudioQueueMetadataDto> rows =
                await _queueMetadataQuery!
                    .GetAudioQueueMetadataAsync(
                        missingAssetIds,
                        cancellationToken);
            var resolved =
                new Dictionary<Guid, AudioLibraryTrack>();
            foreach (LibraryAudioQueueMetadataDto row in rows)
            {
                if (!missingAssetIds.Contains(row.AssetId))
                    continue;
                resolved[row.AssetId] =
                    new AudioLibraryTrack(
                        row.AssetId,
                        row.MetadataVersion,
                        row.DisplayName,
                        row.Artist,
                        row.Album,
                        Duration: row.Duration,
                        row.IsAvailable,
                        QueueMetadataResolved: true,
                        SongTitle: row.SongTitle);
            }
            cancellationToken.ThrowIfCancellationRequested();
            bool published = false;
            lock (_sync)
            {
                if (_transportPresentationSealed
                    || generation != _queueMetadataGeneration
                    || !ReferenceEquals(_session, session)
                    || !StringComparer.Ordinal.Equals(
                        QueueSignature(session.GetState()),
                        queueIdentity))
                {
                    return;
                }

                HashSet<Guid> currentAssetIds =
                    session.GetState().Queue.Entries
                        .Select(entry => entry.Asset.AssetId)
                        .ToHashSet();
                IReadOnlyDictionary<Guid, HashSet<long>> expectedVersions =
                    ExpectedQueueMetadataVersions(session.GetState());
                var next = new Dictionary<Guid, AudioLibraryTrack>();
                foreach ((Guid assetId, AudioLibraryTrack track)
                    in _queueTracks)
                {
                    if (currentAssetIds.Contains(assetId)
                        && expectedVersions.TryGetValue(
                            assetId,
                            out HashSet<long>? versions)
                        && versions.Contains(track.MetadataVersion))
                    {
                        next[assetId] = track;
                    }
                }
                foreach (Guid assetId in missingAssetIds)
                    next.Remove(assetId);
                foreach ((Guid assetId, AudioLibraryTrack track)
                    in resolved)
                {
                    if (expectedVersions.TryGetValue(
                            assetId,
                            out HashSet<long>? versions)
                        && versions.Contains(track.MetadataVersion))
                    {
                        AudioLibraryTrack replacement = track;
                        if ((!track.Duration.HasValue
                                || track.Duration.Value
                                    <= TimeSpan.Zero)
                            && _queueTracks.TryGetValue(
                                assetId,
                                out AudioLibraryTrack? cached)
                            && cached.MetadataVersion
                                == track.MetadataVersion
                            && cached.Duration is { } knownDuration
                            && knownDuration > TimeSpan.Zero)
                        {
                            replacement = track with
                            {
                                Duration = knownDuration
                            };
                        }
                        next[assetId] = replacement;
                    }
                }
                _queueTracks = next;
                _queueSignature = null;
                published = true;
            }
            if (!published)
                return;
            await _dispatcher.InvokeAsync(() =>
            {
                if (!cancellationToken.IsCancellationRequested
                    && ReferenceEquals(_session, session)
                    && generation == _queueMetadataGeneration
                    && StringComparer.Ordinal.Equals(
                        QueueSignature(session.GetState()),
                        queueIdentity))
                {
                    RefreshFromSession(session);
                    RefreshPendingQueueLocateAfterQueueRowsChanged();
                }
                return Task.CompletedTask;
            });
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            // Keep the failed queue/lookup identity suppressed until an explicit
            // library refresh or a relevant activity event invalidates it.
        }
        finally
        {
            bool notifyCompletion;
            lock (_sync)
            {
                if (generation == _queueMetadataGeneration
                    && ReferenceEquals(
                        _queueMetadataCancellation,
                        cancellation))
                {
                    _queueMetadataCancellation = null;
                    notifyCompletion = true;
                }
                else
                {
                    notifyCompletion = false;
                }
            }
            cancellation.Dispose();
            if (notifyCompletion)
            {
                try
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        RefreshPendingQueueLocateAfterQueueRowsChanged();
                        return Task.CompletedTask;
                    });
                }
                catch
                {
                }
            }
        }
    }

    private AudioLibraryTrack? FindTrack(
        AudioQueueEntry entry)
    {
        lock (_sync)
        {
            return FindTrackLocked(entry);
        }
    }

    private AudioLibraryTrack? FindTrackLocked(
        AudioQueueEntry entry)
    {
        Guid assetId = entry.Asset.AssetId;
        AudioLibraryTrack? selected = null;
        if (_tracks.TryGetValue(
                assetId,
                out AudioLibraryTrack? visible)
            && visible.MetadataVersion
                == entry.Asset.ExpectedMetadataVersion)
        {
            selected = visible;
        }
        if (_queueTracks.TryGetValue(
                assetId,
                out AudioLibraryTrack? cached))
        {
            if (cached.MetadataVersion
                == entry.Asset.ExpectedMetadataVersion)
            {
                selected = selected is null
                    ? cached
                    : MergeTrackMetadata(selected, cached);
            }
        }
        return selected;
    }

    private string FormatTrackSubtitle(AudioLibraryTrack track)
    {
        string[] parts = new[] { track.Artist, track.Album }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();
        return parts.Length == 0
            ? _strings.Get(UiTextKey.AudioUnknownArtistAlbum)
            : string.Join(" · ", parts);
    }

    private string StateTextFor(AudioPlaybackState state) =>
        _strings.Get(state switch
        {
            AudioPlaybackState.Playing => UiTextKey.AudioStatePlaying,
            AudioPlaybackState.Buffering => UiTextKey.AudioStateBuffering,
            AudioPlaybackState.Paused => UiTextKey.AudioStatePaused,
            AudioPlaybackState.Ended => UiTextKey.AudioStateEnded,
            AudioPlaybackState.Stopped => UiTextKey.AudioStateStopped,
            AudioPlaybackState.CodecUnknown => UiTextKey.AudioCodecUnavailable,
            AudioPlaybackState.Unsupported => UiTextKey.AudioUnsupported,
            AudioPlaybackState.Unavailable => UiTextKey.AudioSourceUnavailable,
            AudioPlaybackState.Blocked => UiTextKey.AudioRestoreUnmapped,
            AudioPlaybackState.ReleaseUnknown => UiTextKey.AudioReleaseUnknown,
            AudioPlaybackState.Failed => UiTextKey.AudioPlaybackFailed,
            AudioPlaybackState.Closed => UiTextKey.AudioStateClosed,
            _ => UiTextKey.AudioStateUnknown
        });

    private void SetClearQueueStatus(
        AudioSessionState state,
        string? message)
    {
        message = string.IsNullOrWhiteSpace(message)
            ? null
            : message;
        bool queueEmpty = state.Queue.Entries.Count == 0;
        lock (_sync)
        {
            _clearQueueStatusMessage = queueEmpty ? message : null;
        }

        if (!queueEmpty
            && message is not null
            && StateErrorText(state).Length == 0)
        {
            StatusMessage = message;
        }
        else
        {
            RefreshStatusMessage();
        }
        RefreshPresentation();
    }

    private void SetPendingClearQueueUndo(
        AudioPlaybackSession session,
        AudioSessionState before,
        AudioSessionState after)
    {
        if (after.Queue.Entries.Count != 0
            || before.Queue.Entries.Count == 0)
        {
            return;
        }

        bool removalUndoChanged;
        lock (_sync)
        {
            removalUndoChanged =
                _pendingQueueEntryRemovalUndo is not null;
            _pendingQueueEntryRemovalUndo = null;
            _pendingClearQueueUndo = new PendingClearQueueUndo(
                session,
                before.Queue,
                after.QueueRevision);
        }
        NotifyClearQueueUndoStateChanged();
        if (removalUndoChanged)
        {
            NotifyQueueEntryRemovalUndoStateChanged();
        }
    }

    private void NotifyClearQueueUndoStateChanged()
    {
        OnPropertyChanged(nameof(CanUndoClearQueue));
        OnPropertyChanged(nameof(UndoClearQueueVisibility));
        OnPropertyChanged(nameof(PlayerVisibility));
        UndoClearQueueCommand.NotifyCanExecuteChanged();
    }

    private void NotifyQueueEntryRemovalUndoStateChanged()
    {
        OnPropertyChanged(nameof(CanUndoQueueEntryRemoval));
        OnPropertyChanged(
            nameof(UndoQueueEntryRemovalVisibility));
        OnPropertyChanged(nameof(PlayerVisibility));
        UndoQueueEntryRemovalCommand
            .NotifyCanExecuteChanged();
    }

    private string ClearQueueStatusText(
        AudioSessionState state,
        Exception? error)
    {
        var messages = new List<string>();
        if (state.State == AudioPlaybackState.ReleaseUnknown
            || error is AudioException
            {
                Code: AudioErrorCode.ReleaseUnknown
            })
        {
            messages.Add(_strings.Get(UiTextKey.AudioReleaseUnknown));
        }

        if (state.Queue.Entries.Count == 0)
        {
            switch (state.Persistence)
            {
                case AudioPersistenceStatus.Conflict:
                    messages.Add(
                        _strings.Get(UiTextKey.AudioClearQueueConflict));
                    break;
                case AudioPersistenceStatus.Failed:
                case AudioPersistenceStatus.Unavailable:
                case AudioPersistenceStatus.NotLoaded:
                case AudioPersistenceStatus.Dirty:
                    messages.Add(
                        _strings.Get(UiTextKey.AudioClearQueueNotSaved));
                    break;
            }
        }
        else
        {
            if (state.Persistence == AudioPersistenceStatus.Conflict)
            {
                messages.Add(
                    _strings.Get(UiTextKey.AudioPersistenceConflict));
            }
            else if (state.Persistence == AudioPersistenceStatus.Failed)
            {
                messages.Add(
                    _strings.Get(UiTextKey.AudioPersistenceFailed));
            }
        }

        if (messages.Count == 0
            && error is OperationCanceledException)
        {
            messages.Add(_strings.Get(UiTextKey.AudioOperationCancelled));
        }
        else if (messages.Count == 0 && error is not null)
        {
            messages.Add(ErrorText(error));
        }
        return JoinMessages(messages);
    }

    private string StateErrorText(AudioSessionState state)
    {
        var messages = new List<string>();
        string formatError = state.ErrorCode switch
        {
            AudioErrorCode.SourceUnavailable =>
                _strings.Get(UiTextKey.AudioSourceUnavailable),
            AudioErrorCode.SourceChanged =>
                _strings.Get(UiTextKey.AudioSourceChanged),
            AudioErrorCode.ProgressUnknown =>
                _strings.Get(UiTextKey.AudioSeekUnavailable),
            AudioErrorCode.RestoreUnmapped =>
                _strings.Get(UiTextKey.AudioRestoreUnmapped),
            AudioErrorCode.PersistenceUnavailable =>
                _strings.Get(UiTextKey.AudioPersistenceUnavailable),
            AudioErrorCode.PersistenceConflict =>
                _strings.Get(UiTextKey.AudioPersistenceConflict),
            AudioErrorCode.PersistenceFailed =>
                _strings.Get(UiTextKey.AudioPersistenceFailed),
            _ => string.Empty
        };
        if (formatError.Length != 0)
            messages.Add(formatError);
        if (state.Persistence == AudioPersistenceStatus.Conflict)
        {
            messages.Add(_strings.Get(UiTextKey.AudioPersistenceConflict));
        }
        else if (state.Persistence == AudioPersistenceStatus.Failed)
        {
            messages.Add(_strings.Get(UiTextKey.AudioPersistenceFailed));
        }
        if (state.State is AudioPlaybackState.CodecUnknown)
            messages.Add(_strings.Get(UiTextKey.AudioCodecUnavailable));
        if (state.State is AudioPlaybackState.Unsupported)
            messages.Add(_strings.Get(UiTextKey.AudioUnsupported));
        if (state.State is AudioPlaybackState.Unavailable)
            messages.Add(_strings.Get(UiTextKey.AudioSourceUnavailable));
        if (state.State is AudioPlaybackState.Blocked)
            messages.Add(_strings.Get(UiTextKey.AudioRestoreUnmapped));
        if (state.State is AudioPlaybackState.ReleaseUnknown)
            messages.Add(_strings.Get(UiTextKey.AudioReleaseUnknown));
        if (state.State is AudioPlaybackState.Failed)
            messages.Add(_strings.Get(UiTextKey.AudioPlaybackFailed));
        return JoinMessages(messages);
    }

    private static string JoinMessages(IEnumerable<string> messages) =>
        string.Join(
            " ",
            messages
                .Where(message => !string.IsNullOrWhiteSpace(message))
                .Distinct(StringComparer.Ordinal));

    private string ErrorText(Exception error) => error is AudioException audio
        ? audio.Code switch
        {
            AudioErrorCode.SourceUnavailable =>
                _strings.Get(UiTextKey.AudioSourceUnavailable),
            AudioErrorCode.SourceChanged =>
                _strings.Get(UiTextKey.AudioSourceChanged),
            AudioErrorCode.PersistenceUnavailable =>
                _strings.Get(UiTextKey.AudioPersistenceUnavailable),
            AudioErrorCode.PersistenceConflict =>
                _strings.Get(UiTextKey.AudioPersistenceConflict),
            AudioErrorCode.PersistenceFailed =>
                _strings.Get(UiTextKey.AudioPersistenceFailed),
            AudioErrorCode.QueueFull =>
                _strings.Get(UiTextKey.AudioQueueFull),
            AudioErrorCode.ProgressUnknown =>
                _strings.Get(UiTextKey.AudioSeekUnavailable),
            AudioErrorCode.RestoreUnmapped =>
                _strings.Get(UiTextKey.AudioRestoreUnmapped),
            AudioErrorCode.ReleaseUnknown =>
                _strings.Get(UiTextKey.AudioReleaseUnknown),
            _ => _strings.Get(UiTextKey.AudioOperationFailed)
        }
        : _strings.Get(UiTextKey.AudioOperationFailed);

    private string FormatRepeat(AudioRepeatMode mode) =>
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioRepeatFormat),
            _strings.Get(mode switch
            {
                AudioRepeatMode.One => UiTextKey.AudioRepeatOne,
                AudioRepeatMode.All => UiTextKey.AudioRepeatAll,
                _ => UiTextKey.AudioRepeatOff
            }));

    private static string FormatTime(
        TimeSpan? value,
        bool hasCurrentTrack)
    {
        if (!hasCurrentTrack)
            return "0:00";
        if (value is not TimeSpan time || time < TimeSpan.Zero)
            return UnknownTimeText;
        long hours = time.Ticks / TimeSpan.TicksPerHour;
        return hours >= 1
            ? $"{hours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    private string FormatRemainingDuration(
        AudioSessionState? state,
        AudioTransportTicket? ticket)
    {
        if (state is null
            || ticket is null
            || ticket.RequestedPlaybackId == Guid.Empty
            || state.Queue.CurrentEntryId != ticket.EntryId
            || state.State is not (
                AudioPlaybackState.Playing
                or AudioPlaybackState.Buffering
                or AudioPlaybackState.Paused
                or AudioPlaybackState.Ended)
            || state.Position is not TimeSpan position
            || state.Duration is not TimeSpan duration
            || duration <= TimeSpan.Zero
            || position < TimeSpan.Zero
            || position > duration)
        {
            return UnknownTimeText;
        }

        AudioQueueEntry? current =
            state.Queue.Entries.FirstOrDefault(
                entry => entry.EntryId == ticket.EntryId);
        if (current is null
            || current.Asset.AssetId != ticket.AssetId)
        {
            return UnknownTimeText;
        }

        long remainingTicks = duration.Ticks - position.Ticks;
        long seconds = remainingTicks / TimeSpan.TicksPerSecond;
        if (remainingTicks % TimeSpan.TicksPerSecond != 0)
            seconds++;
        long hours = seconds / 3600;
        long minutes = seconds / 60 % 60;
        long remainder = seconds % 60;
        string formatted = hours > 0
            ? $"{hours}:{minutes:00}:{remainder:00}"
            : $"{minutes}:{remainder:00}";
        return string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioMiniPlayerRemainingFormat),
            formatted);
    }
}
