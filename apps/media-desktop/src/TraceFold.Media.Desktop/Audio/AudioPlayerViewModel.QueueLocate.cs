using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Audio;

public sealed record AudioQueueLocateResult(
    AudioQueueRow Row,
    int QueueIndex,
    string PositionText,
    string EntryIdText,
    string AccessibleName,
    string SwitchToTrackAccessibleName = "")
{
    public Guid EntryId => Row.EntryId;
    public string Title => Row.Title;
    public string Subtitle => Row.Subtitle;
    public string SongTitleText => Row.SongTitleText;
    public Visibility SongTitleVisibility => Row.SongTitleVisibility;
    public bool CanSwitchToTrack => !Row.IsCurrent;
}

public sealed partial class AudioPlayerViewModel
{
    private const int QueueLocatePageSize = 20;
    private readonly HashSet<AudioQueueLocateResult>
        _activeQueueLocateResults =
            new(ReferenceEqualityComparer.Instance);
    private QueueLocateSnapshot? _queueLocateSnapshot;
    private QueueLocatePending? _queueLocatePending;
    private long _queueLocateResultVersion;

    public ObservableCollection<AudioQueueLocateResult>
        QueueLocateResults { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchQueueLocateCommand))]
    public partial string QueueLocateQuery { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueLocateStatusVisibility))]
    public partial string QueueLocateStatusMessage
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueLocateResultsVisibility))]
    public partial bool HasQueueLocateResults { get; private set; }

    public string QueueLocateLabel =>
        _strings.Get(UiTextKey.AudioQueueLocateLabel);

    public string QueueLocatePlaceholder =>
        _strings.Get(UiTextKey.AudioQueueLocatePlaceholder);

    public string QueueLocateActionLabel =>
        _strings.Get(UiTextKey.AudioQueueLocateAction);

    public string QueueLocateShowMoreLabel =>
        _strings.Get(UiTextKey.AudioQueueLocateShowMore);

    public bool CanSearchQueueLocate =>
        ProviderAvailable
        && !IsBusy
        && !_transportPresentationSealed
        && QueueRows.Count != 0
        && !string.IsNullOrWhiteSpace(QueueLocateQuery);

    public bool CanShowMoreQueueLocate =>
        ProviderAvailable
        && !IsBusy
        && CanQueueLocateSnapshotBeUsed()
        && _queueLocateSnapshot is { } snapshot
        && QueueLocateResults.Count < snapshot.Matches.Count;

    public Visibility QueueLocateShowMoreVisibility =>
        CanShowMoreQueueLocate
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility QueueLocateStatusVisibility =>
        string.IsNullOrWhiteSpace(QueueLocateStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility QueueLocateResultsVisibility =>
        HasQueueLocateResults
        && QueueLocateResults.Count != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    [RelayCommand(CanExecute = nameof(CanSearchQueueLocate))]
    private void SearchQueueLocate()
    {
        ExecuteQueueLocateSearch(QueueLocateQuery);
    }

    private void ExecuteQueueLocateSearch(string submittedQuery)
    {
        string query = submittedQuery.Trim();
        AudioPlaybackSession? session = null;
        string queueSignature = string.Empty;
        if (query.Length == 0
            || QueueRows.Count == 0
            || !StringComparer.Ordinal.Equals(
                query,
                QueueLocateQuery.Trim())
            || !TryCaptureQueueLocateSource(
                out session,
                out queueSignature))
        {
            ClearQueueLocateResultsForQueueChange();
            return;
        }

        AudioQueueRow[] rows = QueueRows.ToArray();
        int incompleteCount = rows.Count(row =>
            string.IsNullOrWhiteSpace(row.SearchText)
            || !row.QueueMetadataResolved);
        bool metadataPending = incompleteCount != 0
            && IsQueueMetadataResolutionPending(
                session,
                queueSignature);
        if (metadataPending)
        {
            lock (_sync)
            {
                _queueLocatePending = new(
                    session,
                    queueSignature,
                    query);
            }
        }
        else
        {
            lock (_sync)
            {
                _queueLocatePending = null;
            }
        }
        AudioQueueLocateResult[] matches = rows
            .Select((row, index) => new
            {
                Row = row,
                Index = index
            })
            .Where(item =>
                item.Row.SearchText.Contains(
                    query,
                    StringComparison.CurrentCultureIgnoreCase)
                || item.Row.SongTitle?.Contains(
                    query,
                    StringComparison.CurrentCultureIgnoreCase) == true)
            .Select(item => CreateQueueLocateResult(
                item.Row,
                item.Index + 1))
            .ToArray();

        var snapshot = new QueueLocateSnapshot(
            session,
            queueSignature,
            query,
            matches,
            incompleteCount,
            metadataPending);
        if (!IsQueueLocateSnapshotCurrent(snapshot))
        {
            ClearQueueLocateResultsForQueueChange();
            return;
        }

        lock (_sync)
        {
            _queueLocateSnapshot = snapshot;
            _queueLocateResultVersion++;
            _activeQueueLocateResults.Clear();
        }
        QueueLocateResults.Clear();
        AppendQueueLocatePage();
    }

    [RelayCommand(CanExecute = nameof(CanShowMoreQueueLocate))]
    private void ShowMoreQueueLocate()
    {
        if (!CanShowMoreQueueLocate)
        {
            return;
        }

        AppendQueueLocatePage();
    }

    private void AppendQueueLocatePage()
    {
        if (_queueLocateSnapshot is not { } snapshot
            || !IsQueueLocateSnapshotCurrent(snapshot))
        {
            ClearQueueLocateResultsForQueueChange();
            return;
        }

        AudioQueueLocateResult[] additions = snapshot.Matches
            .Skip(QueueLocateResults.Count)
            .Take(QueueLocatePageSize)
            .ToArray();
        bool current;
        lock (_sync)
        {
            current =
                ReferenceEquals(_queueLocateSnapshot, snapshot)
                && IsQueueLocateSnapshotCurrentLocked(snapshot);
            if (current)
            {
                foreach (AudioQueueLocateResult match in additions)
                {
                    _activeQueueLocateResults.Add(match);
                }
            }
        }
        if (!current)
        {
            ClearQueueLocateResultsForQueueChange();
            return;
        }
        foreach (AudioQueueLocateResult match in additions)
        {
            QueueLocateResults.Add(match);
        }

        HasQueueLocateResults = QueueLocateResults.Count != 0;
        OnPropertyChanged(nameof(QueueLocateResultsVisibility));
        OnPropertyChanged(nameof(CanShowMoreQueueLocate));
        OnPropertyChanged(nameof(QueueLocateShowMoreVisibility));
        ShowMoreQueueLocateCommand.NotifyCanExecuteChanged();
        QueueLocateStatusMessage = snapshot.IncompleteCount != 0
            ? snapshot.Matches.Count == 0
                ? _strings.Get(
                    snapshot.MetadataPending
                        ? UiTextKey.AudioQueueLocateMetadataPending
                        : UiTextKey.AudioQueueLocateMetadataUnavailable)
                : string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        snapshot.MetadataPending
                            ? UiTextKey.AudioQueueLocatePartialLoadingFormat
                            : UiTextKey.AudioQueueLocatePartialUnavailableFormat),
                    QueueLocateResults.Count,
                    snapshot.Matches.Count,
                    snapshot.IncompleteCount)
            : snapshot.Matches.Count switch
        {
            0 => _strings.Get(UiTextKey.AudioQueueLocateEmpty),
            var total when QueueLocateResults.Count < total => string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioQueueLocateRangeFormat),
                QueueLocateResults.Count,
                total),
            _ => string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioQueueLocateFoundFormat),
                snapshot.Matches.Count)
        };
    }

    partial void OnQueueLocateQueryChanged(string value)
    {
        _ = value;
        lock (_sync)
        {
            _queueLocatePending = null;
        }
        ClearQueueLocateResultsForQueueChange();
    }

    internal bool TryResolveQueueLocateTarget(
        AudioQueueLocateResult result,
        out AudioQueueRow row)
    {
        row = null!;
        lock (_sync)
        {
            if (!ProviderAvailable
                || _transportPresentationSealed
                || _queueLocateSnapshot is not { } snapshot
                || !ReferenceEquals(_queueLocateSnapshot, snapshot)
                || !IsQueueLocateSnapshotCurrentLocked(snapshot)
                || !_activeQueueLocateResults.Contains(result)
                || !_currentQueueRows.Contains(result.Row)
                || result.EntryId != result.Row.EntryId)
            {
                return false;
            }
            row = result.Row;
            return true;
        }
    }

    internal async Task<bool> SwitchToQueueLocateResultAsync(
        AudioQueueLocateResult result,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!TryCaptureQueueLocateSelection(result, out var ticket))
        {
            return false;
        }

        bool acquired = false;
        bool busySet = false;
        try
        {
            await _commandGate.WaitAsync(cancellationToken);
            acquired = true;
            lock (_sync)
            {
                if (!IsQueueLocateSelectionCurrentLocked(ticket))
                {
                    return false;
                }
            }

            IsBusy = true;
            busySet = true;
            lock (_sync)
            {
                if (!IsQueueLocateSelectionCurrentLocked(ticket))
                {
                    return false;
                }
                _sessionClaimedByCommand = true;
                _startupInitializationError = null;
                _queueEditStatus = null;
                _statusMessageVersion++;
            }

            AudioQueueEntrySelectionResult selection =
                await ticket.Session
                    .SelectQueueEntryIfQueueRevisionAsync(
                        ticket.Entry,
                        ticket.QueueRevision,
                        cancellationToken,
                        () => IsQueueLocateSelectionCurrent(ticket));
            bool presentationCurrent;
            lock (_sync)
            {
                presentationCurrent =
                    !_transportPresentationSealed
                    && ReferenceEquals(_session, ticket.Session);
            }
            if (presentationCurrent
                && selection.Status
                    == AudioQueueEntrySelectionStatus.Selected)
            {
                RefreshFromSession(ticket.Session);
            }
            return selection.Status
                == AudioQueueEntrySelectionStatus.Selected;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            bool presentationCurrent;
            lock (_sync)
            {
                presentationCurrent =
                    !_transportPresentationSealed
                    && ReferenceEquals(_session, ticket.Session);
            }
            if (presentationCurrent)
            {
                RefreshCachedState();
                StatusMessage = _strings.Get(
                    UiTextKey.AudioOperationCancelled);
            }
            return false;
        }
        catch (Exception error)
        {
            bool presentationCurrent;
            lock (_sync)
            {
                presentationCurrent =
                    !_transportPresentationSealed
                    && ReferenceEquals(_session, ticket.Session);
            }
            if (presentationCurrent)
            {
                RefreshCachedState();
                StatusMessage = ErrorText(error);
            }
            return false;
        }
        finally
        {
            if (busySet)
            {
                IsBusy = false;
            }
            if (acquired)
            {
                _commandGate.Release();
                if (busySet)
                {
                    PlaySelectedCommand.NotifyCanExecuteChanged();
                    PlayAlbumCommand.NotifyCanExecuteChanged();
                    AppendAlbumCommand.NotifyCanExecuteChanged();
                    AppendSelectedCommand.NotifyCanExecuteChanged();
                    PlayNextSelectedCommand.NotifyCanExecuteChanged();
                }
            }
        }
    }

    public void ReportQueueLocateResultLocated(
        AudioQueueLocateResult result)
    {
        if (!TryResolveQueueLocateTarget(result, out AudioQueueRow row))
            return;
        QueueLocateStatusMessage = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioQueueLocateLocatedFormat),
            FormatQueueLocateDescription(row));
    }

    internal bool ReportQueueLocateResultFocusing(
        AudioQueueLocateResult result)
    {
        if (!TryResolveQueueLocateTarget(result, out AudioQueueRow row))
            return false;
        QueueLocateStatusMessage = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioQueueLocateFocusingFormat),
            FormatQueueLocateDescription(row));
        return true;
    }

    public void ReportQueueLocateResultFocusFailed(
        AudioQueueLocateResult result)
    {
        if (!TryResolveQueueLocateTarget(result, out _))
            return;
        QueueLocateStatusMessage =
            _strings.Get(UiTextKey.AudioQueueLocateFocusFailed);
    }

    private AudioQueueLocateResult CreateQueueLocateResult(
        AudioQueueRow row,
        int queueIndex)
    {
        string position = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioQueuePositionFormat),
            queueIndex,
            QueueRows.Count);
        string entryId = row.EntryId.ToString("D");
        string entryText = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.AudioQueueEntryIdFormat),
            entryId);
        string accessibleName = string.IsNullOrWhiteSpace(
            row.SongTitleText)
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.AudioQueueLocateResultAccessibleFormat),
                position,
                row.Title,
                row.Subtitle,
                entryId)
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey
                        .AudioQueueLocateResultWithSongTitleAccessibleFormat),
                position,
                row.Title,
                row.SongTitleText,
                row.Subtitle,
                entryId);
        string switchToTrackAccessibleName = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.AudioQueueLocateSwitchToTrackAccessibleFormat),
            position,
            FormatQueueLocateDescription(row));
        return new AudioQueueLocateResult(
            row,
            queueIndex,
            position,
            entryText,
            accessibleName,
            switchToTrackAccessibleName);
    }

    private string FormatQueueLocateDescription(AudioQueueRow row) =>
        string.IsNullOrWhiteSpace(row.SongTitleText)
            ? row.Title
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioQueueLocateDescriptionFormat),
                row.Title,
                row.SongTitleText);

    internal void ClearQueueLocateResultsForQueueChange()
    {
        QueueLocatePending? pending;
        lock (_sync)
        {
            pending = _queueLocatePending;
            if (pending is not null
                && !IsQueueLocatePendingCurrentLocked(pending))
            {
                _queueLocatePending = null;
                pending = null;
            }
        }
        ApplyEmptyQueueLocateState(
            pending is not null
                ? _strings.Get(
                    UiTextKey.AudioQueueLocateMetadataPending)
                : string.IsNullOrWhiteSpace(QueueLocateQuery)
                    ? string.Empty
                    : _strings.Get(
                        UiTextKey.AudioQueueLocatePrompt));
    }

    private void RefreshPendingQueueLocateAfterQueueRowsChanged()
    {
        QueueLocatePending? pending;
        lock (_sync)
        {
            pending = _queueLocatePending;
            if (pending is not null
                && !IsQueueLocatePendingCurrentLocked(pending))
            {
                _queueLocatePending = null;
                pending = null;
            }
        }
        if (pending is null)
        {
            return;
        }

        ExecuteQueueLocateSearch(pending.Query);
    }

    private bool IsQueueMetadataResolutionPending(
        AudioPlaybackSession session,
        string queueSignature)
    {
        lock (_sync)
        {
            return _queueMetadataQuery is not null
                && _queueMetadataCancellation is not null
                && !_transportPresentationSealed
                && ReferenceEquals(_session, session)
                && _state is
                {
                    IsClosing: false,
                    IsClosed: false
                } state
                && StringComparer.Ordinal.Equals(
                    QueueSignature(state),
                    queueSignature);
        }
    }

    private bool IsQueueLocatePendingCurrentLocked(
        QueueLocatePending pending)
    {
        return !_transportPresentationSealed
            && ReferenceEquals(_session, pending.Session)
            && _state is
            {
                IsClosing: false,
                IsClosed: false
            } state
            && StringComparer.Ordinal.Equals(
                QueueSignature(state),
                pending.QueueSignature)
            && StringComparer.Ordinal.Equals(
                QueueLocateQuery.Trim(),
                pending.Query);
    }

    private void ApplyEmptyQueueLocateState(string status)
    {
        lock (_sync)
        {
            _queueLocateSnapshot = null;
            _queueLocateResultVersion++;
            _activeQueueLocateResults.Clear();
        }
        QueueLocateResults.Clear();
        HasQueueLocateResults = false;
        QueueLocateStatusMessage = status;
        OnPropertyChanged(nameof(QueueLocateResultsVisibility));
        SearchQueueLocateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSearchQueueLocate));
        OnPropertyChanged(nameof(CanShowMoreQueueLocate));
        OnPropertyChanged(nameof(QueueLocateShowMoreVisibility));
        ShowMoreQueueLocateCommand.NotifyCanExecuteChanged();
    }

    private bool TryCaptureQueueLocateSource(
        out AudioPlaybackSession session,
        out string queueSignature)
    {
        session = null!;
        queueSignature = string.Empty;
        lock (_sync)
        {
            if (_transportPresentationSealed
                || _session is not { } currentSession
                || _state is not { IsClosing: false, IsClosed: false }
                    state)
            {
                return false;
            }

            session = currentSession;
            queueSignature = QueueSignature(state);
            return true;
        }
    }

    private bool CanQueueLocateSnapshotBeUsed() =>
        _queueLocateSnapshot is { } snapshot
        && IsQueueLocateSnapshotCurrent(snapshot);

    private bool IsQueueLocateSnapshotCurrent(
        QueueLocateSnapshot snapshot)
    {
        lock (_sync)
        {
            return IsQueueLocateSnapshotCurrentLocked(snapshot);
        }
    }

    private bool IsQueueLocateSnapshotCurrentLocked(
        QueueLocateSnapshot snapshot) =>
        !_transportPresentationSealed
        && ReferenceEquals(_session, snapshot.Session)
        && _state is { IsClosing: false, IsClosed: false } state
        && StringComparer.Ordinal.Equals(
            QueueSignature(state),
            snapshot.QueueSignature)
        && StringComparer.Ordinal.Equals(
            QueueLocateQuery.Trim(),
            snapshot.Query);

    private bool TryCaptureQueueLocateSelection(
        AudioQueueLocateResult result,
        out QueueLocateSelectionTicket ticket)
    {
        ticket = null!;
        lock (_sync)
        {
            if (!ProviderAvailable
                || _transportPresentationSealed
                || _session is not { } session
                || _state is not
                {
                    IsClosing: false,
                    IsClosed: false
                } state
                || state.QueueRevision <= 0
                || _queueLocateSnapshot is not { } snapshot
                || !ReferenceEquals(_queueLocateSnapshot, snapshot)
                || !IsQueueLocateSnapshotCurrentLocked(snapshot)
                || !_activeQueueLocateResults.Contains(result)
                || !_currentQueueRows.Contains(result.Row)
                || result.EntryId != result.Row.EntryId)
            {
                return false;
            }

            AudioQueueEntry? entry =
                state.Queue.Entries.FirstOrDefault(candidate =>
                    candidate.EntryId == result.EntryId
                    && candidate.Asset.AssetId
                        == result.Row.AssetId);
            if (entry is null)
            {
                return false;
            }

            ticket = new(
                session,
                snapshot,
                _queueLocateResultVersion,
                result,
                result.Row,
                entry,
                state.QueueRevision);
            return true;
        }
    }

    private bool IsQueueLocateSelectionCurrent(
        QueueLocateSelectionTicket ticket)
    {
        lock (_sync)
        {
            return IsQueueLocateSelectionCurrentLocked(ticket);
        }
    }

    private bool IsQueueLocateSelectionCurrentLocked(
        QueueLocateSelectionTicket ticket) =>
        ProviderAvailable
        && !_transportPresentationSealed
        && ReferenceEquals(_session, ticket.Session)
        && _state is { IsClosing: false, IsClosed: false } state
        && state.QueueRevision == ticket.QueueRevision
        && ReferenceEquals(_queueLocateSnapshot, ticket.Snapshot)
        && _queueLocateResultVersion == ticket.ResultVersion
        && IsQueueLocateSnapshotCurrentLocked(ticket.Snapshot)
        && _activeQueueLocateResults.Contains(ticket.Result)
        && _currentQueueRows.Contains(ticket.Row)
        && ReferenceEquals(ticket.Result.Row, ticket.Row)
        && ticket.Result.EntryId == ticket.Entry.EntryId
        && ticket.Row.EntryId == ticket.Entry.EntryId
        && ticket.Row.AssetId == ticket.Entry.Asset.AssetId
        && state.Queue.Entries.Any(candidate =>
            candidate == ticket.Entry);

    private sealed record QueueLocateSnapshot(
        AudioPlaybackSession Session,
        string QueueSignature,
        string Query,
        IReadOnlyList<AudioQueueLocateResult> Matches,
        int IncompleteCount,
        bool MetadataPending);

    private sealed record QueueLocatePending(
        AudioPlaybackSession Session,
        string QueueSignature,
        string Query);

    private sealed record QueueLocateSelectionTicket(
        AudioPlaybackSession Session,
        QueueLocateSnapshot Snapshot,
        long ResultVersion,
        AudioQueueLocateResult Result,
        AudioQueueRow Row,
        AudioQueueEntry Entry,
        long QueueRevision);
}
