using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Pages;

public enum ComicThumbnailLoadOutcome
{
    Cached,
    Loaded,
    Deferred,
    Unavailable,
    Cancelled,
    Failed
}

public enum ComicReaderSessionMode
{
    Preview,
    Reading,
    Editor
}

public enum ComicReadingDirection
{
    LeftToRight,
    RightToLeft
}

internal enum ComicPreviewResetOutcome
{
    Released,
    NoOwner,
    Superseded,
    Failed
}

internal enum ReadingPageNumberParseResult
{
    Valid,
    InvalidFormat,
    OutOfRange
}

internal enum ComicReadingPageLayout
{
    Single,
    Double,
    Continuous
}

public sealed partial class ComicPageItemViewModel(
    Guid pageId,
    int displayNumber,
    int sizeOfSet,
    int sourceOrder,
    string entryName,
    IUiStringProvider strings) : ObservableObject
{
    private readonly IUiStringProvider _strings = strings;

    [ObservableProperty]
    public partial int DisplayNumber { get; private set; } = displayNumber;

    [ObservableProperty]
    public partial int SizeOfSet { get; private set; } = sizeOfSet;

    [ObservableProperty]
    public partial bool IsSelected { get; private set; }

    [ObservableProperty]
    public partial ImageSource? Thumbnail { get; private set; }

    [ObservableProperty]
    public partial bool IsThumbnailLoading { get; private set; }

    [ObservableProperty]
    public partial bool ThumbnailUnavailable { get; private set; }

    [ObservableProperty]
    public partial ImageSource? ReadingImage { get; private set; }

    [ObservableProperty]
    public partial bool ReadingImageUnavailable { get; private set; }

    public Guid PageId { get; } = pageId;
    public int SourceOrder { get; } = sourceOrder;
    public string EntryName { get; } = entryName;
    public string Label => $"#{DisplayNumber} · {EntryName}";
    public string IdentityText => $"PageId {PageId:D} · source {SourceOrder + 1}";
    public string AccessibleName => IsSelected
        ? string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ComicReaderPageAccessibleNameFormat),
            Label,
            _strings.Get(UiTextKey.ComicReaderPageSelectedSuffix))
        : Label;
    public string SelectionText => IsSelected
        ? _strings.Get(UiTextKey.ComicReaderPageSelectedSuffix)
        : string.Empty;
    public string ThumbnailStateText => ThumbnailUnavailable
        ? _strings.Get(UiTextKey.ComicReaderThumbnailUnavailable)
        : string.Empty;
    public string ReadingStateText => ReadingImageUnavailable
        ? _strings.Get(UiTextKey.ComicReaderPageImageUnavailable)
        : _strings.Get(UiTextKey.ComicReaderLoading);
    public Visibility ReadingImageVisibility => ReadingImage is null
        ? Visibility.Collapsed
        : Visibility.Visible;
    public Visibility ReadingPlaceholderVisibility => ReadingImage is null
        ? Visibility.Visible
        : Visibility.Collapsed;
    public string AutomationId => $"ComicPage_{PageId:N}";

    public void UpdatePosition(int number, int count)
    {
        if (DisplayNumber == number && SizeOfSet == count)
        {
            return;
        }

        DisplayNumber = number;
        SizeOfSet = count;
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(AccessibleName));
    }

    public void SetSelected(bool selected)
    {
        if (IsSelected == selected)
        {
            return;
        }

        IsSelected = selected;
        OnPropertyChanged(nameof(AccessibleName));
        OnPropertyChanged(nameof(SelectionText));
    }

    public void SetThumbnailLoading(bool loading)
    {
        IsThumbnailLoading = loading;
    }

    public void SetThumbnail(ImageSource thumbnail)
    {
        Thumbnail = thumbnail;
        ThumbnailUnavailable = false;
    }

    public void ClearThumbnail()
    {
        Thumbnail = null;
        ThumbnailUnavailable = false;
    }

    public void MarkThumbnailUnavailable()
    {
        ThumbnailUnavailable = true;
    }

    public void SetReadingImage(ImageSource image)
    {
        ReadingImageUnavailable = false;
        ReadingImage = image;
    }

    public void MarkReadingImageUnavailable()
    {
        ReadingImage = null;
        ReadingImageUnavailable = true;
    }

    public void ClearReadingImage()
    {
        ReadingImage = null;
        ReadingImageUnavailable = false;
    }

    partial void OnThumbnailUnavailableChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ThumbnailStateText));
    }

    partial void OnReadingImageChanged(ImageSource? value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReadingImageVisibility));
        OnPropertyChanged(nameof(ReadingPlaceholderVisibility));
    }

    partial void OnReadingImageUnavailableChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReadingStateText));
    }
}

public sealed class ComicBookmarkItemViewModel(
    ComicBookmark bookmark,
    int? pageNumber,
    int pageCount,
    IUiStringProvider strings,
    bool showReadingPageOffset)
{
    public ComicBookmark Bookmark { get; } = bookmark;
    public string Label => string.IsNullOrWhiteSpace(Bookmark.Label)
        ? Bookmark.PageId.ToString("D")
        : Bookmark.Label;
    public int? PageNumber { get; } = pageNumber;
    public string PagePositionText { get; } = pageNumber is int number
        ? string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.ComicReaderBookmarkPagePositionFormat),
            number,
            pageCount)
        : strings.Get(UiTextKey.ComicReaderBookmarkPagePositionUnknown);
    public bool HasValidPageOffset { get; } =
        IsValidPageOffset(bookmark.PageOffset);
    public string PageOffsetText { get; } =
        FormatPageOffset(bookmark.PageOffset, strings);
    public Visibility ReadingPageOffsetVisibility { get; } =
        showReadingPageOffset
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string AccessibleName { get; } = string.Format(
        CultureInfo.CurrentCulture,
        strings.Get(
            showReadingPageOffset
                ? UiTextKey.ComicReaderBookmarkAccessibleNameFormat
                : UiTextKey
                    .ComicReaderBookmarkAccessibleNameWithoutPageOffsetFormat),
        string.IsNullOrWhiteSpace(bookmark.Label)
            ? bookmark.PageId.ToString("D")
            : bookmark.Label,
        pageNumber is int number
            ? string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(
                    UiTextKey.ComicReaderBookmarkPagePositionFormat),
                number,
                pageCount)
            : strings.Get(
                UiTextKey.ComicReaderBookmarkPagePositionUnknown),
        showReadingPageOffset
            ? FormatPageOffset(bookmark.PageOffset, strings)
            : null);
    public string AutomationId => $"ComicBookmark_{Bookmark.Id:N}";

    internal static bool IsValidPageOffset(double value) =>
        double.IsFinite(value) && value is >= 0 and <= 1;

    private static string FormatPageOffset(
        double pageOffset,
        IUiStringProvider strings)
    {
        if (!IsValidPageOffset(pageOffset))
        {
            return strings.Get(
                UiTextKey.ComicReaderBookmarkPageOffsetUnknown);
        }
        if (pageOffset == 0)
        {
            return strings.Get(
                UiTextKey.ComicReaderBookmarkPageOffsetTop);
        }

        double percentage = Math.Clamp(
            Math.Ceiling(pageOffset * 1000d) / 10d,
            0.1d,
            100d);
        return string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(
                UiTextKey.ComicReaderBookmarkPageOffsetApproxFormat),
            percentage.ToString("0.#", CultureInfo.CurrentCulture));
    }
}

public sealed record ComicReaderBookmarkDeletePrompt(
    Guid RequestId,
    string VolumeDisplayName,
    string BookmarkLabel,
    int PageNumber,
    int PageCount);

public sealed record ComicMappingPageReference(
    string RelativePath,
    int SourceOrder,
    int? ReadingPageNumber)
{
    public static IReadOnlyDictionary<Guid, ComicMappingPageReference>
        BuildDictionary(
            ComicSourceManifest? manifest,
            IReadOnlyList<Guid> displayPageIds)
    {
        if (manifest is null)
            return new Dictionary<Guid, ComicMappingPageReference>();

        Dictionary<Guid, int> readingNumbers = displayPageIds
            .Select((id, index) => (id, Number: index + 1))
            .GroupBy(item => item.id)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => group.Single().Number);
        return manifest.Pages
            .GroupBy(page => page.PageId)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .ToDictionary(
                page => page.PageId,
                page => new ComicMappingPageReference(
                    page.RelativePath,
                    page.SourceOrder + 1,
                    readingNumbers.TryGetValue(
                        page.PageId,
                        out int readingNumber)
                            ? readingNumber
                            : null));
    }
}

public sealed class ComicMappingCandidateViewModel(
    ComicMappingCandidate candidate,
    ComicMappingPageReference? page,
    IUiStringProvider strings)
{
    public ComicMappingCandidate Candidate { get; } = candidate;
    public string Label => page is null
        ? string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(
                UiTextKey.ComicReaderMappingCandidateUnknownFormat),
            Candidate.MatchKind,
            Candidate.Confidence,
            Candidate.CurrentPageId.ToString("D"))
        : string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.ComicReaderMappingCandidateFormat),
            page.RelativePath,
            page.SourceOrder,
            page.ReadingPageNumber?.ToString(
                CultureInfo.CurrentCulture) ?? "?",
            Candidate.MatchKind,
            Candidate.Confidence,
            Candidate.CurrentPageId.ToString("D"));
}

public sealed partial class ComicMappingReviewItemViewModel(
    ComicPageMappingFact fact,
    ComicMappingPageReference? previousPage,
    IReadOnlyDictionary<Guid, ComicMappingPageReference> currentPages,
    IUiStringProvider strings) : ObservableObject
{
    private readonly HashSet<Guid> _candidatePageIds =
        fact.Candidates
            .Select(candidate => candidate.CurrentPageId)
            .ToHashSet();
    private int _candidateCount = fact.CandidateCount;
    private bool _candidateEnumerationComplete =
        fact.Candidates.Count >= fact.CandidateCount;
    private bool _applyingStoredSelection;
    private bool _userChangedAcceptance;
    private bool _userSelectedCandidate;

    public ComicPageMappingFact Fact { get; } = fact;

    public ObservableCollection<ComicMappingCandidateViewModel> Candidates
    {
        get;
    } = new(fact.Candidates.Select(candidate =>
        new ComicMappingCandidateViewModel(
            candidate,
            currentPages.GetValueOrDefault(
                candidate.CurrentPageId),
            strings)));

    public string PreviousPageText => previousPage is null
        ? string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(
                UiTextKey.ComicReaderMappingPreviousPageUnknownFormat),
            Fact.PreviousPageId.ToString("D"))
        : string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.ComicReaderMappingPreviousPageFormat),
            previousPage.RelativePath,
            previousPage.SourceOrder,
            previousPage.ReadingPageNumber?.ToString(
                CultureInfo.CurrentCulture) ?? "?");
    public string PreviousPageIdText => string.Format(
        CultureInfo.CurrentCulture,
        strings.Get(UiTextKey.ComicReaderMappingPreviousPageIdFormat),
        Fact.PreviousPageId.ToString("D"));
    public string AcceptLabel { get; } =
        strings.Get(UiTextKey.ComicReaderAcceptMapping);

    public string ReviewStateText => CanLoadMoreCandidates
        ? $"{Fact.ReviewState} · {Candidates.Count}/{_candidateCount}"
        : $"{Fact.ReviewState} · {_candidateCount}";

    public bool CanLoadMoreCandidates =>
        !_candidateEnumerationComplete
        && Candidates.Count < _candidateCount;

    [ObservableProperty]
    public partial bool IsAccepted { get; set; }

    [ObservableProperty]
    public partial ComicMappingCandidateViewModel? SelectedCandidate
    {
        get;
        set;
    }

    public Guid? SelectedPageId =>
        SelectedCandidate?.Candidate.CurrentPageId
        ?? (_userSelectedCandidate ? null : Fact.SelectedCurrentPageId);

    public void RestoreStoredSelection()
    {
        if (Fact.SelectedCurrentPageId is not Guid selected)
        {
            return;
        }

        ComicMappingCandidateViewModel? stored =
            Candidates.FirstOrDefault(
                candidate =>
                    candidate.Candidate.CurrentPageId == selected);
        _applyingStoredSelection = true;
        try
        {
            if (stored is not null)
            {
                SelectedCandidate = stored;
            }

            IsAccepted = true;
        }
        finally
        {
            _applyingStoredSelection = false;
        }
    }

    public void MergeCandidatePage(ComicCandidatePage page)
    {
        _candidateCount = Math.Max(_candidateCount, page.TotalCount);
        foreach (ComicMappingCandidate candidate in page.Candidates)
        {
            if (_candidatePageIds.Add(candidate.CurrentPageId))
            {
                Candidates.Add(
                    new ComicMappingCandidateViewModel(
                        candidate,
                        currentPages.GetValueOrDefault(
                            candidate.CurrentPageId),
                        strings));
            }
        }

        _candidateEnumerationComplete =
            page.Candidates.Count == 0
            || Candidates.Count >= _candidateCount;
        if (SelectedCandidate is null
            && !_userSelectedCandidate
            && !_userChangedAcceptance)
        {
            RestoreStoredSelection();
        }

        OnPropertyChanged(nameof(ReviewStateText));
        OnPropertyChanged(nameof(CanLoadMoreCandidates));
    }

    partial void OnSelectedCandidateChanged(
        ComicMappingCandidateViewModel? value)
    {
        _ = value;
        if (!_applyingStoredSelection)
        {
            _userSelectedCandidate = true;
        }

        OnPropertyChanged(nameof(SelectedPageId));
        if (value is not null)
        {
            IsAccepted = true;
        }
    }

    partial void OnIsAcceptedChanged(bool value)
    {
        _ = value;
        if (!_applyingStoredSelection)
        {
            _userChangedAcceptance = true;
        }
    }
}

