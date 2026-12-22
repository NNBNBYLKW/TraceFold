using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Pages;

public enum ReadingProgressKind
{
    Comics,
    EBooks
}

public sealed record ReadingProgressKindOption(
    string Label,
    ReadingProgressKind Kind)
{
    public override string ToString() => Label;
}

public sealed class ReadingProgressListViewModel : ObservableObject,
    IAsyncDisposable
{
    private const int PageSize =
        ComicReadingProgressQueryLimits.DefaultPageSize;

    private readonly IComicReadingProgressQuery _query;
    private readonly IEBookReadingProgressQuery _ebookQuery;
    private readonly IComicReadingServiceFactory _readingFactory;
    private readonly IComicReadingWindowRoute _readerWindows;
    private readonly IEBookReadingProgressOpenRoute _ebookWindows;
    private readonly IReadingProgressLibraryNavigationRoute _libraryNavigation;
    private readonly IUiStringProvider _strings;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _stopSync = new();
    private Task? _drainTask;
    private CancellationTokenSource? _continueCancellation;
    private CancellationTokenSource? _showInLibraryCancellation;
    private bool _disposed;
    private volatile bool _stopping;
    private bool _isLoading;
    private bool _isOpening;
    private bool _hasLoaded;
    private int? _failedOffset;
    private bool _hasMore;
    private long _readingProgressVersion;
    private long _handledReadingProgressVersion;
    private long _kindGeneration;
    private int _offset;
    private long _loadGeneration;
    private int _pendingLoadRequests;
    private ReadingProgressKindOption _selectedKind;
    private ReadingProgressListItemViewModel? _selectedItem;
    private string _searchText = string.Empty;
    private string _appliedSearchText = string.Empty;
    private string _statusMessage = string.Empty;

    public ReadingProgressListViewModel(
        IComicReadingProgressQuery query,
        IEBookReadingProgressQuery ebookQuery,
        IComicReadingServiceFactory readingFactory,
        IComicReadingWindowRoute readerWindows,
        IEBookReadingProgressOpenRoute ebookWindows,
        IReadingProgressLibraryNavigationRoute libraryNavigation,
        IUiStringProvider strings)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _ebookQuery = ebookQuery
            ?? throw new ArgumentNullException(nameof(ebookQuery));
        _readingFactory = readingFactory
            ?? throw new ArgumentNullException(nameof(readingFactory));
        _readerWindows = readerWindows
            ?? throw new ArgumentNullException(nameof(readerWindows));
        _ebookWindows = ebookWindows
            ?? throw new ArgumentNullException(nameof(ebookWindows));
        _libraryNavigation = libraryNavigation
            ?? throw new ArgumentNullException(nameof(libraryNavigation));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        KindOptions =
        [
            new(
                strings.Get(UiTextKey.ReadingProgressKindComics),
                ReadingProgressKind.Comics),
            new(
                strings.Get(UiTextKey.ReadingProgressKindEBooks),
                ReadingProgressKind.EBooks)
        ];
        _selectedKind = KindOptions[0];

        RefreshCommand = new AsyncRelayCommand(
            RefreshFromUserAsync,
            CanRefresh);
        RetryPageCommand = new AsyncRelayCommand(RetryPageAsync, CanRetryPage);
        PreviousPageCommand = new AsyncRelayCommand(
            PreviousPageAsync,
            CanGoToPreviousPage);
        NextPageCommand = new AsyncRelayCommand(
            NextPageAsync,
            CanGoToNextPage);
        ContinueCommand = new AsyncRelayCommand(
            ContinueAsync,
            CanContinue);
        ShowInLibraryCommand = new AsyncRelayCommand(
            ShowInLibraryAsync,
            CanShowInLibrary);
        SearchCommand = new AsyncRelayCommand(
            SearchFromUserAsync,
            CanSearch);
        ClearSearchCommand = new AsyncRelayCommand(
            ClearSearchAsync,
            CanClearSearch);
    }

    public ObservableCollection<ReadingProgressListItemViewModel> Items
    {
        get;
    } = [];

    public IReadOnlyList<ReadingProgressKindOption> KindOptions { get; }

    public ReadingProgressKindOption SelectedKind
    {
        get => _selectedKind;
        set
        {
            if (value is null
                || !KindOptions.Contains(value)
                || !SetProperty(ref _selectedKind, value))
            {
                return;
            }

            Interlocked.Increment(ref _kindGeneration);
            SelectedItem = null;
            Items.Clear();
            _offset = 0;
            _hasMore = false;
            _failedOffset = null;
            _hasLoaded = false;
            StatusMessage = string.Empty;
            NotifyPagePresentation();
            OnPropertyChanged(nameof(EmptyText));
            if (!_stopping)
            {
                _ = LoadPageAsync(
                    0,
                    searchText: _appliedSearchText);
            }
        }
    }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand RetryPageCommand { get; }

    public IAsyncRelayCommand PreviousPageCommand { get; }

    public IAsyncRelayCommand NextPageCommand { get; }

    public IAsyncRelayCommand ContinueCommand { get; }

    public IAsyncRelayCommand ShowInLibraryCommand { get; }

    public IAsyncRelayCommand SearchCommand { get; }

    public IAsyncRelayCommand ClearSearchCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(LoadingVisibility));
                OnPropertyChanged(nameof(EmptyVisibility));
                OnPropertyChanged(nameof(PageEmptyVisibility));
                OnPropertyChanged(nameof(RetryPageVisibility));
                NotifyCommandStates();
            }
        }
    }

    public bool IsOpening
    {
        get => _isOpening;
        private set
        {
            if (SetProperty(ref _isOpening, value))
            {
                NotifyCommandStates();
            }
        }
    }

    public ReadingProgressListItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (value is not null && !IsCurrentRow(value))
                value = null;
            if (SetProperty(ref _selectedItem, value))
            {
                CancelContinueIntent();
                CancelShowInLibraryIntent();
                ContinueCommand.NotifyCanExecuteChanged();
                ShowInLibraryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                CancelContinueIntent();
                CancelShowInLibraryIntent();
                OnPropertyChanged(nameof(SearchClearVisibility));
                NotifyCommandStates();
            }
        }
    }

    public string SearchPlaceholder =>
        _strings.Get(UiTextKey.ReadingProgressSearchPlaceholder);

    public string SearchLabel =>
        _strings.Get(UiTextKey.ReadingProgressSearchLabel);

    public string SearchButtonText =>
        _strings.Get(UiTextKey.ReadingProgressSearchButtonText);

    public string ClearSearchButtonText =>
        _strings.Get(UiTextKey.ReadingProgressClearSearchButtonText);

    public Visibility SearchClearVisibility =>
        !string.IsNullOrWhiteSpace(SearchText)
        || !string.IsNullOrWhiteSpace(_appliedSearchText)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(StatusVisibility));
                OnPropertyChanged(nameof(EmptyVisibility));
            }
        }
    }

    public string RetryPageText => _failedOffset is int offset
        ? string.Format(CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ReadingProgressRetryPageFormat), offset / PageSize + 1)
        : string.Empty;

    public Visibility RetryPageVisibility => _failedOffset.HasValue && !IsLoading
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string PageRangeText => _hasLoaded && _failedOffset is null
        ? string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ReadingProgressPageRangeFormat),
            checked(_offset / PageSize + 1),
            Items.Count)
        : string.Empty;

    public Visibility LoadingVisibility => IsLoading
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility StatusVisibility =>
        string.IsNullOrWhiteSpace(StatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility EmptyVisibility =>
        !IsLoading
        && _hasLoaded
        && _failedOffset is null
        && Items.Count == 0
        && _offset == 0
        && !_hasMore
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string EmptyText =>
        !string.IsNullOrWhiteSpace(_appliedSearchText)
            ? _strings.Get(
                SelectedKind.Kind == ReadingProgressKind.Comics
                    ? UiTextKey.ReadingProgressComicSearchEmpty
                    : UiTextKey.ReadingProgressEBookSearchEmpty)
            : _strings.Get(
                SelectedKind.Kind == ReadingProgressKind.Comics
                    ? UiTextKey.ReadingProgressComicEmpty
                    : UiTextKey.ReadingProgressEBookEmpty);

    public Visibility PageEmptyVisibility =>
        !IsLoading
        && _hasLoaded
        && _failedOffset is null
        && Items.Count == 0
        && (_offset > 0 || _hasMore)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ListVisibility => Items.Count == 0
        ? Visibility.Collapsed
        : Visibility.Visible;

    public Task RefreshAsync() =>
        LoadPageAsync(0, searchText: _appliedSearchText);

    public void MarkReadingProgressChanged() =>
        Interlocked.Increment(ref _readingProgressVersion);

    public async Task RefreshAfterReadingProgressChangedAsync(
        Func<bool> isActive)
    {
        ArgumentNullException.ThrowIfNull(isActive);
        while (!_stopping)
        {
            if (!isActive())
            {
                return;
            }

            long requestedVersion =
                Volatile.Read(ref _readingProgressVersion);
            if (requestedVersion
                <= Volatile.Read(ref _handledReadingProgressVersion))
            {
                return;
            }

            bool loaded = await LoadPageAsync(
                offset: 0,
                useCurrentOffsetAtLoad: true,
                preserveSelection: true,
                automaticReadingProgressRefresh: true,
                automaticRefreshAllowed: isActive);
            if (!loaded)
            {
                return;
            }
        }
    }

    public void StopAccepting()
    {
        lock (_stopSync)
        {
            if (_drainTask is not null)
            {
                return;
            }

            _stopping = true;
            CancelLifetime();
            _drainTask = DrainOperationsAsync();
            NotifyCommandStates();
        }
    }

    public async Task<bool> StopAsync(
        CancellationToken cancellationToken)
    {
        StopAccepting();
        Task drainTask = Volatile.Read(ref _drainTask)
            ?? throw new InvalidOperationException(
                "Reading progress drain was not started.");

        try
        {
            await drainTask.WaitAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (await StopAsync(CancellationToken.None))
        {
            _operationGate.Dispose();
            _lifetime.Dispose();
            _disposed = true;
        }
    }

    private bool CanRefresh() =>
        !_stopping && !IsLoading && !IsOpening;

    private bool CanRetryPage() => CanRefresh() && _failedOffset.HasValue;

    private Task RetryPageAsync() =>
        CanRetryPage() && _failedOffset is int offset
            ? LoadPageAsync(offset, searchText: _appliedSearchText)
            : Task.CompletedTask;

    private bool CanGoToPreviousPage() =>
        !_stopping
        && !IsLoading
        && !IsOpening
        && _failedOffset is null
        && _offset > 0;

    private bool CanGoToNextPage() =>
        !_stopping
        && !IsLoading
        && !IsOpening
        && _failedOffset is null
        && _hasMore;

    private bool IsCurrentRow(ReadingProgressListItemViewModel item) =>
        item.Kind == SelectedKind.Kind && Items.Any(row => ReferenceEquals(row, item));

    private bool CanContinue() =>
        !_stopping
        && !IsLoading
        && !IsOpening
        && _failedOffset is null
        && SelectedItem is { } selected
        && IsCurrentRow(selected);

    private bool CanShowInLibrary() => CanContinue();

    private bool CanSearch() =>
        !_stopping
        && !IsLoading
        && !IsOpening
        && !string.IsNullOrWhiteSpace(SearchText);

    private bool CanClearSearch() =>
        !_stopping
        && !IsLoading
        && !IsOpening
        && (SearchText.Length != 0
            || _appliedSearchText.Length != 0);

    private Task PreviousPageAsync() =>
        LoadPageAsync(
            Math.Max(0, _offset - PageSize),
            searchText: _appliedSearchText);

    private Task NextPageAsync() =>
        LoadPageAsync(
            checked(_offset + PageSize),
            searchText: _appliedSearchText);

    private async Task RefreshFromUserAsync()
    {
        await LoadPageAsync(
            0,
            searchText: _appliedSearchText,
            showManualRefreshCount: true);
    }

    private async Task SearchFromUserAsync()
    {
        string submitted = SearchText.Trim();
        if (submitted.Length == 0)
        {
            await ClearSearchAsync();
            return;
        }
        SetAppliedSearch(submitted);
        await LoadPageAsync(
            0,
            searchText: submitted,
            showSearchCount: true);
    }

    private async Task ClearSearchAsync()
    {
        if (SearchText.Length != 0)
        {
            SearchText = string.Empty;
        }
        SetAppliedSearch(string.Empty);
        await LoadPageAsync(
            0,
            searchText: string.Empty,
            showSearchCount: false);
    }

    private void SetAppliedSearch(string value)
    {
        if (StringComparer.Ordinal.Equals(
                _appliedSearchText,
                value))
        {
            return;
        }
        _appliedSearchText = value;
        SelectedItem = null;
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(SearchClearVisibility));
        NotifyCommandStates();
    }

    private async Task<bool> LoadPageAsync(
        int offset,
        string? searchText = null,
        bool reportFailure = true,
        string? successStatus = null,
        bool showManualRefreshCount = false,
        bool showSearchCount = false,
        bool useCurrentOffsetAtLoad = false,
        bool preserveSelection = false,
        bool automaticReadingProgressRefresh = false,
        Func<bool>? automaticRefreshAllowed = null)
    {
        if (_stopping)
        {
            return false;
        }

        if (automaticReadingProgressRefresh
            && (automaticRefreshAllowed?.Invoke() != true
                || Volatile.Read(ref _readingProgressVersion)
                    <= Volatile.Read(
                        ref _handledReadingProgressVersion)))
        {
            return false;
        }

        string requestedSearchText =
            searchText ?? _appliedSearchText;
        CancellationToken cancellationToken = _lifetime.Token;
        if (!automaticReadingProgressRefresh)
            CancelContinueIntent();
        CancelShowInLibraryIntent();
        bool acquired = false;
        long generation = 0;
        ReadingProgressKind requestedKind = SelectedKind.Kind;
        long requestedKindGeneration =
            Volatile.Read(ref _kindGeneration);
        BeginLoadRequest();
        int effectiveOffset = offset;
        long observedReadingProgressVersion = 0;
        bool CanPublish() =>
            !_stopping && !cancellationToken.IsCancellationRequested
            && generation > 0 && generation == Volatile.Read(ref _loadGeneration)
            && requestedKindGeneration == Volatile.Read(ref _kindGeneration)
            && requestedKind == SelectedKind.Kind
            && StringComparer.Ordinal.Equals(requestedSearchText, _appliedSearchText)
            && (!automaticReadingProgressRefresh || automaticRefreshAllowed?.Invoke() == true);

        try
        {
            await _operationGate.WaitAsync(cancellationToken);
            acquired = true;
            if (_stopping || cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (useCurrentOffsetAtLoad)
                effectiveOffset = _failedOffset ?? _offset;
            observedReadingProgressVersion =
                Volatile.Read(ref _readingProgressVersion);
            if (automaticReadingProgressRefresh
                && (automaticRefreshAllowed?.Invoke() != true
                    || observedReadingProgressVersion
                        <= Volatile.Read(
                            ref _handledReadingProgressVersion)))
            {
                return false;
            }

            generation = Interlocked.Increment(
                ref _loadGeneration);
            if (!automaticReadingProgressRefresh)
                StatusMessage = string.Empty;
            NotifyPagePresentation();

            IReadOnlyList<ReadingProgressListItemViewModel> pageItems;
            bool hasMore;
            if (requestedKind == ReadingProgressKind.Comics)
            {
                ComicReadingProgressListPage page =
                    await _query.QueryAsync(
                        effectiveOffset,
                        PageSize,
                        requestedSearchText,
                        cancellationToken);
                pageItems = page.Items
                    .Select(item => new ReadingProgressListItemViewModel(
                        item,
                        _strings))
                    .ToArray();
                hasMore = page.HasMore;
            }
            else
            {
                EBookReadingProgressListPage page =
                    await _ebookQuery.QueryAsync(
                        effectiveOffset,
                        PageSize,
                        requestedSearchText,
                        cancellationToken);
                pageItems = page.Items
                    .Select(item => new ReadingProgressListItemViewModel(
                        item,
                        _strings))
                    .ToArray();
                hasMore = page.HasMore;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanPublish())
                return false;

            ReadingProgressListItemViewModel? previousSelection =
                preserveSelection ? SelectedItem : null;
            Items.Clear();
            foreach (ReadingProgressListItemViewModel item in pageItems)
            {
                Items.Add(item);
            }

            _failedOffset = null;
            _offset = effectiveOffset;
            _hasMore = hasMore;
            _hasLoaded = true;
            SelectedItem = previousSelection is null
                ? null
                : Items.FirstOrDefault(item =>
                    HasSameSource(previousSelection, item));
            MarkReadingProgressVersionHandled(
                observedReadingProgressVersion);
            if (automaticReadingProgressRefresh)
                StatusMessage = string.Empty;
            if (!showManualRefreshCount
                && Items.Count == 0
                && (effectiveOffset > 0 || hasMore))
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ReadingProgressPageEmpty);
            }
            else if (!string.IsNullOrWhiteSpace(successStatus))
            {
                StatusMessage = successStatus;
            }
            else if (showManualRefreshCount)
            {
                StatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.ReadingProgressRefreshCompletedFormat),
                    Items.Count);
            }
            else if (showSearchCount && Items.Count > 0)
            {
                StatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.ReadingProgressSearchResultsFormat),
                    Items.Count);
            }

            NotifyPagePresentation();
            return true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch
        {
            if (reportFailure && CanPublish())
            {
                SelectedItem = null;
                // Rows from a different query or page are not the failed page.
                Items.Clear();
                _failedOffset = effectiveOffset;
                _hasLoaded = true;
                StatusMessage = requestedSearchText.Length == 0
                    ? _strings.Get(UiTextKey.ReadingProgressLoadFailed)
                    : string.Format(CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.ReadingProgressSearchLoadFailedFormat), requestedSearchText);
                NotifyPagePresentation();
            }
            return false;
        }
        finally
        {
            try
            {
                if (acquired)
                {
                    _operationGate.Release();
                }
            }
            finally
            {
                EndLoadRequest();
            }
        }
    }

    private void BeginLoadRequest()
    {
        Interlocked.Increment(ref _pendingLoadRequests);
        IsLoading = true;
    }

    private void EndLoadRequest()
    {
        if (Interlocked.Decrement(ref _pendingLoadRequests) == 0)
        {
            IsLoading = false;
        }
    }

    private void MarkReadingProgressVersionHandled(long version)
    {
        long handled = Volatile.Read(
            ref _handledReadingProgressVersion);
        while (version > handled)
        {
            long prior = Interlocked.CompareExchange(
                ref _handledReadingProgressVersion,
                version,
                handled);
            if (prior == handled)
            {
                return;
            }

            handled = prior;
        }
    }

    private async Task ContinueAsync()
    {
        ReadingProgressListItemViewModel? selected = SelectedItem;
        if (selected is null || !CanContinue())
            return;

        CancelShowInLibraryIntent();
        var intent = CancellationTokenSource.CreateLinkedTokenSource(
            _lifetime.Token);
        CancellationTokenSource? previousIntent = Interlocked.Exchange(
            ref _continueCancellation,
            intent);
        CancelAndDispose(previousIntent);
        CancellationToken cancellationToken = intent.Token;
        bool acquired = false;
        bool refreshAfter = false;
        string? refreshStatus = null;
        bool IsCurrentIntent() =>
            !_stopping
            && !cancellationToken.IsCancellationRequested
            && ReferenceEquals(
                Volatile.Read(ref _continueCancellation),
                intent)
            && ReferenceEquals(SelectedItem, selected);
        try
        {
            await _operationGate.WaitAsync(cancellationToken);
            acquired = true;
            if (!IsCurrentIntent())
            {
                return;
            }

            IsOpening = true;
            StatusMessage = string.Empty;
            if (selected.Kind == ReadingProgressKind.EBooks)
            {
                EBookReadingProgressListItem? current =
                    await _ebookQuery.FindCurrentAsync(
                        selected.AssetId,
                        cancellationToken);
                if (!IsCurrentIntent())
                {
                    return;
                }

                if (current is null
                    || !HasSameSource(selected, current))
                {
                    refreshAfter = true;
                    refreshStatus = _strings.Get(
                        UiTextKey.ReadingProgressSourceChanged);
                }
                else
                {
                    EBookReadingProgressOpenResult result =
                        await _ebookWindows.OpenAsync(
                            current,
                            cancellationToken);
                    if (!IsCurrentIntent())
                    {
                        return;
                    }

                    if (result
                        == EBookReadingProgressOpenResult.Opened)
                    {
                        StatusMessage = string.Empty;
                    }
                    else if (result
                        == EBookReadingProgressOpenResult.TargetChanged)
                    {
                        refreshAfter = true;
                        refreshStatus = _strings.Get(
                            UiTextKey.ReadingProgressSourceChanged);
                    }
                    else
                    {
                        StatusMessage = result switch
                        {
                            EBookReadingProgressOpenResult.Unavailable =>
                                _strings.Get(
                                    UiTextKey.EBookReaderSourceUnavailable),
                            EBookReadingProgressOpenResult.Cancelled =>
                                _strings.Get(
                                    UiTextKey.ReadingProgressOpenCancelled),
                            _ => _strings.Get(
                                UiTextKey.EBookReaderOpenFailed)
                        };
                    }
                }
            }
            else
            {
                ComicReadingProgressListItem? current =
                    await _query.FindCurrentAsync(
                        selected.AssetId,
                        cancellationToken);
                if (!IsCurrentIntent())
                {
                    return;
                }

                if (current is null
                    || !HasSameSource(selected, current)
                    || current.ProgressVersion
                        < selected.Item!.ProgressVersion
                    || current.ProgressVersion
                            == selected.Item.ProgressVersion
                        && current.CurrentPageId
                            != selected.Item.CurrentPageId)
                {
                    refreshAfter = true;
                    refreshStatus = _strings.Get(
                        UiTextKey.ReadingProgressSourceChanged);
                }
                else
                {
                    ComicReadingService service =
                        await _readingFactory.CreateAsync(
                            cancellationToken);
                    if (!IsCurrentIntent())
                    {
                        return;
                    }

                    ComicVolumeState? volume =
                        await service.LoadAsync(
                            current.AssetId,
                            cancellationToken);
                    if (!IsCurrentIntent())
                    {
                        return;
                    }

                    if (volume is not { } currentVolume
                        || !IsContinuable(currentVolume, current))
                    {
                        refreshAfter = true;
                        refreshStatus = _strings.Get(
                            UiTextKey.ReadingProgressSourceChanged);
                    }
                    else
                    {
                        ComicEditorTarget target =
                            ComicEditorTarget.Create(
                                service.Binding,
                                current.AssetId,
                                currentVolume.SourceKind,
                                currentVolume.SourceVersionId,
                                currentVolume.SourceManifest
                                    .SourceSha256);
                        ComicEditorOpenResult result =
                            await _readerWindows.OpenFromProgressAsync(
                                target,
                                current.DisplayName,
                                current.ProgressVersion,
                                current.CurrentPageId,
                                cancellationToken);
                        if (!IsCurrentIntent())
                        {
                            return;
                        }

                        if (result is
                            ComicEditorOpenResult.Opened
                            or ComicEditorOpenResult.ActivatedExisting)
                        {
                            StatusMessage = string.Empty;
                        }
                        else if (result
                            == ComicEditorOpenResult.TargetChanged)
                        {
                            refreshAfter = true;
                            refreshStatus = _strings.Get(
                                UiTextKey.ReadingProgressSourceChanged);
                        }
                        else
                        {
                            StatusMessage = result switch
                            {
                                ComicEditorOpenResult.AnotherEditorOpen =>
                                    _strings.Get(
                                        UiTextKey
                                            .ComicReaderAnotherWindowOpen),
                                ComicEditorOpenResult.Unavailable =>
                                    _strings.Get(
                                        UiTextKey
                                            .ComicReaderWindowUnavailable),
                                ComicEditorOpenResult.Cancelled =>
                                    _strings.Get(
                                        UiTextKey
                                            .ComicReaderOperationCancelled),
                                ComicEditorOpenResult.Failed =>
                                    _strings.Get(
                                        UiTextKey.ComicReaderOpenFailed),
                                ComicEditorOpenResult.CleanupFailed =>
                                    _strings.Get(
                                        UiTextKey
                                            .ComicReaderWindowCloseFailed),
                                _ => string.Empty
                            };
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            if (IsCurrentIntent())
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ReadingProgressContinueFailed);
            }
        }
        finally
        {
            if (acquired)
            {
                IsOpening = false;
                _operationGate.Release();
            }
            if (ReferenceEquals(Interlocked.CompareExchange(ref _continueCancellation, null, intent), intent))
                intent.Dispose();
            else
                refreshAfter = false;
        }

        if (refreshAfter && !_stopping)
        {
            SelectedItem = null;
            await LoadPageAsync(
                0,
                searchText: _appliedSearchText,
                reportFailure: true,
                successStatus: refreshStatus);
        }
    }

    private async Task ShowInLibraryAsync()
    {
        ReadingProgressListItemViewModel? selected = SelectedItem;
        if (selected is null || !CanShowInLibrary())
            return;

        CancelContinueIntent();
        ReadingProgressLibraryNavigationTicket navigationTicket =
            _libraryNavigation.Capture();
        var intent = CancellationTokenSource.CreateLinkedTokenSource(
            _lifetime.Token);
        CancellationTokenSource? previousIntent = Interlocked.Exchange(
            ref _showInLibraryCancellation,
            intent);
        CancelAndDispose(previousIntent);
        CancellationToken cancellationToken = intent.Token;
        bool acquired = false;
        bool IsCurrentIntent() =>
            !_stopping
            && !cancellationToken.IsCancellationRequested
            && ReferenceEquals(
                Volatile.Read(ref _showInLibraryCancellation),
                intent)
            && ReferenceEquals(SelectedItem, selected);
        try
        {
            await _operationGate.WaitAsync(cancellationToken);
            acquired = true;
            if (!IsCurrentIntent())
            {
                return;
            }

            IsOpening = true;
            StatusMessage = string.Empty;
            bool currentMatches;
            if (selected.Kind == ReadingProgressKind.EBooks)
            {
                EBookReadingProgressListItem? current =
                    await _ebookQuery.FindCurrentAsync(
                        selected.AssetId,
                        cancellationToken);
                currentMatches = current is not null
                    && HasSameShowInLibraryProgress(
                        selected,
                        current);
            }
            else
            {
                ComicReadingProgressListItem? current =
                    await _query.FindCurrentAsync(
                        selected.AssetId,
                        cancellationToken);
                currentMatches = current is not null
                    && HasSameShowInLibraryProgress(
                        selected,
                        current);
            }

            if (!IsCurrentIntent())
            {
                return;
            }
            if (!currentMatches)
            {
                StatusMessage = _strings.Get(
                    UiTextKey.ReadingProgressShowInLibrarySourceChanged);
                return;
            }

            ReadingProgressLibraryNavigationOutcome result =
                await _libraryNavigation.OpenAsync(
                    selected.AssetId,
                    navigationTicket,
                    IsCurrentIntent,
                    cancellationToken);
            if (!IsCurrentIntent())
            {
                return;
            }

            StatusMessage = result switch
            {
                ReadingProgressLibraryNavigationOutcome.Opened =>
                    _strings.Get(
                        UiTextKey.ReadingProgressShowInLibrarySucceeded),
                ReadingProgressLibraryNavigationOutcome.TargetMissing =>
                    _strings.Get(
                        UiTextKey.ReadingProgressShowInLibraryUnavailable),
                ReadingProgressLibraryNavigationOutcome.Superseded =>
                    _strings.Get(
                        UiTextKey.ReadingProgressShowInLibrarySuperseded),
                ReadingProgressLibraryNavigationOutcome.ShuttingDown =>
                    _strings.Get(
                        UiTextKey.ReadingProgressShowInLibraryShuttingDown),
                ReadingProgressLibraryNavigationOutcome
                    .CommittedWithPresentationFailure =>
                    _strings.Get(
                        UiTextKey
                            .ReadingProgressShowInLibraryPresentationFailed),
                ReadingProgressLibraryNavigationOutcome
                    .CommittedButActivationFailed =>
                    _strings.Get(
                        UiTextKey
                            .ReadingProgressShowInLibraryForegroundFailed),
                _ => _strings.Get(
                    UiTextKey.ReadingProgressShowInLibraryFailed)
            };
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            if (IsCurrentIntent())
            {
                StatusMessage = _strings.Get(
                    UiTextKey.ReadingProgressShowInLibraryFailed);
            }
        }
        finally
        {
            if (acquired)
            {
                IsOpening = false;
                _operationGate.Release();
            }
            if (ReferenceEquals(Interlocked.CompareExchange(ref _showInLibraryCancellation, null, intent), intent))
                intent.Dispose();
        }
    }

    private static bool HasSameSource(
        ReadingProgressListItemViewModel expected,
        ReadingProgressListItemViewModel current)
    {
        if (expected.Kind != current.Kind)
        {
            return false;
        }

        if (expected.Kind == ReadingProgressKind.Comics)
        {
            ComicReadingProgressListItem left = expected.Item!;
            ComicReadingProgressListItem right = current.Item!;
            return left.AssetId == right.AssetId
                && left.SourceKind == right.SourceKind
                && left.SourceVersionId == right.SourceVersionId
                && StringComparer.Ordinal.Equals(
                    left.SourceSha256,
                    right.SourceSha256);
        }

        EBookReadingProgressListItem ebookLeft =
            expected.EBookItem!;
        EBookReadingProgressListItem ebookRight =
            current.EBookItem!;
        return ebookLeft.AssetId == ebookRight.AssetId
            && ebookLeft.MetadataVersion
                == ebookRight.MetadataVersion
            && ebookLeft.Format == ebookRight.Format
            && ebookLeft.SourceLength == ebookRight.SourceLength
            && StringComparer.OrdinalIgnoreCase.Equals(
                ebookLeft.SourceSha256,
                ebookRight.SourceSha256);
    }

    private static bool HasSameSource(
        ReadingProgressListItemViewModel expected,
        EBookReadingProgressListItem current) =>
        expected.EBookItem is { } left
        && left.AssetId == current.AssetId
        && left.MetadataVersion == current.MetadataVersion
        && left.Format == current.Format
        && left.SourceLength == current.SourceLength
        && StringComparer.OrdinalIgnoreCase.Equals(
            left.SourceSha256,
            current.SourceSha256)
        && left.PositionIndex0 == current.PositionIndex0
        && left.PositionCount == current.PositionCount
        && left.ProgressSavedAtUtc == current.ProgressSavedAtUtc;

    private static bool HasSameSource(
        ReadingProgressListItemViewModel expected,
        ComicReadingProgressListItem current) =>
        expected.Item is { } left
        && left.AssetId == current.AssetId
        && left.SourceKind == current.SourceKind
        && left.SourceVersionId == current.SourceVersionId
        && StringComparer.Ordinal.Equals(
            left.SourceSha256,
            current.SourceSha256);

    private static bool HasSameShowInLibraryProgress(
        ReadingProgressListItemViewModel expected,
        EBookReadingProgressListItem current) =>
        HasSameSource(expected, current);

    private static bool HasSameShowInLibraryProgress(
        ReadingProgressListItemViewModel expected,
        ComicReadingProgressListItem current) =>
        expected.Item is { } left
        && left.AssetId == current.AssetId
        && left.SourceKind == current.SourceKind
        && left.SourceVersionId == current.SourceVersionId
        && StringComparer.Ordinal.Equals(
            left.SourceSha256,
            current.SourceSha256)
        && left.CurrentPageId == current.CurrentPageId
        && left.PageNumber == current.PageNumber
        && left.PageCount == current.PageCount
        && left.OrderVersion == current.OrderVersion
        && left.ProgressVersion == current.ProgressVersion
        && left.ProgressSavedAtUtc == current.ProgressSavedAtUtc;

    private static bool IsContinuable(
        ComicVolumeState volume,
        ComicReadingProgressListItem expected) =>
        volume.Status == ComicVolumeStatus.Active
        && volume.Progress.CurrentPageId is Guid currentPageId
        && volume.AssetId == expected.AssetId
        && volume.SourceKind == expected.SourceKind
        && volume.SourceVersionId == expected.SourceVersionId
        && StringComparer.Ordinal.Equals(
            volume.SourceManifest.SourceSha256,
            expected.SourceSha256)
        && !volume.Progress.IsCompleted
        && volume.DisplayPageIds.Contains(currentPageId)
        && (volume.Progress.Version > expected.ProgressVersion
            || volume.Progress.Version == expected.ProgressVersion
                && currentPageId == expected.CurrentPageId);

    private async Task DrainOperationsAsync()
    {
        bool acquired = false;
        try
        {
            await _operationGate.WaitAsync(CancellationToken.None);
            acquired = true;
        }
        finally
        {
            if (acquired)
            {
                _operationGate.Release();
            }
        }
    }

    private void NotifyPagePresentation()
    {
        OnPropertyChanged(nameof(PageRangeText));
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(PageEmptyVisibility));
        OnPropertyChanged(nameof(ListVisibility));
        OnPropertyChanged(nameof(RetryPageText));
        OnPropertyChanged(nameof(RetryPageVisibility));
        OnPropertyChanged(nameof(EmptyText));
        NotifyCommandStates();
    }

    private void NotifyCommandStates()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        RetryPageCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        ContinueCommand.NotifyCanExecuteChanged();
        ShowInLibraryCommand.NotifyCanExecuteChanged();
        SearchCommand.NotifyCanExecuteChanged();
        ClearSearchCommand.NotifyCanExecuteChanged();
    }

    private void CancelLifetime()
    {
        try
        {
            _lifetime.Cancel();
        }
        catch
        {
            // Cleanup still waits for the serialized operation to finish.
        }
        CancelContinueIntent();
        CancelShowInLibraryIntent();
    }

    private void CancelContinueIntent()
    {
        CancellationTokenSource? intent = Interlocked.Exchange(
            ref _continueCancellation,
            null);
        CancelAndDispose(intent);
    }

    private void CancelShowInLibraryIntent()
    {
        CancellationTokenSource? intent = Interlocked.Exchange(
            ref _showInLibraryCancellation,
            null);
        CancelAndDispose(intent);
    }

    private static void CancelAndDispose(CancellationTokenSource? intent)
    {
        if (intent is null)
        {
            return;
        }

        try
        {
            intent.Cancel();
        }
        catch
        {
            // The owning operation still observes the non-cancel state.
        }

        intent.Dispose();
    }
}

