using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Reading;

public sealed partial class EBookBookmarkSearchViewModel : ObservableObject
{
    private readonly IEBookReaderBookmarkSearch _search;
    private readonly IEBookReaderBookmarkSelectionPreviewService
        _selectionPreview;
    private readonly IUiStringProvider _strings;
    private CancellationTokenSource? _searchCancellation;
    private CancellationTokenSource? _selectionPreviewCancellation;
    private long _requestGeneration;
    private long _publishedPageGeneration;
    private long _selectionPreviewGeneration;
    private EBookBookmarkSearchHitViewModel? _activeSelectionPreview;
    private bool _hasPreviousPage;
    private bool _hasNextPage;
    private int _pageOrdinal;
    private EBookBookmarkSearchOpenRequest? _activeOpenRequest;
    private long _searchScopeGeneration;
    private bool _isExpanded;

    public EBookBookmarkSearchViewModel(
        IEBookReaderBookmarkSearch search,
        IEBookReaderBookmarkSelectionPreviewService selectionPreview,
        IUiStringProvider strings)
    {
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _selectionPreview = selectionPreview
            ?? throw new ArgumentNullException(nameof(selectionPreview));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        SearchCommand = new AsyncRelayCommand(SearchAsync, CanSearch);
        NextPageCommand = new AsyncRelayCommand(
            NextPageAsync,
            CanNextPage);
        PreviousPageCommand = new AsyncRelayCommand(
            PreviousPageAsync,
            CanPreviousPage);
        CancelCommand = new RelayCommand(CancelPendingSearch, () =>
            IsSearching);
        ClearCommand = new RelayCommand(Clear, CanClear);
    }

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<EBookBookmarkSearchHitViewModel> Results
    { get; private set; } = Array.Empty<EBookBookmarkSearchHitViewModel>();

    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    public bool IsExpanded
    {
        get => _isExpanded;
        private set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PanelVisibility));
            SearchCommand.NotifyCanExecuteChanged();
            NextPageCommand.NotifyCanExecuteChanged();
            PreviousPageCommand.NotifyCanExecuteChanged();
            ClearCommand.NotifyCanExecuteChanged();
            SearchStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Visibility PanelVisibility =>
        IsExpanded ? Visibility.Visible : Visibility.Collapsed;

    public IAsyncRelayCommand SearchCommand { get; }

    public IAsyncRelayCommand NextPageCommand { get; }

    public IAsyncRelayCommand PreviousPageCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IRelayCommand ClearCommand { get; }

    public event EventHandler? SearchStateChanged;

    public Visibility CancelVisibility =>
        IsSearching ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ResultsVisibility =>
        Results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility StatusVisibility =>
        StatusText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool HasPreviousPage
    {
        get => _hasPreviousPage;
        private set
        {
            if (_hasPreviousPage == value)
            {
                return;
            }
            _hasPreviousPage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PaginationVisibility));
            NextPageCommand.NotifyCanExecuteChanged();
            PreviousPageCommand.NotifyCanExecuteChanged();
        }
    }

    public bool HasNextPage
    {
        get => _hasNextPage;
        private set
        {
            if (_hasNextPage == value)
            {
                return;
            }
            _hasNextPage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PaginationVisibility));
            NextPageCommand.NotifyCanExecuteChanged();
            PreviousPageCommand.NotifyCanExecuteChanged();
        }
    }

    public int PageOrdinal
    {
        get => _pageOrdinal;
        private set
        {
            if (_pageOrdinal == value)
            {
                return;
            }
            _pageOrdinal = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PagePositionText));
        }
    }

    public string PagePositionText =>
        HasPreviousPage || HasNextPage
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.EBookBookmarkSearchPagePositionFormat),
                PageOrdinal,
                Results.Count)
            : string.Empty;

    public Visibility PaginationVisibility =>
        Results.Count > 0 && (HasPreviousPage || HasNextPage)
            ? Visibility.Visible
            : Visibility.Collapsed;

    partial void OnQueryChanged(string value)
    {
        _ = value;
        CancelOpenRequest();
        CancelSelectionPreview();
        CancelPendingSearch();
        InvalidatePublishedPage();
        Results = Array.Empty<EBookBookmarkSearchHitViewModel>();
        StatusText = string.Empty;
        ClearPagination();
        SearchCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        SearchStateChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnResultsChanged(
        IReadOnlyList<EBookBookmarkSearchHitViewModel> value)
    {
        _ = value;
        OnPropertyChanged(nameof(ResultsVisibility));
        OnPropertyChanged(nameof(PagePositionText));
        OnPropertyChanged(nameof(PaginationVisibility));
        NextPageCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        SearchStateChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnIsSearchingChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(CancelVisibility));
        SearchCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }

    partial void OnStatusTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(StatusVisibility));
        ClearCommand.NotifyCanExecuteChanged();
    }

    public void CancelPendingSearch()
    {
        Interlocked.Increment(ref _requestGeneration);
        CancellationTokenSource? cancellation =
            Interlocked.Exchange(ref _searchCancellation, null);
        cancellation?.Cancel();
        IsSearching = false;
    }

    public void Expand()
    {
        IsExpanded = true;
    }

    public void Collapse() => Reset();

    public void ToggleExpanded()
    {
        if (IsExpanded)
        {
            Collapse();
        }
        else
        {
            Expand();
        }
    }

    public void Reset()
    {
        IsExpanded = false;
        Interlocked.Increment(ref _searchScopeGeneration);
        CancelOpenRequest();
        CancelSelectionPreview();
        CancelPendingSearch();
        InvalidatePublishedPage();
        Query = string.Empty;
        Results = Array.Empty<EBookBookmarkSearchHitViewModel>();
        StatusText = string.Empty;
        ClearPagination();
    }

    public void UpdateLibraryContext(
        EBookBookmarkSearchLibraryContext context)
    {
        if (!context.IsValid)
        {
            CancelOpenRequest();
        }
        else
        {
            EBookBookmarkSearchOpenRequest? active =
                Volatile.Read(ref _activeOpenRequest);
            if (active is not null
                && !IsOpenRequestCurrentCore(active, context))
            {
                CancelOpenRequest();
            }
        }

        CancelSelectionPreview();
    }

    public EBookBookmarkSearchOpenStart TryBeginOpen(
        EBookBookmarkSearchHitViewModel hit,
        EBookBookmarkSearchLibraryContext context,
        CancellationToken pageCancellation)
    {
        ArgumentNullException.ThrowIfNull(hit);
        if (pageCancellation.IsCancellationRequested)
        {
            return new(
                EBookBookmarkSearchOpenStartStatus.Canceled,
                null);
        }
        if (!IsExpanded)
        {
            return new(
                EBookBookmarkSearchOpenStartStatus.PanelCollapsed,
                null);
        }
        if (IsSearching)
        {
            return new(
                EBookBookmarkSearchOpenStartStatus.SearchInProgress,
                null);
        }
        if (!context.IsValid)
        {
            CancelOpenRequest();
            return new(
                EBookBookmarkSearchOpenStartStatus.InvalidSelectionContext,
                null);
        }

        EBookBookmarkSearchOpenRequest? existing =
            Volatile.Read(ref _activeOpenRequest);
        if (existing is not null)
        {
            if (IsOpenRequestCurrentCore(existing, context))
            {
                return new(
                    EBookBookmarkSearchOpenStartStatus.AlreadyOpening,
                    null);
            }

            CancelOpenRequest();
        }

        if (context.IsBatchSelection)
        {
            return new(
                EBookBookmarkSearchOpenStartStatus
                    .BatchSelectionUnsupported,
                null);
        }
        if (!IsPublishedHit(hit))
        {
            return new(
                EBookBookmarkSearchOpenStartStatus.HitUnavailable,
                null);
        }

        var request = new EBookBookmarkSearchOpenRequest(
            hit,
            context,
            Volatile.Read(ref _searchScopeGeneration),
            pageCancellation);
        if (Interlocked.CompareExchange(
                ref _activeOpenRequest,
                request,
                null) is not null)
        {
            request.Dispose();
            return new(
                EBookBookmarkSearchOpenStartStatus.AlreadyOpening,
                null);
        }
        if (!IsOpenRequestCurrentCore(request, context))
        {
            EndOpen(request);
            return new(
                EBookBookmarkSearchOpenStartStatus.Canceled,
                null);
        }

        CancelSelectionPreview();
        return new(
            EBookBookmarkSearchOpenStartStatus.Started,
            request);
    }

    public bool IsOpenRequestCurrent(
        EBookBookmarkSearchOpenRequest request,
        EBookBookmarkSearchLibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return IsOpenRequestCurrentCore(request, context);
    }

    public async Task<bool> RevalidateOpenRequestAsync(
        EBookBookmarkSearchOpenRequest request,
        EBookBookmarkSearchLibraryContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsOpenRequestCurrentCore(request, context)
            || !request.CanRevalidate)
        {
            return false;
        }

        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                request.SearchToken);
        long scopeGeneration = request.ScopeGeneration;
        long publishedGeneration =
            Volatile.Read(ref _publishedPageGeneration);
        long searchRequestGeneration =
            Volatile.Read(ref _requestGeneration);
        EBookReaderBookmarkSearchHit? current;
        try
        {
            current = await _search.FindExactAsync(
                request.Hit.AssetId,
                request.Hit.Source.Bookmark.Id,
                linked.Token);
        }
        catch (OperationCanceledException)
            when (linked.IsCancellationRequested)
        {
            request.SetHitRevalidated(false);
            return false;
        }

        if (linked.IsCancellationRequested
            || scopeGeneration
                != Volatile.Read(ref _searchScopeGeneration)
            || publishedGeneration
                != Volatile.Read(ref _publishedPageGeneration)
            || searchRequestGeneration
                != Volatile.Read(ref _requestGeneration)
            || !IsOpenRequestCurrentCore(request, context)
            || !request.CanRevalidate)
        {
            request.SetHitRevalidated(false);
            return false;
        }

        bool same = current is not null
            && SameHit(current, request.Hit.Source);
        request.SetHitRevalidated(same);
        return same;
    }

    public bool TryPrepareTargetSelection(
        EBookBookmarkSearchOpenRequest request,
        EBookBookmarkSearchLibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return IsOpenRequestCurrentCore(request, context)
            && request.TryPrepareTargetSelection();
    }

    public bool TryConfirmTargetSelection(
        EBookBookmarkSearchOpenRequest request,
        EBookBookmarkSearchLibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return context.IsSingleSelectionFor(request.Hit.AssetId)
            && IsOpenRequestCurrentCore(request, context)
            && request.TryConfirmTargetSelection();
    }

    public bool TryBeginReaderOpen(
        EBookBookmarkSearchOpenRequest request,
        EBookBookmarkSearchLibraryContext context,
        out CancellationToken readerToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        readerToken = default;
        return IsOpenRequestCurrentCore(request, context)
            && request.TryBeginReaderOpen(out readerToken);
    }

    public bool TryReportStale(EBookBookmarkSearchOpenRequest request) =>
        TryReportStatus(
            request,
            UiTextKey.EBookBookmarkSearchStale);

    public bool TryReportTargetUnavailable(
        EBookBookmarkSearchOpenRequest request) =>
        TryReportStatus(
            request,
            UiTextKey.EBookBookmarkSearchTargetUnavailable);

    public bool TryReportOpenFailed(
        EBookBookmarkSearchOpenRequest request) =>
        TryReportStatus(
            request,
            UiTextKey.EBookBookmarkSearchFailed);

    public bool TryReportOpened(
        EBookBookmarkSearchOpenRequest request,
        bool bookmarkApplied)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ReferenceEquals(
                Volatile.Read(ref _activeOpenRequest),
                request)
            || request.SearchToken.IsCancellationRequested
            || !request.TryComplete())
        {
            return false;
        }

        StatusText = _strings.Get(
            bookmarkApplied
                ? UiTextKey.EBookBookmarkSearchOpened
                : UiTextKey.EBookBookmarkSearchOpenedBookOnly);
        return true;
    }

    public void EndOpen(EBookBookmarkSearchOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = Interlocked.CompareExchange(
            ref _activeOpenRequest,
            null,
            request);
        request.Dispose();
    }

    public void CancelOpenRequest()
    {
        EBookBookmarkSearchOpenRequest? request =
            Interlocked.Exchange(ref _activeOpenRequest, null);
        request?.Cancel();
    }

    public bool IsPublishedHit(EBookBookmarkSearchHitViewModel hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        return IsExpanded
            && StringComparer.Ordinal.Equals(
                Query.Trim(),
                hit.QuerySnapshot)
            && hit.PublishedGeneration
                == Volatile.Read(ref _publishedPageGeneration)
            && Results.Any(item => ReferenceEquals(item, hit));
    }

    public bool CanPreviewSelection(
        EBookBookmarkSearchHitViewModel hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        return IsExpanded
            && !IsSearching
            && Volatile.Read(ref _activeOpenRequest) is null
            && hit.CanPreviewSelection
            && IsPublishedHit(hit);
    }

    public async Task ToggleSelectionPreviewAsync(
        EBookBookmarkSearchHitViewModel hit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hit);
        if (!CanPreviewSelection(hit))
        {
            CancelSelectionPreview();
            return;
        }

        if (ReferenceEquals(
                Volatile.Read(ref _activeSelectionPreview),
                hit)
            && hit.IsSelectionPreviewExpanded)
        {
            CancelSelectionPreview();
            return;
        }

        CancelSelectionPreview();
        if (cancellationToken.IsCancellationRequested
            || !CanPreviewSelection(hit))
        {
            return;
        }

        long requestGeneration = Interlocked.Increment(
            ref _selectionPreviewGeneration);
        var cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        Volatile.Write(ref _selectionPreviewCancellation, cancellation);
        Volatile.Write(ref _activeSelectionPreview, hit);
        hit.BeginSelectionPreview();
        ClearCommand.NotifyCanExecuteChanged();
        try
        {
            if (!await RevalidateHitAsync(
                    hit,
                    cancellation.Token))
            {
                if (IsSelectionPreviewCurrent(
                        hit,
                        requestGeneration,
                        cancellation))
                {
                    hit.FailSelectionPreview();
                }
                return;
            }

            EBookReaderBookmarkSelectionPreview preview =
                await _selectionPreview.ReadSelectionPreviewAsync(
                    hit.Source,
                    cancellation.Token);
            if (!IsSelectionPreviewCurrent(
                    hit,
                    requestGeneration,
                    cancellation))
            {
                return;
            }

            if (!await RevalidateHitAsync(
                    hit,
                    cancellation.Token))
            {
                if (IsSelectionPreviewCurrent(
                        hit,
                        requestGeneration,
                        cancellation))
                {
                    hit.FailSelectionPreview();
                }
                return;
            }
            if (!IsSelectionPreviewCurrent(
                    hit,
                    requestGeneration,
                    cancellation))
            {
                return;
            }

            hit.CompleteSelectionPreview(preview.Text);
        }
        catch (OperationCanceledException)
            when (cancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (IsSelectionPreviewCurrent(
                    hit,
                    requestGeneration,
                    cancellation))
            {
                hit.FailSelectionPreview();
            }
        }
        finally
        {
            _ = Interlocked.CompareExchange(
                ref _selectionPreviewCancellation,
                null,
                cancellation);
            cancellation.Dispose();
            ClearCommand.NotifyCanExecuteChanged();
        }
    }

    public void CancelSelectionPreview()
    {
        Interlocked.Increment(ref _selectionPreviewGeneration);
        CancellationTokenSource? cancellation =
            Interlocked.Exchange(
                ref _selectionPreviewCancellation,
                null);
        cancellation?.Cancel();
        EBookBookmarkSearchHitViewModel? active =
            Interlocked.Exchange(
                ref _activeSelectionPreview,
                null);
        active?.ClearSelectionPreview();
        ClearCommand.NotifyCanExecuteChanged();
    }

    public async Task<bool> RevalidateHitAsync(
        EBookBookmarkSearchHitViewModel expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!IsPublishedHit(expected))
        {
            return false;
        }

        long requestGeneration = Volatile.Read(ref _requestGeneration);
        long publishedGeneration =
            Volatile.Read(ref _publishedPageGeneration);
        EBookReaderBookmarkSearchHit? current =
            await _search.FindExactAsync(
                expected.AssetId,
                expected.Source.Bookmark.Id,
                cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (requestGeneration
                != Volatile.Read(ref _requestGeneration)
            || publishedGeneration
                != Volatile.Read(ref _publishedPageGeneration)
            || !IsPublishedHit(expected))
        {
            return false;
        }

        return current is not null
            && SameHit(current, expected.Source);
    }

    private bool CanSearch() =>
        IsExpanded
        && !IsSearching
        && Query.Trim().Length is > 0
            and <= EBookReaderLimits.MaximumSearchQueryCharacters;

    private bool CanNextPage() =>
        IsExpanded
        && !IsSearching
        && HasNextPage
        && Results.Count > 0;

    private bool CanPreviousPage() =>
        IsExpanded
        && !IsSearching
        && HasPreviousPage
        && Results.Count > 0;

    private bool CanClear() =>
        IsSearching
        || Volatile.Read(ref _activeSelectionPreview) is not null
        || Query.Length > 0
        || Results.Count > 0
        || StatusText.Length > 0
        || HasPreviousPage
        || HasNextPage;

    private async Task SearchAsync()
    {
        if (!IsExpanded)
        {
            return;
        }

        CancelOpenRequest();
        CancelSelectionPreview();
        string querySnapshot = Query.Trim();
        if (querySnapshot.Length == 0
            || querySnapshot.Length
                > EBookReaderLimits.MaximumSearchQueryCharacters)
        {
            Results = Array.Empty<EBookBookmarkSearchHitViewModel>();
            StatusText = _strings.Get(
                UiTextKey.EBookBookmarkSearchInvalid);
            return;
        }

        long requestGeneration =
            Interlocked.Increment(ref _requestGeneration);
        var cancellation = new CancellationTokenSource();
        CancellationTokenSource? previous =
            Interlocked.Exchange(ref _searchCancellation, cancellation);
        previous?.Cancel();
        InvalidatePublishedPage();
        Results = Array.Empty<EBookBookmarkSearchHitViewModel>();
        ClearPagination();
        IsSearching = true;
        StatusText = _strings.Get(UiTextKey.EBookBookmarkSearchSearching);
        try
        {
            EBookReaderBookmarkSearchPage page =
                await _search.SearchPageAsync(
                    new EBookReaderBookmarkSearchPageRequest(
                        querySnapshot,
                        EBookReaderBookmarkSearchDirection.First),
                    cancellation.Token);
            if (requestGeneration
                    != Volatile.Read(ref _requestGeneration)
                || cancellation.IsCancellationRequested
                || !StringComparer.Ordinal.Equals(
                    Query.Trim(),
                    querySnapshot))
            {
                return;
            }

            if (page.Hits.Count == 0
                && !StringComparer.Ordinal.Equals(
                    Query.Trim(),
                    querySnapshot))
            {
                return;
            }
            Results = CreateHitViewModels(
                page.Hits,
                querySnapshot,
                Interlocked.Increment(
                    ref _publishedPageGeneration));
            HasPreviousPage = page.HasPrevious;
            HasNextPage = page.HasNext;
            PageOrdinal = page.Hits.Count > 0 ? 1 : 0;
            StatusText = page.Hits.Count > 0
                ? FormatMatchStatus(page.Hits.Count, page.HasNext)
                : !page.HasAvailableBookmarks
                    ? _strings.Get(
                        UiTextKey.EBookBookmarkSearchNoBookmarks)
                    : _strings.Get(
                        UiTextKey.EBookBookmarkSearchNoMatch);
        }
        catch (OperationCanceledException)
            when (cancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (requestGeneration
                == Volatile.Read(ref _requestGeneration))
            {
                Results =
                    Array.Empty<EBookBookmarkSearchHitViewModel>();
                InvalidatePublishedPage();
                ClearPagination();
                StatusText = _strings.Get(
                    UiTextKey.EBookBookmarkSearchFailed);
            }
        }
        finally
        {
            _ = Interlocked.CompareExchange(
                ref _searchCancellation,
                null,
                cancellation);
            cancellation.Dispose();
            if (requestGeneration
                == Volatile.Read(ref _requestGeneration))
            {
                IsSearching = false;
            }
        }
    }

    private async Task NextPageAsync()
    {
        if (!CanNextPage())
        {
            return;
        }
        EBookBookmarkSearchHitViewModel last = Results[^1];
        await LoadPageAsync(
            EBookReaderBookmarkSearchDirection.Next,
            EBookReaderBookmarkSearchCursor.FromHit(last.Source),
            pageDelta: 1);
    }

    private async Task PreviousPageAsync()
    {
        if (!CanPreviousPage())
        {
            return;
        }
        EBookBookmarkSearchHitViewModel first = Results[0];
        await LoadPageAsync(
            EBookReaderBookmarkSearchDirection.Previous,
            EBookReaderBookmarkSearchCursor.FromHit(first.Source),
            pageDelta: -1);
    }

    private async Task LoadPageAsync(
        EBookReaderBookmarkSearchDirection direction,
        EBookReaderBookmarkSearchCursor cursor,
        int pageDelta)
    {
        if (!IsExpanded)
        {
            return;
        }

        CancelOpenRequest();
        CancelSelectionPreview();
        string querySnapshot = Query.Trim();
        long requestGeneration =
            Interlocked.Increment(ref _requestGeneration);
        var cancellation = new CancellationTokenSource();
        CancellationTokenSource? previous =
            Interlocked.Exchange(ref _searchCancellation, cancellation);
        previous?.Cancel();
        IsSearching = true;
        StatusText = _strings.Get(
            UiTextKey.EBookBookmarkSearchPageLoading);
        try
        {
            EBookReaderBookmarkSearchPage page =
                await _search.SearchPageAsync(
                    new EBookReaderBookmarkSearchPageRequest(
                        querySnapshot,
                        direction,
                        cursor),
                    cancellation.Token);
            if (requestGeneration
                    != Volatile.Read(ref _requestGeneration)
                || cancellation.IsCancellationRequested
                || !StringComparer.Ordinal.Equals(
                    Query.Trim(),
                    querySnapshot))
            {
                return;
            }
            if (page.Hits.Count == 0)
            {
                StatusText = _strings.Get(
                    UiTextKey.EBookBookmarkSearchStale);
                return;
            }

            Results = CreateHitViewModels(
                page.Hits,
                querySnapshot,
                Interlocked.Increment(
                    ref _publishedPageGeneration));
            HasPreviousPage = page.HasPrevious;
            HasNextPage = page.HasNext;
            PageOrdinal = Math.Max(1, PageOrdinal + pageDelta);
            StatusText = FormatMatchStatus(
                page.Hits.Count,
                page.HasNext);
        }
        catch (OperationCanceledException)
            when (cancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (requestGeneration
                == Volatile.Read(ref _requestGeneration))
            {
                StatusText = _strings.Get(
                    UiTextKey.EBookBookmarkSearchFailed);
            }
        }
        finally
        {
            _ = Interlocked.CompareExchange(
                ref _searchCancellation,
                null,
                cancellation);
            cancellation.Dispose();
            if (requestGeneration
                == Volatile.Read(ref _requestGeneration))
            {
                IsSearching = false;
            }
        }
    }

    private IReadOnlyList<EBookBookmarkSearchHitViewModel>
        CreateHitViewModels(
            IReadOnlyList<EBookReaderBookmarkSearchHit> hits,
            string querySnapshot,
            long generation) =>
        Array.AsReadOnly(
            hits
                .Select(hit => new EBookBookmarkSearchHitViewModel(
                    hit,
                    querySnapshot,
                    generation,
                    _strings))
                .ToArray());

    private void Clear()
    {
        CancelOpenRequest();
        CancelSelectionPreview();
        CancelPendingSearch();
        InvalidatePublishedPage();
        Query = string.Empty;
        Results = Array.Empty<EBookBookmarkSearchHitViewModel>();
        StatusText = string.Empty;
        ClearPagination();
    }

    private string FormatMatchStatus(
        int hitCount,
        bool hasNext)
    {
        string status = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.EBookBookmarkSearchMatchFormat),
            hitCount);
        return hasNext
            ? status + " " + _strings.Get(
                UiTextKey.EBookBookmarkSearchMoreSuffix)
            : status;
    }

    private void ClearPagination()
    {
        HasPreviousPage = false;
        HasNextPage = false;
        PageOrdinal = 0;
    }

    private bool IsOpenRequestCurrentCore(
        EBookBookmarkSearchOpenRequest request,
        EBookBookmarkSearchLibraryContext context) =>
        ReferenceEquals(
            Volatile.Read(ref _activeOpenRequest),
            request)
        && !request.IsFinished
        && IsExpanded
        && request.ScopeGeneration
            == Volatile.Read(ref _searchScopeGeneration)
        && !request.SearchToken.IsCancellationRequested
        && request.CanAcceptContext(context)
        && IsPublishedHit(request.Hit);

    private bool TryReportStatus(
        EBookBookmarkSearchOpenRequest request,
        string key)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ReferenceEquals(
                Volatile.Read(ref _activeOpenRequest),
                request)
            || request.IsFinished
            || request.SearchToken.IsCancellationRequested)
        {
            return false;
        }

        StatusText = _strings.Get(key);
        return true;
    }

    private bool IsSelectionPreviewCurrent(
        EBookBookmarkSearchHitViewModel hit,
        long requestGeneration,
        CancellationTokenSource cancellation) =>
        requestGeneration
            == Volatile.Read(ref _selectionPreviewGeneration)
        && ReferenceEquals(
            Volatile.Read(ref _activeSelectionPreview),
            hit)
        && ReferenceEquals(
            Volatile.Read(ref _selectionPreviewCancellation),
            cancellation)
        && !cancellation.IsCancellationRequested
        && IsPublishedHit(hit);

    private void InvalidatePublishedPage() =>
        Interlocked.Increment(ref _publishedPageGeneration);

    private static bool SameHit(
        EBookReaderBookmarkSearchHit left,
        EBookReaderBookmarkSearchHit right) =>
        left.AssetId == right.AssetId
        && left.Format == right.Format
        && left.SourceLength == right.SourceLength
        && StringComparer.OrdinalIgnoreCase.Equals(
            left.SourceSha256,
            right.SourceSha256)
        && left.Bookmark.Id == right.Bookmark.Id
        && left.Bookmark.PositionIndex0
            == right.Bookmark.PositionIndex0
        && left.Bookmark.PositionCount
            == right.Bookmark.PositionCount
        && StringComparer.Ordinal.Equals(
            left.Bookmark.Label,
            right.Bookmark.Label)
        && SelectionEquals(
            left.Bookmark.Selection,
            right.Bookmark.Selection);

    private static bool SelectionEquals(
        EBookReaderBookmarkSelection? left,
        EBookReaderBookmarkSelection? right) =>
        left is null
            ? right is null
            : right is not null
                && left.Start0 == right.Start0
                && left.Length == right.Length
                && StringComparer.Ordinal.Equals(
                    left.Digest,
                    right.Digest);
}