public sealed partial class ComicReaderViewModel
    : ObservableObject, IComicReaderShutdown
{
    private const int MappingCandidatePageSize = 64;
    private const int MaximumQueuedThumbnailRequests = 16;
    private const int MaximumCachedThumbnails = 32;
    private const int ThumbnailDecodeMaxDimension = 128;
    private const int ContinuousReadingPrefetchRadius = 1;

    private readonly IComicReadingServiceFactory? _factory;
    private readonly IUiStringProvider _strings;
    private readonly IUiWriteGate? _uiWrites;
    private readonly IComicReaderWriteAdmission? _writeAdmission;
    private readonly ComicReaderSessionMode _sessionMode;
    private readonly Func<
        ComicPageContent,
        CancellationToken,
        Task<ImageSource?>> _decodePage;
    private readonly Func<
        ComicPageContent,
        CancellationToken,
        Task<ImageSource?>> _decodeThumbnail;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly SemaphoreSlim _thumbnailGate = new(1, 1);
    private readonly SemaphoreSlim _companionPageGate = new(1, 1);
    private readonly SemaphoreSlim _continuousPageGate = new(1, 1);
    private readonly HashSet<ComicPageItemViewModel> _pendingThumbnails = [];
    private readonly HashSet<Task> _activeThumbnailLoads = [];
    private readonly HashSet<Task> _activeCompanionPageLoads = [];
    private readonly object _companionPageLoadSync = new();
    private readonly HashSet<Task> _activeContinuousPageLoads = [];
    private readonly object _continuousPageLoadSync = new();
    private readonly HashSet<Task> _activeReadingPresentationWrites = [];
    private readonly object _readingPresentationSync = new();
    private readonly object _readingBookmarkDeleteSync = new();
    private readonly LinkedList<ComicPageItemViewModel> _thumbnailCache = [];
    private CancellationTokenSource _thumbnailLifetime = new();
    private readonly CancellationTokenSource _readingPresentationLifetime =
        new();
    private ComicReadingService? _reading;
    private ComicReadSession? _session;
    private ComicReadSession? _pageRowsSession;
    private ComicReadSession? _unpublishedCleanupFailureSession;
    private ComicPageContent? _thumbnailCleanupFailureContent;
    private Exception? _thumbnailCleanupFailureException;
    private ComicPageContent? _companionCleanupFailureContent;
    private Exception? _companionCleanupFailureException;
    private bool _sessionCleanupFailed;
    private bool _thumbnailClosing;
    private long _loadVersion;
    private long _verifiedEditorTargetVersion;
    private long _selectionVersion;
    private int _currentPageIndex = -1;
    private string _currentPageLabel = string.Empty;
    private string _currentPageIdentity = string.Empty;
    private string _pageProgressText = string.Empty;
    private string _orderText = string.Empty;
    private string _reconciliationSummary = string.Empty;
    private ReadingPresentationRequest? _pendingReadingPresentation;
    private ReadingPresentationRequest? _presentedReadingPage;
    private ComicVolumeState? _lastCommittedReadingVolume;
    private bool _readingWindowActivated;
    private bool _readingPresentationClosing;
    private bool _readingPresentationCommitScheduled;
    private bool _closeReadingSessionAfterPresentation;
    private long _currentReadingPresentationGeneration;
    private long _readingBookmarkSelectionVersion;
    private long _readingBookmarkProjectionVersion;
    private ReadingBookmarkDeleteIntent? _readingBookmarkDeleteIntent;
    private ComicBookmarkItemViewModel? _selectedBookmark;
    private bool _updatingBookmarkProjection;
    private bool _settingBookmarkRenameLabel;
    private bool _renameBookmarkDraftWasUserEdited;
    private long _renameBookmarkEditRevision;
    private string _renameBookmarkDraftBaseline = string.Empty;
    private IReadOnlyList<ComicBookmarkItemViewModel>
        _readingBookmarkPresentationOrder =
        Array.Empty<ComicBookmarkItemViewModel>();
    private bool _isRightToLeftReading;
    private ComicReadingPageLayout _readingPageLayout =
        ComicReadingPageLayout.Single;
    private long _companionPageGeneration;
    private CancellationTokenSource? _companionPageLifetime;
    private Guid? _companionPageId;
    private long _continuousPageGeneration;
    private CancellationTokenSource? _continuousPageLifetime;
    private long _continuousScrollRequestVersion;
    private readonly HashSet<int> _continuousWindowIndices = [];
    private Guid? _continuousNavigationTargetPageId;
    private ComicReadSession? _continuousNavigationTargetSession;
    private long _continuousNavigationTargetLoadVersion;
    private double _continuousNavigationTargetPageOffset;
    private ContinuousBookmarkViewportObservation?
        _continuousBookmarkViewportObservation;
    internal Guid? ContinuousNavigationTargetPageId =>
        _continuousNavigationTargetPageId;
    internal double ContinuousNavigationTargetPageOffset =>
        _continuousNavigationTargetPageOffset;

    public ComicReaderViewModel(
        IUiStringProvider strings,
        IComicReadingServiceFactory? factory = null,
        IUiWriteGate? uiWrites = null,
        Func<
            ComicPageContent,
            CancellationToken,
            Task<ImageSource?>>? decodePage = null,
        Func<
            ComicPageContent,
            CancellationToken,
            Task<ImageSource?>>? decodeThumbnail = null,
        IComicReaderWriteAdmission? writeAdmission = null,
        bool isEditorSession = false,
        ComicReaderSessionMode sessionMode = ComicReaderSessionMode.Preview)
    {
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        if (!Enum.IsDefined(sessionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(sessionMode));
        }

        _factory = factory;
        _uiWrites = uiWrites;
        _writeAdmission = writeAdmission;
        _sessionMode = isEditorSession
            ? ComicReaderSessionMode.Editor
            : sessionMode;
        _decodePage = decodePage ?? DecodeAsync;
        _decodeThumbnail = decodeThumbnail ?? DecodeThumbnailAsync;

        PreviousPageLabel = strings.Get(UiTextKey.ComicReaderPreviousPage);
        NextPageLabel = strings.Get(UiTextKey.ComicReaderNextPage);
        GoToPageLabel = strings.Get(UiTextKey.ComicReaderGoToPage);
        ZoomLabel = strings.Get(UiTextKey.ComicReaderZoom);
        ExpandReaderLabel = strings.Get(UiTextKey.ComicReaderExpand);
        ExpandedHeading = strings.Get(UiTextKey.ComicReaderExpandedHeading);
        CloseExpandedLabel =
            strings.Get(UiTextKey.ComicReaderCloseExpanded);
        NaturalOrderLabel = strings.Get(UiTextKey.ComicReaderResetNatural);
        SourceOrderLabel = strings.Get(UiTextKey.ComicReaderResetSource);
        UndoLabel = strings.Get(UiTextKey.ComicReaderUndo);
        RedoLabel = strings.Get(UiTextKey.ComicReaderRedo);
        MovePageUpLabel = strings.Get(UiTextKey.ComicReaderMovePageUp);
        MovePageDownLabel = strings.Get(UiTextKey.ComicReaderMovePageDown);
        MoveBeforeLabel = strings.Get(UiTextKey.ComicReaderMoveBefore);
        MoveAfterLabel = strings.Get(UiTextKey.ComicReaderMoveAfter);
        MoveTargetPlaceholder =
            strings.Get(UiTextKey.ComicReaderMoveTargetPlaceholder);
        ReverseSelectionLabel =
            strings.Get(UiTextKey.ComicReaderReverseSelection);
        SortNameAscendingLabel =
            strings.Get(UiTextKey.ComicReaderSortNameAscending);
        SortNameDescendingLabel =
            strings.Get(UiTextKey.ComicReaderSortNameDescending);
        SortTimeAscendingLabel =
            strings.Get(UiTextKey.ComicReaderSortTimeAscending);
        SortTimeDescendingLabel =
            strings.Get(UiTextKey.ComicReaderSortTimeDescending);
        TimeSortExplanation =
            strings.Get(UiTextKey.ComicReaderTimeSortUnavailable);
        DragDropHint = strings.Get(UiTextKey.ComicReaderDragDropHint);
        SaveBookmarkLabel = strings.Get(UiTextKey.ComicReaderSaveBookmark);
        RenameBookmarkActionLabel =
            strings.Get(UiTextKey.ComicReaderRenameBookmark);
        RenameBookmarkPlaceholder =
            strings.Get(UiTextKey.ComicReaderRenameBookmarkLabelPlaceholder);
        DeleteBookmarkLabel =
            strings.Get(UiTextKey.ComicReaderDeleteBookmark);
        GoToBookmarkLabel = strings.Get(UiTextKey.ComicReaderGoToBookmark);
        PreviousBookmarkLabel =
            strings.Get(UiTextKey.ComicReaderPreviousBookmark);
        NextBookmarkLabel =
            strings.Get(UiTextKey.ComicReaderNextBookmark);
        BookmarkNavigationHelp =
            strings.Get(UiTextKey.ComicReaderBookmarkNavigationHelp);
        BookmarkLabelPlaceholder =
            strings.Get(UiTextKey.ComicReaderBookmarkLabelPlaceholder);
        PagesHeading = strings.Get(UiTextKey.ComicReaderPagesHeading);
        BookmarksHeading =
            strings.Get(UiTextKey.ComicReaderBookmarksHeading);
        ReconciliationHeading =
            strings.Get(UiTextKey.ComicReaderReconciliationHeading);
        UseNaturalReconciliationLabel =
            strings.Get(UiTextKey.ComicReaderUseNaturalOrder);
        UseSourceReconciliationLabel =
            strings.Get(UiTextKey.ComicReaderUseSourceOrder);
        MapPreviousReconciliationLabel =
            strings.Get(UiTextKey.ComicReaderMapPreviousOrder);
        RejectReconciliationLabel =
            strings.Get(UiTextKey.ComicReaderRejectReconciliation);
        TransferProgressLabel =
            strings.Get(UiTextKey.ComicReaderTransferProgress);
        TransferBookmarksLabel =
            strings.Get(UiTextKey.ComicReaderTransferBookmarks);
        ConfirmWeakMappingsLabel =
            strings.Get(UiTextKey.ComicReaderConfirmWeakMappings);
        LoadMoreMappingsLabel =
            strings.Get(UiTextKey.ComicReaderLoadMoreMappings);
        LoadingMessage = strings.Get(UiTextKey.ComicReaderLoading);
        StartReadingLabel =
            strings.Get(UiTextKey.ComicReaderStartReading);
        ContinueReadingLabel =
            strings.Get(UiTextKey.ComicReaderContinueReading);
        NoSavedReadingPositionLabel =
            strings.Get(UiTextKey.ComicReaderNoSavedPosition);
        ReadingDirectionLabel =
            strings.Get(UiTextKey.ComicReaderReadingDirection);
        ReadingDirectionLeftToRightLabel =
            strings.Get(UiTextKey.ComicReaderReadingDirectionLeftToRightLabel);
        ReadingDirectionRightToLeftLabel =
            strings.Get(UiTextKey.ComicReaderReadingDirectionRightToLeftLabel);
        ReadingPageLayoutLabel =
            strings.Get(UiTextKey.ComicReaderReadingPageLayout);
        SinglePageLayoutLabel =
            strings.Get(UiTextKey.ComicReaderReadingPageLayoutSingleLabel);
        DoublePageLayoutLabel =
            strings.Get(UiTextKey.ComicReaderReadingPageLayoutDoubleLabel);
        ContinuousPageLayoutLabel =
            strings.Get(
                UiTextKey.ComicReaderReadingPageLayoutContinuousLabel);
        PageRangeStartLabel =
            strings.Get(UiTextKey.ComicReaderPageRangeStart);
        PageRangeEndLabel =
            strings.Get(UiTextKey.ComicReaderPageRangeEnd);
        PageRangeApplyLabel =
            strings.Get(UiTextKey.ComicReaderPageRangeApply);

        PreviousPageCommand = new AsyncRelayCommand(
            PreviousPageAsync,
            CanNavigatePrevious);
        NextPageCommand = new AsyncRelayCommand(
            NextPageAsync,
            CanNavigateNext);
        GoToSelectedPageCommand = new AsyncRelayCommand(
            GoToSelectedPageAsync,
            CanGoToSelectedPage);
        GoToReadingPageCommand = new AsyncRelayCommand(
            GoToReadingPageAsync,
            CanGoToReadingPage);
        SetNaturalOrderCommand = new AsyncRelayCommand(
            SetNaturalOrderAsync,
            CanMutateOrder);
        SetSourceOrderCommand = new AsyncRelayCommand(
            SetSourceOrderAsync,
            CanMutateOrder);
        UndoCommand = new AsyncRelayCommand(UndoAsync, CanUndo);
        RedoCommand = new AsyncRelayCommand(RedoAsync, CanRedo);
        MovePageUpCommand = new AsyncRelayCommand(
            MovePageUpAsync,
            CanMovePageUp);
        MovePageDownCommand = new AsyncRelayCommand(
            MovePageDownAsync,
            CanMovePageDown);
        MoveBeforePageCommand = new AsyncRelayCommand(
            MoveBeforePageAsync,
            CanMoveToTarget);
        MoveAfterPageCommand = new AsyncRelayCommand(
            MoveAfterPageAsync,
            CanMoveToTarget);
        ReverseSelectedPagesCommand = new AsyncRelayCommand(
            ReverseSelectedPagesAsync,
            CanReverseSelectedPages);
        SortByNameAscendingCommand = new AsyncRelayCommand(
            SortByNameAscendingAsync,
            CanMutateOrder);
        SortByNameDescendingCommand = new AsyncRelayCommand(
            SortByNameDescendingAsync,
            CanMutateOrder);
        SortByTimeAscendingCommand = new AsyncRelayCommand(
            SortByTimeAscendingAsync,
            CanExecuteTimeSort);
        SortByTimeDescendingCommand = new AsyncRelayCommand(
            SortByTimeDescendingAsync,
            CanExecuteTimeSort);
        SaveBookmarkCommand = new AsyncRelayCommand(
            SaveBookmarkAsync,
            CanUseCurrentPage);
        RenameBookmarkCommand = new AsyncRelayCommand(
            RenameBookmarkAsync,
            CanRenameBookmark);
        DeleteBookmarkCommand = new AsyncRelayCommand(
            DeleteBookmarkAsync,
            CanDeleteBookmark);
        GoToBookmarkCommand = new AsyncRelayCommand(
            GoToBookmarkAsync,
            CanOpenBookmark);
        PreviousBookmarkCommand = new AsyncRelayCommand(
            GoToPreviousBookmarkAsync,
            CanGoToPreviousBookmark);
        NextBookmarkCommand = new AsyncRelayCommand(
            GoToNextBookmarkAsync,
            CanGoToNextBookmark);
        ClearBookmarkFilterCommand = new RelayCommand(
            ClearBookmarkFilter,
            () => !string.IsNullOrEmpty(BookmarkFilterText));
        UseNaturalReconciliationCommand = new AsyncRelayCommand(
            UseNaturalReconciliationAsync,
            CanResolveReconciliation);
        UseSourceReconciliationCommand = new AsyncRelayCommand(
            UseSourceReconciliationAsync,
            CanResolveReconciliation);
        MapPreviousReconciliationCommand = new AsyncRelayCommand(
            MapPreviousReconciliationAsync,
            CanResolveReconciliation);
        RejectReconciliationCommand = new AsyncRelayCommand(
            RejectReconciliationAsync,
            CanResolveReconciliation);
        LoadMoreMappingCandidatesCommand = new AsyncRelayCommand(
            LoadMoreMappingCandidatesAsync,
            CanLoadMoreMappingCandidates);
        RetryCurrentPageCommand = new AsyncRelayCommand(
            RetryCurrentPageAsync,
            CanRetryCurrentPage);
        StatusMessage = HasService
            ? string.Empty
            : _strings.Get(UiTextKey.ComicReaderServiceUnavailable);
        UpdateSelectionSummary();
    }

    [ObservableProperty]
    public partial Guid? AssetId { get; private set; }

    [ObservableProperty]
    public partial ComicVolumeState? Volume { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string BookmarkOperationStatus { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string ReadingPageNumberInput { get; set; } =
        string.Empty;

    [ObservableProperty]
    public partial string ReadingPageNavigationError
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial string PageRangeStartInput { get; set; } =
        string.Empty;

    [ObservableProperty]
    public partial string PageRangeEndInput { get; set; } =
        string.Empty;

    [ObservableProperty]
    public partial string PageRangeSelectionError
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial string StateLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial ImageSource? CurrentPageImage { get; private set; }

    [ObservableProperty]
    public partial ImageSource? CompanionPageImage { get; private set; }

    [ObservableProperty]
    public partial double ZoomFactor { get; set; } = 1;

    [ObservableProperty]
    public partial ComicPageItemViewModel? SelectedPage { get; set; }

    [ObservableProperty]
    public partial ComicPageItemViewModel? MoveTargetPage { get; set; }

    public ComicBookmarkItemViewModel? SelectedBookmark
    {
        get => _selectedBookmark;
        set
        {
            if (_sessionMode == ComicReaderSessionMode.Reading)
            {
                if (_updatingBookmarkProjection)
                    return;
                if (value is null
                    || !FilteredBookmarks.Any(item =>
                        ReferenceEquals(item, value)))
                {
                    RestoreSelectedBookmarkPresentation();
                    return;
                }
            }

            SetSelectedBookmarkCore(
                value,
                preserveRenameDraft: false);
        }
    }

    [ObservableProperty]
    public partial string BookmarkFilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewBookmarkLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RenameBookmarkLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool TransferProgress { get; set; }

    [ObservableProperty]
    public partial bool TransferBookmarks { get; set; }

    [ObservableProperty]
    public partial bool ConfirmWeakMappings { get; set; }

    public ObservableCollection<ComicPageItemViewModel> Pages { get; } = [];
    public ObservableCollection<ComicPageItemViewModel> SelectedPages { get; } = [];
    public ObservableCollection<ComicBookmarkItemViewModel> Bookmarks { get; } = [];
    public ObservableCollection<ComicBookmarkItemViewModel>
        FilteredBookmarks { get; } = [];
    public ObservableCollection<ComicMappingReviewItemViewModel>
        ReconciliationMappings { get; } = [];

    public string PreviousPageLabel { get; }
    public string NextPageLabel { get; }
    public string GoToPageLabel { get; }
    public string ZoomLabel { get; }
    public string ExpandReaderLabel { get; }
    public string ExpandedHeading { get; }
    public string CloseExpandedLabel { get; }
    public string NaturalOrderLabel { get; }
    public string SourceOrderLabel { get; }
    public string UndoLabel { get; }
    public string RedoLabel { get; }
    public string MovePageUpLabel { get; }
    public string MovePageDownLabel { get; }
    public string MoveBeforeLabel { get; }
    public string MoveAfterLabel { get; }
    public string MoveTargetPlaceholder { get; }
    public string ReverseSelectionLabel { get; }
    public string SortNameAscendingLabel { get; }
    public string SortNameDescendingLabel { get; }
    public string SortTimeAscendingLabel { get; }
    public string SortTimeDescendingLabel { get; }
    [ObservableProperty]
    public partial string TimeSortExplanation { get; private set; } = string.Empty;
    public string DragDropHint { get; }
    public string SaveBookmarkLabel { get; }
    public string RenameBookmarkActionLabel { get; }
    public string RenameBookmarkPlaceholder { get; }
    public string DeleteBookmarkLabel { get; }
    public bool CanDeleteBookmarkAction => CanDeleteBookmark();
    public string GoToBookmarkLabel { get; }
    public string PreviousBookmarkLabel { get; }
    public string NextBookmarkLabel { get; }
    public string BookmarkNavigationHelp { get; }
    public string BookmarkLabelPlaceholder { get; }
    public string PagesHeading { get; }
    public string BookmarksHeading { get; }
    public string ReconciliationHeading { get; }
    public string UseNaturalReconciliationLabel { get; }
    public string UseSourceReconciliationLabel { get; }
    public string MapPreviousReconciliationLabel { get; }
    public string RejectReconciliationLabel { get; }
    public string TransferProgressLabel { get; }
    public string TransferBookmarksLabel { get; }
    public string ConfirmWeakMappingsLabel { get; }
    public string LoadMoreMappingsLabel { get; }
    public string LoadingMessage { get; }
    public string StartReadingLabel { get; }
    public string ContinueReadingLabel { get; }
    public string NoSavedReadingPositionLabel { get; }
    public string ReadingDirectionLabel { get; }
    public string ReadingDirectionLeftToRightLabel { get; }
    public string ReadingDirectionRightToLeftLabel { get; }
    public string ReadingPageLayoutLabel { get; }
    public string SinglePageLayoutLabel { get; }
    public string DoublePageLayoutLabel { get; }
    public string ContinuousPageLayoutLabel { get; }
    public string PageRangeStartLabel { get; }
    public string PageRangeEndLabel { get; }
    public string PageRangeApplyLabel { get; }

    public bool IsLeftToRightReading
    {
        get => !_isRightToLeftReading;
        set
        {
            if (value)
            {
                SetReadingDirection(ComicReadingDirection.LeftToRight);
            }
        }
    }

    public bool IsRightToLeftReading
    {
        get => _isRightToLeftReading;
        set
        {
            if (value)
            {
                SetReadingDirection(ComicReadingDirection.RightToLeft);
            }
        }
    }

    public ComicReadingDirection ReadingDirection =>
        _isRightToLeftReading
            ? ComicReadingDirection.RightToLeft
            : ComicReadingDirection.LeftToRight;

    public bool IsSinglePageReading
    {
        get => _readingPageLayout == ComicReadingPageLayout.Single;
        set
        {
            if (value)
            {
                SetReadingPageLayout(ComicReadingPageLayout.Single);
            }
        }
    }

    public bool IsDoublePageReading
    {
        get => _readingPageLayout == ComicReadingPageLayout.Double;
        set
        {
            if (value)
            {
                SetReadingPageLayout(ComicReadingPageLayout.Double);
            }
        }
    }

    public bool IsContinuousPageReading
    {
        get => _readingPageLayout == ComicReadingPageLayout.Continuous;
        set
        {
            if (value)
            {
                SetReadingPageLayout(
                    ComicReadingPageLayout.Continuous);
            }
        }
    }

    public Guid? CompanionPageId => _companionPageId;
    public string CompanionPageAccessibleName
    {
        get
        {
            if (_companionPageId is null || Volume is not { } volume)
            {
                return string.Empty;
            }

            int index = volume.DisplayPageIds.IndexOf(
                _companionPageId.Value);
            return index < 0
                ? string.Empty
                : FormatPageLabel(index, volume.DisplayPageIds.Count);
        }
    }

    public IAsyncRelayCommand PreviousPageCommand { get; }
    public IAsyncRelayCommand NextPageCommand { get; }
    public IAsyncRelayCommand GoToSelectedPageCommand { get; }
    public IAsyncRelayCommand GoToReadingPageCommand { get; }
    public IAsyncRelayCommand SetNaturalOrderCommand { get; }
    public IAsyncRelayCommand SetSourceOrderCommand { get; }
    public IAsyncRelayCommand UndoCommand { get; }
    public IAsyncRelayCommand RedoCommand { get; }
    public IAsyncRelayCommand MovePageUpCommand { get; }
    public IAsyncRelayCommand MovePageDownCommand { get; }
    public IAsyncRelayCommand MoveBeforePageCommand { get; }
    public IAsyncRelayCommand MoveAfterPageCommand { get; }
    public IAsyncRelayCommand ReverseSelectedPagesCommand { get; }
    public IAsyncRelayCommand SortByNameAscendingCommand { get; }
    public IAsyncRelayCommand SortByNameDescendingCommand { get; }
    public IAsyncRelayCommand SortByTimeAscendingCommand { get; }
    public IAsyncRelayCommand SortByTimeDescendingCommand { get; }
    public IAsyncRelayCommand SaveBookmarkCommand { get; }
    public IAsyncRelayCommand RenameBookmarkCommand { get; }
    public IAsyncRelayCommand DeleteBookmarkCommand { get; }
    public IAsyncRelayCommand GoToBookmarkCommand { get; }
    public IAsyncRelayCommand PreviousBookmarkCommand { get; }
    public IAsyncRelayCommand NextBookmarkCommand { get; }
    public IRelayCommand ClearBookmarkFilterCommand { get; }
    public IAsyncRelayCommand UseNaturalReconciliationCommand { get; }
    public IAsyncRelayCommand UseSourceReconciliationCommand { get; }
    public IAsyncRelayCommand MapPreviousReconciliationCommand { get; }
    public IAsyncRelayCommand RejectReconciliationCommand { get; }
    public IAsyncRelayCommand LoadMoreMappingCandidatesCommand { get; }
    public IAsyncRelayCommand RetryCurrentPageCommand { get; }
    public event EventHandler? ThumbnailCapacityAvailable;
    public event Action<ComicReaderViewModel, ComicBookmarkItemViewModel>?
        ReadingBookmarkNavigationTargetSelected;

    public bool HasService => _factory is not null;
    public ComicLibraryBinding? Binding => _reading?.Binding;
    private bool IsHostStopSealed =>
        _writeAdmission?.IsSealedForHostStop == true;
    public bool IsEditorTargetReady =>
        !_sessionCleanupFailed
        && Volume is { } volume
        && (volume.Status == ComicVolumeStatus.NeedsReconcile
            || volume.Status == ComicVolumeStatus.Active
                && _session is not null);
    public bool CanRequestIndependentEditor =>
        !_sessionCleanupFailed
        && !IsHostStopSealed
        && _verifiedEditorTargetVersion != 0
        && _verifiedEditorTargetVersion == Volatile.Read(ref _loadVersion)
        && _reading?.Binding is not null
        && Volume is { } volume
        && AssetId == volume.AssetId
        && volume.SourceVersionId != Guid.Empty
        && !string.IsNullOrWhiteSpace(
            volume.SourceManifest.SourceSha256)
        && volume.Status is
            ComicVolumeStatus.Active
            or ComicVolumeStatus.NeedsReconcile;
    public bool CanRequestIndependentReader =>
        !_sessionCleanupFailed
        && !IsHostStopSealed
        && _verifiedEditorTargetVersion != 0
        && _verifiedEditorTargetVersion == Volatile.Read(ref _loadVersion)
        && _reading?.Binding is not null
        && _session is not null
        && Volume is { } volume
        && AssetId == volume.AssetId
        && volume.Status == ComicVolumeStatus.Active
        && volume.SourceVersionId != Guid.Empty
        && !string.IsNullOrWhiteSpace(
            volume.SourceManifest.SourceSha256);
    public bool CanSortByTime =>
        CanMutateOrder()
        && Volume is { } volume
        && volume.SourceManifest.Pages.Any(page =>
            volume.SourceManifest.GetPageTime(page.PageId).Quality
                != ComicSourceTimeQuality.Unknown);
    public bool HasSelectedPages => SelectedPages.Count > 0;
    public long SelectionVersion => _selectionVersion;
    public string SelectionSummary { get; private set; } = string.Empty;
    public Visibility ServiceUnavailableVisibility => HasService
        ? Visibility.Collapsed
        : Visibility.Visible;
    public Visibility ReaderVisibility => Volume?.Status == ComicVolumeStatus.Active
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility EditorLaunchVisibility =>
        _sessionMode == ComicReaderSessionMode.Preview
        && CanRequestIndependentEditor
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility ReaderLaunchVisibility =>
        _sessionMode == ComicReaderSessionMode.Preview
        && CanRequestIndependentReader
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility PageRetryVisibility =>
        Volume?.Status == ComicVolumeStatus.Active
        && AssetId.HasValue
        && _session is not null
        && CurrentPageId.HasValue
        && CurrentPageImage is null
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility CurrentPageVisibility => CurrentPageImage is null
        ? Visibility.Collapsed
        : Visibility.Visible;
    public Visibility CompanionPageVisibility =>
        !IsDoublePageReading || CompanionPageImage is null
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility PagePlaceholderVisibility => CurrentPageImage is null
            && !IsContinuousPageReading
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility PagedReadingVisibility =>
        IsContinuousPageReading
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility ContinuousReadingVisibility =>
        IsContinuousPageReading
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility PagedZoomVisibility =>
        IsContinuousPageReading
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility ReadingFitWidthVisibility =>
        _sessionMode == ComicReaderSessionMode.Reading
        && (IsSinglePageReading || IsDoublePageReading)
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility ReadingStatusVisibility =>
        _sessionMode == ComicReaderSessionMode.Reading
        && CurrentPageImage is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility NonReadingStatusVisibility =>
        _sessionMode == ComicReaderSessionMode.Reading
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility ReconciliationVisibility =>
        Volume?.PendingReconciliation is null
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility EditorToolsVisibility =>
        _sessionMode == ComicReaderSessionMode.Editor
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility NavigationToolsVisibility =>
        _sessionMode == ComicReaderSessionMode.Preview
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility ReadingPageToolsVisibility =>
        _sessionMode == ComicReaderSessionMode.Reading
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility ReadingPageNavigationErrorVisibility =>
        string.IsNullOrEmpty(ReadingPageNavigationError)
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility PageRangeSelectionErrorVisibility =>
        string.IsNullOrEmpty(PageRangeSelectionError)
            ? Visibility.Collapsed
            : Visibility.Visible;
    public string ReadingCanvasAccessibleName =>
        _sessionMode == ComicReaderSessionMode.Reading
            ? _strings.Get(
                UiTextKey.ComicReaderReadingCanvasAccessibleName)
            : string.Empty;
    public Visibility ReadingProgressVisibility =>
        _sessionMode == ComicReaderSessionMode.Preview
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility BookmarkToolsVisibility =>
        _sessionMode == ComicReaderSessionMode.Preview
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility ReadingBookmarkFilterVisibility =>
        _sessionMode == ComicReaderSessionMode.Reading
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility ReadingBookmarkRenameVisibility =>
        _sessionMode == ComicReaderSessionMode.Reading
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility ReadingBookmarkNavigationVisibility =>
        _sessionMode == ComicReaderSessionMode.Reading
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string SelectedBookmarkPositionText
    {
        get
        {
            if (_sessionMode != ComicReaderSessionMode.Reading
                || SelectedBookmark is not { } selected)
            {
                return string.Empty;
            }
            ComicBookmarkItemViewModel[] bookmarks =
                GetNavigableVisibleReadingBookmarks();
            int index = Array.FindIndex(
                bookmarks,
                item => ReferenceEquals(item, selected));
            return index < 0
                ? string.Empty
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.ComicReaderBookmarkSelectionPositionFormat),
                    selected.AccessibleName,
                    index + 1,
                    bookmarks.Length);
        }
    }
    public Visibility SelectedBookmarkPositionVisibility =>
        string.IsNullOrEmpty(SelectedBookmarkPositionText)
            ? Visibility.Collapsed
            : Visibility.Visible;
    public string BookmarkNavigationNoticeText
    {
        get
        {
            if (_sessionMode != ComicReaderSessionMode.Reading)
            {
                return string.Empty;
            }
            if (HasActualBookmarkRenameDraft())
            {
                return _strings.Get(
                    UiTextKey.ComicReaderBookmarkDraftBlocksNavigation);
            }
            if (SelectedBookmark is not null
                && !GetNavigableVisibleReadingBookmarks().Any(item =>
                    ReferenceEquals(item, SelectedBookmark)))
            {
                return _strings.Get(
                    UiTextKey.ComicReaderBookmarkUnavailableNavigation);
            }
            return string.Empty;
        }
    }
    public Visibility BookmarkNavigationNoticeVisibility =>
        string.IsNullOrEmpty(BookmarkNavigationNoticeText)
            ? Visibility.Collapsed
            : Visibility.Visible;
    public Visibility BookmarkOperationStatusVisibility =>
        string.IsNullOrEmpty(BookmarkOperationStatus)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility NoMatchingBookmarksVisibility =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !string.IsNullOrWhiteSpace(BookmarkFilterText)
        && FilteredBookmarks.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public ObservableCollection<ComicBookmarkItemViewModel>
        VisibleBookmarks =>
        _sessionMode == ComicReaderSessionMode.Reading
            ? FilteredBookmarks
            : Bookmarks;
    public Visibility EditorOnlyTextVisibility =>
        _sessionMode == ComicReaderSessionMode.Editor
            ? Visibility.Visible
            : Visibility.Collapsed;
    public ComicReaderSessionMode SessionMode => _sessionMode;
    public int CurrentPageIndex => _currentPageIndex;
    public long ContinuousScrollRequestVersion =>
        _continuousScrollRequestVersion;
    public string ReadingActionLabel =>
        Volume?.Progress.CurrentPageId is null
            ? StartReadingLabel
            : ContinueReadingLabel;

    private void SetReadingDirection(ComicReadingDirection direction)
    {
        bool rightToLeft = direction == ComicReadingDirection.RightToLeft;
        if (_isRightToLeftReading == rightToLeft)
        {
            return;
        }

        _isRightToLeftReading = rightToLeft;
        OnPropertyChanged(nameof(IsLeftToRightReading));
        OnPropertyChanged(nameof(IsRightToLeftReading));
        OnPropertyChanged(nameof(ReadingDirection));
    }

    private void SetReadingPageLayout(ComicReadingPageLayout layout)
    {
        if (layout != ComicReadingPageLayout.Single
            && _sessionMode != ComicReaderSessionMode.Reading)
        {
            NotifyReadingPageLayoutProperties();
            return;
        }

        if (_readingPageLayout == layout)
        {
            return;
        }

        _readingPageLayout = layout;
        CancelContinuousPageLoad();
        if (layout != ComicReadingPageLayout.Double)
        {
            CancelCompanionPageLoad();
        }

        if (layout != ComicReadingPageLayout.Continuous)
        {
            ClearContinuousReadingImages();
            ClearContinuousNavigationTarget();
        }

        NotifyReadingPageLayoutProperties();
        if (layout == ComicReadingPageLayout.Double)
        {
            QueueCompanionPageLoadForCurrentPage();
        }
        else if (layout == ComicReadingPageLayout.Continuous)
        {
            PublishContinuousCurrentImage();
            QueueContinuousPageLoadForCurrentPage();
            RequestContinuousScrollToCurrentPage();
        }

        NotifyNavigation();
    }

    private void NotifyReadingPageLayoutProperties()
    {
        OnPropertyChanged(nameof(IsSinglePageReading));
        OnPropertyChanged(nameof(IsDoublePageReading));
        OnPropertyChanged(nameof(IsContinuousPageReading));
        OnPropertyChanged(nameof(PagedReadingVisibility));
        OnPropertyChanged(nameof(ContinuousReadingVisibility));
        OnPropertyChanged(nameof(PagedZoomVisibility));
        OnPropertyChanged(nameof(ReadingFitWidthVisibility));
        OnPropertyChanged(nameof(PagePlaceholderVisibility));
        OnPropertyChanged(nameof(CompanionPageVisibility));
    }

    private void QueueCompanionPageLoadForCurrentPage()
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || !IsDoublePageReading
            || _readingPresentationClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || CurrentPageImage is null
            || _currentPageIndex < 0
            || _session is not { } session
            || _reading is not { } reading
            || AssetId is not Guid assetId
            || Volume is not { Status: ComicVolumeStatus.Active } volume
            || _currentPageIndex + 1 >= volume.DisplayPageIds.Count)
        {
            CancelCompanionPageLoad();
            return;
        }

        StartCompanionPageLoad(
            session,
            reading,
            assetId,
            volume,
            _currentPageIndex,
            Volatile.Read(ref _loadVersion));
    }

    private void StartCompanionPageLoad(
        ComicReadSession session,
        ComicReadingService reading,
        Guid assetId,
        ComicVolumeState volume,
        int primaryIndex,
        long loadVersion)
    {
        CancelCompanionPageLoad();
        if (primaryIndex + 1 >= volume.DisplayPageIds.Count)
        {
            return;
        }

        Guid primaryPageId = volume.DisplayPageIds[primaryIndex];
        Guid companionPageId = volume.DisplayPageIds[primaryIndex + 1];
        long generation = Interlocked.Increment(
            ref _companionPageGeneration);
        var lifetime = new CancellationTokenSource();
        _companionPageLifetime = lifetime;
        _companionPageId = companionPageId;
        OnPropertyChanged(nameof(CompanionPageId));
        OnPropertyChanged(nameof(CompanionPageAccessibleName));
        OnPropertyChanged(nameof(CompanionPageVisibility));

        var request = new CompanionPageRequest(
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.OrderVersion,
            loadVersion,
            primaryIndex,
            primaryPageId,
            companionPageId,
            generation);
        Task task = LoadCompanionPageAsync(
            request,
            lifetime.Token);
        lock (_companionPageLoadSync)
        {
            _activeCompanionPageLoads.Add(task);
        }
        _ = ObserveCompanionPageLoadAsync(
            task,
            lifetime);
    }

    private async Task LoadCompanionPageAsync(
        CompanionPageRequest request,
        CancellationToken cancellationToken)
    {
        bool acquired = false;
        ComicPageContent? page = null;
        try
        {
            await _companionPageGate.WaitAsync(cancellationToken);
            acquired = true;
            if (!IsCompanionPageRequestCurrent(request))
            {
                return;
            }

            page = await request.Session.Pages.OpenPageAsync(
                request.CompanionPageId,
                cancellationToken);
            if (!IsCompanionPageRequestCurrent(request))
            {
                return;
            }

            ImageSource? decoded;
            try
            {
                decoded = await _decodePage(page, cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                decoded = null;
            }

            if (decoded is null
                || !IsCompanionPageRequestCurrent(request))
            {
                return;
            }

            CompanionPageImage = decoded;
            OnPropertyChanged(nameof(CompanionPageVisibility));
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            // The primary page remains readable when its companion cannot
            // be opened or decoded.
        }
        finally
        {
            if (page is not null)
            {
                try
                {
                    await page.DisposeAsync();
                }
                catch (Exception error)
                {
                    RecordCompanionCleanupFailure(page, error);
                }
            }

            if (acquired)
            {
                _companionPageGate.Release();
            }
        }
    }

    private void RecordCompanionCleanupFailure(
        ComicPageContent content,
        Exception error)
    {
        if (_companionCleanupFailureContent is null)
        {
            _companionCleanupFailureContent = content;
            _companionCleanupFailureException = error;
        }
        else if (_companionCleanupFailureException is { } existing)
        {
            int suffix = 1;
            string key;
            do
            {
                key = "comics.additional_companion_cleanup_failure."
                    + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }
            while (existing.Data.Contains(key));
            existing.Data[key] = error;
        }

        _sessionCleanupFailed = true;
        CancelCompanionPageLoad();
        CancelContinuousPageLoad();
        ReportSessionCleanupFailure();
        NotifyCommandStates();
    }

    private async Task ObserveCompanionPageLoadAsync(
        Task task,
        CancellationTokenSource lifetime)
    {
        try
        {
            await task;
        }
        finally
        {
            Interlocked.CompareExchange(
                ref _companionPageLifetime,
                null,
                lifetime);
            lifetime.Dispose();
            lock (_companionPageLoadSync)
            {
                _activeCompanionPageLoads.Remove(task);
            }
        }
    }

    private bool IsCompanionPageRequestCurrent(
        CompanionPageRequest request)
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || !IsDoublePageReading
            || _readingPresentationClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || request.LoadVersion
                != Volatile.Read(ref _loadVersion)
            || request.Generation
                != Volatile.Read(ref _companionPageGeneration)
            || request.AssetId != AssetId
            || !ReferenceEquals(_session, request.Session)
            || _reading is not ComicReadingService reading
            || !reading.Binding.Matches(request.Binding)
            || Volume is not
                {
                    Status: ComicVolumeStatus.Active
                } volume
            || volume.AssetId != request.AssetId
            || volume.SourceVersionId != request.SourceVersionId
            || !StringComparer.Ordinal.Equals(
                request.SourceSha256,
                volume.SourceManifest.SourceSha256)
            || volume.OrderVersion != request.OrderVersion
            || _currentPageIndex != request.PrimaryIndex
            || CurrentPageId != request.PrimaryPageId)
        {
            return false;
        }

        return request.PrimaryIndex + 1
                < volume.DisplayPageIds.Count
            && volume.DisplayPageIds[
                request.PrimaryIndex + 1] == request.CompanionPageId;
    }

    private void CancelCompanionPageLoad()
    {
        Interlocked.Increment(ref _companionPageGeneration);
        CancellationTokenSource? lifetime =
            Interlocked.Exchange(ref _companionPageLifetime, null);
        if (lifetime is not null)
        {
            try
            {
                lifetime.Cancel();
            }
            catch
            {
                // Cancellation is the close/navigation intent. The owning
                // observer still awaits and disposes the cancellation source.
            }
        }

        CompanionPageImage = null;
        if (_companionPageId is not null)
        {
            _companionPageId = null;
            OnPropertyChanged(nameof(CompanionPageId));
            OnPropertyChanged(nameof(CompanionPageAccessibleName));
            OnPropertyChanged(nameof(CompanionPageVisibility));
        }
    }

    internal async Task WaitForCompanionPageIdleAsync(
        CancellationToken cancellationToken)
    {
        Task[] active;
        lock (_companionPageLoadSync)
        {
            active = _activeCompanionPageLoads.ToArray();
        }

        if (active.Length > 0)
        {
            await Task.WhenAll(active).WaitAsync(cancellationToken);
        }
    }

    internal void NotifyCompanionPagePresentationFailed(
        ImageSource? image)
    {
        if (image is not null
            && ReferenceEquals(CompanionPageImage, image))
        {
            CompanionPageImage = null;
            OnPropertyChanged(nameof(CompanionPageVisibility));
        }
    }

    private void QueueContinuousPageLoadForCurrentPage()
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || !IsContinuousPageReading
            || _readingPresentationClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || _currentPageIndex < 0
            || _session is not { } session
            || _reading is not { } reading
            || AssetId is not Guid assetId
            || Volume is not { Status: ComicVolumeStatus.Active } volume)
        {
            CancelContinuousPageLoad();
            return;
        }

        StartContinuousPageLoad(
            session,
            reading,
            assetId,
            volume,
            _currentPageIndex,
            Volatile.Read(ref _loadVersion));
    }

    private void StartContinuousPageLoad(
        ComicReadSession session,
        ComicReadingService reading,
        Guid assetId,
        ComicVolumeState volume,
        int centerIndex,
        long loadVersion)
    {
        CancelContinuousPageLoad();
        int first = Math.Max(
            0,
            centerIndex - ContinuousReadingPrefetchRadius);
        int last = Math.Min(
            volume.DisplayPageIds.Count - 1,
            centerIndex + ContinuousReadingPrefetchRadius);
        if (first > last)
        {
            return;
        }

        var desiredIndices = new HashSet<int>(
            Enumerable.Range(first, last - first + 1));
        foreach (int index in _continuousWindowIndices)
        {
            if (!desiredIndices.Contains(index)
                && index >= 0
                && index < Pages.Count)
            {
                Pages[index].ClearReadingImage();
            }
        }
        _continuousWindowIndices.Clear();
        _continuousWindowIndices.UnionWith(desiredIndices);

        Guid[] windowPageIds = Enumerable
            .Range(first, last - first + 1)
            .Select(index => volume.DisplayPageIds[index])
            .ToArray();
        long generation = Interlocked.Increment(
            ref _continuousPageGeneration);
        var lifetime = new CancellationTokenSource();
        _continuousPageLifetime = lifetime;
        var request = new ContinuousPageWindowRequest(
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.OrderVersion,
            loadVersion,
            first,
            centerIndex,
            windowPageIds,
            generation);
        Task task = LoadContinuousPageWindowAsync(
            request,
            lifetime.Token);
        lock (_continuousPageLoadSync)
        {
            _activeContinuousPageLoads.Add(task);
        }
        _ = ObserveContinuousPageLoadAsync(task, lifetime);
    }

    private async Task LoadContinuousPageWindowAsync(
        ContinuousPageWindowRequest request,
        CancellationToken cancellationToken)
    {
        bool acquired = false;
        try
        {
            await _continuousPageGate.WaitAsync(cancellationToken);
            acquired = true;
            if (!IsContinuousPageRequestCurrent(request))
            {
                return;
            }

            int[] indexes =
            [
                request.CenterIndex,
                request.CenterIndex + 1,
                request.CenterIndex - 1
            ];
            foreach (int index in indexes)
            {
                if (index < request.FirstIndex
                    || index >= request.FirstIndex
                        + request.WindowPageIds.Length
                    || !IsContinuousPageRequestCurrent(request))
                {
                    continue;
                }

                ComicPageItemViewModel item = Pages[index];
                if (item.ReadingImage is not null)
                {
                    continue;
                }

                ComicPageContent? page = null;
                try
                {
                    page = await request.Session.Pages.OpenPageAsync(
                        item.PageId,
                        cancellationToken);
                    if (!IsContinuousPageRequestCurrent(request))
                    {
                        return;
                    }

                    ImageSource? decoded = await _decodePage(
                        page,
                        cancellationToken);
                    if (!IsContinuousPageRequestCurrent(request))
                    {
                        return;
                    }

                    if (decoded is null)
                    {
                        item.MarkReadingImageUnavailable();
                        if (index == request.CenterIndex)
                        {
                            CurrentPageImage = null;
                            StatusMessage = _strings.Get(
                                UiTextKey.ComicReaderPageImageUnavailable);
                        }
                        continue;
                    }

                    item.SetReadingImage(decoded);
                    if (index == request.CenterIndex)
                    {
                        PublishContinuousPageImage(item);
                    }
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    item.MarkReadingImageUnavailable();
                    if (index == request.CenterIndex)
                    {
                        CurrentPageImage = null;
                        StatusMessage = _strings.Get(
                            UiTextKey.ComicReaderPageImageUnavailable);
                    }
                }
                finally
                {
                    if (page is not null)
                    {
                        try
                        {
                            await page.DisposeAsync();
                        }
                        catch (Exception error)
                        {
                            RecordCompanionCleanupFailure(page, error);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            if (acquired)
            {
                _continuousPageGate.Release();
            }
        }
    }

    private void PublishContinuousPageImage(
        ComicPageItemViewModel item)
    {
        if (item.ReadingImage is not { } image
            || !IsContinuousPageReading)
        {
            return;
        }

        CurrentPageImage = image;
        if (IsReadingPresentationReady())
        {
            QueueReadingPresentation(new ReadingPresentationRequest(
                item.PageId,
                image,
                Volatile.Read(ref _loadVersion),
                _session!,
                AssetId!.Value,
                _reading!.Binding,
                Volume!.SourceVersionId,
                Volume.SourceManifest.SourceSha256,
                item.DisplayNumber == Volume.DisplayPageIds.Count));
        }
    }

    private bool IsReadingPresentationReady() =>
        _session is not null
        && _reading is not null
        && AssetId is not null
        && Volume is { Status: ComicVolumeStatus.Active };

    private void PublishContinuousCurrentImage()
    {
        if (!IsContinuousPageReading
            || _currentPageIndex < 0
            || _currentPageIndex >= Pages.Count)
        {
            return;
        }

        ComicPageItemViewModel item = Pages[_currentPageIndex];
        if (CurrentPageImage is { } current
            && !ReferenceEquals(item.ReadingImage, current))
        {
            item.SetReadingImage(current);
        }
        else if (item.ReadingImage is { } itemImage)
        {
            CurrentPageImage = itemImage;
        }
    }

    private void ClearContinuousReadingImages()
    {
        foreach (ComicPageItemViewModel item in Pages)
        {
            item.ClearReadingImage();
        }
        _continuousWindowIndices.Clear();
    }

    private bool IsContinuousPageRequestCurrent(
        ContinuousPageWindowRequest request)
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || !IsContinuousPageReading
            || _readingPresentationClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || request.LoadVersion
                != Volatile.Read(ref _loadVersion)
            || request.Generation
                != Volatile.Read(ref _continuousPageGeneration)
            || request.AssetId != AssetId
            || !ReferenceEquals(_session, request.Session)
            || _reading is not ComicReadingService reading
            || !reading.Binding.Matches(request.Binding)
            || Volume is not
                {
                    Status: ComicVolumeStatus.Active
                } volume
            || volume.AssetId != request.AssetId
            || volume.SourceVersionId != request.SourceVersionId
            || !StringComparer.Ordinal.Equals(
                request.SourceSha256,
                volume.SourceManifest.SourceSha256)
            || volume.OrderVersion != request.OrderVersion
            || _currentPageIndex != request.CenterIndex
            || Pages.Count != volume.DisplayPageIds.Count
            || request.CenterIndex < request.FirstIndex
            || request.CenterIndex
                >= request.FirstIndex
                    + request.WindowPageIds.Length
            || CurrentPageId
                != volume.DisplayPageIds[request.CenterIndex])
        {
            return false;
        }

        if (request.FirstIndex < 0
            || request.FirstIndex + request.WindowPageIds.Length
                > volume.DisplayPageIds.Count)
        {
            return false;
        }

        return request.WindowPageIds.All(pageId =>
            volume.DisplayPageIds.Contains(pageId));
    }

    private async Task ObserveContinuousPageLoadAsync(
        Task task,
        CancellationTokenSource lifetime)
    {
        try
        {
            await task;
        }
        finally
        {
            Interlocked.CompareExchange(
                ref _continuousPageLifetime,
                null,
                lifetime);
            lifetime.Dispose();
            lock (_continuousPageLoadSync)
            {
                _activeContinuousPageLoads.Remove(task);
            }
        }
    }

    private void CancelContinuousPageLoad()
    {
        Interlocked.Increment(ref _continuousPageGeneration);
        CancellationTokenSource? lifetime =
            Interlocked.Exchange(
                ref _continuousPageLifetime,
                null);
        if (lifetime is not null)
        {
            try
            {
                lifetime.Cancel();
            }
            catch
            {
                // The owning observer still disposes and drains the source.
            }
        }
    }

    internal async Task WaitForContinuousPageIdleAsync(
        CancellationToken cancellationToken)
    {
        Task[] active;
        lock (_continuousPageLoadSync)
        {
            active = _activeContinuousPageLoads.ToArray();
        }

        if (active.Length > 0)
        {
            await Task.WhenAll(active).WaitAsync(cancellationToken);
        }
    }

    internal void SetContinuousVisiblePage(Guid pageId)
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || !IsContinuousPageReading
            || _readingPresentationClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || Volume is not
                {
                    Status: ComicVolumeStatus.Active
                } volume)
        {
            return;
        }

        if (_continuousNavigationTargetPageId is Guid targetPageId)
        {
            if (!ReferenceEquals(
                    _session,
                    _continuousNavigationTargetSession)
                || _continuousNavigationTargetLoadVersion
                    != Volatile.Read(ref _loadVersion))
            {
                ClearContinuousNavigationTarget();
            }
            else if (pageId != targetPageId)
            {
                return;
            }
            else if (_continuousNavigationTargetPageOffset
                <= ReadingPageViewportPosition.PositionTolerance)
            {
                ClearContinuousNavigationTarget();
            }
        }

        int index = volume.DisplayPageIds.IndexOf(pageId);
        if (index < 0)
        {
            return;
        }

        bool changed = index != _currentPageIndex
            || CurrentPageId != pageId;
        if (changed)
        {
            InvalidateContinuousBookmarkViewportOffset();
            _currentPageIndex = index;
            _currentPageLabel = FormatPageLabel(
                index,
                volume.DisplayPageIds.Count);
            ComicContentPage pageManifest =
                volume.SourceManifest.Pages.Single(
                    item => item.PageId == pageId);
            _currentPageIdentity = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ComicReaderPageIdentityFormat),
                pageId.ToString("D"),
                pageManifest.SourceOrder + 1);
            _pageProgressText = _currentPageLabel;
            ComicPageItemViewModel? selectedItem =
                Pages.FirstOrDefault(item => item.PageId == pageId);
            if (selectedItem is not null)
            {
                SetSelectedPages([selectedItem], selectedItem);
            }
        }

        ComicPageItemViewModel item = Pages[index];
        if (!ReferenceEquals(CurrentPageImage, item.ReadingImage))
        {
            CurrentPageImage = item.ReadingImage;
        }

        if (changed
            && CurrentPageImage is { } image
            && IsReadingPresentationReady())
        {
            QueueReadingPresentation(new ReadingPresentationRequest(
                pageId,
                image,
                Volatile.Read(ref _loadVersion),
                _session!,
                AssetId!.Value,
                _reading!.Binding,
                volume.SourceVersionId,
                volume.SourceManifest.SourceSha256,
                index == volume.DisplayPageIds.Count - 1,
                targetPageOffset:
                    IsContinuousNavigationTargetPage(pageId)
                        ? _continuousNavigationTargetPageOffset
                        : null));
        }
        else if (changed)
        {
            StatusMessage = _strings.Get(
                UiTextKey.ComicReaderPageWaitingForDisplay);
        }

        if (changed)
        {
            NotifyNavigation();
            QueueContinuousPageLoadForCurrentPage();
        }
    }

    internal void NotifyContinuousPageImageOpened(
        Guid pageId,
        ImageSource? image)
    {
        if (!IsContinuousPageReading
            || CurrentPageId != pageId
            || image is null
            || !ReferenceEquals(CurrentPageImage, image))
        {
            return;
        }

        NotifyPageImageOpened(image);
    }

    internal void NotifyContinuousPageImageFailed(
        Guid pageId,
        ImageSource? image)
    {
        InvalidateContinuousBookmarkViewportOffset();
        if (!IsContinuousPageReading
            || image is null)
        {
            return;
        }

        ComicPageItemViewModel? item = Pages.FirstOrDefault(
            page => page.PageId == pageId
                && ReferenceEquals(page.ReadingImage, image));
        item?.MarkReadingImageUnavailable();
        if (CurrentPageId == pageId
            && ReferenceEquals(CurrentPageImage, image))
        {
            NotifyPagePresentationFailed(
                CurrentReadingPresentationGeneration,
                image);
            CurrentPageImage = null;
            StatusMessage = _strings.Get(
                UiTextKey.ComicReaderPageImageUnavailable);
        }
    }

    private void RequestContinuousScrollToCurrentPage(
        double? targetPageOffset = null)
    {
        InvalidateContinuousBookmarkViewportOffset();
        if (CurrentPageId is not Guid currentPageId)
        {
            ClearContinuousNavigationTarget();
            return;
        }

        _continuousNavigationTargetPageId = CurrentPageId;
        _continuousNavigationTargetSession = _session;
        _continuousNavigationTargetLoadVersion =
            Volatile.Read(ref _loadVersion);
        _continuousNavigationTargetPageOffset =
            ReadingPageViewportPosition.ClampNormalized(
                targetPageOffset ?? 0);
        _continuousScrollRequestVersion++;
        OnPropertyChanged(nameof(ContinuousNavigationTargetPageId));
        OnPropertyChanged(
            nameof(ContinuousNavigationTargetPageOffset));
        OnPropertyChanged(nameof(ContinuousScrollRequestVersion));
        OnPropertyChanged(nameof(CurrentPageIndex));
    }

    private void ClearContinuousNavigationTarget()
    {
        InvalidateContinuousBookmarkViewportOffset();
        if (_continuousNavigationTargetPageId is null
            && _continuousNavigationTargetSession is null
            && _continuousNavigationTargetPageOffset == 0)
        {
            return;
        }

        _continuousNavigationTargetPageId = null;
        _continuousNavigationTargetSession = null;
        _continuousNavigationTargetLoadVersion = 0;
        _continuousNavigationTargetPageOffset = 0;
        _continuousScrollRequestVersion++;
        OnPropertyChanged(nameof(ContinuousNavigationTargetPageId));
        OnPropertyChanged(
            nameof(ContinuousNavigationTargetPageOffset));
        OnPropertyChanged(nameof(ContinuousScrollRequestVersion));
    }

    internal bool IsContinuousNavigationTargetCurrent(
        Guid pageId,
        long requestVersion) =>
        _sessionMode == ComicReaderSessionMode.Reading
        && IsContinuousPageReading
        && !_readingPresentationClosing
        && !IsHostStopSealed
        && !_sessionCleanupFailed
        && _continuousNavigationTargetPageId == pageId
        && _continuousScrollRequestVersion == requestVersion
        && ReferenceEquals(
            _continuousNavigationTargetSession,
            _session)
        && _continuousNavigationTargetLoadVersion
            == Volatile.Read(ref _loadVersion);

    internal bool CompleteContinuousNavigationTarget(
        Guid pageId,
        long requestVersion,
        double actualPageOffset)
    {
        if (!IsContinuousNavigationTargetCurrent(
                pageId,
                requestVersion)
            || !ReadingPageViewportPosition.PageOffsetReached(
                actualPageOffset,
                _continuousNavigationTargetPageOffset)
            || CurrentPageId != pageId
            || CurrentPageImage is not { } image)
        {
            return false;
        }

        lock (_readingPresentationSync)
        {
            ReadingPresentationRequest? request =
                _presentedReadingPage
                ?? _pendingReadingPresentation;
            if (request is null
                || request.PageId != pageId
                || request.PresentationGeneration
                    != CurrentReadingPresentationGeneration
                || !ReferenceEquals(request.Image, image))
            {
                return false;
            }
        }

        NotifyReadingPageViewportOffset(
            CurrentReadingPresentationGeneration,
            image,
            actualPageOffset,
            settled: true);
        ClearContinuousNavigationTarget();
        return true;
    }

    internal bool FailContinuousNavigationTarget(
        Guid pageId,
        long requestVersion)
    {
        if (!IsContinuousNavigationTargetCurrent(
                pageId,
                requestVersion))
        {
            return false;
        }

        if (CurrentPageId == pageId
            && CurrentPageImage is { } image)
        {
            NotifyReadingPageViewportTargetFailed(
                CurrentReadingPresentationGeneration,
                image);
            if (string.IsNullOrEmpty(BookmarkOperationStatus))
            {
                BookmarkOperationStatus = _strings.Get(
                    UiTextKey.ComicReaderBookmarkPositionRestoreFailed);
            }
        }

        ClearContinuousNavigationTarget();
        return true;
    }

    internal bool CancelContinuousNavigationTarget(
        Guid pageId,
        long requestVersion)
    {
        if (!IsContinuousNavigationTargetCurrent(
                pageId,
                requestVersion))
        {
            return false;
        }

        if (CurrentPageId == pageId
            && CurrentPageImage is { } image)
        {
            NotifyReadingPageViewportOffset(
                CurrentReadingPresentationGeneration,
                image,
                pageOffset: 0,
                settled: true);
        }
        ClearContinuousNavigationTarget();
        return true;
    }

    internal bool CancelLatestContinuousNavigationTarget()
    {
        if (_continuousNavigationTargetPageId is not Guid pageId)
        {
            return false;
        }

        return CancelContinuousNavigationTarget(
            pageId,
            _continuousScrollRequestVersion);
    }

    internal void InvalidateContinuousBookmarkViewportOffset()
    {
        lock (_readingPresentationSync)
        {
            _continuousBookmarkViewportObservation = null;
        }
    }

    internal bool NotifyContinuousBookmarkViewportOffset(
        long presentationGeneration,
        Guid pageId,
        ImageSource? image,
        double pageOffset)
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || !IsContinuousPageReading
            || image is null
            || !double.IsFinite(pageOffset)
            || _readingPresentationClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || _continuousNavigationTargetPageId is Guid targetPageId
                && (targetPageId != pageId
                    || _continuousNavigationTargetPageOffset
                        > ReadingPageViewportPosition.PositionTolerance))
        {
            return false;
        }

        ReadingPresentationRequest? presented;
        lock (_readingPresentationSync)
        {
            presented = _presentedReadingPage;
        }
        if (presented is null
            || presented.PresentationGeneration != presentationGeneration
            || presented.PageId != pageId
            || !ReferenceEquals(presented.Image, image)
            || CurrentPageId != pageId
            || !ReferenceEquals(CurrentPageImage, image)
            || !presented.CanCommit
            || !IsReadingPresentedPageCurrent(presented))
        {
            return false;
        }

        lock (_readingPresentationSync)
        {
            if (!ReferenceEquals(_presentedReadingPage, presented))
            {
                return false;
            }

            _continuousBookmarkViewportObservation =
                new ContinuousBookmarkViewportObservation(
                    presented,
                    ReadingPageViewportPosition.ClampNormalized(
                        pageOffset));
        }

        return true;
    }

    private bool TryGetContinuousBookmarkViewportOffset(
        ReadingPresentationRequest presented,
        out double pageOffset)
    {
        pageOffset = 0;
        if (!IsContinuousPageReading
            || _continuousNavigationTargetPageId is Guid targetPageId
                && (targetPageId != presented.PageId
                    || _continuousNavigationTargetPageOffset
                        > ReadingPageViewportPosition.PositionTolerance))
        {
            return false;
        }

        ContinuousBookmarkViewportObservation? observation;
        lock (_readingPresentationSync)
        {
            observation = _continuousBookmarkViewportObservation;
        }
        if (observation is null
            || !ReferenceEquals(observation.Presentation, presented)
            || !IsReadingPresentedPageCurrent(presented)
            || CurrentPageId != presented.PageId
            || !ReferenceEquals(CurrentPageImage, presented.Image))
        {
            return false;
        }

        pageOffset = observation.PageOffset;
        return true;
    }

    private bool IsContinuousNavigationTargetPage(Guid pageId) =>
        _continuousNavigationTargetPageId == pageId
        && ReferenceEquals(
            _continuousNavigationTargetSession,
            _session)
        && _continuousNavigationTargetLoadVersion
            == Volatile.Read(ref _loadVersion);

    public string SavedReadingPositionText
    {
        get
        {
            if (Volume is not { } volume
                || volume.Progress.CurrentPageId is not Guid pageId)
            {
                return NoSavedReadingPositionLabel;
            }

            int index = volume.DisplayPageIds.IndexOf(pageId);
            return index < 0
                ? _strings.Get(UiTextKey.ComicReaderSavedPositionUnknown)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.ComicReaderSavedPositionFormat),
                    index + 1,
                    volume.DisplayPageIds.Count);
        }
    }
    public string CurrentPageLabel => _currentPageLabel;
    public string CurrentPageIdentity => _currentPageIdentity;
    public string PageProgressText => _pageProgressText;
    public string OrderText => _orderText;
    public string ReconciliationSummary => _reconciliationSummary;
    public double PageProgressValue
    {
        get
        {
            int count = Volume?.DisplayPageIds.Count ?? 0;
            return count > 0 && _currentPageIndex >= 0
                ? (_currentPageIndex + 1d) / count
                : 0;
        }
    }
    public Guid? CurrentPageId
    {
        get
        {
            if (Volume is not { } volume
                || _currentPageIndex < 0
                || _currentPageIndex >= volume.DisplayPageIds.Count)
            {
                return null;
            }

            return volume.DisplayPageIds[_currentPageIndex];
        }
    }

    public bool HasActiveReadingSessionFor(Guid assetId) =>
        !_sessionCleanupFailed
        && !IsHostStopSealed
        && _session is not null
        && AssetId == assetId
        && Volume is { Status: ComicVolumeStatus.Active } volume
        && volume.AssetId == assetId;

    public bool HasVerifiedReaderContent(Guid assetId) =>
        !_sessionCleanupFailed
        && !IsHostStopSealed
        && AssetId == assetId
        && (HasActiveReadingSessionFor(assetId)
            || Volume is
            {
                Status: ComicVolumeStatus.NeedsReconcile
            } volume
                && volume.AssetId == assetId);

    public bool HasStickyCleanupFailure => _sessionCleanupFailed;

    internal long CurrentReadingPresentationGeneration =>
        Volatile.Read(ref _currentReadingPresentationGeneration);

    internal ComicVolumeState? LastCommittedReadingVolume =>
        _lastCommittedReadingVolume;

    internal bool TryApplyCompletedReadingProgress(
        ComicEditorTarget target,
        ComicVolumeState readingVolume)
    {
        if (_sessionMode != ComicReaderSessionMode.Preview
            || Volume is not { } current
            || _reading?.Binding is not { } currentBinding
            || !currentBinding.Matches(target.Binding)
            || AssetId != target.AssetId
            || current.AssetId != target.AssetId
            || readingVolume.AssetId != target.AssetId
            || target.SourceKind != current.SourceKind
            || target.SourceVersionId != current.SourceVersionId
            || !StringComparer.Ordinal.Equals(
                target.SourceSha256,
                current.SourceManifest.SourceSha256)
            || !HasSameSourceIdentity(current, readingVolume)
            || readingVolume.Progress.Version
                <= current.Progress.Version)
        {
            return false;
        }

        if (readingVolume.Progress.CurrentPageId is Guid pageId
            && !current.DisplayPageIds.Contains(pageId))
        {
            return false;
        }

        SetVolume(new ComicVolumeState(
            current.AssetId,
            current.LibraryRelativePath,
            current.SourceManifest,
            current.OrderKind,
            current.DisplayPageIds,
            current.OrderVersion,
            readingVolume.Progress,
            current.SourceVersionId,
            current.HistoryVersion,
            current.Status,
            current.Bookmarks,
            current.CurrentOrderSnapshotId,
            current.CanUndo,
            current.CanRedo,
            current.PendingReconciliation));
        return true;
    }

    public void TouchThumbnail(ComicPageItemViewModel page)
    {
        if (page.Thumbnail is not null && Pages.Contains(page))
        {
            TouchCachedThumbnail(page);
        }
    }

    public void SetSelectedPages(
        IEnumerable<ComicPageItemViewModel> selectedPages,
        ComicPageItemViewModel? primaryPage = null)
    {
        HashSet<ComicPageItemViewModel> currentPages = new(Pages.Count);
        foreach (ComicPageItemViewModel page in Pages)
        {
            currentPages.Add(page);
        }

        HashSet<ComicPageItemViewModel> requested =
            selectedPages.Where(currentPages.Contains).ToHashSet();
        ComicPageItemViewModel? lastRequested = null;
        for (int index = Pages.Count - 1; index >= 0; index--)
        {
            if (requested.Contains(Pages[index]))
            {
                lastRequested = Pages[index];
                break;
            }
        }

        ComicPageItemViewModel? primary =
            primaryPage is not null && requested.Contains(primaryPage)
                ? primaryPage
                : SelectedPage is not null && requested.Contains(SelectedPage)
                    ? SelectedPage
                    : lastRequested;
        ComicPageItemViewModel? firstUnselected = null;
        foreach (ComicPageItemViewModel page in Pages)
        {
            bool selected = requested.Contains(page);
            page.SetSelected(selected);
            if (!selected && firstUnselected is null)
            {
                firstUnselected = page;
            }
        }

        SelectedPages.Clear();
        foreach (ComicPageItemViewModel page in Pages)
        {
            if (requested.Contains(page))
            {
                SelectedPages.Add(page);
            }
        }

        SelectedPage = primary;
        if (MoveTargetPage is null
            || !currentPages.Contains(MoveTargetPage)
            || requested.Contains(MoveTargetPage))
        {
            MoveTargetPage = firstUnselected;
        }

        PageRangeSelectionError = string.Empty;
        UpdateSelectionSummary();
        NotifySelectionVersionChanged();
        NotifySelectionCommands();
    }

    public bool TryApplyPageRangeSelection()
    {
        if (!TryGetCurrentEditorVolume(out ComicVolumeState volume))
        {
            return false;
        }

        int pageCount = volume.DisplayPageIds.Count;
        if (!TryParsePageRangeSelection(
                PageRangeStartInput,
                PageRangeEndInput,
                pageCount,
                out int startPage,
                out int endPage))
        {
            PageRangeSelectionError = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ComicReaderPageRangeInvalidFormat),
                pageCount);
            return false;
        }

        // Re-read the current volume and the complete row-to-PageId mapping
        // immediately before replacing the selection. This rejects stale page
        // objects after a reload, reorder, or control/VM divergence.
        if (!TryGetCurrentEditorVolume(out ComicVolumeState currentVolume)
            || !ReferenceEquals(volume, currentVolume))
        {
            return false;
        }

        int startIndex = startPage - 1;
        int endIndex = endPage - 1;
        var range = new ComicPageItemViewModel[endPage - startPage + 1];
        for (int index = 0; index < Pages.Count; index++)
        {
            ComicPageItemViewModel page = Pages[index];
            if (page.PageId != currentVolume.DisplayPageIds[index])
            {
                return false;
            }

            if (index >= startIndex && index <= endIndex)
            {
                range[index - startIndex] = page;
            }
        }

        PageRangeSelectionError = string.Empty;
        SetSelectedPages(range, range[0]);
        return true;
    }

    private bool TryGetCurrentEditorVolume(out ComicVolumeState volume)
    {
        volume = null!;
        if (_sessionMode != ComicReaderSessionMode.Editor
            || IsBusy
            || _sessionCleanupFailed
            || IsHostStopSealed
            || _session is null
            || _pageRowsSession is null
            || !ReferenceEquals(_pageRowsSession, _session)
            || _verifiedEditorTargetVersion == 0
            || _verifiedEditorTargetVersion
                != Volatile.Read(ref _loadVersion)
            || AssetId is not Guid assetId
            || Volume is not { Status: ComicVolumeStatus.Active } current
            || current.AssetId != assetId
            || current.DisplayPageIds.Count == 0
            || Pages.Count != current.DisplayPageIds.Count)
        {
            return false;
        }

        volume = current;
        return true;
    }

    internal static bool TryParsePageRangeSelection(
        string? startInput,
        string? endInput,
        int pageCount,
        out int startPage,
        out int endPage)
    {
        startPage = 0;
        endPage = 0;
        if (pageCount <= 0
            || !TryParseDecimalPage(startInput, out long parsedStart)
            || !TryParseDecimalPage(endInput, out long parsedEnd)
            || parsedStart < 1
            || parsedEnd < 1
            || parsedStart > pageCount
            || parsedEnd > pageCount
            || parsedStart > parsedEnd)
        {
            return false;
        }

        startPage = (int)parsedStart;
        endPage = (int)parsedEnd;
        return true;

        static bool TryParseDecimalPage(
            string? input,
            out long pageNumber)
        {
            pageNumber = 0;
            string? trimmed = input?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return false;
            }

            foreach (char character in trimmed)
            {
                if (character is < '0' or > '9')
                {
                    return false;
                }
            }

            return long.TryParse(
                trimmed,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out pageNumber);
        }
    }

    public Task<ComicThumbnailLoadOutcome> LoadThumbnailAsync(
        ComicPageItemViewModel page,
        CancellationToken cancellationToken) =>
        TrackThumbnailLoadAsync(LoadThumbnailCoreAsync(
            page,
            cancellationToken));

    private async Task<ComicThumbnailLoadOutcome> LoadThumbnailCoreAsync(
        ComicPageItemViewModel page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Thumbnail is not null)
        {
            if (Pages.Contains(page))
            {
                TouchCachedThumbnail(page);
            }

            return ComicThumbnailLoadOutcome.Cached;
        }

        if (page.ThumbnailUnavailable
            || _thumbnailClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || _session is null
            || !Pages.Contains(page))
        {
            return ComicThumbnailLoadOutcome.Unavailable;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return ComicThumbnailLoadOutcome.Cancelled;
        }

        if (page.IsThumbnailLoading)
        {
            return ComicThumbnailLoadOutcome.Deferred;
        }

        lock (_pendingThumbnails)
        {
            if (_pendingThumbnails.Count >= MaximumQueuedThumbnailRequests
                && !_pendingThumbnails.Contains(page))
            {
                return ComicThumbnailLoadOutcome.Deferred;
            }

            if (!_pendingThumbnails.Add(page))
            {
                return ComicThumbnailLoadOutcome.Deferred;
            }
        }

        ComicReadSession session = _session;
        CancellationTokenSource thumbnailLifetime =
            Volatile.Read(ref _thumbnailLifetime);
        using CancellationTokenSource linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                thumbnailLifetime.Token);
        CancellationToken thumbnailToken = linkedCancellation.Token;
        using CancellationTokenRegistration pendingCancellation =
            thumbnailToken.Register(() =>
            {
                lock (_pendingThumbnails)
                {
                    _pendingThumbnails.Remove(page);
                }
            });
        long version = Volatile.Read(ref _loadVersion);
        bool enteredGate = false;
        ComicPageContent? content = null;
        bool markThumbnailUnavailable = false;
        ComicThumbnailLoadOutcome outcome =
            ComicThumbnailLoadOutcome.Cancelled;
        page.SetThumbnailLoading(true);
        try
        {
            await _thumbnailGate.WaitAsync(thumbnailToken);
            enteredGate = true;
            if (_sessionCleanupFailed
                || _thumbnailClosing
                || IsHostStopSealed
                || !ReferenceEquals(session, _session)
                || !IsCurrent(version, isCurrent: null)
                || !Pages.Contains(page))
            {
                outcome = ComicThumbnailLoadOutcome.Cancelled;
            }
            else
            {
                thumbnailToken.ThrowIfCancellationRequested();
                content =
                    await session.Pages.OpenPageAsync(
                        page.PageId,
                        thumbnailToken);
                if (_sessionCleanupFailed
                    || _thumbnailClosing
                    || IsHostStopSealed
                    || !ReferenceEquals(session, _session)
                    || !IsCurrent(version, isCurrent: null)
                    || !Pages.Contains(page))
                {
                    outcome = ComicThumbnailLoadOutcome.Cancelled;
                }
                else
                {
                    ImageSource? thumbnail =
                        await _decodeThumbnail(content, thumbnailToken);
                    thumbnailToken.ThrowIfCancellationRequested();
                    if (_sessionCleanupFailed
                        || _thumbnailClosing
                        || IsHostStopSealed
                        || !ReferenceEquals(session, _session)
                        || !IsCurrent(version, isCurrent: null)
                        || !Pages.Contains(page))
                    {
                        outcome = ComicThumbnailLoadOutcome.Cancelled;
                    }
                    else if (thumbnail is null)
                    {
                        markThumbnailUnavailable = true;
                        outcome = ComicThumbnailLoadOutcome.Unavailable;
                    }
                    else
                    {
                        CacheThumbnail(page, thumbnail);
                        outcome = ComicThumbnailLoadOutcome.Loaded;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            outcome = ComicThumbnailLoadOutcome.Cancelled;
        }
        catch (ComicException)
        {
            markThumbnailUnavailable = true;
            outcome = ComicThumbnailLoadOutcome.Unavailable;
        }
        catch (Exception)
        {
            markThumbnailUnavailable = true;
            outcome = ComicThumbnailLoadOutcome.Failed;
        }
        finally
        {
            if (content is not null)
            {
                try
                {
                    await content.DisposeAsync();
                }
                catch (Exception error)
                {
                    markThumbnailUnavailable = false;
                    RecordThumbnailCleanupFailure(content, error);
                    outcome = ComicThumbnailLoadOutcome.Failed;
                }
            }

            if (enteredGate)
            {
                _thumbnailGate.Release();
            }

            if (markThumbnailUnavailable)
            {
                page.MarkThumbnailUnavailable();
            }

            page.SetThumbnailLoading(false);
            bool capacityAvailable;
            lock (_pendingThumbnails)
            {
                _pendingThumbnails.Remove(page);
                capacityAvailable =
                    _pendingThumbnails.Count
                    < MaximumQueuedThumbnailRequests;
            }

            if (capacityAvailable)
            {
                ThumbnailCapacityAvailable?.Invoke(this, EventArgs.Empty);
            }
        }

        return outcome;
    }

    private void RecordThumbnailCleanupFailure(
        ComicPageContent content,
        Exception error)
    {
        if (_thumbnailCleanupFailureContent is null)
        {
            _thumbnailCleanupFailureContent = content;
            _thumbnailCleanupFailureException = error;
        }
        else if (_thumbnailCleanupFailureException is { } existing)
        {
            int suffix = 1;
            string key;
            do
            {
                key = "comics.additional_thumbnail_cleanup_failure."
                    + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }
            while (existing.Data.Contains(key));
            existing.Data[key] = error;
        }

        _sessionCleanupFailed = true;
        CancelThumbnailLoads();
        ReportSessionCleanupFailure();
        NotifyCommandStates();
    }

    private async Task<ComicThumbnailLoadOutcome> TrackThumbnailLoadAsync(
        Task<ComicThumbnailLoadOutcome> operation)
    {
        bool tracked = false;
        if (!operation.IsCompleted)
        {
            lock (_activeThumbnailLoads)
            {
                tracked = _activeThumbnailLoads.Add(operation);
            }
        }

        try
        {
            return await operation;
        }
        finally
        {
            if (tracked)
            {
                lock (_activeThumbnailLoads)
                {
                    _activeThumbnailLoads.Remove(operation);
                }
            }
        }
    }

    public Task LoadAsync(
        Guid assetId,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null) =>
        TryLoadAsync(assetId, cancellationToken, isCurrent);

    internal async Task<bool> TryLoadAsync(
        Guid assetId,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        if (assetId == Guid.Empty)
        {
            throw new ArgumentException(
                "A comic asset id is required.",
                nameof(assetId));
        }
        long version = Interlocked.Increment(ref _loadVersion);
        _lastCommittedReadingVolume = null;
        InvalidateEditorTarget();
        bool IsCurrentLoad() =>
            !cancellationToken.IsCancellationRequested
            && IsCurrent(version, isCurrent);
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            IsBusy = true;
            if (IsHostStopSealed)
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ComicReaderServiceUnavailable);
                return false;
            }
            if (!IsCurrentLoad())
            {
                return false;
            }

            if (!await CloseSessionAsync())
            {
                return false;
            }
            if (!IsCurrentLoad())
            {
                return false;
            }

            if (_factory is null)
            {
                ClearVolume();
                AssetId = assetId;
                StatusMessage =
                    _strings.Get(UiTextKey.ComicReaderServiceUnavailable);
                return true;
            }

            _reading = await _factory.CreateAsync(cancellationToken);
            if (!IsCurrentLoad())
            {
                return false;
            }

            ComicVolumeState? volume =
                await _reading.LoadAsync(assetId, cancellationToken);
            if (!IsCurrentLoad())
            {
                return false;
            }

            ClearVolume();
            AssetId = assetId;
            if (volume is null)
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ComicReaderNotFound);
                return true;
            }

            SetVolume(volume);
            if (volume.Status != ComicVolumeStatus.Active)
            {
                if (volume.Status == ComicVolumeStatus.NeedsReconcile)
                {
                    MarkEditorTargetVerified(version);
                }
                StatusMessage = StateMessage(volume.Status);
                return true;
            }

            return await OpenSessionAsync(
                version,
                isCurrent,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            bool closed = await CloseSessionAsync();
            if (closed && IsCurrent(version, isCurrent))
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ComicReaderOperationCancelled);
            }
            return false;
        }
        catch (ComicException error)
        {
            bool closed = await CloseSessionAsync();
            if (closed && IsCurrent(version, isCurrent))
            {
                StatusMessage = ErrorMessage(error.Code);
            }
            return false;
        }
        catch (Exception)
        {
            bool closed = await CloseSessionAsync();
            if (closed && IsCurrent(version, isCurrent))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.ComicReaderOpenFailed);
            }
            return false;
        }
        finally
        {
            IsBusy = false;
            _operationGate.Release();
            NotifyCommandStates();
        }
    }

    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        _ = await TryResetAsync(cancellationToken);
    }

    internal Task<bool> TryResetAsync(CancellationToken cancellationToken) =>
        CloseAsync(cancellationToken, cancelPendingOperations: false);

    internal async Task<ComicPreviewResetOutcome>
        TryResetMatchingPreviewAsync(
        Guid expectedAssetId,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        if (expectedAssetId == Guid.Empty)
        {
            throw new ArgumentException(
                "A comic asset id is required.",
                nameof(expectedAssetId));
        }

        bool IsCallerCurrent() =>
            !cancellationToken.IsCancellationRequested
            && _sessionMode == ComicReaderSessionMode.Preview
            && !IsHostStopSealed
            && (isCurrent?.Invoke() != false);
        if (!IsCallerCurrent())
        {
            return ComicPreviewResetOutcome.Superseded;
        }

        ComicReadSession? expectedSession = _session;
        long expectedLoadVersion =
            Volatile.Read(ref _loadVersion);

        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            if (!IsCallerCurrent()
                || expectedLoadVersion
                    != Volatile.Read(ref _loadVersion))
            {
                return ComicPreviewResetOutcome.Superseded;
            }
            if (_sessionCleanupFailed
                || _unpublishedCleanupFailureSession is not null
                || expectedSession is null
                    && _pageRowsSession is not null)
            {
                ReportSessionCleanupFailure();
                return ComicPreviewResetOutcome.Failed;
            }
            if (AssetId is null
                && Volume is null
                && _session is null
                && _pageRowsSession is null)
            {
                return ComicPreviewResetOutcome.NoOwner;
            }
            if (AssetId != expectedAssetId
                || Volume is not null
                    && Volume.AssetId != expectedAssetId
                || !ReferenceEquals(_session, expectedSession)
                || Volume is null && _session is not null)
            {
                return ComicPreviewResetOutcome.Superseded;
            }

            IsBusy = true;
            long closingLoadVersion = Interlocked.Increment(
                ref _loadVersion);
            InvalidateEditorTarget();
            if (!await CloseSessionAsync(cancellationToken))
            {
                return ComicPreviewResetOutcome.Failed;
            }
            if (!IsCallerCurrent()
                || closingLoadVersion
                    != Volatile.Read(ref _loadVersion)
                || AssetId != expectedAssetId
                || Volume is not null
                    && Volume.AssetId != expectedAssetId)
            {
                return ComicPreviewResetOutcome.Superseded;
            }

            AssetId = null;
            _reading = null;
            CurrentPageImage = null;
            ClearVolume();
            StatusMessage = HasService
                ? string.Empty
                : _strings.Get(UiTextKey.ComicReaderServiceUnavailable);
            return ComicPreviewResetOutcome.Released;
        }
        finally
        {
            IsBusy = false;
            _operationGate.Release();
            NotifyCommandStates();
        }
    }

    internal void NotifyPageImageOpened(ImageSource? image) =>
        NotifyPageImageOpened(
            CurrentReadingPresentationGeneration,
            image);

    internal void NotifyPageImageOpened(
        long presentationGeneration,
        ImageSource? image)
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || image is null)
        {
            return;
        }

        bool accepted = false;
        bool pendingCanCommit = false;
        lock (_readingPresentationSync)
        {
            if (_pendingReadingPresentation is not { } pending
                || pending.PresentationGeneration
                    != presentationGeneration
                || !ReferenceEquals(pending.Image, image))
            {
                return;
            }

            if (!pending.ImageOpened)
            {
                pending.ImageOpened = true;
                _presentedReadingPage = pending;
                accepted = true;
                pendingCanCommit = pending.CanCommit;
            }
        }

        if (accepted)
        {
            StatusMessage =
                pendingCanCommit
                    ? _strings.Get(
                        UiTextKey.ComicReaderPagePresentedForSave)
                    : _strings.Get(
                        UiTextKey.ComicReaderPageWaitingForDisplay);
            SaveBookmarkCommand.NotifyCanExecuteChanged();
        }

        ScheduleReadingPresentationCommit();
    }

    internal bool TryGetReadingViewportTarget(
        long presentationGeneration,
        ImageSource? image,
        out double pageOffset)
    {
        pageOffset = 0;
        if (image is null
            || _readingPageLayout is not (
                ComicReadingPageLayout.Single
                or ComicReadingPageLayout.Continuous))
        {
            return false;
        }

        lock (_readingPresentationSync)
        {
            ReadingPresentationRequest? request =
                _pendingReadingPresentation
                    ?? _presentedReadingPage;
            if (request is null
                || request.PresentationGeneration != presentationGeneration
                || !ReferenceEquals(request.Image, image)
                || request.TargetPageOffset is not double target)
            {
                return false;
            }

            pageOffset = ReadingPageViewportPosition.ClampNormalized(target);
            return true;
        }
    }

    internal void NotifyReadingPageViewportOffset(
        long presentationGeneration,
        ImageSource? image,
        double pageOffset,
        bool settled = true)
    {
        if (_readingPageLayout == ComicReadingPageLayout.Continuous)
        {
            InvalidateContinuousBookmarkViewportOffset();
        }
        if (image is null
            || _readingPageLayout is not (
                ComicReadingPageLayout.Single
                or ComicReadingPageLayout.Continuous))
        {
            return;
        }

        bool schedule = false;
        lock (_readingPresentationSync)
        {
            ReadingPresentationRequest? request =
                _presentedReadingPage
                    ?? _pendingReadingPresentation;
            if (request is null
                || request.PresentationGeneration != presentationGeneration
                || !ReferenceEquals(request.Image, image)
                || _readingPresentationClosing)
            {
                return;
            }

            request.ObserveViewport(pageOffset, settled);
            schedule = settled
                && request.CanCommit
                && !request.InitialCommitQueued;
            SaveBookmarkCommand.NotifyCanExecuteChanged();
        }

        if (schedule)
        {
            ScheduleReadingPresentationCommit();
        }
    }

    internal void NotifyReadingPageViewportTargetFailed(
        long presentationGeneration,
        ImageSource? image)
    {
        ReadingPresentationRequest? request;
        lock (_readingPresentationSync)
        {
            request = _presentedReadingPage
                ?? _pendingReadingPresentation;
        }

        if (request is null
            || request.PresentationGeneration != presentationGeneration
            || !ReferenceEquals(request.Image, image)
            || !IsReadingPresentedPageCurrent(request))
        {
            return;
        }

        bool automaticResume;
        lock (_readingPresentationSync)
        {
            ReadingPresentationRequest? current =
                _presentedReadingPage
                ?? _pendingReadingPresentation;
            if (!ReferenceEquals(current, request))
            {
                return;
            }

            automaticResume = request.AutomaticResume;
            request.FailViewportRestore();
        }

        if (automaticResume)
        {
            StatusMessage =
                _strings.Get(UiTextKey.ComicReaderReadingPositionNotSaved);
        }
        else
        {
            BookmarkOperationStatus =
                _strings.Get(
                    UiTextKey.ComicReaderBookmarkPositionRestoreFailed);
        }
        SaveBookmarkCommand.NotifyCanExecuteChanged();
    }

    internal void NotifyPagePresentationFailed(
        long presentationGeneration,
        ImageSource? image)
    {
        if (_readingPageLayout == ComicReadingPageLayout.Continuous)
        {
            InvalidateContinuousBookmarkViewportOffset();
        }
        if (_sessionMode != ComicReaderSessionMode.Reading
            || image is null)
        {
            return;
        }

        bool failed = false;
        lock (_readingPresentationSync)
        {
            if (_pendingReadingPresentation is { } pending
                && pending.PresentationGeneration
                    == presentationGeneration
                && ReferenceEquals(pending.Image, image))
            {
                _pendingReadingPresentation = null;
                _presentedReadingPage = null;
                failed = true;
            }
        }

        if (failed)
        {
            CurrentPageImage = null;
            NotifyNavigation();
            StatusMessage =
                _strings.Get(UiTextKey.ComicReaderPageImageUnavailable);
            SaveBookmarkCommand.NotifyCanExecuteChanged();
        }
    }

    internal Task ConfirmWindowActivatedAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_sessionMode != ComicReaderSessionMode.Reading)
        {
            return Task.CompletedTask;
        }

        lock (_readingPresentationSync)
        {
            _readingWindowActivated = true;
        }

        SaveBookmarkCommand.NotifyCanExecuteChanged();
        DeleteBookmarkCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanDeleteBookmarkAction));
        ScheduleReadingPresentationCommit();
        return Task.CompletedTask;
    }

    internal void StopAcceptingReadingPresentations()
    {
        if (_sessionMode != ComicReaderSessionMode.Reading)
        {
            return;
        }

        InvalidateContinuousBookmarkViewportOffset();
        lock (_readingPresentationSync)
        {
            _readingPresentationClosing = true;
            _pendingReadingPresentation = null;
        }
        CancelCompanionPageLoad();
        CancelContinuousPageLoad();
        SaveBookmarkCommand.NotifyCanExecuteChanged();
        DeleteBookmarkCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanDeleteBookmarkAction));
        CancelPendingReadingBookmarkDelete();
        CancelReadingPresentationLifetime();
    }

    private void CancelReadingPresentationLifetime()
    {
        try
        {
            _readingPresentationLifetime.Cancel();
        }
        catch
        {
            // The close intent is already recorded. Owner drain still waits
            // for the real write rather than treating cancellation as proof.
        }
    }

    private void CancelPendingReadingBookmarkDelete()
    {
        lock (_readingBookmarkDeleteSync)
        {
            _readingBookmarkDeleteIntent = null;
        }
    }

    public Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken) =>
        CloseAsync(cancellationToken, cancelPendingOperations: true);

    private async Task<bool> CloseAsync(
        CancellationToken cancellationToken,
        bool cancelPendingOperations)
    {
        ReadingPresentationRequest? closingPresentation;
        lock (_readingPresentationSync)
        {
            _readingPresentationClosing = true;
            _pendingReadingPresentation = null;
            closingPresentation =
                _presentedReadingPage is
                {
                    ImageOpened: true,
                    ViewportPositionSettled: true,
                    ViewportRestoreFailed: false
                } presented
                    ? presented
                    : null;
            _presentedReadingPage = null;
        }
        Interlocked.Increment(ref _loadVersion);
        CancelCompanionPageLoad();
        CancelContinuousPageLoad();
        InvalidateEditorTarget();
        if (cancelPendingOperations)
        {
            CancelPendingOperations();
        }
        CancelReadingPresentationLifetime();
        await DrainReadingPresentationWritesAsync(cancellationToken);

        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            IsBusy = true;
            await PersistClosingReadingPresentationAsync(
                closingPresentation,
                cancellationToken);
            if (!await CloseSessionAsync(
                cancelPendingOperations
                    ? cancellationToken
                    : CancellationToken.None))
            {
                return false;
            }

            AssetId = null;
            _reading = null;
            CurrentPageImage = null;
            ClearVolume();
            StatusMessage = HasService
                ? string.Empty
                : _strings.Get(UiTextKey.ComicReaderServiceUnavailable);
            return true;
        }
        finally
        {
            IsBusy = false;
            _operationGate.Release();
            NotifyCommandStates();
        }
    }

    public void CancelPendingOperations()
    {
        PreviousPageCommand.Cancel();
        NextPageCommand.Cancel();
        GoToSelectedPageCommand.Cancel();
        SetNaturalOrderCommand.Cancel();
        SetSourceOrderCommand.Cancel();
        UndoCommand.Cancel();
        RedoCommand.Cancel();
        MovePageUpCommand.Cancel();
        MovePageDownCommand.Cancel();
        MoveBeforePageCommand.Cancel();
        MoveAfterPageCommand.Cancel();
        ReverseSelectedPagesCommand.Cancel();
        SortByNameAscendingCommand.Cancel();
        SortByNameDescendingCommand.Cancel();
        SortByTimeAscendingCommand.Cancel();
        SortByTimeDescendingCommand.Cancel();
        SaveBookmarkCommand.Cancel();
        RenameBookmarkCommand.Cancel();
        DeleteBookmarkCommand.Cancel();
        GoToBookmarkCommand.Cancel();
        PreviousBookmarkCommand.Cancel();
        NextBookmarkCommand.Cancel();
        UseNaturalReconciliationCommand.Cancel();
        UseSourceReconciliationCommand.Cancel();
        MapPreviousReconciliationCommand.Cancel();
        RejectReconciliationCommand.Cancel();
        LoadMoreMappingCandidatesCommand.Cancel();
        RetryCurrentPageCommand.Cancel();
    }

    private async Task<bool> OpenSessionAsync(
        long version,
        Func<bool>? isCurrent,
        CancellationToken cancellationToken)
    {
        bool IsCurrentSession() =>
            !cancellationToken.IsCancellationRequested
            && IsCurrent(version, isCurrent);
        if (_reading is null || AssetId is not Guid assetId)
        {
            return false;
        }

        if (IsHostStopSealed)
        {
            return false;
        }

        ComicReadSession session =
            await _reading.OpenAsync(assetId, cancellationToken);
        if (!IsCurrentSession())
        {
            await DisposeUnpublishedSessionAsync(session);
            return false;
        }

        if (Volume is { } expectedVolume
            && !HasSameSourceIdentity(expectedVolume, session.Volume))
        {
            await DisposeUnpublishedSessionAsync(session);
            InvalidateEditorTarget();
            if (IsCurrentSession())
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ComicReaderNeedsReconcile);
            }

            return !_sessionCleanupFailed;
        }

        if (IsHostStopSealed)
        {
            await DisposeUnpublishedSessionAsync(session);
            return false;
        }

        _session = session;
        SetVolume(session.Volume);
        if (IsHostStopSealed)
        {
            await CloseSessionAsync();
            return false;
        }

        MarkEditorTargetVerified(version);
        if (RejectIfSessionCleanupFailed())
        {
            return false;
        }

        Guid pageId = _sessionMode == ComicReaderSessionMode.Preview
            ? session.Volume.DisplayPageIds[0]
            : session.Volume.Progress.CurrentPageId
                ?? session.Volume.DisplayPageIds[0];
        double? targetPageOffset =
            _sessionMode == ComicReaderSessionMode.Reading
            && session.Volume.Progress.CurrentPageId == pageId
                ? ReadingPageViewportPosition.ClampNormalized(
                    session.Volume.Progress.PageOffset)
                : null;
        await NavigateToPageAsync(
            pageId: pageId,
            persistProgress:
                _sessionMode == ComicReaderSessionMode.Reading,
            version: version,
            isCurrent: isCurrent,
            cancellationToken: cancellationToken,
            targetPageOffset: targetPageOffset,
            automaticResume: targetPageOffset is not null);
        if (!IsCurrentSession())
        {
            await CloseSessionAsync();
            return false;
        }

        if (RejectIfSessionCleanupFailed())
        {
            return false;
        }

        StatusMessage = CurrentPageImage is null
            ? _strings.Get(UiTextKey.ComicReaderPageImageUnavailable)
            : _sessionMode == ComicReaderSessionMode.Reading
                ? StatusMessage
                : _strings.Get(UiTextKey.ComicReaderReady);
        return true;
    }

    private async Task RetryCurrentPageAsync(
        CancellationToken cancellationToken)
    {
        if (CurrentPageId is not Guid pageId)
        {
            return;
        }

        long version = Volatile.Read(ref _loadVersion);
        bool IsCurrentRetry() =>
            !cancellationToken.IsCancellationRequested
            && !IsHostStopSealed
            && !_sessionCleanupFailed
            && version == Volatile.Read(ref _loadVersion)
            && _session is not null
            && Volume is
            {
                Status: ComicVolumeStatus.Active
            } volume
            && volume.DisplayPageIds.Contains(pageId);

        await RunOperationAsync(
            async () =>
            {
                if (!IsCurrentRetry())
                {
                    return;
                }

                await NavigateToPageAsync(
                    pageId,
                    persistProgress:
                        _sessionMode == ComicReaderSessionMode.Reading,
                    version,
                    isCurrent: IsCurrentRetry,
                    cancellationToken);
                if (_sessionMode != ComicReaderSessionMode.Reading
                    && IsCurrentRetry()
                    && CurrentPageImage is not null)
                {
                    StatusMessage =
                        _strings.Get(UiTextKey.ComicReaderReady);
                }
            },
            cancellationToken);
    }

    private async Task PreviousPageAsync(CancellationToken cancellationToken) =>
        await NavigateByAsync(-1, cancellationToken);

    private async Task NextPageAsync(CancellationToken cancellationToken) =>
        await NavigateByAsync(1, cancellationToken);

    private bool CanNavigatePrevious() =>
        !IsBusy
        && !IsReadingSurfaceUnavailable
        && !_sessionCleanupFailed
        && _session is not null
        && _currentPageIndex > 0;

    private bool CanNavigateNext() =>
        !IsBusy
        && !IsReadingSurfaceUnavailable
        && !_sessionCleanupFailed
        && _session is not null
        && _currentPageIndex >= 0
        && Volume is not null
        && _currentPageIndex + ReadingNavigationStep
            < Volume.DisplayPageIds.Count;

    private int ReadingNavigationStep =>
        _sessionMode == ComicReaderSessionMode.Reading
        && IsDoublePageReading
            ? 2
            : 1;

    private bool IsReadingSurfaceUnavailable =>
        _sessionMode == ComicReaderSessionMode.Reading
        && (_readingPresentationClosing || IsHostStopSealed);

    private bool CanRetryCurrentPage() =>
        !IsBusy
        && !_sessionCleanupFailed
        && !IsHostStopSealed
        && AssetId.HasValue
        && Volume?.Status == ComicVolumeStatus.Active
        && _session is not null
        && CurrentPageId.HasValue;

    private async Task NavigateByAsync(
        int delta,
        CancellationToken cancellationToken)
    {
        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            await NavigateReadingByAsync(delta, cancellationToken);
            return;
        }

        if (Volume is null)
        {
            return;
        }

        int target = _currentPageIndex + delta;
        if (target < 0 || target >= Volume.DisplayPageIds.Count)
        {
            return;
        }

        long version = Volatile.Read(ref _loadVersion);
        await RunOperationAsync(
            async () => await NavigateToPageAsync(
                pageId: Volume.DisplayPageIds[target],
                persistProgress: true,
                version: version,
                isCurrent: null,
                cancellationToken: cancellationToken),
            cancellationToken);
    }

    private async Task NavigateReadingByAsync(
        int delta,
        CancellationToken cancellationToken)
    {
        if (IsBusy
            || _readingPresentationClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || _session is not { } session
            || _reading is not { } reading
            || AssetId is not Guid assetId
            || Volume is not { Status: ComicVolumeStatus.Active } volume)
        {
            return;
        }

        int target = delta < 0
            ? Math.Max(
                0,
                _currentPageIndex - ReadingNavigationStep)
            : _currentPageIndex + delta * ReadingNavigationStep;
        if (CurrentPageId is not Guid originalPageId
            || target == _currentPageIndex
            || target < 0
            || target >= volume.DisplayPageIds.Count)
        {
            return;
        }

        Guid targetPageId = volume.DisplayPageIds[target];
        var request = new ReadingPageNavigationRequest(
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.OrderVersion);
        try
        {
            await RunOperationAsync(
                async () =>
                {
                    if (!IsReadingPageNavigationRequestCurrent(request))
                    {
                        return;
                    }

                    if (CurrentPageId != originalPageId)
                    {
                        return;
                    }

                    long version = Volatile.Read(ref _loadVersion);
                    await NavigateToPageAsync(
                        targetPageId,
                        persistProgress: true,
                        version,
                        isCurrent: () =>
                            IsReadingPageNavigationRequestCurrent(request),
                        cancellationToken);
                },
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task GoToSelectedPageAsync(
        CancellationToken cancellationToken)
    {
        if (SelectedPage is null)
        {
            return;
        }

        long version = Volatile.Read(ref _loadVersion);
        await RunOperationAsync(
            async () => await NavigateToPageAsync(
                pageId: SelectedPage.PageId,
                persistProgress: true,
                version: version,
                isCurrent: null,
                cancellationToken: cancellationToken),
            cancellationToken);
    }

    private bool CanGoToSelectedPage() =>
        !IsBusy
        && !_sessionCleanupFailed
        && _session is not null
        && SelectedPage is not null;

    private async Task GoToReadingPageAsync(
        CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        string input = ReadingPageNumberInput;
        if (_sessionMode != ComicReaderSessionMode.Reading
            || _readingPresentationClosing
            || IsHostStopSealed
            || _sessionCleanupFailed
            || _session is not { } session
            || _reading is not { } reading
            || AssetId is not Guid assetId
            || Volume is not { Status: ComicVolumeStatus.Active } volume)
        {
            return;
        }

        var request = new ReadingPageNavigationRequest(
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.OrderVersion);
        try
        {
            await RunOperationAsync(
                async () =>
                {
                    if (!IsReadingPageNavigationSessionCurrent(request))
                    {
                        return;
                    }

                    if (Volume is not { } currentVolume
                        || currentVolume.OrderVersion
                            != request.OrderVersion)
                    {
                        SetReadingPageNavigationError(
                            input,
                            _strings.Get(
                                UiTextKey.ComicReaderReadingPageUnavailable));
                        return;
                    }

                    if (!StringComparer.Ordinal.Equals(
                            ReadingPageNumberInput,
                            input))
                    {
                        return;
                    }

                    int pageCount = currentVolume.DisplayPageIds.Count;
                    ReadingPageNumberParseResult parse =
                        ParseReadingPageNumber(
                            input,
                            pageCount,
                            out int pageNumber);
                    if (parse ==
                        ReadingPageNumberParseResult.InvalidFormat)
                    {
                        SetReadingPageNavigationError(
                            input,
                            _strings.Get(
                                UiTextKey.ComicReaderReadingPageInvalid));
                        return;
                    }

                    if (parse ==
                        ReadingPageNumberParseResult.OutOfRange)
                    {
                        SetReadingPageNavigationError(
                            input,
                            string.Format(
                                CultureInfo.CurrentCulture,
                                _strings.Get(
                                    UiTextKey.ComicReaderReadingPageRangeFormat),
                                pageCount));
                        return;
                    }

                    Guid pageId =
                        currentVolume.DisplayPageIds[pageNumber - 1];
                    if (CurrentPageId == pageId)
                    {
                        ReadingPageNavigationError = string.Empty;
                        return;
                    }

                    ReadingPageNavigationError = string.Empty;
                    long version = Volatile.Read(ref _loadVersion);
                    await NavigateToPageAsync(
                        pageId,
                        persistProgress: true,
                        version,
                        isCurrent: () =>
                            IsReadingPageNavigationRequestCurrent(request),
                        cancellationToken);
                },
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void SetReadingPageNavigationError(
        string input,
        string message)
    {
        if (StringComparer.Ordinal.Equals(
            ReadingPageNumberInput,
            input))
        {
            ReadingPageNavigationError = message;
        }
    }

    private bool CanGoToReadingPage() =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !_readingPresentationClosing
        && !IsHostStopSealed
        && !IsBusy
        && !_sessionCleanupFailed
        && _session is not null
        && AssetId.HasValue
        && Volume is { Status: ComicVolumeStatus.Active } volume
        && volume.DisplayPageIds.Count > 0;

    internal static ReadingPageNumberParseResult ParseReadingPageNumber(
        string? input,
        int pageCount,
        out int pageNumber)
    {
        pageNumber = 0;
        string? trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return ReadingPageNumberParseResult.InvalidFormat;
        }

        int digitsStart =
            trimmed[0] is '+' or '-' ? 1 : 0;
        if (digitsStart == trimmed.Length)
        {
            return ReadingPageNumberParseResult.InvalidFormat;
        }

        for (int index = digitsStart; index < trimmed.Length; index++)
        {
            if (trimmed[index] is < '0' or > '9')
            {
                return ReadingPageNumberParseResult.InvalidFormat;
            }
        }

        if (!long.TryParse(
                trimmed,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out long parsed))
        {
            return ReadingPageNumberParseResult.OutOfRange;
        }

        if (pageCount <= 0
            || parsed < 1
            || parsed > pageCount
            || parsed > int.MaxValue)
        {
            return ReadingPageNumberParseResult.OutOfRange;
        }

        pageNumber = (int)parsed;
        return ReadingPageNumberParseResult.Valid;
    }

    private async Task NavigateToPageAsync(
        Guid pageId,
        bool persistProgress,
        long version,
        Func<bool>? isCurrent,
        CancellationToken cancellationToken,
        double? targetPageOffset = null,
        bool automaticResume = false)
    {
        if (_session is null
            || Volume is null
            || (_sessionMode == ComicReaderSessionMode.Reading
                && _readingPresentationClosing)
            || !IsCurrent(version, isCurrent))
        {
            return;
        }

        bool persistReadingProgress =
            persistProgress
            && _sessionMode == ComicReaderSessionMode.Reading;
        int index = Volume.DisplayPageIds.IndexOf(pageId);
        if (index < 0)
        {
            StatusMessage =
                _strings.Get(UiTextKey.ComicReaderPageNotFound);
            return;
        }

        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            ReadingPageNavigationError = string.Empty;
        }
        CancelCompanionPageLoad();
        CancelContinuousPageLoad();
        await using ComicPageContent page =
            await _session.Pages.OpenPageAsync(pageId, cancellationToken);
        if (!IsCurrent(version, isCurrent))
        {
            return;
        }

        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            StatusMessage =
                _strings.Get(UiTextKey.ComicReaderPageWaitingForDisplay);
        }

        CurrentPageImage = null;
        ImageSource? decoded;
        try
        {
            decoded = await _decodePage(page, cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            decoded = null;
        }
        if (!IsCurrent(version, isCurrent))
        {
            return;
        }

        _currentPageIndex = index;
        _currentPageLabel = FormatPageLabel(
            index,
            Volume.DisplayPageIds.Count);
        ComicContentPage pageManifest =
            Volume.SourceManifest.Pages.Single(
                item => item.PageId == pageId);
        _currentPageIdentity = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ComicReaderPageIdentityFormat),
            pageId.ToString("D"),
            pageManifest.SourceOrder + 1);
        _pageProgressText = FormatPageLabel(
            index,
            Volume.DisplayPageIds.Count);
        ComicPageItemViewModel? selectedItem =
            Pages.FirstOrDefault(item => item.PageId == pageId);
        if (selectedItem is not null)
        {
            SetSelectedPages([selectedItem], selectedItem);
        }
        if (decoded is null)
        {
            CurrentPageImage = null;
            if (IsContinuousPageReading
                && _currentPageIndex >= 0
                && _currentPageIndex < Pages.Count)
            {
                Pages[_currentPageIndex].MarkReadingImageUnavailable();
            }
            NotifyNavigation();
            StatusMessage = _strings.Get(
                UiTextKey.ComicReaderPageImageUnavailable);
            return;
        }

        if (IsContinuousPageReading
            && _currentPageIndex >= 0
            && _currentPageIndex < Pages.Count)
        {
            Pages[_currentPageIndex].SetReadingImage(decoded);
        }

        if (!persistReadingProgress
            || _reading is null
            || _session is not { } presentedSession
            || AssetId is not Guid assetId
            || !IsCurrent(version, isCurrent))
        {
            CurrentPageImage = decoded;
            NotifyNavigation();
            if (IsContinuousPageReading)
            {
                QueueContinuousPageLoadForCurrentPage();
                RequestContinuousScrollToCurrentPage(targetPageOffset);
            }
            else
            {
                QueueCompanionPageLoadForCurrentPage();
            }
            return;
        }

        bool samePresentationImage = ReferenceEquals(
            CurrentPageImage,
            decoded);
        QueueReadingPresentation(new ReadingPresentationRequest(
            pageId,
            decoded,
            version,
            presentedSession,
            assetId,
            _reading.Binding,
            Volume.SourceVersionId,
            Volume.SourceManifest.SourceSha256,
            index == Volume.DisplayPageIds.Count - 1,
            targetPageOffset,
            automaticResume));
        CurrentPageImage = decoded;
        if (samePresentationImage)
        {
            OnPropertyChanged(
                nameof(CurrentReadingPresentationGeneration));
        }
        NotifyNavigation();
        if (IsContinuousPageReading)
        {
            QueueContinuousPageLoadForCurrentPage();
            RequestContinuousScrollToCurrentPage(targetPageOffset);
        }
        else
        {
            QueueCompanionPageLoadForCurrentPage();
        }
    }

    private async Task SetNaturalOrderAsync(
        CancellationToken cancellationToken) =>
        await ChangeOrderAsync(
            ComicOrderKind.Natural,
            cancellationToken);

    private async Task SetSourceOrderAsync(
        CancellationToken cancellationToken) =>
        await ChangeOrderAsync(
            ComicOrderKind.Source,
            cancellationToken);

    private async Task ChangeOrderAsync(
        ComicOrderKind kind,
        CancellationToken cancellationToken)
    {
        if (_reading is null
            || AssetId is not Guid assetId
            || Volume is null)
        {
            return;
        }

        await RunOperationAsync(
            async () =>
            {
                ComicVolumeState? before = Volume;
                ComicWriteResult result =
                    kind == ComicOrderKind.Natural
                        ? await WriteAsync(
                            () => _reading.SetNaturalOrderAsync(
                                assetId,
                                Volume.SourceVersionId,
                                Volume.SourceManifest.SourceSha256,
                                Volume.OrderVersion,
                                cancellationToken),
                            cancellationToken)
                        : await WriteAsync(
                            () => _reading.SetSourceOrderAsync(
                                assetId,
                                Volume.SourceVersionId,
                                Volume.SourceManifest.SourceSha256,
                                Volume.OrderVersion,
                                cancellationToken),
                            cancellationToken);
                await ApplyWriteResultAsync(
                    result,
                    IsUnchangedOrderWrite(before, result)
                        ? _strings.Get(
                            UiTextKey.ComicReaderOrderUnchanged)
                        : kind == ComicOrderKind.Natural
                            ? _strings.Get(
                                UiTextKey.ComicReaderNaturalOrderRestored)
                            : _strings.Get(
                                UiTextKey.ComicReaderSourceOrderRestored));
            },
            cancellationToken);
    }

    private async Task UndoAsync(CancellationToken cancellationToken)
    {
        if (_reading is null
            || AssetId is not Guid assetId
            || Volume is null)
        {
            return;
        }

        await RunOperationAsync(
            async () => await ApplyWriteResultAsync(
                await WriteAsync(
                    () => _reading.UndoAsync(
                        assetId,
                        Volume.SourceVersionId,
                        Volume.SourceManifest.SourceSha256,
                        Volume.OrderVersion,
                        Volume.HistoryVersion,
                        cancellationToken),
                    cancellationToken),
                _strings.Get(UiTextKey.ComicReaderUndoApplied)),
            cancellationToken);
    }

    private async Task RedoAsync(CancellationToken cancellationToken)
    {
        if (_reading is null
            || AssetId is not Guid assetId
            || Volume is null)
        {
            return;
        }

        await RunOperationAsync(
            async () => await ApplyWriteResultAsync(
                await WriteAsync(
                    () => _reading.RedoAsync(
                        assetId,
                        Volume.SourceVersionId,
                        Volume.SourceManifest.SourceSha256,
                        Volume.OrderVersion,
                        Volume.HistoryVersion,
                        cancellationToken),
                    cancellationToken),
                _strings.Get(UiTextKey.ComicReaderRedoApplied)),
            cancellationToken);
    }

    private async Task MovePageUpAsync(CancellationToken cancellationToken) =>
        await MoveSelectedPagesByOneAsync(-1, cancellationToken);

    private async Task MovePageDownAsync(CancellationToken cancellationToken) =>
        await MoveSelectedPagesByOneAsync(1, cancellationToken);

    private async Task MoveSelectedPagesByOneAsync(
        int delta,
        CancellationToken cancellationToken)
    {
        if (_reading is null
            || AssetId is null
            || Volume is null
            || SelectedPages.Count == 0)
        {
            return;
        }

        Guid[] order = Volume.DisplayPageIds.ToArray();
        HashSet<Guid> selected =
            SelectedPages.Select(page => page.PageId).ToHashSet();
        if (!MoveSelectedPagesOneSlot(order, selected, delta))
        {
            return;
        }

        await CommitCustomOrderAsync(order, cancellationToken);
    }

    private async Task MoveBeforePageAsync(
        CancellationToken cancellationToken) =>
        await MovePagesBeforeOrAfterAsync(
            SelectedPages.Select(page => page.PageId).ToArray(),
            MoveTargetPage?.PageId,
            insertAfter: false,
            cancellationToken);

    private async Task MoveAfterPageAsync(
        CancellationToken cancellationToken) =>
        await MovePagesBeforeOrAfterAsync(
            SelectedPages.Select(page => page.PageId).ToArray(),
            MoveTargetPage?.PageId,
            insertAfter: true,
            cancellationToken);

    public async Task MovePagesBeforeOrAfterAsync(
        IReadOnlyCollection<Guid> pageIds,
        Guid? targetPageId,
        bool insertAfter,
        CancellationToken cancellationToken)
    {
        if (!CanMutateOrder()
            || _reading is null
            || AssetId is null
            || Volume is null
            || targetPageId is not Guid targetId)
        {
            return;
        }

        Guid[] current = Volume.DisplayPageIds.ToArray();
        HashSet<Guid> selected = pageIds.ToHashSet();
        if (selected.Count == 0
            || selected.Contains(targetId)
            || selected.Any(id => !current.Contains(id)))
        {
            return;
        }

        Guid[] moving = current.Where(selected.Contains).ToArray();
        Guid[] remaining = current.Where(id => !selected.Contains(id)).ToArray();
        int targetIndex = Array.IndexOf(remaining, targetId);
        if (targetIndex < 0)
        {
            return;
        }

        Guid[] order = new Guid[current.Length];
        int insertion = insertAfter ? targetIndex + 1 : targetIndex;
        Array.Copy(remaining, 0, order, 0, insertion);
        Array.Copy(moving, 0, order, insertion, moving.Length);
        Array.Copy(
            remaining,
            insertion,
            order,
            insertion + moving.Length,
            remaining.Length - insertion);
        await CommitCustomOrderAsync(order, cancellationToken);
    }

    private async Task ReverseSelectedPagesAsync(
        CancellationToken cancellationToken)
    {
        if (Volume is null || SelectedPages.Count < 2)
        {
            return;
        }

        Guid[] order = Volume.DisplayPageIds.ToArray();
        HashSet<Guid> selected =
            SelectedPages.Select(page => page.PageId).ToHashSet();
        Guid[] reversed = order.Where(selected.Contains).Reverse().ToArray();
        int next = 0;
        for (int index = 0; index < order.Length; index++)
        {
            if (selected.Contains(order[index]))
            {
                order[index] = reversed[next++];
            }
        }

        await CommitCustomOrderAsync(order, cancellationToken);
    }

    private async Task SortByNameAscendingAsync(
        CancellationToken cancellationToken) =>
        await SortByNameAsync(descending: false, cancellationToken);

    private async Task SortByNameDescendingAsync(
        CancellationToken cancellationToken) =>
        await SortByNameAsync(descending: true, cancellationToken);

    private async Task SortByNameAsync(
        bool descending,
        CancellationToken cancellationToken)
    {
        if (Volume is null)
        {
            return;
        }

        Guid[] order = descending
            ? Volume.SourceManifest.Pages
                .OrderByDescending(
                    page => page.RelativePath.Normalize(NormalizationForm.FormC),
                    ComicNaturalOrder.Instance)
                .ThenByDescending(page => page.SourceOrder)
                .Select(page => page.PageId)
                .ToArray()
            : Volume.SourceManifest.Pages
                .OrderBy(
                    page => page.RelativePath.Normalize(NormalizationForm.FormC),
                    ComicNaturalOrder.Instance)
                .ThenBy(page => page.SourceOrder)
                .Select(page => page.PageId)
                .ToArray();
        await CommitCustomOrderAsync(order, cancellationToken);
    }

    private async Task SortByTimeAscendingAsync(
        CancellationToken cancellationToken) =>
        await SortByTimeAsync(descending: false, cancellationToken);

    private async Task SortByTimeDescendingAsync(
        CancellationToken cancellationToken) =>
        await SortByTimeAsync(descending: true, cancellationToken);

    private async Task SortByTimeAsync(
        bool descending,
        CancellationToken cancellationToken)
    {
        if (Volume is null)
        {
            return;
        }

        ComicSourceManifest manifest = Volume.SourceManifest;
        ComicSourceTimeOrderResult timeOrder =
            ComicSourceTimeOrder.Create(manifest, descending);
        UpdateTimeSortExplanation(manifest, timeOrder);
        await CommitCustomOrderAsync(
            timeOrder.PageIds.ToArray(),
            cancellationToken);
    }

    private void UpdateTimeSortExplanation(
        ComicSourceManifest manifest,
        ComicSourceTimeOrderResult? order = null)
    {
        if (!manifest.Pages.Any(page =>
            manifest.GetPageTime(page.PageId).Quality
                != ComicSourceTimeQuality.Unknown))
        {
            TimeSortExplanation =
                _strings.Get(UiTextKey.ComicReaderTimeSortUnavailable);
            return;
        }

        order ??= ComicSourceTimeOrder.Create(
            manifest,
            descending: false);
        var lines = new List<string>
        {
            _strings.Get(UiTextKey.ComicReaderTimeSortAvailable)
        };
        if (order.HasUnknown)
        {
            lines.Add(_strings.Get(
                UiTextKey.ComicReaderTimeSortUnknownWarning));
        }

        if (order.HasIncomparable)
        {
            lines.Add(_strings.Get(
                UiTextKey.ComicReaderTimeSortIncomparableWarning));
        }

        if (order.HasUncertainZone)
        {
            lines.Add(_strings.Get(
                UiTextKey.ComicReaderTimeSortZoneWarning));
        }

        TimeSortExplanation = string.Join(
            Environment.NewLine,
            lines);
    }

    private async Task CommitCustomOrderAsync(
        Guid[] order,
        CancellationToken cancellationToken)
    {
        if (_reading is null
            || AssetId is not Guid assetId
            || Volume is null)
        {
            return;
        }

        Guid selectedAnchor =
            SelectedPage?.PageId
            ?? SelectedPages.FirstOrDefault()?.PageId
            ?? Guid.Empty;
        await RunOperationAsync(
            async () =>
            {
                ComicVolumeState? before = Volume;
                ComicWriteResult result =
                    await WriteAsync(
                        () => _reading.SetCustomOrderAsync(
                            assetId,
                            Volume.SourceVersionId,
                            Volume.SourceManifest.SourceSha256,
                            Volume.OrderVersion,
                            order,
                            cancellationToken),
                        cancellationToken);
                await ApplyWriteResultAsync(
                    result,
                    IsUnchangedOrderWrite(before, result)
                        ? _strings.Get(
                            UiTextKey.ComicReaderOrderUnchanged)
                        : _strings.Get(
                            UiTextKey.ComicReaderCustomOrderApplied));
                if (selectedAnchor != Guid.Empty)
                {
                    SelectedPage = Pages.FirstOrDefault(
                        item => item.PageId == selectedAnchor);
                }
            },
            cancellationToken);
    }

    private static bool IsUnchangedOrderWrite(
        ComicVolumeState? before,
        ComicWriteResult result) =>
        result.Status == ComicWriteStatus.Applied
        && before is not null
        && result.State is { } after
        && before.SourceVersionId == after.SourceVersionId
        && before.OrderKind == after.OrderKind
        && before.OrderVersion == after.OrderVersion
        && before.HistoryVersion == after.HistoryVersion
        && before.DisplayPageIds.SequenceEqual(
            after.DisplayPageIds);

    private bool CanMutateOrder() =>
        _sessionMode != ComicReaderSessionMode.Reading
        && !IsBusy
        && !_sessionCleanupFailed
        && _session is not null
        && Volume?.Status == ComicVolumeStatus.Active;

    private bool CanUndo() => CanMutateOrder() && Volume?.CanUndo == true;

    private bool CanRedo() => CanMutateOrder() && Volume?.CanRedo == true;

    private bool CanMovePageUp() =>
        CanMutateOrder()
        && CanMoveSelectionOneSlot(-1);

    private bool CanMovePageDown() =>
        CanMutateOrder()
        && CanMoveSelectionOneSlot(1);

    private bool CanMoveToTarget() =>
        CanMutateOrder()
        && SelectedPages.Count > 0
        && MoveTargetPage is not null
        && !SelectedPages.Contains(MoveTargetPage);

    private bool CanReverseSelectedPages() =>
        CanMutateOrder() && SelectedPages.Count > 1;

    private bool CanExecuteTimeSort() => CanSortByTime;

    private bool CanMoveSelectionOneSlot(int delta)
    {
        if (Volume is null || SelectedPages.Count == 0)
        {
            return false;
        }

        Guid[] order = Volume.DisplayPageIds.ToArray();
        HashSet<Guid> selected =
            SelectedPages.Select(page => page.PageId).ToHashSet();
        return delta < 0
            ? order.Select((id, index) => (id, index))
                .Any(item => selected.Contains(item.id)
                    && item.index > 0
                    && !selected.Contains(order[item.index - 1]))
            : order.Select((id, index) => (id, index))
                .Any(item => selected.Contains(item.id)
                    && item.index + 1 < order.Length
                    && !selected.Contains(order[item.index + 1]));
    }

    private static bool MoveSelectedPagesOneSlot(
        Guid[] order,
        HashSet<Guid> selected,
        int delta)
    {
        bool changed = false;
        if (delta < 0)
        {
            for (int index = 1; index < order.Length; index++)
            {
                if (selected.Contains(order[index])
                    && !selected.Contains(order[index - 1]))
                {
                    (order[index - 1], order[index]) =
                        (order[index], order[index - 1]);
                    changed = true;
                }
            }
        }
        else if (delta > 0)
        {
            for (int index = order.Length - 2; index >= 0; index--)
            {
                if (selected.Contains(order[index])
                    && !selected.Contains(order[index + 1]))
                {
                    (order[index], order[index + 1]) =
                        (order[index + 1], order[index]);
                    changed = true;
                }
            }
        }

        return changed;
    }

    private async Task SaveBookmarkAsync(CancellationToken cancellationToken)
    {
        if (_sessionMode == ComicReaderSessionMode.Reading
            && !CanSaveReadingBookmark())
        {
            return;
        }

        if (RejectIfSessionCleanupFailed())
        {
            return;
        }

        if (_reading is null
            || AssetId is not Guid assetId
            || Volume is null
            || CurrentPageId is not Guid pageId)
        {
            return;
        }

        string label = string.IsNullOrWhiteSpace(NewBookmarkLabel)
            ? _strings.Get(UiTextKey.ComicReaderDefaultBookmarkLabel)
            : NewBookmarkLabel.Trim();
        if (label.Length > 256)
        {
            SetBookmarkOperationStatus(
                _strings.Get(UiTextKey.ComicReaderBookmarkLabelTooLong));
            return;
        }

        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            await SaveReadingBookmarkAsync(label, cancellationToken);
            return;
        }

        await RunOperationAsync(
            async () => await ApplyWriteResultAsync(
                await WriteAsync(
                    () => _reading.SaveBookmarkAsync(
                        assetId,
                        Volume.SourceVersionId,
                        Volume.SourceManifest.SourceSha256,
                        Volume.HistoryVersion,
                        new ComicBookmark(
                            Guid.Empty,
                            pageId,
                            0,
                            label),
                        cancellationToken),
                    cancellationToken),
                _strings.Get(UiTextKey.ComicReaderBookmarkSaved)),
            cancellationToken);
    }

    private async Task SaveReadingBookmarkAsync(
        string label,
        CancellationToken cancellationToken)
    {
        BookmarkOperationStatus = string.Empty;
        ReadingPresentationRequest? presented;
        lock (_readingPresentationSync)
        {
            presented = _presentedReadingPage;
        }

        if (presented is null
            || !presented.CanCommit
            || !IsReadingPresentedPageCurrent(presented)
            || _reading is not ComicReadingService reading
            || AssetId is not Guid assetId
            || Volume is not
                { Status: ComicVolumeStatus.Active } volume
            || _session is not { } session)
        {
            return;
        }

        double pageOffset;
        if (IsContinuousPageReading)
        {
            if (!TryGetContinuousBookmarkViewportOffset(
                    presented,
                    out pageOffset))
            {
                SetBookmarkOperationStatus(_strings.Get(
                    UiTextKey.ComicReaderBookmarkPositionNotReady));
                return;
            }
        }
        else
        {
            pageOffset = ReadingPageViewportPosition.ClampNormalized(
                presented.PageOffset);
        }

        Guid bookmarkId = Guid.NewGuid();
        Guid presentedPageId = presented.PageId;
        var request = new ReadingBookmarkWriteRequest(
            presented,
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.HistoryVersion,
            Volatile.Read(ref _loadVersion),
            ReadingBookmarkWriteKind.Save,
            bookmarkId,
            null,
            0,
            label,
            pageOffset);
        using var linkedLifetime =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _readingPresentationLifetime.Token);
        CancellationToken writeCancellation = linkedLifetime.Token;
        try
        {
            await RunOperationAsync(
                async () =>
                {
                    ComicWriteResult? result =
                        await WriteReadingBookmarkAsync(
                            request,
                            ReadingBookmarkWriteKind.Save,
                            writeToken => reading.SaveBookmarkAsync(
                                request.AssetId,
                                request.SourceVersionId,
                                request.SourceSha256,
                                request.HistoryVersion,
                                new ComicBookmark(
                                    bookmarkId,
                                    presentedPageId,
                                    request.PageOffset,
                                    label),
                                writeToken),
                            writeCancellation);
                    if (result is not null)
                    {
                        await ApplyReadingBookmarkWriteResultAsync(
                            result,
                            request,
                            ReadingBookmarkWriteKind.Save);
                    }
                    else if (!writeCancellation.IsCancellationRequested
                        && IsReadingBookmarkSessionCurrent(request)
                        && !IsReadingPresentedPageCurrent(presented))
                    {
                        SetBookmarkOperationStatus(ErrorMessage(
                            "desktop.bookmark.target_changed"));
                    }
                },
                writeCancellation,
                readingBookmarkOperation: true);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RenameBookmarkAsync(
        CancellationToken cancellationToken)
    {
        if (!CanRenameBookmark()
            || _reading is not ComicReadingService reading
            || AssetId is not Guid assetId
            || Volume is not
                { Status: ComicVolumeStatus.Active } volume
            || _session is not { } session
            || SelectedBookmark is not { } selected)
        {
            return;
        }

        BookmarkOperationStatus = string.Empty;
        ComicBookmark expected = selected.Bookmark;
        string label = RenameBookmarkLabel.Trim();
        var request = new ReadingBookmarkWriteRequest(
            null,
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.HistoryVersion,
            Volatile.Read(ref _loadVersion),
            ReadingBookmarkWriteKind.Rename,
            expected.Id,
            expected,
            Volatile.Read(
                ref _readingBookmarkSelectionVersion),
            label,
            editRevision:
                Volatile.Read(ref _renameBookmarkEditRevision));
        using var linkedLifetime =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _readingPresentationLifetime.Token);
        CancellationToken writeCancellation = linkedLifetime.Token;
        try
        {
            await RunOperationAsync(
                async () =>
                {
                    ComicWriteResult? result =
                        await WriteReadingBookmarkAsync(
                            request,
                            ReadingBookmarkWriteKind.Rename,
                            writeToken => reading.RenameBookmarkAsync(
                                request.AssetId,
                                request.SourceVersionId,
                                request.SourceSha256,
                                request.HistoryVersion,
                                expected,
                                label,
                                writeToken),
                            writeCancellation);
                    if (result is not null)
                    {
                        await ApplyReadingBookmarkWriteResultAsync(
                            result,
                            request,
                            ReadingBookmarkWriteKind.Rename);
                    }
                },
                writeCancellation,
                readingBookmarkOperation: true);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task DeleteBookmarkAsync(
        CancellationToken cancellationToken)
    {
        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            // Reading deletion requires the window-owned confirmation and
            // request identity captured by BeginSelected...
            return;
        }

        if (_reading is null
            || AssetId is not Guid assetId
            || Volume is null
            || SelectedBookmark is null)
        {
            return;
        }

        await RunOperationAsync(
            async () => await ApplyWriteResultAsync(
                await WriteAsync(
                    () => _reading.DeleteBookmarkAsync(
                        assetId,
                        Volume.SourceVersionId,
                        Volume.SourceManifest.SourceSha256,
                        Volume.HistoryVersion,
                        SelectedBookmark.Bookmark.Id,
                        cancellationToken),
                    cancellationToken),
                _strings.Get(UiTextKey.ComicReaderBookmarkDeleted)),
            cancellationToken);
    }

    internal ComicReaderBookmarkDeletePrompt?
        BeginSelectedReadingBookmarkDelete(
            string? volumeDisplayName)
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || !CanDeleteReadingBookmark()
            || _session is not { } session
            || _reading is not ComicReadingService reading
            || AssetId is not Guid assetId
            || Volume is not
                { Status: ComicVolumeStatus.Active } volume
            || SelectedBookmark is not { } selected)
        {
            return null;
        }

        ComicBookmark expected = selected.Bookmark;
        int pageIndex = -1;
        for (int index = 0;
            index < volume.DisplayPageIds.Count;
            index++)
        {
            if (volume.DisplayPageIds[index] == expected.PageId)
            {
                pageIndex = index;
                break;
            }
        }
        if (pageIndex < 0)
            return null;

        var prompt = new ComicReaderBookmarkDeletePrompt(
            Guid.NewGuid(),
            string.IsNullOrWhiteSpace(volumeDisplayName)
                ? _strings.Get(
                    UiTextKey.ComicReaderUnknownVolumeName)
                : volumeDisplayName.Trim(),
            selected.Label,
            pageIndex + 1,
            volume.DisplayPageIds.Count);
        var intent = new ReadingBookmarkDeleteIntent(
            prompt,
            expected,
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.HistoryVersion,
            Volatile.Read(ref _loadVersion),
            Volatile.Read(
                ref _readingBookmarkSelectionVersion));
        lock (_readingBookmarkDeleteSync)
        {
            if (_readingBookmarkDeleteIntent is not null)
                return null;
            _readingBookmarkDeleteIntent = intent;
        }
        return prompt;
    }

    internal async Task CompleteSelectedReadingBookmarkDeleteAsync(
        ComicReaderBookmarkDeletePrompt prompt,
        bool confirmed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ReadingBookmarkDeleteIntent? intent;
        lock (_readingBookmarkDeleteSync)
        {
            if (_readingBookmarkDeleteIntent is not { } current
                || current.Prompt.RequestId != prompt.RequestId)
            {
                return;
            }
            intent = current;
        }

        try
        {
            if (!confirmed)
                return;
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsReadingBookmarkDeleteIntentCurrent(intent))
            {
                SetBookmarkOperationStatus(_strings.Get(
                    UiTextKey.ComicReaderBookmarkDeleteUnavailable));
                return;
            }
            await DeleteReadingBookmarkAsync(
                intent.ExpectedBookmark.Id,
                intent.ExpectedBookmark,
                intent.SelectionVersion,
                cancellationToken);
        }
        finally
        {
            lock (_readingBookmarkDeleteSync)
            {
                if (ReferenceEquals(
                        _readingBookmarkDeleteIntent,
                        intent))
                {
                    _readingBookmarkDeleteIntent = null;
                }
            }
        }
    }

    private bool IsReadingBookmarkDeleteIntentCurrent(
        ReadingBookmarkDeleteIntent intent) =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !_readingPresentationClosing
        && !IsHostStopSealed
        && !_sessionCleanupFailed
        && ReadingWindowActivated
        && intent.LoadVersion == Volatile.Read(ref _loadVersion)
        && intent.SelectionVersion
            == Volatile.Read(
                ref _readingBookmarkSelectionVersion)
        && ReferenceEquals(_session, intent.Session)
        && AssetId == intent.AssetId
        && _reading is ComicReadingService reading
        && reading.Binding.Matches(intent.Binding)
        && Volume is
            { Status: ComicVolumeStatus.Active } volume
        && volume.AssetId == intent.AssetId
        && volume.SourceVersionId == intent.SourceVersionId
        && volume.HistoryVersion == intent.HistoryVersion
        && StringComparer.Ordinal.Equals(
            intent.SourceSha256,
            volume.SourceManifest.SourceSha256)
        && SelectedBookmark is { } selected
        && selected.Bookmark == intent.ExpectedBookmark
        && volume.Bookmarks.Contains(intent.ExpectedBookmark)
        && volume.DisplayPageIds.Contains(
            intent.ExpectedBookmark.PageId);

    private async Task DeleteReadingBookmarkAsync(
        Guid bookmarkId,
        ComicBookmark expectedBookmark,
        long selectionVersion,
        CancellationToken cancellationToken)
    {
        BookmarkOperationStatus = string.Empty;
        if (_reading is not ComicReadingService reading
            || AssetId is not Guid assetId
            || Volume is not
                { Status: ComicVolumeStatus.Active } volume
            || _session is not { } session)
        {
            return;
        }

        var request = new ReadingBookmarkWriteRequest(
            null,
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.HistoryVersion,
            Volatile.Read(ref _loadVersion),
            ReadingBookmarkWriteKind.Delete,
            bookmarkId,
            expectedBookmark,
            selectionVersion,
            null);
        using var linkedLifetime =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _readingPresentationLifetime.Token);
        CancellationToken writeCancellation = linkedLifetime.Token;
        try
        {
            await RunOperationAsync(
                async () =>
                {
                    ComicWriteResult? result =
                        await WriteReadingBookmarkAsync(
                            request,
                            ReadingBookmarkWriteKind.Delete,
                            writeToken => reading.DeleteBookmarkAsync(
                                request.AssetId,
                                request.SourceVersionId,
                                request.SourceSha256,
                                request.HistoryVersion,
                                bookmarkId,
                                writeToken),
                            writeCancellation);
                    if (result is not null)
                    {
                        await ApplyReadingBookmarkWriteResultAsync(
                            result,
                            request,
                            ReadingBookmarkWriteKind.Delete);
                    }
                },
                writeCancellation,
                readingBookmarkOperation: true);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task GoToBookmarkAsync(CancellationToken cancellationToken)
    {
        if (SelectedBookmark is null
            || Volume?.Status != ComicVolumeStatus.Active)
        {
            return;
        }

        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            ComicBookmark selectedBookmark =
                SelectedBookmark.Bookmark;
            await GoToReadingBookmarkAsync(
                selectedBookmark,
                cancellationToken);
            return;
        }

        long version = Volatile.Read(ref _loadVersion);
        await RunOperationAsync(
            async () => await NavigateToPageAsync(
                pageId: SelectedBookmark.Bookmark.PageId,
                persistProgress: true,
                version: version,
                isCurrent: null,
                cancellationToken: cancellationToken),
            cancellationToken);
    }

    private async Task GoToReadingBookmarkAsync(
        ComicBookmark bookmark,
        CancellationToken cancellationToken)
    {
        if (_reading is not ComicReadingService reading
            || AssetId is not Guid assetId
            || Volume is not
                { Status: ComicVolumeStatus.Active } volume
            || _session is not { } session)
        {
            return;
        }

        long loadVersion = Volatile.Read(ref _loadVersion);
        var navigation = new ReadingPageNavigationRequest(
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.OrderVersion);
        try
        {
            await RunOperationAsync(
                async () => await GoToReadingBookmarkCoreAsync(
                    navigation,
                    loadVersion,
                    bookmark,
                    cancellationToken),
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task GoToReadingBookmarkCoreAsync(
        ReadingPageNavigationRequest navigation,
        long loadVersion,
        ComicBookmark bookmark,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        bool IsCurrentNavigation() =>
            IsReadingPageNavigationRequestCurrent(navigation)
            && Volume is { } currentVolume
            && currentVolume.Bookmarks.Contains(bookmark)
            && (isCurrent?.Invoke() ?? true);
        if (!IsCurrentNavigation())
        {
            return;
        }

        await NavigateToPageAsync(
            bookmark.PageId,
            persistProgress: true,
            loadVersion,
            isCurrent: IsCurrentNavigation,
            cancellationToken,
            targetPageOffset:
                IsSinglePageReading
                || IsContinuousPageReading
                ? ReadingPageViewportPosition.ClampNormalized(
                    bookmark.PageOffset)
                : null);
    }

    private async Task GoToPreviousBookmarkAsync(
        CancellationToken cancellationToken) =>
        await GoToAdjacentReadingBookmarkAsync(
            forward: false,
            cancellationToken);

    private async Task GoToNextBookmarkAsync(
        CancellationToken cancellationToken) =>
        await GoToAdjacentReadingBookmarkAsync(
            forward: true,
            cancellationToken);

    private async Task GoToAdjacentReadingBookmarkAsync(
        bool forward,
        CancellationToken cancellationToken)
    {
        if (!TryCaptureReadingBookmarkNavigation(
                forward,
                out ReadingBookmarkAdjacentNavigationRequest? request)
            || request is null)
        {
            return;
        }

        await RunOperationAsync(
            async () =>
            {
                if (!IsReadingBookmarkNavigationRequestCurrent(request))
                {
                    return;
                }

                ComicBookmarkItemViewModel target = request.TargetRow;
                SelectedBookmark = target;
                long committedSelectionVersion =
                    Volatile.Read(
                        ref _readingBookmarkSelectionVersion);
                long committedEditRevision =
                    Volatile.Read(ref _renameBookmarkEditRevision);
                if (request.SelectionVersion == long.MaxValue
                    || committedSelectionVersion
                        != request.SelectionVersion + 1
                    || committedEditRevision != request.EditRevision
                    || !ReferenceEquals(SelectedBookmark, target)
                    || !FilteredBookmarks.Any(item =>
                        ReferenceEquals(item, target)))
                {
                    return;
                }

                if (!IsReadingBookmarkNavigationTargetCurrent(
                        request,
                        committedSelectionVersion,
                        committedEditRevision))
                {
                    return;
                }

                ReadingBookmarkNavigationTargetSelected?.Invoke(this, target);
                if (!IsReadingBookmarkNavigationTargetCurrent(
                        request,
                        committedSelectionVersion,
                        committedEditRevision))
                {
                    return;
                }
                await GoToReadingBookmarkCoreAsync(
                    request.Navigation,
                    request.LoadVersion,
                    target.Bookmark,
                    cancellationToken,
                    () => IsReadingBookmarkNavigationTargetCurrent(
                        request,
                        committedSelectionVersion,
                        committedEditRevision));
            },
            cancellationToken);
    }

    private bool CanGoToPreviousBookmark() =>
        CanNavigateReadingBookmark(forward: false);

    private bool CanGoToNextBookmark() =>
        CanNavigateReadingBookmark(forward: true);

    private bool CanNavigateReadingBookmark(bool forward) =>
        CanNavigateReadingBookmarksBase()
        && TryFindAdjacentVisibleReadingBookmark(forward, out _);

    private bool CanNavigateReadingBookmarksBase() =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !IsBusy
        && !IsReadingSurfaceUnavailable
        && !_sessionCleanupFailed
        && _session is not null
        && Volume is { Status: ComicVolumeStatus.Active };

    private bool TryCaptureReadingBookmarkNavigation(
        bool forward,
        out ReadingBookmarkAdjacentNavigationRequest? request)
    {
        request = null;
        if (!CanNavigateReadingBookmarksBase()
            || !TryFindAdjacentVisibleReadingBookmark(
                forward,
                out ComicBookmarkItemViewModel? target)
            || target is null
            || _reading is not ComicReadingService reading
            || AssetId is not Guid assetId
            || Volume is not
                { Status: ComicVolumeStatus.Active } volume
            || _session is not { } session)
        {
            return false;
        }

        var navigation = new ReadingPageNavigationRequest(
            session,
            reading.Binding,
            assetId,
            volume.SourceVersionId,
            volume.SourceManifest.SourceSha256,
            volume.OrderVersion);
        request = new ReadingBookmarkAdjacentNavigationRequest(
            navigation,
            Volatile.Read(ref _loadVersion),
            Volatile.Read(ref _readingBookmarkSelectionVersion),
            Volatile.Read(ref _readingBookmarkProjectionVersion),
            Volatile.Read(ref _renameBookmarkEditRevision),
            SelectedBookmark,
            target);
        return true;
    }

    private bool IsReadingBookmarkNavigationRequestCurrent(
        ReadingBookmarkAdjacentNavigationRequest request) =>
        request.LoadVersion == Volatile.Read(ref _loadVersion)
        && request.SelectionVersion
            == Volatile.Read(ref _readingBookmarkSelectionVersion)
        && request.ProjectionVersion
            == Volatile.Read(ref _readingBookmarkProjectionVersion)
        && request.EditRevision
            == Volatile.Read(ref _renameBookmarkEditRevision)
        && ReferenceEquals(SelectedBookmark, request.OriginalSelection)
        && !HasActualBookmarkRenameDraft()
        && IsReadingPageNavigationRequestCurrent(request.Navigation)
        && FilteredBookmarks.Any(item =>
            ReferenceEquals(item, request.TargetRow))
        && GetNavigableVisibleReadingBookmarks().Any(item =>
            ReferenceEquals(item, request.TargetRow));

    private bool IsReadingBookmarkNavigationTargetCurrent(
        ReadingBookmarkAdjacentNavigationRequest request,
        long committedSelectionVersion,
        long committedEditRevision) =>
        request.LoadVersion == Volatile.Read(ref _loadVersion)
        && request.ProjectionVersion
            == Volatile.Read(ref _readingBookmarkProjectionVersion)
        && committedSelectionVersion
            == Volatile.Read(ref _readingBookmarkSelectionVersion)
        && committedEditRevision
            == Volatile.Read(ref _renameBookmarkEditRevision)
        && !HasActualBookmarkRenameDraft()
        && ReferenceEquals(SelectedBookmark, request.TargetRow)
        && FilteredBookmarks.Any(item =>
            ReferenceEquals(item, request.TargetRow))
        && GetNavigableVisibleReadingBookmarks().Any(item =>
            ReferenceEquals(item, request.TargetRow));

    private bool TryFindAdjacentVisibleReadingBookmark(
        bool forward,
        out ComicBookmarkItemViewModel? target)
    {
        target = null;
        if (HasActualBookmarkRenameDraft())
        {
            return false;
        }

        ComicBookmarkItemViewModel[] bookmarks =
            GetNavigableVisibleReadingBookmarks();
        if (bookmarks.Length == 0)
        {
            return false;
        }
        if (SelectedBookmark is null)
        {
            target = forward ? bookmarks[0] : bookmarks[^1];
            return true;
        }

        int index = Array.FindIndex(
            bookmarks,
            item => ReferenceEquals(item, SelectedBookmark));
        if (index < 0)
        {
            return false;
        }
        int targetIndex = index + (forward ? 1 : -1);
        if (targetIndex < 0 || targetIndex >= bookmarks.Length)
        {
            return false;
        }
        target = bookmarks[targetIndex];
        return true;
    }

    private ComicBookmarkItemViewModel[]
        GetNavigableVisibleReadingBookmarks()
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || Volume is not
                { Status: ComicVolumeStatus.Active } volume)
        {
            return [];
        }
        HashSet<ComicBookmark> authoritativeBookmarks =
            volume.Bookmarks.ToHashSet();
        HashSet<Guid> displayPageIds =
            volume.DisplayPageIds.ToHashSet();
        return FilteredBookmarks
            .Where(item =>
                item.PageNumber is not null
                && item.HasValidPageOffset
                && authoritativeBookmarks.Contains(item.Bookmark)
                && displayPageIds.Contains(item.Bookmark.PageId))
            .ToArray();
    }

    private bool HasActualBookmarkRenameDraft()
    {
        if (_sessionMode != ComicReaderSessionMode.Reading
            || !_renameBookmarkDraftWasUserEdited)
        {
            return false;
        }
        string draft = RenameBookmarkLabel.Trim();
        if (SelectedBookmark is not { } selected)
        {
            return draft.Length > 0;
        }
        string saved = selected.Bookmark.Label ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(saved))
        {
            return !StringComparer.Ordinal.Equals(draft, saved);
        }
        return draft.Length > 0;
    }

    private bool CanUseCurrentPage() =>
        CurrentPageId is not null
        && (_sessionMode == ComicReaderSessionMode.Reading
            ? CanSaveReadingBookmark()
            : CanMutateOrder());

    private bool CanDeleteBookmark() =>
        SelectedBookmark is not null
        && (_sessionMode == ComicReaderSessionMode.Reading
            ? CanDeleteReadingBookmark()
            : CanMutateOrder());

    private bool CanRenameBookmark()
    {
        if (!CanDeleteReadingBookmark()
            || SelectedBookmark is not { } selected
            || Volume is not { } volume
            || !volume.DisplayPageIds.Contains(selected.Bookmark.PageId))
        {
            return false;
        }

        string label = RenameBookmarkLabel.Trim();
        return label.Length is > 0 and <= 256
            && !StringComparer.Ordinal.Equals(
                label,
                selected.Bookmark.Label);
    }

    private bool CanOpenBookmark() =>
        !IsBusy
        && !IsReadingSurfaceUnavailable
        && !_sessionCleanupFailed
        && _session is not null
        && Volume?.Status == ComicVolumeStatus.Active
        && SelectedBookmark is not null;

    private bool CanSaveReadingBookmark()
    {
        ReadingPresentationRequest? presented;
        lock (_readingPresentationSync)
        {
            presented = _presentedReadingPage;
        }

        return !IsBusy
            && presented is not null
            && presented.CanCommit
            && IsReadingPresentedPageCurrent(presented);
    }

    private bool CanDeleteReadingBookmark() =>
        !IsBusy
        && !_readingPresentationClosing
        && !IsHostStopSealed
        && !_sessionCleanupFailed
        && ReadingWindowActivated
        && _session is not null
        && Volume is
            { Status: ComicVolumeStatus.Active } volume
        && SelectedBookmark is { } selected
        && volume.Bookmarks.Any(
            bookmark => bookmark.Id
                == selected.Bookmark.Id);

    private void SetBookmarkOperationStatus(string message)
    {
        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            BookmarkOperationStatus = message;
        }
        else
        {
            StatusMessage = message;
        }
    }

    private void SetOperationStatus(
        bool readingBookmarkOperation,
        string message)
    {
        if (readingBookmarkOperation)
        {
            if (IsReadingSurfaceUnavailable)
            {
                return;
            }

            SetBookmarkOperationStatus(message);
        }
        else
        {
            StatusMessage = message;
        }
    }

    private async Task<ComicWriteResult?> WriteReadingBookmarkAsync(
        ReadingBookmarkWriteRequest request,
        ReadingBookmarkWriteKind kind,
        Func<CancellationToken, Task<ComicWriteResult>> write,
        CancellationToken cancellationToken)
    {
        if (!IsReadingBookmarkSessionCurrent(request))
        {
            return null;
        }

        IAsyncDisposable? admission = null;
        try
        {
            admission = await AcquireWriteAdmissionAsync(
                cancellationToken);
            await using IMediaOperationLease? lease =
                _uiWrites?.Begin(cancellationToken);
            CancellationToken writeToken =
                lease?.CancellationToken ?? cancellationToken;
            if (writeToken.IsCancellationRequested
                || !IsReadingBookmarkSessionCurrent(request)
                || Volume is not { } volume)
            {
                return null;
            }

            if (volume.HistoryVersion != request.HistoryVersion)
            {
                return new ComicWriteResult(
                    ComicWriteStatus.VersionConflict,
                    volume);
            }

            if (kind == ReadingBookmarkWriteKind.Save)
            {
                if (request.PresentedPage is not { } presented
                    || !IsReadingPresentedPageCurrent(presented))
                {
                    return null;
                }
            }
            else if (!volume.Bookmarks.Any(
                bookmark => bookmark.Id == request.BookmarkId))
            {
                return new ComicWriteResult(
                    ComicWriteStatus.NotFound,
                    volume);
            }
            else if (kind is
                    ReadingBookmarkWriteKind.Rename
                    or ReadingBookmarkWriteKind.Delete
                && (request.ExpectedBookmark is not { } expected
                    || volume.Bookmarks.Single(
                        bookmark => bookmark.Id
                            == request.BookmarkId)
                        != expected))
            {
                return new ComicWriteResult(
                    ComicWriteStatus.VersionConflict,
                    volume);
            }

            return await write(writeToken);
        }
        finally
        {
            if (admission is not null)
            {
                await admission.DisposeAsync();
            }
        }
    }

    private async Task ApplyReadingBookmarkWriteResultAsync(
        ComicWriteResult result,
        ReadingBookmarkWriteRequest request,
        ReadingBookmarkWriteKind kind)
    {
        if (!IsReadingBookmarkSessionCurrent(request))
        {
            return;
        }

        if (kind == ReadingBookmarkWriteKind.Save
            && (request.PresentedPage is not { } presented
                || !IsReadingPresentedPageCurrent(presented)))
        {
            return;
        }

        if (result.State is { } changed
            && Volume is { } sourceCurrent
            && !HasSameSourceIdentity(sourceCurrent, changed))
        {
            StatusMessage =
                _strings.Get(UiTextKey.ComicReaderNeedsReconcile);
            _lastCommittedReadingVolume = null;
            InvalidateEditorTarget();
            await CloseSessionAsync();
            CurrentPageImage = null;
            return;
        }

        if (!result.Applied)
        {
            bool closeSession =
                result.Status is
                    ComicWriteStatus.SourceChanged or
                    ComicWriteStatus.NeedsReconcile;
            bool orderChanged = false;
            if (!closeSession
                && result.State is { } authoritative
                && Volume is { } conflictCurrent
                && HasSameSourceIdentity(
                    conflictCurrent,
                    authoritative)
                && authoritative.Status
                    == ComicVolumeStatus.Active
                && authoritative.HistoryVersion
                    > conflictCurrent.HistoryVersion
                && authoritative.Bookmarks.Count
                    == authoritative.Bookmarks
                        .Select(bookmark => bookmark.Id)
                        .Distinct()
                        .Count())
            {
                orderChanged =
                    authoritative.OrderVersion
                        != conflictCurrent.OrderVersion
                    || !authoritative.DisplayPageIds.SequenceEqual(
                        conflictCurrent.DisplayPageIds);
                if (!orderChanged)
                {
                    ProjectReadingBookmarkState(
                        conflictCurrent,
                        authoritative);
                }
            }

            SetBookmarkOperationStatus(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ComicReaderWriteFailedFormat),
                result.Status));
            if (orderChanged)
            {
                SetBookmarkOperationStatus(_strings.Get(
                    UiTextKey.ComicReaderBookmarkReopenRequired));
            }
            if (closeSession)
            {
                _lastCommittedReadingVolume = null;
                InvalidateEditorTarget();
                await CloseSessionAsync();
                CurrentPageImage = null;
            }

            return;
        }

        if (Volume is not { } volume
            || result.State is not { } written
            || volume.HistoryVersion != request.HistoryVersion
            || request.HistoryVersion == long.MaxValue
            || written.HistoryVersion != request.HistoryVersion + 1
            || !HasSameSourceIdentity(volume, written)
            || !BookmarkWriteStateMatches(
                volume,
                written,
                request,
                kind))
        {
            SetBookmarkOperationStatus(ErrorMessage(
                "desktop.bookmark.state_mismatch"));
            return;
        }

        if (kind == ReadingBookmarkWriteKind.Rename
            && IsSubmittedRenameDraftCurrent(request))
        {
            _renameBookmarkDraftWasUserEdited = false;
        }
        ProjectReadingBookmarkState(volume, written);
        SetBookmarkOperationStatus(_strings.Get(
            kind switch
            {
                ReadingBookmarkWriteKind.Save =>
                    UiTextKey.ComicReaderBookmarkSaved,
                ReadingBookmarkWriteKind.Rename =>
                    UiTextKey.ComicReaderBookmarkRenamed,
                _ => UiTextKey.ComicReaderBookmarkDeleted
            }));
    }

    private bool IsSubmittedRenameDraftCurrent(
        ReadingBookmarkWriteRequest request) =>
        SelectedBookmark is { } selected
        && selected.Bookmark.Id == request.BookmarkId
        && request.SelectionVersion
            == Volatile.Read(
                ref _readingBookmarkSelectionVersion)
        && request.EditRevision
            == Volatile.Read(ref _renameBookmarkEditRevision)
        && StringComparer.Ordinal.Equals(
            RenameBookmarkLabel.Trim(),
            request.Label);

    private void ProjectReadingBookmarkState(
        ComicVolumeState current,
        ComicVolumeState authoritative)
    {
        SetVolume(new ComicVolumeState(
            current.AssetId,
            current.LibraryRelativePath,
            current.SourceManifest,
            current.OrderKind,
            current.DisplayPageIds,
            current.OrderVersion,
            current.Progress,
            current.SourceVersionId,
            authoritative.HistoryVersion,
            current.Status,
            authoritative.Bookmarks,
            current.CurrentOrderSnapshotId,
            current.CanUndo,
            current.CanRedo,
            current.PendingReconciliation));
    }

    private static bool BookmarkWriteStateMatches(
        ComicVolumeState current,
        ComicVolumeState written,
        ReadingBookmarkWriteRequest request,
        ReadingBookmarkWriteKind kind)
    {
        if (written.Status != ComicVolumeStatus.Active
            || written.OrderVersion != current.OrderVersion
            || !written.DisplayPageIds.SequenceEqual(
                current.DisplayPageIds)
            || written.Bookmarks.Count
                != written.Bookmarks
                    .Select(bookmark => bookmark.Id)
                    .Distinct()
                    .Count()
            || current.Bookmarks.Count
                != current.Bookmarks
                    .Select(bookmark => bookmark.Id)
                    .Distinct()
                    .Count())
        {
            return false;
        }

        ComicBookmark[] added = written.Bookmarks
            .Except(current.Bookmarks)
            .ToArray();
        ComicBookmark[] removed = current.Bookmarks
            .Except(written.Bookmarks)
            .ToArray();
        if (kind == ReadingBookmarkWriteKind.Delete)
        {
            return written.Bookmarks.Count
                    == current.Bookmarks.Count - 1
                && added.Length == 0
                && removed.Length == 1
                && removed[0].Id == request.BookmarkId;
        }

        if (kind == ReadingBookmarkWriteKind.Rename)
        {
            ComicBookmark? expected = request.ExpectedBookmark;
            ComicBookmark? currentMark = expected is null
                ? null
                : current.Bookmarks.SingleOrDefault(
                    bookmark => bookmark.Id == expected.Id);
            ComicBookmark? writtenMark = currentMark is null
                ? null
                : written.Bookmarks.SingleOrDefault(
                    bookmark => bookmark.Id == currentMark.Id);
            return expected is not null
                && currentMark is not null
                && writtenMark is not null
                && currentMark == expected
                && currentMark.PageId == writtenMark.PageId
                && currentMark.PageOffset == writtenMark.PageOffset
                && StringComparer.Ordinal.Equals(
                    writtenMark.Label,
                    request.Label)
                && current.Bookmarks.Count
                    == written.Bookmarks.Count
                && current.Bookmarks
                    .Where(bookmark => bookmark.Id != currentMark.Id)
                    .SequenceEqual(
                        written.Bookmarks.Where(
                            bookmark => bookmark.Id != currentMark.Id));
        }

        return written.Bookmarks.Count
                == current.Bookmarks.Count + 1
            && removed.Length == 0
            && added.Length == 1
            && added[0].Id == request.BookmarkId
            && request.PresentedPage is { } presented
            && added[0].PageId == presented.PageId
            && added[0].PageOffset == request.PageOffset
            && StringComparer.Ordinal.Equals(
                added[0].Label,
                request.Label);
    }

    private bool IsReadingBookmarkSessionCurrent(
        ReadingBookmarkWriteRequest request) =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !_readingPresentationClosing
        && !IsHostStopSealed
        && !_sessionCleanupFailed
        && ReadingWindowActivated
        && request.LoadVersion == Volatile.Read(ref _loadVersion)
        && (request.Kind != ReadingBookmarkWriteKind.Delete
            || request.SelectionVersion
                == Volatile.Read(
                    ref _readingBookmarkSelectionVersion))
        && (request.Kind != ReadingBookmarkWriteKind.Delete
            || SelectedBookmark is { } selected
            && selected.Bookmark.Id == request.BookmarkId)
        && ReferenceEquals(_session, request.Session)
        && AssetId == request.AssetId
        && _reading is ComicReadingService reading
        && reading.Binding.Matches(request.Binding)
        && Volume is
            { Status: ComicVolumeStatus.Active } volume
        && volume.AssetId == request.AssetId
        && volume.SourceVersionId == request.SourceVersionId
        && StringComparer.Ordinal.Equals(
            request.SourceSha256,
            volume.SourceManifest.SourceSha256);

    private bool IsReadingPresentedPageCurrent(
        ReadingPresentationRequest request)
    {
        bool tokenCurrent;
        lock (_readingPresentationSync)
        {
            tokenCurrent = _readingWindowActivated
                && ReferenceEquals(_presentedReadingPage, request);
        }

        return request.ImageOpened
            && request.PresentationGeneration
                == CurrentReadingPresentationGeneration
            && Volume?.Status == ComicVolumeStatus.Active
            && CurrentPageId == request.PageId
            && ReferenceEquals(CurrentPageImage, request.Image)
            && IsReadingWriteOwnerCurrent(request)
            && tokenCurrent;
    }

    private bool ReadingWindowActivated
    {
        get
        {
            lock (_readingPresentationSync)
            {
                return _readingWindowActivated;
            }
        }
    }

    private async Task UseNaturalReconciliationAsync(
        CancellationToken cancellationToken) =>
        await ResolveReconciliationAsync(
            ComicResolveMode.UseNaturalOrder,
            cancellationToken);

    private async Task UseSourceReconciliationAsync(
        CancellationToken cancellationToken) =>
        await ResolveReconciliationAsync(
            ComicResolveMode.UseSourceOrder,
            cancellationToken);

    private async Task MapPreviousReconciliationAsync(
        CancellationToken cancellationToken)
    {
        if (RejectIfSessionCleanupFailed())
        {
            return;
        }

        if (ReconciliationMappings.Any(row =>
                !row.IsAccepted || row.SelectedPageId is null))
        {
            StatusMessage = _strings.Get(
                UiTextKey.ComicReaderMappingIncomplete);
            return;
        }

        await ResolveReconciliationAsync(
            ComicResolveMode.MapPreviousOrder,
            cancellationToken);
    }

    private async Task RejectReconciliationAsync(
        CancellationToken cancellationToken) =>
        await ResolveReconciliationAsync(
            ComicResolveMode.Reject,
            cancellationToken);

    private async Task ResolveReconciliationAsync(
        ComicResolveMode mode,
        CancellationToken cancellationToken)
    {
        if (_reading is null
            || AssetId is not Guid assetId
            || Volume?.PendingReconciliation is not
                ComicReconciliationFacts reconciliation)
        {
            return;
        }

        bool needsMappings =
            mode == ComicResolveMode.MapPreviousOrder
            || (mode != ComicResolveMode.Reject
                && (TransferProgress || TransferBookmarks));
        ComicMappingDecision[] decisions = needsMappings
            ? ReconciliationMappings.Select(row =>
                new ComicMappingDecision(
                    row.Fact.PreviousPageId,
                    row.SelectedPageId,
                    row.IsAccepted && row.SelectedPageId is not null))
                .ToArray()
            : [];
        var request = new ComicResolveRequest(
            reconciliation.Id,
            reconciliation.PreviousSourceVersionId,
            reconciliation.CurrentSourceVersionId,
            Volume.SourceManifest.SourceSha256,
            reconciliation.DecisionVersion,
            Volume.OrderVersion,
            Volume.Progress.Version,
            Volume.HistoryVersion,
            mode,
            decisions,
            mode != ComicResolveMode.Reject && TransferProgress,
            mode != ComicResolveMode.Reject && TransferBookmarks,
            needsMappings && ConfirmWeakMappings);

        await RunOperationAsync(
            async () =>
            {
                ComicWriteResult result =
                    await WriteAsync(
                        () => _reading.ResolveReconciliationAsync(
                            assetId,
                            request,
                            cancellationToken),
                        cancellationToken);
                if (!result.Applied)
                {
                    await ApplyWriteResultAsync(result, string.Empty);
                    return;
                }

                if (Volume is { } expectedVolume
                    && !HasSameSourceIdentity(
                        expectedVolume,
                        result.State!))
                {
                    StatusMessage =
                        _strings.Get(UiTextKey.ComicReaderNeedsReconcile);
                    await CloseSessionAsync();
                    return;
                }

                SetVolume(result.State!);
                if (result.State!.Status == ComicVolumeStatus.Active)
                {
                    long version = Interlocked.Increment(
                        ref _loadVersion);
                    await OpenSessionAsync(
                        version,
                        null,
                        cancellationToken);
                    if (RejectIfSessionCleanupFailed())
                    {
                        return;
                    }
                }
                StatusMessage = _strings.Get(
                    mode == ComicResolveMode.Reject
                        ? UiTextKey.ComicReaderReconciliationRejected
                        : UiTextKey.ComicReaderReconciliationApplied);
            },
            cancellationToken);
    }

    private bool CanResolveReconciliation() =>
        _sessionMode != ComicReaderSessionMode.Reading
        && !IsBusy
        && !_sessionCleanupFailed
        && Volume?.Status == ComicVolumeStatus.NeedsReconcile
        && Volume.PendingReconciliation is not null;

    private async Task LoadMoreMappingCandidatesAsync(
        CancellationToken cancellationToken)
    {
        if (_reading is null
            || AssetId is not Guid assetId
            || Volume?.PendingReconciliation is not
                ComicReconciliationFacts reconciliation)
        {
            return;
        }

        await RunOperationAsync(
            async () =>
            {
                ComicMappingReviewItemViewModel[] pendingRows =
                    ReconciliationMappings
                        .Where(row => row.CanLoadMoreCandidates)
                        .ToArray();
                foreach (ComicMappingReviewItemViewModel row in pendingRows)
                {
                    ComicCandidatePage page =
                        await _reading.LoadMappingCandidatesAsync(
                            assetId,
                            reconciliation.Id,
                            row.Fact.PreviousPageId,
                            row.Candidates.Count,
                            MappingCandidatePageSize,
                            cancellationToken);
                    row.MergeCandidatePage(page);
                }
            },
            cancellationToken);
    }

    private bool CanLoadMoreMappingCandidates() =>
        _sessionMode != ComicReaderSessionMode.Reading
        && !IsBusy
        && !_sessionCleanupFailed
        && _reading is not null
        && AssetId is not null
        && Volume?.Status == ComicVolumeStatus.NeedsReconcile
        && Volume.PendingReconciliation is not null
        && ReconciliationMappings.Any(row => row.CanLoadMoreCandidates);

    private async Task RunOperationAsync(
        Func<Task> operation,
        CancellationToken cancellationToken,
        bool readingBookmarkOperation = false)
    {
        long version = Volatile.Read(ref _loadVersion);
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            IsBusy = true;
            if (RejectIfSessionCleanupFailed())
            {
                return;
            }

            if (!IsCurrent(version, isCurrent: null))
            {
                return;
            }

            await operation();
        }
        catch (OperationCanceledException)
        {
            if (!_sessionCleanupFailed
                && IsCurrent(version, isCurrent: null))
            {
                SetOperationStatus(
                    readingBookmarkOperation,
                    readingBookmarkOperation
                        ? ErrorMessage(
                            "desktop.bookmark.write_unconfirmed")
                        : _strings.Get(
                            UiTextKey.ComicReaderOperationCancelled));
            }
        }
        catch (ComicException error)
        {
            if (!_sessionCleanupFailed
                && IsCurrent(version, isCurrent: null))
            {
                SetOperationStatus(
                    readingBookmarkOperation,
                    ErrorMessage(error.Code));
            }
        }
        catch (ComicReaderWriteOwnershipConflictException)
        {
            if (!_sessionCleanupFailed
                && IsCurrent(version, isCurrent: null))
            {
                SetOperationStatus(
                    readingBookmarkOperation,
                    _strings.Get(
                        UiTextKey.ComicReaderWriterUnavailable));
            }
        }
        catch (MediaOperationRejectedException)
        {
            if (!_sessionCleanupFailed
                && IsCurrent(version, isCurrent: null))
            {
                SetOperationStatus(
                    readingBookmarkOperation,
                    ErrorMessage("desktop.ui_writes_stopped"));
            }
        }
        catch (Exception)
        {
            if (!_sessionCleanupFailed
                && IsCurrent(version, isCurrent: null))
            {
                SetOperationStatus(
                    readingBookmarkOperation,
                    readingBookmarkOperation
                        ? ErrorMessage(
                            "desktop.bookmark.write_unconfirmed")
                        : _strings.Get(
                            UiTextKey.ComicReaderOperationFailed));
            }
        }
        finally
        {
            IsBusy = false;
            _operationGate.Release();
            NotifyCommandStates();
        }
    }

    private async Task ApplyWriteResultAsync(
        ComicWriteResult result,
        string successMessage)
    {
        if (RejectIfSessionCleanupFailed())
        {
            return;
        }

        if (result.State is not null)
        {
            if (Volume is { } expectedVolume
                && !HasSameSourceIdentity(expectedVolume, result.State))
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ComicReaderNeedsReconcile);
                InvalidateEditorTarget();
                await CloseSessionAsync();
                CurrentPageImage = null;
                return;
            }

            SetVolume(result.State);
        }

        if (!result.Applied)
        {
            StatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ComicReaderWriteFailedFormat),
                result.Status);
            if (result.Status is
                ComicWriteStatus.SourceChanged or
                ComicWriteStatus.NeedsReconcile)
            {
                _lastCommittedReadingVolume = null;
                InvalidateEditorTarget();
                await CloseSessionAsync();
                CurrentPageImage = null;
            }

            return;
        }

        if (!string.IsNullOrEmpty(successMessage))
        {
            StatusMessage = successMessage;
        }
    }

    private void QueueReadingPresentation(
        ReadingPresentationRequest request)
    {
        if (IsContinuousPageReading)
        {
            InvalidateContinuousBookmarkViewportOffset();
        }
        bool queued = false;
        lock (_readingPresentationSync)
        {
            if (_readingPresentationClosing)
            {
                return;
            }

            request.PresentationGeneration = Interlocked.Increment(
                ref _currentReadingPresentationGeneration);
            _pendingReadingPresentation = request;
            _presentedReadingPage = null;
            queued = true;
        }

        if (queued)
        {
            BookmarkOperationStatus = string.Empty;
            StatusMessage =
                _strings.Get(UiTextKey.ComicReaderPageWaitingForDisplay);
            SaveBookmarkCommand.NotifyCanExecuteChanged();
        }

        ScheduleReadingPresentationCommit();
    }

    private void ScheduleReadingPresentationCommit()
    {
        ReadingPresentationRequest? request = null;
        lock (_readingPresentationSync)
        {
            if (_readingPresentationClosing
                || _readingPresentationCommitScheduled
                || !_readingWindowActivated
                || _pendingReadingPresentation is not
                    {
                        ImageOpened: true,
                        ViewportPositionSettled: true,
                        ViewportRestoreFailed: false
                    } pending)
            {
                return;
            }

            _pendingReadingPresentation = null;
            _readingPresentationCommitScheduled = true;
            pending.InitialCommitQueued = true;
            request = pending;
        }

        Task operation = CommitReadingPresentationAsync(request);
        lock (_readingPresentationSync)
        {
            _activeReadingPresentationWrites.Add(operation);
        }

        _ = ObserveReadingPresentationAsync(operation);
    }

    private async Task ObserveReadingPresentationAsync(Task operation)
    {
        try
        {
            await operation;
        }
        finally
        {
            bool scheduleNext;
            bool closeAfter;
            lock (_readingPresentationSync)
            {
                _activeReadingPresentationWrites.Remove(operation);
                _readingPresentationCommitScheduled = false;
                closeAfter = _closeReadingSessionAfterPresentation;
                _closeReadingSessionAfterPresentation = false;
                scheduleNext = !closeAfter
                    && !_readingPresentationClosing
                    && _readingWindowActivated
                    && _pendingReadingPresentation is
                    {
                        ImageOpened: true,
                        ViewportPositionSettled: true,
                        ViewportRestoreFailed: false
                    };
            }

            if (closeAfter)
            {
                await CloseReadingSessionAfterPresentationAsync();
            }
            else if (scheduleNext)
            {
                ScheduleReadingPresentationCommit();
            }
        }
    }

    private async Task CommitReadingPresentationAsync(
        ReadingPresentationRequest request)
    {
        bool acquired = false;
        try
        {
            await _operationGate.WaitAsync(
                _readingPresentationLifetime.Token);
            acquired = true;
            if (RejectIfSessionCleanupFailed())
            {
                return;
            }

            if (!IsReadingPresentationCurrent(request))
            {
                return;
            }

            if (ShouldPreserveExistingReadingProgress(request))
            {
                StatusMessage =
                    _strings.Get(
                        UiTextKey.ComicReaderReadingPositionAlreadyCurrent);
                return;
            }

            ComicWriteResult? result =
                await PersistReadingPresentationAsync(
                    request,
                    _readingPresentationLifetime.Token);
            if (result is null)
            {
                return;
            }

            bool ownerCurrent =
                IsReadingWriteOwnerCurrent(request);
            bool samePage =
                IsReadingPresentationCurrent(request);
            bool identityCurrent =
                IsReadingCommitIdentityCurrent(request);
            ComicVolumeState? referenceVolume =
                Volume ?? _lastCommittedReadingVolume;
            if (identityCurrent
                && referenceVolume is not null
                && result.State is { } changedState
                && !HasSameSourceIdentity(referenceVolume, changedState))
            {
                InvalidateEditorTarget();
                if (samePage)
                {
                    StatusMessage =
                        _strings.Get(UiTextKey.ComicReaderNeedsReconcile);
                }
                lock (_readingPresentationSync)
                {
                    _pendingReadingPresentation = null;
                    _closeReadingSessionAfterPresentation = true;
                }
                return;
            }

            if (identityCurrent
                && referenceVolume is { } currentVolume
                && result.State is { } resultState
                && resultState.AssetId == request.AssetId
                && HasSameSourceIdentity(currentVolume, resultState)
                && resultState.Progress.Version
                    > currentVolume.Progress.Version)
            {
                _lastCommittedReadingVolume = resultState;
            }

            if (ownerCurrent
                && Volume is { } presentationVolume
                && result.State is { } presentedState
                && HasSameSourceIdentity(
                    presentationVolume,
                    presentedState)
                && presentedState.Progress.Version
                    >= presentationVolume.Progress.Version)
            {
                SetVolume(presentedState);
            }

            if (result.Applied)
            {
                if (samePage)
                {
                    StatusMessage =
                        _strings.Get(
                            UiTextKey.ComicReaderProgressSaved);
                }
                return;
            }

            if (samePage)
            {
                StatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.ComicReaderWriteFailedFormat),
                    result.Status);
            }
            if (result.Status is
                ComicWriteStatus.SourceChanged
                or ComicWriteStatus.NeedsReconcile)
            {
                if (ownerCurrent)
                {
                    _lastCommittedReadingVolume = null;
                    InvalidateEditorTarget();
                    if (samePage)
                    {
                        StatusMessage =
                            _strings.Get(
                                UiTextKey.ComicReaderNeedsReconcile);
                    }
                    lock (_readingPresentationSync)
                    {
                        _pendingReadingPresentation = null;
                        _closeReadingSessionAfterPresentation = true;
                    }
                }
            }
        }
        catch (OperationCanceledException)
            when (_readingPresentationLifetime.IsCancellationRequested)
        {
        }
        catch (ComicException error)
        {
            if (IsReadingPresentationPageCurrent(request))
            {
                StatusMessage = ErrorMessage(error.Code);
            }
        }
        catch (ComicReaderWriteOwnershipConflictException)
        {
            if (IsReadingPresentationPageCurrent(request))
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ComicReaderWriterUnavailable);
            }
        }
        catch (MediaOperationRejectedException)
        {
            if (IsReadingPresentationPageCurrent(request))
            {
                StatusMessage = ErrorMessage("desktop.ui_writes_stopped");
            }
        }
        catch
        {
            if (IsReadingPresentationPageCurrent(request))
            {
                StatusMessage =
                    _strings.Get(
                        UiTextKey.ComicReaderReadingPositionNotSaved);
            }
        }
        finally
        {
            if (acquired)
            {
                _operationGate.Release();
            }
        }
    }

    private async Task<ComicWriteResult?>
        PersistClosingReadingPresentationAsync(
            ReadingPresentationRequest? request,
            CancellationToken cancellationToken)
    {
        if (request is null
            || !IsClosingReadingPresentationCurrent(request)
            || ShouldPreserveExistingReadingProgress(request))
        {
            return null;
        }

        try
        {
            ComicWriteResult? result =
                await PersistReadingPresentationAsync(
                    request,
                    cancellationToken,
                    allowClosing: true);
            if (result is not { Applied: true, State: { } state })
            {
                return result;
            }

            _lastCommittedReadingVolume = state;
            if (Volume is { } current
                && HasSameSourceIdentity(current, state)
                && state.Progress.Version
                    >= current.Progress.Version)
            {
                SetVolume(state);
            }
            StatusMessage =
                _strings.Get(UiTextKey.ComicReaderProgressSaved);
            return result;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            StatusMessage =
                _strings.Get(
                    UiTextKey.ComicReaderReadingPositionNotSaved);
        }

        return null;
    }

    private async Task<ComicWriteResult?>
        PersistReadingPresentationAsync(
            ReadingPresentationRequest request,
            CancellationToken cancellationToken,
            bool allowClosing = false)
    {
        if (_reading is not ComicReadingService reading
            || Volume is not { } volume)
        {
            return null;
        }

        IAsyncDisposable? admission = null;
        try
        {
            admission = await AcquireWriteAdmissionAsync(cancellationToken);
            await using IMediaOperationLease? lease =
                _uiWrites?.Begin(cancellationToken);
            CancellationToken writeToken =
                lease?.CancellationToken ?? cancellationToken;
            if (!(allowClosing
                    ? IsClosingReadingPresentationCurrent(request)
                    : IsReadingPresentationCurrent(request))
                || writeToken.IsCancellationRequested)
            {
                return null;
            }

            int index = volume.DisplayPageIds.IndexOf(request.PageId);
            if (index < 0
                || request.Completed
                    != (index == volume.DisplayPageIds.Count - 1))
            {
                return null;
            }

            return await reading.SetProgressAsync(
                request.AssetId,
                request.SourceVersionId,
                request.SourceSha256,
                volume.Progress.Version,
                request.PageId,
                request.PageOffset,
                index == volume.DisplayPageIds.Count - 1,
                writeToken);
        }
        finally
        {
            if (admission is not null)
            {
                await admission.DisposeAsync();
            }
        }
    }

    private bool IsReadingPresentationCurrent(
        ReadingPresentationRequest request) =>
        IsReadingPresentationPageCurrent(request)
        && IsReadingWriteOwnerCurrent(request);

    private bool IsReadingPageNavigationSessionCurrent(
        ReadingPageNavigationRequest request) =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !_readingPresentationClosing
        && !IsHostStopSealed
        && !_sessionCleanupFailed
        && ReferenceEquals(_session, request.Session)
        && AssetId == request.AssetId
        && _reading is ComicReadingService reading
        && reading.Binding.Matches(request.Binding)
        && Volume is { Status: ComicVolumeStatus.Active } volume
        && volume.AssetId == request.AssetId
        && volume.SourceVersionId == request.SourceVersionId
        && StringComparer.Ordinal.Equals(
            request.SourceSha256,
            volume.SourceManifest.SourceSha256);

    private bool IsReadingPageNavigationRequestCurrent(
        ReadingPageNavigationRequest request) =>
        IsReadingPageNavigationSessionCurrent(request)
        && Volume is { } volume
        && volume.OrderVersion == request.OrderVersion;

    private bool IsReadingPresentationPageCurrent(
        ReadingPresentationRequest request) =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !_readingPresentationClosing
        && !IsHostStopSealed
        && !_sessionCleanupFailed
        && request.LoadVersion == Volatile.Read(ref _loadVersion)
        && request.AssetId == AssetId
        && Volume?.AssetId == request.AssetId
        && ReferenceEquals(_session, request.Session)
        && CurrentPageId == request.PageId
        && ReferenceEquals(CurrentPageImage, request.Image);

    private bool IsReadingWriteOwnerCurrent(
        ReadingPresentationRequest request) =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !_readingPresentationClosing
        && !IsHostStopSealed
        && !_sessionCleanupFailed
        && request.LoadVersion == Volatile.Read(ref _loadVersion)
        && request.AssetId == AssetId
        && Volume?.AssetId == request.AssetId
        && ReferenceEquals(_session, request.Session)
        && _reading is ComicReadingService reading
        && reading.Binding.Matches(request.Binding)
        && Volume is { } volume
        && request.SourceVersionId == volume.SourceVersionId
        && StringComparer.Ordinal.Equals(
            request.SourceSha256,
            volume.SourceManifest.SourceSha256);

    private bool IsClosingReadingPresentationCurrent(
        ReadingPresentationRequest request) =>
        _sessionMode == ComicReaderSessionMode.Reading
        && !IsHostStopSealed
        && !_sessionCleanupFailed
        && request.AssetId == AssetId
        && Volume?.AssetId == request.AssetId
        && ReferenceEquals(_session, request.Session)
        && CurrentPageId == request.PageId
        && ReferenceEquals(CurrentPageImage, request.Image)
        && _reading is ComicReadingService reading
        && reading.Binding.Matches(request.Binding)
        && Volume is { } volume
        && request.SourceVersionId == volume.SourceVersionId
        && StringComparer.Ordinal.Equals(
            request.SourceSha256,
            volume.SourceManifest.SourceSha256);

    private bool IsReadingCommitIdentityCurrent(
        ReadingPresentationRequest request) =>
        _sessionMode == ComicReaderSessionMode.Reading
        && request.AssetId == AssetId
        && Volume?.AssetId == request.AssetId
        && ReferenceEquals(_session, request.Session)
        && _reading is ComicReadingService reading
        && reading.Binding.Matches(request.Binding)
        && Volume is { } volume
        && request.SourceVersionId == volume.SourceVersionId
        && StringComparer.Ordinal.Equals(
            request.SourceSha256,
            volume.SourceManifest.SourceSha256);

    private bool ShouldPreserveExistingReadingProgress(
        ReadingPresentationRequest request)
    {
        if (Volume is not { } volume)
        {
            return true;
        }

        return volume.Progress.CurrentPageId == request.PageId
            && Math.Abs(
                volume.Progress.PageOffset - request.PageOffset)
                <= ReadingPageViewportPosition.PositionTolerance;
    }

    private async Task CloseReadingSessionAfterPresentationAsync()
    {
        if (_readingPresentationClosing)
        {
            return;
        }

        try
        {
            await RunOperationAsync(
                async () =>
                {
                    if (_readingPresentationClosing)
                    {
                        return;
                    }

                    if (!await CloseSessionAsync())
                    {
                        return;
                    }

                    CurrentPageImage = null;
                    NotifyNavigation();
                    StatusMessage =
                        _strings.Get(UiTextKey.ComicReaderNeedsReconcile);
                },
                CancellationToken.None);
        }
        catch
        {
            StatusMessage =
                _strings.Get(UiTextKey.ComicReaderOperationFailed);
        }
    }

    private async Task DrainReadingPresentationWritesAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task[] active;
        lock (_readingPresentationSync)
        {
            active = _activeReadingPresentationWrites.ToArray();
        }

        if (active.Length > 0)
        {
            await Task.WhenAll(active).WaitAsync(cancellationToken);
        }
    }

    internal Task WaitForReadingPresentationIdleAsync(
        CancellationToken cancellationToken) =>
        DrainReadingPresentationWritesAsync(cancellationToken);

    private async Task<ComicWriteResult> WriteAsync(
        Func<Task<ComicWriteResult>> write,
        CancellationToken cancellationToken,
        bool acquireWriteAdmission = true)
    {
        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            throw new ComicReaderWriteOwnershipConflictException(
                AssetId ?? Guid.Empty,
                ComicReaderWriteRole.Reader);
        }

        IAsyncDisposable? admission = null;
        try
        {
            if (acquireWriteAdmission)
            {
                admission = await AcquireWriteAdmissionAsync(
                    cancellationToken);
            }

            await using IMediaOperationLease? lease =
                _uiWrites?.Begin(cancellationToken);
            return await write();
        }
        finally
        {
            if (admission is not null)
            {
                await admission.DisposeAsync();
            }
        }
    }

    private async ValueTask<IAsyncDisposable?> AcquireWriteAdmissionAsync(
        CancellationToken cancellationToken)
    {
        if (_writeAdmission is null || AssetId is not Guid assetId)
        {
            return null;
        }

        return await _writeAdmission.BeginWriteAsync(
            assetId,
            _sessionMode switch
            {
                ComicReaderSessionMode.Reading =>
                    ComicReaderWriteRole.Reader,
                ComicReaderSessionMode.Editor =>
                    ComicReaderWriteRole.Editor,
                _ => ComicReaderWriteRole.Inspector
            },
            cancellationToken);
    }

    private static bool HasSameSourceIdentity(
        ComicVolumeState expected,
        ComicVolumeState actual) =>
        expected.AssetId == actual.AssetId
        && expected.SourceKind == actual.SourceKind
        && expected.SourceVersionId == actual.SourceVersionId
        && StringComparer.Ordinal.Equals(
            expected.SourceManifest.SourceSha256,
            actual.SourceManifest.SourceSha256);

    private void SetVolume(ComicVolumeState volume)
    {
        if (RejectIfSessionCleanupFailed())
        {
            return;
        }

        Guid? selectedPageId = SelectedPage?.PageId;
        Guid[] selectedPageIds =
            SelectedPages.Select(page => page.PageId).ToArray();
        ComicVolumeState? previousVolume = Volume;
        Guid? selectedBookmarkId =
            _sessionMode == ComicReaderSessionMode.Reading
                && previousVolume is not null
                && HasSameSourceIdentity(previousVolume, volume)
                ? SelectedBookmark?.Bookmark.Id
                : null;
        Guid? moveTargetPageId = MoveTargetPage?.PageId;
        Guid? currentPageId = CurrentPageId;
        Volume = volume;
        StateLabel = StateMessage(volume.Status);
        _orderText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ComicReaderOrderFormat),
            OrderKindText(volume.OrderKind));
        UpdateTimeSortExplanation(volume.SourceManifest);

        if (!TryReconcilePageRows(previousVolume, volume))
        {
            CancelThumbnailLoads();
            Pages.Clear();
            Dictionary<Guid, ComicContentPage> manifest =
                volume.SourceManifest.Pages.ToDictionary(page => page.PageId);
            for (int index = 0; index < volume.DisplayPageIds.Count; index++)
            {
                ComicContentPage page =
                    manifest[volume.DisplayPageIds[index]];
                Pages.Add(new ComicPageItemViewModel(
                    page.PageId,
                    index + 1,
                    volume.DisplayPageIds.Count,
                    page.SourceOrder,
                    page.RelativePath,
                    _strings));
            }
        }

        _pageRowsSession = _session;
        Bookmarks.Clear();
        Dictionary<Guid, int> bookmarkPageNumbers =
            volume.DisplayPageIds
                .Select((pageId, index) => (pageId, Number: index + 1))
                .ToDictionary(pair => pair.pageId, pair => pair.Number);
        foreach (ComicBookmark bookmark in volume.Bookmarks)
        {
            Bookmarks.Add(new ComicBookmarkItemViewModel(
                bookmark,
                bookmarkPageNumbers.TryGetValue(
                    bookmark.PageId,
                    out int pageNumber)
                        ? pageNumber
                        : null,
                volume.DisplayPageIds.Count,
                _strings,
                showReadingPageOffset:
                    _sessionMode == ComicReaderSessionMode.Reading));
        }
        _readingBookmarkPresentationOrder =
            _sessionMode == ComicReaderSessionMode.Reading
                ? BuildReadingBookmarkOrder(Bookmarks)
                : Array.Empty<ComicBookmarkItemViewModel>();
        ApplyBookmarkFilter(
            _sessionMode == ComicReaderSessionMode.Reading
                ? selectedBookmarkId
                : null);

        ReconciliationMappings.Clear();
        if (volume.PendingReconciliation is { } reconciliation)
        {
            IReadOnlyDictionary<Guid, ComicMappingPageReference>
                previousPages =
                    ComicMappingPageReference.BuildDictionary(
                        reconciliation.Previous.SourceManifest,
                        reconciliation.Previous.DisplayPageIds);
            IReadOnlyDictionary<Guid, ComicMappingPageReference>
                currentPages =
                    ComicMappingPageReference.BuildDictionary(
                        volume.SourceManifest,
                        volume.DisplayPageIds);
            _reconciliationSummary = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ComicReaderReconciliationSummaryFormat),
                reconciliation.Mappings.Count,
                reconciliation.PreviousSourceVersionId.ToString("D"),
                reconciliation.CurrentSourceVersionId.ToString("D"));
            foreach (ComicPageMappingFact mapping in reconciliation.Mappings)
            {
                var row = new ComicMappingReviewItemViewModel(
                    mapping,
                    previousPages.GetValueOrDefault(
                        mapping.PreviousPageId),
                    currentPages,
                    _strings);
                row.RestoreStoredSelection();

                ReconciliationMappings.Add(row);
            }
        }
        else
        {
            _reconciliationSummary = string.Empty;
        }

        ComicPageItemViewModel[] retainedSelection = Pages
            .Where(page => selectedPageIds.Contains(page.PageId))
            .ToArray();
        ComicPageItemViewModel? primary = selectedPageId is Guid selectedId
            ? Pages.FirstOrDefault(page => page.PageId == selectedId)
            : currentPageId is Guid currentId
                ? Pages.FirstOrDefault(page => page.PageId == currentId)
                : null;
        if (retainedSelection.Length == 0 && primary is not null)
        {
            retainedSelection = [primary];
        }

        SetSelectedPages(retainedSelection, primary);
        MoveTargetPage = moveTargetPageId is Guid targetId
            ? Pages.FirstOrDefault(page => page.PageId == targetId)
            : null;
        if (MoveTargetPage is null
            || SelectedPages.Contains(MoveTargetPage))
        {
            MoveTargetPage = Pages.FirstOrDefault(
                page => !SelectedPages.Contains(page));
        }

        OnPropertyChanged(nameof(OrderText));
        OnPropertyChanged(nameof(ReconciliationSummary));
        OnPropertyChanged(nameof(ReaderVisibility));
        OnPropertyChanged(nameof(EditorLaunchVisibility));
        OnPropertyChanged(nameof(ReaderLaunchVisibility));
        OnPropertyChanged(nameof(CanRequestIndependentEditor));
        OnPropertyChanged(nameof(CanRequestIndependentReader));
        OnPropertyChanged(nameof(ReadingActionLabel));
        OnPropertyChanged(nameof(SavedReadingPositionText));
        OnPropertyChanged(nameof(PageRetryVisibility));
        OnPropertyChanged(nameof(ReconciliationVisibility));
        OnPropertyChanged(nameof(CurrentPageId));
        NotifyNavigation();
        NotifyCommandStates();
    }

    private bool TryReconcilePageRows(
        ComicVolumeState? previous,
        ComicVolumeState current)
    {
        if (previous is null
            || _session is null
            || !ReferenceEquals(_pageRowsSession, _session)
            || _sessionCleanupFailed
            || previous.AssetId != current.AssetId
            || previous.SourceVersionId == Guid.Empty
            || previous.SourceVersionId != current.SourceVersionId
            || !string.Equals(
                previous.LibraryRelativePath,
                current.LibraryRelativePath,
                StringComparison.Ordinal)
            || !SameSourceManifest(
                previous.SourceManifest,
                current.SourceManifest)
            || Pages.Count != current.DisplayPageIds.Count)
        {
            return false;
        }

        Dictionary<Guid, ComicPageItemViewModel> byPageId =
            Pages.ToDictionary(page => page.PageId);
        if (byPageId.Count != Pages.Count
            || current.DisplayPageIds.Any(pageId =>
                !byPageId.ContainsKey(pageId)))
        {
            return false;
        }

        int pageCount = current.DisplayPageIds.Count;
        for (int targetIndex = 0;
             targetIndex < pageCount;
             targetIndex++)
        {
            ComicPageItemViewModel page =
                byPageId[current.DisplayPageIds[targetIndex]];
            page.UpdatePosition(targetIndex + 1, pageCount);
            if (ReferenceEquals(Pages[targetIndex], page))
            {
                continue;
            }

            int currentIndex = Pages.IndexOf(page);
            Pages.Move(currentIndex, targetIndex);
        }

        return true;
    }

    private static bool SameSourceManifest(
        ComicSourceManifest previous,
        ComicSourceManifest current) =>
        previous.Kind == current.Kind
        && string.Equals(
            previous.SourceSha256,
            current.SourceSha256,
            StringComparison.Ordinal)
        && previous.SourceLength == current.SourceLength
        && previous.ContentLength == current.ContentLength
        && previous.Pages.SequenceEqual(current.Pages)
        && previous.NaturalPageIds.SequenceEqual(current.NaturalPageIds)
        && previous.PageTimes.Count == current.PageTimes.Count
        && previous.PageTimes.All(pair =>
            current.PageTimes.TryGetValue(
                pair.Key,
                out ComicSourceTimeFacts? currentTime)
            && currentTime == pair.Value);

    private void ClearVolume()
    {
        if (RejectIfSessionCleanupFailed())
        {
            return;
        }

        Volume = null;
        _pageRowsSession = null;
        StateLabel = string.Empty;
        BookmarkOperationStatus = string.Empty;
        lock (_readingPresentationSync)
        {
            _pendingReadingPresentation = null;
            _presentedReadingPage = null;
        }
        CancelThumbnailLoads();
        Pages.Clear();
        CancelContinuousPageLoad();
        ClearContinuousNavigationTarget();
        SelectedPages.Clear();
        Bookmarks.Clear();
        Interlocked.Increment(ref _readingBookmarkProjectionVersion);
        FilteredBookmarks.Clear();
        ReconciliationMappings.Clear();
        SelectedPage = null;
        MoveTargetPage = null;
        SetSelectedBookmarkCore(
            null,
            preserveRenameDraft: false);
        _readingBookmarkPresentationOrder =
            Array.Empty<ComicBookmarkItemViewModel>();
        BookmarkFilterText = string.Empty;
        OnPropertyChanged(nameof(NoMatchingBookmarksVisibility));
        CancelPendingReadingBookmarkDelete();
        CancelCompanionPageLoad();
        _currentPageIndex = -1;
        _currentPageLabel = string.Empty;
        _currentPageIdentity = string.Empty;
        _pageProgressText = string.Empty;
        _orderText = string.Empty;
        _reconciliationSummary = string.Empty;
        TimeSortExplanation = string.Empty;
        UpdateSelectionSummary();
        NotifySelectionVersionChanged();
        OnPropertyChanged(nameof(OrderText));
        OnPropertyChanged(nameof(ReconciliationSummary));
        OnPropertyChanged(nameof(ReaderVisibility));
        OnPropertyChanged(nameof(EditorLaunchVisibility));
        OnPropertyChanged(nameof(CanRequestIndependentEditor));
        OnPropertyChanged(nameof(PageRetryVisibility));
        OnPropertyChanged(nameof(ReconciliationVisibility));
        NotifyNavigation();
    }

    private async Task<bool> CloseSessionAsync(
        CancellationToken cancellationToken = default)
    {
        lock (_readingPresentationSync)
        {
            _pendingReadingPresentation = null;
        }

        Task[] companionLoads;
        lock (_companionPageLoadSync)
        {
            companionLoads = _activeCompanionPageLoads.ToArray();
        }

        Task[] continuousLoads;
        lock (_continuousPageLoadSync)
        {
            continuousLoads = _activeContinuousPageLoads.ToArray();
        }

        CancelCompanionPageLoad();
        CancelContinuousPageLoad();
        ClearContinuousNavigationTarget();
        if (companionLoads.Any(task => !task.IsCompleted))
        {
            await Task.WhenAll(companionLoads)
                .WaitAsync(cancellationToken);
        }
        if (continuousLoads.Any(task => !task.IsCompleted))
        {
            await Task.WhenAll(continuousLoads)
                .WaitAsync(cancellationToken);
        }

        _thumbnailClosing = true;
        try
        {
            CancelThumbnailLoads();
            await DrainThumbnailLoadsAsync(cancellationToken);
            CurrentPageImage = null;
            if (_sessionCleanupFailed)
            {
                _ = _unpublishedCleanupFailureSession;
                _ = _thumbnailCleanupFailureContent;
                _ = _thumbnailCleanupFailureException;
                ReportSessionCleanupFailure();
                return false;
            }

            if (_session is null)
            {
                return true;
            }

            ComicReadSession session = _session;
            try
            {
                await session.DisposeAsync();
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                    _pageRowsSession = null;
                }

                return true;
            }
            catch (Exception)
            {
                _sessionCleanupFailed = true;
                ReportSessionCleanupFailure();
                return false;
            }
        }
        finally
        {
            if (_session is null)
            {
                _thumbnailClosing = false;
            }
        }
    }

    private async Task DisposeUnpublishedSessionAsync(
        ComicReadSession session)
    {
        try
        {
            await session.DisposeAsync();
        }
        catch (Exception)
        {
            _unpublishedCleanupFailureSession = session;
            _sessionCleanupFailed = true;
            ReportSessionCleanupFailure();
        }
    }

    private bool RejectIfSessionCleanupFailed()
    {
        if (!_sessionCleanupFailed)
        {
            return false;
        }

        ReportSessionCleanupFailure();
        return true;
    }

    private void MarkEditorTargetVerified(long loadVersion)
    {
        _verifiedEditorTargetVersion = loadVersion;
        OnPropertyChanged(nameof(CanRequestIndependentEditor));
        OnPropertyChanged(nameof(CanRequestIndependentReader));
        OnPropertyChanged(nameof(EditorLaunchVisibility));
        OnPropertyChanged(nameof(ReaderLaunchVisibility));
    }

    private void InvalidateEditorTarget()
    {
        if (_verifiedEditorTargetVersion == 0)
        {
            return;
        }

        _verifiedEditorTargetVersion = 0;
        OnPropertyChanged(nameof(CanRequestIndependentEditor));
        OnPropertyChanged(nameof(CanRequestIndependentReader));
        OnPropertyChanged(nameof(EditorLaunchVisibility));
        OnPropertyChanged(nameof(ReaderLaunchVisibility));
    }

    private void ReportSessionCleanupFailure()
    {
        string message = _strings.Get(
            UiTextKey.ComicReaderSessionCleanupFailed);
        StatusMessage = message;
        StateLabel = message;
        OnPropertyChanged(nameof(CanRequestIndependentEditor));
        OnPropertyChanged(nameof(CanRequestIndependentReader));
        OnPropertyChanged(nameof(EditorLaunchVisibility));
        OnPropertyChanged(nameof(ReaderLaunchVisibility));
        OnPropertyChanged(nameof(PageRetryVisibility));
    }

    private void CancelThumbnailLoads()
    {
        CancellationTokenSource previous = Interlocked.Exchange(
            ref _thumbnailLifetime,
            new CancellationTokenSource());
        previous.Cancel();
        previous.Dispose();
        lock (_pendingThumbnails)
        {
            _pendingThumbnails.Clear();
        }

        ComicPageItemViewModel[] cached;
        lock (_thumbnailCache)
        {
            cached = _thumbnailCache.ToArray();
            _thumbnailCache.Clear();
        }

        foreach (ComicPageItemViewModel page in cached)
        {
            page.ClearThumbnail();
        }
    }

    private async Task DrainThumbnailLoadsAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task[] active;
        lock (_activeThumbnailLoads)
        {
            active = _activeThumbnailLoads.ToArray();
        }

        if (active.Length > 0)
        {
            await Task.WhenAll(active).WaitAsync(cancellationToken);
        }
    }

    private void CacheThumbnail(
        ComicPageItemViewModel page,
        ImageSource thumbnail)
    {
        page.SetThumbnail(thumbnail);
        TouchCachedThumbnail(page);
    }

    private void TouchCachedThumbnail(ComicPageItemViewModel page)
    {
        ComicPageItemViewModel[] evicted;
        lock (_thumbnailCache)
        {
            evicted = ThumbnailCachePolicy.TouchAndTrim(
                _thumbnailCache,
                page,
                MaximumCachedThumbnails);
        }

        foreach (ComicPageItemViewModel oldPage in evicted)
        {
            oldPage.ClearThumbnail();
        }
    }

    private string StateMessage(ComicVolumeStatus status) =>
        status switch
        {
            ComicVolumeStatus.Active =>
                _strings.Get(UiTextKey.ComicReaderReady),
            ComicVolumeStatus.NeedsReconcile =>
                _strings.Get(UiTextKey.ComicReaderNeedsReconcile),
            ComicVolumeStatus.SourceKindChanged =>
                _strings.Get(UiTextKey.ComicReaderSourceKindChanged),
            ComicVolumeStatus.MetadataUnavailable =>
                _strings.Get(UiTextKey.ComicReaderMetadataUnavailable),
            _ => _strings.Get(UiTextKey.ComicReaderUnavailable)
        };

    private string ErrorMessage(string code) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ComicReaderErrorFormat),
            code);

    private string OrderKindText(ComicOrderKind kind) =>
        kind switch
        {
            ComicOrderKind.Natural =>
                _strings.Get(UiTextKey.ComicReaderOrderNatural),
            ComicOrderKind.Source =>
                _strings.Get(UiTextKey.ComicReaderOrderSource),
            ComicOrderKind.Custom =>
                _strings.Get(UiTextKey.ComicReaderOrderCustom),
            _ => _strings.Get(UiTextKey.ComicReaderOrderUnknown)
        };

    private string FormatPageLabel(int index, int count) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ComicReaderPageFormat),
            index + 1,
            count);

    private bool IsCurrent(long version, Func<bool>? isCurrent) =>
        version == Volatile.Read(ref _loadVersion)
        && (isCurrent?.Invoke() ?? true);

    private void NotifyNavigation()
    {
        OnPropertyChanged(nameof(CurrentPageLabel));
        OnPropertyChanged(nameof(CurrentPageIdentity));
        OnPropertyChanged(nameof(PageProgressText));
        OnPropertyChanged(nameof(PageProgressValue));
        OnPropertyChanged(nameof(CurrentPageVisibility));
        OnPropertyChanged(nameof(PagePlaceholderVisibility));
        OnPropertyChanged(nameof(ReadingStatusVisibility));
        OnPropertyChanged(nameof(NonReadingStatusVisibility));
        OnPropertyChanged(nameof(CurrentPageId));
        OnPropertyChanged(nameof(CurrentPageIndex));
        OnPropertyChanged(nameof(CompanionPageId));
        OnPropertyChanged(nameof(CompanionPageAccessibleName));
        OnPropertyChanged(nameof(CompanionPageVisibility));
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        GoToSelectedPageCommand.NotifyCanExecuteChanged();
        GoToReadingPageCommand.NotifyCanExecuteChanged();
        SaveBookmarkCommand.NotifyCanExecuteChanged();
        RenameBookmarkCommand.NotifyCanExecuteChanged();
        MovePageUpCommand.NotifyCanExecuteChanged();
        MovePageDownCommand.NotifyCanExecuteChanged();
        MoveBeforePageCommand.NotifyCanExecuteChanged();
        MoveAfterPageCommand.NotifyCanExecuteChanged();
        ReverseSelectedPagesCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommandStates()
    {
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        GoToSelectedPageCommand.NotifyCanExecuteChanged();
        GoToReadingPageCommand.NotifyCanExecuteChanged();
        SetNaturalOrderCommand.NotifyCanExecuteChanged();
        SetSourceOrderCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        MovePageUpCommand.NotifyCanExecuteChanged();
        MovePageDownCommand.NotifyCanExecuteChanged();
        MoveBeforePageCommand.NotifyCanExecuteChanged();
        MoveAfterPageCommand.NotifyCanExecuteChanged();
        ReverseSelectedPagesCommand.NotifyCanExecuteChanged();
        SortByNameAscendingCommand.NotifyCanExecuteChanged();
        SortByNameDescendingCommand.NotifyCanExecuteChanged();
        SortByTimeAscendingCommand.NotifyCanExecuteChanged();
        SortByTimeDescendingCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSortByTime));
        SaveBookmarkCommand.NotifyCanExecuteChanged();
        RenameBookmarkCommand.NotifyCanExecuteChanged();
        DeleteBookmarkCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanDeleteBookmarkAction));
        GoToBookmarkCommand.NotifyCanExecuteChanged();
        UseNaturalReconciliationCommand.NotifyCanExecuteChanged();
        UseSourceReconciliationCommand.NotifyCanExecuteChanged();
        MapPreviousReconciliationCommand.NotifyCanExecuteChanged();
        RejectReconciliationCommand.NotifyCanExecuteChanged();
        LoadMoreMappingCandidatesCommand.NotifyCanExecuteChanged();
        RetryCurrentPageCommand.NotifyCanExecuteChanged();
        NotifyBookmarkNavigationPresentationChanged();
    }

    private void NotifyBookmarkNavigationPresentationChanged()
    {
        PreviousBookmarkCommand.NotifyCanExecuteChanged();
        NextBookmarkCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedBookmarkPositionText));
        OnPropertyChanged(nameof(SelectedBookmarkPositionVisibility));
        OnPropertyChanged(nameof(BookmarkNavigationNoticeText));
        OnPropertyChanged(nameof(BookmarkNavigationNoticeVisibility));
    }

    private void NotifySelectionCommands()
    {
        GoToSelectedPageCommand.NotifyCanExecuteChanged();
        MovePageUpCommand.NotifyCanExecuteChanged();
        MovePageDownCommand.NotifyCanExecuteChanged();
        MoveBeforePageCommand.NotifyCanExecuteChanged();
        MoveAfterPageCommand.NotifyCanExecuteChanged();
        ReverseSelectedPagesCommand.NotifyCanExecuteChanged();
    }

    private void UpdateSelectionSummary()
    {
        SelectionSummary = SelectedPages.Count == 0
            ? _strings.Get(UiTextKey.ComicReaderNoSelection)
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ComicReaderSelectionSummaryFormat),
                SelectedPages.Count);
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(HasSelectedPages));
    }

    private void NotifySelectionVersionChanged()
    {
        _selectionVersion++;
        OnPropertyChanged(nameof(SelectionVersion));
    }

    partial void OnVolumeChanged(
        ComicVolumeState? oldValue,
        ComicVolumeState? newValue)
    {
        bool pageRangeContextChanged =
            oldValue is null
            || newValue is null
            || oldValue.AssetId != newValue.AssetId
            || !HasSameSourceIdentity(oldValue, newValue);
        if (pageRangeContextChanged)
        {
            ClearPageRangeInputs();
        }

        bool readingContextChanged =
            oldValue is null
            || newValue is null
            || !HasSameSourceIdentity(oldValue, newValue)
            || oldValue.OrderVersion != newValue.OrderVersion
            || !oldValue.DisplayPageIds.SequenceEqual(
                newValue.DisplayPageIds);
        if (oldValue is null
            || newValue is null
            || !HasSameSourceIdentity(oldValue, newValue)
            || oldValue.OrderVersion != newValue.OrderVersion)
        {
            ReadingPageNavigationError = string.Empty;
        }

        Guid? currentPageId =
            oldValue is not null
            && _currentPageIndex >= 0
            && _currentPageIndex < oldValue.DisplayPageIds.Count
                ? oldValue.DisplayPageIds[_currentPageIndex]
                : null;
        _currentPageIndex = -1;
        _currentPageLabel = string.Empty;
        _pageProgressText = string.Empty;
        if (newValue is not null
            && currentPageId is Guid current
            && newValue.DisplayPageIds.IndexOf(current) is int currentIndex
            && currentIndex >= 0)
        {
            _currentPageIndex = currentIndex;
            _currentPageLabel = FormatPageLabel(
                _currentPageIndex,
                newValue.DisplayPageIds.Count);
            _pageProgressText = _currentPageLabel;
        }

        OnPropertyChanged(nameof(ReaderVisibility));
        OnPropertyChanged(nameof(EditorLaunchVisibility));
        OnPropertyChanged(nameof(ReaderLaunchVisibility));
        OnPropertyChanged(nameof(CanRequestIndependentEditor));
        OnPropertyChanged(nameof(CanRequestIndependentReader));
        OnPropertyChanged(nameof(ReadingActionLabel));
        OnPropertyChanged(nameof(SavedReadingPositionText));
        OnPropertyChanged(nameof(PageRetryVisibility));
        OnPropertyChanged(nameof(ReconciliationVisibility));
        if (readingContextChanged && IsDoublePageReading)
        {
            QueueCompanionPageLoadForCurrentPage();
        }
        else if (readingContextChanged && IsContinuousPageReading)
        {
            ClearContinuousReadingImages();
            ClearContinuousNavigationTarget();
            QueueContinuousPageLoadForCurrentPage();
            RequestContinuousScrollToCurrentPage();
        }
        NotifyCommandStates();
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        NotifyCommandStates();
    }

    partial void OnSelectedPageChanged(ComicPageItemViewModel? value)
    {
        _ = value;
        NotifyNavigation();
    }

    partial void OnMoveTargetPageChanged(ComicPageItemViewModel? value)
    {
        _ = value;
        MoveBeforePageCommand.NotifyCanExecuteChanged();
        MoveAfterPageCommand.NotifyCanExecuteChanged();
    }

    private void SetSelectedBookmarkCore(
        ComicBookmarkItemViewModel? value,
        bool preserveRenameDraft)
    {
        if (ReferenceEquals(_selectedBookmark, value))
            return;

        _selectedBookmark = value;
        OnPropertyChanged(nameof(SelectedBookmark));
        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            Interlocked.Increment(
                ref _readingBookmarkSelectionVersion);
            BookmarkOperationStatus = string.Empty;
            if (!preserveRenameDraft)
            {
                SetRenameBookmarkLabel(
                    value?.Bookmark.Label ?? string.Empty,
                    isUserEdited: false);
            }
            else
            {
                _renameBookmarkDraftBaseline =
                    value?.Bookmark.Label ?? string.Empty;
            }
        }

        RenameBookmarkCommand.NotifyCanExecuteChanged();
        DeleteBookmarkCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanDeleteBookmarkAction));
        GoToBookmarkCommand.NotifyCanExecuteChanged();
        NotifyBookmarkNavigationPresentationChanged();
    }

    private void SetRenameBookmarkLabel(
        string value,
        bool isUserEdited)
    {
        _renameBookmarkDraftBaseline = value;
        _renameBookmarkDraftWasUserEdited = isUserEdited;
        if (StringComparer.Ordinal.Equals(
                RenameBookmarkLabel,
                value))
        {
            return;
        }

        _settingBookmarkRenameLabel = true;
        try
        {
            RenameBookmarkLabel = value;
        }
        finally
        {
            _settingBookmarkRenameLabel = false;
        }
    }

    private void RestoreSelectedBookmarkPresentation()
    {
        ComicBookmarkItemViewModel? current =
            _selectedBookmark is { } selected
                ? FilteredBookmarks.FirstOrDefault(item =>
                    item.Bookmark.Id == selected.Bookmark.Id)
                : null;
        if (!ReferenceEquals(_selectedBookmark, current))
        {
            SetSelectedBookmarkCore(
                current,
                preserveRenameDraft: true);
        }
        else
        {
            OnPropertyChanged(nameof(SelectedBookmark));
        }
    }

    partial void OnBookmarkFilterTextChanged(string value)
    {
        _ = value;
        ApplyBookmarkFilter(SelectedBookmark?.Bookmark.Id);
        ClearBookmarkFilterCommand.NotifyCanExecuteChanged();
    }

    partial void OnNewBookmarkLabelChanged(string value)
    {
        _ = value;
        if (_sessionMode == ComicReaderSessionMode.Reading)
        {
            BookmarkOperationStatus = string.Empty;
        }
    }

    partial void OnRenameBookmarkLabelChanged(string value)
    {
        if (!_settingBookmarkRenameLabel
            && _sessionMode == ComicReaderSessionMode.Reading)
        {
            _renameBookmarkDraftWasUserEdited = true;
            Interlocked.Increment(
                ref _renameBookmarkEditRevision);
            BookmarkOperationStatus = string.Empty;
        }
        RenameBookmarkCommand.NotifyCanExecuteChanged();
        NotifyBookmarkNavigationPresentationChanged();
    }

    partial void OnCurrentPageImageChanged(ImageSource? value)
    {
        if (value is null)
        {
            CancelCompanionPageLoad();
        }

        bool presentedChanged = false;
        lock (_readingPresentationSync)
        {
            if (value is null)
            {
                _pendingReadingPresentation = null;
            }

            if (_presentedReadingPage is { } presented
                && !ReferenceEquals(presented.Image, value))
            {
                _presentedReadingPage = null;
                presentedChanged = true;
            }
        }
        OnPropertyChanged(nameof(CurrentPageVisibility));
        OnPropertyChanged(nameof(PagePlaceholderVisibility));
        OnPropertyChanged(nameof(ReadingStatusVisibility));
        OnPropertyChanged(nameof(NonReadingStatusVisibility));
        OnPropertyChanged(nameof(PageRetryVisibility));
        RetryCurrentPageCommand.NotifyCanExecuteChanged();
        if (presentedChanged)
        {
            SaveBookmarkCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnCompanionPageImageChanged(ImageSource? value)
    {
        _ = value;
        OnPropertyChanged(nameof(CompanionPageVisibility));
    }

    partial void OnReadingPageNumberInputChanged(string value)
    {
        _ = value;
        ReadingPageNavigationError = string.Empty;
    }

    partial void OnReadingPageNavigationErrorChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(ReadingPageNavigationErrorVisibility));
    }

    partial void OnPageRangeStartInputChanged(string value)
    {
        _ = value;
        PageRangeSelectionError = string.Empty;
    }

    partial void OnPageRangeEndInputChanged(string value)
    {
        _ = value;
        PageRangeSelectionError = string.Empty;
    }

    partial void OnPageRangeSelectionErrorChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(PageRangeSelectionErrorVisibility));
    }

    private void ClearPageRangeInputs()
    {
        PageRangeStartInput = string.Empty;
        PageRangeEndInput = string.Empty;
        PageRangeSelectionError = string.Empty;
    }

    partial void OnBookmarkOperationStatusChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(BookmarkOperationStatusVisibility));
    }

    private void ClearBookmarkFilter() =>
        BookmarkFilterText = string.Empty;

    private void ApplyBookmarkFilter(Guid? selectedBookmarkId)
    {
        bool reading =
            _sessionMode == ComicReaderSessionMode.Reading;
        if (reading)
        {
            Interlocked.Increment(
                ref _readingBookmarkProjectionVersion);
        }
        string filter = BookmarkFilterText.Trim();
        IEnumerable<ComicBookmarkItemViewModel> source = reading
            ? _readingBookmarkPresentationOrder
            : Bookmarks;
        ComicBookmarkItemViewModel[] matches = source
            .Where(item => !reading
                || filter.Length == 0
                || item.Label.Contains(
                    filter,
                    StringComparison.OrdinalIgnoreCase))
            .ToArray();

        bool notifySelectedBookmark = false;
        _updatingBookmarkProjection = true;
        try
        {
            FilteredBookmarks.Clear();
            foreach (ComicBookmarkItemViewModel item in matches)
            {
                FilteredBookmarks.Add(item);
            }

            if (reading)
            {
                ComicBookmarkItemViewModel? selected =
                    selectedBookmarkId is Guid bookmarkId
                        ? FilteredBookmarks.FirstOrDefault(
                            item => item.Bookmark.Id == bookmarkId)
                        : null;
                bool preserveRenameDraft =
                    selected is not null
                    && _selectedBookmark?.Bookmark.Id
                        == selected.Bookmark.Id
                    && _renameBookmarkDraftWasUserEdited;
                SetSelectedBookmarkCore(
                    selected,
                    preserveRenameDraft);
                notifySelectedBookmark = selected is not null;
            }
        }
        finally
        {
            _updatingBookmarkProjection = false;
        }

        if (notifySelectedBookmark)
        {
            OnPropertyChanged(nameof(SelectedBookmark));
        }
        ClearBookmarkFilterCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(VisibleBookmarks));
        OnPropertyChanged(nameof(NoMatchingBookmarksVisibility));
        NotifyBookmarkNavigationPresentationChanged();
    }

    private static ComicBookmarkItemViewModel[]
        BuildReadingBookmarkOrder(
            IEnumerable<ComicBookmarkItemViewModel> items) =>
        items
            .OrderBy(item => item.PageNumber.HasValue ? 0 : 1)
            .ThenBy(item => item.PageNumber ?? int.MaxValue)
            .ThenBy(item => item.HasValidPageOffset ? 0 : 1)
            .ThenBy(item => item.HasValidPageOffset
                ? item.Bookmark.PageOffset
                : double.PositiveInfinity)
            .ThenBy(item => item.Bookmark.Id)
            .ToArray();

    private sealed class ReadingPageNavigationRequest(
        ComicReadSession session,
        ComicLibraryBinding binding,
        Guid assetId,
        Guid sourceVersionId,
        string sourceSha256,
        long orderVersion)
    {
        public ComicReadSession Session { get; } = session;
        public ComicLibraryBinding Binding { get; } = binding;
        public Guid AssetId { get; } = assetId;
        public Guid SourceVersionId { get; } = sourceVersionId;
        public string SourceSha256 { get; } = sourceSha256;
        public long OrderVersion { get; } = orderVersion;
    }

    private sealed class ReadingBookmarkAdjacentNavigationRequest(
        ReadingPageNavigationRequest navigation,
        long loadVersion,
        long selectionVersion,
        long projectionVersion,
        long editRevision,
        ComicBookmarkItemViewModel? originalSelection,
        ComicBookmarkItemViewModel targetRow)
    {
        public ReadingPageNavigationRequest Navigation { get; } = navigation;
        public long LoadVersion { get; } = loadVersion;
        public long SelectionVersion { get; } = selectionVersion;
        public long ProjectionVersion { get; } = projectionVersion;
        public long EditRevision { get; } = editRevision;
        public ComicBookmarkItemViewModel? OriginalSelection { get; } =
            originalSelection;
        public ComicBookmarkItemViewModel TargetRow { get; } = targetRow;
    }

    private sealed class CompanionPageRequest(
        ComicReadSession session,
        ComicLibraryBinding binding,
        Guid assetId,
        Guid sourceVersionId,
        string sourceSha256,
        long orderVersion,
        long loadVersion,
        int primaryIndex,
        Guid primaryPageId,
        Guid companionPageId,
        long generation)
    {
        public ComicReadSession Session { get; } = session;
        public ComicLibraryBinding Binding { get; } = binding;
        public Guid AssetId { get; } = assetId;
        public Guid SourceVersionId { get; } = sourceVersionId;
        public string SourceSha256 { get; } = sourceSha256;
        public long OrderVersion { get; } = orderVersion;
        public long LoadVersion { get; } = loadVersion;
        public int PrimaryIndex { get; } = primaryIndex;
        public Guid PrimaryPageId { get; } = primaryPageId;
        public Guid CompanionPageId { get; } = companionPageId;
        public long Generation { get; } = generation;
    }

    private sealed class ContinuousPageWindowRequest(
        ComicReadSession session,
        ComicLibraryBinding binding,
        Guid assetId,
        Guid sourceVersionId,
        string sourceSha256,
        long orderVersion,
        long loadVersion,
        int firstIndex,
        int centerIndex,
        Guid[] windowPageIds,
        long generation)
    {
        public ComicReadSession Session { get; } = session;
        public ComicLibraryBinding Binding { get; } = binding;
        public Guid AssetId { get; } = assetId;
        public Guid SourceVersionId { get; } = sourceVersionId;
        public string SourceSha256 { get; } = sourceSha256;
        public long OrderVersion { get; } = orderVersion;
        public long LoadVersion { get; } = loadVersion;
        public int FirstIndex { get; } = firstIndex;
        public int CenterIndex { get; } = centerIndex;
        public Guid[] WindowPageIds { get; } = windowPageIds;
        public long Generation { get; } = generation;
    }

    private enum ReadingBookmarkWriteKind
    {
        Save,
        Rename,
        Delete
    }

    private sealed class ReadingBookmarkWriteRequest(
        ReadingPresentationRequest? presentedPage,
        ComicReadSession session,
        ComicLibraryBinding binding,
        Guid assetId,
        Guid sourceVersionId,
        string sourceSha256,
        long historyVersion,
        long loadVersion,
        ReadingBookmarkWriteKind kind,
        Guid bookmarkId,
        ComicBookmark? expectedBookmark,
        long selectionVersion,
        string? label,
        double pageOffset = 0,
        long editRevision = 0)
    {
        public ReadingPresentationRequest? PresentedPage { get; } =
            presentedPage;
        public ComicReadSession Session { get; } = session;
        public ComicLibraryBinding Binding { get; } = binding;
        public Guid AssetId { get; } = assetId;
        public Guid SourceVersionId { get; } = sourceVersionId;
        public string SourceSha256 { get; } = sourceSha256;
        public long HistoryVersion { get; } = historyVersion;
        public long LoadVersion { get; } = loadVersion;
        public ReadingBookmarkWriteKind Kind { get; } = kind;
        public Guid BookmarkId { get; } = bookmarkId;
        public ComicBookmark? ExpectedBookmark { get; } =
            expectedBookmark;
        public long SelectionVersion { get; } = selectionVersion;
        public string? Label { get; } = label;
        public double PageOffset { get; } =
            ReadingPageViewportPosition.ClampNormalized(pageOffset);
        public long EditRevision { get; } = editRevision;
    }

    private sealed record ReadingBookmarkDeleteIntent(
        ComicReaderBookmarkDeletePrompt Prompt,
        ComicBookmark ExpectedBookmark,
        ComicReadSession Session,
        ComicLibraryBinding Binding,
        Guid AssetId,
        Guid SourceVersionId,
        string SourceSha256,
        long HistoryVersion,
        long LoadVersion,
        long SelectionVersion);

    private sealed record ContinuousBookmarkViewportObservation(
        ReadingPresentationRequest Presentation,
        double PageOffset);

    private sealed class ReadingPresentationRequest(
        Guid pageId,
        ImageSource image,
        long loadVersion,
        ComicReadSession session,
        Guid assetId,
        ComicLibraryBinding binding,
        Guid sourceVersionId,
        string sourceSha256,
        bool completed,
        double? targetPageOffset = null,
        bool automaticResume = false)
    {
        private bool _viewportPositionSettled =
            targetPageOffset is not double target
            || ReadingPageViewportPosition.ClampNormalized(target)
                <= ReadingPageViewportPosition.PositionTolerance;

        public Guid PageId { get; } = pageId;
        public ImageSource Image { get; } = image;
        public long LoadVersion { get; } = loadVersion;
        public ComicReadSession Session { get; } = session;
        public Guid AssetId { get; } = assetId;
        public ComicLibraryBinding Binding { get; } = binding;
        public Guid SourceVersionId { get; } = sourceVersionId;
        public string SourceSha256 { get; } = sourceSha256;
        public bool Completed { get; } = completed;
        public bool AutomaticResume { get; } = automaticResume;
        public double? TargetPageOffset { get; } =
            targetPageOffset is double target
                ? ReadingPageViewportPosition.ClampNormalized(target)
                : null;
        public long PresentationGeneration { get; set; }
        public bool ImageOpened { get; set; }
        public double PageOffset { get; set; }
        public bool ViewportPositionSettled =>
            _viewportPositionSettled;
        public bool ViewportRestoreFailed { get; private set; }
        public bool InitialCommitQueued { get; set; }
        public bool CanCommit =>
            ImageOpened
            && ViewportPositionSettled
            && !ViewportRestoreFailed;

        public void ObserveViewport(
            double pageOffset,
            bool settled)
        {
            PageOffset =
                ReadingPageViewportPosition.ClampNormalized(
                    pageOffset);
            _viewportPositionSettled = settled;
            if (settled)
            {
                ViewportRestoreFailed = false;
            }
        }

        public void FailViewportRestore()
        {
            _viewportPositionSettled = false;
            ViewportRestoreFailed = true;
        }
    }

    private static async Task<ImageSource?> DecodeAsync(
        ComicPageContent content,
        CancellationToken cancellationToken)
    {
        if (content.Content.Length > int.MaxValue)
        {
            throw new ComicException(ComicErrorCode.ArchiveLimit);
        }

        byte[] bytes = new byte[checked((int)content.Content.Length)];
        await content.Content.ReadExactlyAsync(bytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(bytes, writable: false);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream.AsRandomAccessStream())
            .AsTask(cancellationToken);
        return image;
    }

    private static async Task<ImageSource?> DecodeThumbnailAsync(
        ComicPageContent content,
        CancellationToken cancellationToken)
    {
        // This adapter forwards Dispose to the managed page stream. The
        // thumbnail operation's single outer finally owns that stream.
        var stream = content.Content.AsRandomAccessStream();
        var image = new BitmapImage();
        if (content.Width >= content.Height)
        {
            image.DecodePixelWidth = ThumbnailDecodeMaxDimension;
        }
        else
        {
            image.DecodePixelHeight = ThumbnailDecodeMaxDimension;
        }

        await image.SetSourceAsync(stream)
            .AsTask(cancellationToken);
        return image;
    }
}