public sealed class ReadingProgressListItemViewModel
{
    private readonly IUiStringProvider _strings;

    public ReadingProgressListItemViewModel(
        ComicReadingProgressListItem item,
        IUiStringProvider strings)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        Kind = ReadingProgressKind.Comics;
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
    }

    public ReadingProgressListItemViewModel(
        EBookReadingProgressListItem item,
        IUiStringProvider strings)
    {
        EBookItem = item ?? throw new ArgumentNullException(nameof(item));
        Kind = ReadingProgressKind.EBooks;
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
    }

    public ReadingProgressKind Kind { get; }

    public ComicReadingProgressListItem? Item { get; }

    public EBookReadingProgressListItem? EBookItem { get; }

    public Guid AssetId => Item?.AssetId ?? EBookItem!.AssetId;

    public string DisplayName =>
        Item?.DisplayName ?? EBookItem!.DisplayName;

    public string FileName => Item?.FileName ?? EBookItem!.FileName;

    public string PageText => Item is { } comic
        ? string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ReadingProgressPageFormat),
            comic.PageNumber,
            comic.PageCount)
        : string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(EBookItem!.Format == EBookFormat.Pdf
                ? UiTextKey.ReadingProgressPageFormat
                : UiTextKey.ReadingProgressChapterFormat),
            EBookItem.PositionIndex0 + 1,
            EBookItem.PositionCount);

    public string SourceKindText => Item is { } comic
        ? _strings.Get(comic.SourceKind switch
        {
            ComicSourceKind.ImageDirectory =>
                UiTextKey.LibraryImportComicFolderSourceKindDirectory,
            ComicSourceKind.CbzArchive =>
                UiTextKey.LibraryImportComicFolderSourceKindCbz,
            _ => UiTextKey.LibraryImportComicFolderSourceKindUnknown
        })
        : _strings.Get(EBookItem!.Format == EBookFormat.Pdf
            ? UiTextKey.ReadingProgressPdfKind
            : UiTextKey.ReadingProgressEpubKind);

    public string SavedAtText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.ReadingProgressSavedAtFormat),
        (Item?.ProgressSavedAtUtc
            ?? EBookItem!.ProgressSavedAtUtc).ToLocalTime());

    public string StableIdentity =>
        AssetId.ToString("N")[..8];

    public string AccessibleName => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.ReadingProgressItemAccessibleNameFormat),
        DisplayName,
        FileName,
        PageText,
        StableIdentity);
}
