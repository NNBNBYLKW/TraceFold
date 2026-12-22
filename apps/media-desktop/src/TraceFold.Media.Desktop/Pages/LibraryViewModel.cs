using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Domain.Metadata;

namespace TraceFold.Media.Desktop.Pages;

public readonly record struct LibraryProgrammaticSelectionRequest(
    Guid AssetId,
    long RequestGeneration,
    long SelectionGeneration,
    bool SelectionWriteOwned = false);

public sealed partial class LibraryViewModel
    : ObservableObject, IThumbnailPresentationShutdown,
        ILibraryFilterIntentCoordinator
{
    private const int LifecyclePageSize = 64;
    private readonly ILibraryQueryService _library;
    private readonly ILibraryPagedQueryService? _pagedLibrary;
    private readonly ILibraryMissingRecordService _missingRecords;
    private readonly ILibrarySortPreferenceService _sortPreferences;
    private readonly IAssetRevealService _reveal;
    private readonly IThumbnailPresentationLoader _thumbnailLoader;
    private readonly ILibraryLifecycleService? _lifecycle;
    private readonly ILibraryBatchEditDialogService _batchDialog;
    private readonly ILibraryMissingRecordDialogService _missingDialog;
    private readonly ILibraryLifecycleActionDialogService? _lifecycleDialog;
    private readonly ILibraryBatchEditorService _batchEditor;
    private readonly ILibraryActivityNotifier _activityNotifier;
    private readonly IUiDispatcher _dispatcher;
    private readonly IUiStringProvider _strings;
    private readonly ILogger<LibraryViewModel>? _logger;
    private readonly IUiWriteGate? _uiWrites;
    private readonly IMediaOperationDrainObserver? _mediaDrainObserver;
    private readonly LibraryMissingRecordComparisonCoordinator?
        _missingRecordComparisonCoordinator;
    private readonly ILibraryMissingRecordReassociationService?
        _missingRecordReassociation;
    private readonly IStartupCoordinator? _startupCoordinator;
    private readonly IExplicitComicFolderImportService _comicFolderImport;
    private readonly ISoftwareImportDialogService? _softwareImportDialog;
    private readonly ISoftwareLaunchDialogService? _softwareLaunchDialog;
    private readonly ISoftwareLaunchChoiceReader? _softwareLaunchChoiceReader;
    private readonly ISoftwareSourceCleanupDialogService?
        _softwareSourceCleanupDialog;
    private readonly ILibraryFavoriteService? _favoriteService;
    private LibraryCardViewModel? _favoriteCard;
    private readonly IFolderPicker _folderPicker;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly object _softwareImportGate = new();
    private bool _settingSelection;
    private bool _settingSearch;
    private bool _sortLoaded;
    private bool _coalescingBatchActivity;
    private bool _batchActivityPending;
    private volatile bool _pageSessionActive;
    private long _selectionGeneration;
    private long _reloadGeneration;
    private long _searchTargetGeneration;
    private long _filterIntentGeneration;
    private long _comicReaderRestoreGeneration;
    private long _emptyResultsEligibilityGeneration;
    private readonly IPageRefreshLoop? _pageRefresh;
    private LibraryQuery? _lastLoadedQuery;
    private LibraryQuery? _forceFullBrowseQuery;
    private LibraryQuery? _lastVerifiedEmptyResultsQuery;
    private string? _lastAutomaticRefreshError;
    private Guid? _inspectorReloadRequiredAssetId;
    private Guid? _inspectorReleaseRequiredAssetId;
    private int _appliedReadingProgressInProgress;
    private int _explicitQueryOperationsInFlight;
    private long _readingProgressCommitGeneration;
    private long _lastAppliedReadingProgressCommitGeneration;
    private bool _audioBatchAppendInFlight;
    private bool _audioBatchPlayNextInFlight;
    private ExplicitComicFolderPreview? _comicFolderPreview;
    private long _comicFolderPreviewGeneration;
    private Func<Guid, IPreviewReadLease?, CancellationToken, Task<bool>>?
        _detailPreviewShutdown;
    private IReadOnlyList<string> _lastLifecycleWarnings = [];
    private SoftwareImportException? _lastSoftwareImportFailure;
    private IAsyncDisposable? _softwareImportRetainedResource;
    private TaskCompletionSource<bool>? _softwareImportCompletion;

    internal long SelectionGeneration =>
        Volatile.Read(ref _selectionGeneration);

    internal long SearchTargetGeneration =>
        Volatile.Read(ref _searchTargetGeneration);
    private Exception? _lastSoftwareLaunchFailure;
    private readonly List<Exception> _softwareLaunchLocalFailures = [];
    private readonly List<IReadOnlyList<Exception>>
        _softwareLaunchFailureHolderSources = [];
    private readonly List<
        IReadOnlyList<SoftwareLaunchAttemptObservation>>
        _softwareLaunchAttemptSources = [];
    private long _softwareLaunchReviewGeneration;
    private SoftwareSourceCleanupDialogResult?
        _lastSoftwareSourceCleanupResult;
    private readonly List<IReadOnlyList<Exception>>
        _softwareSourceCleanupFailureHolderSources = [];
    private readonly List<
        IReadOnlyList<SoftwareSourceCleanupAttemptObservation>>
        _softwareSourceCleanupAttemptSources = [];
    private LibraryPageCursor? _lifecyclePageCursor;
    private LibraryQuery? _lifecyclePageQuery;
    private bool _lifecyclePagingActive;
    private bool _lifecycleHasMore;
    private long _lifecyclePageGeneration;

    public LibraryViewModel(
        ILibraryQueryService library,
        ILibraryMissingRecordService missingRecords,
        ILibrarySortPreferenceService sortPreferences,
        LibrarySelectionViewModel selection,
        LibraryMissingRecordsViewModel missingRecordSelection,
        LibraryFilterViewModel filter,
        LibraryInspectorViewModel inspector,
        IAssetRevealService reveal,
        IMediaPreviewResolver previewResolver,
        ILibraryBatchEditDialogService batchDialog,
        ILibraryMissingRecordDialogService missingDialog,
        ILibraryBatchEditorService batchEditor,
        ILibraryActivityNotifier activityNotifier,
        IUiDispatcher dispatcher,
        IUiStringProvider strings,
        IExplicitComicFolderImportService comicFolderImport,
        IFolderPicker folderPicker,
        IThumbnailPresentationLoader thumbnailLoader,
        IMediaOperationCoordinator previewOperations,
        ILogger<LibraryViewModel>? logger = null,
        IPageRefreshLoop? pageRefresh = null,
        IUiWriteGate? uiWrites = null,
        AudioPlayerViewModel? audioPlayer = null,
        ISavedViewService? savedViews = null,
        ILibraryLifecycleService? lifecycle = null,
        ILibraryLifecycleActionDialogService? lifecycleDialog = null,
        ISoftwareImportDialogService? softwareImportDialog = null,
        ISoftwareLaunchDialogService? softwareLaunchDialog = null,
        ISoftwareSourceCleanupDialogService?
            softwareSourceCleanupDialog = null,
        ILibraryFavoriteService? favoriteService = null,
        IMediaOperationDrainObserver? mediaDrainObserver = null,
        IStartupCoordinator? startupCoordinator = null,
        ILibraryMissingRecordComparisonService? missingRecordComparison = null,
        IFilePathPicker? missingRecordFilePathPicker = null,
        ILibraryMissingRecordReassociationService?
            missingRecordReassociation = null,
        ILibraryPagedQueryService? pagedLibrary = null,
        ISoftwareLaunchChoiceReader? softwareLaunchChoiceReader = null)
    {
        _library = library;
        _pagedLibrary = pagedLibrary;
        _missingRecords = missingRecords;
        _sortPreferences = sortPreferences;
        Selection = selection;
        MissingRecords = missingRecordSelection;
        Filter = filter;
        Inspector = inspector;
        _reveal = reveal;
        _ = previewResolver;
        _thumbnailLoader = thumbnailLoader
            ?? throw new ArgumentNullException(nameof(thumbnailLoader));
        _lifecycle = lifecycle;
        PreviewOperationCoordinator = previewOperations
            ?? throw new ArgumentNullException(nameof(previewOperations));
        _batchDialog = batchDialog;
        _missingDialog = missingDialog;
        _lifecycleDialog = lifecycleDialog;
        _batchEditor = batchEditor;
        _activityNotifier = activityNotifier;
        _dispatcher = dispatcher;
        _strings = strings;
        _comicFolderImport = comicFolderImport
            ?? throw new ArgumentNullException(nameof(comicFolderImport));
        _softwareImportDialog = softwareImportDialog;
        _softwareLaunchDialog = softwareLaunchDialog;
        _softwareLaunchChoiceReader = softwareLaunchChoiceReader;
        _softwareSourceCleanupDialog = softwareSourceCleanupDialog;
        _favoriteService = favoriteService;
        _folderPicker = folderPicker
            ?? throw new ArgumentNullException(nameof(folderPicker));
        _logger = logger;
        _pageRefresh = pageRefresh;
        _uiWrites = uiWrites;
        _mediaDrainObserver = mediaDrainObserver;
        _missingRecordComparisonCoordinator =
            missingRecordComparison is not null
                && missingRecordFilePathPicker is not null
                ? new LibraryMissingRecordComparisonCoordinator(
                    missingRecordComparison,
                    missingRecordFilePathPicker,
                    strings)
                : null;
        _missingRecordReassociation = missingRecordReassociation;
        _startupCoordinator = startupCoordinator;
        Audio = audioPlayer
            ?? new AudioPlayerViewModel(dispatcher, strings);
        Audio.PropertyChanged += OnAudioPropertyChanged;
        LoadMoreLifecyclePageCommand = new AsyncRelayCommand(
            LoadMoreLifecyclePageAsync,
            CanLoadMoreLifecyclePage);
        SavedViews = new LibrarySavedViewsViewModel(
            savedViews,
            uiWrites,
            strings,
            Inspector.Metadata.FlushAsync,
            () => Filter.AppliedQuery,
            ApplySavedViewFilterAsync,
            this);
        SavedViews.NotifyCurrentQueryChanged();
        Inspector.Metadata.Saved += OnMetadataSaved;
        Inspector.PropertyChanged += OnInspectorPropertyChanged;
        Selection.PropertyChanged += OnSelectionPropertyChanged;
        MissingRecords.PropertyChanged += OnMissingRecordsPropertyChanged;
        _batchEditor.UndoStateChanged += OnUndoStateChanged;
        _activityNotifier.Changed += OnLibraryActivityChanged;
        Filter.AppliedQueryChanged +=
            OnAppliedQueryChangedForReadingProgress;
        Filter.PropertyChanged += OnLibraryEmptyResultsGuardPropertyChanged;
        Filter.Authors.SelectionChanged += OnLibraryEmptyResultsGuardChanged;
        Filter.Series.SelectionChanged += OnLibraryEmptyResultsGuardChanged;
        Filter.Tags.SelectionChanged += OnLibraryEmptyResultsGuardChanged;
        SavedViews.PropertyChanged +=
            OnLibraryEmptyResultsGuardPropertyChanged;
        Inspector.Metadata.PropertyChanged +=
            OnLibraryEmptyResultsGuardPropertyChanged;
        Items.CollectionChanged +=
            (_, _) => NotifyLibraryEmptyResults();
        if (_startupCoordinator is not null)
        {
            _startupCoordinator.StatusChanged += OnStartupStatusChanged;
        }
        UpdateAppliedReadingProgressFilter();
    }

    public ObservableCollection<LibraryCardViewModel> Items { get; } = [];

    internal event EventHandler? ReadingProgressRefreshReadinessChanged;

    public void ClearThumbnailPresentations()
    {
        foreach (LibraryCardViewModel item in Items)
            item.ClearThumbnail();
    }

    public LibraryInspectorViewModel Inspector { get; }

    public IMediaOperationCoordinator PreviewOperationCoordinator { get; }

    public void SetDetailPreviewShutdown(
        Func<Guid, IPreviewReadLease?, CancellationToken, Task<bool>>?
            shutdown) =>
        _detailPreviewShutdown = shutdown;

    public AudioPlayerViewModel Audio { get; }

    public LibrarySelectionViewModel Selection { get; }

    public LibraryMissingRecordsViewModel MissingRecords { get; }

    public LibraryFilterViewModel Filter { get; }

    public LibrarySavedViewsViewModel SavedViews { get; }

    public LibrarySelectionSummaryViewModel SelectionSummary { get; private set; } =
        LibrarySelectionSummaryViewModel.Empty;

    public IAsyncRelayCommand LoadMoreLifecyclePageCommand { get; }

    public Visibility EmptySelectionVisibility => Selection.SelectedCount == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility SingleSelectionVisibility => Selection.IsSingleSelection
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility MultiSelectionVisibility =>
        IsLifecycleActive && Selection.IsBatchSelection
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility BatchBarVisibility => MultiSelectionVisibility;

    public bool HasMoreLifecycleItems =>
        _pagedLibrary is not null
        && _lifecyclePagingActive
        && _lifecycleHasMore
        && _lifecyclePageCursor is not null
        && _lifecyclePageQuery is { } pageQuery
        && QueriesEqual(Filter.AppliedQuery, pageQuery);

    internal LifecycleSelectAllTicket CaptureLifecycleSelectAllTicket() =>
        new(
            Volatile.Read(ref _reloadGeneration),
            Filter.AppliedQuery);

    internal bool IsLifecycleSelectAllTicketCurrent(
        LifecycleSelectAllTicket ticket) =>
        _pageSessionActive
        && ticket.ReloadGeneration
            == Volatile.Read(ref _reloadGeneration)
        && QueriesEqual(Filter.AppliedQuery, ticket.Query)
        && _lastLoadedQuery is { } loadedQuery
        && QueriesEqual(loadedQuery, ticket.Query);

    public Visibility LifecycleLoadMoreVisibility =>
        HasMoreLifecycleItems
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanUndoBatch =>
        !IsBusy && _batchEditor.UndoState.IsAvailable;

    public bool CanAppendSelectedAudioToQueue =>
        !_audioBatchAppendInFlight
        && !_audioBatchPlayNextInFlight
        && _pageSessionActive
        && !IsBusy
        && IsLifecycleActive
        && Audio.ProviderAvailable
        && !Audio.IsBusy
        && TryCaptureSelectedAudioBatch(out _);

    public bool CanPlaySelectedAudioAfterCurrent =>
        !_audioBatchAppendInFlight
        && !_audioBatchPlayNextInFlight
        && _pageSessionActive
        && !IsBusy
        && IsLifecycleActive
        && Audio.ProviderAvailable
        && !Audio.IsBusy
        && TryCaptureSelectedAudioBatch(out _);

    public bool IsLifecycleActive =>
        Filter.AppliedQuery.LifecycleState == LibraryLifecycleState.Active;

    public int UndoAffectedCount => _batchEditor.UndoState.AffectedCount;

    public Visibility UndoBannerVisibility => CanUndoBatch
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility ActiveFiltersVisibility => Filter.ActiveFilterCount > 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string LibraryEmptyResultsText
    {
        get
        {
            if (!IsLibraryEmptyResultsEligible())
            {
                return string.Empty;
            }

            return HasRestrictiveAppliedQuery(Filter.AppliedQuery)
                ? _strings.Get(UiTextKey.LibraryEmptyResultsFiltered)
                : _strings.Get(UiTextKey.LibraryEmptyResultsDefault);
        }
    }

    public Visibility LibraryEmptyResultsVisibility =>
        string.IsNullOrEmpty(LibraryEmptyResultsText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility LibraryEmptyResultsResetVisibility =>
        CanResetLibraryEmptyResults()
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string SoftwareImportButtonLabel =>
        _strings.Get(UiTextKey.LibrarySoftwareImportButton);

    public string SoftwareLaunchButtonLabel =>
        _strings.Get(UiTextKey.LibrarySoftwareLaunchButton);

    public string SoftwareLaunchReviewButtonLabel =>
        _strings.Get(UiTextKey.LibrarySoftwareLaunchReviewButton);

    public string SoftwareLaunchReviewHelpText =>
        _strings.Get(UiTextKey.LibrarySoftwareLaunchReviewHelp);

    public string FavoriteActionText =>
        _favoriteService is null
            ? _strings.Get(UiTextKey.LibraryFavoriteUnavailableAction)
            : SelectedItem?.FavoriteActionText
                ?? _strings.Get(
                    UiTextKey.LibraryFavoriteUnavailableAction);

    public string FavoriteGlyph =>
        SelectedItem?.FavoriteGlyph ?? "\uE734";

    [ObservableProperty]
    public partial string SoftwareLaunchStatusMessage { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchReviewStatusVisibility))]
    public partial string SoftwareLaunchReviewStatusMessage
    { get; private set; } = string.Empty;

    public Visibility SoftwareLaunchReviewStatusVisibility =>
        string.IsNullOrWhiteSpace(SoftwareLaunchReviewStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Exception? LastSoftwareLaunchFailure =>
        _lastSoftwareLaunchFailure;

    public SoftwareSourceCleanupDialogOutcome?
        LastSoftwareSourceCleanupOutcome =>
        _lastSoftwareSourceCleanupResult?.Outcome;

    public bool LastSoftwareSourceCleanupWasSubmitted =>
        _lastSoftwareSourceCleanupResult?.KeepSubmitted == true;

    public Exception? LastSoftwareSourceCleanupFailure =>
        _lastSoftwareSourceCleanupResult?.Failure;

    public IReadOnlyList<Exception> SoftwareSourceCleanupFailureHolders
    {
        get
        {
            var holders = new List<Exception>();
            var seen = new HashSet<Exception>(
                ReferenceEqualityComparer.Instance);
            foreach (IReadOnlyList<Exception> source in
                _softwareSourceCleanupFailureHolderSources)
            {
                foreach (Exception failure in source)
                {
                    if (seen.Add(failure))
                        holders.Add(failure);
                }
            }
            return Array.AsReadOnly(holders.ToArray());
        }
    }

    public IReadOnlyList<SoftwareSourceCleanupAttemptObservation>
        SoftwareSourceCleanupAttempts =>
        Array.AsReadOnly(
            _softwareSourceCleanupAttemptSources
                .SelectMany(source => source)
                .ToArray());

    public IReadOnlyList<Exception> SoftwareLaunchFailureHolders
    {
        get
        {
            var holders = new List<Exception>();
            var seen = new HashSet<Exception>(
                ReferenceEqualityComparer.Instance);
            foreach (Exception failure in _softwareLaunchLocalFailures)
            {
                if (seen.Add(failure))
                    holders.Add(failure);
            }
            foreach (IReadOnlyList<Exception> source in
                _softwareLaunchFailureHolderSources)
            {
                foreach (Exception failure in source)
                {
                    if (seen.Add(failure))
                        holders.Add(failure);
                }
            }
            return Array.AsReadOnly(holders.ToArray());
        }
    }

    public IReadOnlyList<SoftwareLaunchAttemptObservation>
        SoftwareLaunchStartAttempts =>
        Array.AsReadOnly(
            _softwareLaunchAttemptSources
                .SelectMany(source => source)
                .ToArray());

    public Guid? LastLifecycleOperationId { get; private set; }

    public IReadOnlyList<string> LastLifecycleWarnings =>
        _lastLifecycleWarnings;

    public SoftwareImportException? LastSoftwareImportFailure =>
        _lastSoftwareImportFailure;

    /// <summary>
    /// Same-Host service/retained owner surfaced by an unresolved import. The
    /// shared Host registration owns disposal; the page only preserves reachability.
    /// </summary>
    public IAsyncDisposable? SoftwareImportRetainedResource =>
        _softwareImportRetainedResource;

    public Task WaitForSoftwareImportAsync()
    {
        lock (_softwareImportGate)
        {
            return _softwareImportCompletion?.Task
                ?? Task.CompletedTask;
        }
    }

    public event EventHandler? GridItemsReplacing;

    public event EventHandler? GridItemsReplaced;

    public event EventHandler? SelectionCleared;

    public event Action<LibraryProgrammaticSelectionRequest>?
        ProgrammaticSelectionPublished;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial LibraryCardViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; private set; }

    [ObservableProperty]
    public partial bool IsLoadingLifecyclePage { get; private set; }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string BatchAudioAppendStatusMessage { get; private set; } =
        string.Empty;

    public Visibility BatchAudioAppendStatusVisibility =>
        string.IsNullOrWhiteSpace(BatchAudioAppendStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    [ObservableProperty]
    public partial string BatchAudioPlayNextStatusMessage { get; private set; } =
        string.Empty;

    public Visibility BatchAudioPlayNextStatusVisibility =>
        string.IsNullOrWhiteSpace(BatchAudioPlayNextStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    [ObservableProperty]
    public partial string ComicFolderImportStatusMessage { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string ComicFolderImportReviewText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string ComicFolderImportTargetText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string ComicFolderImportTargetFilename { get; set; } =
        string.Empty;

    [ObservableProperty]
    public partial string ComicFolderImportCoordinationText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string SoftwareImportStatusMessage { get; private set; } =
        string.Empty;

    public Visibility ComicFolderImportReviewVisibility =>
        _comicFolderPreview is null
            ? Visibility.Collapsed
            : Visibility.Visible;

    public async Task LoadAsync(
        CancellationToken cancellationToken,
        bool invalidateFilterIntent = true,
        Func<bool>? isCurrent = null)
    {
        using ExplicitQueryOperationScope queryOperation =
            BeginExplicitQueryOperation();
        _pageSessionActive = true;
        if (isCurrent?.Invoke() == false)
        {
            return;
        }
        if (invalidateFilterIntent)
        {
            _ = BeginFilterIntent();
        }
        Interlocked.Increment(ref _comicFolderPreviewGeneration);
        ClearComicFolderPreview();
        if (!_sortLoaded)
        {
            LibrarySortPreference preference =
                await _sortPreferences.LoadAsync(cancellationToken);
            if (isCurrent?.Invoke() == false)
            {
                return;
            }
            Filter.UpdateSort(preference.Field, preference.Direction);
            _sortLoaded = true;
        }

        await ReloadAsync(
            cancellationToken,
            isCurrent: isCurrent);
        if (isCurrent?.Invoke() == false)
        {
            return;
        }
        await SavedViews.LoadAsync(
            cancellationToken,
            isCurrent);
        if (isCurrent?.Invoke() == false)
        {
            return;
        }
        RefreshComicFolderImportCoordinationStatus();
    }

    public async Task<bool> OpenSearchTargetAsync(
        Guid assetId,
        CancellationToken cancellationToken) =>
        await OpenSearchTargetSelectionAsync(
            assetId,
            cancellationToken).ConfigureAwait(false) is not null;

    internal async Task<LibraryProgrammaticSelectionRequest?>
        OpenSearchTargetSelectionAsync(
        Guid assetId,
        CancellationToken cancellationToken) =>
        await OpenSearchTargetSelectionAsync(
            assetId,
            cancellationToken,
            isAdditionalIntentCurrent: null).ConfigureAwait(false);

    internal async Task<LibraryProgrammaticSelectionRequest?>
        OpenSearchTargetSelectionAsync(
        Guid assetId,
        CancellationToken cancellationToken,
        Func<bool>? isAdditionalIntentCurrent)
    {
        using ExplicitQueryOperationScope queryOperation =
            BeginExplicitQueryOperation();
        LibraryFilterIntent filterIntent = BeginFilterIntent();
        long searchTargetGeneration =
            Interlocked.Increment(ref _searchTargetGeneration);
        bool IsSearchTargetIntentCurrent() =>
            IsFilterIntentOwned(filterIntent)
            && searchTargetGeneration
                == Volatile.Read(ref _searchTargetGeneration)
            && isAdditionalIntentCurrent?.Invoke() != false;
        cancellationToken.ThrowIfCancellationRequested();
        if (assetId == Guid.Empty)
            return null;

        await LoadAsync(
            cancellationToken,
            invalidateFilterIntent: false,
            isCurrent: IsSearchTargetIntentCurrent);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSearchTargetIntentCurrent())
        {
            return null;
        }
        LibraryQuery current = Filter.AppliedQuery;
        filterIntent = filterIntent with
        {
            SelectionGeneration =
                Volatile.Read(ref _selectionGeneration)
        };
        bool filterApplied = await CommitFilterCandidateCoreAsync(
            LibraryQuery.Create(
                searchText: null,
                media: LibraryMediaFilter.All,
                authorIds: [],
                seriesId: null,
                tagIds: [],
                missingAuthors: false,
                missingSeries: false,
                missingTags: false,
                displayName: LibraryDisplayNameFilter.All,
                sortField: current.SortField,
                sortDirection: current.SortDirection,
                readingProgress: LibraryReadingProgressFilter.All),
            filterIntent,
            cancellationToken,
            forceFullBrowse: true,
            isAdditionalIntentCurrent:
                IsSearchTargetIntentCurrent);
        if (!filterApplied)
        {
            return null;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSearchTargetIntentCurrent())
        {
            return null;
        }

        LibraryCardViewModel? target = Items.FirstOrDefault(
            item => item.Id == assetId);
        if (target is null)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSearchTargetIntentCurrent())
        {
            return null;
        }
        long? targetSelectionWriteGeneration = null;
        bool OwnsSelectionWrite() =>
            targetSelectionWriteGeneration is long selectionGeneration
            && selectionGeneration
                == Volatile.Read(ref _selectionGeneration)
            && SelectedItem?.Id == assetId
            && Selection.IsSingleSelection
            && Selection.SingleSelectedItem?.Id == assetId
            && Inspector.CurrentSelectionAssetId == assetId;
        void RevertOwnedSelection()
        {
            if (OwnsSelectionWrite())
            {
                ClearSelection();
            }
        }
        try
        {
            await SelectAsync(
                target,
                cancellationToken,
                IsSearchTargetIntentCurrent,
                onSelectionWrite:
                    generation => targetSelectionWriteGeneration =
                        generation);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            RevertOwnedSelection();
            throw;
        }
        catch
        {
            RevertOwnedSelection();
            throw;
        }
        if (!IsSearchTargetIntentCurrent())
        {
            RevertOwnedSelection();
            return null;
        }
        if (SelectedItem?.Id != assetId
            || Inspector.AssetId != assetId)
        {
            RevertOwnedSelection();
            return null;
        }

        long selectionGeneration = targetSelectionWriteGeneration
            ?? Volatile.Read(ref _selectionGeneration);
        var request = new LibraryProgrammaticSelectionRequest(
            assetId,
            searchTargetGeneration,
            selectionGeneration,
            SelectionWriteOwned: targetSelectionWriteGeneration.HasValue);
        return IsProgrammaticSelectionRequestCurrent(request)
            ? request
            : null;
    }

    public Task OpenSearchListingAsync(
        string query,
        CancellationToken cancellationToken) =>
        OpenSearchListingAsync(
            query,
            LibrarySearchScope.Names,
            cancellationToken);

    public Task OpenSearchListingAsync(
        string query,
        LibrarySearchScope searchScope,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (!Enum.IsDefined(searchScope))
            throw new ArgumentOutOfRangeException(nameof(searchScope));
        return ApplyListingCoreAsync(
            current => LibraryQuery.Create(
                searchText: query,
                media: LibraryMediaFilter.All,
                authorIds: [],
                seriesId: null,
                tagIds: [],
                missingAuthors: false,
                missingSeries: false,
                missingTags: false,
                displayName: LibraryDisplayNameFilter.All,
                sortField: current.SortField,
                sortDirection: current.SortDirection,
                lifecycleState: LibraryLifecycleState.Active,
                readingProgress: LibraryReadingProgressFilter.All,
                favoriteFilter: LibraryFavoriteFilter.All,
                searchScope: searchScope),
            verifiedTerm: null,
            isNavigationCurrent: null,
            cancellationToken);
    }

    public Task OpenTaxonomyListingAsync(
        TaxonomyKind kind,
        Guid termId,
        string displayName,
        CancellationToken cancellationToken) =>
        OpenTaxonomyListingAsync(
            kind,
            termId,
            displayName,
            isNavigationCurrent: null,
            cancellationToken);

    internal Task OpenTaxonomyListingAsync(
        TaxonomyKind kind,
        Guid termId,
        string displayName,
        Func<bool>? isNavigationCurrent,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (termId == Guid.Empty)
            throw new ArgumentException(
                "A nonempty taxonomy id is required.",
                nameof(termId));
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        var verifiedTerm = new TaxonomyTermDto(
            termId,
            kind,
            displayName.Trim(),
            string.Empty,
            0);
        return ApplyListingCoreAsync(
            current => LibraryQuery.Create(
                searchText: null,
                media: LibraryMediaFilter.All,
                authorIds: kind == TaxonomyKind.Author
                    ? [termId]
                    : [],
                seriesId: kind == TaxonomyKind.Series
                    ? termId
                    : null,
                tagIds: kind == TaxonomyKind.Tag
                    ? [termId]
                    : [],
                missingAuthors: false,
                missingSeries: false,
                missingTags: false,
                displayName: LibraryDisplayNameFilter.All,
                sortField: current.SortField,
                sortDirection: current.SortDirection,
                lifecycleState: LibraryLifecycleState.Active,
                readingProgress: LibraryReadingProgressFilter.All,
                favoriteFilter: LibraryFavoriteFilter.All,
                searchScope: LibrarySearchScope.Names),
            verifiedTerm,
            isNavigationCurrent,
            cancellationToken);
    }

    private async Task ApplyListingCoreAsync(
        Func<LibraryQuery, LibraryQuery> createQuery,
        TaxonomyTermDto? verifiedTerm,
        Func<bool>? isNavigationCurrent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createQuery);
        using ExplicitQueryOperationScope queryOperation =
            BeginExplicitQueryOperation();
        LibraryFilterIntent filterIntent = BeginFilterIntent();
        long searchTargetGeneration =
            Interlocked.Increment(ref _searchTargetGeneration);
        bool IsListingIntentCurrent() =>
            IsFilterIntentOwned(filterIntent)
            && searchTargetGeneration
                == Volatile.Read(ref _searchTargetGeneration)
            && (isNavigationCurrent?.Invoke() ?? true);
        cancellationToken.ThrowIfCancellationRequested();
        await LoadAsync(
            cancellationToken,
            invalidateFilterIntent: false,
            isCurrent: IsListingIntentCurrent);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsListingIntentCurrent())
        {
            throw new InvalidOperationException(
                "library.filter_intent_superseded");
        }
        filterIntent = filterIntent with
        {
            SelectionGeneration =
                Volatile.Read(ref _selectionGeneration)
        };
        LibraryQuery query = createQuery(Filter.AppliedQuery);
        bool filterCommitted = false;
        bool filterApplied = await CommitFilterCandidateCoreAsync(
            query,
            filterIntent,
            cancellationToken,
            onCommitted: () => filterCommitted = true,
            isAdditionalIntentCurrent: IsListingIntentCurrent,
            verifiedTaxonomyTerm: verifiedTerm);
        if (!filterApplied)
        {
            if (filterCommitted && IsListingIntentCurrent())
            {
                throw new InvalidOperationException(
                    "library.filter_refresh_incomplete");
            }
            throw new InvalidOperationException(
                "library.filter_intent_superseded");
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    public void StartAutomaticRefresh()
    {
        _pageSessionActive = true;
        CompareMissingRecordCommand.NotifyCanExecuteChanged();
        ConfirmMissingRecordReassociationCommand
            .NotifyCanExecuteChanged();
        _pageRefresh?.Start(AutomaticRefreshOnlyAsync);
    }

    public async Task StopAutomaticRefreshAsync()
    {
        InvalidateMissingRecordComparison();
        InvalidateLifecyclePaging();
        _pageSessionActive = false;
        BatchAudioAppendStatusMessage = string.Empty;
        BatchAudioPlayNextStatusMessage = string.Empty;
        NotifyAudioBatchAppendCanExecuteChanged();
        Interlocked.Increment(ref _emptyResultsEligibilityGeneration);
        _lastVerifiedEmptyResultsQuery = null;
        NotifyLibraryEmptyResults();
        Interlocked.Increment(ref _comicFolderPreviewGeneration);
        Interlocked.Increment(ref _reloadGeneration);
        ClearComicFolderPreview();
        if (_pageRefresh is not null)
        {
            await _pageRefresh.StopAsync();
        }
    }

    internal long NotifyReadingProgressCommitted()
    {
        if (Volatile.Read(
                ref _appliedReadingProgressInProgress) == 0)
        {
            return 0;
        }

        return Interlocked.Increment(
            ref _readingProgressCommitGeneration);
    }

    internal bool CanAttemptReadingProgressRefresh =>
        _pageSessionActive
        && Volatile.Read(
            ref _appliedReadingProgressInProgress) != 0
        && !IsReadingProgressRefreshTemporarilyBlocked()
        && IsMediaHostAccepting();

    internal async Task<LibraryReadingProgressRefreshOutcome>
        RefreshAfterReadingProgressCommitAsync(
            long readingProgressCommitGeneration,
            LibraryQuery expectedQuery,
            CancellationToken cancellationToken,
            Func<bool> isPageCurrent)
    {
        ArgumentNullException.ThrowIfNull(expectedQuery);
        ArgumentNullException.ThrowIfNull(isPageCurrent);
        if (!expectedQuery.ReadingProgress.IsResumeFilter())
        {
            return LibraryReadingProgressRefreshOutcome.Superseded;
        }
        int deferred = 0;
        bool IsCurrent()
        {
            if (cancellationToken.IsCancellationRequested
                || !_pageSessionActive
                || isPageCurrent() == false
                || !QueriesEqual(
                    Filter.AppliedQuery,
                    expectedQuery)
                || Volatile.Read(
                    ref _readingProgressCommitGeneration)
                    != readingProgressCommitGeneration)
            {
                return false;
            }
            if (!IsMediaHostAccepting())
            {
                return false;
            }
            if (IsReadingProgressRefreshTemporarilyBlocked())
            {
                Volatile.Write(ref deferred, 1);
                return false;
            }
            return true;
        }

        if (readingProgressCommitGeneration == 0
            || !IsCurrent())
        {
            return Volatile.Read(ref deferred) == 0
                ? LibraryReadingProgressRefreshOutcome.Superseded
                : LibraryReadingProgressRefreshOutcome.Deferred;
        }
        if (HasAppliedReadingProgressCommit(
                readingProgressCommitGeneration))
        {
            return LibraryReadingProgressRefreshOutcome.Completed;
        }

        // Reader commits use their own sequence; inheriting the current reload
        // generation lets an explicit query keep priority without canceling it.
        ReloadResult result = await ReloadCoreAsync(
            cancellationToken,
            skipIfUnavailable: false,
            forceSelectedDetails: false,
            isCurrent: IsCurrent,
            inheritedGeneration:
                Volatile.Read(ref _reloadGeneration),
            readingProgressCommitGeneration:
                readingProgressCommitGeneration,
            skipSelectedDetails: true,
            captureSelectionAtPublication: true);
        if (result.Completed)
        {
            return LibraryReadingProgressRefreshOutcome.Completed;
        }
        if (result.Outcome == ReloadOutcome.Failed)
        {
            return LibraryReadingProgressRefreshOutcome.Failed;
        }
        if (result.Outcome == ReloadOutcome.Deferred)
        {
            return LibraryReadingProgressRefreshOutcome.Deferred;
        }
        if (result.Outcome == ReloadOutcome.Stale)
        {
            return Volatile.Read(ref deferred) == 0
                ? LibraryReadingProgressRefreshOutcome.Superseded
                : LibraryReadingProgressRefreshOutcome.Deferred;
        }
        if (HasAppliedReadingProgressCommit(
                readingProgressCommitGeneration))
        {
            return LibraryReadingProgressRefreshOutcome.Completed;
        }
        if (IsCurrent())
        {
            return LibraryReadingProgressRefreshOutcome.Deferred;
        }
        return Volatile.Read(ref deferred) == 0
            ? LibraryReadingProgressRefreshOutcome.Superseded
            : LibraryReadingProgressRefreshOutcome.Deferred;
    }

    private bool HasAppliedReadingProgressCommit(long generation) =>
        Volatile.Read(
            ref _lastAppliedReadingProgressCommitGeneration)
        >= generation;

    private bool IsMediaHostAccepting()
    {
        try
        {
            return _mediaDrainObserver?.Observe().Accepting != false;
        }
        catch
        {
            return false;
        }
    }

    private bool IsReadingProgressRefreshTemporarilyBlocked() =>
        IsBusy
        || IsRefreshing
        || SavedViews.IsBusy
        || Volatile.Read(
            ref _explicitQueryOperationsInFlight) != 0
        || Inspector.Metadata.HasPendingChanges;

    public void InvalidateFilterIntent()
    {
        _ = BeginFilterIntent();
    }

    public void RefreshComicFolderImportCoordinationStatus()
    {
        InboxExclusiveWorkStatus status =
            _comicFolderImport.CoordinationStatus;
        ComicFolderImportCoordinationText = status switch
        {
            { ExplicitImportActive: true } =>
                _strings.Get(UiTextKey.LibraryImportComicFolderBusy),
            { ScanActive: true } =>
                _strings.Get(UiTextKey.LibraryImportComicFolderScanActive),
            { ExplicitImportPending: true } =>
                _strings.Get(UiTextKey.LibraryImportComicFolderQueued),
            { ScanPending: true } =>
                _strings.Get(UiTextKey.LibraryImportComicFolderScanPending),
            _ => _strings.Get(UiTextKey.LibraryImportComicFolderIdle)
        };
        NotifyComicFolderImportCommands();
    }

    [RelayCommand(CanExecute = nameof(CanChooseComicFolderForImport))]
    private async Task ChooseComicFolderForImportAsync(
        CancellationToken cancellationToken)
    {
        RefreshComicFolderImportCoordinationStatus();
        if (!CanChooseComicFolderForImport())
        {
            ComicFolderImportStatusMessage =
                ComicFolderImportCoordinationText;
            return;
        }

        long requestGeneration =
            Interlocked.Increment(ref _comicFolderPreviewGeneration);
        ClearComicFolderPreview();
        ComicFolderImportStatusMessage = string.Empty;
        IsBusy = true;
        try
        {
            string? sourceDirectory;
            try
            {
                sourceDirectory = await _folderPicker.PickFolderAsync(
                    _strings.Get(UiTextKey.LibraryImportComicFolderPickerTitle),
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                ComicFolderImportStatusMessage =
                    _strings.Get(UiTextKey.LibraryImportComicFolderCancelled);
                return;
            }
            catch (Exception error)
            {
                _logger?.LogError(error, "ComicFolderPickerFailed");
                ComicFolderImportStatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.LibraryImportComicFolderErrorFormat),
                    _strings.Get(UiTextKey.LibraryImportComicFolderFailed),
                    "desktop.comic_folder_picker_failed");
                return;
            }

            if (!IsComicFolderPreviewRequestCurrent(
                    requestGeneration,
                    cancellationToken))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(sourceDirectory))
            {
                ComicFolderImportStatusMessage =
                    _strings.Get(UiTextKey.LibraryImportComicFolderCancelled);
                return;
            }

            ExplicitComicFolderPreview preview =
                await _comicFolderImport.PreviewFolderAsync(
                    sourceDirectory,
                    cancellationToken);
            if (!IsComicFolderPreviewRequestCurrent(
                    requestGeneration,
                    cancellationToken))
            {
                return;
            }

            _comicFolderPreview = preview;
            ComicFolderImportTargetFilename =
                preview.SuggestedTargetFilename;
            ComicFolderImportReviewText = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryImportComicFolderReviewFormat),
                preview.SourceDirectory,
                preview.PageCount,
                SourceKindText(preview.SourceKind),
                preview.SourceLength,
                preview.SourceSha256);
            RefreshComicFolderImportTargetPresentation();
            ComicFolderImportStatusMessage = string.Empty;
            OnPropertyChanged(nameof(ComicFolderImportReviewVisibility));
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            ComicFolderImportStatusMessage =
                _strings.Get(UiTextKey.LibraryImportComicFolderCancelled);
            return;
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "ComicFolderImportPreviewFailed");
            ComicFolderImportStatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryImportComicFolderErrorFormat),
                _strings.Get(UiTextKey.LibraryImportComicFolderFailed),
                PreviewErrorCode(error));
        }
        finally
        {
            IsBusy = false;
            RefreshComicFolderImportCoordinationStatus();
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirmComicFolderImport))]
    private async Task ConfirmComicFolderImportAsync(
        CancellationToken cancellationToken)
    {
        if (_comicFolderPreview is not { } preview
            || !CanConfirmComicFolderImport())
        {
            return;
        }
        string targetFilename =
            ResolveComicFolderImportTarget(preview).TargetFilename;

        IsBusy = true;
        try
        {
            RefreshComicFolderImportCoordinationStatus();
            ExplicitComicFolderImportResult result;
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                result = await _comicFolderImport.ImportPreviewAsync(
                    preview,
                    new ExplicitComicFolderImportConfirmation(
                        preview.ReviewFingerprint,
                        targetFilename,
                        ConfirmImport: true),
                    cancellationToken);
            }

            bool libraryChanged = result.AssetId is not null
                || result.Outcome is ExplicitComicFolderImportOutcome.Completed
                    or ExplicitComicFolderImportOutcome.CleanupPending;
            bool previewConsumed = result.Outcome
                is ExplicitComicFolderImportOutcome.Completed
                or ExplicitComicFolderImportOutcome.CleanupPending
                or ExplicitComicFolderImportOutcome.Invalid
                or ExplicitComicFolderImportOutcome.PreviewExpired
                or ExplicitComicFolderImportOutcome.SourceChanged
                or ExplicitComicFolderImportOutcome.Conflict;
            if (previewConsumed)
            {
                ClearComicFolderPreview();
            }
            string importMessage = ComicFolderImportResultMessage(result);
            ComicFolderImportStatusMessage = importMessage;
            if (libraryChanged)
            {
                try
                {
                    await ReloadAsync(CancellationToken.None);
                }
                catch (Exception refreshError)
                {
                    _logger?.LogError(
                        refreshError,
                        "ComicFolderImportLibraryRefreshFailed");
                    ComicFolderImportStatusMessage = string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey
                                .LibraryImportComicFolderRefreshFailedFormat),
                        importMessage,
                        "desktop.library_refresh_after_comic_import_failed");
                }
            }
        }
        catch (MediaOperationRejectedException)
        {
            ComicFolderImportStatusMessage =
                _strings.Get(UiTextKey.LibraryImportComicFolderShuttingDown);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            ComicFolderImportStatusMessage =
                _strings.Get(UiTextKey.LibraryImportComicFolderCancelled);
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "ComicFolderImportFailed");
            ComicFolderImportStatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryImportComicFolderErrorFormat),
                _strings.Get(UiTextKey.LibraryImportComicFolderFailed),
                "desktop.comic_folder_import_failed");
        }
        finally
        {
            IsBusy = false;
            RefreshComicFolderImportCoordinationStatus();
        }
    }

    [RelayCommand]
    private void CancelComicFolderImport()
    {
        Interlocked.Increment(ref _comicFolderPreviewGeneration);
        ChooseComicFolderForImportCommand.Cancel();
        ConfirmComicFolderImportCommand.Cancel();
        ClearComicFolderPreview();
        ComicFolderImportStatusMessage =
            _strings.Get(UiTextKey.LibraryImportComicFolderCancelled);
    }

    [RelayCommand(CanExecute = nameof(CanOpenSoftwareImport))]
    private async Task OpenSoftwareImportAsync(
        CancellationToken cancellationToken)
    {
        TaskCompletionSource<bool> completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_softwareImportGate)
        {
            _softwareImportCompletion = completion;
        }
        ISoftwareImportDialogService? dialog = _softwareImportDialog;
        if (dialog is null || !dialog.IsAvailable)
        {
            SoftwareImportStatusMessage =
                _strings.Get(UiTextKey.LibrarySoftwareImportUnavailable);
            completion.TrySetResult(true);
            lock (_softwareImportGate)
            {
                if (ReferenceEquals(
                        _softwareImportCompletion,
                        completion))
                {
                    _softwareImportCompletion = null;
                }
            }
            return;
        }

        IsBusy = true;
        SoftwareImportStatusMessage = string.Empty;
        try
        {
            SoftwareImportDialogResult result =
                await dialog.ShowAsync(cancellationToken);
            _lastSoftwareImportFailure = result.Failure;
            _softwareImportRetainedResource =
                result.RetainedResource
                ?? _softwareImportRetainedResource;

            if (result.Committed && result.Receipt is not null)
            {
                string committedMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(result.CleanupPending
                        ? UiTextKey
                            .LibrarySoftwareImportCleanupPendingFormat
                        : UiTextKey.LibrarySoftwareImportCommittedFormat),
                    result.Receipt.PackageId.ToString("D"));
                try
                {
                    await ReloadAsync(CancellationToken.None);
                    SoftwareImportStatusMessage = committedMessage;
                }
                catch (Exception refreshError)
                {
                    _logger?.LogError(
                        refreshError,
                        "SoftwareImportLibraryRefreshFailed");
                    SoftwareImportStatusMessage = string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey
                                .LibrarySoftwareImportRefreshFailedFormat),
                        committedMessage,
                        "desktop.library_refresh_after_software_import_failed");
                }
                if (!result.CleanupPending)
                {
                    await TryShowSoftwareSourceCleanupAsync(
                        result,
                        cancellationToken);
                }
                return;
            }

            if (result.ErrorCode
                == WindowsSoftwareImportDialogService.UnavailableCode)
            {
                SoftwareImportStatusMessage =
                    _strings.Get(
                        UiTextKey.LibrarySoftwareImportUnavailable);
            }
            else if (result.ErrorCode is not null)
            {
                SoftwareImportStatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.LibrarySoftwareImportFailedFormat),
                    result.ErrorCode);
            }
            else if (result.Cancelled)
            {
                SoftwareImportStatusMessage =
                    _strings.Get(
                        UiTextKey.LibrarySoftwareImportCancelled);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            SoftwareImportStatusMessage =
                _strings.Get(UiTextKey.LibrarySoftwareImportCancelled);
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "SoftwareImportDialogFailed");
            SoftwareImportStatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibrarySoftwareImportFailedFormat),
                "desktop.software_import_dialog_failed");
        }
        finally
        {
            IsBusy = false;
            completion.TrySetResult(true);
            lock (_softwareImportGate)
            {
                if (ReferenceEquals(
                        _softwareImportCompletion,
                        completion))
                {
                    _softwareImportCompletion = null;
                }
            }
        }
    }

    private async Task TryShowSoftwareSourceCleanupAsync(
        SoftwareImportDialogResult importResult,
        CancellationToken cancellationToken)
    {
        try
        {
            ISoftwareSourceCleanupDialogService? dialog =
                _softwareSourceCleanupDialog;
            if (dialog?.IsAvailable != true)
                return;
            SoftwareSourceCleanupDialogResult cleanup =
                await dialog.ShowAfterImportAsync(
                    importResult,
                    cancellationToken);
            _lastSoftwareSourceCleanupResult = cleanup;
            if (!_softwareSourceCleanupFailureHolderSources.Any(
                    source => ReferenceEquals(
                        source,
                        cleanup.FailureHolders)))
            {
                _softwareSourceCleanupFailureHolderSources.Add(
                    cleanup.FailureHolders);
            }
            if (!_softwareSourceCleanupAttemptSources.Any(
                    source => ReferenceEquals(
                        source,
                        cleanup.KeepAttempts)))
            {
                _softwareSourceCleanupAttemptSources.Add(
                    cleanup.KeepAttempts);
            }
        }
        catch (Exception cleanupError)
        {
            _logger?.LogError(
                cleanupError,
                "SoftwareSourceCleanupDialogFailed");
            var failures = Array.AsReadOnly(
                WindowsSoftwareSourceCleanupDialogService.FailureGraph(
                    cleanupError));
            _lastSoftwareSourceCleanupResult = new(
                Presented: false,
                SoftwareSourceCleanupDialogOutcome.Unknown,
                Observation: null,
                KeepSubmitted: false,
                Failure: cleanupError,
                FailureHolders: failures,
                KeepAttempts: Array.Empty<
                    SoftwareSourceCleanupAttemptObservation>(),
                ErrorCode: SoftwareSourceCleanupDialogCode.ShowFailed);
            _softwareSourceCleanupFailureHolderSources.Add(failures);
            _softwareSourceCleanupAttemptSources.Add(
                Array.Empty<SoftwareSourceCleanupAttemptObservation>());
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenSoftwareLaunch))]
    private async Task OpenSoftwareLaunchAsync(
        CancellationToken cancellationToken)
    {
        LibraryCardViewModel? selected = SelectedItem;
        if (selected is null
            || _softwareLaunchDialog is null
            || !_softwareLaunchDialog.IsAvailable
            || selected.LifecycleState != LibraryLifecycleState.Active
            || selected.LifecycleVersion is not > 0)
        {
            SoftwareLaunchStatusMessage =
                _strings.Get(UiTextKey.LibrarySoftwareLaunchUnavailable);
            return;
        }

        SoftwareLaunchPackageDisplay packageDisplay =
            CaptureSoftwareLaunchPackageDisplay(selected);
        var target = new SoftwareLaunchTarget(
            packageDisplay.AssetId,
            packageDisplay.MetadataVersion,
            packageDisplay.LifecycleVersion);
        IsBusy = true;
        SoftwareLaunchStatusMessage = string.Empty;
        SoftwareLaunchReviewStatusMessage = string.Empty;
        try
        {
            SoftwareLaunchDialogResult result =
                await _softwareLaunchDialog.ShowAsync(
                    target,
                    packageDisplay,
                    cancellationToken);
            RecordSoftwareLaunchDialogResult(result);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            SoftwareLaunchStatusMessage =
                _strings.Get(UiTextKey.LibrarySoftwareLaunchCancelled);
        }
        catch (Exception error)
        {
            _lastSoftwareLaunchFailure = error;
            _softwareLaunchLocalFailures.Add(error);
            _logger?.LogError(error, "SoftwareLaunchDialogFailed");
            SoftwareLaunchStatusMessage =
                _strings.Get(UiTextKey.LibrarySoftwareLaunchFailed);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(
        CanExecute = nameof(CanReviewSelectedSoftwareLaunchEntry),
        AllowConcurrentExecutions = false)]
    private async Task ReviewSelectedSoftwareLaunchEntryAsync(
        CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }
        LibraryCardViewModel? selected = SelectedItem;
        SoftwareLaunchReviewSelection? selection =
            Inspector.CaptureSoftwareLaunchReviewSelection();
        if (selected is null
            || selection is null
            || !_pageSessionActive
            || !IsSoftwareLaunchSelectionEligible()
            || selected.LifecycleVersion is not > 0)
        {
            SoftwareLaunchStatusMessage = _strings.Get(
                UiTextKey.LibrarySoftwareLaunchReviewNoSelection);
            return;
        }
        if (_softwareLaunchChoiceReader is null
            || _softwareLaunchDialog is null
            || !_softwareLaunchDialog.IsAvailable)
        {
            SoftwareLaunchStatusMessage = _strings.Get(
                UiTextKey.LibrarySoftwareLaunchUnavailable);
            return;
        }
        long lifecycleVersion = selected.LifecycleVersion.Value;
        if (selection.AssetId != selected.Id
            || selection.PackageId != selected.Id
            || selection.MediaAssetId != selected.Id
            || selection.MetadataVersion != selected.MetadataVersion
            || selection.LifecycleVersion != lifecycleVersion)
        {
            Inspector.ClearSelectedSoftwareLaunchEntryIfCurrent(selection);
            SoftwareLaunchReviewStatusMessage = _strings.Get(
                UiTextKey.LibrarySoftwareLaunchChanged);
            SoftwareLaunchStatusMessage = SoftwareLaunchReviewStatusMessage;
            return;
        }
        SoftwareLaunchPackageDisplay packageDisplay =
            CaptureSoftwareLaunchPackageDisplay(selected);

        long selectionGeneration =
            Volatile.Read(ref _selectionGeneration);
        long reloadGeneration = Volatile.Read(ref _reloadGeneration);
        long reviewGeneration = Interlocked.Increment(
            ref _softwareLaunchReviewGeneration);
        bool IsRequestCurrent() =>
            !cancellationToken.IsCancellationRequested
            && _pageSessionActive
            && reviewGeneration
                == Volatile.Read(ref _softwareLaunchReviewGeneration)
            && selectionGeneration
                == Volatile.Read(ref _selectionGeneration)
            && reloadGeneration
                == Volatile.Read(ref _reloadGeneration)
            && ReferenceEquals(SelectedItem, selected)
            && selected.Id == selection.AssetId
            && selected.MetadataVersion == selection.MetadataVersion
            && selected.LifecycleVersion == selection.LifecycleVersion
            && selected.LifecycleState == LibraryLifecycleState.Active
            && IsSoftwareLaunchPackageDisplayCurrent(selected, packageDisplay)
            && IsSoftwareLaunchSelectionEligible()
            && Inspector.IsSoftwareLaunchReviewSelectionCurrent(selection);

        IsBusy = true;
        SoftwareLaunchStatusMessage = string.Empty;
        SoftwareLaunchReviewStatusMessage = string.Empty;
        try
        {
            SoftwareLaunchChoices choices =
                await _softwareLaunchChoiceReader.ReadAsync(
                    selected.Id,
                    selected.MetadataVersion,
                    lifecycleVersion,
                    cancellationToken);
            if (!IsRequestCurrent())
            {
                return;
            }

            SoftwareLaunchChoice? verifiedChoice = null;
            IReadOnlyList<SoftwareLaunchChoice>? entries =
                choices.Entries;
            bool ambiguous = entries is null
                || choices.AssetId != selected.Id
                || choices.MetadataVersion != selected.MetadataVersion
                || choices.LifecycleVersion != lifecycleVersion;
            if (!ambiguous)
            {
                foreach (SoftwareLaunchChoice? choice in entries!)
                {
                    if (choice is null)
                    {
                        ambiguous = true;
                        break;
                    }
                    if (choice.Ordinal != selection.Ordinal)
                    {
                        continue;
                    }
                    if (verifiedChoice is not null)
                    {
                        ambiguous = true;
                        break;
                    }
                    verifiedChoice = choice;
                }
            }
            if (ambiguous
                || verifiedChoice is null
                || verifiedChoice.Ordinal < 0
                || string.IsNullOrWhiteSpace(verifiedChoice.SafeLabel))
            {
                Inspector.ClearSelectedSoftwareLaunchEntryIfCurrent(
                    selection);
                SoftwareLaunchReviewStatusMessage = _strings.Get(
                    UiTextKey.LibrarySoftwareLaunchChanged);
                SoftwareLaunchStatusMessage = SoftwareLaunchReviewStatusMessage;
                return;
            }

            if (!IsRequestCurrent())
            {
                return;
            }

            var target = new SoftwareLaunchTarget(
                selection.AssetId,
                selection.MetadataVersion,
                selection.LifecycleVersion);
            var binding = new SoftwareLaunchEntryBinding(
                target,
                verifiedChoice.Ordinal,
                verifiedChoice.SafeLabel);
            string entryText = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareLaunchChoiceNumberFormat),
                verifiedChoice.Ordinal + 1,
                verifiedChoice.SafeLabel);
            string confirmedText = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibrarySoftwareLaunchReviewConfirmedFormat),
                entryText);
            SoftwareLaunchStatusMessage = confirmedText;
            SoftwareLaunchReviewStatusMessage = confirmedText;

            SoftwareLaunchDialogResult result =
                await _softwareLaunchDialog.ShowEntryReviewAsync(
                    binding,
                    packageDisplay,
                    cancellationToken);
            bool currentAfterDialog = IsRequestCurrent();
            string resultStatus = SoftwareLaunchResultText(result);
            RecordSoftwareLaunchDialogResult(
                result,
                publishStatus: false,
                publishFailure: currentAfterDialog);
            if (!currentAfterDialog)
            {
                return;
            }

            Inspector.ClearSelectedSoftwareLaunchEntryIfCurrent(selection);
            SoftwareLaunchStatusMessage = resultStatus;
            SoftwareLaunchReviewStatusMessage =
                result.ErrorCode is null && result.Cancelled
                    ? confirmedText
                    : resultStatus;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (IsRequestCurrent())
            {
                SoftwareLaunchStatusMessage = _strings.Get(
                    UiTextKey.LibrarySoftwareLaunchCancelled);
            }
        }
        catch (SoftwareLaunchException error)
        {
            bool current = IsRequestCurrent();
            if (current)
                _lastSoftwareLaunchFailure = error;
            _softwareLaunchLocalFailures.Add(error);
            _logger?.LogError(error, "SoftwareLaunchReviewFailed");
            if (current)
            {
                Inspector.ClearSelectedSoftwareLaunchEntryIfCurrent(
                    selection);
                string message = SoftwareLaunchReviewFailureText(error);
                SoftwareLaunchStatusMessage = message;
                SoftwareLaunchReviewStatusMessage = message;
            }
        }
        catch (Exception error)
        {
            bool current = IsRequestCurrent();
            if (current)
                _lastSoftwareLaunchFailure = error;
            _softwareLaunchLocalFailures.Add(error);
            _logger?.LogError(error, "SoftwareLaunchReviewFailed");
            if (current)
            {
                Inspector.ClearSelectedSoftwareLaunchEntryIfCurrent(
                    selection);
                SoftwareLaunchStatusMessage = _strings.Get(
                    UiTextKey.LibrarySoftwareLaunchReviewFailed);
                SoftwareLaunchReviewStatusMessage =
                    SoftwareLaunchStatusMessage;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        IsRefreshing = true;
        try
        {
            bool contentChanged = await ReloadAsync(cancellationToken);
            StatusMessage = contentChanged
                ? _strings.Get(UiTextKey.LibraryRefreshCompleted)
                : _strings.Get(UiTextKey.LibraryPageNoChange);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "LibraryRefreshFailed");
            StatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryRefreshFailedFormat),
                error.Message);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSetFavorite))]
    private async Task SetFavoriteAsync(
        CancellationToken cancellationToken)
    {
        LibraryCardViewModel? selected = SelectedItem;
        ILibraryFavoriteService? favoriteService = _favoriteService;
        if (selected is null
            || favoriteService is null
            || !_pageSessionActive
            || !IsLifecycleActive
            || !Selection.IsSingleSelection
            || selected.IsFavorite is not bool isFavorite
            || selected.FavoriteVersion is not long expectedFavoriteVersion
            || selected.LifecycleVersion is not long lifecycleVersion
            || !selected.CanToggleFavorite)
        {
            return;
        }

        Guid assetId = selected.Id;
        bool desiredIsFavorite = !isFavorite;
        long selectionGeneration =
            Volatile.Read(ref _selectionGeneration);
        long reloadGeneration =
            Volatile.Read(ref _reloadGeneration);
        LibraryQuery query = Filter.AppliedQuery;
        LibraryFilterIntent filterIntent = BeginFilterIntent();
        CancellationToken operationToken = cancellationToken;
        bool favoriteCommitted = false;
        FavoriteRefreshOwner? favoriteOwner = null;
        LibraryFavoriteSetStatus? observedFavoriteStatus = null;
        bool IsBindingCurrent() =>
            !cancellationToken.IsCancellationRequested
            && !operationToken.IsCancellationRequested
            && IsLifecycleSelectionCurrent(
                assetId,
                selectionGeneration,
                reloadGeneration)
            && IsFilterCandidateCurrent(filterIntent);
        void SetFailureStatusFromObservation()
        {
            if (favoriteCommitted
                && observedFavoriteStatus
                    == LibraryFavoriteSetStatus.Applied)
            {
                if (favoriteOwner is not null
                    && IsFavoriteRefreshOwnerCurrent(favoriteOwner))
                {
                    StatusMessage = IsFavoritePublicationCurrent(
                        favoriteOwner)
                        ? _strings.Get(desiredIsFavorite
                            ? UiTextKey.LibraryFavoriteAdded
                            : UiTextKey.LibraryFavoriteRemoved)
                        : _strings.Get(
                            UiTextKey.LibraryFavoriteRefreshIncomplete);
                }

                return;
            }

            if (!IsBindingCurrent())
            {
                return;
            }

            StatusMessage = observedFavoriteStatus switch
            {
                LibraryFavoriteSetStatus.Unchanged =>
                    _strings.Get(UiTextKey.LibraryFavoriteUnchanged),
                LibraryFavoriteSetStatus.VersionConflict =>
                    _strings.Get(
                        UiTextKey.LibraryFavoriteVersionConflict),
                LibraryFavoriteSetStatus.LifecycleConflict =>
                    _strings.Get(
                        UiTextKey.LibraryFavoriteLifecycleConflict),
                LibraryFavoriteSetStatus.NotFound =>
                    _strings.Get(UiTextKey.LibraryFavoriteNotFound),
                LibraryFavoriteSetStatus.Unavailable =>
                    _strings.Get(UiTextKey.LibraryFavoriteUnavailable),
                LibraryFavoriteSetStatus.CommitOutcomeUnknown =>
                    _strings.Get(
                        UiTextKey.LibraryFavoriteCommitOutcomeUnknown),
                _ => _strings.Get(UiTextKey.LibraryFavoriteFailed)
            };
        }

        StatusMessage = string.Empty;
        IsBusy = true;
        try
        {
            await using IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken);
            operationToken =
                write?.CancellationToken ?? cancellationToken;
            if (!IsBindingCurrent())
            {
                return;
            }

            LibraryFavoriteSetResult result =
                await favoriteService.SetAsync(
                    new LibraryFavoriteSetRequest(
                        assetId,
                        desiredIsFavorite,
                        expectedFavoriteVersion,
                        LibraryLifecycleState.Active,
                        lifecycleVersion),
                    operationToken);
            observedFavoriteStatus = result.Status;
            if (result.Status
                    is LibraryFavoriteSetStatus.Applied
                        or LibraryFavoriteSetStatus.Unchanged)
            {
                favoriteCommitted = true;
            }

            if (result.Status == LibraryFavoriteSetStatus.Applied)
            {
                favoriteOwner = new FavoriteRefreshOwner(
                    assetId,
                    desiredIsFavorite,
                    selectionGeneration,
                    reloadGeneration,
                    query,
                    filterIntent,
                    cancellationToken,
                    operationToken);
                if (!IsFavoriteRefreshOwnerCurrent(favoriteOwner))
                {
                    return;
                }

                bool refreshed =
                    await CommitFilterCandidateCoreAsync(
                        query,
                        filterIntent,
                        operationToken,
                        favoriteOwner: favoriteOwner);
                if (!IsFavoritePublicationCurrent(favoriteOwner))
                {
                    if (IsFavoriteRefreshOwnerCurrent(favoriteOwner))
                    {
                        StatusMessage = _strings.Get(
                            UiTextKey.LibraryFavoriteRefreshIncomplete);
                    }

                    return;
                }

                StatusMessage = refreshed
                    ? _strings.Get(desiredIsFavorite
                        ? UiTextKey.LibraryFavoriteAdded
                        : UiTextKey.LibraryFavoriteRemoved)
                    : _strings.Get(
                        UiTextKey.LibraryFavoriteRefreshIncomplete);
                return;
            }

            if (!IsBindingCurrent())
            {
                return;
            }

            StatusMessage = result.Status switch
            {
                LibraryFavoriteSetStatus.Unchanged =>
                    _strings.Get(UiTextKey.LibraryFavoriteUnchanged),
                LibraryFavoriteSetStatus.VersionConflict =>
                    _strings.Get(
                        UiTextKey.LibraryFavoriteVersionConflict),
                LibraryFavoriteSetStatus.LifecycleConflict =>
                    _strings.Get(
                        UiTextKey.LibraryFavoriteLifecycleConflict),
                LibraryFavoriteSetStatus.NotFound =>
                    _strings.Get(UiTextKey.LibraryFavoriteNotFound),
                LibraryFavoriteSetStatus.Unavailable =>
                    _strings.Get(UiTextKey.LibraryFavoriteUnavailable),
                LibraryFavoriteSetStatus.CommitOutcomeUnknown =>
                    _strings.Get(
                        UiTextKey.LibraryFavoriteCommitOutcomeUnknown),
                _ => _strings.Get(UiTextKey.LibraryFavoriteFailed)
            };
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
            SetFailureStatusFromObservation();
        }
        catch (Exception error)
        {
            _logger?.LogError(
                error,
                "LibraryFavoriteFailed AssetId={AssetId}",
                assetId);
            SetFailureStatusFromObservation();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplySearchAsync(CancellationToken cancellationToken)
    {
        _ = await TryApplyFilterCandidateAsync(
            Filter.BuildSearchQuery(SearchText),
            cancellationToken);
    }

    public async Task ApplySearchScopeAsync(
        LibrarySearchScope searchScope,
        CancellationToken cancellationToken)
    {
        _ = await TryApplyFilterCandidateAsync(
            Filter.BuildSearchQuery(SearchText, searchScope),
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanResetLibraryEmptyResults))]
    private async Task ResetLibraryEmptyResultsAsync(
        CancellationToken cancellationToken)
    {
        if (!CanResetLibraryEmptyResults())
        {
            return;
        }

        LibraryQuery candidate = Filter.BuildEmptyResultsResetQuery();
        IsBusy = true;
        try
        {
            await TryApplyFilterCandidateAsync(
                candidate,
                cancellationToken);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplyFilterAsync(
        LibraryQuery query,
        CancellationToken cancellationToken) =>
        await ApplyFilterCoreAsync(
            query,
            cancellationToken,
            forceFullBrowse: false);

    internal async Task ApplySavedViewFilterAsync(
        LibraryQuery query,
        CancellationToken cancellationToken) =>
        await ApplyFilterCoreAsync(
            query,
            cancellationToken,
            forceFullBrowse: true);

    private async Task ApplyFilterCoreAsync(
        LibraryQuery query,
        CancellationToken cancellationToken,
        bool forceFullBrowse)
    {
        ArgumentNullException.ThrowIfNull(query);
        using ExplicitQueryOperationScope queryOperation =
            BeginExplicitQueryOperation();
        LibraryFilterIntent intent = BeginFilterIntent();
        await using IMediaOperationLease? write =
            _uiWrites?.Begin(cancellationToken);
        _ = await CommitFilterCandidateCoreAsync(
            query,
            intent,
            write?.CancellationToken ?? cancellationToken,
            forceFullBrowse: forceFullBrowse);
    }

    private async Task<bool> CommitFilterCandidateCoreAsync(
        LibraryQuery query,
        LibraryFilterIntent intent,
        CancellationToken cancellationToken,
        Action? onCommitted = null,
        Func<bool>? isAdditionalIntentCurrent = null,
        FavoriteRefreshOwner? favoriteOwner = null,
        bool forceFullBrowse = false,
        TaxonomyTermDto? verifiedTaxonomyTerm = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        bool IsCurrent() =>
            IsFilterCandidateCurrent(intent)
            && (isAdditionalIntentCurrent?.Invoke() != false)
            && (favoriteOwner is null
                || IsFavoriteRefreshOwnerCurrent(favoriteOwner));
        bool IsOwned() =>
            IsFilterIntentOwned(intent)
            && (isAdditionalIntentCurrent?.Invoke() != false)
            && (favoriteOwner is null
                || IsFavoriteRefreshOwnerCurrent(favoriteOwner));

        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent())
        {
            return false;
        }
        LibraryQuery previous = Filter.AppliedQuery;
        bool queryChanged = !QueriesEqual(previous, query);
        if (queryChanged)
        {
            bool resetSucceeded = await Inspector.TryResetAsync(
                cancellationToken,
                IsCurrent);
            if (!resetSucceeded)
            {
                if (IsCurrent())
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.ComicReaderSessionCleanupFailed);
                }
                return false;
            }
        }
        else
        {
            await Inspector.Metadata.FlushAsync(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent())
        {
            return false;
        }
        if (!queryChanged)
        {
            onCommitted?.Invoke();
            ReloadResult reload = await ReloadCoreAsync(
                cancellationToken,
                isCurrent: IsOwned,
                favoriteOwner: favoriteOwner,
                forceFullBrowse: forceFullBrowse);
            return reload.Completed
                && IsOwned()
                && (favoriteOwner is null
                    || favoriteOwner.PublicationConfirmed);
        }

        bool hadSelection = Selection.SelectedCount > 0;
        Filter.SetAppliedQuery(query, verifiedTaxonomyTerm);
        SavedViews.NotifyCurrentQueryChanged();
        NotifyFilterPresentation();
        _settingSearch = true;
        try
        {
            SearchText = query.SearchText ?? string.Empty;
        }
        finally
        {
            _settingSearch = false;
        }

        onCommitted?.Invoke();
        if (Selection.SelectedCount > 0)
        {
            ClearSelection();
        }
        if (!IsOwned())
        {
            return false;
        }
        ReloadResult changedReload = await ReloadCoreAsync(
            cancellationToken,
            isCurrent: IsOwned,
            forceFullBrowse: forceFullBrowse);
        if (!changedReload.Completed || !IsOwned())
        {
            return false;
        }
        if (hadSelection)
        {
            StatusMessage = _strings.Get(
                UiTextKey.LibraryQueryChangedSelectionCleared);
        }
        return true;
    }

    public async Task ApplyCurrentFilterAsync(
        CancellationToken cancellationToken)
    {
        using ExplicitQueryOperationScope queryOperation =
            BeginExplicitQueryOperation();
        _ = BeginFilterIntent();
        SavedViews.NotifyCurrentQueryChanged();
        NotifyFilterPresentation();
        if (_lastLoadedQuery is not null
            && !QueriesEqual(
                _lastLoadedQuery,
                Filter.AppliedQuery))
        {
            await ClearSelectionForQueryChangeAsync(
                cancellationToken);
        }

        await ReloadAsync(cancellationToken);
    }

    public async Task<bool> TryApplyFilterCandidateAsync(
        LibraryQuery candidate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        using ExplicitQueryOperationScope queryOperation =
            BeginExplicitQueryOperation();
        LibraryFilterIntent intent = BeginFilterIntent();
        bool committed = false;
        try
        {
            if (!_pageSessionActive)
            {
                return false;
            }

            await using IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken);
            CancellationToken operationToken =
                write?.CancellationToken ?? cancellationToken;
            bool applied = await CommitFilterCandidateCoreAsync(
                candidate,
                intent,
                operationToken,
                () => committed = true);
            if (!applied
                && committed
                && IsFilterIntentOwned(intent))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.LibraryFilterAppliedRefreshIncomplete);
            }
            return applied;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (OperationCanceledException error)
        {
            bool stillOwnsIntent = committed
                ? IsFilterIntentOwned(intent)
                : IsFilterCandidateCurrent(intent);
            if (!stillOwnsIntent)
            {
                return false;
            }
            StatusMessage = committed
                ? _strings.Get(
                    UiTextKey.LibraryFilterAppliedRefreshIncomplete)
                : FilterApplyFailureText(error);
            return false;
        }
        catch (Exception error)
        {
            bool stillOwnsIntent = committed
                ? IsFilterIntentOwned(intent)
                : IsFilterCandidateCurrent(
                    intent);
            if (stillOwnsIntent)
            {
                StatusMessage = committed
                    ? _strings.Get(
                        UiTextKey.LibraryFilterAppliedRefreshFailed)
                    : FilterApplyFailureText(error);
            }
            return false;
        }
    }

    public async Task ChangeSortAsync(
        LibrarySortField field,
        LibrarySortDirection direction,
        CancellationToken cancellationToken)
    {
        using ExplicitQueryOperationScope queryOperation =
            BeginExplicitQueryOperation();
        LibraryFilterIntent intent = BeginFilterIntent();
        var preference = new LibrarySortPreference(field, direction);
        bool sortPublished = false;
        try
        {
            string? error;
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                CancellationToken operationToken =
                    write?.CancellationToken ?? cancellationToken;
                error = await _sortPreferences.SaveAsync(
                    preference,
                    operationToken);
            }

            if (!IsFilterIntentOwned(intent))
            {
                return;
            }
            if (error is not null)
            {
                StatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.LibrarySortSaveFailedFormat),
                    error);
                return;
            }

            Filter.UpdateSort(field, direction);
            sortPublished = true;
            ReloadResult reload = await ReloadCoreAsync(
                cancellationToken,
                isCurrent: () => IsFilterIntentOwned(intent));
            if (!reload.Completed && IsFilterIntentOwned(intent))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.LibraryFilterAppliedRefreshIncomplete);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!IsFilterIntentOwned(intent))
            {
                return;
            }

            _logger?.LogError(error, "LibrarySortChangeFailed");
            StatusMessage = sortPublished
                ? _strings.Get(
                    UiTextKey.LibraryFilterAppliedRefreshFailed)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.LibrarySortSaveFailedFormat),
                    error.Message);
        }
    }

    public void ReplaceSelectionFromGrid(
        IEnumerable<LibraryCardViewModel> selected)
    {
        Interlocked.Increment(ref _searchTargetGeneration);
        Selection.ReplaceFromGrid(selected, Items);
        Interlocked.Increment(ref _selectionGeneration);
        SetSelectedItemSilently(Selection.SingleSelectedItem);
    }

    internal bool IsProgrammaticSelectionRequestCurrent(
        LibraryProgrammaticSelectionRequest request) =>
        request.RequestGeneration
            == Volatile.Read(ref _searchTargetGeneration)
        && request.SelectionGeneration
            == Volatile.Read(ref _selectionGeneration)
        && Selection.IsSingleSelection
        && Selection.SingleSelectedItem?.Id == request.AssetId
        && SelectedItem?.Id == request.AssetId
        && Inspector.AssetId == request.AssetId;

    internal bool PublishProgrammaticSelection(
        LibraryProgrammaticSelectionRequest request)
    {
        if (!IsProgrammaticSelectionRequestCurrent(request))
            return false;

        ProgrammaticSelectionPublished?.Invoke(request);
        return true;
    }

    internal bool TryRevertProgrammaticSelection(
        LibraryProgrammaticSelectionRequest request)
    {
        if (!request.SelectionWriteOwned
            || request.SelectionGeneration
                != Volatile.Read(ref _selectionGeneration)
            || SelectedItem?.Id != request.AssetId
            || !Selection.IsSingleSelection
            || Selection.SingleSelectedItem?.Id != request.AssetId
            || Inspector.CurrentSelectionAssetId != request.AssetId)
        {
            return false;
        }

        ClearSelection();
        return true;
    }

    public void ClearSelection()
    {
        Selection.Clear();
        Interlocked.Increment(ref _selectionGeneration);
        SetSelectedItemSilently(null);
        SelectionCleared?.Invoke(this, EventArgs.Empty);
    }

    public async Task SelectAsync(
        LibraryCardViewModel? item,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null,
        Action<long>? onSelectionWrite = null)
    {
        if (isCurrent?.Invoke() == false)
        {
            return;
        }
        bool requiresInspectorReload =
            item is not null
            && _inspectorReloadRequiredAssetId == item.Id;
        if (ReferenceEquals(SelectedItem, item)
            && Inspector.AssetId == item?.Id
            && !requiresInspectorReload)
        {
            return;
        }

        _settingSelection = true;
        try
        {
            SelectedItem = item;
        }
        finally
        {
            _settingSelection = false;
        }

        if (item is null)
        {
            UpdateAudioLibrarySelection(null);
            long selectionGeneration = Volatile.Read(ref _selectionGeneration);
            long resetReloadGeneration = Volatile.Read(ref _reloadGeneration);
            bool IsNullResetCurrent() =>
                selectionGeneration
                    == Volatile.Read(ref _selectionGeneration)
                && resetReloadGeneration
                    == Volatile.Read(ref _reloadGeneration)
                && (isCurrent?.Invoke() != false);
            bool resetSucceeded = await Inspector.TryResetAsync(
                cancellationToken,
                IsNullResetCurrent);
            if (!RequireInspectorCompletion(
                    resetSucceeded,
                    IsNullResetCurrent))
            {
                return;
            }

            RevealSelectedCommand.NotifyCanExecuteChanged();
            NotifyLifecycleCommands();
            return;
        }

        if (Selection.SingleSelectedItem?.Id != item.Id)
        {
            Selection.ReplaceFromGrid([item], Items);
            long selectionGeneration =
                Interlocked.Increment(ref _selectionGeneration);
            onSelectionWrite?.Invoke(selectionGeneration);
        }

        Guid selectedId = item.Id;
        long selectedGeneration = Volatile.Read(ref _selectionGeneration);
        long requestGeneration = Volatile.Read(ref _reloadGeneration);
        bool IsCurrentSelection() =>
            IsSelectedRequestCurrent(
                selectedId,
                selectedGeneration,
                requestGeneration,
                isCurrent);
        if (!IsLifecycleActive)
        {
            UpdateAudioLibrarySelection(null);
            if (item.LifecycleState is not (
                    LibraryLifecycleState.Archived
                    or LibraryLifecycleState.Removed)
                || item.LifecycleVersion is not long lifecycleVersion
                || lifecycleVersion <= 0)
            {
                bool resetSucceeded = await Inspector.TryResetAsync(
                    cancellationToken,
                    IsCurrentSelection);
                if (RequireInspectorCompletion(
                        resetSucceeded,
                        IsCurrentSelection))
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.LibraryLifecycleBindingUnknown);
                }

                RevealSelectedCommand.NotifyCanExecuteChanged();
                NotifyLifecycleCommands();
                return;
            }

            LibraryMetadataOnlyDetailsDto? metadata =
                await _library.GetMetadataOnlyDetailsAsync(
                    new LibraryMetadataOnlyDetailsRequest(
                        selectedId,
                        item.LifecycleState.Value,
                        lifecycleVersion),
                    cancellationToken);
            if (!IsCurrentSelection())
            {
                return;
            }

            if (metadata is null)
            {
                bool resetSucceeded = await Inspector.TryResetAsync(
                    cancellationToken,
                    IsCurrentSelection);
                if (RequireInspectorCompletion(
                        resetSucceeded,
                        IsCurrentSelection))
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.LibraryLifecycleBindingChanged);
                }
            }
            else
            {
                if (!RequireInspectorCompletion(
                    await Inspector.TryLoadMetadataOnlyAsync(
                        metadata,
                        cancellationToken,
                        isCurrent: IsCurrentSelection),
                    IsCurrentSelection))
                {
                    return;
                }
                if (!IsCurrentSelection())
                {
                    return;
                }
                if (_inspectorReloadRequiredAssetId == selectedId)
                {
                    _inspectorReloadRequiredAssetId = null;
                }

                StatusMessage = string.Empty;
            }

            RevealSelectedCommand.NotifyCanExecuteChanged();
            NotifyLifecycleCommands();
            return;
        }

        LibraryAssetDetailsDto? details = await _library.GetDetailsAsync(
            selectedId,
            cancellationToken);
        if (!IsCurrentSelection())
        {
            return;
        }

        if (details is null)
        {
            bool resetSucceeded = await Inspector.TryResetAsync(
                cancellationToken,
                IsCurrentSelection);
            if (!RequireInspectorCompletion(
                    resetSucceeded,
                    IsCurrentSelection))
            {
                return;
            }

            StatusMessage = _strings.Get(UiTextKey.LibraryAssetMissing);
            UpdateAudioLibrarySelection(null);
        }
        else
        {
            if (!RequireInspectorCompletion(
                await Inspector.TryLoadAsync(
                    details,
                    cancellationToken,
                    isCurrent: IsCurrentSelection),
                IsCurrentSelection))
            {
                return;
            }
            if (_inspectorReloadRequiredAssetId == selectedId)
            {
                _inspectorReloadRequiredAssetId = null;
            }

            StatusMessage = string.Empty;
            UpdateAudioLibrarySelection(details);
        }

        RevealSelectedCommand.NotifyCanExecuteChanged();
        NotifyLifecycleCommands();
    }

    private void UpdateAudioLibrarySelection(
        LibraryAssetDetailsDto? details)
    {
        if (!IsLifecycleActive && details is not null)
        {
            return;
        }

        if (!IsLifecycleActive)
        {
            details = null;
        }

        LibraryQuery query = Filter.AppliedQuery;
        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeLibraryItemsLoader =
                CreateAudioQueueLoader(query);
        Audio.UpdateLibrarySelection(
            details,
            Items.Select(card => card.Card).ToArray(),
            completeLibraryItemsLoader,
            CreateAudioAlbumLoader(details?.AudioMetadata),
            completeLibraryItemsLoader is null
                ? null
                : () => IsAudioLibraryQueueRequestCurrent(query));
        NotifyAudioBatchAppendCanExecuteChanged();
    }

    private void RefreshAudioLibraryBrowseWindow(LibraryQuery query)
    {
        if (!IsLifecycleActive
            || !QueriesEqual(Filter.AppliedQuery, query))
        {
            return;
        }

        Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
            completeLibraryItemsLoader =
                CreateAudioQueueLoader(query);
        Audio.UpdateLibraryBrowseWindow(
            Items.Select(card => card.Card).ToArray(),
            completeLibraryItemsLoader,
            completeAlbumItemsLoader: null,
            completeLibraryItemsCurrent:
                completeLibraryItemsLoader is null
                    ? null
                    : () => IsAudioLibraryQueueRequestCurrent(query));
        NotifyAudioBatchAppendCanExecuteChanged();
    }

    private bool IsAudioLibraryQueueRequestCurrent(
        LibraryQuery query) =>
        _pageSessionActive
        && _lastLoadedQuery is { } loadedQuery
        && QueriesEqual(loadedQuery, query)
        && QueriesEqual(Filter.AppliedQuery, query);

    private Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
        CreateAudioQueueLoader(LibraryQuery query)
    {
        if (!_pageSessionActive
            || !HasMoreLifecycleItems
            || _lifecyclePageQuery is null
            || !QueriesEqual(_lifecyclePageQuery, query)
            || !UsesPagedBrowseQuery(query))
        {
            return null;
        }

        return async cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_pageSessionActive
                || !QueriesEqual(Filter.AppliedQuery, query))
            {
                throw new OperationCanceledException(
                    cancellationToken);
            }

            IReadOnlyList<LibraryAssetDto> complete =
                await _library.SearchAsync(
                    query,
                    cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!_pageSessionActive
                || !QueriesEqual(Filter.AppliedQuery, query))
            {
                throw new OperationCanceledException(
                    cancellationToken);
            }
            return complete;
        };
    }

    private Func<CancellationToken, Task<IReadOnlyList<LibraryAssetDto>>>?
        CreateAudioAlbumLoader(AudioTechnicalMetadata? metadata)
    {
        if (!_pageSessionActive
            || metadata?.Album is not { } album
            || metadata.AlbumArtist is not { } albumArtist)
        {
            return null;
        }

        var query = new LibraryAudioAlbumQuery(
            album.Value,
            albumArtist.Value);
        return async cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_pageSessionActive)
            {
                throw new OperationCanceledException(
                    cancellationToken);
            }
            IReadOnlyList<LibraryAssetDto> tracks =
                await _library.GetAudioAlbumTracksAsync(
                    query,
                    cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!_pageSessionActive)
            {
                throw new OperationCanceledException(
                    cancellationToken);
            }
            return tracks;
        };
    }

    public async Task<bool> RestoreSelectedComicReaderAsync(
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        if (!_pageSessionActive
            || cancellationToken.IsCancellationRequested
            || isCurrent?.Invoke() == false
            || !Selection.IsSingleSelection)
        {
            return false;
        }

        LibraryCardViewModel? selected = Selection.SingleSelectedItem;
        if (selected is not
            {
                IsActiveLifecycle: true,
                MediaKind: MediaKind.Comic
            }
            || SelectedItem?.Id != selected.Id)
        {
            return false;
        }

        Guid selectedId = selected.Id;
        long selectionGeneration = Volatile.Read(ref _selectionGeneration);
        long requestGeneration = Volatile.Read(ref _reloadGeneration);
        if (Inspector.AssetId != selectedId
            || Inspector.MediaKind != MediaKind.Comic)
        {
            return false;
        }

        bool IsCurrentSelection() =>
            _pageSessionActive
            && IsSelectedRequestCurrent(
                selectedId,
                selectionGeneration,
                requestGeneration,
                isCurrent);
        long restoreGeneration = Interlocked.Increment(
            ref _comicReaderRestoreGeneration);
        bool IsCurrentRestore() =>
            IsCurrentSelection()
            && restoreGeneration
                == Volatile.Read(ref _comicReaderRestoreGeneration);
        if (!IsCurrentRestore())
        {
            return false;
        }

        if (Inspector.AssetId == selectedId
            && Inspector.MediaKind == MediaKind.Comic
            && (Inspector.HasActiveComicReaderFor(selectedId)
                || Inspector.ComicReader?.HasVerifiedReaderContent(
                    selectedId) == true))
        {
            return true;
        }

        LibraryAssetDetailsDto? details;
        try
        {
            details = await _library.GetDetailsAsync(
                selectedId,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (IsCurrentRestore())
            {
                _logger?.LogError(
                    exception,
                    "LibraryComicReaderDetailsRetryFailed");
                string message = _strings.Get(
                    UiTextKey.ComicReaderOperationFailed);
                Inspector.SetEditorStatusMessage(message);
                StatusMessage = message;
            }
            return false;
        }
        if (!IsCurrentRestore())
        {
            return false;
        }
        if (details is null || details.Card.Id != selectedId)
        {
            StatusMessage = _strings.Get(UiTextKey.LibraryAssetMissing);
            return false;
        }
        if (details.Card.LifecycleState is not (
                null or LibraryLifecycleState.Active))
        {
            StatusMessage = _strings.Get(
                UiTextKey.LibraryLifecycleBindingChanged);
            return false;
        }
        if (details.Card.MediaKind != MediaKind.Comic)
        {
            return false;
        }

        bool restored = await Inspector.TryLoadComicReaderAsync(
            details,
            cancellationToken,
            IsCurrentRestore);
        if (!IsCurrentRestore())
        {
            return false;
        }

        StatusMessage = restored
            ? string.Empty
            : Inspector.ComicReader?.StatusMessage
                ?? _strings.Get(UiTextKey.ComicReaderOperationFailed);
        return restored;
    }

    [RelayCommand(CanExecute = nameof(CanRevealSelected))]
    private async Task RevealSelectedAsync(CancellationToken cancellationToken)
    {
        LibraryCardViewModel? selected = SelectedItem;
        if (selected is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            AssetRevealResult result = await _reveal.RevealAsync(
                selected.Id,
                cancellationToken);
            StatusMessage = result.Succeeded
                ? string.Empty
                : _strings.Get(UiTextKey.LibraryAssetRevealUnavailable);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanArchiveSelected))]
    private Task ArchiveSelectedAsync(CancellationToken cancellationToken) =>
        ExecuteLifecycleActionAsync(
            LibraryLifecycleAction.Archive,
            cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRemoveSelected))]
    private Task RemoveSelectedAsync(CancellationToken cancellationToken) =>
        ExecuteLifecycleActionAsync(
            LibraryLifecycleAction.Remove,
            cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRestoreSelected))]
    private Task RestoreSelectedAsync(CancellationToken cancellationToken) =>
        ExecuteLifecycleActionAsync(
            LibraryLifecycleAction.Restore,
            cancellationToken);

    private async Task ExecuteLifecycleActionAsync(
        LibraryLifecycleAction action,
        CancellationToken cancellationToken)
    {
        LibraryCardViewModel? selected = SelectedItem;
        if (selected is null
            || _lifecycle is null
            || _lifecycleDialog is null
            || selected.LifecycleVersion is not long lifecycleVersion
            || lifecycleVersion <= 0
            || selected.LifecycleState is null)
        {
            return;
        }

        LibraryLifecycleState state = selected.LifecycleState.Value;
        if (!AllowsLifecycleAction(state, action))
        {
            return;
        }

        string actualFilename = selected.ActualFilename;
        string displayName = string.IsNullOrWhiteSpace(selected.DisplayName)
            ? actualFilename
            : selected.DisplayName;
        Guid assetId = selected.Id;
        long metadataVersion = selected.MetadataVersion;
        long selectionGeneration =
            Volatile.Read(ref _selectionGeneration);
        long reloadGeneration =
            Volatile.Read(ref _reloadGeneration);
        IPreviewReadLease? expectedPreviewLease =
            Inspector.PreviewReadLease;
        if (expectedPreviewLease?.ReadUse.AssetId is Guid previewAssetId
            && previewAssetId != assetId)
        {
            StatusMessage = _strings.Get(
                UiTextKey.LibraryLifecycleBindingChanged);
            return;
        }

        string actionText = LifecycleActionText(action);
        bool committed = false;
        string? committedWarning = null;
        SetLifecycleReceipt(null, []);
        IsBusy = true;
        try
        {
            LibraryLifecycleHostScope scope =
                await _lifecycle.GetScopeAsync(cancellationToken);
            if (!IsLifecycleSelectionCurrent(
                    assetId,
                    selectionGeneration,
                    reloadGeneration)
                || !ReferenceEquals(
                    Inspector.PreviewReadLease,
                    expectedPreviewLease))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.LibraryLifecycleBindingChanged);
                return;
            }

            var request = new LibraryLifecycleRequest(
                scope,
                Guid.NewGuid(),
                assetId,
                action,
                metadataVersion,
                lifecycleVersion);

            Func<Guid, IPreviewReadLease?, CancellationToken, Task<bool>>?
                closePreview =
                _detailPreviewShutdown;
            if (closePreview is not null)
            {
                bool closed = await closePreview(
                    assetId,
                    expectedPreviewLease,
                    cancellationToken);
                if (!closed)
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.LibraryLifecycleBindingChanged);
                    return;
                }
            }
            await Inspector.ResetPreviewForLifecycleActionAsync(
                cancellationToken,
                () => IsLifecycleSelectionCurrent(
                    assetId,
                    selectionGeneration,
                    reloadGeneration));
            if (!IsLifecycleSelectionCurrent(
                    assetId,
                    selectionGeneration,
                    reloadGeneration))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.LibraryLifecycleBindingChanged);
                return;
            }

            LibraryLifecycleResult preview = await _lifecycle.PreviewAsync(
                request,
                cancellationToken);
            if (preview.Status != LibraryLifecycleStatus.Ready
                || preview.Preview is not { } frozenPreview)
            {
                StatusMessage = LifecycleBlockedText(
                    actionText,
                    preview);
                return;
            }

            if (frozenPreview.Request != request
                || !ReferenceEquals(frozenPreview.Binding.Scope, scope)
                || frozenPreview.Binding.AssetId != assetId
                || frozenPreview.Binding.MetadataVersion != metadataVersion
                || frozenPreview.Binding.LifecycleVersion != lifecycleVersion
                || frozenPreview.FromState != state
                || !IsLifecycleSelectionCurrent(assetId, selectionGeneration, reloadGeneration))
            {
                StatusMessage = _strings.Get(UiTextKey.LibraryLifecycleBindingChanged);
                return;
            }

            bool confirmed = await _lifecycleDialog.ConfirmAsync(
                frozenPreview,
                displayName,
                actualFilename,
                cancellationToken);
            if (!confirmed)
            {
                StatusMessage = LifecycleActionText(
                    UiTextKey.LibraryLifecycleActionCancelledFormat,
                    actionText);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!IsLifecycleSelectionCurrent(assetId, selectionGeneration, reloadGeneration))
            {
                StatusMessage = _strings.Get(UiTextKey.LibraryLifecycleBindingChanged);
                return;
            }

            LibraryLifecycleResult result = await _lifecycle.CommitAsync(
                frozenPreview,
                cancellationToken);
            if (result.Status != LibraryLifecycleStatus.Committed
                || result.Operation is null)
            {
                StatusMessage = LifecycleBlockedText(
                    actionText,
                    result);
                return;
            }

            committed = true;
            string[] warnings = result.Issues
                .Select(issue => issue.Code)
                .Where(code => !string.IsNullOrWhiteSpace(code))
                .ToArray();
            SetLifecycleReceipt(
                result.Operation.Intent.Request.OperationId,
                warnings);
            committedWarning = warnings.Length == 0
                ? null
                : string.Join(", ", warnings);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = LifecycleActionText(
                UiTextKey.LibraryLifecycleActionCancelledFormat,
                actionText);
        }
        catch (LibraryLifecycleServiceException exception)
            when (exception.CommitKnowledge
                == LibraryLifecycleCommitKnowledge.Committed)
        {
            committed = true;
            string[] warnings =
                LifecycleExceptionWarnings(exception);
            committedWarning = string.Join(", ", warnings);
            SetLifecycleReceipt(
                exception.Operation?.Intent.Request.OperationId
                    ?? exception.OperationId,
                warnings);
            _logger?.LogWarning(
                "LibraryLifecycleCommittedWithWarning "
                + "Action={Action} OperationId={OperationId} "
                + "Warnings={Warnings}",
                action,
                LastLifecycleOperationId,
                warnings);
        }
        catch (LibraryLifecycleServiceException exception)
        {
            StatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibraryLifecycleActionFailedFormat),
                actionText,
                exception.Code);
        }
        catch (Exception exception)
        {
            _logger?.LogError(
                exception,
                "LibraryLifecycleActionFailed {Action} AssetId={AssetId}",
                action,
                assetId);
            StatusMessage = LifecycleActionText(
                UiTextKey.LibraryLifecycleActionFailed,
                actionText);
        }
        finally
        {
            IsBusy = false;
        }

        if (!committed)
        {
            return;
        }

        try
        {
            await ReloadAsync(cancellationToken);
            StatusMessage = committedWarning is null
                ? LifecycleActionText(
                    UiTextKey.LibraryLifecycleActionCommittedFormat,
                    actionText)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.LibraryLifecycleActionCommittedWithWarningFormat),
                    actionText,
                    committedWarning);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = committedWarning is null
                ? LifecycleActionText(
                    UiTextKey.LibraryLifecycleActionCommittedRefreshCancelledFormat,
                    actionText)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.LibraryLifecycleActionCommittedRefreshCancelledWithWarningsFormat),
                    actionText,
                    committedWarning);
        }
        catch (Exception exception)
        {
            _logger?.LogError(
                exception,
                "LibraryLifecycleCommittedRefreshFailed {Action} AssetId={AssetId}",
                action,
                assetId);
            StatusMessage = committedWarning is null
                ? LifecycleActionText(
                    UiTextKey.LibraryLifecycleActionCommittedRefreshFailedFormat,
                    actionText)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.LibraryLifecycleActionCommittedRefreshFailedWithWarningsFormat),
                    actionText,
                    committedWarning);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveMissingRecord))]
    private async Task RemoveMissingRecordAsync(CancellationToken cancellationToken)
    {
        LibraryMissingRecordViewModel? selected = MissingRecords.SelectedItem;
        string? expectedLibraryDirectory = MissingRecords.ExpectedLibraryDirectory;
        long? expectedLifecycleVersion = selected?.ExpectedLifecycleVersion;
        if (selected is null
            || expectedLifecycleVersion is not long lifecycleVersion
            || lifecycleVersion <= 0
            || string.IsNullOrWhiteSpace(expectedLibraryDirectory)
            || IsBusy)
        {
            return;
        }

        var request = new LibraryRemoveMissingRequest(
            selected.AssetId,
            selected.ExpectedMetadataVersion,
            expectedLibraryDirectory,
            selected.RelativePath,
            lifecycleVersion);
        IsBusy = true;
        bool removalCommitted = false;
        CancellationToken operationToken = cancellationToken;
        LibraryRemoveMissingResult? removalResult = null;
        try
        {
            bool confirmed = await _missingDialog.ConfirmRemovalAsync(
                selected.Record,
                cancellationToken);
            if (!confirmed)
            {
                return;
            }

            BeginActivityCoalescing();
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                operationToken =
                    write?.CancellationToken ?? cancellationToken;
                removalResult = await _missingRecords.RemoveAsync(
                    request,
                    operationToken);
                removalCommitted = removalResult.Succeeded;
                if (!removalResult.Succeeded)
                {
                    StatusMessage = MissingRecordRemovalError(
                        removalResult.ErrorCode);
                    return;
                }

                _batchEditor.InvalidateUndoFor(request.AssetId);
                await ReloadAsync(operationToken);
                StatusMessage = _strings.Get(
                    UiTextKey.LibraryMissingRemoved);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
            StatusMessage = removalResult is
                {
                    Succeeded: false,
                    ErrorCode: not null
                }
                ? MissingRecordRemovalError(removalResult.ErrorCode)
                : removalCommitted
                    ? _strings.Get(
                        UiTextKey.LibraryMissingRemovedRefreshCancelled)
                    : _strings.Get(
                        UiTextKey.LibraryMissingRemovalCancelled);
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "LibraryMissingRecordRemovalFailed");
            StatusMessage = removalResult is
                {
                    Succeeded: false,
                    ErrorCode: not null
                }
                ? MissingRecordRemovalError(removalResult.ErrorCode)
                : removalCommitted
                    ? _strings.Get(
                        UiTextKey.LibraryMissingRemovedRefreshFailed)
                    : _strings.Get(
                        UiTextKey.LibraryMissingRemovalFailed);
        }
        finally
        {
            EndActivityCoalescing();
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCompareMissingRecord))]
    private async Task CompareMissingRecordAsync(
        CancellationToken cancellationToken)
    {
        LibraryMissingRecordComparisonCoordinator? coordinator =
            _missingRecordComparisonCoordinator;
        if (coordinator is null
            || !CanCompareMissingRecord())
        {
            return;
        }

        await coordinator.CompareSelectedAsync(
            MissingRecords,
            IsMissingRecordComparisonHostCurrent,
            cancellationToken);
    }

    [RelayCommand(
        CanExecute = nameof(CanConfirmMissingRecordReassociation))]
    private async Task ConfirmMissingRecordReassociationAsync(
        CancellationToken cancellationToken)
    {
        LibraryMissingReassociationProposal? proposal =
            MissingRecords.ReassociationProposal;
        if (_missingRecordReassociation is null
            || proposal is null
            || MissingRecords.SelectedItem is not
                LibraryMissingRecordViewModel selected
            || selected.AssetId != proposal.AssetId
            || !CanConfirmMissingRecordReassociation())
        {
            return;
        }

        long selectionGeneration =
            Volatile.Read(ref _selectionGeneration);
        var request =
            new LibraryMissingRecordReassociationRequest(
                Guid.NewGuid(),
                proposal.AssetId,
                proposal.ExpectedActualFilename,
                proposal.ExpectedDisplayName,
                proposal.ExpectedLibraryDirectory,
                proposal.ExpectedRelativePath,
                proposal.TargetRelativePath,
                proposal.ExpectedMetadataVersion,
                proposal.ExpectedLifecycleVersion,
                proposal.ExpectedSize,
                proposal.ExpectedSha256,
                proposal.CandidatePath);
        IsBusy = true;
        MissingRecords.BeginReassociation();
        bool committed = false;
        CancellationToken operationToken = cancellationToken;
        LibraryMissingReassociationResult? reassociationResult = null;
        try
        {
            bool confirmed =
                await _missingDialog.ConfirmReassociationAsync(
                    proposal,
                    cancellationToken);
            if (!confirmed)
            {
                return;
            }
            if (!IsMissingRecordReassociationCurrent(
                    proposal,
                    selected,
                    proposal.ExpectedLibraryDirectory,
                    selectionGeneration,
                    cancellationToken))
            {
                return;
            }

            BeginActivityCoalescing();
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                operationToken =
                    write?.CancellationToken ?? cancellationToken;
                if (!IsMissingRecordReassociationCurrent(
                        proposal,
                        selected,
                        proposal.ExpectedLibraryDirectory,
                        selectionGeneration,
                        operationToken))
                {
                    return;
                }
                reassociationResult =
                    await _missingRecordReassociation
                        .ReassociateAsync(
                            request,
                            operationToken);
                if (!IsMissingRecordReassociationCurrent(
                        proposal,
                        selected,
                        proposal.ExpectedLibraryDirectory,
                        selectionGeneration,
                        operationToken))
                {
                    return;
                }
                committed = reassociationResult.Status
                    == LibraryMissingReassociationStatus
                        .Reassociated;
                if (!committed)
                {
                    string failure =
                        MissingRecordReassociationError(
                            reassociationResult.ErrorCode);
                    MissingRecords.ShowReassociationError(
                        failure);
                    StatusMessage = failure;
                    return;
                }

                _batchEditor.InvalidateUndoFor(
                    request.AssetId);
                MissingRecords.ClearAfterReassociation();
                await ReloadAsync(operationToken);
                StatusMessage =
                    reassociationResult.CleanupComplete
                        ? _strings.Get(
                            UiTextKey.LibraryMissingReassociated)
                        : _strings.Get(
                            UiTextKey
                                .LibraryMissingReassociatedCleanupUnconfirmed);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                || operationToken.IsCancellationRequested)
        {
            string message = reassociationResult is
                {
                    Status:
                        LibraryMissingReassociationStatus
                            .Reassociated
                }
                ? _strings.Get(
                    UiTextKey
                        .LibraryMissingReassociatedRefreshCancelled)
                : _strings.Get(
                    UiTextKey.LibraryMissingReassociationCancelled);
            MissingRecords.ShowReassociationError(message);
            StatusMessage = message;
        }
        catch (Exception error)
        {
            _logger?.LogError(
                error,
                "LibraryMissingRecordReassociationFailed");
            string message =
                LibraryMissingRecordReassociationCommandPolicy
                    .ClassifyFailure(
                        committed,
                        reassociationResult?.Status) switch
            {
                LibraryMissingReassociationFailureKind
                    .ReassociatedRefreshFailed =>
                    _strings.Get(
                        UiTextKey
                            .LibraryMissingReassociatedRefreshFailed),
                LibraryMissingReassociationFailureKind
                    .CommitUnknown =>
                    _strings.Get(
                        UiTextKey.LibraryMissingReassociateCommitUnknown),
                _ => reassociationResult is not null
                    ? MissingRecordReassociationError(
                        reassociationResult.ErrorCode)
                    : _strings.Get(
                        UiTextKey.LibraryMissingReassociationFailed)
            };
            MissingRecords.ShowReassociationError(message);
            StatusMessage = message;
        }
        finally
        {
            EndActivityCoalescing();
            MissingRecords.EndReassociation();
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanBatchEdit))]
    private async Task BatchEditAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<LibrarySelectionEntry> selection = Selection.Capture();
        if (selection.Count < 2 || IsBusy)
        {
            return;
        }

        IsBusy = true;
        BeginActivityCoalescing();
        try
        {
            LibraryBatchEditDialogResult result = await _batchDialog.ShowAsync(
                selection,
                cancellationToken);
            if (result.Applied || _batchActivityPending)
            {
                await ReloadAsync(cancellationToken);
            }

            if (result.Applied && result.Result is not null)
            {
                StatusMessage =
                    string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.LibraryBatchUpdatedFormat),
                        result.Result.ChangedCount);
            }
            else if (result.Result is { Succeeded: false } failed)
            {
                StatusMessage = BatchEditError(failed.ErrorCode);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.LibraryBatchCancelled);
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "LibraryBatchEditFailed");
            StatusMessage = _strings.Get(UiTextKey.LibraryBatchOpenFailed);
        }
        finally
        {
            EndActivityCoalescing();
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAppendSelectedAudioToQueue))]
    private async Task AppendSelectedAudioToQueueAsync(
        CancellationToken cancellationToken)
    {
        if (_audioBatchAppendInFlight
            || _audioBatchPlayNextInFlight
            || IsBusy
            || !_pageSessionActive
            || !Audio.ProviderAvailable
            || Audio.IsBusy
            || !TryCaptureSelectedAudioBatch(out LibrarySelectionEntry[] selection))
        {
            return;
        }

        long selectionGeneration = Volatile.Read(ref _selectionGeneration);
        long reloadGeneration = Volatile.Read(ref _reloadGeneration);
        LibraryQuery query = Filter.AppliedQuery;
        bool StillCurrent() => IsAudioBatchStillCurrent(
            selectionGeneration,
            reloadGeneration,
            query);

        _audioBatchAppendInFlight = true;
        BatchAudioAppendStatusMessage = string.Empty;
        BatchAudioPlayNextStatusMessage = string.Empty;
        NotifyAudioBatchAppendCanExecuteChanged();
        try
        {
            AudioLibraryBatchAppendResult? result;
            try
            {
                result = await Audio.AppendLibrarySelectionToQueueAsync(
                    selection,
                    StillCurrent,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                _logger?.LogError(error, "LibraryAudioBatchAppendFailed");
                if (StillCurrent())
                {
                    BatchAudioAppendStatusMessage = _strings.Get(
                        UiTextKey.AudioBatchAppendUnavailable);
                }
                return;
            }

            if (result is not null && StillCurrent())
            {
                BatchAudioAppendStatusMessage = result.Message;
            }
        }
        finally
        {
            _audioBatchAppendInFlight = false;
            NotifyAudioBatchAppendCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanPlaySelectedAudioAfterCurrent))]
    private async Task PlaySelectedAudioAfterCurrentAsync(
        CancellationToken cancellationToken)
    {
        if (_audioBatchAppendInFlight
            || _audioBatchPlayNextInFlight
            || IsBusy
            || !_pageSessionActive
            || !Audio.ProviderAvailable
            || Audio.IsBusy
            || !TryCaptureSelectedAudioBatch(out LibrarySelectionEntry[] selection))
        {
            return;
        }

        long selectionGeneration = Volatile.Read(ref _selectionGeneration);
        long reloadGeneration = Volatile.Read(ref _reloadGeneration);
        LibraryQuery query = Filter.AppliedQuery;
        bool StillCurrent() => IsAudioBatchStillCurrent(
            selectionGeneration,
            reloadGeneration,
            query);

        _audioBatchPlayNextInFlight = true;
        BatchAudioAppendStatusMessage = string.Empty;
        BatchAudioPlayNextStatusMessage = string.Empty;
        NotifyAudioBatchAppendCanExecuteChanged();
        try
        {
            AudioLibraryBatchPlayNextResult? result;
            try
            {
                result = await Audio.PlaceLibrarySelectionAfterCurrentAsync(
                    selection,
                    StillCurrent,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                _logger?.LogError(error, "LibraryAudioBatchPlayNextFailed");
                if (StillCurrent())
                {
                    BatchAudioPlayNextStatusMessage = _strings.Get(
                        UiTextKey.AudioBatchPlayNextFailed);
                }
                return;
            }

            if (result is not null && StillCurrent())
            {
                BatchAudioPlayNextStatusMessage =
                    FormatBatchPlayNextStatus(result);
            }
        }
        finally
        {
            _audioBatchPlayNextInFlight = false;
            NotifyAudioBatchAppendCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndoBatch))]
    private async Task UndoBatchAsync(CancellationToken cancellationToken)
    {
        if (!CanUndoBatch)
        {
            return;
        }

        IsBusy = true;
        BeginActivityCoalescing();
        try
        {
            LibraryBatchUndoResult result;
            await using (IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken))
            {
                result = await _batchEditor.UndoLastAsync(cancellationToken);
            }

            if (result.Succeeded || _batchActivityPending)
            {
                await ReloadAsync(cancellationToken);
            }

            StatusMessage = result.Succeeded
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.LibraryBatchUndoCompletedFormat),
                    result.RestoredCount)
                : UndoError(result.ErrorCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = _strings.Get(UiTextKey.LibraryBatchUndoCancelled);
        }
        catch (Exception)
        {
            StatusMessage = _strings.Get(UiTextKey.LibraryBatchUndoFailed);
        }
        finally
        {
            EndActivityCoalescing();
            IsBusy = false;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        _ = value;
        InvalidateLifecyclePaging();
        NotifyLibraryEmptyResults();
        if (!_settingSearch)
        {
            _ = ApplySearchSafeAsync();
        }
    }

    partial void OnSelectedItemChanged(LibraryCardViewModel? value)
    {
        Inspector.SetCurrentSelectionAssetId(value?.Id);
        InvalidateSoftwareLaunchReview();
        SoftwareLaunchReviewStatusMessage = string.Empty;
        if (!ReferenceEquals(_favoriteCard, value))
        {
            if (_favoriteCard is not null)
            {
                _favoriteCard.PropertyChanged -=
                    OnFavoriteCardPropertyChanged;
            }
            _favoriteCard = value;
            if (_favoriteCard is not null)
            {
                _favoriteCard.PropertyChanged +=
                    OnFavoriteCardPropertyChanged;
            }
            OnPropertyChanged(nameof(FavoriteActionText));
            OnPropertyChanged(nameof(FavoriteGlyph));
        }

        if (!_settingSelection)
        {
            Interlocked.Increment(ref _searchTargetGeneration);
            SoftwareLaunchStatusMessage = string.Empty;
            _ = SelectSafeAsync(value);
        }
        NotifySoftwareLaunchCommand();
        NotifyFavoriteCommand();
    }

    private void OnInspectorPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName
            is nameof(LibraryInspectorViewModel.SelectedSoftwareLaunchEntry)
                or nameof(LibraryInspectorViewModel
                    .HasLoadedSoftwareCatalogSnapshot)
                or nameof(LibraryInspectorViewModel.IsSoftwareCatalogLoading)
                or nameof(LibraryInspectorViewModel.AssetId)
                or nameof(LibraryInspectorViewModel.MediaKind))
        {
            if (args.PropertyName
                == nameof(LibraryInspectorViewModel
                    .SelectedSoftwareLaunchEntry))
            {
                InvalidateSoftwareLaunchReview();
                SoftwareLaunchReviewStatusMessage = string.Empty;
            }
            NotifySoftwareLaunchCommand();
        }
    }

    private void OnFavoriteCardPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName
                is nameof(LibraryCardViewModel.IsFavorite)
                    or nameof(LibraryCardViewModel.FavoriteVersion)
                    or nameof(LibraryCardViewModel.CanToggleFavorite)
                    or nameof(LibraryCardViewModel.FavoriteActionText)
                    or nameof(LibraryCardViewModel.FavoriteGlyph))
        {
            OnPropertyChanged(nameof(FavoriteActionText));
            OnPropertyChanged(nameof(FavoriteGlyph));
            NotifyFavoriteCommand();
        }
    }

    partial void OnBatchAudioAppendStatusMessageChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(BatchAudioAppendStatusVisibility));
    }

    partial void OnBatchAudioPlayNextStatusMessageChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(BatchAudioPlayNextStatusVisibility));
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        RefreshCommand.NotifyCanExecuteChanged();
        RevealSelectedCommand.NotifyCanExecuteChanged();
        NotifyLifecycleCommands();
        NotifyFavoriteCommand();
        BatchEditCommand.NotifyCanExecuteChanged();
        NotifyAudioBatchAppendCanExecuteChanged();
        RemoveMissingRecordCommand.NotifyCanExecuteChanged();
        CompareMissingRecordCommand.NotifyCanExecuteChanged();
        ConfirmMissingRecordReassociationCommand
            .NotifyCanExecuteChanged();
        NotifyLifecyclePagingPresentation();
        UndoBatchCommand.NotifyCanExecuteChanged();
        ChooseComicFolderForImportCommand.NotifyCanExecuteChanged();
        ConfirmComicFolderImportCommand.NotifyCanExecuteChanged();
        OpenSoftwareImportCommand.NotifyCanExecuteChanged();
        NotifyLibraryEmptyResults();
        NotifyUndoPresentation();
    }

    partial void OnIsRefreshingChanged(bool value)
    {
        _ = value;
        RefreshCommand.NotifyCanExecuteChanged();
        CompareMissingRecordCommand.NotifyCanExecuteChanged();
        ConfirmMissingRecordReassociationCommand
            .NotifyCanExecuteChanged();
        ReviewSelectedSoftwareLaunchEntryCommand.NotifyCanExecuteChanged();
        NotifyLifecyclePagingPresentation();
        NotifyLibraryEmptyResults();
    }

    partial void OnIsLoadingLifecyclePageChanged(bool value)
    {
        _ = value;
        NotifyLifecyclePagingPresentation();
    }

    private async Task<bool> ReloadAsync(
        CancellationToken cancellationToken,
        bool skipIfUnavailable = false,
        bool forceSelectedDetails = false,
        Func<bool>? isCurrent = null) =>
        (await ReloadCoreAsync(
            cancellationToken,
            skipIfUnavailable,
            forceSelectedDetails,
            isCurrent)).ContentChanged;

    private async Task<ReloadResult> ReloadCoreAsync(
        CancellationToken cancellationToken,
        bool skipIfUnavailable = false,
        bool forceSelectedDetails = false,
        Func<bool>? isCurrent = null,
        FavoriteRefreshOwner? favoriteOwner = null,
        long? inheritedGeneration = null,
        long? readingProgressCommitGeneration = null,
        bool skipSelectedDetails = false,
        bool captureSelectionAtPublication = false,
        bool? forceFullBrowse = null)
    {
        bool hadLifecyclePaging = _lifecyclePagingActive;
        int previouslyLoadedCount = Items.Count;
        if (isCurrent?.Invoke() == false)
        {
            return new(ReloadOutcome.Superseded, false);
        }
        if (favoriteOwner is not null
            && !IsFavoriteRefreshOwnerCurrent(favoriteOwner))
        {
            return new(ReloadOutcome.Superseded, false);
        }
        RefreshComicFolderImportCoordinationStatus();
        long generation;
        if (inheritedGeneration is long inherited)
        {
            generation = inherited;
            await _reloadGate.WaitAsync(cancellationToken);
        }
        else if (skipIfUnavailable)
        {
            bool entered = await _reloadGate.WaitAsync(
                TimeSpan.Zero,
                cancellationToken);
            if (!entered)
            {
                return new(ReloadOutcome.Skipped, false);
            }

            generation = Interlocked.Increment(ref _reloadGeneration);
            favoriteOwner?.LinkReloadGeneration(generation);
        }
        else
        {
            generation = Interlocked.Increment(ref _reloadGeneration);
            favoriteOwner?.LinkReloadGeneration(generation);
            await _reloadGate.WaitAsync(cancellationToken);
        }

        try
        {
            // Currentness withdraws publication rights only. The reload-gate
            // release remains the original call's finally obligation.
            if (skipIfUnavailable && !_pageSessionActive)
            {
                return new(ReloadOutcome.Skipped, false);
            }
            if (readingProgressCommitGeneration is long requiredCommit
                && HasAppliedReadingProgressCommit(requiredCommit))
            {
                return new(ReloadOutcome.Completed, false);
            }
            if (!IsCurrentReload(generation, isCurrent))
            {
                return new(ReloadOutcome.Superseded, false);
            }
            InvalidateSoftwareLaunchReview();
            Inspector.ClearSelectedSoftwareLaunchEntry();
            SoftwareLaunchReviewStatusMessage = string.Empty;
            BeginLifecyclePagingRefresh();
            Guid? selectedId =
                favoriteOwner?.AssetId ?? SelectedItem?.Id;
            Guid[] selectedIdsBefore = Selection.SelectedIds.ToArray();
            bool queryStartedWhileConfigured =
                IsStartupReadyForLibraryEmptyResults();
            long emptyResultsEligibilityGeneration =
                Volatile.Read(ref _emptyResultsEligibilityGeneration);
            _lastVerifiedEmptyResultsQuery = null;
            NotifyLibraryEmptyResults();
            LibraryQuery query =
                favoriteOwner?.Query ?? Filter.AppliedQuery;
            bool publishFullBrowse = forceFullBrowse
                ?? (_forceFullBrowseQuery is { } forcedQuery
                    && QueriesEqual(forcedQuery, query));
            bool preserveLifecycleWindow =
                hadLifecyclePaging
                && _lastLoadedQuery is { } previousQuery
                && QueriesEqual(previousQuery, query)
                && !publishFullBrowse
                && UsesPagedBrowseQuery(query);
            long queryReadingProgressCommitGeneration =
                Volatile.Read(
                    ref _readingProgressCommitGeneration);
            Task<InitialLibraryCards> cardsTask =
                LoadInitialCardsAsync(
                    query,
                    preserveLifecycleWindow
                        ? previouslyLoadedCount
                        : 0,
                    preserveLifecycleWindow
                        ? selectedIdsBefore
                        : [],
                    cancellationToken,
                    publishFullBrowse);
            Task<LibraryMissingRecordListDto> missingTask =
                _missingRecords.SearchAsync(
                    new LibraryMissingRecordQuery(null),
                    cancellationToken);
            await Task.WhenAll(cardsTask, missingTask);
            InitialLibraryCards initialCards = await cardsTask;
            IReadOnlyList<LibraryAssetDto> cards = initialCards.Items;
            LibraryMissingRecordListDto missing = await missingTask;
            if (skipIfUnavailable && !_pageSessionActive)
            {
                return new(ReloadOutcome.Skipped, false);
            }
            if (!IsCurrentReload(generation, isCurrent))
            {
                return new(ReloadOutcome.Superseded, false);
            }

            CardRefreshResult? refresh =
                await BuildCardsAsync(
                    cards,
                    cancellationToken,
                    selectedIdForRefresh: favoriteOwner?.AssetId,
                    isCurrent: isCurrent);
            if (refresh is null)
            {
                return new(ReloadOutcome.Superseded, false);
            }
            if (captureSelectionAtPublication
                && favoriteOwner is null)
            {
                selectedId = SelectedItem?.Id;
                selectedIdsBefore = Selection.SelectedIds.ToArray();
            }
            if (skipIfUnavailable && !_pageSessionActive)
            {
                return new(ReloadOutcome.Skipped, false);
            }
            if (!IsCurrentReload(generation, isCurrent))
            {
                return new(ReloadOutcome.Superseded, false);
            }

            bool structureChanged = !Items.SequenceEqual(refresh.Items);
            if (!IsCurrentReload(generation, isCurrent))
            {
                return new(ReloadOutcome.Superseded, false);
            }
            Guid? lostInspectorAssetId = null;
            if (skipSelectedDetails
                && _inspectorReleaseRequiredAssetId
                    is Guid pendingReleaseId
                && Inspector.AssetId == pendingReleaseId
                && Selection.SelectedIds.All(
                    id => id != pendingReleaseId)
                && refresh.Items.All(
                    item => item.Id != pendingReleaseId))
            {
                lostInspectorAssetId = pendingReleaseId;
            }
            if (skipSelectedDetails
                && selectedId is Guid retainedId
                && Inspector.AssetId == retainedId
                && refresh.Items.All(
                    item => item.Id != retainedId))
            {
                lostInspectorAssetId = retainedId;
                _inspectorReleaseRequiredAssetId = retainedId;
                _inspectorReloadRequiredAssetId = retainedId;
            }
            if (skipSelectedDetails
                && selectedId is Guid changedId
                && Inspector.AssetId == changedId
                && refresh.PendingUpdates.Any(
                    update => update.Item.Id == changedId))
            {
                // The old details stay hidden unless still selected. A later
                // user selection must not take SelectAsync's same-ID shortcut.
                _inspectorReloadRequiredAssetId = changedId;
            }

            bool selectionChanged = false;
            InvalidateMissingRecordComparison(clearPresentation: false);
            bool missingChanged = MissingRecords.Apply(missing);
            bool favoriteExpectedClear =
                favoriteOwner is
                {
                    DesiredIsFavorite: false
                }
                && favoriteOwner.Query.FavoriteFilter
                    == LibraryFavoriteFilter.OnlyFavorites
                && refresh.Items.All(
                    item => item.Id != favoriteOwner.AssetId);

            if (structureChanged)
            {
                if (!IsCurrentReload(generation, isCurrent))
                {
                    return new(ReloadOutcome.Superseded, false);
                }
                GridItemsReplacing?.Invoke(this, EventArgs.Empty);
                try
                {
                    if (!IsCurrentReload(generation, isCurrent))
                    {
                        return new(ReloadOutcome.Superseded, false);
                    }
                    long selectionGenerationBeforeReconcile =
                        favoriteExpectedClear
                            ? Volatile.Read(ref _selectionGeneration)
                            : 0;
                    if (favoriteExpectedClear
                        && (favoriteOwner!.SelectionTransferConfirmed
                            || favoriteOwner.OriginalSelectionGeneration
                                != selectionGenerationBeforeReconcile))
                    {
                        return new(ReloadOutcome.Superseded, false);
                    }

                    StableCollectionUpdater.ApplyById(
                        Items,
                        refresh.Items,
                        item => item.Id);
                    ApplyCardUpdates(refresh.PendingUpdates);
                    Selection.Reconcile(Items);
                    if (favoriteExpectedClear
                        && (Volatile.Read(ref _selectionGeneration)
                                != selectionGenerationBeforeReconcile
                            || Selection.SelectedCount != 0))
                    {
                        return new(ReloadOutcome.Superseded, false);
                    }

                    selectionChanged = !selectedIdsBefore.SequenceEqual(
                        Selection.SelectedIds);
                    long reconcileSelectionGeneration =
                        selectionGenerationBeforeReconcile;
                    if (selectionChanged)
                    {
                        reconcileSelectionGeneration =
                            Interlocked.Increment(
                                ref _selectionGeneration);
                    }

                    LibraryCardViewModel? selected = Selection.SingleSelectedItem;
                    if (selected is null
                        && selectedId.HasValue
                        && Selection.SelectedCount == 0)
                    {
                        selected = Items.FirstOrDefault(
                            item => item.Id == selectedId.Value);
                    }

                    SetSelectedItemSilently(selected);
                    if (favoriteExpectedClear)
                    {
                        if (!selectionChanged
                            || reconcileSelectionGeneration
                                != unchecked(
                                    selectionGenerationBeforeReconcile + 1)
                            || Volatile.Read(ref _selectionGeneration)
                                != reconcileSelectionGeneration
                            || Selection.SelectedCount != 0
                            || SelectedItem is not null
                            || selected is not null)
                        {
                            return new(ReloadOutcome.Superseded, false);
                        }

                        favoriteOwner!.ConfirmSelectionTransfer(
                            reconcileSelectionGeneration);
                    }
                }
                finally
                {
                    GridItemsReplaced?.Invoke(this, EventArgs.Empty);
                }
                if (!IsCurrentReload(generation, isCurrent))
                {
                    return new(ReloadOutcome.Superseded, false);
                }
            }
            else
            {
                if (favoriteExpectedClear)
                {
                    return new(ReloadOutcome.Superseded, false);
                }
                if (!IsCurrentReload(generation, isCurrent))
                {
                    return new(ReloadOutcome.Superseded, false);
                }
                ApplyCardUpdates(refresh.PendingUpdates);
            }

            if (lostInspectorAssetId is Guid lostAssetId)
            {
                bool IsInspectorReleaseCurrent() =>
                    !cancellationToken.IsCancellationRequested
                    && _pageSessionActive
                    && (isCurrent?.Invoke() != false)
                    && generation
                        == Volatile.Read(ref _reloadGeneration)
                    && QueriesEqual(
                        Filter.AppliedQuery,
                        query)
                    && Items.All(item => item.Id != lostAssetId)
                    && Selection.SelectedIds.All(
                        id => id != lostAssetId)
                    && !Inspector.Metadata.HasPendingChanges
                    && IsMediaHostAccepting()
                    && Inspector.AssetId == lostAssetId;
                if (!IsInspectorReleaseCurrent())
                {
                    return new(ReloadOutcome.Superseded, false);
                }
                LibraryInspectorSelectionClearOutcome clearOutcome =
                    await Inspector
                    .TryClearSelectionPresentationWithoutMetadataWriteAsync(
                        lostAssetId,
                        cancellationToken,
                        IsInspectorReleaseCurrent);
                if (clearOutcome
                    == LibraryInspectorSelectionClearOutcome.Superseded)
                {
                    return IsReadingProgressRefreshTemporarilyBlocked()
                        ? new(ReloadOutcome.Deferred, false)
                        : new(ReloadOutcome.Stale, false);
                }
                if (clearOutcome
                    == LibraryInspectorSelectionClearOutcome.Failed)
                {
                    if (!IsInspectorReleaseCurrent())
                    {
                        return new(ReloadOutcome.Stale, false);
                    }
                    StatusMessage = _strings.Get(
                        UiTextKey.ComicReaderSessionCleanupFailed);
                    return new(ReloadOutcome.Failed, false);
                }
                if (_inspectorReloadRequiredAssetId
                    == lostAssetId)
                {
                    _inspectorReloadRequiredAssetId = null;
                }
                if (_inspectorReleaseRequiredAssetId
                    == lostAssetId)
                {
                    _inspectorReleaseRequiredAssetId = null;
                }
            }

            if (!skipSelectedDetails
                && Inspector.AssetId.HasValue
                && Items.All(item => item.Id != Inspector.AssetId.Value))
            {
                long resetSelectionGeneration =
                    Volatile.Read(ref _selectionGeneration);
                bool IsInspectorResetCurrent() =>
                    (!skipIfUnavailable || _pageSessionActive)
                    && generation == Volatile.Read(ref _reloadGeneration)
                    && (isCurrent?.Invoke() != false)
                    && resetSelectionGeneration
                        == Volatile.Read(ref _selectionGeneration);
                bool resetSucceeded = await Inspector.TryResetAsync(
                    cancellationToken,
                    IsInspectorResetCurrent);
                if (!resetSucceeded)
                {
                    if (skipIfUnavailable && !_pageSessionActive)
                    {
                        return new(ReloadOutcome.Skipped, false);
                    }
                    if (!IsInspectorResetCurrent())
                    {
                        return new(ReloadOutcome.Superseded, false);
                    }
                    throw new InvalidOperationException(
                        "comic_reader.reset_incomplete");
                }
            }
            else if (!skipSelectedDetails
                && Selection.SingleSelectedItem is not null
                && !Inspector.Metadata.HasPendingChanges
                && (forceSelectedDetails
                    || refresh.SelectedCardChanged
                    || selectionChanged))
            {
                SelectedDetailsReloadOutcome detailsOutcome =
                    await ReloadSelectedDetailsAsync(
                    cancellationToken,
                    isCurrent);
                if (detailsOutcome ==
                    SelectedDetailsReloadOutcome.Superseded)
                {
                    return new(ReloadOutcome.Superseded, false);
                }
                if (detailsOutcome ==
                    SelectedDetailsReloadOutcome.Failed)
                {
                    throw new InvalidOperationException(
                        "library.selected_details_refresh_failed");
                }
            }

            if (skipIfUnavailable && !_pageSessionActive)
            {
                return new(ReloadOutcome.Skipped, false);
            }
            if (!IsCurrentReload(generation, isCurrent))
            {
                return new(ReloadOutcome.Superseded, false);
            }
            RevealSelectedCommand.NotifyCanExecuteChanged();
            NotifyLifecycleCommands();
            NotifyFavoriteCommand();
            BatchEditCommand.NotifyCanExecuteChanged();
            NotifyAudioBatchAppendCanExecuteChanged();
            if (!IsCurrentReload(generation, isCurrent))
            {
                return new(ReloadOutcome.Superseded, false);
            }
            _lifecyclePagingActive = initialCards.IsPaged;
            _lifecycleHasMore = initialCards.HasMore;
            _lifecyclePageCursor = initialCards.NextCursor;
            _lifecyclePageQuery = initialCards.IsPaged ? query : null;
            _forceFullBrowseQuery =
                publishFullBrowse ? query : null;
            NotifyLifecyclePagingPresentation();
            favoriteOwner?.ConfirmPublication();
            _lastLoadedQuery = query;
            RefreshAudioLibraryBrowseWindow(query);
            _lastVerifiedEmptyResultsQuery = queryStartedWhileConfigured
                && IsStartupReadyForLibraryEmptyResults()
                && emptyResultsEligibilityGeneration
                    == Volatile.Read(
                        ref _emptyResultsEligibilityGeneration)
                ? query
                : null;
            NotifyLibraryEmptyResults();
            if (query.ReadingProgress.IsResumeFilter())
            {
                Volatile.Write(
                    ref _lastAppliedReadingProgressCommitGeneration,
                    queryReadingProgressCommitGeneration);
            }
            return new(
                ReloadOutcome.Completed,
                structureChanged
                    || refresh.AnyCardChanged
                    || missingChanged);
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    private async Task<InitialLibraryCards> LoadInitialCardsAsync(
        LibraryQuery query,
        int preserveVisibleCount,
        IReadOnlyList<Guid> selectedIdsToPreserve,
        CancellationToken cancellationToken,
        bool forceFullBrowse)
    {
        if (_pagedLibrary is null
            || forceFullBrowse
            || !UsesPagedBrowseQuery(
                query,
                ignoreFullBrowseOverride: true))
        {
            return new(
                await _library.SearchAsync(query, cancellationToken),
                IsPaged: false,
                HasMore: false,
                NextCursor: null);
        }

        LibraryPageCursor? cursor = null;
        var items = new List<LibraryAssetDto>(
            Math.Max(LifecyclePageSize, preserveVisibleCount));
        var ids = new HashSet<Guid>();
        HashSet<Guid> selected = selectedIdsToPreserve.ToHashSet();
        while (true)
        {
            LibraryPageResult page = await _pagedLibrary.SearchAsync(
                new LibraryPageRequest(query, cursor, LifecyclePageSize),
                cancellationToken);
            if (page.Status != LibraryPageResultStatus.Success)
            {
                throw new InvalidOperationException(
                    page.ErrorCode ?? "library.page_initial_cursor_invalid");
            }
            foreach (LibraryAssetDto item in page.Items)
            {
                if (!ids.Add(item.Id))
                {
                    throw new InvalidOperationException(
                        "library.page_duplicate_asset");
                }
                items.Add(item);
            }
            bool selectionPreserved = selected.All(ids.Contains);
            if (!page.HasMore
                || items.Count >= preserveVisibleCount
                    && (selected.Count == 0 || selectionPreserved))
            {
                return new(
                    items.ToArray(),
                    IsPaged: true,
                    page.HasMore,
                    page.HasMore
                        ? page.NextCursor
                        : null);
            }
            if (page.NextCursor is null)
            {
                throw new InvalidOperationException(
                    "library.page_cursor_missing");
            }
            cursor = page.NextCursor;
        }
    }

    private bool UsesPagedBrowseQuery(
        LibraryQuery query,
        bool ignoreFullBrowseOverride = false) =>
        query.LifecycleState != LibraryLifecycleState.Active
        || query.Media == LibraryMediaFilter.Image
        || (IsUnrestrictedActiveMediaBrowse(
                query,
                LibraryMediaFilter.All)
            || IsUnrestrictedActiveMediaBrowse(
                query,
                LibraryMediaFilter.EBook)
            || IsUnrestrictedActiveMediaBrowse(
                query,
                LibraryMediaFilter.Audio)
            || IsUnrestrictedActiveMediaBrowse(
                query,
                LibraryMediaFilter.Video)
            || IsUnrestrictedActiveMediaBrowse(
                query,
                LibraryMediaFilter.Comic)
            || IsUnrestrictedActiveMediaBrowse(
                query,
                LibraryMediaFilter.Software))
            && (ignoreFullBrowseOverride
                || _forceFullBrowseQuery is null
                || !QueriesEqual(_forceFullBrowseQuery, query));

    private static bool IsUnrestrictedActiveMediaBrowse(
        LibraryQuery query,
        LibraryMediaFilter media) =>
        query.LifecycleState == LibraryLifecycleState.Active
        && query.Media == media
        && query.SearchText is null
        && query.AuthorIds.Count == 0
        && query.SeriesId is null
        && query.TagIds.Count == 0
        && !query.MissingAuthors
        && !query.MissingSeries
        && !query.MissingTags
        && query.DisplayName == LibraryDisplayNameFilter.All
        && query.ReadingProgress == LibraryReadingProgressFilter.All
        && query.FavoriteFilter == LibraryFavoriteFilter.All;

    private async Task LoadMoreLifecyclePageAsync(
        CancellationToken cancellationToken)
    {
        await LoadMoreLifecyclePageCoreAsync(cancellationToken);
    }

    public async Task<bool> LoadAllLifecycleItemsAsync(
        CancellationToken cancellationToken)
    {
        while (HasMoreLifecycleItems)
        {
            if (!CanLoadMoreLifecyclePage())
            {
                return false;
            }
            int before = Items.Count;
            bool advanced =
                await LoadMoreLifecyclePageCoreAsync(cancellationToken);
            if (!advanced || Items.Count == before && HasMoreLifecycleItems)
            {
                return false;
            }
        }
        return true;
    }

    private async Task<bool> LoadMoreLifecyclePageCoreAsync(
        CancellationToken cancellationToken)
    {
        if (!CanLoadMoreLifecyclePage()
            || _pagedLibrary is null
            || _lifecyclePageQuery is not { } query
            || _lifecyclePageCursor is not { } cursor)
        {
            return false;
        }

        long reloadGeneration = Volatile.Read(ref _reloadGeneration);
        long pageGeneration = Volatile.Read(ref _lifecyclePageGeneration);
        bool IsCurrent()
        {
            return !cancellationToken.IsCancellationRequested
                && _pageSessionActive
                && !IsBusy
                && !IsRefreshing
                && !Inspector.Metadata.HasPendingChanges
                && IsMediaHostAccepting()
                && reloadGeneration
                    == Volatile.Read(ref _reloadGeneration)
                && pageGeneration
                    == Volatile.Read(ref _lifecyclePageGeneration)
                && _lifecyclePagingActive
                && _lifecycleHasMore
                && Equals(_lifecyclePageCursor, cursor)
                && _lifecyclePageQuery is { } currentPageQuery
                && QueriesEqual(currentPageQuery, query)
                && QueriesEqual(Filter.AppliedQuery, query);
        }

        IsLoadingLifecyclePage = true;
        try
        {
            await _reloadGate.WaitAsync(cancellationToken);
            try
            {
                if (!IsCurrent())
                {
                    return false;
                }
                LibraryPageResult page = await _pagedLibrary.SearchAsync(
                    new LibraryPageRequest(
                        query,
                        cursor,
                        LifecyclePageSize),
                    cancellationToken);
                if (!IsCurrent())
                {
                    return false;
                }
                if (page.Status != LibraryPageResultStatus.Success)
                {
                    InvalidateLifecyclePaging();
                    StatusMessage = _strings.Get(
                        UiTextKey.LibraryLoadMoreStale);
                    return false;
                }
                if (page.HasMore && page.NextCursor is null)
                {
                    throw new InvalidOperationException(
                        "library.page_cursor_missing");
                }

                HashSet<Guid> existing =
                    Items.Select(item => item.Id).ToHashSet();
                if (page.Items.Any(item => existing.Contains(item.Id)))
                {
                    InvalidateLifecyclePaging();
                    StatusMessage = _strings.Get(
                        UiTextKey.LibraryLoadMoreStale);
                    return false;
                }
                CardRefreshResult? refresh = await BuildCardsAsync(
                    page.Items,
                    cancellationToken,
                    isCurrent: IsCurrent);
                if (refresh is null || !IsCurrent())
                {
                    return false;
                }
                foreach (LibraryCardViewModel item in refresh.Items)
                {
                    Items.Add(item);
                }
                Selection.Reconcile(Items);
                _lifecyclePageCursor = page.NextCursor;
                _lifecycleHasMore = page.HasMore;
                NotifyLifecyclePagingPresentation();
                RefreshAudioLibraryBrowseWindow(query);
                NotifyLibraryEmptyResults();
                return true;
            }
            finally
            {
                _reloadGate.Release();
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error)
        {
            if (IsCurrent())
            {
                _logger?.LogError(
                    error,
                    "LibraryLifecyclePageLoadFailed");
                StatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.LibraryLoadMoreFailedFormat),
                    error.Message);
            }
            return false;
        }
        finally
        {
            IsLoadingLifecyclePage = false;
            NotifyLifecyclePagingPresentation();
        }
    }

    private bool CanLoadMoreLifecyclePage() =>
        HasMoreLifecycleItems
        && _pagedLibrary is not null
        && _pageSessionActive
        && !IsBusy
        && !IsRefreshing
        && !IsLoadingLifecyclePage
        && !Inspector.Metadata.HasPendingChanges
        && IsMediaHostAccepting()
        && UsesPagedBrowseQuery(Filter.AppliedQuery)
        && _lifecyclePageQuery is { } pageQuery
        && QueriesEqual(Filter.AppliedQuery, pageQuery);

    private void InvalidateLifecyclePaging()
    {
        Interlocked.Increment(ref _lifecyclePageGeneration);
        LoadMoreLifecyclePageCommand.Cancel();
        _lifecyclePagingActive = false;
        _lifecycleHasMore = false;
        _lifecyclePageCursor = null;
        _lifecyclePageQuery = null;
        NotifyLifecyclePagingPresentation();
    }

    private void BeginLifecyclePagingRefresh()
    {
        Interlocked.Increment(ref _lifecyclePageGeneration);
        LoadMoreLifecyclePageCommand.Cancel();
        NotifyLifecyclePagingPresentation();
    }

    internal readonly record struct LifecycleSelectAllTicket(
        long ReloadGeneration,
        LibraryQuery Query);

    private void NotifyLifecyclePagingPresentation()
    {
        OnPropertyChanged(nameof(HasMoreLifecycleItems));
        OnPropertyChanged(nameof(LifecycleLoadMoreVisibility));
        LoadMoreLifecyclePageCommand.NotifyCanExecuteChanged();
    }

    private async Task<CardRefreshResult?> BuildCardsAsync(
        IReadOnlyList<LibraryAssetDto> cards,
        CancellationToken cancellationToken,
        Guid? selectedIdForRefresh = null,
        Func<bool>? isCurrent = null)
    {
        Dictionary<Guid, LibraryCardViewModel> existing = Items
            .ToDictionary(item => item.Id);
        Guid? selectedId =
            selectedIdForRefresh ?? Selection.SingleSelectedItem?.Id;
        var refreshed = new List<LibraryCardViewModel>(cards.Count);
        var pendingUpdates = new List<CardUpdate>();
        bool selectedCardChanged = false;
        bool anyCardChanged = false;
        foreach (LibraryAssetDto card in cards)
        {
            bool found = existing.TryGetValue(
                card.Id,
                out LibraryCardViewModel? item);
            bool cardChanged = !found || item!.Card != card;
            anyCardChanged |= cardChanged;
            if (!cardChanged)
            {
                refreshed.Add(item!);
                continue;
            }

            ImageSource? thumbnail = await ResolveThumbnailAsync(
                card,
                cancellationToken);
            if (isCurrent?.Invoke() == false)
            {
                return null;
            }
            if (item is not null)
            {
                pendingUpdates.Add(new CardUpdate(item, card, thumbnail));
                if (selectedId == card.Id)
                {
                    selectedCardChanged = true;
                }
            }

            refreshed.Add(item
                ?? new LibraryCardViewModel(
                    card,
                    _strings,
                    thumbnail));
        }

        return new CardRefreshResult(
            refreshed,
            selectedCardChanged,
            anyCardChanged || refreshed.Count != existing.Count,
            pendingUpdates);
    }

    private static void ApplyCardUpdates(
        IReadOnlyList<CardUpdate> updates)
    {
        foreach (CardUpdate update in updates)
        {
            update.Item.Update(update.Card, update.Thumbnail);
        }
    }

    private async Task<ImageSource?> ResolveThumbnailAsync(
        LibraryAssetDto card,
        CancellationToken cancellationToken)
    {
        if (!IsLifecycleActive
            || card.MediaKind != MediaKind.Image
            || card.LifecycleState == LibraryLifecycleState.Archived
            || card.LifecycleState == LibraryLifecycleState.Removed)
        {
            return null;
        }

        try
        {
            return await _thumbnailLoader.LoadAsync(
                new MetadataOwner(MetadataOwnerKind.MediaAsset, card.Id),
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
        catch (Exception exception)
        {
            _logger?.LogDebug(
                exception,
                "LibraryThumbnailLoadFailed AssetId={AssetId}",
                card.Id);
            return null;
        }
    }

    private async Task<SelectedDetailsReloadOutcome>
        ReloadSelectedDetailsAsync(
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        if (isCurrent?.Invoke() == false)
        {
            return SelectedDetailsReloadOutcome.Superseded;
        }
        LibraryCardViewModel? selected = Selection.SingleSelectedItem;
        if (selected is null)
        {
            return SelectedDetailsReloadOutcome.Completed;
        }

        Guid selectedId = selected.Id;
        long selectedGeneration = Volatile.Read(ref _selectionGeneration);
        long requestGeneration = Volatile.Read(ref _reloadGeneration);
        bool IsCurrentSelection() =>
            IsSelectedRequestCurrent(
                selectedId,
                selectedGeneration,
                requestGeneration,
                isCurrent);
        SelectedDetailsReloadOutcome InspectorOutcome(bool succeeded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrentSelection())
            {
                return SelectedDetailsReloadOutcome.Superseded;
            }
            return succeeded
                ? SelectedDetailsReloadOutcome.Completed
                : SelectedDetailsReloadOutcome.Failed;
        }
        if (!IsLifecycleActive)
        {
            UpdateAudioLibrarySelection(null);
            if (selected.LifecycleState is not (
                    LibraryLifecycleState.Archived
                    or LibraryLifecycleState.Removed)
                || selected.LifecycleVersion is not long lifecycleVersion
                || lifecycleVersion <= 0)
            {
                bool resetSucceeded = await Inspector.TryResetAsync(
                    cancellationToken,
                    IsCurrentSelection);
                SelectedDetailsReloadOutcome outcome =
                    InspectorOutcome(resetSucceeded);
                if (outcome == SelectedDetailsReloadOutcome.Completed)
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.LibraryLifecycleBindingUnknown);
                }
                return outcome;
            }

            LibraryMetadataOnlyDetailsDto? metadata =
                await _library.GetMetadataOnlyDetailsAsync(
                    new LibraryMetadataOnlyDetailsRequest(
                        selectedId,
                        selected.LifecycleState.Value,
                        lifecycleVersion),
                    cancellationToken);
            if (!IsCurrentSelection())
            {
                return SelectedDetailsReloadOutcome.Superseded;
            }

            if (metadata is null)
            {
                bool resetSucceeded = await Inspector.TryResetAsync(
                    cancellationToken,
                    IsCurrentSelection);
                SelectedDetailsReloadOutcome outcome =
                    InspectorOutcome(resetSucceeded);
                if (outcome == SelectedDetailsReloadOutcome.Completed)
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.LibraryLifecycleBindingChanged);
                }
                return outcome;
            }

            SelectedDetailsReloadOutcome loadedOutcome =
                InspectorOutcome(
                    await Inspector.TryLoadMetadataOnlyAsync(
                    metadata,
                    cancellationToken,
                    isCurrent: IsCurrentSelection));
            if (loadedOutcome != SelectedDetailsReloadOutcome.Completed)
            {
                return loadedOutcome;
            }
            StatusMessage = string.Empty;
            return SelectedDetailsReloadOutcome.Completed;
        }

        LibraryAssetDetailsDto? details = await _library.GetDetailsAsync(
            selectedId,
            cancellationToken);
        if (!IsCurrentSelection())
        {
            return SelectedDetailsReloadOutcome.Superseded;
        }

        if (details is null)
        {
            bool resetSucceeded = await Inspector.TryResetAsync(
                cancellationToken,
                IsCurrentSelection);
            SelectedDetailsReloadOutcome outcome =
                InspectorOutcome(resetSucceeded);
            if (outcome != SelectedDetailsReloadOutcome.Completed)
            {
                return outcome;
            }

            StatusMessage = _strings.Get(UiTextKey.LibraryAssetMissing);
            UpdateAudioLibrarySelection(null);
            return SelectedDetailsReloadOutcome.Completed;
        }

        MetadataOwner owner = new(
            MetadataOwnerKind.MediaAsset,
            selectedId);
        SelectedDetailsReloadOutcome detailsOutcome =
            InspectorOutcome(
                await Inspector.TryLoadAsync(
                details,
                cancellationToken,
                forceMetadataReload: Inspector.Metadata.Owner == owner,
                isCurrent: IsCurrentSelection));
        if (detailsOutcome != SelectedDetailsReloadOutcome.Completed)
        {
            return detailsOutcome;
        }

        StatusMessage = string.Empty;
        UpdateAudioLibrarySelection(details);
        return SelectedDetailsReloadOutcome.Completed;
    }

    private bool IsSelectedRequestCurrent(
        Guid selectedId,
        long selectedGeneration,
        long requestGeneration,
        Func<bool>? isCurrent = null) =>
        selectedGeneration == Volatile.Read(ref _selectionGeneration)
        && requestGeneration == Volatile.Read(ref _reloadGeneration)
        && Selection.SingleSelectedItem?.Id == selectedId
        && SelectedItem?.Id == selectedId
        && (isCurrent?.Invoke() != false);

    private bool IsCurrentReload(
        long generation,
        Func<bool>? isCurrent = null) =>
        generation == Volatile.Read(ref _reloadGeneration)
        && (isCurrent?.Invoke() != false);

    private async Task ReloadSafeAsync(bool forceSelectedDetails = false)
    {
        try
        {
            await ReloadAsync(
                CancellationToken.None,
                forceSelectedDetails: forceSelectedDetails);
        }
        catch (Exception error)
        {
            StatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryRefreshFailedFormat),
                error.Message);
        }
    }

    private Task AutomaticRefreshOnlyAsync(
        CancellationToken cancellationToken) =>
        _dispatcher.InvokeAsync(
            () => AutomaticRefreshOnUiAsync(cancellationToken));

    private async Task AutomaticRefreshOnUiAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            if (IsBusy || IsRefreshing || Inspector.Metadata.HasPendingChanges)
            {
                return;
            }

            await ReloadAsync(
                cancellationToken,
                skipIfUnavailable: true,
                forceSelectedDetails: false);
            if (_lastAutomaticRefreshError is not null
                && StringComparer.Ordinal.Equals(
                    StatusMessage,
                    _lastAutomaticRefreshError))
            {
                StatusMessage = string.Empty;
            }

            _lastAutomaticRefreshError = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "LibraryAutomaticRefreshFailed");
            string message = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryAutomaticRefreshFailedFormat),
                error.Message);
            if (!StringComparer.Ordinal.Equals(
                _lastAutomaticRefreshError,
                message))
            {
                StatusMessage = message;
                _lastAutomaticRefreshError = message;
            }

            throw;
        }
    }

    private async Task ApplySearchSafeAsync()
    {
        try
        {
            await ApplySearchAsync(CancellationToken.None);
        }
        catch (Exception error)
        {
            StatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryRefreshFailedFormat),
                error.Message);
        }
    }

    private async Task SelectSafeAsync(LibraryCardViewModel? item)
    {
        try
        {
            await SelectAsync(item, CancellationToken.None);
        }
        catch (Exception error)
        {
            StatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryDetailsLoadFailedFormat),
                error.Message);
        }
    }

    private void OnMetadataSaved(MetadataOwner owner)
    {
        if (owner.Kind == MetadataOwnerKind.MediaAsset)
        {
            _batchEditor.InvalidateUndoFor(owner.Id);
            if (_pageSessionActive)
            {
                _ = ReloadSafeAsync(forceSelectedDetails: true);
            }
        }
    }

    private void OnUndoStateChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        NotifyUndoPresentation();
    }

    private void OnLibraryActivityChanged(
        object? sender,
        LibraryActivityEventArgs args)
    {
        _ = sender;
        if (!_pageSessionActive
            || args.Kind is not (
            LibraryActivityKind.BatchChanged
            or LibraryActivityKind.UndoCompleted
            or LibraryActivityKind.TaxonomyChanged
            or LibraryActivityKind.LibraryRecordRemoved))
        {
            return;
        }

        try
        {
            _dispatcher.Enqueue(() =>
            {
                if (_coalescingBatchActivity)
                {
                    _batchActivityPending = true;
                    return;
                }

                if (IsBusy
                    || IsRefreshing
                    || Inspector.Metadata.HasPendingChanges)
                {
                    return;
                }

                _ = ReloadSafeAsync(forceSelectedDetails: true);
            });
        }
        catch (Exception error)
        {
            _logger?.LogError(error, "LibraryActivityDispatchFailed");
        }
    }

    private void OnSelectionPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName
            == nameof(LibrarySelectionViewModel.SelectedIds))
        {
            UpdateSelectionPresentation();
            BatchEditCommand.NotifyCanExecuteChanged();
            if (BatchAudioAppendStatusMessage.Length != 0)
            {
                BatchAudioAppendStatusMessage = string.Empty;
            }
            if (BatchAudioPlayNextStatusMessage.Length != 0)
            {
                BatchAudioPlayNextStatusMessage = string.Empty;
            }
            if (!Selection.IsSingleSelection)
            {
                InvalidateSoftwareLaunchReview();
                Inspector.ClearSelectedSoftwareLaunchEntry();
                SoftwareLaunchReviewStatusMessage = string.Empty;
            }
            NotifyAudioBatchAppendCanExecuteChanged();
            NotifySoftwareLaunchCommand();
            NotifyFavoriteCommand();
        }
    }

    private void OnMissingRecordsPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName == nameof(LibraryMissingRecordsViewModel.CanRemove))
        {
            RemoveMissingRecordCommand.NotifyCanExecuteChanged();
            CompareMissingRecordCommand.NotifyCanExecuteChanged();
            ConfirmMissingRecordReassociationCommand
                .NotifyCanExecuteChanged();
        }
        else if (args.PropertyName
            is nameof(LibraryMissingRecordsViewModel.CanCompareCandidate))
        {
            CompareMissingRecordCommand.NotifyCanExecuteChanged();
        }
        else if (args.PropertyName
            is nameof(LibraryMissingRecordsViewModel
                .CanConfirmReassociation)
                or nameof(LibraryMissingRecordsViewModel
                    .IsReassociating))
        {
            ConfirmMissingRecordReassociationCommand
                .NotifyCanExecuteChanged();
        }
        else if (args.PropertyName
            is nameof(LibraryMissingRecordsViewModel.SelectedItem))
        {
            InvalidateMissingRecordComparison();
        }
    }

    private void UpdateSelectionPresentation()
    {
        HashSet<Guid> selectedIds = Selection.SelectedIds.ToHashSet();
        SelectionSummary = LibrarySelectionSummaryViewModel.From(
            Items.Where(item => selectedIds.Contains(item.Id)));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(EmptySelectionVisibility));
        OnPropertyChanged(nameof(SingleSelectionVisibility));
        OnPropertyChanged(nameof(MultiSelectionVisibility));
        OnPropertyChanged(nameof(BatchBarVisibility));
    }

    private bool CanChooseComicFolderForImport()
    {
        InboxExclusiveWorkStatus status =
            _comicFolderImport.CoordinationStatus;
        return !IsBusy
            && !status.ScanActive
            && !status.ScanPending
            && !status.ExplicitImportActive
            && !status.ExplicitImportPending;
    }

    private bool CanOpenSoftwareImport() => !IsBusy;

    private bool CanCompareMissingRecord() =>
        _missingRecordComparisonCoordinator is not null
        && MissingRecords.CanCompareCandidate
        && IsMissingRecordComparisonHostCurrent();

    private bool CanConfirmMissingRecordReassociation() =>
        _missingRecordReassociation is not null
        && MissingRecords.CanConfirmReassociation
        && IsMissingRecordComparisonHostCurrent()
        && !Inspector.Metadata.HasPendingChanges
        && !SavedViews.IsBusy
        && Volatile.Read(
            ref _explicitQueryOperationsInFlight) == 0;

    private bool IsMissingRecordComparisonHostCurrent() =>
        _pageSessionActive
        && !IsBusy
        && !IsRefreshing
        && IsStartupReadyForLibraryEmptyResults()
        && IsMediaHostAccepting();

    private bool IsMissingRecordReassociationCurrent(
        LibraryMissingReassociationProposal proposal,
        LibraryMissingRecordViewModel selected,
        string expectedLibraryDirectory,
        long selectionGeneration,
        CancellationToken cancellationToken) =>
        LibraryMissingRecordReassociationCommandPolicy.IsCurrent(
            proposal,
            MissingRecords.ReassociationProposal,
            selected,
            MissingRecords.SelectedItem,
            selectionGeneration,
            Volatile.Read(ref _selectionGeneration),
            expectedLibraryDirectory,
            MissingRecords.ExpectedLibraryDirectory,
            _pageSessionActive
                && IsStartupReadyForLibraryEmptyResults(),
            IsMediaHostAccepting(),
            cancellationToken.IsCancellationRequested);

    internal void InvalidateMissingRecordComparison(
        bool clearPresentation = true)
    {
        _missingRecordComparisonCoordinator?.Invalidate();
        CompareMissingRecordCommand.Cancel();
        ConfirmMissingRecordReassociationCommand.Cancel();
        if (clearPresentation)
        {
            MissingRecords.ClearCandidateComparisonState();
        }
        CompareMissingRecordCommand.NotifyCanExecuteChanged();
        ConfirmMissingRecordReassociationCommand
            .NotifyCanExecuteChanged();
    }

    private bool CanOpenSoftwareLaunch()
    {
        LibraryCardViewModel? selected = SelectedItem;
        return !IsBusy
            && Selection.IsSingleSelection
            && Filter.AppliedQuery.LifecycleState
                == LibraryLifecycleState.Active
            && selected is
            {
                LifecycleState: LibraryLifecycleState.Active
            }
            && selected.Card.MediaKind == MediaKind.Software
            && selected.Card.EntryKind
                == LibraryAssetEntryKind.SoftwarePackage
            && selected.Card.StorageRoot == LibraryStorageRoot.Software;
    }

    private bool CanReviewSelectedSoftwareLaunchEntry() =>
        !IsBusy
        && !IsRefreshing
        && _pageSessionActive
        && IsSoftwareLaunchSelectionEligible()
        && _softwareLaunchChoiceReader is not null
        && _softwareLaunchDialog is { IsAvailable: true }
        && Inspector.CanReviewSelectedSoftwareLaunchEntry();

    private bool IsSoftwareLaunchSelectionEligible()
    {
        LibraryCardViewModel? selected = SelectedItem;
        return Selection.IsSingleSelection
            && selected is not null
            && Selection.SingleSelectedItem?.Id == selected.Id
            && Filter.AppliedQuery.LifecycleState
                == LibraryLifecycleState.Active
            && selected.LifecycleState == LibraryLifecycleState.Active
            && selected.LifecycleVersion is > 0
            && selected.Card.MediaKind == MediaKind.Software
            && selected.Card.EntryKind
                == LibraryAssetEntryKind.SoftwarePackage
            && selected.Card.StorageRoot == LibraryStorageRoot.Software;
    }

    private static SoftwareLaunchPackageDisplay
        CaptureSoftwareLaunchPackageDisplay(LibraryCardViewModel selected)
    {
        long lifecycleVersion = selected.LifecycleVersion
            ?? throw new InvalidOperationException(
                "A launchable software package requires a lifecycle version.");
        string displayName = string.IsNullOrWhiteSpace(selected.DisplayName)
            ? selected.ActualFilename
            : selected.DisplayName;
        return new SoftwareLaunchPackageDisplay(
            selected.Id,
            selected.MetadataVersion,
            lifecycleVersion,
            displayName,
            selected.ActualFilename);
    }

    private static bool IsSoftwareLaunchPackageDisplayCurrent(
        LibraryCardViewModel selected,
        SoftwareLaunchPackageDisplay packageDisplay)
    {
        if (selected.Id != packageDisplay.AssetId
            || selected.MetadataVersion != packageDisplay.MetadataVersion
            || selected.LifecycleVersion != packageDisplay.LifecycleVersion
            || !string.Equals(
                selected.ActualFilename,
                packageDisplay.ActualFilename,
                StringComparison.Ordinal))
        {
            return false;
        }

        string displayName = string.IsNullOrWhiteSpace(selected.DisplayName)
            ? selected.ActualFilename
            : selected.DisplayName;
        return string.Equals(
            displayName,
            packageDisplay.DisplayName,
            StringComparison.Ordinal);
    }

    private void RecordSoftwareLaunchDialogResult(
        SoftwareLaunchDialogResult result,
        bool publishStatus = true,
        bool publishFailure = true)
    {
        if (publishFailure)
            _lastSoftwareLaunchFailure = result.Failure;
        if (!_softwareLaunchFailureHolderSources.Any(
                source => ReferenceEquals(
                    source,
                    result.FailureHolders)))
        {
            _softwareLaunchFailureHolderSources.Add(
                result.FailureHolders);
        }
        if (!_softwareLaunchAttemptSources.Any(
                source => ReferenceEquals(
                    source,
                    result.StartAttempts)))
        {
            _softwareLaunchAttemptSources.Add(
                result.StartAttempts);
        }
        if (publishStatus)
            SoftwareLaunchStatusMessage = SoftwareLaunchResultText(result);
    }

    private string SoftwareLaunchReviewFailureText(
        SoftwareLaunchException error) =>
        error.Code switch
        {
            SoftwareLaunchErrorCode.StaleMetadata
                or SoftwareLaunchErrorCode.StaleLifecycle
                => _strings.Get(UiTextKey.LibrarySoftwareLaunchChanged),
            SoftwareLaunchErrorCode.NotFound
                or SoftwareLaunchErrorCode.Inactive
                or SoftwareLaunchErrorCode.IdentityMismatch
                or SoftwareLaunchErrorCode.InvalidRequest
                or SoftwareLaunchErrorCode.NoLaunchConfig
                or SoftwareLaunchErrorCode.LaunchOrdinalOutOfRange
                or SoftwareLaunchErrorCode.EntryNotFound
                or SoftwareLaunchErrorCode.EntryNotExecutable
                or SoftwareLaunchErrorCode.Unsupported
                or SoftwareLaunchErrorCode.InvalidManifest
                or SoftwareLaunchErrorCode.InvalidWorkingDirectory
                or SoftwareLaunchErrorCode.BudgetExceeded
                => _strings.Get(UiTextKey.LibrarySoftwareLaunchUnavailable),
            _ => _strings.Get(UiTextKey.LibrarySoftwareLaunchReviewFailed)
        };

    private string SoftwareLaunchResultText(
        SoftwareLaunchDialogResult result)
    {
        if (result.Started)
            return _strings.Get(UiTextKey.LibrarySoftwareLaunchStarted);
        if (result.Existing)
            return _strings.Get(UiTextKey.LibrarySoftwareLaunchExisting);

        return result.ErrorCode switch
        {
            nameof(SoftwareLaunchErrorCode.NotFound)
                or nameof(SoftwareLaunchErrorCode.Inactive)
                or nameof(SoftwareLaunchErrorCode.IdentityMismatch)
                or nameof(SoftwareLaunchErrorCode.InvalidRequest)
                or nameof(SoftwareLaunchErrorCode.NoLaunchConfig)
                or nameof(SoftwareLaunchErrorCode.Unsupported)
                or WindowsSoftwareLaunchDialogService.UnavailableCode
                or WindowsSoftwareLaunchDialogService.TargetUnavailableCode
                => _strings.Get(UiTextKey.LibrarySoftwareLaunchUnavailable),
            nameof(SoftwareLaunchErrorCode.StaleMetadata)
                or nameof(SoftwareLaunchErrorCode.StaleLifecycle)
                or "software.launch.choice_binding_changed"
                or WindowsSoftwareLaunchDialogService
                    .PresentationUnavailableCode
                => _strings.Get(UiTextKey.LibrarySoftwareLaunchChanged),
            null when result.Cancelled =>
                _strings.Get(UiTextKey.LibrarySoftwareLaunchCancelled),
            _ => _strings.Get(UiTextKey.LibrarySoftwareLaunchFailed)
        };
    }

    private void NotifySoftwareLaunchCommand()
    {
        OpenSoftwareLaunchCommand.NotifyCanExecuteChanged();
        ReviewSelectedSoftwareLaunchEntryCommand.NotifyCanExecuteChanged();
        if (!CanOpenSoftwareLaunch())
            SoftwareLaunchStatusMessage = string.Empty;
    }

    internal void CancelSoftwareLaunchReview()
    {
        InvalidateSoftwareLaunchReview();
        Inspector.ClearSelectedSoftwareLaunchEntry();
        SoftwareLaunchReviewStatusMessage = string.Empty;
        SoftwareLaunchStatusMessage = string.Empty;
        NotifySoftwareLaunchCommand();
    }

    private void InvalidateSoftwareLaunchReview()
    {
        Interlocked.Increment(ref _softwareLaunchReviewGeneration);
        ReviewSelectedSoftwareLaunchEntryCommand.Cancel();
    }

    private bool IsComicFolderPreviewRequestCurrent(
        long generation,
        CancellationToken cancellationToken) =>
        _pageSessionActive
        && !cancellationToken.IsCancellationRequested
        && generation == Volatile.Read(ref _comicFolderPreviewGeneration);

    private bool CanConfirmComicFolderImport()
    {
        if (IsBusy || _comicFolderPreview is not { } preview)
        {
            return false;
        }

        (string targetFilename, bool usesSuggestedAvailability) =
            ResolveComicFolderImportTarget(preview);
        return targetFilename.Length > 0
            && (!usesSuggestedAvailability || preview.TargetAvailable);
    }

    private (
        string TargetFilename,
        bool UsesSuggestedAvailability)
        ResolveComicFolderImportTarget(
            ExplicitComicFolderPreview preview)
    {
        string targetFilename =
            ComicFolderImportTargetFilename.Trim();
        bool usesSuggestedAvailability =
            StringComparer.Ordinal.Equals(
                targetFilename,
                preview.SuggestedTargetFilename);
        return (targetFilename, usesSuggestedAvailability);
    }

    private void RefreshComicFolderImportTargetPresentation()
    {
        if (_comicFolderPreview is not { } preview)
        {
            ComicFolderImportTargetText = string.Empty;
            ConfirmComicFolderImportCommand.NotifyCanExecuteChanged();
            return;
        }

        (string targetFilename, bool usesSuggestedAvailability) =
            ResolveComicFolderImportTarget(preview);
        if (targetFilename.Length == 0)
        {
            ComicFolderImportTargetText = string.Empty;
            ConfirmComicFolderImportCommand.NotifyCanExecuteChanged();
            return;
        }

        string availabilityKey = usesSuggestedAvailability
            ? preview.TargetAvailable
                ? UiTextKey.LibraryImportComicFolderTargetAvailable
                : UiTextKey.LibraryImportComicFolderTargetConflict
            : UiTextKey.LibraryImportComicFolderTargetRevalidate;
        ComicFolderImportTargetText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.LibraryImportComicFolderTargetFormat),
            targetFilename,
            _strings.Get(availabilityKey));
        ConfirmComicFolderImportCommand.NotifyCanExecuteChanged();
    }

    private void NotifyComicFolderImportCommands()
    {
        ChooseComicFolderForImportCommand.NotifyCanExecuteChanged();
        ConfirmComicFolderImportCommand.NotifyCanExecuteChanged();
    }

    private void ClearComicFolderPreview()
    {
        _comicFolderPreview = null;
        ComicFolderImportTargetFilename = string.Empty;
        ComicFolderImportReviewText = string.Empty;
        ComicFolderImportTargetText = string.Empty;
        OnPropertyChanged(nameof(ComicFolderImportReviewVisibility));
        NotifyComicFolderImportCommands();
    }

    partial void OnComicFolderImportTargetFilenameChanged(string value)
    {
        _ = value;
        RefreshComicFolderImportTargetPresentation();
    }

    private string SourceKindText(ComicSourceKind kind) =>
        _strings.Get(kind switch
        {
            ComicSourceKind.ImageDirectory =>
                UiTextKey.LibraryImportComicFolderSourceKindDirectory,
            ComicSourceKind.CbzArchive =>
                UiTextKey.LibraryImportComicFolderSourceKindCbz,
            _ => UiTextKey.LibraryImportComicFolderSourceKindUnknown
        });

    private static string PreviewErrorCode(Exception error) =>
        error switch
        {
            ComicException comic => comic.Code,
            IngestInputException input => input.ErrorCode,
            FileNotFoundException or DirectoryNotFoundException
                or UnauthorizedAccessException =>
                "explicit_import.source_unavailable",
            ArgumentException => "explicit_import.invalid_request",
            _ => "desktop.comic_folder_import_preview_failed"
        };

    private string ComicFolderImportResultMessage(
        ExplicitComicFolderImportResult result)
    {
        (string message, bool supportsErrorCode) = result.Outcome switch
        {
            ExplicitComicFolderImportOutcome.Completed =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderCompleted), false),
            ExplicitComicFolderImportOutcome.CleanupPending =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderCleanupPending), true),
            ExplicitComicFolderImportOutcome.Conflict =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderConflict), true),
            ExplicitComicFolderImportOutcome.PreviewExpired =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderPreviewExpired), true),
            ExplicitComicFolderImportOutcome.SourceChanged =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderSourceChanged), true),
            ExplicitComicFolderImportOutcome.NotReady =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderNotReady), true),
            ExplicitComicFolderImportOutcome.ShuttingDown =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderShuttingDown), true),
            ExplicitComicFolderImportOutcome.Cancelled =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderCancelled), true),
            ExplicitComicFolderImportOutcome.Invalid or
                ExplicitComicFolderImportOutcome.Failed =>
                (_strings.Get(UiTextKey.LibraryImportComicFolderFailed), true),
            _ => (_strings.Get(UiTextKey.LibraryImportComicFolderFailed), true)
        };
        string outcomeMessage =
            supportsErrorCode && !string.IsNullOrWhiteSpace(result.ErrorCode)
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.LibraryImportComicFolderErrorFormat),
                message,
                result.ErrorCode)
            : message;
        string notAssigned =
            _strings.Get(UiTextKey.LibraryImportComicFolderNotAssigned);
        string identity = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.LibraryImportComicFolderIdentityFormat),
            result.OperationId?.ToString("D") ?? notAssigned,
            result.AssetId?.ToString("D") ?? notAssigned,
            result.TargetFilename);
        return outcomeMessage + " " + identity;
    }

    private void NotifyFilterPresentation()
    {
        UpdateAppliedReadingProgressFilter();
        OnPropertyChanged(nameof(ActiveFiltersVisibility));
        OnPropertyChanged(nameof(IsLifecycleActive));
        OnPropertyChanged(nameof(MultiSelectionVisibility));
        OnPropertyChanged(nameof(BatchBarVisibility));
        RevealSelectedCommand.NotifyCanExecuteChanged();
        BatchEditCommand.NotifyCanExecuteChanged();
        NotifyAudioBatchAppendCanExecuteChanged();
        NotifyLifecycleCommands();
        NotifyFavoriteCommand();
        NotifyLifecyclePagingPresentation();
    }

    private void OnAppliedQueryChangedForReadingProgress(
        object? sender,
        EventArgs args)
    {
        _ = sender;
        _ = args;
        InvalidateLifecyclePaging();
        UpdateAppliedReadingProgressFilter();
        NotifyLibraryEmptyResults();
    }

    private void OnStartupStatusChanged(
        object? sender,
        StartupStatus status)
    {
        _ = sender;
        if (status.State != StartupState.Ready)
        {
            InvalidateMissingRecordComparison();
            Interlocked.Increment(
                ref _emptyResultsEligibilityGeneration);
            _lastVerifiedEmptyResultsQuery = null;
        }
        CompareMissingRecordCommand.NotifyCanExecuteChanged();
        ConfirmMissingRecordReassociationCommand
            .NotifyCanExecuteChanged();
        NotifyLibraryEmptyResults();
    }

    private bool IsLibraryEmptyResultsEligible() =>
        IsStartupReadyForLibraryEmptyResults()
        && Items.Count == 0
        && _lastVerifiedEmptyResultsQuery is { } last
        && QueriesEqual(last, Filter.AppliedQuery);

    private bool CanResetLibraryEmptyResults() =>
        IsLibraryEmptyResultsEligible()
        && HasRestrictiveAppliedQuery(Filter.AppliedQuery)
        && _pageSessionActive
        && Selection.SelectedCount == 0
        && SelectedItem is null
        && !IsReadingProgressRefreshTemporarilyBlocked()
        && IsMediaHostAccepting()
        && StringComparer.Ordinal.Equals(
            SearchText,
            Filter.AppliedQuery.SearchText ?? string.Empty)
        && QueriesEqual(
            Filter.BuildDraftQuery(),
            Filter.AppliedQuery);

    private bool IsStartupReadyForLibraryEmptyResults() =>
        _startupCoordinator?.Current.State == StartupState.Ready;

    private static bool HasRestrictiveAppliedQuery(LibraryQuery query) =>
        !string.IsNullOrWhiteSpace(query.SearchText)
        || query.Media != LibraryMediaFilter.All
        || query.AuthorIds.Count > 0
        || query.SeriesId.HasValue
        || query.TagIds.Count > 0
        || query.MissingAuthors
        || query.MissingSeries
        || query.MissingTags
        || query.DisplayName != LibraryDisplayNameFilter.All
        || query.LifecycleState != LibraryLifecycleState.Active
        || query.ReadingProgress != LibraryReadingProgressFilter.All
        || query.FavoriteFilter != LibraryFavoriteFilter.All
        || query.SearchScope != LibrarySearchScope.Names;

    private void NotifyLibraryEmptyResults()
    {
        OnPropertyChanged(nameof(LibraryEmptyResultsText));
        OnPropertyChanged(nameof(LibraryEmptyResultsVisibility));
        OnPropertyChanged(nameof(LibraryEmptyResultsResetVisibility));
        ResetLibraryEmptyResultsCommand.NotifyCanExecuteChanged();
    }

    private void OnLibraryEmptyResultsGuardPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        NotifyLibraryEmptyResults();
        ConfirmMissingRecordReassociationCommand
            .NotifyCanExecuteChanged();
    }

    private void OnLibraryEmptyResultsGuardChanged(
        object? sender,
        EventArgs args)
    {
        _ = sender;
        _ = args;
        NotifyLibraryEmptyResults();
        ConfirmMissingRecordReassociationCommand
            .NotifyCanExecuteChanged();
    }

    private void UpdateAppliedReadingProgressFilter() =>
        Volatile.Write(
            ref _appliedReadingProgressInProgress,
            Filter.AppliedQuery.ReadingProgress.IsResumeFilter()
                ? 1
                : 0);

    private async Task ClearSelectionForQueryChangeAsync(
        CancellationToken cancellationToken)
    {
        bool hadSelection = Selection.SelectedCount > 0;
        ClearSelection();
        long selectionGeneration = Volatile.Read(ref _selectionGeneration);
        long requestGeneration = Volatile.Read(ref _reloadGeneration);
        bool IsResetCurrent() =>
            selectionGeneration
                == Volatile.Read(ref _selectionGeneration)
            && requestGeneration
                == Volatile.Read(ref _reloadGeneration);
        bool resetSucceeded = await Inspector.TryResetAsync(
            cancellationToken,
            IsResetCurrent);
        if (!RequireInspectorCompletion(
                resetSucceeded,
                IsResetCurrent))
        {
            return;
        }
        if (hadSelection
            && selectionGeneration == Volatile.Read(ref _selectionGeneration)
            && requestGeneration == Volatile.Read(ref _reloadGeneration))
        {
            StatusMessage = _strings.Get(
                UiTextKey.LibraryQueryChangedSelectionCleared);
        }
    }

    private void SetSelectedItemSilently(LibraryCardViewModel? item)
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
        if (item is null)
        {
            UpdateAudioLibrarySelection(null);
        }
        NotifyLifecycleCommands();
    }

    private static bool QueriesEqual(LibraryQuery left, LibraryQuery right) =>
        StringComparer.Ordinal.Equals(left.SearchText, right.SearchText)
        && left.Media == right.Media
        && left.AuthorIds.SequenceEqual(right.AuthorIds)
        && left.SeriesId == right.SeriesId
        && left.TagIds.SequenceEqual(right.TagIds)
        && left.MissingAuthors == right.MissingAuthors
        && left.MissingSeries == right.MissingSeries
        && left.MissingTags == right.MissingTags
        && left.DisplayName == right.DisplayName
        && left.SortField == right.SortField
        && left.SortDirection == right.SortDirection
        && left.LifecycleState == right.LifecycleState
        && left.ReadingProgress == right.ReadingProgress
        && left.FavoriteFilter == right.FavoriteFilter
        && left.SearchScope == right.SearchScope;

    private LibraryFilterIntent BeginFilterIntent() =>
        new(
            Interlocked.Increment(ref _filterIntentGeneration),
            Volatile.Read(ref _selectionGeneration));

    private ExplicitQueryOperationScope BeginExplicitQueryOperation()
    {
        if (Interlocked.Increment(
                ref _explicitQueryOperationsInFlight) == 1)
        {
            NotifyLibraryEmptyResults();
            ConfirmMissingRecordReassociationCommand
                .NotifyCanExecuteChanged();
        }
        return new(this);
    }

    private void EndExplicitQueryOperation()
    {
        if (Interlocked.Decrement(
                ref _explicitQueryOperationsInFlight) != 0)
        {
            return;
        }

        try
        {
            _dispatcher.Enqueue(() =>
            {
                NotifyLibraryEmptyResults();
                ConfirmMissingRecordReassociationCommand
                    .NotifyCanExecuteChanged();
                ReadingProgressRefreshReadinessChanged?.Invoke(
                    this,
                    EventArgs.Empty);
            });
        }
        catch
        {
            // The active Library page owns any queued refresh recovery.
        }
    }

    private bool IsFilterCandidateCurrent(
        LibraryFilterIntent intent) =>
        IsFilterIntentOwned(intent)
        && intent.SelectionGeneration
            == Volatile.Read(ref _selectionGeneration);

    private bool IsFilterIntentOwned(LibraryFilterIntent intent) =>
        _pageSessionActive
        && intent.Generation
            == Volatile.Read(ref _filterIntentGeneration);

    LibraryFilterIntent ILibraryFilterIntentCoordinator.BeginIntent() =>
        BeginFilterIntent();

    bool ILibraryFilterIntentCoordinator.IsCurrent(
        LibraryFilterIntent intent,
        bool requireSelectionUnchanged) =>
        requireSelectionUnchanged
            ? IsFilterCandidateCurrent(intent)
            : IsFilterIntentOwned(intent);

    Task<bool>
        ILibraryFilterIntentCoordinator.CommitAsync(
            LibraryQuery query,
            LibraryFilterIntent intent,
            CancellationToken cancellationToken,
            Func<bool>? isAdditionalIntentCurrent,
            Action? onCommitted,
            bool forceFullBrowse) =>
        CommitFilterCandidateCoreAsync(
            query,
            intent,
            cancellationToken,
            onCommitted: onCommitted,
            isAdditionalIntentCurrent:
                isAdditionalIntentCurrent,
            forceFullBrowse: forceFullBrowse);

    private string FilterApplyFailureText(Exception error) =>
        error is MetadataFlushFailedException
            ? _strings.Get(UiTextKey.MetadataEditorSaveFailed)
            : error is MediaOperationRejectedException
                or OperationCanceledException
                ? _strings.Get(
                    UiTextKey.SearchNavigationShuttingDown)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.LibraryRefreshFailedFormat),
                    error.Message);

    private bool RequireInspectorCompletion(
        bool succeeded,
        Func<bool> isCurrent)
    {
        if (succeeded)
        {
            return true;
        }
        if (isCurrent())
        {
            StatusMessage =
                Inspector.ComicReader?.StatusMessage is
                { Length: > 0 } readerStatus
                    ? readerStatus
                    : _strings.Get(
                        UiTextKey.ComicReaderOperationFailed);
        }
        return false;
    }

    private bool CanRefresh() => !IsBusy && !IsRefreshing;

    private bool CanSetFavorite() =>
        !IsBusy
        && _pageSessionActive
        && _favoriteService is not null
        && IsLifecycleActive
        && Selection.IsSingleSelection
        && SelectedItem?.CanToggleFavorite == true;

    private bool CanRevealSelected() =>
        !IsBusy
        && IsLifecycleActive
        && SelectedItem is { IsActiveLifecycle: true };

    private bool CanBatchEdit() =>
        !IsBusy
        && IsLifecycleActive
        && Selection.IsBatchSelection;

    private bool TryCaptureSelectedAudioBatch(
        out LibrarySelectionEntry[] selection)
    {
        selection = [];
        if (!IsLifecycleActive || Selection.SelectedCount < 2)
        {
            return false;
        }

        IReadOnlyList<LibraryCardViewModel> selectedCards =
            Selection.SnapshotSelectedItems();
        if (selectedCards.Count < 2)
        {
            return false;
        }
        foreach (LibraryCardViewModel card in selectedCards)
        {
            if (card.MediaKind != MediaKind.Audio
                || !card.IsActiveLifecycle
                || card.Availability
                    != LibraryAssetAvailability.Available)
            {
                return false;
            }
        }

        try
        {
            selection = Selection.Capture().ToArray();
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        return selection.Length == selectedCards.Count
            && selectedCards.Select(card => card.Id)
                .SequenceEqual(selection.Select(entry => entry.AssetId));
    }

    private bool IsAudioBatchStillCurrent(
        long selectionGeneration,
        long reloadGeneration,
        LibraryQuery query) =>
        _pageSessionActive
        && !IsBusy
        && Volatile.Read(ref _selectionGeneration) == selectionGeneration
        && Volatile.Read(ref _reloadGeneration) == reloadGeneration
        && QueriesEqual(Filter.AppliedQuery, query);

    private string FormatBatchPlayNextStatus(
        AudioLibraryBatchPlayNextResult result) =>
        result.Kind switch
        {
            AudioLibraryBatchPlayNextKind.Placed => string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.AudioBatchPlayNextPlacedFormat),
                result.AddedCount,
                result.MovedCount),
            AudioLibraryBatchPlayNextKind.AlreadyPlaced => _strings.Get(
                UiTextKey.AudioBatchPlayNextAlreadyPlaced),
            AudioLibraryBatchPlayNextKind.QueueFull => _strings.Get(
                UiTextKey.AudioBatchPlayNextQueueFull),
            AudioLibraryBatchPlayNextKind.Ambiguous => _strings.Get(
                UiTextKey.AudioBatchPlayNextAmbiguous),
            AudioLibraryBatchPlayNextKind.Conflict => _strings.Get(
                UiTextKey.AudioBatchPlayNextConflict),
            AudioLibraryBatchPlayNextKind.Failed => _strings.Get(
                UiTextKey.AudioBatchPlayNextFailed),
            _ => _strings.Get(UiTextKey.AudioBatchPlayNextUnavailable)
        };

    private void NotifyAudioBatchAppendCanExecuteChanged()
    {
        AppendSelectedAudioToQueueCommand.NotifyCanExecuteChanged();
        PlaySelectedAudioAfterCurrentCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAppendSelectedAudioToQueue));
        OnPropertyChanged(nameof(CanPlaySelectedAudioAfterCurrent));
    }

    private void OnAudioPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName == nameof(AudioPlayerViewModel.IsBusy))
        {
            NotifyAudioBatchAppendCanExecuteChanged();
        }
    }

    private bool CanArchiveSelected() =>
        CanRunLifecycleAction(LibraryLifecycleAction.Archive);

    private bool CanRemoveSelected() =>
        CanRunLifecycleAction(LibraryLifecycleAction.Remove);

    private bool CanRestoreSelected() =>
        CanRunLifecycleAction(LibraryLifecycleAction.Restore);

    private void NotifyLifecycleCommands()
    {
        ArchiveSelectedCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        RestoreSelectedCommand.NotifyCanExecuteChanged();
        NotifySoftwareLaunchCommand();
    }

    private void NotifyFavoriteCommand() =>
        SetFavoriteCommand.NotifyCanExecuteChanged();

    private bool IsFavoritePublicationCurrent(
        FavoriteRefreshOwner owner) =>
        owner.PublicationConfirmed
        && IsFavoriteRefreshOwnerCurrent(owner);

    private bool IsFavoriteRefreshOwnerCurrent(
        FavoriteRefreshOwner owner)
    {
        long expectedReloadGeneration =
            owner.LinkedReloadGeneration
            ?? owner.OriginalReloadGeneration;
        bool selectionCurrent = owner.SelectionTransferConfirmed
            ? owner.TransferredSelectionGeneration
                == Volatile.Read(ref _selectionGeneration)
                && SelectedItem is null
                && Selection.SelectedCount == 0
            : owner.OriginalSelectionGeneration
                == Volatile.Read(ref _selectionGeneration)
                && SelectedItem?.Id == owner.AssetId
                && Selection.IsSingleSelection
                && Selection.SingleSelectedItem?.Id == owner.AssetId;
        return _pageSessionActive
            && !owner.CallerToken.IsCancellationRequested
            && !owner.OperationToken.IsCancellationRequested
            && IsFilterIntentOwned(owner.FilterIntent)
            && QueriesEqual(Filter.AppliedQuery, owner.Query)
            && expectedReloadGeneration
                == Volatile.Read(ref _reloadGeneration)
            && selectionCurrent;
    }

    private bool IsLifecycleSelectionCurrent(
        Guid assetId,
        long selectionGeneration,
        long reloadGeneration) =>
        selectionGeneration
            == Volatile.Read(ref _selectionGeneration)
        && reloadGeneration == Volatile.Read(ref _reloadGeneration)
        && Selection.IsSingleSelection
        && SelectedItem?.Id == assetId
        && Selection.SingleSelectedItem?.Id == assetId;

    private void SetLifecycleReceipt(
        Guid? operationId,
        IReadOnlyList<string> warnings)
    {
        LastLifecycleOperationId = operationId;
        _lastLifecycleWarnings = Array.AsReadOnly(
            warnings
                .Where(code => !string.IsNullOrWhiteSpace(code))
                .Distinct(StringComparer.Ordinal)
                .ToArray());
        OnPropertyChanged(nameof(LastLifecycleOperationId));
        OnPropertyChanged(nameof(LastLifecycleWarnings));
    }

    private static string[] LifecycleExceptionWarnings(
        LibraryLifecycleServiceException exception) =>
        new[] { exception.Code }
            .Concat(exception.CleanupFailures.Select(failure =>
                $"cleanup:{failure.GetType().Name}:0x{failure.HResult:X8}"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private bool CanRunLifecycleAction(LibraryLifecycleAction action)
    {
        LibraryCardViewModel? selected = SelectedItem;
        if (selected is null
            || selected.LifecycleState is null
            || selected.LifecycleVersion is not > 0)
        {
            return false;
        }

        LibraryLifecycleState state = selected.LifecycleState.Value;
        return !IsBusy
            && _lifecycle is not null
            && _lifecycleDialog is not null
            && Selection.IsSingleSelection
            && Filter.AppliedQuery.LifecycleState == state
            && AllowsLifecycleAction(state, action);
    }

    private string LifecycleBlockedText(
        string actionText,
        LibraryLifecycleResult result)
    {
        string code = result.Issues.FirstOrDefault()?.Code
            ?? result.Status.ToString();
        return string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.LibraryLifecycleActionBlockedFormat),
            actionText,
            code);
    }

    private string LifecycleActionText(string formatKey, string actionText) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(formatKey),
            actionText);

    private string LifecycleActionText(LibraryLifecycleAction action) =>
        _strings.Get(action switch
        {
            LibraryLifecycleAction.Archive =>
                UiTextKey.LibraryArchiveDialogPrimary,
            LibraryLifecycleAction.Remove =>
                UiTextKey.LibraryRemoveDialogPrimary,
            LibraryLifecycleAction.Restore =>
                UiTextKey.LibraryRestoreDialogPrimary,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });

    private static bool AllowsLifecycleAction(
        LibraryLifecycleState state,
        LibraryLifecycleAction action) =>
        action switch
        {
            LibraryLifecycleAction.Archive =>
                state == LibraryLifecycleState.Active,
            LibraryLifecycleAction.Remove =>
                state is LibraryLifecycleState.Active
                    or LibraryLifecycleState.Archived,
            LibraryLifecycleAction.Restore =>
                state is LibraryLifecycleState.Archived
                    or LibraryLifecycleState.Removed,
            _ => false
        };

    private bool CanRemoveMissingRecord() =>
        !IsBusy && MissingRecords.CanRemove;

    private void NotifyUndoPresentation()
    {
        OnPropertyChanged(nameof(CanUndoBatch));
        OnPropertyChanged(nameof(UndoAffectedCount));
        OnPropertyChanged(nameof(UndoBannerVisibility));
        UndoBatchCommand.NotifyCanExecuteChanged();
    }

    private void BeginActivityCoalescing()
    {
        _coalescingBatchActivity = true;
        _batchActivityPending = false;
    }

    private void EndActivityCoalescing()
    {
        _coalescingBatchActivity = false;
        _batchActivityPending = false;
    }

    private string BatchEditError(string? errorCode) => errorCode switch
    {
        "library.batch.version_conflict" =>
            _strings.Get(UiTextKey.LibraryBatchErrorVersionConflict),
        "library.batch.selection_missing" =>
            _strings.Get(UiTextKey.LibraryBatchErrorSelectionMissing),
        _ => _strings.Get(UiTextKey.LibraryBatchErrorIncomplete)
    };

    private string MissingRecordRemovalError(string? errorCode) =>
        errorCode switch
        {
            LibraryMissingRemoveErrorCodes.RecordMissing =>
                _strings.Get(UiTextKey.LibraryMissingErrorRecordMissing),
            LibraryMissingRemoveErrorCodes.Reappeared
                or LibraryMissingRemoveErrorCodes.NotConfirmedMissing =>
                _strings.Get(UiTextKey.LibraryMissingErrorReappeared),
            LibraryMissingRemoveErrorCodes.VersionConflict =>
                _strings.Get(UiTextKey.LibraryMissingErrorChanged),
            LibraryMissingRemoveErrorCodes.RootChanged
                or LibraryMissingRemoveErrorCodes.SettingsMissing =>
                _strings.Get(UiTextKey.LibraryMissingErrorRootChanged),
            LibraryMissingRemoveErrorCodes.PathChanged =>
                _strings.Get(UiTextKey.LibraryMissingErrorPathChanged),
            LibraryMissingRemoveErrorCodes.IngestBound
                or LibraryMissingRemoveErrorCodes.ConflictBound
                or LibraryMissingRemoveErrorCodes.CleanupBound =>
                _strings.Get(UiTextKey.LibraryMissingErrorBound),
            LibraryMissingRemoveErrorCodes.CommitOutcomeUnknown =>
                _strings.Get(
                    UiTextKey.LibraryMissingErrorCommitOutcomeUnknown),
            LibraryMissingRemoveErrorCodes.PersistenceFailed =>
                _strings.Get(UiTextKey.LibraryMissingErrorPersistence),
            _ => _strings.Get(UiTextKey.LibraryMissingErrorUnknown)
        };

    private string MissingRecordReassociationError(
        string? errorCode) =>
        errorCode switch
        {
            LibraryMissingReassociationErrorCodes.RecordMissing =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateRecordMissing),
            LibraryMissingReassociationErrorCodes.Reappeared
                or LibraryMissingReassociationErrorCodes
                    .NotConfirmedMissing =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateReappeared),
            LibraryMissingReassociationErrorCodes.VersionConflict
                or LibraryMissingReassociationErrorCodes.PathChanged =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateChanged),
            LibraryMissingReassociationErrorCodes.RootChanged
                or LibraryMissingReassociationErrorCodes.SettingsMissing =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateRootChanged),
            LibraryMissingReassociationErrorCodes.TargetOccupied =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateTargetOccupied),
            LibraryMissingReassociationErrorCodes.ContentMismatch
                or LibraryMissingReassociationErrorCodes
                    .CandidateChanged
                or LibraryMissingReassociationErrorCodes
                    .CandidateUnavailable =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateContentChanged),
            LibraryMissingReassociationErrorCodes.UnsupportedRecord
                or LibraryMissingReassociationErrorCodes.ExtensionMismatch
                or LibraryMissingReassociationErrorCodes
                    .TargetOutsideRoot
                or LibraryMissingReassociationErrorCodes
                    .TargetNotDirectChild =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateUnsupported),
            LibraryMissingReassociationErrorCodes.ActiveOperation =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateActiveOperation),
            LibraryMissingReassociationErrorCodes.OperationConflict =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateOperationConflict),
            LibraryMissingReassociationErrorCodes.CommitOutcomeUnknown =>
                _strings.Get(
                    UiTextKey.LibraryMissingReassociateCommitUnknown),
            LibraryMissingReassociationErrorCodes
                .CleanupUnconfirmed =>
                _strings.Get(
                    UiTextKey
                        .LibraryMissingReassociatedCleanupUnconfirmed),
            _ => _strings.Get(
                UiTextKey.LibraryMissingReassociationFailed)
        };

    private string UndoError(string? errorCode) => errorCode switch
    {
        "library.batch.undo.version_conflict" =>
            _strings.Get(UiTextKey.LibraryUndoErrorVersionConflict),
        "library.batch.undo.unavailable" =>
            _strings.Get(UiTextKey.LibraryUndoErrorUnavailable),
        _ => _strings.Get(UiTextKey.LibraryUndoErrorUnknown)
    };

    private sealed class FavoriteRefreshOwner(
        Guid assetId,
        bool desiredIsFavorite,
        long originalSelectionGeneration,
        long originalReloadGeneration,
        LibraryQuery query,
        LibraryFilterIntent filterIntent,
        CancellationToken callerToken,
        CancellationToken operationToken)
    {
        public Guid AssetId { get; } = assetId;
        public bool DesiredIsFavorite { get; } = desiredIsFavorite;
        public long OriginalSelectionGeneration { get; } =
            originalSelectionGeneration;
        public long OriginalReloadGeneration { get; } =
            originalReloadGeneration;
        public LibraryQuery Query { get; } = query;
        public LibraryFilterIntent FilterIntent { get; } = filterIntent;
        public CancellationToken CallerToken { get; } = callerToken;
        public CancellationToken OperationToken { get; } = operationToken;
        public long? LinkedReloadGeneration { get; private set; }
        public long TransferredSelectionGeneration { get; private set; }
        public bool SelectionTransferConfirmed { get; private set; }
        public bool PublicationConfirmed { get; private set; }

        public void LinkReloadGeneration(long generation)
        {
            if (LinkedReloadGeneration.HasValue
                && LinkedReloadGeneration.Value != generation)
            {
                throw new InvalidOperationException(
                    "library.favorite_reload_owner_replaced");
            }

            LinkedReloadGeneration = generation;
        }

        public void ConfirmSelectionTransfer(long selectionGeneration)
        {
            if (SelectionTransferConfirmed
                && TransferredSelectionGeneration != selectionGeneration)
            {
                throw new InvalidOperationException(
                    "library.favorite_selection_owner_replaced");
            }

            TransferredSelectionGeneration = selectionGeneration;
            SelectionTransferConfirmed = true;
        }

        public void ConfirmPublication()
        {
            PublicationConfirmed = true;
        }
    }

    private readonly struct ExplicitQueryOperationScope : IDisposable
    {
        private readonly LibraryViewModel _owner;

        public ExplicitQueryOperationScope(LibraryViewModel owner)
        {
            _owner = owner;
        }

        public void Dispose() =>
            _owner.EndExplicitQueryOperation();
    }

    private sealed record CardRefreshResult(
        IReadOnlyList<LibraryCardViewModel> Items,
        bool SelectedCardChanged,
        bool AnyCardChanged,
        IReadOnlyList<CardUpdate> PendingUpdates);

    private sealed record InitialLibraryCards(
        IReadOnlyList<LibraryAssetDto> Items,
        bool IsPaged,
        bool HasMore,
        LibraryPageCursor? NextCursor);

    private sealed record CardUpdate(
        LibraryCardViewModel Item,
        LibraryAssetDto Card,
        ImageSource? Thumbnail);

    private enum SelectedDetailsReloadOutcome
    {
        Completed,
        Superseded,
        Failed
    }

    private enum ReloadOutcome
    {
        Completed,
        Failed,
        Deferred,
        Stale,
        Superseded,
        Skipped
    }

    private readonly record struct ReloadResult(
        ReloadOutcome Outcome,
        bool ContentChanged)
    {
        public bool Completed =>
            Outcome == ReloadOutcome.Completed;
    }
}

internal enum LibraryReadingProgressRefreshOutcome
{
    Completed,
    Failed,
    Deferred,
    Superseded
}
