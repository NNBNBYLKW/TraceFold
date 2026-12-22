using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Pages;

public sealed record InboxStateFilterOption(
    string Label,
    InboxItemState? State)
{
    public override string ToString() => Label;
}

public sealed partial class InboxViewModel
    : ObservableObject, IThumbnailPresentationShutdown
{
    private readonly IInboxQueryService _query;
    private readonly IInboxScanner _scanner;
    private readonly IInboxActivityNotifier _activity;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDebounceScheduler _activityDebounce;
    private readonly IPageRefreshLoop? _pageRefresh;
    private readonly IThumbnailPresentationLoader _thumbnailLoader;
    private readonly IBatchMetadataService _batchMetadata;
    private readonly IBatchMetadataDialogService _batchMetadataDialog;
    private readonly IBatchProcessingService _batchProcessing;
    private readonly IBatchIngestService _batchIngest;
    private readonly IBatchIngestConfirmationService _batchConfirmation;
    private readonly IIngestService _ingest;
    private readonly IIngestRecoveryService _recovery;
    private readonly IConflictQueryService _conflictQuery;
    private readonly IConflictResolutionService _conflictResolution;
    private readonly IConflictDialogService _conflictDialog;
    private readonly IProcessingCommandService? _processingCommands;
    private readonly IProcessingDiagnosticsService? _processingDiagnostics;
    private readonly IRecoveryRevealService? _recoveryReveal;
    private readonly IUiWriteGate? _uiWrites;
    private readonly IUiStringProvider _strings;
    private readonly DesktopSpaceIdentityPresentation _spaceIdentity;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly SemaphoreSlim _selectionGate = new(1, 1);
    private readonly object _activityReloadGate = new();
    private bool _hasLoaded;
    private bool _settingFilter;
    private bool _settingSelection;
    private CancellationTokenSource? _batchStopAfterCurrent;
    private HashSet<Guid> _batchIncompleteIds = [];
    private bool _batchIncompleteFilterEnabled;
    private long _batchFilterRevision;
    private string? _batchFilterMessage;
    private Guid[]? _batchIngestNoReadySelectionIds;
    private bool _settingBatchIngestNoReadyStatus;
    private CancellationTokenSource? _activityReload;
    private bool _activityReloadRequiresDetails;
    private string? _lastAutomaticRefreshError;
    private volatile bool _pageSessionActive;
    private long _pageSessionGeneration;
    private long _searchTargetGeneration;

    public InboxViewModel(
        IInboxQueryService query,
        IInboxScanner scanner,
        IInboxActivityNotifier activity,
        IUiDispatcher dispatcher,
        IDebounceScheduler activityDebounce,
        IMediaPreviewResolver previewResolver,
        InboxInspectorViewModel inspector,
        InboxSelectionViewModel selection,
        InboxBatchSummaryViewModel batchSummary,
        IUiStringProvider strings,
        DesktopSpaceIdentityPresentation spaceIdentity,
        IBatchMetadataService batchMetadata,
        IBatchMetadataDialogService batchMetadataDialog,
        IBatchProcessingService batchProcessing,
        IBatchIngestService batchIngest,
        IBatchIngestConfirmationService batchConfirmation,
        IIngestService ingest,
        IIngestRecoveryService recovery,
        IConflictQueryService conflictQuery,
        IConflictResolutionService conflictResolution,
        IConflictDialogService conflictDialog,
        IThumbnailPresentationLoader thumbnailLoader,
        IMediaOperationCoordinator previewOperations,
        IProcessingCommandService? processingCommands = null,
        IProcessingDiagnosticsService? processingDiagnostics = null,
        IRecoveryRevealService? recoveryReveal = null,
        IPageRefreshLoop? pageRefresh = null,
        IUiWriteGate? uiWrites = null)
    {
        _query = query;
        _scanner = scanner;
        _activity = activity;
        _dispatcher = dispatcher;
        _activityDebounce = activityDebounce;
        _pageRefresh = pageRefresh;
        _ = previewResolver;
        _thumbnailLoader = thumbnailLoader
            ?? throw new ArgumentNullException(nameof(thumbnailLoader));
        PreviewOperationCoordinator = previewOperations
            ?? throw new ArgumentNullException(nameof(previewOperations));
        Inspector = inspector;
        Selection = selection;
        BatchSummary = batchSummary;
        _strings = strings;
        _spaceIdentity = spaceIdentity
            ?? throw new ArgumentNullException(nameof(spaceIdentity));
        _batchMetadata = batchMetadata;
        _batchMetadataDialog = batchMetadataDialog;
        _batchProcessing = batchProcessing;
        _batchIngest = batchIngest;
        _batchConfirmation = batchConfirmation;
        _ingest = ingest;
        _recovery = recovery;
        _conflictQuery = conflictQuery;
        _conflictResolution = conflictResolution;
        _conflictDialog = conflictDialog;
        _processingCommands = processingCommands;
        _processingDiagnostics = processingDiagnostics;
        _recoveryReveal = recoveryReveal;
        _uiWrites = uiWrites;
        StateFilters =
        [
            new(strings.Get(UiTextKey.InboxFilterAll), null),
            new(strings.Get(UiTextKey.InboxFilterReady), InboxItemState.ReadyToTag),
            new(strings.Get(UiTextKey.InboxFilterRequiresProcessing),
                InboxItemState.RequiresProcessing),
            new(strings.Get(UiTextKey.InboxStatusQueued),
                InboxItemState.ProcessingQueued),
            new(strings.Get(UiTextKey.InboxStatusProcessing),
                InboxItemState.Processing),
            new(strings.Get(UiTextKey.InboxStatusInterrupted),
                InboxItemState.ProcessingInterrupted),
            new(strings.Get(UiTextKey.InboxFilterConflict),
                InboxItemState.ConflictBlocked),
            new(strings.Get(UiTextKey.InboxStatusSourceMissing),
                InboxItemState.SourceMissing),
            new(strings.Get(UiTextKey.InboxStatusFailed),
                InboxItemState.Failed)
        ];
        SelectedStateFilter = StateFilters[0];
    }

    public ObservableCollection<InboxCardViewModel> Items { get; } = [];

    public void ClearThumbnailPresentations()
    {
        foreach (InboxCardViewModel item in Items)
            item.ClearThumbnail();
    }

    public IReadOnlyList<InboxStateFilterOption> StateFilters { get; }

    public InboxInspectorViewModel Inspector { get; }

    public IMediaOperationCoordinator PreviewOperationCoordinator { get; }

    public InboxSelectionViewModel Selection { get; }

    public InboxBatchSummaryViewModel BatchSummary { get; }

    public Visibility BatchFilterVisibility =>
        _batchIncompleteIds.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ShowBatchIncompleteVisibility =>
        _batchIncompleteFilterEnabled ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ClearBatchIncompleteVisibility =>
        _batchIncompleteFilterEnabled ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BatchIngestStatusVisibility))]
    public partial string BatchIngestStatus { get; private set; } = string.Empty;

    public Visibility BatchIngestStatusVisibility =>
        string.IsNullOrWhiteSpace(BatchIngestStatus) ? Visibility.Collapsed : Visibility.Visible;

    public string BatchFilterStatus
    {
        get
        {
            if (_batchIncompleteIds.Count == 0)
                return string.Empty;
            if (_batchFilterMessage is not null)
                return _batchFilterMessage;
            if (_batchIncompleteFilterEnabled && Items.Count == 0)
                return _strings.Get(UiTextKey.InboxBatchFilterEmpty);

            return string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(_batchIncompleteFilterEnabled
                    ? UiTextKey.InboxBatchFilterAppliedFormat
                    : UiTextKey.InboxBatchFilterAvailableFormat),
                _batchIncompleteFilterEnabled ? Items.Count : _batchIncompleteIds.Count);
        }
    }

    public event EventHandler? GridItemsReplacing;

    public event EventHandler? GridItemsReplaced;

    public event EventHandler<InboxFocusRequest>? FocusRequested;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial InboxStateFilterOption SelectedStateFilter { get; set; }

    [ObservableProperty]
    public partial InboxCardViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InboxListStatus), nameof(InboxListStatusVisibility))]
    public partial string? InboxListProgress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InboxListStatus), nameof(InboxListStatusVisibility),
        nameof(RetryInboxListVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RetryInboxListCommand))]
    public partial bool NeedsInboxListRetry { get; private set; }

    private enum FilterReadState { Current, Reading, SaveFailed, ReadFailed }
    private FilterReadState _filterRead;
    private CancellationTokenSource? _filterQuery;

    private bool HasInboxFilters => !string.IsNullOrWhiteSpace(SearchText)
        || SelectedStateFilter?.State is not null;

    public bool IsInboxListCurrent => _pageSessionActive && _filterRead == FilterReadState.Current;

    public string InboxListStatus
    {
        get
        {
            if (!_pageSessionActive)
                return string.Empty;
            if (_filterRead == FilterReadState.Reading)
                return _strings.Get(UiTextKey.InboxFilterReading);
            if (_filterRead == FilterReadState.SaveFailed)
                return _strings.Get(UiTextKey.InboxFilterSaveFailed);
            if (_filterRead == FilterReadState.ReadFailed)
                return _strings.Get(UiTextKey.InboxFilterReadFailed);
            if (InboxListProgress is not null)
                return InboxListProgress;
            if (_readingSelection)
                return _strings.Get(UiTextKey.InboxReadingSelection);
            if (_selectionFailure is not null)
                return _selectionFailure;
            if (NeedsInboxListRetry)
                return _strings.Get(UiTextKey.InboxListReadFailed);
            if (HasInboxFilters)
                return Items.Count == 0
                    ? _strings.Get(UiTextKey.InboxFilterNoMatches)
                    : string.Format(CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.InboxFilterMatchesFormat), Items.Count);
            return Items.Count == 0 && !_batchIncompleteFilterEnabled
                ? _strings.Get(UiTextKey.InboxNoFiles)
                : string.Empty;
        }
    }

    public Visibility InboxListStatusVisibility =>
        InboxListStatus.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public Visibility RetryInboxListVisibility =>
        IsInboxListCurrent && NeedsInboxRead ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RetryInboxFilterVisibility =>
        _filterRead is FilterReadState.ReadFailed or FilterReadState.SaveFailed
            ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ClearInboxFiltersVisibility =>
        HasInboxFilters ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    public partial string ScanStatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string OperationMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool ProcessingAvailable { get; private set; } = true;

    [ObservableProperty]
    public partial Visibility InspectorVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility BatchSummaryVisibility { get; private set; } =
        Visibility.Collapsed;

    [ObservableProperty]
    public partial Visibility BatchBarVisibility { get; private set; } =
        Visibility.Collapsed;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _pageSessionGeneration);
        _pageSessionActive = true;
        InvalidateSelectionRead();
        _filterQuery?.Cancel();
        SetFilterReadState(FilterReadState.Current);
        InboxListProgress = null;
        NeedsInboxListRetry = false;
        ScanStatusMessage = string.Empty;
        if (IsBusy)
            BatchIngestStatus = string.Empty;
        if (_batchFilterMessage is not null)
        {
            _batchFilterMessage = null;
            OnPropertyChanged(nameof(BatchFilterStatus));
        }
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            if (!_hasLoaded)
            {
                _activity.Changed += OnInboxActivity;
                _hasLoaded = true;
            }

            if (_processingDiagnostics is not null)
            {
                ProcessingDiagnosticsDto diagnostic =
                    await _processingDiagnostics.CheckAsync(cancellationToken);
                ProcessingAvailable = diagnostic.Available;
            }

            await ReloadCardsAsync(cancellationToken);
            NotifyCommands();
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public async Task<bool> OpenSearchTargetAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        long searchTargetGeneration =
            Interlocked.Increment(ref _searchTargetGeneration);
        cancellationToken.ThrowIfCancellationRequested();
        if (inboxItemId == Guid.Empty)
            return false;

        await LoadAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _settingFilter = true;
        try
        {
            SearchText = string.Empty;
            SelectedStateFilter = StateFilters[0];
        }
        finally
        {
            _settingFilter = false;
        }

        ResetBatchIncompleteFilter();
        ClearSelectionForFilterChange();
        await ReloadCardsAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        InboxCardViewModel? target = Items.FirstOrDefault(
            item => item.Id == inboxItemId);
        if (target is null)
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await SelectAsync(target, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (SearchSelectionOwnership.StillOwns(
                    searchTargetGeneration,
                    Volatile.Read(ref _searchTargetGeneration),
                    inboxItemId,
                    SelectedItem?.Id,
                    Selection.SingleSelectedItem?.Id))
            {
                ClearSelectionForFilterChange();
                Inspector.Reset();
            }
            throw;
        }
        return Selection.SingleSelectedItem?.Id == inboxItemId
            && Inspector.InboxItemId == inboxItemId;
    }

    public async Task OpenSearchListingAsync(
        string query,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        Interlocked.Increment(ref _searchTargetGeneration);
        cancellationToken.ThrowIfCancellationRequested();
        await LoadAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _settingFilter = true;
        try
        {
            SearchText = query;
            SelectedStateFilter = StateFilters[0];
        }
        finally
        {
            _settingFilter = false;
        }

        ResetBatchIncompleteFilter();
        ClearSelectionForFilterChange();
        await ReloadCardsAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public void StartAutomaticRefresh() =>
        _pageRefresh?.Start(AutomaticRefreshOnlyAsync);

    public async Task StopPageSessionAsync()
    {
        _pageSessionActive = false;
        Interlocked.Increment(ref _pageSessionGeneration);
        RetryInboxListCommand.Cancel();
        InvalidateSelectionRead();
        _filterQuery?.Cancel();
        SetFilterReadState(FilterReadState.Current);
        InboxListProgress = null;
        NeedsInboxListRetry = false;
        ScanStatusMessage = string.Empty;
        RefreshCommand.NotifyCanExecuteChanged();
        BatchIngestStatus = string.Empty;
        BatchIngestCommand.NotifyCanExecuteChanged();
        _batchFilterMessage = null;
        NotifyBatchFilter();
        CancelPendingActivityReload();
        if (_pageRefresh is not null)
        {
            await _pageRefresh.StopAsync();
        }
    }

    public async Task ApplyFiltersAsync(CancellationToken cancellationToken) =>
        await ReloadCardsAsync(cancellationToken);

    public Task SelectAsync(
        InboxCardViewModel? item,
        CancellationToken cancellationToken) =>
        SelectManyAsync(
            item is null ? [] : [item],
            cancellationToken);

    public async Task SelectManyAsync(
        IReadOnlyList<InboxCardViewModel> items,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (!IsInboxListCurrent)
            return;
        long session = Volatile.Read(ref _pageSessionGeneration);
        long revision = _batchFilterRevision;
        long intent = ++_selectionIntent;
        ResetInboxItemStatus();
        await _selectionGate.WaitAsync(cancellationToken);
        try
        {
            if (intent != _selectionIntent || !IsPageSessionCurrent(session)
                || revision != _batchFilterRevision || !IsInboxListCurrent)
                return;
            Selection.ReplaceFromGrid(items, Items);
            ClearBatchIngestNoReadyStatusIfStale();
            await PresentSelectionAsync(cancellationToken);
        }
        finally
        {
            _selectionGate.Release();
        }
    }

    public async Task SelectManySafeAsync(
        IReadOnlyList<InboxCardViewModel> items,
        CancellationToken cancellationToken)
    {
        long session = Volatile.Read(ref _pageSessionGeneration);
        long intent = Interlocked.Increment(ref _searchTargetGeneration);
        try
        {
            await SelectManyAsync(items, cancellationToken);
        }
        catch (Exception)
        {
            if (IsPageSessionCurrent(session) && !cancellationToken.IsCancellationRequested
                && intent == Volatile.Read(ref _searchTargetGeneration))
            {
                OperationMessage = _strings.Get(UiTextKey.InboxDetailsReadFailed);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanBatchEditMetadata))]
    private async Task BatchEditMetadataAsync(CancellationToken cancellationToken)
    {
        if (!CanBatchEditMetadata())
        {
            return;
        }

        IsBusy = true;
        try
        {
            IReadOnlyList<InboxSelectionEntry> selection = Selection.Capture();
            BatchMetadataEditorDto? editor = await _batchMetadata.PrepareAsync(
                selection,
                cancellationToken);
            if (editor is null)
            {
                OperationMessage = _strings.Get(
                    UiTextKey.InboxSelectionChanged);
                await ReloadCardsAsync(cancellationToken);
                return;
            }

            BatchMetadataDialogResult dialogResult =
                await _batchMetadataDialog.ShowAsync(
                    editor,
                    selection,
                    async (command, token) =>
                    {
                        await using IMediaOperationLease? write =
                            _uiWrites?.Begin(token);
                        return await _batchMetadata.ApplyAsync(command, token);
                    },
                    cancellationToken);
            FocusRequested?.Invoke(
                this,
                new InboxFocusRequest(InboxFocusTarget.List));
            if (dialogResult.Applied && dialogResult.Result is not null)
            {
                OperationMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.InboxBatchMetadataUpdatedFormat),
                    dialogResult.Result.ChangedCount,
                    dialogResult.Result.UnchangedCount);
                await ReloadCardsAsync(cancellationToken);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanBatchStartProcessing))]
    private async Task BatchStartProcessingAsync(CancellationToken cancellationToken)
    {
        if (!CanBatchStartProcessing())
        {
            return;
        }

        IsBusy = true;
        try
        {
            BatchProcessingResult result = await _batchProcessing.StartAsync(
                Selection.Capture(),
                cancellationToken);
            OperationMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.InboxBatchProcessingSummaryFormat),
                Count(result, BatchProcessingItemOutcome.Queued),
                Count(result, BatchProcessingItemOutcome.AlreadyActive),
                Count(result, BatchProcessingItemOutcome.NotRequired),
                Count(result, BatchProcessingItemOutcome.NeedsAttention));
            await ReloadCardsAsync(cancellationToken);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanBatchIngest))]
    private async Task BatchIngestAsync(CancellationToken cancellationToken)
    {
        if (!CanBatchIngest())
            return;

        long session = Volatile.Read(ref _pageSessionGeneration);
        long revision = Selection.Revision;
        bool submitted = false;
        bool Current() => IsPageSessionCurrent(session);
        IsBusy = true;
        try
        {
            BatchIngestStatus = _strings.Get(UiTextKey.InboxBatchReviewBusy);
            var selection = Selection.Capture();
            bool ReviewCurrent() => Current()
                && !cancellationToken.IsCancellationRequested
                && Selection.Revision == revision
                && Selection.Capture().SequenceEqual(selection);

            var read = await _batchIngest.PreviewAsync(selection, cancellationToken);
            if (!Current())
                return;
            cancellationToken.ThrowIfCancellationRequested();
            var preview = new BatchIngestPreviewDto(Array.AsReadOnly(read.Items.ToArray()));
            if (!ReviewCurrent() || !MatchesBatchSelection(selection, preview))
            {
                BatchIngestStatus = _strings.Get(UiTextKey.InboxBatchReviewChanged);
                return;
            }

            bool confirmed = await _batchConfirmation.ConfirmAsync(preview, cancellationToken);
            if (!Current())
                return;
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReviewCurrent())
            {
                BatchIngestStatus = _strings.Get(UiTextKey.InboxBatchReviewChanged);
                return;
            }
            if (!confirmed || preview.ReadyCount == 0)
            {
                if (preview.ReadyCount == 0)
                    SetBatchIngestNoReadyStatus(selection);
                else
                    BatchIngestStatus = string.Empty;
                return;
            }

            // A later change may remove eligibility, but can never add a file to this approval.
            var ready = selection.Where((_, i) =>
                preview.Items[i].Category == BatchIngestPreviewCategory.Ready).ToArray();
            using var stop = new CancellationTokenSource();
            _batchStopAfterCurrent = stop;
            var progress = new Progress<BatchIngestProgress>(value =>
            {
                if (ReferenceEquals(_batchStopAfterCurrent, stop)
                    && BatchSummary.IsIngestRunning && Current())
                    BatchSummary.Report(value);
            });
            _batchIncompleteIds.Clear();
            ResetBatchIncompleteFilter();
            BatchSummary.BeginIngest(ready.Length);
            BatchIngestStatus = string.Empty;
            StopBatchIngestCommand.NotifyCanExecuteChanged();
            if (!ReviewCurrent())
            {
                if (Current())
                    BatchIngestStatus = _strings.Get(UiTextKey.InboxBatchReviewChanged);
                return;
            }

            submitted = true;
            var executed = await _batchIngest.ExecuteAsync(
                ready, progress, stop.Token, cancellationToken);
            if (!Current())
                return;

            BatchIngestResult? result = CompleteReviewedBatch(preview, executed);
            if (result is null)
            {
                BatchIngestStatus = _strings.Get(UiTextKey.InboxBatchResultUnknown);
                return;
            }
            BatchSummary.Complete(result);
            _batchIncompleteIds = result.Items
                .Where(item => item.Outcome != BatchIngestItemOutcome.Completed)
                .Select(item => item.InboxItemId)
                .ToHashSet();
            string summary = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.InboxBatchIngestSummaryFormat),
                BatchSummary.CompletedCount,
                _batchIncompleteIds.Count);
            if (result.StoppedByUser)
                summary += " " + _strings.Get(UiTextKey.InboxBatchStopped);
            BatchIngestStatus = OperationMessage = summary;
            NotifyBatchFilter();

            bool keepSelection = Selection.Revision == revision;
            try
            {
                await ReloadCardsAsync(cancellationToken);
                if (!Current() || cancellationToken.IsCancellationRequested || !keepSelection)
                    return;
                if (Selection.SelectedIds.Except(selection.Select(entry => entry.InboxItemId)).Any())
                    return;
                Selection.Retain(_batchIncompleteIds);
                ReapplyGridSelection();
                await PresentSelectionAsync(cancellationToken);
            }
            catch (Exception)
            {
                if (Current() && !cancellationToken.IsCancellationRequested)
                {
                    BatchIngestStatus = OperationMessage =
                        summary + " " + _strings.Get(UiTextKey.InboxBatchRefreshFailed);
                }
                return;
            }

            if (!Current() || cancellationToken.IsCancellationRequested)
                return;
            BatchIngestItemResult? firstIncomplete = result.Items
                .FirstOrDefault(item => item.Outcome != BatchIngestItemOutcome.Completed);
            FocusRequested?.Invoke(
                this,
                firstIncomplete is null
                    ? new InboxFocusRequest(InboxFocusTarget.Title)
                    : new InboxFocusRequest(InboxFocusTarget.Item, firstIncomplete.InboxItemId));
        }
        catch (Exception)
        {
            if (Current() && (!submitted || !BatchSummary.HasFinalResult))
            {
                BatchIngestStatus = submitted
                    ? _strings.Get(UiTextKey.InboxBatchResultUnknown)
                    : cancellationToken.IsCancellationRequested
                        ? string.Empty
                        : _strings.Get(UiTextKey.InboxBatchReviewFailed);
            }
        }
        finally
        {
            _batchStopAfterCurrent = null;
            if (BatchSummary.IsIngestRunning)
                BatchSummary.EndIngest();
            IsBusy = false;
            StopBatchIngestCommand.NotifyCanExecuteChanged();
        }
    }

    private void SetBatchIngestNoReadyStatus(
        IReadOnlyList<InboxSelectionEntry> selection)
    {
        _settingBatchIngestNoReadyStatus = true;
        try
        {
            BatchIngestStatus = _strings.Get(UiTextKey.InboxBatchNoReady);
        }
        finally
        {
            _settingBatchIngestNoReadyStatus = false;
        }
        _batchIngestNoReadySelectionIds = selection
            .Select(entry => entry.InboxItemId)
            .OrderBy(id => id)
            .ToArray();
    }

    private void ClearBatchIngestNoReadyStatusIfStale(bool force = false)
    {
        if (_batchIngestNoReadySelectionIds is not Guid[] selectionIds)
            return;
        if (!force && Selection.SelectedIds
                .ToHashSet()
                .SetEquals(selectionIds))
            return;

        _batchIngestNoReadySelectionIds = null;
        if (string.Equals(
                BatchIngestStatus,
                _strings.Get(UiTextKey.InboxBatchNoReady),
                StringComparison.Ordinal))
        {
            BatchIngestStatus = string.Empty;
        }
    }

    private static bool MatchesBatchSelection(
        IReadOnlyList<InboxSelectionEntry> selection, BatchIngestPreviewDto preview) =>
        selection.Count == preview.Items.Count
        && selection.Zip(preview.Items).All(pair =>
            pair.First.InboxItemId != Guid.Empty
            && pair.First.InboxItemId == pair.Second.InboxItemId
            && pair.First.Ordinal == pair.Second.Ordinal
            && Enum.IsDefined(pair.Second.Category));

    private static BatchIngestResult? CompleteReviewedBatch(
        BatchIngestPreviewDto preview, BatchIngestResult executed)
    {
        if (preview.ReadyCount != executed.Items.Count)
            return null;

        var items = new List<BatchIngestItemResult>(preview.Items.Count);
        int next = 0;
        foreach (var row in preview.Items)
        {
            if (row.Category == BatchIngestPreviewCategory.Ready)
            {
                var receipt = executed.Items[next++];
                if (receipt.InboxItemId != row.InboxItemId
                    || receipt.Ordinal != row.Ordinal || !Enum.IsDefined(receipt.Outcome))
                    return null;
                items.Add(receipt);
                continue;
            }

            // Keep preview-only rows in the summary without sending them to the writer.
            var outcome = row.Category switch
            {
                BatchIngestPreviewCategory.RequiresProcessing => BatchIngestItemOutcome.RequiresProcessing,
                BatchIngestPreviewCategory.ConflictBlocked => BatchIngestItemOutcome.ConflictBlocked,
                BatchIngestPreviewCategory.RecoveryBlocked => BatchIngestItemOutcome.RecoveryBlocked,
                _ => BatchIngestItemOutcome.ChangedOrInvalid
            };
            items.Add(new BatchIngestItemResult(row.InboxItemId, row.Ordinal, outcome, null));
        }
        return new BatchIngestResult(items, executed.StoppedByUser);
    }

    [RelayCommand(CanExecute = nameof(CanStopBatchIngest))]
    private void StopBatchIngest()
    {
        if (!CanStopBatchIngest())
            return;
        _batchStopAfterCurrent!.Cancel();
        BatchIngestStatus = _strings.Get(UiTextKey.InboxBatchStopRequested);
        StopBatchIngestCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanShowBatchIncompleteOnly))]
    private Task ShowBatchIncompleteOnlyAsync(CancellationToken cancellationToken) =>
        ChangeBatchFilterAsync(true, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanClearBatchIncompleteFilter))]
    private Task ClearBatchIncompleteFilterAsync(CancellationToken cancellationToken) =>
        ChangeBatchFilterAsync(false, cancellationToken);

    private async Task ChangeBatchFilterAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (!CanChangeBatchFilter() || enabled == _batchIncompleteFilterEnabled)
            return;

        long revision = ++_batchFilterRevision;
        long session = Volatile.Read(ref _pageSessionGeneration);
        bool Current() => IsPageSessionCurrent(session)
            && revision == _batchFilterRevision;

        string? failure = null;
        IsBusy = true;
        try
        {
            CancelPendingActivityReload();
            _batchFilterMessage = _strings.Get(UiTextKey.InboxBatchFilterLoading);
            OnPropertyChanged(nameof(BatchFilterStatus));
            if (Inspector.Metadata.HasPendingChanges)
                await Inspector.Metadata.FlushAsync(cancellationToken);
            if (Current() && !cancellationToken.IsCancellationRequested)
            {
                await ReloadCardsCoreAsync(cancellationToken, requestedBatchFilter: enabled);
                if (Current() && !cancellationToken.IsCancellationRequested
                    && _batchIncompleteFilterEnabled != enabled)
                {
                    failure = _strings.Get(UiTextKey.InboxBatchFilterSavePending);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (MetadataFlushFailedException)
        {
            failure = _strings.Get(UiTextKey.InboxBatchFilterSavePending);
        }
        catch (Exception)
        {
            failure = _strings.Get(UiTextKey.InboxBatchFilterFailed);
        }
        finally
        {
            if (Current())
                _batchFilterMessage = cancellationToken.IsCancellationRequested ? null : failure;
            IsBusy = false;
            NotifyBatchFilter();
        }
    }

    private void ResetBatchIncompleteFilter()
    {
        _batchFilterRevision++;
        _batchIncompleteFilterEnabled = false;
        _batchFilterMessage = null;
        NotifyBatchFilter();
        ClearInboxFiltersCommand.NotifyCanExecuteChanged();
    }

    private void NotifyBatchFilter()
    {
        OnPropertyChanged(nameof(BatchFilterVisibility));
        OnPropertyChanged(nameof(ShowBatchIncompleteVisibility));
        OnPropertyChanged(nameof(ClearBatchIncompleteVisibility));
        OnPropertyChanged(nameof(BatchFilterStatus));
        ShowBatchIncompleteOnlyCommand.NotifyCanExecuteChanged();
        ClearBatchIncompleteFilterCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync(CancellationToken cancellationToken) =>
        RefreshInboxAsync(scan: true, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRetryInboxList))]
    private Task RetryInboxListAsync(CancellationToken cancellationToken) =>
        RefreshInboxAsync(scan: false, cancellationToken);

    private async Task RefreshInboxAsync(bool scan, CancellationToken cancellationToken)
    {
        if (!CanRefresh() || (!scan && !NeedsInboxRead))
            return;

        // A refresh starts a new review intent even when the row sequence is unchanged.
        DismissMissingReview();
        long session = Volatile.Read(ref _pageSessionGeneration);
        bool Current() => IsPageSessionCurrent(session) && !cancellationToken.IsCancellationRequested;
        IsRefreshing = true;
        try
        {
            ScanResult? result = null;
            if (scan)
            {
                InboxListProgress = _strings.Get(UiTextKey.InboxScanRunning);
                try
                {
                    await using IMediaOperationLease? write = _uiWrites?.Begin(cancellationToken);
                    result = await _scanner.ScanAsync(ScanTrigger.Manual, cancellationToken);
                }
                catch (Exception)
                {
                    if (Current())
                        ScanStatusMessage = _strings.Get(UiTextKey.InboxScanFailed);
                    return;
                }

                if (!Current())
                    return;
                // A completed scan is authoritative even when projecting the list fails.
                ScanStatusMessage = ScanMessage(result, contentChanged: true);
            }

            if (!IsInboxListCurrent)
                return;
            long revision = _batchFilterRevision;
            InboxListProgress = _strings.Get(UiTextKey.InboxListReading);
            try
            {
                bool changed = await ReloadCardsAsync(cancellationToken);
                if (Current() && revision == _batchFilterRevision && result is not null
                    && !changed && !NeedsInboxRead)
                    ScanStatusMessage = ScanMessage(result, contentChanged: false);
            }
            catch (Exception)
            {
                if (Current() && revision == _batchFilterRevision)
                    NeedsInboxListRetry = true;
            }
        }
        finally
        {
            if (IsPageSessionCurrent(session))
                InboxListProgress = null;
            IsRefreshing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanIngest))]
    private async Task IngestAsync(CancellationToken cancellationToken)
    {
        InboxCardViewModel? selected = SelectedItem;
        if (selected is null || !CanIngest())
        {
            return;
        }

        long pageGeneration = Volatile.Read(ref _pageSessionGeneration);
        long selectionIntent = Volatile.Read(ref _selectionIntent);
        Guid inboxItemId = selected.Id;
        IsBusy = true;
        try
        {
            await Inspector.Metadata.FlushAsync(cancellationToken);
            if (!IsOperationTargetCurrent(
                    selected,
                    inboxItemId,
                    pageGeneration,
                    selectionIntent))
            {
                return;
            }

            IngestResult result = await _ingest.IngestAsync(
                inboxItemId,
                cancellationToken);
            if (!IsOperationTargetCurrent(
                    selected,
                    inboxItemId,
                    pageGeneration,
                    selectionIntent))
            {
                return;
            }

            OperationMessage = IngestMessage(result);
            if (result.Outcome == IngestOutcome.ConflictBlocked)
            {
                await ShowConflictAsync(
                    inboxItemId,
                    result.ConflictCaseId,
                    cancellationToken);
                return;
            }

            if (result.Outcome == IngestOutcome.Completed)
            {
                await SelectAsync(null, cancellationToken);
            }

            await ReloadCardsAsync(cancellationToken);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanResolveConflict))]
    private async Task ResolveConflictAsync(CancellationToken cancellationToken)
    {
        InboxCardViewModel? selected = SelectedItem;
        if (selected is null || !CanResolveConflict())
        {
            return;
        }

        IsBusy = true;
        try
        {
            await ShowConflictAsync(
                selected.Id,
                expectedConflictCaseId: null,
                cancellationToken);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearMissing))]
    private Task ClearMissingAsync(CancellationToken cancellationToken) =>
        BeginMissingReviewAsync(cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private async Task RetryAsync(CancellationToken cancellationToken)
    {
        InboxCardViewModel? selected = SelectedItem;
        if (selected is null || !CanRetry())
        {
            return;
        }

        IsBusy = true;
        try
        {
            RecoveryResult result;
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                result = await _recovery.RetryAsync(
                    selected.Id,
                    cancellationToken);
            }

            OperationMessage = result.Succeeded
                ? _strings.Get(UiTextKey.InboxRecoveryCheckCompleted)
                : _strings.Get(UiTextKey.InboxRecoveryRetryUnsafe);
            await ReloadCardsAsync(cancellationToken);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRecheckRecovery))]
    private Task RecheckRecoveryAsync(CancellationToken cancellationToken) =>
        RunRecoveryAsync(
            CanRecheckRecovery(),
            (itemId, token) => _recovery.RetryAsync(itemId, token),
            _strings.Get(UiTextKey.InboxRecoveryCheckCompleted),
            cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRetryCleanup))]
    private Task RetryCleanupAsync(CancellationToken cancellationToken) =>
        RunRecoveryAsync(
            CanRetryCleanup(),
            (itemId, token) => _recovery.RetryCleanupAsync(itemId, token),
            _strings.Get(UiTextKey.InboxCleanupRetryCompleted),
            cancellationToken,
            FormatCleanupRetryFailure);

    [RelayCommand(CanExecute = nameof(CanOpenRecoveryLocation))]
    private async Task OpenRecoveryLocationAsync(CancellationToken cancellationToken)
    {
        InboxCardViewModel? selected = SelectedItem;
        if (selected is null || !CanOpenRecoveryLocation() || _recoveryReveal is null)
        {
            return;
        }

        bool revealed = await _recoveryReveal.RevealAsync(
            selected.Id,
            cancellationToken);
        OperationMessage = revealed
            ? _strings.Get(UiTextKey.InboxRecoveryLocationOpened)
            : _strings.Get(UiTextKey.InboxRecoveryLocationUnavailable);
    }

    [RelayCommand(CanExecute = nameof(CanStartProcessing))]
    private Task StartProcessingAsync(CancellationToken cancellationToken) =>
        RunProcessingAsync(
            CanStartProcessing(),
            (itemId, token) => _processingCommands!.StartAsync(itemId, token),
            cancellationToken);

    [RelayCommand(CanExecute = nameof(CanCancelProcessing))]
    private Task CancelProcessingAsync(CancellationToken cancellationToken) =>
        RunProcessingAsync(
            CanCancelProcessing(),
            (itemId, token) => _processingCommands!.CancelQueuedAsync(itemId, token),
            cancellationToken);

    [RelayCommand(CanExecute = nameof(CanStopProcessing))]
    private Task StopProcessingAsync(CancellationToken cancellationToken) =>
        RunProcessingAsync(
            CanStopProcessing(),
            (itemId, token) => _processingCommands!.StopAsync(itemId, token),
            cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRetryProcessing))]
    private Task RetryProcessingAsync(CancellationToken cancellationToken) =>
        RunProcessingAsync(
            CanRetryProcessing(),
            (itemId, token) => _processingCommands!.RetryAsync(itemId, token),
            cancellationToken);

    partial void OnSearchTextChanged(string value)
    {
        if (!_settingFilter && _pageSessionActive)
            _ = ApplyFilterChangeSafeAsync();
    }

    partial void OnSelectedStateFilterChanged(InboxStateFilterOption value)
    {
        if (!_settingFilter && _pageSessionActive)
            _ = ApplyFilterChangeSafeAsync();
    }

    private bool CanClearInboxFilters() =>
        _pageSessionActive && HasInboxFilters && !IsBusy && !IsRefreshing;

    [RelayCommand(CanExecute = nameof(CanClearInboxFilters))]
    private async Task ClearInboxFiltersAsync()
    {
        if (!CanClearInboxFilters())
            return;

        _settingFilter = true;
        try
        {
            SearchText = string.Empty;
            SelectedStateFilter = StateFilters[0];
        }
        finally
        {
            _settingFilter = false;
        }

        await ApplyFilterChangeSafeAsync();
    }

    private bool CanRetryInboxFilter() => _pageSessionActive && !IsBusy && !IsRefreshing
        && _filterRead is FilterReadState.ReadFailed or FilterReadState.SaveFailed;

    [RelayCommand(CanExecute = nameof(CanRetryInboxFilter))]
    private Task RetryInboxFilterAsync() =>
        CanRetryInboxFilter() ? ApplyFilterChangeSafeAsync() : Task.CompletedTask;

    partial void OnSelectedItemChanged(InboxCardViewModel? value)
    {
        if (!_settingSelection)
        {
            Interlocked.Increment(ref _searchTargetGeneration);
            _ = SelectSafeAsync(value);
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        NotifyCommands();
    }

    partial void OnBatchIngestStatusChanged(string value)
    {
        _ = value;
        if (!_settingBatchIngestNoReadyStatus)
            _batchIngestNoReadySelectionIds = null;
    }

    partial void OnNeedsInboxListRetryChanged(bool value)
    {
        _ = value;
        NotifyCommands();
    }

    partial void OnIsRefreshingChanged(bool value)
    {
        _ = value;
        NotifyCommands();
    }

    private Task<bool> ReloadCardsAsync(
        CancellationToken cancellationToken,
        bool forceSelectedDetails = false)
    {
        CancelPendingActivityReload();
        return ReloadCardsCoreAsync(
            cancellationToken,
            forceSelectedDetails);
    }

    private async Task<bool> ReloadCardsCoreAsync(
        CancellationToken cancellationToken,
        bool forceSelectedDetails = false,
        bool skipIfUnavailable = false,
        bool? requestedBatchFilter = null)
    {
        long session = Volatile.Read(ref _pageSessionGeneration);
        long revision = _batchFilterRevision;
        bool Current() => IsPageSessionCurrent(session)
            && revision == _batchFilterRevision
            && !cancellationToken.IsCancellationRequested;

        if (skipIfUnavailable)
        {
            bool entered = await _reloadGate.WaitAsync(
                TimeSpan.Zero,
                cancellationToken);
            if (!entered)
            {
                return false;
            }
        }
        else
        {
            await _reloadGate.WaitAsync(cancellationToken);
        }

        try
        {
            if (!Current())
                return false;
            bool incompleteOnly = requestedBatchFilter ?? _batchIncompleteFilterEnabled;
            IReadOnlyList<InboxCardDto> cards = await _query.SearchAsync(
                new InboxQuery(
                    string.IsNullOrWhiteSpace(SearchText) ? null : SearchText,
                    SelectedStateFilter?.State),
                cancellationToken);
            if (!Current())
                return false;

            var existingById = Items.ToDictionary(item => item.Id);
            var items = new List<InboxCardViewModel>(cards.Count);
            var updates = new List<(InboxCardViewModel Item, InboxCardDto Card, ImageSource? Thumbnail)>();
            bool anyCardChanged = false;
            foreach (InboxCardDto card in cards)
            {
                // Restrict membership before reusing an unchanged row or loading a thumbnail.
                if (incompleteOnly && !_batchIncompleteIds.Contains(card.Id))
                    continue;

                existingById.TryGetValue(card.Id, out InboxCardViewModel? existing);
                if (existing is not null && existing.Card == card)
                {
                    items.Add(existing);
                    continue;
                }

                ImageSource? thumbnail = await ResolveThumbnailAsync(card, cancellationToken);
                if (!Current())
                    return false;

                anyCardChanged = true;
                if (existing is not null)
                    updates.Add((existing, card, thumbnail));
                items.Add(existing ?? new InboxCardViewModel(card, _strings, thumbnail));
            }

            if (!Current()
                || (requestedBatchFilter.HasValue && Inspector.Metadata.HasPendingChanges))
            {
                return false;
            }

            Guid? selectedId = Selection.SingleSelectedItem?.Id;
            Guid[] selectedIdsBefore = Selection.SelectedIds.ToArray();
            bool selectedCardChanged = false;
            foreach (var (item, card, thumbnail) in updates)
            {
                item.Update(card, thumbnail);
                selectedCardChanged |= selectedId == card.Id;
            }
            _batchIncompleteFilterEnabled = incompleteOnly;
            bool structureChanged = false;
            bool selectionChanged = false;
            if (!Items.SequenceEqual(items))
            {
                GridItemsReplacing?.Invoke(this, EventArgs.Empty);
                try
                {
                    structureChanged = StableCollectionUpdater.ApplyById(
                        Items,
                        items,
                        item => item.Id);
                    DismissMissingReview();
                    Selection.Reconcile(Items);
                    ClearBatchIngestNoReadyStatusIfStale();
                    selectionChanged = !selectedIdsBefore.SequenceEqual(
                        Selection.SelectedIds);
                    SetSelectedItem(Selection.SingleSelectedItem);
                    NotifyCommands();
                }
                finally
                {
                    GridItemsReplaced?.Invoke(this, EventArgs.Empty);
                }
            }

            if (structureChanged && _batchIncompleteFilterEnabled)
                OnPropertyChanged(nameof(BatchFilterStatus));
            if (anyCardChanged)
            {
                NotifyCommands();
            }

            if (forceSelectedDetails
                || (NeedsInboxRead && Selection.HasSelection)
                || (Selection.SingleSelectedItem is { } selected && Inspector.InboxItemId != selected.Id)
                || selectedCardChanged
                || selectionChanged)
            {
                await PresentSelectionAsync(
                    cancellationToken,
                    forceSingleReload: true,
                    forceMetadataReload: forceSelectedDetails
                        || NeedsInboxListRetry
                        || selectedCardChanged);
            }

            if (Current())
            {
                NeedsInboxListRetry = false;
                NotifyInboxFilterResults();
            }
            return structureChanged || anyCardChanged;
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    private async Task<ImageSource?> ResolveThumbnailAsync(
        InboxCardDto card,
        CancellationToken cancellationToken)
    {
        if (card.MediaKind != MediaKind.Image)
        {
            return null;
        }

        try
        {
            return await _thumbnailLoader.LoadAsync(
                new MetadataOwner(MetadataOwnerKind.InboxItem, card.Id),
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (PreviewNotRegisteredException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task ReloadCardsSafeAsync()
    {
        try
        {
            await ReloadCardsAsync(CancellationToken.None);
        }
        catch (Exception error)
        {
            OperationMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.InboxListRefreshFailedFormat),
                error.Message);
        }
    }

    private async Task ApplyFilterChangeSafeAsync()
    {
        CancelPendingActivityReload();
        Interlocked.Increment(ref _searchTargetGeneration);
        ResetBatchIncompleteFilter();
        _filterQuery?.Cancel();
        using var request = new CancellationTokenSource();
        _filterQuery = request;
        long session = Volatile.Read(ref _pageSessionGeneration);
        long revision = _batchFilterRevision;
        bool Current() => IsPageSessionCurrent(session)
            && revision == _batchFilterRevision && !request.IsCancellationRequested;

        NeedsInboxListRetry = false;
        SetFilterReadState(FilterReadState.Reading);
        ClearSelectionForFilterChange();
        bool saved = false;
        try
        {
            // Replacing a query may stop the read, never a save already in progress.
            await Inspector.Metadata.FlushAsync(CancellationToken.None);
            if (!Current())
                return;
            if (Inspector.Metadata.HasPendingChanges)
            {
                SetFilterReadState(FilterReadState.SaveFailed);
                return;
            }

            saved = true;
            Inspector.Reset();
            await ReloadCardsAsync(request.Token);
            if (Current())
                SetFilterReadState(FilterReadState.Current);
        }
        catch (Exception)
        {
            if (Current())
                SetFilterReadState(saved ? FilterReadState.ReadFailed : FilterReadState.SaveFailed);
        }
        finally
        {
            if (ReferenceEquals(_filterQuery, request))
                _filterQuery = null;
        }
    }

    private void SetFilterReadState(FilterReadState state)
    {
        _filterRead = state;
        OnPropertyChanged(nameof(IsInboxListCurrent));
        OnPropertyChanged(nameof(RetryInboxListVisibility));
        OnPropertyChanged(nameof(RetryInboxFilterVisibility));
        NotifyInboxFilterResults();
        NotifyCommands();
    }

    private void NotifyInboxFilterResults()
    {
        OnPropertyChanged(nameof(InboxListStatus));
        OnPropertyChanged(nameof(InboxListStatusVisibility));
        OnPropertyChanged(nameof(ClearInboxFiltersVisibility));
    }

    private Task AutomaticRefreshOnlyAsync(CancellationToken cancellationToken) =>
        _dispatcher.InvokeAsync(
            () => AutomaticRefreshOnUiAsync(cancellationToken));

    private async Task AutomaticRefreshOnUiAsync(CancellationToken cancellationToken)
    {
        if (!IsInboxListCurrent
            || IsBusy
            || IsRefreshing
            || Inspector.Metadata.HasPendingChanges)
        {
            return;
        }

        try
        {
            await ReloadCardsCoreAsync(
                cancellationToken,
                skipIfUnavailable: true);
            if (_lastAutomaticRefreshError is not null
                && StringComparer.Ordinal.Equals(
                    OperationMessage,
                    _lastAutomaticRefreshError))
            {
                OperationMessage = string.Empty;
            }

            _lastAutomaticRefreshError = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            string message = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.InboxAutomaticRefreshFailedFormat),
                error.Message);
            if (!StringComparer.Ordinal.Equals(
                _lastAutomaticRefreshError,
                message))
            {
                OperationMessage = message;
                _lastAutomaticRefreshError = message;
            }

            throw;
        }
    }

    private async Task SelectSafeAsync(InboxCardViewModel? item)
    {
        await SelectManySafeAsync(
            item is null ? [] : [item],
            CancellationToken.None);
    }

    private long _selectionIntent;
    private long _presentation;
    private bool _readingSelection;
    private string? _selectionFailure;

    private bool NeedsInboxRead => NeedsInboxListRetry || _selectionFailure is not null;

    private bool HasVerifiedSingle => IsInboxListCurrent && !_readingSelection
        && _selectionFailure is null && SelectedItem is { } selected
        && ReferenceEquals(Selection.SingleSelectedItem, selected)
        && Inspector.InboxItemId == selected.Id
        && Inspector.Metadata.Owner is { Kind: MetadataOwnerKind.InboxItem } owner
        && owner.Id == selected.Id;

    private void SetSelectionReadState(bool reading, string? failure = null)
    {
        if (reading)
            DismissMissingReview();
        _readingSelection = reading;
        _selectionFailure = failure;
        OnPropertyChanged(nameof(RetryInboxListVisibility));
        NotifyInboxFilterResults();
        UpdateSelectionVisibility();
        NotifyCommands();
    }

    private void InvalidateSelectionRead()
    {
        _selectionIntent++;
        _presentation++;
        ClearBatchIngestNoReadyStatusIfStale(force: true);
        ResetInboxItemStatus();
        SetSelectionReadState(false);
    }

    private async Task PresentSelectionAsync(
        CancellationToken cancellationToken,
        bool forceSingleReload = false,
        bool forceMetadataReload = false)
    {
        long session = Volatile.Read(ref _pageSessionGeneration);
        long intent = _selectionIntent;
        long presentation = ++_presentation;
        InboxCardViewModel? single = Selection.SingleSelectedItem;
        bool Current() => presentation == _presentation && intent == _selectionIntent
            && IsPageSessionCurrent(session) && !cancellationToken.IsCancellationRequested
            && ReferenceEquals(single, Selection.SingleSelectedItem);

        bool readDetails = single is not null && (forceSingleReload
            || _selectionFailure is not null || Inspector.InboxItemId != single.Id);
        if (single is not null && !readDetails && HasVerifiedSingle)
            return;

        string? failure = null;
        SetSelectionReadState(true);
        try
        {
            if (Inspector.InboxItemId is Guid savedId && single?.Id != savedId)
            {
                await Inspector.Metadata.FlushAsync(cancellationToken);
                if (!Current())
                    return;
                Items.FirstOrDefault(item => item.Id == savedId)?
                    .UpdateMetadataVersion(Inspector.Metadata.CurrentVersion);
                Inspector.Reset();
            }

            if (Selection.IsBatchSelection)
            {
                SetSelectedItem(null);
                Inspector.Reset();
                await BatchSummary.LoadAsync(Selection.Capture(), cancellationToken);
                return;
            }

            BatchSummary.Reset();
            SetSelectedItem(single);
            if (single is null)
            {
                Inspector.Reset();
                return;
            }

            if (!readDetails)
                return;

            InboxDetailsDto? details = await _query.GetDetailsAsync(single.Id, cancellationToken);
            if (!Current())
                return;
            if (details is null || details.Card.Id != single.Id
                || details.Metadata.Owner != new MetadataOwner(MetadataOwnerKind.InboxItem, single.Id))
            {
                Inspector.Reset();
                failure = OperationMessage = _strings.Get(details is null
                    ? UiTextKey.InboxItemMissing
                    : UiTextKey.InboxSelectionChanged);
                return;
            }

            await Inspector.LoadAsync(details, cancellationToken, forceMetadataReload, Current);
            if (Current())
                OperationMessage = Inspector.StatusMessage;
        }
        catch (Exception)
        {
            if (Current())
                failure = OperationMessage = _strings.Get(UiTextKey.InboxDetailsReadFailed);
            throw;
        }
        finally
        {
            if (presentation == _presentation)
                SetSelectionReadState(false, failure);
        }
    }

    private void ClearSelectionForFilterChange()
    {
        Selection.Clear();
        SetSelectedItem(null);
        BatchSummary.Reset();
        InvalidateSelectionRead();
    }

    private void SetSelectedItem(InboxCardViewModel? item)
    {
        _settingSelection = true;
        try
        {
            SelectedItem = item;
        }
        finally
        {
            _settingSelection = false;
        }
    }

    private void UpdateSelectionVisibility()
    {
        InspectorVisibility = HasVerifiedSingle
            ? Visibility.Visible
            : Visibility.Collapsed;
        BatchSummaryVisibility = Selection.IsBatchSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
        BatchBarVisibility = Selection.IsBatchSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ReapplyGridSelection()
    {
        GridItemsReplacing?.Invoke(this, EventArgs.Empty);
        try
        {
        }
        finally
        {
            GridItemsReplaced?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnInboxActivity(object? sender, InboxActivityEventArgs args)
    {
        _ = sender;
        if (!_pageSessionActive)
        {
            return;
        }

        bool hasChanges = args.Kind == InboxActivityKind.ItemChanged
            || args.HasChanges;
        if (!hasChanges && !args.IsFailure)
        {
            return;
        }

        _dispatcher.Enqueue(
            () =>
            {
                if (_pageSessionActive)
                {
                    if (args.IsFailure)
                    {
                        OperationMessage = _strings.Get(
                            UiTextKey.InboxAutomaticScanFailed);
                        return;
                    }

                    if (!IsInboxListCurrent
                        || IsBusy
                        || IsRefreshing
                        || Inspector.Metadata.HasPendingChanges)
                    {
                        return;
                    }

                    ScheduleActivityReload(forceSelectedDetails: false);
                }
            });
    }

    private void ScheduleActivityReload(bool forceSelectedDetails)
    {
        CancellationTokenSource current;
        lock (_activityReloadGate)
        {
            _activityReload?.Cancel();
            _activityReload?.Dispose();
            current = new CancellationTokenSource();
            _activityReload = current;
            _activityReloadRequiresDetails |= forceSelectedDetails;
        }

        _ = ReloadAfterActivityDelayAsync(current);
    }

    private async Task ReloadAfterActivityDelayAsync(
        CancellationTokenSource request)
    {
        try
        {
            await _activityDebounce.DelayAsync(
                TimeSpan.FromMilliseconds(100),
                request.Token);
            bool forceSelectedDetails;
            lock (_activityReloadGate)
            {
                forceSelectedDetails = ReferenceEquals(_activityReload, request)
                    && _activityReloadRequiresDetails;
            }

            await ReloadCardsCoreAsync(
                request.Token,
                forceSelectedDetails,
                skipIfUnavailable: true);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            OperationMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.InboxListRefreshFailedFormat),
                error.Message);
        }
        finally
        {
            lock (_activityReloadGate)
            {
                if (ReferenceEquals(_activityReload, request))
                {
                    _activityReload = null;
                    _activityReloadRequiresDetails = false;
                    request.Dispose();
                }
            }
        }
    }

    private void CancelPendingActivityReload()
    {
        lock (_activityReloadGate)
        {
            _activityReload?.Cancel();
            _activityReload?.Dispose();
            _activityReload = null;
            _activityReloadRequiresDetails = false;
        }
    }

    private bool CanRefresh() => IsInboxListCurrent && !_readingSelection && !IsRefreshing && !IsBusy;

    private bool CanRetryInboxList() => NeedsInboxRead && CanRefresh();

    private bool CanBatchEditMetadata() => CanRefresh() && !NeedsInboxRead
        && Selection.IsBatchSelection
        && BatchSummary.CanEditMetadata;

    private bool CanBatchStartProcessing() => CanRefresh() && !NeedsInboxRead
        && ProcessingAvailable
        && Selection.IsBatchSelection
        && BatchSummary.CanStartProcessing;

    private bool CanBatchIngest() => CanRefresh() && !NeedsInboxRead
        && Selection.IsBatchSelection
        && BatchSummary.CanPreviewIngest;

    private bool CanStopBatchIngest() =>
        _batchStopAfterCurrent is { IsCancellationRequested: false }
        && BatchSummary.IsIngestRunning;

    private bool CanChangeBatchFilter() =>
        IsInboxListCurrent && !IsBusy && !IsRefreshing
        && BatchSummary.HasFinalResult && _batchIncompleteIds.Count != 0;

    private bool CanShowBatchIncompleteOnly() =>
        CanChangeBatchFilter() && !_batchIncompleteFilterEnabled;

    private bool CanClearBatchIncompleteFilter() =>
        CanChangeBatchFilter() && _batchIncompleteFilterEnabled;

    private bool CanActOnSingle => HasVerifiedSingle && !IsBusy && !IsRefreshing && !NeedsInboxListRetry;

    private bool CanIngest() => CanActOnSingle
        && SelectedItem?.Card.CanIngest == true
        && Inspector.AllowedActions.HasFlag(InboxAction.Ingest);

    private bool CanClearMissing() => _pendingClear is null && CanReviewMissing;

    private bool CanRetry() => CanActOnSingle
        && Inspector.AllowedActions.HasFlag(InboxAction.Retry);

    private bool CanRecheckRecovery() => CanActOnSingle
        && Inspector.AllowedActions.HasFlag(InboxAction.RecheckRecovery);

    private bool CanRetryCleanup() => CanActOnSingle
        && Inspector.AllowedActions.HasFlag(InboxAction.RetryCleanup);

    private bool CanOpenRecoveryLocation() => CanActOnSingle
        && _recoveryReveal is not null
        && Inspector.RecoveryVisibility == Microsoft.UI.Xaml.Visibility.Visible
        && Inspector.AllowedActions.HasFlag(InboxAction.OpenFolder);

    private bool CanResolveConflict() => CanActOnSingle
        && Inspector.AllowedActions.HasFlag(InboxAction.ResolveConflict);

    private bool CanStartProcessing() => CanActOnSingle
        && _processingCommands is not null
        && ProcessingAvailable
        && Inspector.AllowedActions.HasFlag(InboxAction.StartProcessing);

    private bool CanCancelProcessing() => CanActOnSingle
        && _processingCommands is not null
        && Inspector.AllowedActions.HasFlag(InboxAction.CancelProcessing);

    private bool CanStopProcessing() => CanActOnSingle
        && _processingCommands is not null
        && Inspector.AllowedActions.HasFlag(InboxAction.StopProcessing);

    private bool CanRetryProcessing() => CanActOnSingle
        && _processingCommands is not null
        && ProcessingAvailable
        && Inspector.AllowedActions.HasFlag(InboxAction.RetryProcessing);

    private void NotifyCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        RetryInboxListCommand.NotifyCanExecuteChanged();
        RetryInboxFilterCommand.NotifyCanExecuteChanged();
        ClearInboxFiltersCommand.NotifyCanExecuteChanged();
        BatchEditMetadataCommand.NotifyCanExecuteChanged();
        BatchStartProcessingCommand.NotifyCanExecuteChanged();
        BatchIngestCommand.NotifyCanExecuteChanged();
        StopBatchIngestCommand.NotifyCanExecuteChanged();
        ShowBatchIncompleteOnlyCommand.NotifyCanExecuteChanged();
        ClearBatchIncompleteFilterCommand.NotifyCanExecuteChanged();
        IngestCommand.NotifyCanExecuteChanged();
        NotifyMissingCommands();
        RetryCommand.NotifyCanExecuteChanged();
        RecheckRecoveryCommand.NotifyCanExecuteChanged();
        RetryCleanupCommand.NotifyCanExecuteChanged();
        OpenRecoveryLocationCommand.NotifyCanExecuteChanged();
        ResolveConflictCommand.NotifyCanExecuteChanged();
        StartProcessingCommand.NotifyCanExecuteChanged();
        CancelProcessingCommand.NotifyCanExecuteChanged();
        StopProcessingCommand.NotifyCanExecuteChanged();
        RetryProcessingCommand.NotifyCanExecuteChanged();
    }

    private static int Count(
        BatchProcessingResult result,
        BatchProcessingItemOutcome outcome) =>
        result.Items.Count(item => item.Outcome == outcome);

    private async Task ShowConflictAsync(
        Guid inboxItemId,
        Guid? expectedConflictCaseId,
        CancellationToken cancellationToken)
    {
        InboxCardViewModel? target = SelectedItem;
        if (target is null)
        {
            return;
        }

        long pageGeneration = Volatile.Read(ref _pageSessionGeneration);
        long selectionIntent = Volatile.Read(ref _selectionIntent);
        if (!IsOperationTargetCurrent(
                target,
                inboxItemId,
                pageGeneration,
                selectionIntent))
        {
            return;
        }

        ConflictCaseDto? conflict = await _conflictQuery.GetOpenAsync(
            inboxItemId,
            cancellationToken);
        if (!IsOperationTargetCurrent(
                target,
                inboxItemId,
                pageGeneration,
                selectionIntent))
        {
            return;
        }

        if (conflict is null
            || !IsConflictForInboxItem(
                conflict,
                inboxItemId,
                expectedConflictCaseId))
        {
            OperationMessage = _strings.Get(UiTextKey.InboxConflictChanged);
            await ReloadCardsAsync(cancellationToken);
            return;
        }

        ConflictDialogResult? decision = await _conflictDialog.ShowAsync(
            conflict,
            cancellationToken);
        if (!IsOperationTargetCurrent(
                target,
                inboxItemId,
                pageGeneration,
                selectionIntent))
        {
            return;
        }

        if (decision is not null)
        {
            IngestResult result = await _conflictResolution.ResolveAsync(
                conflict.Id,
                decision.Resolution,
                decision.SelectedMatchId,
                cancellationToken);
            if (!IsOperationTargetCurrent(
                    target,
                    inboxItemId,
                    pageGeneration,
                    selectionIntent))
            {
                return;
            }

            OperationMessage = IngestMessage(result);
        }

        await ReloadCardsAsync(
            cancellationToken,
            forceSelectedDetails: true);
    }

    private async Task RunProcessingAsync(
        bool canExecute,
        Func<Guid, CancellationToken, Task<ProcessingCommandResult>> command,
        CancellationToken cancellationToken)
    {
        InboxCardViewModel? selected = SelectedItem;
        if (selected is null || !canExecute || _processingCommands is null)
        {
            return;
        }

        long pageGeneration = Volatile.Read(ref _pageSessionGeneration);
        long selectionIntent = Volatile.Read(ref _selectionIntent);
        Guid inboxItemId = selected.Id;
        IsBusy = true;
        try
        {
            ProcessingCommandResult result = await command(
                inboxItemId,
                cancellationToken);
            if (!IsOperationTargetCurrent(
                    selected,
                    inboxItemId,
                    pageGeneration,
                    selectionIntent))
            {
                return;
            }

            await ReloadCardsAsync(cancellationToken);
            if (!IsPageSessionCurrent(pageGeneration)
                || Volatile.Read(ref _selectionIntent) != selectionIntent)
            {
                return;
            }

            InboxCardViewModel? refreshed = Items.FirstOrDefault(
                item => item.Id == inboxItemId);
            await SelectAsync(refreshed, cancellationToken);
            if (!IsPageSessionCurrent(pageGeneration))
            {
                return;
            }
            bool selectionRestored = refreshed is null
                ? SelectedItem is null && Selection.SingleSelectedItem is null
                : ReferenceEquals(SelectedItem, refreshed)
                    && ReferenceEquals(Selection.SingleSelectedItem, refreshed);
            if (!selectionRestored)
            {
                return;
            }

            OperationMessage = ProcessingMessage(result);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RunRecoveryAsync(
        bool canExecute,
        Func<Guid, CancellationToken, Task<RecoveryResult>> command,
        string successMessage,
        CancellationToken cancellationToken,
        Func<RecoveryResult, string>? failureMessage = null)
    {
        InboxCardViewModel? selected = SelectedItem;
        if (selected is null || !canExecute)
        {
            return;
        }

        Guid inboxItemId = selected.Id;
        long pageGeneration =
            Volatile.Read(ref _pageSessionGeneration);
        long selectionGeneration =
            Volatile.Read(ref _searchTargetGeneration);
        IsBusy = true;
        try
        {
            RecoveryResult result;
            try
            {
                await using (IMediaOperationLease? write =
                    _uiWrites?.Begin(cancellationToken))
                {
                    result = await command(inboxItemId, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception) when (failureMessage is not null)
            {
                if (IsPageSessionCurrent(pageGeneration)
                    && IsSelectionIntentCurrent(
                        selectionGeneration,
                        inboxItemId))
                {
                    OperationMessage =
                        _strings.Get(UiTextKey.InboxCleanupRetryUnknown);
                }
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!IsPageSessionCurrent(pageGeneration)
                || !IsSelectionIntentCurrent(
                    selectionGeneration,
                    inboxItemId))
            {
                return;
            }

            string resultMessage = result.Succeeded
                ? successMessage
                : failureMessage?.Invoke(result)
                    ?? _strings.Get(UiTextKey.InboxRecoveryRetryUnsafe);
            OperationMessage = resultMessage;

            try
            {
                await ReloadCardsAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error) when (failureMessage is not null)
            {
                if (IsPageSessionCurrent(pageGeneration)
                    && Volatile.Read(ref _searchTargetGeneration)
                        == selectionGeneration)
                {
                    OperationMessage = string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey.InboxCleanupRetryRefreshFailedFormat),
                        resultMessage,
                        error.Message);
                }
                return;
            }

            if (!IsPageSessionCurrent(pageGeneration)
                || Volatile.Read(ref _searchTargetGeneration)
                    != selectionGeneration)
            {
                return;
            }

            InboxCardViewModel? refreshed = Items.FirstOrDefault(
                item => item.Id == inboxItemId);
            if (refreshed is not null)
            {
                await SelectAsync(refreshed, cancellationToken);
            }
            if (IsPageSessionCurrent(pageGeneration)
                && Volatile.Read(ref _searchTargetGeneration)
                    == selectionGeneration)
            {
                OperationMessage = resultMessage;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string FormatCleanupRetryFailure(RecoveryResult result) =>
        result.Kind switch
        {
            RecoveryResultKind.StillPending
                when result.Message == "ingest.cleanup_source_changed" =>
                _strings.Get(UiTextKey.InboxCleanupRetrySourceChanged),
            RecoveryResultKind.StillPending =>
                _strings.Get(UiTextKey.InboxCleanupRetryStillPending),
            RecoveryResultKind.NotRetryable =>
                _strings.Get(UiTextKey.InboxRecoveryRetryUnsafe),
            _ => _strings.Get(UiTextKey.InboxCleanupRetryUnknown)
        };

    private bool IsPageSessionCurrent(long generation) =>
        _pageSessionActive
        && Volatile.Read(ref _pageSessionGeneration) == generation;

    private bool IsSelectionIntentCurrent(
        long generation,
        Guid inboxItemId) =>
        Volatile.Read(ref _searchTargetGeneration) == generation
        && Selection.SingleSelectedItem?.Id == inboxItemId;

    private bool IsOperationTargetCurrent(
        InboxCardViewModel target,
        Guid inboxItemId,
        long pageGeneration,
        long selectionIntent) =>
        IsPageSessionCurrent(pageGeneration)
        && Volatile.Read(ref _selectionIntent) == selectionIntent
        && ReferenceEquals(SelectedItem, target)
        && ReferenceEquals(Selection.SingleSelectedItem, target)
        && target.Id == inboxItemId
        && HasVerifiedSingle;

    private static bool IsConflictForInboxItem(
        ConflictCaseDto conflict,
        Guid inboxItemId,
        Guid? expectedConflictCaseId) =>
        conflict.InboxItemId == inboxItemId
        && conflict.Incoming.IsIncoming
        && conflict.Incoming.Id == inboxItemId
        && (expectedConflictCaseId is null
            || conflict.Id == expectedConflictCaseId.Value);

    private string ScanMessage(ScanResult result, bool contentChanged) =>
        result.Outcome switch
        {
            ScanOutcome.Completed when contentChanged =>
                FormatScanCompleted(
                    UiTextKey.InboxScanCompletedFormat,
                    result),
            ScanOutcome.Completed =>
                FormatScanCompleted(
                    UiTextKey.InboxScanNoChangeFormat,
                    result),
            ScanOutcome.NotConfigured =>
                _strings.Get(UiTextKey.InboxScanNotConfigured),
            ScanOutcome.InvalidConfiguration =>
                _strings.Get(UiTextKey.InboxScanInvalidConfiguration),
            _ => _strings.Get(UiTextKey.InboxScanFailed)
        };

    private string FormatScanCompleted(string key, ScanResult result) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(key),
            result.ObservedFiles,
            result.CreatedItems,
            result.UpdatedItems);

    private string ProcessingMessage(ProcessingCommandResult result) =>
        _strings.Get(ProcessingMessageKey(result));

    private static string ProcessingMessageKey(ProcessingCommandResult result) =>
        result.Code switch
        {
            UserDataRestoreReconfirmationMarker.Processing =>
                UiTextKey.InboxProcessingRestoreReconfirmationRequired,
            ProcessingCommandCode.Queued => UiTextKey.InboxProcessingQueued,
            ProcessingCommandCode.AlreadyActive =>
                UiTextKey.InboxProcessingAlreadyActive,
            ProcessingCommandCode.Cancelled => UiTextKey.InboxProcessingCancelled,
            ProcessingCommandCode.StopRequested =>
                UiTextKey.InboxProcessingStopping,
            ProcessingCommandCode.NotEligible =>
                UiTextKey.InboxProcessingNotEligible,
            ProcessingCommandCode.SourceMissing =>
                UiTextKey.InboxProcessingSourceMissing,
            ProcessingCommandCode.SourceChanged =>
                UiTextKey.InboxProcessingSourceChanged,
            ProcessingCommandCode.ToolUnavailable =>
                UiTextKey.InboxProcessingToolUnavailable,
            ProcessingCommandCode.ShuttingDown =>
                UiTextKey.InboxProcessingShuttingDown,
            ProcessingCommandCode.Failed => UiTextKey.InboxProcessingFailed,
            _ => result.Outcome switch
            {
                ProcessingCommandOutcome.Queued =>
                    UiTextKey.InboxProcessingQueued,
                ProcessingCommandOutcome.AlreadyActive =>
                    UiTextKey.InboxProcessingAlreadyActive,
                ProcessingCommandOutcome.Cancelled =>
                    UiTextKey.InboxProcessingCancelled,
                ProcessingCommandOutcome.StopRequested =>
                    UiTextKey.InboxProcessingStopping,
                ProcessingCommandOutcome.NotEligible =>
                    UiTextKey.InboxProcessingNotEligible,
                ProcessingCommandOutcome.ToolUnavailable =>
                    UiTextKey.InboxProcessingToolUnavailable,
                ProcessingCommandOutcome.SourceMissing =>
                    UiTextKey.InboxProcessingSourceMissing,
                ProcessingCommandOutcome.SourceChanged =>
                    UiTextKey.InboxProcessingSourceChanged,
                ProcessingCommandOutcome.ShuttingDown =>
                    UiTextKey.InboxProcessingShuttingDown,
                ProcessingCommandOutcome.Failed =>
                    UiTextKey.InboxProcessingFailed,
                _ => UiTextKey.InboxProcessingIncomplete
            }
        };

    private string IngestMessage(IngestResult result) =>
        result.Outcome switch
        {
            IngestOutcome.Completed =>
                _strings.Get(UiTextKey.InboxIngestCompleted),
            IngestOutcome.ConflictBlocked =>
                _strings.Get(UiTextKey.InboxIngestConflictBlocked),
            IngestOutcome.Skipped =>
                _strings.Get(UiTextKey.InboxIngestSkipped),
            IngestOutcome.ConflictChanged =>
                _strings.Get(UiTextKey.InboxIngestConflictChanged),
            IngestOutcome.RequiresProcessing =>
                _strings.Get(UiTextKey.InboxIngestRequiresProcessing),
            IngestOutcome.SourceMissing =>
                _strings.Get(UiTextKey.InboxIngestSourceMissing),
            IngestOutcome.SourceChanged =>
                _strings.Get(UiTextKey.InboxIngestSourceChanged),
            IngestOutcome.CleanupPending =>
                _strings.Get(UiTextKey.InboxIngestCleanupPending),
            IngestOutcome.ShuttingDown =>
                _strings.Get(UiTextKey.InboxIngestShuttingDown),
            _ => _strings.Get(UiTextKey.InboxIngestIncomplete)
        };
}
