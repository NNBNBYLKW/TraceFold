using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class ActivityPageViewModel
{
    private long _historyJobLookupInputRevision;
    private CancellationTokenSource? _historyLookupInboxNavigation;
    private HistoryLookupCreatedJob? _historyLookupCreatedJob;
    private bool _publishingHistoryLookupCreatedJob;
    private int _historyLookupNewJobOpening;
    private long _historyInboxItemSessionRevision;
    private Guid? _historyInboxItemId;
    private PreprocessingHistoryInboxItemCursor? _historyInboxItemNextCursor;
    private int _historyInboxItemLoadedCount;
    private const int HistoryInboxItemPageSize =
        PreprocessingHistoryLimits.MaximumInboxItemAttempts;

    public ObservableCollection<PreprocessingHistoryRowViewModel>
        HistoryJobLookupRows { get; } = [];

    public ObservableCollection<PreprocessingHistoryRowViewModel>
        HistoryInboxItemAttempts { get; } = [];

    public string HistoryJobLookupLabel { get; private set; } = string.Empty;

    public string HistoryJobLookupPlaceholder { get; private set; } =
        string.Empty;

    public string HistoryJobLookupActionLabel { get; private set; } =
        string.Empty;

    public string HistoryInboxItemLoadMoreLabel =>
        _strings.Get(UiTextKey.ActivityHistoryInboxItemLoadMore);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(LookupProcessingHistoryJobCommand))]
    public partial string HistoryJobLookupIdText { get; set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HistoryJobLookupStatusVisibility))]
    public partial string HistoryJobLookupStatusMessage
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HistoryJobLookupResultsVisibility))]
    public partial bool HasHistoryJobLookupResult { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HistoryInboxItemAttemptStatusVisibility))]
    public partial string HistoryInboxItemAttemptStatusMessage
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HistoryInboxItemAttemptsVisibility))]
    public partial bool HasHistoryInboxItemHistory { get; private set; }

    public string HistoryInboxItemHistoryHeading =>
        _strings.Get(UiTextKey.ActivityHistoryInboxItemHeading);

    public bool HasMoreHistoryInboxItemAttempts =>
        _historyInboxItemNextCursor is not null;

    public bool CanLoadMoreHistoryInboxItemAttempts =>
        _history is not null
        && !IsHistoryBusy
        && Volatile.Read(ref _closing) == 0
        && Volatile.Read(ref _activityPageActive) != 0
        && string.Equals(
            _shell.SelectedPageKey,
            "activity",
            StringComparison.Ordinal)
        && _historyInboxItemId is not null
        && _historyInboxItemNextCursor is not null
        && HistoryInboxItemAttempts.Count != 0;

    public bool CanLookupProcessingHistoryJob =>
        _history is not null
        && !IsHistoryBusy
        && Volatile.Read(ref _closing) == 0
        && Volatile.Read(ref _activityPageActive) != 0
        && string.Equals(
            _shell.SelectedPageKey,
            "activity",
            StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(HistoryJobLookupIdText);

    public Visibility HistoryJobLookupStatusVisibility =>
        string.IsNullOrWhiteSpace(HistoryJobLookupStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility HistoryJobLookupResultsVisibility =>
        HasHistoryJobLookupResult
        && HistoryJobLookupRows.Count != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string HistoryJobLookupNewJobActionLabel =>
        _historyLookupCreatedJob is { } created
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivityHistoryLookupNewRetryJobActionFormat),
                created.NewJobId.ToString("D"))
            : string.Empty;

    public Visibility HistoryJobLookupNewJobVisibility =>
        _historyLookupCreatedJob is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanOpenHistoryLookupNewJob =>
        _history is not null
        && !IsHistoryBusy
        && Volatile.Read(ref _closing) == 0
        && Volatile.Read(ref _activityPageActive) != 0
        && string.Equals(
            _shell.SelectedPageKey,
            "activity",
            StringComparison.Ordinal)
        && Volatile.Read(ref _historyLookupNewJobOpening) == 0
        && _historyLookupCreatedJob is { } created
        && IsHistoryLookupCreatedJobCurrent(created);

    public Visibility HistoryInboxItemAttemptStatusVisibility =>
        string.IsNullOrWhiteSpace(
            HistoryInboxItemAttemptStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility HistoryInboxItemAttemptsVisibility =>
        HasHistoryInboxItemHistory
        && HistoryInboxItemAttempts.Count != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility HistoryInboxItemMoreVisibility =>
        HasHistoryInboxItemHistory
        && HasMoreHistoryInboxItemAttempts
        && HistoryInboxItemAttempts.Count != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void InitializeHistoryJobLookup()
    {
        HistoryJobLookupLabel =
            _strings.Get(UiTextKey.ActivityHistoryJobLookupLabel);
        HistoryJobLookupPlaceholder =
            _strings.Get(UiTextKey.ActivityHistoryJobLookupPlaceholder);
        HistoryJobLookupActionLabel =
            _strings.Get(UiTextKey.ActivityHistoryJobLookupAction);
        HistoryJobLookupStatusMessage = _history is null
            ? _strings.Get(UiTextKey.ActivityHistoryUnavailable)
            : _strings.Get(UiTextKey.ActivityHistoryJobLookupPrompt);
    }

    [RelayCommand(CanExecute = nameof(CanLookupProcessingHistoryJob))]
    private async Task LookupProcessingHistoryJobAsync(
        CancellationToken cancellationToken)
    {
        IPreprocessingHistoryService? history = _history;
        if (history is null)
        {
            return;
        }

        string raw = HistoryJobLookupIdText.Trim();
        if (!Guid.TryParseExact(raw, "D", out Guid jobId)
            || jobId == Guid.Empty)
        {
            ClearHistoryJobLookup();
            HistoryJobLookupStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryJobLookupInvalid);
            return;
        }

        ClearHistoryLookupCreatedJob();
        long inputRevision = Volatile.Read(
            ref _historyJobLookupInputRevision);
        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginHistoryOperation(cancellationToken);
        if (started is null)
        {
            return;
        }
        (long generation, CancellationTokenSource operation) = started.Value;
        bool IsLookupCurrent() =>
            IsHistoryCurrent(generation)
            && inputRevision == Volatile.Read(
                ref _historyJobLookupInputRevision);
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (IsLookupCurrent())
                {
                    ClearHistoryJobLookup();
                    HistoryJobLookupStatusMessage = _strings.Get(
                        UiTextKey.ActivityHistoryUnavailableBeforeReady);
                }
                return;
            }

            HistoryJobLookupStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryJobLookupLoading);
            PreprocessingHistoryRow? row =
                await history.FindByJobIdAsync(jobId, operation.Token);
            if (!IsLookupCurrent()
                || operation.IsCancellationRequested)
            {
                return;
            }
            if (row is null)
            {
                ClearHistoryJobLookup();
                HistoryJobLookupStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryJobLookupNotFound);
                return;
            }

            HistoryJobLookupRows.Clear();
            HistoryJobLookupRows.Add(ProjectHistoryRow(row));
            HasHistoryJobLookupResult = true;
            HistoryJobLookupStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryJobLookupFound);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsLookupCurrent())
            {
                ClearHistoryJobLookup();
                HistoryJobLookupStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryJobLookupFailed);
            }
        }
        finally
        {
            CompleteHistoryOperation(generation, operation);
        }
    }

    partial void OnHistoryJobLookupIdTextChanged(string value)
    {
        _ = value;
        Interlocked.Increment(ref _historyJobLookupInputRevision);
        if (_publishingHistoryLookupCreatedJob)
        {
            ClearHistoryLookupCreatedJob();
            return;
        }
        ClearHistoryJobLookup();
        HistoryJobLookupStatusMessage = _history is null
            ? _strings.Get(UiTextKey.ActivityHistoryUnavailable)
            : _strings.Get(UiTextKey.ActivityHistoryJobLookupPrompt);
    }

    [RelayCommand(
        CanExecute = nameof(CanOpenHistoryLookupNewJob))]
    private async Task OpenHistoryLookupNewJobAsync(
        CancellationToken cancellationToken)
    {
        IPreprocessingHistoryService? history = _history;
        if (history is null
            || !CanOpenHistoryLookupNewJob
            || _historyLookupCreatedJob is not { } created
            || HistoryJobLookupRows.Count != 1)
        {
            return;
        }
        if (Interlocked.CompareExchange(
                ref _historyLookupNewJobOpening,
                1,
                0) != 0)
        {
            return;
        }

        PreprocessingHistoryRowViewModel sourceRow =
            HistoryJobLookupRows[0];
        long inputRevision = Volatile.Read(
            ref _historyJobLookupInputRevision);
        (long Generation, CancellationTokenSource Operation)? started;
        try
        {
            started = TryBeginHistoryLookupRowOperation(
                sourceRow,
                cancellationToken);
        }
        catch
        {
            Volatile.Write(ref _historyLookupNewJobOpening, 0);
            NotifyHistoryCommands();
            throw;
        }
        if (started is null)
        {
            Volatile.Write(ref _historyLookupNewJobOpening, 0);
            NotifyHistoryCommands();
            return;
        }
        (long generation, CancellationTokenSource operation) = started.Value;
        bool IsRequestCurrent() =>
            IsHistoryCurrent(generation)
            && inputRevision == Volatile.Read(
                ref _historyJobLookupInputRevision)
            && ReferenceEquals(_historyLookupCreatedJob, created)
            && IsHistoryLookupCreatedJobCurrent(created)
            && HistoryJobLookupRows.Count == 1
            && ReferenceEquals(HistoryJobLookupRows[0], sourceRow);
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (IsRequestCurrent())
                {
                    HistoryJobLookupStatusMessage = _strings.Get(
                        UiTextKey.ActivityHistoryUnavailableBeforeReady);
                }
                return;
            }

            HistoryJobLookupStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryJobLookupLoading);
            PreprocessingHistoryRow? row =
                await history.FindByJobIdAsync(
                    created.NewJobId,
                    operation.Token);
            if (!IsRequestCurrent()
                || operation.IsCancellationRequested)
            {
                return;
            }
            if (row is null)
            {
                ClearHistoryLookupCreatedJob();
                HistoryJobLookupStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryJobLookupNotFound);
                return;
            }
            if (row.JobId != created.NewJobId
                || row.InboxItemId != created.InboxItemId
                || row.Attempt != created.ExpectedAttempt)
            {
                ClearHistoryLookupCreatedJob();
                HistoryJobLookupStatusMessage = _strings.Get(
                    UiTextKey
                        .ActivityHistoryLookupNewRetryJobUnavailable);
                return;
            }

            _publishingHistoryLookupCreatedJob = true;
            try
            {
                HistoryJobLookupIdText =
                    created.NewJobId.ToString("D");
            }
            finally
            {
                _publishingHistoryLookupCreatedJob = false;
            }
            HistoryJobLookupRows.Clear();
            HistoryJobLookupRows.Add(ProjectHistoryRow(row));
            HasHistoryJobLookupResult = true;
            ClearHistoryInboxItemAttempts();
            ClearHistoryLookupCreatedJob();
            HistoryJobLookupStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryJobLookupFound);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsRequestCurrent())
            {
                HistoryJobLookupStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryJobLookupFailed);
            }
        }
        finally
        {
            try
            {
                CompleteHistoryOperation(generation, operation);
            }
            finally
            {
                Interlocked.Exchange(
                    ref _historyLookupNewJobOpening,
                    0);
                NotifyHistoryCommands();
            }
        }
    }

    public async Task ViewHistoryLookupInboxAttemptsAsync(
        PreprocessingHistoryRowViewModel? row,
        CancellationToken cancellationToken)
    {
        IPreprocessingHistoryService? history = _history;
        if (history is null
            || row?.CanViewInboxHistory != true
            || !IsHistoryLookupRowCurrent(row))
        {
            return;
        }

        Guid inboxItemId = row.Source.InboxItemId!.Value;
        long inputRevision = Volatile.Read(
            ref _historyJobLookupInputRevision);
        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginHistoryLookupRowOperation(
                row,
                cancellationToken);
        if (started is null)
        {
            return;
        }
        (long generation, CancellationTokenSource operation) = started.Value;
        long sessionRevision = Interlocked.Increment(
            ref _historyInboxItemSessionRevision);
        bool IsRequestCurrent() =>
            IsHistoryCurrent(generation)
            && inputRevision == Volatile.Read(
                ref _historyJobLookupInputRevision)
            && sessionRevision == Volatile.Read(
                ref _historyInboxItemSessionRevision)
            && IsHistoryLookupRowCurrent(row);
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (IsRequestCurrent())
                {
                    ClearHistoryInboxItemAttempts();
                    HistoryInboxItemAttemptStatusMessage = _strings.Get(
                        UiTextKey.ActivityHistoryUnavailableBeforeReady);
                }
                return;
            }

            HistoryInboxItemAttemptStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryInboxItemLoading);
            PreprocessingHistoryInboxItemPage result =
                await history.ReadInboxItemPageAsync(
                    new PreprocessingHistoryInboxItemPageRequest(
                        inboxItemId,
                        HistoryInboxItemPageSize),
                    operation.Token);
            if (!IsRequestCurrent()
                || operation.IsCancellationRequested)
            {
                return;
            }
            if (result.Rows.Count == 0)
            {
                ClearHistoryInboxItemAttempts();
                HistoryInboxItemAttemptStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryInboxItemEmpty);
                return;
            }

            ApplyHistoryInboxItemPage(result, inboxItemId);
            HistoryInboxItemAttemptStatusMessage =
                InitialHistoryInboxItemAttemptStatus(result);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsRequestCurrent())
            {
                HistoryInboxItemAttemptStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryInboxItemFailed);
            }
        }
        finally
        {
            CompleteHistoryOperation(generation, operation);
        }
    }

    [RelayCommand(
        CanExecute = nameof(CanLoadMoreHistoryInboxItemAttempts))]
    private async Task LoadMoreHistoryInboxItemAttemptsAsync(
        CancellationToken cancellationToken)
    {
        IPreprocessingHistoryService? history = _history;
        if (history is null
            || _historyInboxItemId is not Guid inboxItemId
            || _historyInboxItemNextCursor is not
                PreprocessingHistoryInboxItemCursor cursor
            || HistoryJobLookupRows.Count != 1)
        {
            return;
        }

        PreprocessingHistoryRowViewModel sourceRow =
            HistoryJobLookupRows[0];
        long inputRevision = Volatile.Read(
            ref _historyJobLookupInputRevision);
        long sessionRevision = Volatile.Read(
            ref _historyInboxItemSessionRevision);
        int loadedCount = _historyInboxItemLoadedCount;
        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginHistoryLookupRowOperation(
                sourceRow,
                cancellationToken);
        if (started is null)
        {
            return;
        }
        (long generation, CancellationTokenSource operation) = started.Value;
        bool IsRequestCurrent() =>
            IsHistoryCurrent(generation)
            && inputRevision == Volatile.Read(
                ref _historyJobLookupInputRevision)
            && sessionRevision == Volatile.Read(
                ref _historyInboxItemSessionRevision)
            && IsHistoryLookupRowCurrent(sourceRow)
            && _historyInboxItemId == inboxItemId
            && Equals(_historyInboxItemNextCursor, cursor)
            && _historyInboxItemLoadedCount == loadedCount;
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (IsRequestCurrent())
                {
                    HistoryInboxItemAttemptStatusMessage = _strings.Get(
                        UiTextKey.ActivityHistoryUnavailableBeforeReady);
                }
                return;
            }

            HistoryInboxItemAttemptStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryInboxItemLoadingMore);
            PreprocessingHistoryInboxItemPage result =
                await history.ReadInboxItemPageAsync(
                    new PreprocessingHistoryInboxItemPageRequest(
                        inboxItemId,
                        HistoryInboxItemPageSize,
                        cursor),
                    operation.Token);
            if (!IsRequestCurrent()
                || operation.IsCancellationRequested)
            {
                return;
            }
            if (result.Rows.Count == 0)
            {
                _historyInboxItemNextCursor = null;
                NotifyHistoryInboxItemPagingChanged();
                HistoryInboxItemAttemptStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryInboxItemNoOlder);
                return;
            }

            ApplyOlderHistoryInboxItemAttempts(result, cursor);
            HistoryInboxItemAttemptStatusMessage = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    result.HasMore
                        ? UiTextKey
                            .ActivityHistoryInboxItemLoadedMoreLimitedFormat
                        : UiTextKey.ActivityHistoryInboxItemLoadedMoreFormat),
                _historyInboxItemLoadedCount);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsRequestCurrent())
            {
                HistoryInboxItemAttemptStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryInboxItemLoadMoreFailed);
            }
        }
        finally
        {
            CompleteHistoryOperation(generation, operation);
        }
    }

    private void ApplyHistoryInboxItemPage(
        PreprocessingHistoryInboxItemPage page,
        Guid inboxItemId)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.HasMore
            && page.NextCursor is null
            && !page.Issues.Any(issue => string.Equals(
                issue.Code,
                PreprocessingHistoryIssueCode
                    .InboxContinuationUnavailable,
                StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "A continued Inbox-item page must provide a cursor.");
        }

        HistoryInboxItemAttempts.Clear();
        var displayedIds = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (PreprocessingHistoryRow attempt in page.Rows)
        {
            if (displayedIds.Add(attempt.StoredJobId))
            {
                HistoryInboxItemAttempts.Add(
                    ProjectHistoryRow(attempt));
            }
        }

        _historyInboxItemId = inboxItemId;
        _historyInboxItemNextCursor =
            page.HasMore ? page.NextCursor : null;
        _historyInboxItemLoadedCount =
            HistoryInboxItemAttempts.Count;
        HasHistoryInboxItemHistory =
            HistoryInboxItemAttempts.Count != 0;
        NotifyHistoryInboxItemPagingChanged();
    }

    private string InitialHistoryInboxItemAttemptStatus(
        PreprocessingHistoryInboxItemPage page)
    {
        if (page.HasMore && page.NextCursor is null)
        {
            return _strings.Get(
                UiTextKey
                    .ActivityHistoryInboxItemContinuationUnavailable);
        }
        return string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                page.HasMore
                    ? UiTextKey.ActivityHistoryInboxItemLimitedFormat
                    : UiTextKey.ActivityHistoryInboxItemFoundFormat),
            page.Rows.Count);
    }

    private void ApplyOlderHistoryInboxItemAttempts(
        PreprocessingHistoryInboxItemPage page,
        PreprocessingHistoryInboxItemCursor requestedCursor)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(requestedCursor);
        if (page.HasMore
            && (page.NextCursor is null
                || page.NextCursor == requestedCursor))
        {
            throw new InvalidOperationException(
                "The next Inbox-item history cursor did not advance.");
        }

        var displayedIds = new HashSet<string>(
            HistoryInboxItemAttempts.Select(row =>
                row.Source.StoredJobId),
            StringComparer.OrdinalIgnoreCase);
        foreach (PreprocessingHistoryRow attempt in page.Rows)
        {
            if (displayedIds.Add(attempt.StoredJobId))
            {
                HistoryInboxItemAttempts.Add(
                    ProjectHistoryRow(attempt));
            }
        }

        _historyInboxItemNextCursor =
            page.HasMore ? page.NextCursor : null;
        _historyInboxItemLoadedCount =
            HistoryInboxItemAttempts.Count;
        HasHistoryInboxItemHistory =
            HistoryInboxItemAttempts.Count != 0;
        NotifyHistoryInboxItemPagingChanged();
    }

    private void NotifyHistoryInboxItemPagingChanged()
    {
        OnPropertyChanged(nameof(HasMoreHistoryInboxItemAttempts));
        OnPropertyChanged(nameof(HistoryInboxItemAttemptsVisibility));
        OnPropertyChanged(nameof(HistoryInboxItemMoreVisibility));
        LoadMoreHistoryInboxItemAttemptsCommand
            .NotifyCanExecuteChanged();
    }

    private void ClearHistoryJobLookup()
    {
        CancelHistoryLookupInboxNavigation();
        ClearHistoryLookupCreatedJob();
        HistoryJobLookupRows.Clear();
        HasHistoryJobLookupResult = false;
        ClearHistoryInboxItemAttempts();
        OnPropertyChanged(nameof(HistoryJobLookupResultsVisibility));
    }

    private bool IsHistoryLookupCreatedJobCurrent(
        HistoryLookupCreatedJob created) =>
        created.InputRevision == Volatile.Read(
            ref _historyJobLookupInputRevision)
        && HistoryJobLookupRows.Count == 1
        && HistoryJobLookupRows[0].Source.JobId
            == created.SourceJobId
        && HistoryJobLookupRows[0].Source.InboxItemId
            == created.InboxItemId
        && HistoryJobLookupRows[0].Source.Attempt
            == created.SourceAttempt;

    private void SetHistoryLookupCreatedJob(
        PreprocessingHistoryRowViewModel source,
        Guid newJobId,
        long inputRevision)
    {
        if (source.Source.JobId is not Guid sourceJobId
            || source.Source.InboxItemId is not Guid inboxItemId
            || source.Source.Attempt == int.MaxValue
            || newJobId == Guid.Empty
            || newJobId == sourceJobId)
        {
            ClearHistoryLookupCreatedJob();
            return;
        }
        _historyLookupCreatedJob = new(
            sourceJobId,
            inboxItemId,
            source.Source.Attempt,
            source.Source.Attempt + 1,
            newJobId,
            inputRevision);
        OnPropertyChanged(
            nameof(HistoryJobLookupNewJobActionLabel));
        OnPropertyChanged(
            nameof(HistoryJobLookupNewJobVisibility));
        OpenHistoryLookupNewJobCommand.NotifyCanExecuteChanged();
    }

    private void ClearHistoryLookupCreatedJob()
    {
        if (_historyLookupCreatedJob is null)
        {
            return;
        }
        _historyLookupCreatedJob = null;
        OnPropertyChanged(
            nameof(HistoryJobLookupNewJobActionLabel));
        OnPropertyChanged(
            nameof(HistoryJobLookupNewJobVisibility));
        OpenHistoryLookupNewJobCommand.NotifyCanExecuteChanged();
    }

    private void ClearHistoryInboxItemAttempts()
    {
        Interlocked.Increment(ref _historyInboxItemSessionRevision);
        HistoryInboxItemAttempts.Clear();
        _historyInboxItemId = null;
        _historyInboxItemNextCursor = null;
        _historyInboxItemLoadedCount = 0;
        HasHistoryInboxItemHistory = false;
        HistoryInboxItemAttemptStatusMessage = string.Empty;
        NotifyHistoryInboxItemPagingChanged();
    }

    private void TrackHistoryLookupInboxNavigation(
        CancellationTokenSource navigationIntent)
    {
        lock (_operationSync)
            _historyLookupInboxNavigation = navigationIntent;
    }

    private void UntrackHistoryLookupInboxNavigation(
        CancellationTokenSource navigationIntent)
    {
        lock (_operationSync)
        {
            if (ReferenceEquals(
                _historyLookupInboxNavigation,
                navigationIntent))
            {
                _historyLookupInboxNavigation = null;
            }
        }
    }

    private void CancelHistoryLookupInboxNavigation()
    {
        CancellationTokenSource? navigationIntent;
        lock (_operationSync)
        {
            navigationIntent = _historyLookupInboxNavigation;
            _historyLookupInboxNavigation = null;
        }
        if (navigationIntent is not null)
            CancelActivityNavigationIntent(navigationIntent);
    }

    private void ResetHistoryJobLookupForContextChange()
    {
        ClearHistoryJobLookup();
        HistoryJobLookupStatusMessage = _history is null
            ? _strings.Get(UiTextKey.ActivityHistoryUnavailable)
            : _strings.Get(UiTextKey.ActivityHistoryJobLookupPrompt);
    }

    private sealed record HistoryLookupCreatedJob(
        Guid SourceJobId,
        Guid InboxItemId,
        int SourceAttempt,
        int ExpectedAttempt,
        Guid NewJobId,
        long InputRevision);
}