public sealed class EBookBookmarkSearchHitViewModel : ObservableObject
{
    private readonly IUiStringProvider _strings;
    private bool _isSelectionPreviewExpanded;
    private bool _isSelectionPreviewLoading;
    private string _selectionPreviewText = string.Empty;
    private string _selectionPreviewStatusText = string.Empty;

    public EBookBookmarkSearchHitViewModel(
        EBookReaderBookmarkSearchHit source,
        string querySnapshot,
        long publishedGeneration,
        IUiStringProvider strings)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        QuerySnapshot = querySnapshot
            ?? throw new ArgumentNullException(nameof(querySnapshot));
        PublishedGeneration = publishedGeneration;
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
    }

    public EBookReaderBookmarkSearchHit Source { get; }

    public string QuerySnapshot { get; }

    public long PublishedGeneration { get; }

    public Guid AssetId => Source.AssetId;

    public string BookTitle => Source.BookTitle;

    public string BookmarkLabel => Source.Bookmark.Label;

    public string PositionText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(
            Source.Format == EBookFormat.Epub
                ? UiTextKey.EBookBookmarkSearchEpubPositionFormat
                : UiTextKey.EBookBookmarkSearchPdfPositionFormat),
        Source.Bookmark.PositionIndex0 + 1,
        Source.Bookmark.PositionCount);

    public string MatchText
    {
        get
        {
            UiTextKeyMatch match = Source switch
            {
                { BookTitleMatch: true, BookmarkLabelMatch: true } =>
                    UiTextKeyMatch.Both,
                { BookTitleMatch: true } => UiTextKeyMatch.BookTitle,
                _ => UiTextKeyMatch.BookmarkLabel
            };
            return _strings.Get(match switch
            {
                UiTextKeyMatch.Both =>
                    UiTextKey.EBookBookmarkSearchBothMatch,
                UiTextKeyMatch.BookTitle =>
                    UiTextKey.EBookBookmarkSearchBookTitleMatch,
                _ => UiTextKey.EBookBookmarkSearchLabelMatch
            });
        }
    }

    public string DetailsText => $"{PositionText} · {MatchText}";

    public string OpenText => _strings.Get(
        UiTextKey.EBookBookmarkSearchOpen);

    public string AccessibleName => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.EBookBookmarkSearchHitAccessibleFormat),
        BookTitle,
        BookmarkLabel,
        DetailsText);

    public string OpenAccessibleName => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(
            UiTextKey.EBookBookmarkSearchOpenAutomationNameFormat),
        BookTitle,
        BookmarkLabel);

    public bool CanPreviewSelection =>
        Source.Format == EBookFormat.Epub
        && Source.Bookmark.PositionCount > 0
        && Source.Bookmark.PositionIndex0 >= 0
        && Source.Bookmark.PositionIndex0
            < Source.Bookmark.PositionCount
        && EBookReaderBookmarkSelectionRules.IsValidStored(
            Source.Bookmark.Selection);

    public Visibility SelectionPreviewButtonVisibility =>
        CanPreviewSelection
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool IsSelectionPreviewExpanded
    {
        get => _isSelectionPreviewExpanded;
        private set => SetProperty(
            ref _isSelectionPreviewExpanded,
            value);
    }

    public bool IsSelectionPreviewLoading
    {
        get => _isSelectionPreviewLoading;
        private set => SetProperty(
            ref _isSelectionPreviewLoading,
            value);
    }

    public string SelectionPreviewText
    {
        get => _selectionPreviewText;
        private set => SetProperty(
            ref _selectionPreviewText,
            value);
    }

    public string SelectionPreviewStatusText
    {
        get => _selectionPreviewStatusText;
        private set => SetProperty(
            ref _selectionPreviewStatusText,
            value);
    }

    public string SelectionPreviewButtonText => _strings.Get(
        IsSelectionPreviewExpanded
            ? UiTextKey.EBookBookmarkSearchHidePreview
            : UiTextKey.EBookBookmarkSearchPreview);

    public string SelectionPreviewButtonAccessibleName => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(
            IsSelectionPreviewExpanded
                ? UiTextKey
                    .EBookBookmarkSearchHidePreviewAccessibleFormat
                : UiTextKey
                    .EBookBookmarkSearchPreviewAccessibleFormat),
        BookTitle,
        BookmarkLabel);

    public Visibility SelectionPreviewVisibility =>
        IsSelectionPreviewExpanded
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SelectionPreviewLoadingVisibility =>
        IsSelectionPreviewExpanded && IsSelectionPreviewLoading
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SelectionPreviewTextVisibility =>
        IsSelectionPreviewExpanded && SelectionPreviewText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SelectionPreviewStatusVisibility =>
        IsSelectionPreviewExpanded
            && SelectionPreviewStatusText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string SelectionPreviewTextAccessibleName =>
        SelectionPreviewText.Length == 0
            ? string.Empty
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey
                        .EBookBookmarkSearchPreviewTextAccessibleFormat),
                SelectionPreviewText);

    public void BeginSelectionPreview()
    {
        IsSelectionPreviewExpanded = true;
        IsSelectionPreviewLoading = true;
        SelectionPreviewText = string.Empty;
        SelectionPreviewStatusText = _strings.Get(
            UiTextKey.EBookBookmarkSearchPreviewLoading);
        NotifySelectionPreviewPresentationChanged();
    }

    public void CompleteSelectionPreview(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        IsSelectionPreviewExpanded = true;
        IsSelectionPreviewLoading = false;
        SelectionPreviewText = text;
        SelectionPreviewStatusText = string.Empty;
        NotifySelectionPreviewPresentationChanged();
    }

    public void FailSelectionPreview()
    {
        IsSelectionPreviewExpanded = true;
        IsSelectionPreviewLoading = false;
        SelectionPreviewText = string.Empty;
        SelectionPreviewStatusText = _strings.Get(
            UiTextKey.EBookBookmarkSearchPreviewUnavailable);
        NotifySelectionPreviewPresentationChanged();
    }

    public void ClearSelectionPreview()
    {
        IsSelectionPreviewExpanded = false;
        IsSelectionPreviewLoading = false;
        SelectionPreviewText = string.Empty;
        SelectionPreviewStatusText = string.Empty;
        NotifySelectionPreviewPresentationChanged();
    }

    private void NotifySelectionPreviewPresentationChanged()
    {
        OnPropertyChanged(nameof(SelectionPreviewButtonText));
        OnPropertyChanged(nameof(SelectionPreviewButtonAccessibleName));
        OnPropertyChanged(nameof(SelectionPreviewVisibility));
        OnPropertyChanged(
            nameof(SelectionPreviewLoadingVisibility));
        OnPropertyChanged(
            nameof(SelectionPreviewTextVisibility));
        OnPropertyChanged(
            nameof(SelectionPreviewStatusVisibility));
        OnPropertyChanged(
            nameof(SelectionPreviewTextAccessibleName));
    }

    private enum UiTextKeyMatch
    {
        BookTitle,
        BookmarkLabel,
        Both
    }
}
