using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Pages;

public sealed record ActivityRowViewModel(
    CurrentActivityRow Source,
    string Title,
    string TaskText,
    string InboxText,
    string ActivityStateText,
    string ProgressText,
    string? ErrorCode,
    string? ObservationText,
    string OpenLabel,
    string AccessibleName)
{
    public bool CanOpen => Source.InboxId != Guid.Empty;

    public Visibility ErrorVisibility =>
        string.IsNullOrWhiteSpace(ErrorCode)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility ObservationVisibility =>
        string.IsNullOrWhiteSpace(ObservationText)
            ? Visibility.Collapsed
            : Visibility.Visible;
}

public sealed record PreprocessingHistoryRowViewModel(
    PreprocessingHistoryRow Source,
    string JobText,
    string InboxText,
    string AttemptText,
    string ActivityStateText,
    string TimingText,
    string StepText,
    string ProgressText,
    string? ErrorCode,
    string? StoredOutputText,
    string? StoredOutputMarker,
    string? IssueText,
    string AccessibleName,
    string OpenInboxLabel,
    string OpenInboxAccessibleName,
    string OpenOutputLabel,
    string OpenOutputAccessibleName,
    string RetryLabel,
    string RetryAccessibleName,
    string ViewInboxHistoryLabel,
    string ViewInboxHistoryAccessibleName)
{
    public bool CanOpenInbox =>
        Source.InboxItemId is Guid inboxItemId
        && inboxItemId != Guid.Empty;

    public bool CanOpenOutput =>
        Source.JobId is Guid jobId
        && jobId != Guid.Empty
        && CanOpenInbox
        && Source.State == PreprocessingHistoryState.Succeeded
        && Source.Output is { IsValid: true }
        && !Source.IssueCodes.Contains(
            PreprocessingHistoryIssueCode.InvalidOutput,
            StringComparer.Ordinal);

    public bool CanRetry =>
        Source.RetryEligible
        && Source.JobId is Guid jobId
        && jobId != Guid.Empty
        && Source.InboxItemId is Guid inboxItemId
        && inboxItemId != Guid.Empty
        && Source.State is (
            PreprocessingHistoryState.Failed
            or PreprocessingHistoryState.Interrupted)
        && Source.IsRetryable == true
        && Source.IssueCodes.Count == 0;

    public bool CanViewInboxHistory =>
        Source.InboxItemId is Guid inboxItemId
        && inboxItemId != Guid.Empty;

    public Visibility OpenInboxVisibility =>
        CanOpenInbox ? Visibility.Visible : Visibility.Collapsed;

    public Visibility OpenOutputVisibility =>
        CanOpenOutput ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RetryVisibility =>
        CanRetry ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ViewInboxHistoryVisibility =>
        CanViewInboxHistory ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ErrorVisibility =>
        string.IsNullOrWhiteSpace(ErrorCode)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility OutputVisibility =>
        string.IsNullOrWhiteSpace(StoredOutputText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility OutputMarkerVisibility =>
        string.IsNullOrWhiteSpace(StoredOutputMarker)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility IssueVisibility =>
        string.IsNullOrWhiteSpace(IssueText)
            ? Visibility.Collapsed
            : Visibility.Visible;
}

public static class ActivityPageCloseCode
{
    public const string Confirmed = "activity_page.close_confirmed";
    public const string CallerCancelled =
        "activity_page.close_caller_cancelled";
    public const string ActiveOperations =
        "activity_page.close_active_operations";
    public const string CancellationCallbackFailed =
        "activity_page.close_cancellation_callback_failed";
    public const string HistoryCloseFailed =
        "activity_page.close_history_failed";
}

public sealed record ActivityPageCloseObservation(
    bool Confirmed,
    string Code,
    IReadOnlyList<string> UnconfirmedResources,
    string? FirstFailureCode = null);

/// <summary>
/// Additive async close shape for the existing Activity page. The legacy
/// IActivityPageShutdown.BeginClosing method remains source compatible.
/// </summary>
public interface IActivityPageAsyncShutdown
{
    Task<ActivityPageCloseObservation> CloseForShutdownAsync(
        CancellationToken cancellationToken);
}

public sealed partial class ActivityPageViewModel
    : ObservableObject, IActivityPageShutdown, IActivityPageAsyncShutdown
{
    private const string HistoryDuplicatePageCode =
        "activity.history.duplicate_page";
    private const string HistoryInvalidPageOrderCode =
        "activity.history.invalid_page_order";

    private readonly ICurrentActivityService _activity;
    private readonly IPreprocessingHistoryService? _history;
    private readonly IPreprocessingHistoryOutputOpener? _outputOpener;
    private readonly IProcessingHistoryRetryCommand? _processingRetry;
    private readonly IUiWriteGate? _uiWrites;
    private readonly ISearchNavigationAdapter _navigation;
    private readonly IUiStringProvider _strings;
    private readonly ShellViewModel _shell;
    private readonly object _operationSync = new();
    private readonly Dictionary<long, TaskCompletionSource>
        _activityCompletions = [];
    private readonly Dictionary<long, TaskCompletionSource>
        _historyCompletions = [];
    private CancellationTokenSource? _activeOperation;
    private CancellationTokenSource? _historyOperation;
    private CancellationTokenSource? _activityNavigationIntent;
    private long _operationGeneration;
    private long _historyGeneration;
    private PreprocessingHistoryCursor? _historyNextCursor;
    private PreprocessingHistoryState? _historyStateFilter;
    private Exception? _closingFailure;
    private Exception? _firstCancellationCallbackFailure;
    private int _activityPageActive;
    private int _closing;

    public ActivityPageViewModel(
        ICurrentActivityService activity,
        ISearchNavigationAdapter navigation,
        IUiStringProvider strings,
        ShellViewModel shell,
        IPreprocessingHistoryService? history = null,
        IPreprocessingHistoryOutputOpener? outputOpener = null,
        IProcessingHistoryRetryCommand? processingRetry = null,
        IUiWriteGate? uiWrites = null,
        IRecentSoftwareImportService? softwareImports = null,
        ISoftwareImportNavigationAdapter?
            softwareImportNavigation = null)
    {
        _activity = activity
            ?? throw new ArgumentNullException(nameof(activity));
        _history = history;
        _outputOpener = outputOpener;
        _processingRetry = processingRetry;
        _uiWrites = uiWrites;
        _softwareImports = softwareImports;
        _softwareImportLookup =
            softwareImports as IRecentSoftwareImportLookupService;
        _softwareImportNavigation = softwareImportNavigation;
        _navigation = navigation
            ?? throw new ArgumentNullException(nameof(navigation));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        Heading = strings.Get(UiTextKey.ActivityHeading);
        Description = strings.Get(UiTextKey.ActivityDescription);
        RefreshLabel = strings.Get(UiTextKey.ActivityRefresh);
        EmptyRowsText = strings.Get(UiTextKey.ActivityRowsEmpty);
        StatusMessage = strings.Get(UiTextKey.ActivityPrompt);
        HistoryHeading = strings.Get(UiTextKey.ActivityHistoryHeading);
        HistoryDescription =
            strings.Get(UiTextKey.ActivityHistoryDescription);
        HistoryRefreshLabel =
            strings.Get(UiTextKey.ActivityHistoryRefresh);
        HistoryLoadMoreLabel =
            strings.Get(UiTextKey.ActivityHistoryLoadMore);
        HistoryEmptyText =
            strings.Get(UiTextKey.ActivityHistoryRowsEmpty);
        HistoryStatusMessage =
            strings.Get(UiTextKey.ActivityHistoryPrompt);
        SoftwareImportsHeading =
            strings.Get(UiTextKey.ActivitySoftwareImportsHeading);
        SoftwareImportsDescription =
            strings.Get(UiTextKey.ActivitySoftwareImportsDescription);
        SoftwareImportsRefreshLabel =
            strings.Get(UiTextKey.ActivitySoftwareImportsRefresh);
        SoftwareImportsLoadMoreLabel =
            strings.Get(UiTextKey.ActivitySoftwareImportsLoadMore);
        SoftwareImportsEmptyText =
            strings.Get(UiTextKey.ActivitySoftwareImportsRowsEmpty);
        SoftwareImportLookupLabel =
            strings.Get(UiTextKey.ActivitySoftwareImportLookupLabel);
        SoftwareImportLookupPlaceholder =
            strings.Get(
                UiTextKey.ActivitySoftwareImportLookupPlaceholder);
        SoftwareImportLookupActionLabel =
            strings.Get(UiTextKey.ActivitySoftwareImportLookupAction);
        InitializeSoftwareImports();
        InitializeHistoryJobLookup();
    }

    public ObservableCollection<ActivityRowViewModel> Rows { get; } = [];

    public ObservableCollection<PreprocessingHistoryRowViewModel>
        HistoryRows { get; } = [];

    public PreprocessingHistoryState? HistoryStateFilter =>
        _historyStateFilter;

    public string Heading { get; }

    public string Description { get; }

    public string RefreshLabel { get; }

    public string EmptyRowsText { get; }

    public string HistoryHeading { get; }

    public string HistoryDescription { get; }

    public string HistoryRefreshLabel { get; }

    public string HistoryLoadMoreLabel { get; }

    public string HistoryEmptyText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusVisibility))]
    public partial string StatusMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryVisibility))]
    public partial string SummaryText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverageVisibility))]
    public partial string CoverageText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IssuesVisibility))]
    public partial string IssuesText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultsVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyRowsVisibility))]
    public partial bool HasSnapshot { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryStatusVisibility))]
    public partial string HistoryStatusMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryCoverageVisibility))]
    public partial string HistoryCoverageText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryIssuesVisibility))]
    public partial string HistoryIssuesText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryResultsVisibility))]
    [NotifyPropertyChangedFor(nameof(HistoryEmptyVisibility))]
    public partial bool HasHistorySnapshot { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryLoadMoreVisibility))]
    public partial bool HasMoreHistory { get; private set; }

    [ObservableProperty]
    public partial bool IsHistoryBusy { get; private set; }

    public bool CanRefresh =>
        !IsBusy && Volatile.Read(ref _closing) == 0;

    public bool CanRefreshHistory =>
        _history is not null
        && !IsHistoryBusy
        && Volatile.Read(ref _closing) == 0;

    public bool CanLoadMoreHistory =>
        CanRefreshHistory && HasHistorySnapshot && HasMoreHistory;

    public Visibility StatusVisibility =>
        string.IsNullOrWhiteSpace(StatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility ResultsVisibility =>
        HasSnapshot ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SummaryVisibility =>
        HasSnapshot && !string.IsNullOrWhiteSpace(SummaryText)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility CoverageVisibility =>
        HasSnapshot && !string.IsNullOrWhiteSpace(CoverageText)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility IssuesVisibility =>
        HasSnapshot && !string.IsNullOrWhiteSpace(IssuesText)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility EmptyRowsVisibility =>
        HasSnapshot && Rows.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility HistoryStatusVisibility =>
        string.IsNullOrWhiteSpace(HistoryStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility HistoryResultsVisibility =>
        HasHistorySnapshot && HistoryRows.Count != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility HistoryCoverageVisibility =>
        HasHistorySnapshot
        && !string.IsNullOrWhiteSpace(HistoryCoverageText)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility HistoryIssuesVisibility =>
        HasHistorySnapshot
        && !string.IsNullOrWhiteSpace(HistoryIssuesText)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility HistoryEmptyVisibility =>
        HasHistorySnapshot && HistoryRows.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility HistoryLoadMoreVisibility =>
        HasHistorySnapshot && HasMoreHistory
            ? Visibility.Visible
            : Visibility.Collapsed;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginOperation(cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (!IsCurrent(generation))
                    return;
                ClearSnapshot();
                StatusMessage = _strings.Get(
                    UiTextKey.ActivityUnavailableBeforeReady);
                return;
            }

            StatusMessage = _strings.Get(UiTextKey.ActivityLoading);
            CurrentActivitySnapshot snapshot =
                await _activity.RefreshAsync(operation.Token);
            if (!IsCurrent(generation) || operation.IsCancellationRequested)
                return;
            ApplySnapshot(snapshot);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!IsCurrent(generation))
                return;
            ClearSnapshot();
            StatusMessage = _strings.Get(UiTextKey.ActivityFailed);
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshHistory))]
    private async Task RefreshHistoryAsync(
        CancellationToken cancellationToken)
    {
        IPreprocessingHistoryService? history = _history;
        if (history is null)
            return;
        ResetHistoryJobLookupForContextChange();

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginHistoryOperation(cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (!IsHistoryCurrent(generation))
                    return;
                ClearHistory();
                HistoryStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryUnavailableBeforeReady);
                return;
            }

            HistoryStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryLoading);
            PreprocessingHistoryPage page = await history.ReadPageAsync(
                new PreprocessingHistoryPageRequest(
                    StateFilter: _historyStateFilter),
                operation.Token);
            if (!IsHistoryCurrent(generation)
                || operation.IsCancellationRequested)
            {
                return;
            }
            ApplyHistoryPage(page, replace: true);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!IsHistoryCurrent(generation))
                return;
            ClearHistory();
            HistoryStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryFailed);
        }
        finally
        {
            CompleteHistoryOperation(generation, operation);
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadMoreHistory))]
    private async Task LoadMoreHistoryAsync(
        CancellationToken cancellationToken)
    {
        IPreprocessingHistoryService? history = _history;
        if (history is null || _historyNextCursor is null)
            return;

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginHistoryOperation(cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        PreprocessingHistoryCursor cursor = _historyNextCursor;
        try
        {
            HistoryStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryLoadingMore);
            PreprocessingHistoryPage page = await history.ReadPageAsync(
                new PreprocessingHistoryPageRequest(
                    Cursor: cursor,
                    StateFilter: _historyStateFilter),
                operation.Token);
            if (!IsHistoryCurrent(generation)
                || operation.IsCancellationRequested)
            {
                return;
            }
            ApplyHistoryPage(
                page,
                replace: false,
                requestedCursor: cursor);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsHistoryCurrent(generation))
            {
                HistoryStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryFailed);
            }
        }
        finally
        {
            CompleteHistoryOperation(generation, operation);
        }
    }

    public async Task ChangeHistoryStateFilterAsync(
        PreprocessingHistoryState? stateFilter,
        CancellationToken cancellationToken)
    {
        if (stateFilter is { } state && !Enum.IsDefined(state)
            || _historyStateFilter == stateFilter)
        {
            return;
        }
        IPreprocessingHistoryService? history = _history;
        if (history is null)
        {
            return;
        }

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginHistoryOperation(cancellationToken);
        if (started is null)
        {
            return;
        }
        (long generation, CancellationTokenSource operation) = started.Value;
        _historyStateFilter = stateFilter;
        ClearHistory();
        ResetHistoryJobLookupForContextChange();
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (IsHistoryCurrent(generation))
                {
                    HistoryStatusMessage = _strings.Get(
                        UiTextKey.ActivityHistoryUnavailableBeforeReady);
                }
                return;
            }

            HistoryStatusMessage = _strings.Get(
                UiTextKey.ActivityHistoryLoading);
            PreprocessingHistoryPage page = await history.ReadPageAsync(
                new PreprocessingHistoryPageRequest(
                    StateFilter: stateFilter),
                operation.Token);
            if (!IsHistoryCurrent(generation)
                || operation.IsCancellationRequested)
            {
                return;
            }
            ApplyHistoryPage(page, replace: true);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsHistoryCurrent(generation))
            {
                HistoryStatusMessage = _strings.Get(
                    UiTextKey.ActivityHistoryFailed);
            }
        }
        finally
        {
            CompleteHistoryOperation(generation, operation);
        }
    }

    public async Task OpenInboxAsync(
        ActivityRowViewModel? row,
        CancellationToken cancellationToken)
    {
        if (row?.CanOpen != true)
            return;

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginOperation(cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        CancellationTokenSource navigationIntent =
            BeginActivityNavigationIntent(operation.Token);
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (IsCurrent(generation))
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.ActivityUnavailableBeforeReady);
                }
                return;
            }
            if (!IsActivityNavigationIntentCurrent(navigationIntent))
                return;

            SearchNavigationResult result =
                await _navigation.OpenInboxItemAsync(
                    row.Source.InboxId,
                    navigationIntent.Token);
            if (!IsCurrent(generation)
                || !IsActivityNavigationIntentCurrent(
                    navigationIntent))
                return;
            ReportNavigationResult(result);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested
                || navigationIntent.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsCurrent(generation)
                && IsActivityNavigationIntentCurrent(
                    navigationIntent))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.ActivityNavigationFailed);
            }
        }
        finally
        {
            CompleteActivityNavigationIntent(navigationIntent);
            CompleteOperation(generation, operation);
        }
    }

    public async Task OpenHistoryInboxAsync(
        PreprocessingHistoryRowViewModel? row,
        CancellationToken cancellationToken) =>
        await OpenHistoryInboxCoreAsync(
            row,
            lookupRow: false,
            cancellationToken);

    public async Task OpenHistoryLookupInboxAsync(
        PreprocessingHistoryRowViewModel? row,
        CancellationToken cancellationToken) =>
        await OpenHistoryInboxCoreAsync(
            row,
            lookupRow: true,
            cancellationToken);

    private async Task OpenHistoryInboxCoreAsync(
        PreprocessingHistoryRowViewModel? row,
        bool lookupRow,
        CancellationToken cancellationToken)
    {
        if (row?.CanOpenInbox != true)
            return;

        Guid inboxItemId = row.Source.InboxItemId!.Value;
        (long Generation, CancellationTokenSource Operation)? started =
            lookupRow
                ? TryBeginHistoryLookupRowOperation(
                    row,
                    cancellationToken)
                : TryBeginHistoryRowOperation(
                    row,
                    cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        CancellationTokenSource navigationIntent =
            BeginActivityNavigationIntent(operation.Token);
        if (lookupRow)
            TrackHistoryLookupInboxNavigation(navigationIntent);
        PropertyChangedEventHandler startupStateChanged = (_, args) =>
        {
            if ((args.PropertyName is null
                    || string.Equals(
                        args.PropertyName,
                        nameof(ShellViewModel.StartupState),
                        StringComparison.Ordinal))
                && _shell.StartupState
                    != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                CancelActivityNavigationIntent(navigationIntent);
            }
        };
        bool subscribedToStartupState = false;
        try
        {
            _shell.PropertyChanged += startupStateChanged;
            subscribedToStartupState = true;
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                CancelActivityNavigationIntent(navigationIntent);
                if (IsHistoryCurrent(generation))
                {
                    HistoryStatusMessage = _strings.Get(
                        UiTextKey.ActivityHistoryUnavailableBeforeReady);
                }
                return;
            }
            if (lookupRow
                ? !IsHistoryLookupRowCurrent(row)
                : !IsHistoryRowCurrent(row))
            {
                if (IsHistoryCurrent(generation))
                {
                    HistoryStatusMessage = _strings.Get(
                        UiTextKey.ActivityNavigationMissing);
                }
                return;
            }
            if (!IsActivityNavigationIntentCurrent(navigationIntent))
                return;

            SearchNavigationResult result =
                await _navigation.OpenInboxItemAsync(
                    inboxItemId,
                    navigationIntent.Token);
            if (!IsHistoryCurrent(generation)
                || !IsActivityNavigationIntentCurrent(
                    navigationIntent)
                || (lookupRow
                    ? !IsHistoryLookupRowCurrent(row)
                    : !IsHistoryRowCurrent(row)))
                return;
            ReportHistoryNavigationResult(result);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested
                || navigationIntent.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsHistoryCurrent(generation)
                && IsActivityNavigationIntentCurrent(
                    navigationIntent))
            {
                HistoryStatusMessage = _strings.Get(
                    UiTextKey.ActivityNavigationFailed);
            }
        }
        finally
        {
            if (subscribedToStartupState)
            {
                _shell.PropertyChanged -= startupStateChanged;
            }
            if (lookupRow)
                UntrackHistoryLookupInboxNavigation(navigationIntent);
            CompleteActivityNavigationIntent(navigationIntent);
            CompleteHistoryOperation(generation, operation);
        }
    }

    public Task RetryHistoryAsync(
        PreprocessingHistoryRowViewModel? row,
        CancellationToken cancellationToken) =>
        RetryHistoryCoreAsync(
            row,
            lookupRow: false,
            cancellationToken);

    public Task RetryHistoryLookupAsync(
        PreprocessingHistoryRowViewModel? row,
        CancellationToken cancellationToken) =>
        RetryHistoryCoreAsync(
            row,
            lookupRow: true,
            cancellationToken);

    private async Task RetryHistoryCoreAsync(
        PreprocessingHistoryRowViewModel? row,
        bool lookupRow,
        CancellationToken cancellationToken)
    {
        if (row?.CanRetry != true)
            return;
        long lookupInputRevision = lookupRow
            ? Volatile.Read(ref _historyJobLookupInputRevision)
            : 0;
        bool IsLookupInputCurrent() =>
            !lookupRow
            || lookupInputRevision == Volatile.Read(
                ref _historyJobLookupInputRevision);
        bool IsSourceRowCurrent() =>
            lookupRow
                ? IsHistoryLookupRowCurrent(row)
                : IsHistoryRowCurrent(row);
        void SetStatus(string key) =>
            SetStatusMessage(_strings.Get(key));
        void SetStatusMessage(string message)
        {
            if (lookupRow)
                HistoryJobLookupStatusMessage = message;
            else
                HistoryStatusMessage = message;
        }

        IProcessingHistoryRetryCommand? retry = _processingRetry;
        if (retry is null)
        {
            lock (_operationSync)
            {
                if (_closing != 0
                    || Volatile.Read(ref _activityPageActive) == 0
                    || !string.Equals(
                        _shell.SelectedPageKey,
                        "activity",
                        StringComparison.Ordinal)
                    || !IsLookupInputCurrent()
                    || (lookupRow
                        ? !IsHistoryLookupRowCurrentLocked(row)
                        : !IsHistoryRowCurrentLocked(row)))
                {
                    return;
                }
            }
            SetStatus(UiTextKey.ActivityHistoryRetryUnavailable);
            return;
        }

        var target = new ProcessingRetryTarget(
            row.Source.JobId!.Value,
            row.Source.InboxItemId!.Value);
        (long Generation, CancellationTokenSource Operation)? started =
            lookupRow
                ? TryBeginHistoryLookupRowOperation(
                    row,
                    cancellationToken)
                : TryBeginHistoryRowOperation(
                    row,
                    cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        CancellationToken retryToken = operation.Token;
        bool IsOperationStatusCurrent() =>
            IsHistoryCurrent(generation)
            && IsLookupInputCurrent();
        try
        {
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                if (IsOperationStatusCurrent())
                    SetStatus(
                        UiTextKey.ActivityHistoryUnavailableBeforeReady);
                return;
            }
            if (!IsSourceRowCurrent()
                || !IsLookupInputCurrent())
            {
                if (IsOperationStatusCurrent())
                    SetStatus(
                        UiTextKey.ActivityHistoryRetryUnavailable);
                return;
            }

            SetStatus(UiTextKey.ActivityHistoryRetryWorking);
            await using IMediaOperationLease? write =
                _uiWrites?.Begin(operation.Token);
            retryToken = write?.CancellationToken ?? operation.Token;
            if (!IsHistoryCurrent(generation)
                || operation.IsCancellationRequested
                || !IsSourceRowCurrent()
                || !IsLookupInputCurrent())
            {
                if (IsOperationStatusCurrent())
                    SetStatus(
                        UiTextKey.ActivityHistoryRetryUnavailable);
                return;
            }

            ProcessingCommandResult result =
                await retry.RetryHistoryAsync(target, retryToken);
            if (!IsOperationStatusCurrent()
                || operation.IsCancellationRequested)
            {
                return;
            }

            string message = lookupRow
                ? HistoryLookupRetryMessage(result, row)
                : HistoryRetryMessage(result);
            if (lookupRow)
            {
                if (result.Outcome
                        == ProcessingCommandOutcome.Queued
                    && string.Equals(
                        result.Code,
                        ProcessingCommandCode.Queued,
                        StringComparison.Ordinal)
                    && result.JobId is Guid createdJobId)
                {
                    SetHistoryLookupCreatedJob(
                        row,
                        createdJobId,
                        lookupInputRevision);
                }
                else
                {
                    ClearHistoryLookupCreatedJob();
                }
            }
            bool retryConsumed =
                result.Outcome is ProcessingCommandOutcome.Queued
                    or ProcessingCommandOutcome.AlreadyActive
                || string.Equals(
                    result.Code,
                    ProcessingCommandCode.RetrySourceChanged,
                    StringComparison.Ordinal);
            if (retryConsumed)
                MarkHistoryRetryConsumed(row);

            if (lookupRow)
            {
                SetStatusMessage(message);
                return;
            }

            bool refresh =
                retryConsumed
                && _history is not null;
            if (refresh)
            {
                try
                {
                    PreprocessingHistoryPage page =
                        await _history!.ReadPageAsync(
                            new PreprocessingHistoryPageRequest(
                                StateFilter: _historyStateFilter),
                            operation.Token);
                    if (!IsHistoryCurrent(generation)
                        || operation.IsCancellationRequested)
                    {
                        return;
                    }
                    ApplyHistoryPage(page, replace: true);
                }
                catch (OperationCanceledException)
                    when (operation.IsCancellationRequested)
                {
                    return;
                }
                catch
                {
                    if (!IsHistoryCurrent(generation))
                        return;
                    SetStatus(
                        UiTextKey.ActivityHistoryRetryRefreshFailed);
                    return;
                }
            }
            SetStatusMessage(message);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
            when (retryToken.IsCancellationRequested)
        {
            if (IsOperationStatusCurrent())
                SetStatus(UiTextKey.InboxProcessingShuttingDown);
        }
        catch (MediaOperationRejectedException)
        {
            if (IsOperationStatusCurrent())
                SetStatus(UiTextKey.InboxProcessingShuttingDown);
        }
        catch (Exception)
        {
            if (IsOperationStatusCurrent())
                SetStatus(UiTextKey.ActivityHistoryRetryFailed);
        }
        finally
        {
            CompleteHistoryOperation(generation, operation);
        }
    }

    public Task OpenHistoryOutputAsync(
        PreprocessingHistoryRowViewModel? row,
        CancellationToken cancellationToken) =>
        OpenHistoryOutputCoreAsync(
            row,
            lookupRow: false,
            cancellationToken);

    public Task OpenHistoryLookupOutputAsync(
        PreprocessingHistoryRowViewModel? row,
        CancellationToken cancellationToken) =>
        OpenHistoryOutputCoreAsync(
            row,
            lookupRow: true,
            cancellationToken);

    private async Task OpenHistoryOutputCoreAsync(
        PreprocessingHistoryRowViewModel? row,
        bool lookupRow,
        CancellationToken cancellationToken)
    {
        if (row?.CanOpenOutput != true)
            return;
        bool IsSourceRowCurrent() =>
            lookupRow
                ? IsHistoryLookupRowCurrent(row)
                : IsHistoryRowCurrent(row);
        void SetOutputStatus(string key)
        {
            string value = _strings.Get(key);
            if (lookupRow)
                HistoryJobLookupStatusMessage = value;
            else
                HistoryStatusMessage = value;
        }
        IPreprocessingHistoryOutputOpener? opener = _outputOpener;
        if (opener is null)
        {
            lock (_operationSync)
            {
                if (_closing != 0
                    || Volatile.Read(ref _activityPageActive) == 0
                    || !string.Equals(
                        _shell.SelectedPageKey,
                        "activity",
                        StringComparison.Ordinal)
                    || (lookupRow
                        ? !IsHistoryLookupRowCurrentLocked(row)
                        : !IsHistoryRowCurrentLocked(row)))
                {
                    return;
                }
            }
            SetOutputStatus(
                UiTextKey.ActivityHistoryOutputOpenUnavailable);
            return;
        }

        long lookupInputRevision = lookupRow
            ? Volatile.Read(ref _historyJobLookupInputRevision)
            : 0;
        Guid jobId = row.Source.JobId!.Value;
        Guid inboxItemId = row.Source.InboxItemId!.Value;
        PreprocessingHistoryOutput output = row.Source.Output!;
        var request = new PreprocessingHistoryOutputLocationRequest(
            jobId,
            inboxItemId,
            output);
        (long Generation, CancellationTokenSource Operation)? started =
            lookupRow
                ? TryBeginHistoryLookupRowOperation(
                    row,
                    cancellationToken)
                : TryBeginHistoryRowOperation(
                    row,
                    cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        CancellationTokenSource navigationIntent =
            BeginActivityNavigationIntent(operation.Token);
        PropertyChangedEventHandler startupStateChanged = (_, args) =>
        {
            if ((args.PropertyName is null
                    || string.Equals(
                        args.PropertyName,
                        nameof(ShellViewModel.StartupState),
                        StringComparison.Ordinal))
                && _shell.StartupState
                    != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                CancelActivityNavigationIntent(navigationIntent);
            }
        };
        bool subscribedToStartupState = false;
        try
        {
            _shell.PropertyChanged += startupStateChanged;
            subscribedToStartupState = true;
            if (_shell.StartupState
                != TraceFold.Media.Application.Startup.StartupState.Ready)
            {
                CancelActivityNavigationIntent(navigationIntent);
                if (IsHistoryCurrent(generation))
                {
                    SetOutputStatus(
                        UiTextKey.ActivityHistoryUnavailableBeforeReady);
                }
                return;
            }
            if (!IsSourceRowCurrent())
            {
                if (IsHistoryCurrent(generation))
                {
                    SetOutputStatus(
                        UiTextKey.ActivityNavigationMissing);
                }
                return;
            }
            if (!IsActivityNavigationIntentCurrent(navigationIntent))
                return;

            bool IsOutputActionCurrent() =>
                _shell.StartupState
                    == TraceFold.Media.Application.Startup.StartupState.Ready
                && IsHistoryCurrent(generation)
                && IsSourceRowCurrent()
                && (!lookupRow
                    || lookupInputRevision == Volatile.Read(
                        ref _historyJobLookupInputRevision))
                && IsActivityNavigationIntentCurrent(navigationIntent);
            PreprocessingHistoryOutputOpenResult result =
                await opener.OpenAsync(
                    request,
                    IsOutputActionCurrent,
                    navigationIntent.Token);
            if (!IsOutputActionCurrent())
                return;
            SetOutputStatus(result.Outcome switch
            {
                PreprocessingHistoryOutputOpenOutcome.HandedOff =>
                    UiTextKey.ActivityHistoryOutputHandoffAccepted,
                PreprocessingHistoryOutputOpenOutcome.Unavailable =>
                    UiTextKey.ActivityHistoryOutputOpenUnavailable,
                PreprocessingHistoryOutputOpenOutcome.Stale =>
                    UiTextKey.ActivityHistoryOutputOpenStale,
                PreprocessingHistoryOutputOpenOutcome.Rejected =>
                    UiTextKey.ActivityHistoryOutputOpenRejected,
                _ => UiTextKey.ActivityHistoryOutputOpenFailed
            });
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested
                || navigationIntent.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsHistoryCurrent(generation)
                && IsActivityNavigationIntentCurrent(
                    navigationIntent))
            {
                SetOutputStatus(
                    UiTextKey.ActivityHistoryOutputOpenFailed);
            }
        }
        finally
        {
            if (subscribedToStartupState)
            {
                _shell.PropertyChanged -= startupStateChanged;
            }
            CompleteActivityNavigationIntent(navigationIntent);
            CompleteHistoryOperation(generation, operation);
        }
    }

    public void ReportNavigationResult(SearchNavigationResult result)
    {
        if (result.Outcome != SearchNavigationOutcome.Opened)
            CancelPendingOperation();

        StatusMessage = result.Outcome switch
        {
            SearchNavigationOutcome.TargetMissing =>
                _strings.Get(UiTextKey.ActivityNavigationMissing),
            SearchNavigationOutcome.ShuttingDown =>
                _strings.Get(UiTextKey.ActivityNavigationShuttingDown),
            SearchNavigationOutcome.Failed
                when string.Equals(
                    result.ErrorCode,
                    "desktop.search.metadata_flush_failed",
                    StringComparison.Ordinal) =>
                _strings.Get(UiTextKey.ActivityNavigationMetadataFailed),
            SearchNavigationOutcome.Failed =>
                _strings.Get(UiTextKey.ActivityNavigationFailed),
            _ => string.Empty
        };
    }

    private void ReportHistoryNavigationResult(
        SearchNavigationResult result)
    {
        HistoryStatusMessage = result.Outcome switch
        {
            SearchNavigationOutcome.TargetMissing =>
                _strings.Get(UiTextKey.ActivityNavigationMissing),
            SearchNavigationOutcome.ShuttingDown =>
                _strings.Get(UiTextKey.ActivityNavigationShuttingDown),
            SearchNavigationOutcome.Failed
                when string.Equals(
                    result.ErrorCode,
                    "desktop.search.metadata_flush_failed",
                    StringComparison.Ordinal) =>
                _strings.Get(UiTextKey.ActivityNavigationMetadataFailed),
            SearchNavigationOutcome.Failed =>
                _strings.Get(UiTextKey.ActivityNavigationFailed),
            _ => string.Empty
        };
    }

    private string HistoryRetryMessage(ProcessingCommandResult result) =>
        result.Code switch
        {
            TraceFold.Media.Application.Backup
                .UserDataRestoreReconfirmationMarker.Processing =>
                _strings.Get(
                    UiTextKey.InboxProcessingRestoreReconfirmationRequired),
            ProcessingCommandCode.RetrySourceChanged =>
                _strings.Get(UiTextKey.ActivityHistoryRetryUnavailable),
            ProcessingCommandCode.Queued =>
                _strings.Get(UiTextKey.InboxProcessingQueued),
            ProcessingCommandCode.AlreadyActive =>
                _strings.Get(UiTextKey.InboxProcessingAlreadyActive),
            ProcessingCommandCode.NotEligible =>
                _strings.Get(UiTextKey.InboxProcessingNotEligible),
            ProcessingCommandCode.SourceMissing =>
                _strings.Get(UiTextKey.InboxProcessingSourceMissing),
            ProcessingCommandCode.SourceChanged =>
                _strings.Get(UiTextKey.InboxProcessingSourceChanged),
            ProcessingCommandCode.ToolUnavailable =>
                _strings.Get(UiTextKey.InboxProcessingToolUnavailable),
            ProcessingCommandCode.ShuttingDown =>
                _strings.Get(UiTextKey.InboxProcessingShuttingDown),
            _ => _strings.Get(UiTextKey.ActivityHistoryRetryFailed)
        };

    private string HistoryLookupRetryMessage(
        ProcessingCommandResult result,
        PreprocessingHistoryRowViewModel row)
    {
        string jobId = result.JobId is Guid value
            ? value.ToString("D")
            : _strings.Get(UiTextKey.ActivityUnknownValue);
        return result.Code switch
        {
            ProcessingCommandCode.Queued => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivityHistoryLookupRetryQueuedFormat),
                row.Source.Attempt,
                jobId),
            ProcessingCommandCode.AlreadyActive => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivityHistoryLookupRetryActiveFormat),
                jobId),
            _ => HistoryRetryMessage(result)
        };
    }

    private void MarkHistoryRetryConsumed(
        PreprocessingHistoryRowViewModel row)
    {
        if (row.Source.JobId is not Guid jobId)
            return;
        for (int index = 0; index < HistoryRows.Count; index++)
        {
            PreprocessingHistoryRowViewModel candidate =
                HistoryRows[index];
            if (candidate.Source.JobId == jobId)
            {
                HistoryRows[index] = ProjectHistoryRow(
                    candidate.Source with { RetryEligible = false });
            }
        }
        for (int index = 0;
            index < HistoryJobLookupRows.Count;
            index++)
        {
            PreprocessingHistoryRowViewModel candidate =
                HistoryJobLookupRows[index];
            if (candidate.Source.JobId == jobId)
            {
                HistoryJobLookupRows[index] = ProjectHistoryRow(
                    candidate.Source with { RetryEligible = false });
            }
        }
    }

    public void CancelPendingOperation()
    {
        _ = CombineFailures(
            CombineFailures(
                CancelActiveOperation(),
                CancelHistoryOperation()),
            CombineFailures(
                CancelSoftwareImportOperation(),
                CancelSoftwareImportNavigationOperation()));
    }

    /// <summary>
    /// Invalidates page-bound work without consuming the page for a later visit.
    /// Cancellation callback failures remain recorded for the eventual shutdown
    /// observation and are not allowed to escape normal Shell navigation.
    /// </summary>
    public Exception? SuspendForNavigation()
    {
        Volatile.Write(ref _activityPageActive, 0);
        ClearSoftwareImportsForNavigation();
        ClearHistoryJobLookup();
        HistoryJobLookupStatusMessage = _history is null
            ? _strings.Get(UiTextKey.ActivityHistoryUnavailable)
            : _strings.Get(UiTextKey.ActivityHistoryJobLookupPrompt);
        return CombineFailures(
            CombineFailures(
                CancelActiveOperation(),
                CancelHistoryOperation()),
            CombineFailures(
                CancelSoftwareImportOperation(),
                CancelSoftwareImportNavigationOperation()));
    }

    public void ResumeForNavigation()
    {
        if (Volatile.Read(ref _closing) != 0)
            return;
        Volatile.Write(ref _activityPageActive, 1);
        RefreshCommand.NotifyCanExecuteChanged();
        NotifyHistoryCommands();
        RefreshSoftwareImportsCommand.NotifyCanExecuteChanged();
        LookupSoftwareImportCommand.NotifyCanExecuteChanged();
        LoadOlderSoftwareImportsCommand.NotifyCanExecuteChanged();
    }

    public Exception? BeginClosing()
    {
        Volatile.Write(ref _activityPageActive, 0);
        lock (_operationSync)
        {
            if (_closing != 0)
                return _closingFailure;
            Volatile.Write(ref _closing, 1);
        }

        Exception? cancellationFailure = CancelActiveOperation();
        cancellationFailure = CombineFailures(
            CombineFailures(
                cancellationFailure,
                CancelHistoryOperation()),
            CombineFailures(
                CancelSoftwareImportOperation(),
                CancelSoftwareImportNavigationOperation()));
        cancellationFailure =
            IncludeRecordedCancellationFailure(cancellationFailure);
        try
        {
            _history?.TrySealForShutdown();
        }
        catch (Exception exception)
        {
            cancellationFailure = CombineFailures(
                cancellationFailure,
                exception);
        }
        lock (_operationSync)
        {
            _closingFailure = cancellationFailure;
        }
        StatusMessage = _strings.Get(
            UiTextKey.ActivityUnavailableDuringClosing);
        HistoryStatusMessage = _strings.Get(
            UiTextKey.ActivityHistoryUnavailableDuringClosing);
        ClearHistoryJobLookup();
        HistoryJobLookupStatusMessage = _strings.Get(
            UiTextKey.ActivityHistoryUnavailableDuringClosing);
        SoftwareImportsStatusMessage = _strings.Get(
            UiTextKey.ActivitySoftwareImportsUnavailableDuringClosing);
        SoftwareImportLookupStatusMessage = _strings.Get(
            UiTextKey.ActivitySoftwareImportLookupUnavailableDuringClosing);
        return cancellationFailure;
    }

    public async Task<ActivityPageCloseObservation> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        Exception? beginFailure = BeginClosing();
        Task[] pending;
        int historyOperationCount;
        int softwareImportOperationCount;
        int softwareImportNavigationOperationCount;
        int activityOperationCount;
        lock (_operationSync)
        {
            historyOperationCount = _historyCompletions.Count;
            softwareImportOperationCount =
                _softwareImportCompletions.Count;
            softwareImportNavigationOperationCount =
                _softwareImportNavigationCompletions.Count;
            pending = _activityCompletions.Values
                .Select(completion => (Task)completion.Task)
                .Concat(_historyCompletions.Values.Select(
                    completion => (Task)completion.Task))
                .Concat(_softwareImportCompletions.Values.Select(
                    completion => (Task)completion.Task))
                .Concat(_softwareImportNavigationCompletions.Values.Select(
                    completion => (Task)completion.Task))
                .ToArray();
            activityOperationCount = pending.Length
                - historyOperationCount
                - softwareImportOperationCount
                - softwareImportNavigationOperationCount;
        }

        Task<PreprocessingHistoryCloseObservation>? historyClose = null;
        Exception? historyStartFailure = null;
        IPreprocessingHistoryService? history = _history;
        if (history is not null)
        {
            try
            {
                historyClose = history
                    .CloseForShutdownAsync(cancellationToken)
                    .AsTask();
            }
            catch (Exception exception)
            {
                historyStartFailure = exception;
            }
        }
        Task[] all = historyClose is null
            ? pending
            : pending.Append((Task)historyClose).ToArray();
        Task combined = Task.WhenAll(all);
        try
        {
            if (combined.IsCompleted)
            {
                await combined.ConfigureAwait(true);
            }
            else
            {
                await combined.WaitAsync(cancellationToken)
                    .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                && !combined.IsCompleted)
        {
            return new ActivityPageCloseObservation(
                Confirmed: false,
                ActivityPageCloseCode.CallerCancelled,
                new[]
                {
                    $"active-activity:{activityOperationCount}",
                    $"active-history:{historyOperationCount}",
                    $"active-software-imports:{softwareImportOperationCount}",
                    $"active-software-import-navigation:{softwareImportNavigationOperationCount}"
                },
                FirstFailureCode(beginFailure));
        }
        catch (Exception)
        {
            // Each tracked task has ended; inspect the history observation
            // rather than treating a caller timeout as proof of cleanup.
        }

        if (!combined.IsCompleted)
        {
            return new ActivityPageCloseObservation(
                Confirmed: false,
                ActivityPageCloseCode.ActiveOperations,
                new[]
                {
                    $"active-activity:{activityOperationCount}",
                    $"active-history:{historyOperationCount}",
                    $"active-software-imports:{softwareImportOperationCount}",
                    $"active-software-import-navigation:{softwareImportNavigationOperationCount}"
                },
                FirstFailureCode(beginFailure));
        }

        PreprocessingHistoryCloseObservation? historyObservation = null;
        bool historyObservationMissing = false;
        if (historyClose is not null)
        {
            if (historyClose.Status == TaskStatus.RanToCompletion)
            {
                historyObservation = historyClose.Result;
                historyObservationMissing = historyObservation is null;
            }
        }

        string? beginFailureCode = beginFailure is null
            ? null
            : ActivityPageCloseCode.CancellationCallbackFailed;
        string? historyTaskFailureCode = historyStartFailure is not null
            || historyObservationMissing
            || historyClose is
            {
                Status: TaskStatus.Canceled or TaskStatus.Faulted
            }
                ? ActivityPageCloseCode.HistoryCloseFailed
                : null;
        string? firstFailure = beginFailureCode
            ?? historyObservation?.FirstFailureCode
            ?? historyTaskFailureCode;
        bool confirmed = beginFailure is null
            && historyStartFailure is null
            && historyClose?.Status is not (
                TaskStatus.Canceled or TaskStatus.Faulted)
            && (historyObservation?.Confirmed ?? true);
        string failureCode = beginFailureCode
            ?? historyTaskFailureCode
            ?? historyObservation?.Code
            ?? ActivityPageCloseCode.HistoryCloseFailed;
        IReadOnlyList<string> unconfirmed = confirmed
            ? []
            : ConfirmedResources(
                beginFailure is null
                    ? []
                    : ["activity-cancellation-callback"],
                historyStartFailure is null
                    ? []
                    : ["history-close-start"],
                historyObservation?.UnconfirmedResources
                    ?? (historyClose is null
                        ? []
                        : ["history-service"]));
        return new ActivityPageCloseObservation(
            confirmed,
            confirmed
                ? ActivityPageCloseCode.Confirmed
                : failureCode,
            unconfirmed,
            firstFailure);
    }

    private void ApplySnapshot(CurrentActivitySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Rows.Clear();
        foreach (CurrentActivityRow row in snapshot.Rows)
            Rows.Add(ProjectRow(row));

        StatusMessage = snapshot.Status switch
        {
            CurrentActivityStatus.Succeeded => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityLoadedFormat),
                snapshot.Rows.Count),
            CurrentActivityStatus.PartiallyFailed =>
                _strings.Get(UiTextKey.ActivityPartiallyFailed),
            _ => _strings.Get(UiTextKey.ActivityFailed)
        };
        SummaryText = snapshot.SummaryStatus
                == CurrentActivityReadStatus.Succeeded
                && snapshot.Summary is BackgroundWorkSummary summary
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivitySummaryCountsFormat),
                summary.QueuedCount,
                summary.RunningCount,
                summary.InterruptedCount,
                summary.FailedCount,
                summary.RecoveryPendingCount)
            : _strings.Get(UiTextKey.ActivitySummaryUnknown);
        CoverageText = snapshot.InboxStatus switch
        {
            CurrentActivityReadStatus.Failed =>
                _strings.Get(UiTextKey.ActivityCoverageUnknown),
            _ when snapshot.HasMoreInboxItems == true =>
                _strings.Get(UiTextKey.ActivityCoverageMore),
            _ when snapshot.HasMoreInboxItems == false =>
                _strings.Get(UiTextKey.ActivityCoverageAll),
            _ => _strings.Get(UiTextKey.ActivityCoverageUnknown)
        };
        IssuesText = snapshot.Issues.Count == 0
            ? string.Empty
            : string.Join(
                Environment.NewLine,
                snapshot.Issues.Select(issue => string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.ActivityIssueFormat),
                    issue.Code,
                    issue.InboxId?.ToString("D")
                        ?? _strings.Get(UiTextKey.ActivityUnknownValue))));
        HasSnapshot = true;
        OnPropertyChanged(nameof(EmptyRowsVisibility));
    }

    private ActivityRowViewModel ProjectRow(CurrentActivityRow row)
    {
        string title = string.IsNullOrWhiteSpace(row.DisplayName)
            ? _strings.Get(UiTextKey.ActivityUnknownValue)
            : row.DisplayName;
        string taskText = row.Key is CurrentActivityKey key
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityTaskFormat),
                ActivityKindText(key.Kind),
                key.Id)
            : _strings.Get(UiTextKey.ActivityTaskUnknown);
        string inboxText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityInboxFactsFormat),
            row.InboxId,
            row.MetadataVersion,
            InboxStateTextPresenter.Project(
                row.InboxState,
                null,
                _strings).StatusText);
        string stateText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityStateFormat),
            ActivityStateText(row.State));
        string progressText = row.ProgressPercent is int progress
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityProgressFormat),
                progress)
            : _strings.Get(UiTextKey.ActivityProgressUnknown);
        string openLabel = _strings.Get(UiTextKey.ActivityOpenInbox);
        string accessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityRowAccessibleNameFormat),
            title,
            taskText,
            inboxText,
            stateText);
        string? observationText = string.IsNullOrWhiteSpace(
            row.ObservationCode)
            ? null
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityObservationFormat),
                row.ObservationCode);
        return new(
            row,
            title,
            taskText,
            inboxText,
            stateText,
            progressText,
            row.ErrorCode,
            observationText,
            openLabel,
            accessibleName);
    }

    private string ActivityKindText(CurrentActivityKind kind) =>
        _strings.Get(kind switch
        {
            CurrentActivityKind.Processing =>
                UiTextKey.ActivityKindProcessing,
            CurrentActivityKind.IngestRecovery =>
                UiTextKey.ActivityKindIngestRecovery,
            _ => UiTextKey.ActivityKindUnknown
        });

    private string ActivityStateText(CurrentActivityState state) =>
        _strings.Get(state switch
        {
            CurrentActivityState.Queued => UiTextKey.ActivityStateQueued,
            CurrentActivityState.Running => UiTextKey.ActivityStateRunning,
            CurrentActivityState.Interrupted =>
                UiTextKey.ActivityStateInterrupted,
            CurrentActivityState.Failed => UiTextKey.ActivityStateFailed,
            CurrentActivityState.RecoveryBlocked =>
                UiTextKey.ActivityStateRecoveryBlocked,
            CurrentActivityState.CleanupPending =>
                UiTextKey.ActivityStateCleanupPending,
            _ => UiTextKey.ActivityStateUnknown
        });

    private void ClearSnapshot()
    {
        Rows.Clear();
        SummaryText = string.Empty;
        CoverageText = string.Empty;
        IssuesText = string.Empty;
        HasSnapshot = false;
        OnPropertyChanged(nameof(EmptyRowsVisibility));
    }

    private void ApplyHistoryPage(
        PreprocessingHistoryPage page,
        bool replace,
        PreprocessingHistoryCursor? requestedCursor = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (!replace
            && TryGetHistoryAppendProblem(
                page,
                requestedCursor,
                out string? appendProblem))
        {
            StopHistoryPaging(page.Issues, appendProblem);
            return;
        }

        var identities = replace
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : HistoryRows
                .Select(row => row.Source.StoredJobId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (replace)
        {
            HistoryRows.Clear();
        }

        foreach (PreprocessingHistoryRow row in page.Rows)
        {
            if (!identities.Add(row.StoredJobId))
            {
                throw new InvalidOperationException(
                    HistoryDuplicatePageCode);
            }
            HistoryRows.Add(ProjectHistoryRow(row));
        }

        _historyNextCursor = page.NextCursor;
        HasMoreHistory = page.HasMore && page.NextCursor is not null;
        var coverage = new List<string>();
        if (page.Coverage
            == PreprocessingHistoryPageCoverage.PartialPage)
        {
            coverage.Add(_strings.Get(
                UiTextKey.ActivityHistoryCoveragePartial));
        }
        coverage.Add(_strings.Get(
            HasMoreHistory
                ? UiTextKey.ActivityHistoryCoverageMore
                : UiTextKey.ActivityHistoryCoverageEnd));
        HistoryCoverageText = string.Join(" ", coverage);
        HistoryIssuesText = page.Issues.Count == 0
            ? string.Empty
            : string.Join(
                Environment.NewLine,
                page.Issues.Select(issue => string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.ActivityHistoryIssueFormat),
                    issue.Code,
                    issue.StoredJobId
                        ?? _strings.Get(UiTextKey.ActivityUnknownValue))));
        HistoryStatusMessage = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityHistoryLoadedFormat),
            HistoryRows.Count);
        HasHistorySnapshot = true;
        NotifyHistoryPresentation();
    }

    private bool TryGetHistoryAppendProblem(
        PreprocessingHistoryPage page,
        PreprocessingHistoryCursor? requestedCursor,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)]
        out string? code)
    {
        code = null;
        if (requestedCursor is null
            || page.HasMore && page.NextCursor is null
            || !page.HasMore && page.NextCursor is not null
            || page.HasMore && page.Rows.Count == 0)
        {
            code = HistoryInvalidPageOrderCode;
            return true;
        }

        var existing = HistoryRows
            .Select(row => row.Source.StoredJobId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pageIdentities = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (PreprocessingHistoryRow row in page.Rows)
        {
            if (existing.Contains(row.StoredJobId)
                || !pageIdentities.Add(row.StoredJobId))
            {
                code = HistoryDuplicatePageCode;
                return true;
            }
        }
        if (!AreHistoryRowsStrictlyOrdered(page.Rows)
            || page.Rows.Count != 0
            && !IsHistoryRowAfterCursor(
                page.Rows[0],
                requestedCursor)
            || page.NextCursor is not null
            && !IsHistoryCursorAfter(
                requestedCursor,
                page.NextCursor))
        {
            code = HistoryInvalidPageOrderCode;
            return true;
        }
        return false;
    }

    private void StopHistoryPaging(
        IReadOnlyList<PreprocessingHistoryPageIssue> issues,
        string code)
    {
        _historyNextCursor = null;
        HasMoreHistory = false;
        HistoryCoverageText = _strings.Get(
            UiTextKey.ActivityHistoryCoveragePartial);
        HistoryStatusMessage = _strings.Get(
            UiTextKey.ActivityHistoryPageInvalid);
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(HistoryIssuesText))
            lines.Add(HistoryIssuesText);
        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityHistoryIssueFormat),
            code,
            _strings.Get(UiTextKey.ActivityUnknownValue)));
        lines.AddRange(issues.Select(issue => string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityHistoryIssueFormat),
            issue.Code,
            issue.StoredJobId
                ?? _strings.Get(UiTextKey.ActivityUnknownValue))));
        HistoryIssuesText = string.Join(
            Environment.NewLine,
            lines.Distinct(StringComparer.Ordinal));
        HasHistorySnapshot = true;
        NotifyHistoryPresentation();
    }

    private static bool AreHistoryRowsStrictlyOrdered(
        IReadOnlyList<PreprocessingHistoryRow> rows)
    {
        for (int index = 1; index < rows.Count; index++)
        {
            if (!IsHistoryRowAfterRow(
                rows[index],
                rows[index - 1]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsHistoryRowAfterCursor(
        PreprocessingHistoryRow row,
        PreprocessingHistoryCursor cursor)
    {
        bool rowKnown = row.NormalizedQueuedAtUtcTicks.HasValue;
        if (cursor.Group
            == PreprocessingHistoryCursorGroup.KnownEnqueueTime)
        {
            if (!cursor.NormalizedQueuedAtUtcTicks.HasValue)
                return false;
            return !rowKnown
                || IsHistoryKnownAfterKnown(
                    row.NormalizedQueuedAtUtcTicks!.Value,
                    row.StoredJobId,
                    cursor.NormalizedQueuedAtUtcTicks!.Value,
                    cursor.StoredJobId);
        }
        return !rowKnown
            && string.CompareOrdinal(
                row.StoredJobId,
                cursor.StoredJobId) < 0;
    }

    private static bool IsHistoryRowAfterRow(
        PreprocessingHistoryRow current,
        PreprocessingHistoryRow previous)
    {
        bool currentKnown =
            current.NormalizedQueuedAtUtcTicks.HasValue;
        bool previousKnown =
            previous.NormalizedQueuedAtUtcTicks.HasValue;
        if (previousKnown)
        {
            return !currentKnown
                || IsHistoryKnownAfterKnown(
                    current.NormalizedQueuedAtUtcTicks!.Value,
                    current.StoredJobId,
                    previous.NormalizedQueuedAtUtcTicks!.Value,
                    previous.StoredJobId);
        }
        return !currentKnown
            && string.CompareOrdinal(
                current.StoredJobId,
                previous.StoredJobId) < 0;
    }

    private static bool IsHistoryCursorAfter(
        PreprocessingHistoryCursor previous,
        PreprocessingHistoryCursor next)
    {
        if (next.ServiceBinding != previous.ServiceBinding)
            return false;
        if (previous.Group
            == PreprocessingHistoryCursorGroup.KnownEnqueueTime)
        {
            if (!previous.NormalizedQueuedAtUtcTicks.HasValue)
                return false;
            return next.Group
                    == PreprocessingHistoryCursorGroup.UnknownEnqueueTime
                    && !next.NormalizedQueuedAtUtcTicks.HasValue
                || next.Group
                    == PreprocessingHistoryCursorGroup.KnownEnqueueTime
                && next.NormalizedQueuedAtUtcTicks.HasValue
                && IsHistoryKnownAfterKnown(
                    next.NormalizedQueuedAtUtcTicks!.Value,
                    next.StoredJobId,
                    previous.NormalizedQueuedAtUtcTicks!.Value,
                    previous.StoredJobId);
        }
        return previous.Group
                == PreprocessingHistoryCursorGroup.UnknownEnqueueTime
            && next.Group
                == PreprocessingHistoryCursorGroup.UnknownEnqueueTime
            && !next.NormalizedQueuedAtUtcTicks.HasValue
            && string.CompareOrdinal(
                next.StoredJobId,
                previous.StoredJobId) < 0;
    }

    private static bool IsHistoryKnownAfterKnown(
        long currentTicks,
        string currentRawJobId,
        long previousTicks,
        string previousRawJobId) =>
        currentTicks < previousTicks
        || currentTicks == previousTicks
        && string.CompareOrdinal(
            currentRawJobId,
            previousRawJobId) < 0;

    private void ClearHistory()
    {
        HistoryRows.Clear();
        _historyNextCursor = null;
        HasMoreHistory = false;
        HistoryCoverageText = string.Empty;
        HistoryIssuesText = string.Empty;
        HasHistorySnapshot = false;
        NotifyHistoryPresentation();
    }

    private PreprocessingHistoryRowViewModel ProjectHistoryRow(
        PreprocessingHistoryRow row)
    {
        string jobText = row.JobId is Guid jobId
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityHistoryJobFormat),
                jobId)
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityHistoryJobUnknownFormat),
                row.StoredJobId);
        string inboxText = string.IsNullOrWhiteSpace(
                row.StoredInboxDisplayLabel)
            ? _strings.Get(UiTextKey.ActivityHistoryInboxUnknown)
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityHistoryInboxFormat),
                row.StoredInboxDisplayLabel);
        string enqueueText = row.QueuedAtUtc is DateTimeOffset queued
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityHistoryEnqueuedFormat),
                queued.ToUniversalTime().ToString(
                    "u",
                    CultureInfo.InvariantCulture))
            : _strings.Get(UiTextKey.ActivityHistoryEnqueuedUnknown);
        bool hasUsableAttempt = row.Attempt > 0
            && !row.IssueCodes.Contains(
                PreprocessingHistoryIssueCode.InvalidAttempt,
                StringComparer.Ordinal);
        string attemptValue = hasUsableAttempt
            ? row.Attempt.ToString(CultureInfo.CurrentCulture)
            : _strings.Get(UiTextKey.ActivityUnknownValue);
        string attemptText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityHistoryAttemptFormat),
            attemptValue,
            enqueueText);
        string stateText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityStateFormat),
            HistoryStateText(row.State));
        string timingText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityHistoryTimingFormat),
            FormatTimestamp(row.StartedAtUtc),
            FormatTimestamp(row.FinishedAtUtc));
        string stepText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ActivityHistoryStepFormat),
            string.IsNullOrWhiteSpace(row.CurrentStepKey)
                ? _strings.Get(UiTextKey.ActivityUnknownValue)
                : row.CurrentStepKey);
        string progressText = row.ProgressPercent is int progress
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityProgressFormat),
                progress)
            : _strings.Get(UiTextKey.ActivityProgressUnknown);
        string? outputText = null;
        string? outputMarker = null;
        if (row.Output is PreprocessingHistoryOutput output)
        {
            outputText = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ActivityHistoryOutputFormat),
                output.RelativePath,
                output.Size,
                output.Sha256);
            outputMarker = _strings.Get(
                output.IsValid
                    ? UiTextKey.ActivityHistoryOutputValid
                    : UiTextKey.ActivityHistoryOutputSuperseded);
        }
        else
        {
            outputText = _strings.Get(
                row.IssueCodes.Contains(
                    PreprocessingHistoryIssueCode.InvalidOutput,
                    StringComparer.Ordinal)
                    ? UiTextKey.ActivityHistoryOutputUnconfirmed
                    : UiTextKey.ActivityHistoryOutputUnknown);
        }
        string? issueText = row.IssueCodes.Count == 0
            ? null
            : string.Join(
                Environment.NewLine,
                row.IssueCodes.Select(code => string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.ActivityHistoryRowIssueFormat),
                    code)));
        string accessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ActivityHistoryRowAccessibleNameFormat),
            jobText,
            inboxText,
            stateText,
            attemptText);
        string openInboxLabel = _strings.Get(
            UiTextKey.ActivityHistoryOpenInbox);
        string openInboxAccessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ActivityHistoryOpenInboxAccessibleNameFormat),
            openInboxLabel,
            inboxText,
            jobText);
        string openOutputLabel = _strings.Get(
            UiTextKey.ActivityHistoryOpenOutput);
        string openOutputAccessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ActivityHistoryOpenOutputAccessibleNameFormat),
            openOutputLabel,
            inboxText,
            jobText);
        string retryLabel = _strings.Get(
            UiTextKey.ActivityHistoryRetry);
        string retryAccessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ActivityHistoryRetryAccessibleNameFormat),
            retryLabel,
            inboxText,
            jobText);
        string viewInboxHistoryLabel = _strings.Get(
            UiTextKey.ActivityHistoryViewInboxHistory);
        string viewInboxHistoryAccessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ActivityHistoryViewInboxHistoryAccessibleNameFormat),
            viewInboxHistoryLabel,
            inboxText);
        return new(
            row,
            jobText,
            inboxText,
            attemptText,
            stateText,
            timingText,
            stepText,
            progressText,
            row.ErrorCode,
            outputText,
            outputMarker,
            issueText,
            accessibleName,
            openInboxLabel,
            openInboxAccessibleName,
            openOutputLabel,
            openOutputAccessibleName,
            retryLabel,
            retryAccessibleName,
            viewInboxHistoryLabel,
            viewInboxHistoryAccessibleName);
    }

    private string HistoryStateText(PreprocessingHistoryState state) =>
        _strings.Get(state switch
        {
            PreprocessingHistoryState.Queued =>
                UiTextKey.ActivityStateQueued,
            PreprocessingHistoryState.Running =>
                UiTextKey.ActivityStateRunning,
            PreprocessingHistoryState.Succeeded =>
                UiTextKey.ActivityStateSucceeded,
            PreprocessingHistoryState.Failed =>
                UiTextKey.ActivityStateFailed,
            PreprocessingHistoryState.Cancelled =>
                UiTextKey.ActivityStateCancelled,
            PreprocessingHistoryState.Interrupted =>
                UiTextKey.ActivityStateInterrupted,
            _ => UiTextKey.ActivityStateUnknown
        });

    private string FormatTimestamp(DateTimeOffset? value) =>
        value is DateTimeOffset timestamp
            ? timestamp.ToUniversalTime().ToString(
                "u",
                CultureInfo.InvariantCulture)
            : _strings.Get(UiTextKey.ActivityUnknownValue);

    private void NotifyHistoryPresentation()
    {
        OnPropertyChanged(nameof(HistoryResultsVisibility));
        OnPropertyChanged(nameof(HistoryEmptyVisibility));
        OnPropertyChanged(nameof(HistoryLoadMoreVisibility));
        NotifyHistoryCommands();
    }

    private (long Generation, CancellationTokenSource Operation)?
        TryBeginOperation(CancellationToken cancellationToken)
    {
        CancellationTokenSource operation;
        CancellationTokenSource? previous;
        long generation;
        lock (_operationSync)
        {
            if (_closing != 0)
                return null;
            operation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            generation = ++_operationGeneration;
            previous = _activeOperation;
            _activeOperation = operation;
            _activityCompletions[generation] =
                new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            previous?.Cancel();
        }
        catch (Exception exception)
        {
            RecordCancellationFailure(exception);
        }
        try
        {
            IsBusy = true;
            RefreshCommand.NotifyCanExecuteChanged();
            return (generation, operation);
        }
        catch
        {
            AbandonOperationStart(
                generation,
                operation,
                history: false);
            throw;
        }
    }

    private (long Generation, CancellationTokenSource Operation)?
        TryBeginHistoryOperation(CancellationToken cancellationToken)
    {
        CancellationTokenSource operation;
        CancellationTokenSource? previous;
        long generation;
        lock (_operationSync)
        {
            if (_closing != 0)
                return null;
            operation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            generation = ++_historyGeneration;
            previous = _historyOperation;
            _historyOperation = operation;
            _historyCompletions[generation] =
                new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            previous?.Cancel();
        }
        catch (Exception exception)
        {
            RecordCancellationFailure(exception);
        }
        try
        {
            IsHistoryBusy = true;
            NotifyHistoryCommands();
            return (generation, operation);
        }
        catch
        {
            AbandonOperationStart(
                generation,
                operation,
                history: true);
            throw;
        }
    }

    private (long Generation, CancellationTokenSource Operation)?
        TryBeginHistoryRowOperation(
            PreprocessingHistoryRowViewModel row,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CancellationTokenSource operation;
        long generation;
        lock (_operationSync)
        {
            if (_closing != 0
                || Volatile.Read(ref _activityPageActive) == 0
                || !string.Equals(
                    _shell.SelectedPageKey,
                    "activity",
                    StringComparison.Ordinal)
                || _historyOperation is not null
                || !IsHistoryRowCurrentLocked(row))
            {
                return null;
            }
            operation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            generation = ++_historyGeneration;
            _historyOperation = operation;
            _historyCompletions[generation] =
                new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            IsHistoryBusy = true;
            NotifyHistoryCommands();
            return (generation, operation);
        }
        catch
        {
            AbandonOperationStart(
                generation,
                operation,
                history: true);
            throw;
        }
    }

    private (long Generation, CancellationTokenSource Operation)?
        TryBeginHistoryLookupRowOperation(
            PreprocessingHistoryRowViewModel row,
            CancellationToken cancellationToken) =>
        TryBeginHistoryRowSurfaceOperation(
            row,
            lookupRow: true,
            cancellationToken);

    private (long Generation, CancellationTokenSource Operation)?
        TryBeginHistoryRowSurfaceOperation(
            PreprocessingHistoryRowViewModel row,
            bool lookupRow,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CancellationTokenSource operation;
        long generation;
        lock (_operationSync)
        {
            bool current = lookupRow
                ? IsHistoryLookupRowCurrentLocked(row)
                : IsHistoryRowCurrentLocked(row);
            if (_closing != 0
                || Volatile.Read(ref _activityPageActive) == 0
                || !string.Equals(
                    _shell.SelectedPageKey,
                    "activity",
                    StringComparison.Ordinal)
                || _historyOperation is not null
                || !current)
            {
                return null;
            }
            operation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            generation = ++_historyGeneration;
            _historyOperation = operation;
            _historyCompletions[generation] =
                new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            IsHistoryBusy = true;
            NotifyHistoryCommands();
            return (generation, operation);
        }
        catch
        {
            AbandonOperationStart(
                generation,
                operation,
                history: true);
            throw;
        }
    }

    private bool IsHistoryRowCurrent(
        PreprocessingHistoryRowViewModel row)
    {
        lock (_operationSync)
            return IsHistoryRowCurrentLocked(row);
    }

    private bool IsHistoryRowCurrentLocked(
        PreprocessingHistoryRowViewModel row) =>
        HistoryRows.Any(candidate => ReferenceEquals(candidate, row));

    private bool IsHistoryLookupRowCurrent(
        PreprocessingHistoryRowViewModel row)
    {
        lock (_operationSync)
            return IsHistoryLookupRowCurrentLocked(row);
    }

    private bool IsHistoryLookupRowCurrentLocked(
        PreprocessingHistoryRowViewModel row) =>
        HasHistoryJobLookupResult
        && HistoryJobLookupRows.Count == 1
        && ReferenceEquals(HistoryJobLookupRows[0], row);

    private bool IsCurrent(long generation)
    {
        lock (_operationSync)
            return _closing == 0
                && generation == _operationGeneration;
    }

    private bool IsHistoryCurrent(long generation)
    {
        lock (_operationSync)
            return _closing == 0
                && generation == _historyGeneration;
    }

    private CancellationTokenSource BeginActivityNavigationIntent(
        CancellationToken cancellationToken)
    {
        var navigationIntent =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        CancellationTokenSource? previous;
        lock (_operationSync)
        {
            previous = _activityNavigationIntent;
            _activityNavigationIntent = navigationIntent;
        }
        try
        {
            previous?.Cancel();
        }
        catch (Exception exception)
        {
            RecordCancellationFailure(exception);
        }
        return navigationIntent;
    }

    private void CompleteActivityNavigationIntent(
        CancellationTokenSource navigationIntent)
    {
        lock (_operationSync)
        {
            if (ReferenceEquals(
                    _activityNavigationIntent,
                    navigationIntent))
            {
                _activityNavigationIntent = null;
            }
        }
        navigationIntent.Dispose();
    }

    private bool IsActivityNavigationIntentCurrent(
        CancellationTokenSource navigationIntent)
    {
        lock (_operationSync)
        {
            return !navigationIntent.IsCancellationRequested
                && ReferenceEquals(
                    _activityNavigationIntent,
                    navigationIntent);
        }
    }

    private void CancelActivityNavigationIntent(
        CancellationTokenSource navigationIntent)
    {
        try
        {
            navigationIntent.Cancel();
        }
        catch (Exception exception)
        {
            RecordCancellationFailure(exception);
        }
    }

    private Exception? CancelActiveOperation()
    {
        CancellationTokenSource? active;
        lock (_operationSync)
        {
            _operationGeneration++;
            active = _activeOperation;
            _activeOperation = null;
        }
        Exception? cancellationFailure = null;
        try
        {
            active?.Cancel();
        }
        catch (Exception exception)
        {
            cancellationFailure = exception;
            RecordCancellationFailure(exception);
        }
        finally
        {
            IsBusy = false;
            RefreshCommand.NotifyCanExecuteChanged();
        }
        return cancellationFailure;
    }

    private Exception? CancelHistoryOperation()
    {
        CancellationTokenSource? active;
        lock (_operationSync)
        {
            _historyGeneration++;
            active = _historyOperation;
            _historyOperation = null;
        }
        bool clearTransientStatus = active is not null
            && (string.Equals(
                    HistoryStatusMessage,
                    _strings.Get(UiTextKey.ActivityHistoryLoading),
                    StringComparison.Ordinal)
                || string.Equals(
                    HistoryStatusMessage,
                    _strings.Get(UiTextKey.ActivityHistoryLoadingMore),
                    StringComparison.Ordinal));
        Exception? cancellationFailure = null;
        try
        {
            active?.Cancel();
        }
        catch (Exception exception)
        {
            cancellationFailure = exception;
            RecordCancellationFailure(exception);
        }
        finally
        {
            if (clearTransientStatus)
            {
                HistoryStatusMessage = HasHistorySnapshot
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.ActivityHistoryLoadedFormat),
                        HistoryRows.Count)
                    : _strings.Get(UiTextKey.ActivityHistoryPrompt);
            }
            IsHistoryBusy = false;
            NotifyHistoryCommands();
        }
        return cancellationFailure;
    }

    private void CompleteOperation(
        long generation,
        CancellationTokenSource operation)
    {
        bool updateBusy = false;
        TaskCompletionSource? completion;
        lock (_operationSync)
        {
            if (ReferenceEquals(_activeOperation, operation))
                _activeOperation = null;
            if (generation == _operationGeneration)
                updateBusy = true;
            _activityCompletions.Remove(
                generation,
                out completion);
        }
        operation.Dispose();
        completion?.TrySetResult();
        if (updateBusy)
        {
            IsBusy = false;
            RefreshCommand.NotifyCanExecuteChanged();
        }
    }

    private void CompleteHistoryOperation(
        long generation,
        CancellationTokenSource operation)
    {
        bool updateBusy = false;
        TaskCompletionSource? completion;
        lock (_operationSync)
        {
            if (ReferenceEquals(_historyOperation, operation))
                _historyOperation = null;
            if (generation == _historyGeneration)
                updateBusy = true;
            _historyCompletions.Remove(
                generation,
                out completion);
        }
        operation.Dispose();
        completion?.TrySetResult();
        if (updateBusy)
        {
            IsHistoryBusy = false;
            NotifyHistoryCommands();
        }
    }

    private void AbandonOperationStart(
        long generation,
        CancellationTokenSource operation,
        bool history)
    {
        TaskCompletionSource? completion;
        lock (_operationSync)
        {
            Dictionary<long, TaskCompletionSource> completions = history
                ? _historyCompletions
                : _activityCompletions;
            completions.Remove(generation, out completion);
            if (history)
            {
                if (ReferenceEquals(_historyOperation, operation))
                    _historyOperation = null;
            }
            else if (ReferenceEquals(_activeOperation, operation))
            {
                _activeOperation = null;
            }
        }
        operation.Dispose();
        completion?.TrySetResult();
    }

    private void RecordCancellationFailure(Exception exception)
    {
        lock (_operationSync)
        {
            _firstCancellationCallbackFailure ??= exception;
        }
    }

    private Exception? IncludeRecordedCancellationFailure(
        Exception? failure)
    {
        Exception? recorded;
        lock (_operationSync)
        {
            recorded = _firstCancellationCallbackFailure;
        }
        if (recorded is null)
            return failure;
        if (failure is null || ReferenceEquals(recorded, failure))
            return recorded;
        if (failure is AggregateException aggregate
            && aggregate.Flatten().InnerExceptions.Any(
                exception => ReferenceEquals(exception, recorded)))
        {
            return failure;
        }
        return new AggregateException(recorded, failure);
    }

    private void NotifyHistoryCommands()
    {
        RefreshHistoryCommand.NotifyCanExecuteChanged();
        LoadMoreHistoryCommand.NotifyCanExecuteChanged();
        LookupProcessingHistoryJobCommand.NotifyCanExecuteChanged();
        OpenHistoryLookupNewJobCommand.NotifyCanExecuteChanged();
        LoadMoreHistoryInboxItemAttemptsCommand
            .NotifyCanExecuteChanged();
    }

    private static Exception? CombineFailures(
        Exception? first,
        Exception? second)
    {
        if (first is null)
            return second;
        if (second is null)
            return first;
        return new AggregateException(first, second);
    }

    private string? FirstFailureCode(Exception? failure)
    {
        lock (_operationSync)
        {
            return failure is not null
                || _firstCancellationCallbackFailure is not null
                ? ActivityPageCloseCode.CancellationCallbackFailed
                : null;
        }
    }

    private static IReadOnlyList<string> ConfirmedResources(
        params IReadOnlyList<string>[] groups) =>
        Array.AsReadOnly(groups
            .SelectMany(group => group)
            .Distinct(StringComparer.Ordinal)
            .ToArray());
}
