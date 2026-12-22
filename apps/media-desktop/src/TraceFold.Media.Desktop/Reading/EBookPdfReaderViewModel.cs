using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Reading;

public enum EBookReaderPalette
{
    ApplicationDefault = 0,
    White = 1,
    Paper = 2,
    Dark = 3
}

public sealed partial class EBookPdfReaderViewModel
    : ObservableObject, IAsyncDisposable
{
    public const double DefaultEpubFontSize =
        UiPreferencesReadingLimits.DefaultFontSize;
    public const double MinimumEpubFontSize =
        UiPreferencesReadingLimits.MinimumFontSize;
    public const double MaximumEpubFontSize =
        UiPreferencesReadingLimits.MaximumFontSize;
    public const double EpubFontSizeStep =
        UiPreferencesReadingLimits.FontSizeStep;
    public const int MaximumEpubSearchQueryLength =
        EBookReaderLimits.MaximumSearchQueryCharacters;
    public const int MaximumTableOfContentsFilterLength = 256;
    public const int MaximumBookmarkFilterLength = 128;
    private const int MaximumEpubSearchMatches = 1024;

    private readonly IEBookReaderService _reader;
    private readonly IPdfDocumentRenderer _renderer;
    private readonly IEBookReaderPageImageFactory _pageImageFactory;
    private readonly IUiStringProvider _strings;
    private readonly IEBookReaderBookmarkDeleteConfirmationService
        _bookmarkDeleteConfirmation;
    private readonly UiPreferencesRuntime? _preferences;
    private readonly IUiWriteGate? _uiWrites;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly EBookReaderOpenLifecycle _openLifecycle = new();
    private readonly EBookReaderPositionCache _positionCache = new();
    // Reader-owned lifetime for operations after an open succeeds. A caller's
    // open/request token is linked only while that open is in progress so that
    // disposing a request scope cannot cancel the already-open reading session.
    private CancellationTokenSource? _operationCancellation;
    private EBookReaderSession? _session;
    private IRenderedPdfDocument? _document;
    private EBookReaderOpenRequest? _lastRequest;
    private int? _retryChapterIndex0;
    private long _generation;
    private int _disposeCompleted;
    private int _epubSearchMatchOrdinal = -1;
    private IReadOnlyList<int> _epubSearchMatches = Array.Empty<int>();
    private string _epubSearchQuerySnapshot = string.Empty;
    private string _epubSearchTextSnapshot = string.Empty;
    private bool _epubSearchMatchesLimited;
    private EBookReaderSession? _epubBookSearchSession;
    private string _epubBookSearchQuerySnapshot = string.Empty;
    private CancellationTokenSource? _epubBookSearchCancellation;
    private long _epubBookSearchRequestVersion;
    private EpubSearchReturnPoint? _epubSearchReturnPoint;
    private long _epubSearchReturnSelectionPresentationVersion = -1;
    private int _chapterTextSelectionStart;
    private int _chapterTextSelectionLength;
    private int _bookmarkSelectionPresentationVersion = -1;
    private long _bookmarkAddIntentVersion;
    private IReadOnlyList<EBookReaderTocEntryViewModel>
        _allTableOfContents =
        Array.Empty<EBookReaderTocEntryViewModel>();
    private long _tableOfContentsFilterRevision;
    private long _tableOfContentsSelectionRevision;
    private bool _hasDisplayedCurrentPosition;
    private bool _hasPersistedProgress;
    private bool _isDeletingBookmark;
    private long _bookmarkSelectionRevision;
    private long _bookmarkProjectionRevision;
    private long _bookmarkNoticeVersion;
    private BookmarkNavigationRetry? _pendingBookmarkNavigationRetry;
    private EBookReaderBookmarkViewModel? _selectedVisibleBookmark;
    private EBookReaderBookmarkViewModel? _selectedBookmark;
    private Guid? _filteredOutBookmarkId;
    private readonly Dictionary<Guid, string> _bookmarkRenameDrafts = [];
    private long _bookmarkSelectionWriteVersion;
    private bool _suppressVisibleBookmarkSelectionWriteback;
    private bool _suppressBookmarkDraftCapture;
    private bool _suppressBookmarkFilterRefresh;
    private SavedProgressSnapshot? _persistedProgressSnapshot;
    private FailedProgressSave? _failedProgressSave;
    private bool _retryingProgressSave;

    public EBookPdfReaderViewModel(
        IEBookReaderService reader,
        IPdfDocumentRenderer renderer,
        IUiStringProvider strings,
        IEBookReaderPageImageFactory? pageImageFactory = null,
        IEBookReaderBookmarkDeleteConfirmationService?
            bookmarkDeleteConfirmation = null,
        UiPreferencesRuntime? preferences = null,
        IUiWriteGate? uiWrites = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _renderer = renderer
            ?? throw new ArgumentNullException(nameof(renderer));
        _pageImageFactory = pageImageFactory
            ?? new WinUiEBookReaderPageImageFactory();
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _bookmarkDeleteConfirmation =
            bookmarkDeleteConfirmation
            ?? new UnavailableEBookReaderBookmarkDeleteConfirmationService();
        _preferences = preferences;
        _uiWrites = uiWrites;
        SaveEpubReadingSettingsLabel =
            strings.Get(UiTextKey.EBookReaderSaveReadingSettings);
        if (_preferences?.Current.ReadingSettings is { } reading)
        {
            EpubFontSize = Math.Clamp(
                reading.FontSize,
                MinimumEpubFontSize,
                MaximumEpubFontSize);
            EpubReadingPalette = PaletteFromPreference(
                reading.ColorScheme);
        }
    }

    // The library's saved-position filter gains a member only on the first save.
    public event Action? ReadingProgressCommitted;

    // The progress list needs the latest position even for books already in that filter.
    public event Action? ReadingPositionConfirmed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverlayVisibility))]
    [NotifyPropertyChangedFor(nameof(LoadingMessage))]
    [NotifyPropertyChangedFor(nameof(PageVisibility))]
    [NotifyPropertyChangedFor(nameof(ChapterVisibility))]
    [NotifyPropertyChangedFor(nameof(ChapterNoticeVisibility))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsVisibility))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsUnavailableVisibility))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsNoticeVisibility))]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    [NotifyPropertyChangedFor(nameof(PagePositionText))]
    [NotifyPropertyChangedFor(nameof(PreviousNavigationText))]
    [NotifyPropertyChangedFor(nameof(NextNavigationText))]
    [NotifyPropertyChangedFor(nameof(PreviousNavigationAccessibleName))]
    [NotifyPropertyChangedFor(nameof(NextNavigationAccessibleName))]
    [NotifyPropertyChangedFor(nameof(CanJumpToNavigationPosition))]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingMessage))]
    [NotifyPropertyChangedFor(nameof(PageVisibility))]
    [NotifyPropertyChangedFor(nameof(ChapterVisibility))]
    [NotifyPropertyChangedFor(nameof(ChapterNoticeVisibility))]
    [NotifyPropertyChangedFor(nameof(PagePositionText))]
    [NotifyPropertyChangedFor(nameof(PreviousNavigationText))]
    [NotifyPropertyChangedFor(nameof(NextNavigationText))]
    [NotifyPropertyChangedFor(nameof(PreviousNavigationAccessibleName))]
    [NotifyPropertyChangedFor(nameof(NextNavigationAccessibleName))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsVisibility))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsUnavailableVisibility))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsNoticeVisibility))]
    [NotifyPropertyChangedFor(nameof(NavigationPositionLabel))]
    [NotifyPropertyChangedFor(nameof(NavigationPositionActionText))]
    [NotifyPropertyChangedFor(nameof(NavigationPositionAccessibleName))]
    public partial EBookFormat ActiveFormat { get; private set; } =
        EBookFormat.Pdf;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingVisibility))]
    [NotifyPropertyChangedFor(nameof(PageVisibility))]
    [NotifyPropertyChangedFor(nameof(ChapterVisibility))]
    [NotifyPropertyChangedFor(nameof(ChapterNoticeVisibility))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsVisibility))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsUnavailableVisibility))]
    [NotifyPropertyChangedFor(nameof(TableOfContentsNoticeVisibility))]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    [NotifyPropertyChangedFor(nameof(PreviousEnabled))]
    [NotifyPropertyChangedFor(nameof(NextEnabled))]
    [NotifyPropertyChangedFor(nameof(CanJumpToNavigationPosition))]
    public partial bool IsLoading { get; private set; }

    private ImageSource? _pageImage;

    public ImageSource? PageImage
    {
        get => _pageImage;
        private set
        {
            if (ReferenceEquals(_pageImage, value))
                return;
            _pageImage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PageVisibility));
            NotifyPdfRotationStateChanged();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanResetPdfRotation))]
    [NotifyPropertyChangedFor(nameof(PdfRotationText))]
    [NotifyPropertyChangedFor(nameof(PdfRotationAccessibleName))]
    public partial int PdfRotationDegrees { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChapterVisibility))]
    public partial string ChapterText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpubSearchNoticeVisibility))]
    [NotifyCanExecuteChangedFor(nameof(FindNextEpubChapterMatchCommand))]
    [NotifyCanExecuteChangedFor(nameof(FindPreviousEpubChapterMatchCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearEpubChapterSearchCommand))]
    public partial string EpubSearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpubSearchNoticeVisibility))]
    public partial string EpubSearchNotice { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSearchEpubBook))]
    [NotifyPropertyChangedFor(nameof(CanClearEpubBookSearch))]
    [NotifyCanExecuteChangedFor(nameof(SearchEpubBookCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearEpubBookSearchCommand))]
    public partial string EpubBookSearchQuery { get; set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSearchEpubBook))]
    [NotifyPropertyChangedFor(nameof(CanClearEpubBookSearch))]
    [NotifyCanExecuteChangedFor(nameof(SearchEpubBookCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearEpubBookSearchCommand))]
    public partial bool IsEpubBookSearching { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpubBookSearchResultsVisibility))]
    [NotifyPropertyChangedFor(nameof(CanClearEpubBookSearch))]
    [NotifyCanExecuteChangedFor(nameof(ClearEpubBookSearchCommand))]
    public partial IReadOnlyList<EBookReaderBookSearchHitViewModel>
        EpubBookSearchResults { get; private set; } =
        Array.Empty<EBookReaderBookSearchHitViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenEpubBookSearchHit))]
    [NotifyCanExecuteChangedFor(nameof(OpenEpubBookSearchHitCommand))]
    public partial EBookReaderBookSearchHitViewModel?
        SelectedEpubBookSearchHit { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpubBookSearchNoticeVisibility))]
    [NotifyPropertyChangedFor(nameof(CanClearEpubBookSearch))]
    [NotifyCanExecuteChangedFor(nameof(ClearEpubBookSearchCommand))]
    public partial string EpubBookSearchNotice { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpubSearchReturnNoticeVisibility))]
    public partial string EpubSearchReturnNotice { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpubFontSizeText))]
    [NotifyCanExecuteChangedFor(nameof(DecreaseEpubFontSizeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetEpubFontSizeCommand))]
    [NotifyCanExecuteChangedFor(nameof(IncreaseEpubFontSizeCommand))]
    public partial double EpubFontSize { get; private set; } =
        DefaultEpubFontSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpubReadingPaletteIndex))]
    public partial EBookReaderPalette EpubReadingPalette { get; set; } =
        EBookReaderPalette.ApplicationDefault;

    public int EpubReadingPaletteIndex
    {
        get => (int)EpubReadingPalette;
        set
        {
            if (!Enum.IsDefined(typeof(EBookReaderPalette), value))
                return;
            EpubReadingPalette = (EBookReaderPalette)value;
        }
    }

    public string SaveEpubReadingSettingsLabel { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpubReadingSettingsNoticeVisibility))]
    public partial string EpubReadingSettingsNotice { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveEpubReadingSettings))]
    [NotifyCanExecuteChangedFor(nameof(SaveEpubReadingSettingsCommand))]
    public partial bool IsSavingEpubReadingSettings { get; private set; }

    [ObservableProperty]
    public partial int ChapterSelectionStart { get; private set; }

    [ObservableProperty]
    public partial int ChapterSelectionLength { get; private set; }

    [ObservableProperty]
    public partial int ChapterSelectionVersion { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChapterNoticeVisibility))]
    public partial string ChapterNotice { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TableOfContentsNoticeVisibility))]
    public partial string TableOfContentsNotice { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string TableOfContentsFilterText { get; set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TableOfContentsFilterNoticeVisibility))]
    public partial string TableOfContentsFilterNotice
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<EBookReaderTocEntryViewModel> TableOfContents
    {
        get; private set;
    } = Array.Empty<EBookReaderTocEntryViewModel>();

    [ObservableProperty]
    public partial EBookReaderTableOfContentsStatus TableOfContentsStatus
    {
        get; private set;
    } = EBookReaderTableOfContentsStatus.Missing;

    [ObservableProperty]
    public partial EBookReaderTocEntryViewModel? SelectedTableOfContentsEntry
    {
        get;
        set;
    }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PagePositionText))]
    [NotifyPropertyChangedFor(nameof(PreviousEnabled))]
    [NotifyPropertyChangedFor(nameof(NextEnabled))]
    public partial int PageIndex { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PagePositionText))]
    [NotifyPropertyChangedFor(nameof(NextEnabled))]
    [NotifyPropertyChangedFor(nameof(NavigationPositionLabel))]
    [NotifyPropertyChangedFor(nameof(NavigationPositionAccessibleName))]
    public partial int PageCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanJumpToNavigationPosition))]
    public partial string NavigationPositionText { get; set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NavigationPositionNoticeVisibility))]
    public partial string NavigationPositionNotice { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string BookmarkLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BookmarkRenameLabel { get; set; } =
        string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<EBookReaderBookmarkViewModel> Bookmarks
    {
        get; private set;
    } = Array.Empty<EBookReaderBookmarkViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BookmarkFilterClearVisibility))]
    [NotifyPropertyChangedFor(nameof(BookmarkMatchSummaryVisibility))]
    [NotifyPropertyChangedFor(nameof(BookmarkNoMatchesVisibility))]
    [NotifyCanExecuteChangedFor(nameof(ClearBookmarkFilterCommand))]
    public partial string BookmarkFilterText { get; set; } =
        string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<EBookReaderBookmarkViewModel>
        VisibleBookmarks { get; private set; } =
        Array.Empty<EBookReaderBookmarkViewModel>();

    public EBookReaderBookmarkViewModel? SelectedVisibleBookmark
    {
        get => _selectedVisibleBookmark;
        set
        {
            if (_suppressVisibleBookmarkSelectionWriteback)
            {
                SetSelectedVisibleBookmarkCore(value);
                return;
            }
            if (value is null
                || !VisibleBookmarks.Any(item =>
                    ReferenceEquals(item, value)))
            {
                SynchronizeSelectedVisibleBookmark(SelectedBookmark);
                return;
            }

            SetSelectedVisibleBookmarkCore(value);
            if (ReferenceEquals(SelectedBookmark, value))
                return;
            _filteredOutBookmarkId = null;
            SelectedBookmark = value;
        }
    }

    public EBookReaderBookmarkViewModel? SelectedBookmark
    {
        get => _selectedBookmark;
        set
        {
            if (ReferenceEquals(_selectedBookmark, value))
                return;
            long writeVersion;
            checked
            {
                writeVersion = ++_bookmarkSelectionWriteVersion;
            }
            _selectedBookmark = value;
            OnPropertyChanged();
            if (writeVersion != _bookmarkSelectionWriteVersion)
                return;
            HandleSelectedBookmarkChanged(value);
        }
    }

    public string PreviousBookmarkLabel =>
        _strings.Get(UiTextKey.EBookReaderPreviousBookmark);

    public string NextBookmarkLabel =>
        _strings.Get(UiTextKey.EBookReaderNextBookmark);

    public string BookmarkNavigationHelp =>
        _strings.Get(UiTextKey.EBookReaderBookmarkNavigationHelp);

    public Visibility BookmarkNavigationVisibility =>
        IsOpen && _session is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string SelectedBookmarkPositionText
    {
        get
        {
            if (!IsOpen
                || _session is null
                || SelectedBookmark is not { } selected)
            {
                return string.Empty;
            }
            int index = -1;
            for (int position = 0;
                position < VisibleBookmarks.Count;
                position++)
            {
                if (ReferenceEquals(
                        VisibleBookmarks[position],
                        selected))
                {
                    index = position;
                    break;
                }
            }
            return index < 0
                ? string.Empty
                : string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey
                            .EBookReaderBookmarkNavigationSelectionPositionFormat),
                    selected.AccessibleName,
                    index + 1,
                    VisibleBookmarks.Count);
        }
    }

    public Visibility SelectedBookmarkPositionVisibility =>
        SelectedBookmarkPositionText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BookmarkNoticeVisibility))]
    public partial string BookmarkNotice { get; private set; } =
        string.Empty;

    partial void OnBookmarkNoticeChanged(string value)
    {
        _ = value;
        checked
        {
            _bookmarkNoticeVersion += 1;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressNoticeVisibility))]
    public partial string ProgressNotice { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RetryVisibility))]
    public partial bool CanRetry { get; private set; }

    partial void OnCanRetryChanged(bool value)
    {
        _ = value;
        RetryCommand.NotifyCanExecuteChanged();
        JumpToNavigationPositionCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsLoadingChanged(bool value)
    {
        _ = value;
        NotifyTableOfContentsStateChanged();
        NotifyPdfRotationStateChanged();
        JumpToNavigationPositionCommand.NotifyCanExecuteChanged();
        NotifyEpubFontSizeCommandsChanged();
        NotifyEpubSearchStateChanged();
        NotifyEpubBookSearchStateChanged();
        NotifyBookmarkCommandsChanged();
        NotifyProgressRetryChanged();
        OnPropertyChanged(nameof(ProgressNoticeVisibility));
        NotifyEpubSearchReturnStateChanged();
    }

    partial void OnIsOpenChanged(bool value)
    {
        _ = value;
        NotifyProgressRetryChanged();
        NotifyTableOfContentsStateChanged();
        NotifyPdfRotationStateChanged();
        JumpToNavigationPositionCommand.NotifyCanExecuteChanged();
        NotifyEpubFontSizeCommandsChanged();
        if (!value)
        {
            EpubReadingSettingsNotice = string.Empty;
            ResetBookmarkFilterState();
            ClearEpubSearchState(clearQuery: true);
        }
        NotifyEpubSearchStateChanged();
        if (!value)
            ClearEpubBookSearchState(clearQuery: true);
        else
            NotifyEpubBookSearchStateChanged();
        NotifyBookmarkCommandsChanged();
        NotifyEpubSearchReturnStateChanged();
    }

    partial void OnActiveFormatChanged(EBookFormat value)
    {
        _ = value;
        NotifyTableOfContentsStateChanged();
        if (value != EBookFormat.Pdf)
        {
            PdfRotationDegrees = 0;
        }
        NotifyPdfRotationStateChanged();
        JumpToNavigationPositionCommand.NotifyCanExecuteChanged();
        NotifyEpubFontSizeCommandsChanged();
        if (value != EBookFormat.Epub)
        {
            EpubReadingSettingsNotice = string.Empty;
            ClearEpubSearchState(clearQuery: true);
            ClearEpubBookSearchState(clearQuery: true);
        }
        else
        {
            NotifyEpubBookSearchStateChanged();
        }
        NotifyEpubSearchStateChanged();
        NotifyBookmarkCommandsChanged();
        NotifyEpubSearchReturnStateChanged();
    }

    partial void OnEpubFontSizeChanged(double value)
    {
        _ = value;
        EpubReadingSettingsNotice = string.Empty;
    }

    partial void OnEpubReadingPaletteChanged(EBookReaderPalette value)
    {
        _ = value;
        EpubReadingSettingsNotice = string.Empty;
    }

    partial void OnChapterTextChanged(string value)
    {
        _ = value;
        _bookmarkAddIntentVersion++;
        SetObservedChapterTextSelection(0, 0, notify: false);
        ClearEpubSearchState(clearQuery: true);
        OnPropertyChanged(nameof(EpubSearchVisibility));
        NotifyEpubSearchStateChanged();
    }

    partial void OnEpubSearchQueryChanged(string value)
    {
        _ = value;
        InvalidateEpubSearchResults(clearSelection: true);
        NotifyEpubSearchStateChanged();
    }

    partial void OnEpubBookSearchQueryChanged(string value)
    {
        _ = value;
        ClearEpubBookSearchState(clearQuery: false);
        NotifyEpubBookSearchStateChanged();
    }

    partial void OnSelectedEpubBookSearchHitChanged(
        EBookReaderBookSearchHitViewModel? value)
    {
        _ = value;
        OpenEpubBookSearchHitCommand.NotifyCanExecuteChanged();
    }

    partial void OnBookmarkLabelChanged(string value)
    {
        _ = value;
        _bookmarkAddIntentVersion++;
        AddBookmarkCommand.NotifyCanExecuteChanged();
    }

    partial void OnPageIndexChanged(int value)
    {
        _ = value;
        _bookmarkAddIntentVersion++;
        NotifyEpubSearchReturnStateChanged();
    }

    partial void OnIsEpubBookSearchingChanged(bool value)
    {
        _ = value;
        NotifyEpubSearchReturnStateChanged();
    }

    partial void OnBookmarkRenameLabelChanged(string value)
    {
        _ = value;
        if (!_suppressBookmarkDraftCapture
            && SelectedBookmark is { } selected)
        {
            if (StringComparer.Ordinal.Equals(
                    value,
                    selected.Bookmark.Label))
            {
                _bookmarkRenameDrafts.Remove(selected.Bookmark.Id);
            }
            else
            {
                _bookmarkRenameDrafts[selected.Bookmark.Id] = value;
            }
        }
        RenameBookmarkCommand.NotifyCanExecuteChanged();
        NotifyBookmarkNavigationStateChanged();
    }

    partial void OnBookmarkFilterTextChanged(string value)
    {
        _ = value;
        if (!_suppressBookmarkFilterRefresh)
            RebuildVisibleBookmarks();
    }

    private void HandleSelectedBookmarkChanged(
        EBookReaderBookmarkViewModel? value)
    {
        CancelBookmarkNavigationRetry();
        checked
        {
            _bookmarkSelectionRevision += 1;
        }
        if (value is null)
        {
            BookmarkRenameLabel = string.Empty;
        }
        else if (_bookmarkRenameDrafts.TryGetValue(
                     value.Bookmark.Id,
                     out string? draft))
        {
            BookmarkRenameLabel = draft;
        }
        else
        {
            BookmarkRenameLabel = value.Bookmark.Label;
        }
        if (value is not null)
            _filteredOutBookmarkId = null;
        SynchronizeSelectedVisibleBookmark(value);
        JumpToBookmarkCommand.NotifyCanExecuteChanged();
        DeleteBookmarkCommand.NotifyCanExecuteChanged();
        RenameBookmarkCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(BookmarkRenameVisibility));
        NotifyBookmarkNavigationStateChanged();
    }

    public string EpubFontSizeText =>
        EpubFontSize.ToString(
            "0",
            System.Globalization.CultureInfo.CurrentCulture);

    public bool CanDecreaseEpubFontSize =>
        CanAdjustEpubFontSize
        && EpubFontSize > MinimumEpubFontSize;

    public bool CanIncreaseEpubFontSize =>
        CanAdjustEpubFontSize
        && EpubFontSize < MaximumEpubFontSize;

    public bool CanResetEpubFontSize =>
        CanAdjustEpubFontSize
        && Math.Abs(EpubFontSize - DefaultEpubFontSize) > double.Epsilon;

    public bool CanSaveEpubReadingSettings =>
        _preferences is not null
        && _uiWrites is not null
        && IsOpen
        && !IsLoading
        && ActiveFormat == EBookFormat.Epub
        && !IsSavingEpubReadingSettings;

    public Visibility EpubReadingSettingsNoticeVisibility =>
        IsOpen
        && ActiveFormat == EBookFormat.Epub
        && EpubReadingSettingsNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private bool CanAdjustEpubFontSize =>
        IsOpen
        && !IsLoading
        && ActiveFormat == EBookFormat.Epub;

    [RelayCommand(CanExecute = nameof(CanDecreaseEpubFontSize))]
    private void DecreaseEpubFontSize() =>
        EpubFontSize = Math.Max(
            MinimumEpubFontSize,
            EpubFontSize - EpubFontSizeStep);

    [RelayCommand(CanExecute = nameof(CanIncreaseEpubFontSize))]
    private void IncreaseEpubFontSize() =>
        EpubFontSize = Math.Min(
            MaximumEpubFontSize,
            EpubFontSize + EpubFontSizeStep);

    [RelayCommand(CanExecute = nameof(CanResetEpubFontSize))]
    private void ResetEpubFontSize() =>
        EpubFontSize = DefaultEpubFontSize;

    private void NotifyEpubFontSizeCommandsChanged()
    {
        DecreaseEpubFontSizeCommand.NotifyCanExecuteChanged();
        IncreaseEpubFontSizeCommand.NotifyCanExecuteChanged();
        ResetEpubFontSizeCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSaveEpubReadingSettings));
        SaveEpubReadingSettingsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSaveEpubReadingSettings))]
    private async Task SaveEpubReadingSettingsAsync(
        CancellationToken cancellationToken)
    {
        if (_preferences is null
            || _uiWrites is null
            || !CanSaveEpubReadingSettings)
        {
            return;
        }

        long generation = Volatile.Read(ref _generation);
        EBookReaderSession? session = _session;
        double fontSize = EpubFontSize;
        string colorScheme =
            PreferenceFromPalette(EpubReadingPalette);
        IsSavingEpubReadingSettings = true;
        EpubReadingSettingsNotice = string.Empty;
        try
        {
            await using IMediaOperationLease lease =
                _uiWrites.Begin(cancellationToken);
            UiPreferencesApplyResult result =
                await _preferences.SaveReadingSettingsAsync(
                    fontSize,
                    colorScheme,
                    lease.CancellationToken);
            if (!IsReadingSettingsSaveCurrent(
                    generation,
                    session))
            {
                return;
            }

            EpubReadingSettingsNotice = result.Persisted
                ? _strings.Get(
                    UiTextKey.EBookReaderReadingSettingsSaved)
                : StringComparer.Ordinal.Equals(
                    result.ErrorCode,
                    "ui_preferences.session_only")
                    ? _strings.Get(
                        UiTextKey
                            .EBookReaderReadingSettingsSessionOnly)
                    : string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey
                                .EBookReaderReadingSettingsSaveFailedFormat),
                        result.ErrorCode
                            ?? _strings.Get(
                                UiTextKey.DataSpacesUnknownValue));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (IsReadingSettingsSaveCurrent(generation, session))
            {
                EpubReadingSettingsNotice = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.EBookReaderReadingSettingsSaveFailedFormat),
                    exception.Message);
            }
        }
        finally
        {
            IsSavingEpubReadingSettings = false;
        }
    }

    private bool IsReadingSettingsSaveCurrent(
        long generation,
        EBookReaderSession? session) =>
        IsOpen
        && !IsLoading
        && ActiveFormat == EBookFormat.Epub
        && generation == Volatile.Read(ref _generation)
        && ReferenceEquals(session, _session);

    private static EBookReaderPalette PaletteFromPreference(
        string colorScheme) =>
        colorScheme switch
        {
            UiPreferencesReadingColorScheme.White =>
                EBookReaderPalette.White,
            UiPreferencesReadingColorScheme.Paper =>
                EBookReaderPalette.Paper,
            UiPreferencesReadingColorScheme.Dark =>
                EBookReaderPalette.Dark,
            _ => EBookReaderPalette.ApplicationDefault
        };

    private static string PreferenceFromPalette(
        EBookReaderPalette palette) =>
        palette switch
        {
            EBookReaderPalette.White =>
                UiPreferencesReadingColorScheme.White,
            EBookReaderPalette.Paper =>
                UiPreferencesReadingColorScheme.Paper,
            EBookReaderPalette.Dark =>
                UiPreferencesReadingColorScheme.Dark,
            _ => UiPreferencesReadingColorScheme.ApplicationDefault
        };

    public Visibility BookmarkEmptyVisibility =>
        IsOpen && Bookmarks.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool HasActiveBookmarkFilter =>
        !IsBookmarkFilterTooLong
        && BookmarkFilterText.Trim().Length > 0;

    public bool IsBookmarkFilterTooLong =>
        BookmarkFilterText.Length > MaximumBookmarkFilterLength;

    public int BookmarkMatchCount =>
        VisibleBookmarks.Count;

    public int BookmarkTotalCount =>
        Bookmarks.Count;

    public string BookmarkMatchSummary =>
        HasActiveBookmarkFilter
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.EBookReaderBookmarkFilterSummaryFormat),
                BookmarkMatchCount,
                BookmarkTotalCount)
            : IsBookmarkFilterTooLong
                ? string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey
                            .EBookReaderBookmarkFilterSummaryFormat),
                    0,
                    BookmarkTotalCount)
            : string.Empty;

    public Visibility BookmarkFilterClearVisibility =>
        BookmarkFilterText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility BookmarkMatchSummaryVisibility =>
        IsOpen
        && Bookmarks.Count > 0
        && (HasActiveBookmarkFilter || IsBookmarkFilterTooLong)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility BookmarkNoMatchesVisibility =>
        IsOpen
        && !IsLoading
        && Bookmarks.Count > 0
        && (IsBookmarkFilterTooLong
            || HasActiveBookmarkFilter
                && VisibleBookmarks.Count == 0)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string BookmarkFilterNoMatchesText =>
        IsBookmarkFilterTooLong
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey
                        .EBookReaderBookmarkFilterTooLongFormat),
                MaximumBookmarkFilterLength)
            : _strings.Get(
                UiTextKey.EBookReaderBookmarkFilterNoMatches);

    public bool CanClearBookmarkFilter =>
        BookmarkFilterText.Length > 0;

    public Visibility BookmarkNoticeVisibility =>
        BookmarkNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility BookmarkRenameVisibility =>
        IsOpen
        && !IsLoading
        && _session is not null
        && SelectedBookmark is { } selected
        && selected.Identity == PositionIdentity(_session.Document)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanAddBookmark =>
        IsOpen
        && !IsLoading
        && _session is not null
        && _hasDisplayedCurrentPosition
        && PageCount > 0
        && PageIndex >= 0
        && PageIndex < PageCount
        && BookmarkLabel.Length
            <= EBookReaderLimits.MaximumBookmarkLabelCharacters;

    public bool HasChapterTextSelection =>
        IsOpen
        && !IsLoading
        && ActiveFormat == EBookFormat.Epub
        && EBookReaderBookmarkSelectionRules.IsValidRange(
            ChapterText,
            _chapterTextSelectionStart,
            _chapterTextSelectionLength);

    public bool CanJumpToBookmark =>
        IsOpen
        && !IsLoading
        && _session is not null
        && PageCount > 0
        && SelectedBookmark is { } selected
        && selected.Identity
            == PositionIdentity(_session.Document);

    public bool CanGoToPreviousBookmark =>
        CanNavigateVisibleBookmarksBase()
        && TryFindAdjacentVisibleBookmark(
            forward: false,
            out _);

    public bool CanGoToNextBookmark =>
        CanNavigateVisibleBookmarksBase()
        && TryFindAdjacentVisibleBookmark(
            forward: true,
            out _);

    public bool CanDeleteBookmark =>
        IsOpen
        && !IsLoading
        && !_isDeletingBookmark
        && _session is not null
        && SelectedBookmark is not null;

    public bool CanRenameBookmark =>
        BookmarkRenameVisibility == Visibility.Visible
        && SelectedBookmark is { } selected
        && BookmarkRenameLabel.Trim() is { Length: > 0 } label
        && label.Length
            <= EBookReaderLimits.MaximumBookmarkLabelCharacters
        && !StringComparer.Ordinal.Equals(
            label,
            selected.Bookmark.Label);

    [RelayCommand(CanExecute = nameof(CanAddBookmark))]
    private async Task AddBookmarkAsync()
    {
        if (_session is not { } session || !CanAddBookmark)
            return;
        CancelBookmarkNavigationRetry();

        long generation = Volatile.Read(ref _generation);
        string bookmarkLabelDraft = BookmarkLabel;
        string label = bookmarkLabelDraft.Trim();
        int pageIndexSnapshot = PageIndex;
        int pageCountSnapshot = PageCount;
        if (label.Length == 0)
            label = PagePositionText;
        string chapterTextSnapshot = ChapterText;
        int selectionStart0 = _chapterTextSelectionStart;
        int selectionLength = _chapterTextSelectionLength;
        EBookReaderBookmarkSelection? selection = null;
        if (selectionLength > 0
            && !EBookReaderBookmarkSelectionRules.TryCreate(
                chapterTextSnapshot,
                selectionStart0,
                selectionLength,
                out selection))
        {
            BookmarkNotice = _strings.Get(
                UiTextKey.EBookReaderBookmarkSelectionInvalid);
            return;
        }
        var request = new BookmarkAddIntentRequest(
            _bookmarkAddIntentVersion,
            bookmarkLabelDraft,
            label,
            pageIndexSnapshot,
            pageCountSnapshot,
            chapterTextSnapshot,
            selectionStart0,
            selectionLength,
            selection);
        CancellationToken cancellationToken =
            _operationCancellation?.Token ?? CancellationToken.None;
        EBookReaderBookmarkAddResult result;
        try
        {
            result = selection is null
                ? await _reader.AddBookmarkAsync(
                    session,
                    PageIndex,
                    PageCount,
                    label,
                    cancellationToken)
                : await _reader.AddSelectionBookmarkAsync(
                    session,
                    PageIndex,
                    PageCount,
                    label,
                    chapterTextSnapshot,
                    selection.Start0,
                    selection.Length,
                    cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            if (IsBookmarkAddIntentCurrent(
                    request,
                    generation,
                    session))
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkPersistenceFailed);
            }
            return;
        }
        bool intentCurrent = IsBookmarkAddIntentCurrent(
            request,
            generation,
            session);
        if (!IsBookmarkAddSessionCurrent(
                generation,
                session))
        {
            return;
        }
        if (result.Status
            == EBookReaderBookmarkAddStatus.LimitReached)
        {
            if (intentCurrent)
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkFull);
            }
            return;
        }
        if (result.Status
                != EBookReaderBookmarkAddStatus.Added
            || result.Bookmark is not { } added)
        {
            if (intentCurrent)
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkUnavailable);
            }
            return;
        }

        if (intentCurrent)
        {
            BookmarkLabel = string.Empty;
            SetObservedChapterTextSelection(
                0,
                0,
                notify: true);
        }
        BookmarkRefreshOutcome refresh =
            await RefreshBookmarksAsync(
                selectedId: intentCurrent ? added.Id : null,
                showFailureNotice: false);
        if (!IsBookmarkAddSessionCurrent(
                generation,
                session)
            || cancellationToken.IsCancellationRequested
            || refresh == BookmarkRefreshOutcome.StaleOrCanceled)
        {
            return;
        }
        BookmarkNotice = _strings.Get(
            refresh == BookmarkRefreshOutcome.Published
                ? UiTextKey.EBookReaderBookmarkSaved
                : intentCurrent
                    ? UiTextKey.EBookReaderBookmarkRefreshFailed
                    : UiTextKey.EBookReaderBookmarkSaved);
    }

    private bool IsBookmarkAddSessionCurrent(
        long generation,
        EBookReaderSession session) =>
        generation == Volatile.Read(ref _generation)
        && ReferenceEquals(_session, session)
        && ActiveFormat == session.Document.Format;

    private bool IsBookmarkAddIntentCurrent(
        BookmarkAddIntentRequest request,
        long generation,
        EBookReaderSession session) =>
        IsBookmarkAddSessionCurrent(generation, session)
        && request.IntentVersion == _bookmarkAddIntentVersion
        && request.PageIndex == PageIndex
        && request.PageCount == PageCount
        && StringComparer.Ordinal.Equals(
            request.BookmarkLabelDraft,
            BookmarkLabel)
        && StringComparer.Ordinal.Equals(
            request.ChapterTextSnapshot,
            ChapterText)
        && request.SelectionStart0 == _chapterTextSelectionStart
        && request.SelectionLength == _chapterTextSelectionLength;

    [RelayCommand(CanExecute = nameof(CanClearBookmarkFilter))]
    private void ClearBookmarkFilter()
    {
        BookmarkFilterText = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanGoToPreviousBookmark))]
    private Task PreviousBookmarkAsync() =>
        GoToAdjacentBookmarkAsync(forward: false);

    [RelayCommand(CanExecute = nameof(CanGoToNextBookmark))]
    private Task NextBookmarkAsync() =>
        GoToAdjacentBookmarkAsync(forward: true);

    private async Task GoToAdjacentBookmarkAsync(bool forward)
    {
        if (!TryCaptureVisibleBookmarkNavigation(
                forward,
                out BookmarkNavigationRequest? request)
            || request is null)
        {
            return;
        }
        long expectedSelectionRevision;
        try
        {
            expectedSelectionRevision = checked(
                request.SelectionRevision + 1);
        }
        catch (OverflowException)
        {
            return;
        }

        CancelBookmarkNavigationRetry();
        _retryChapterIndex0 = null;
        SelectedBookmark = request.Target;
        if (IsLoading
            || !IsBookmarkNavigationRequestCurrent(
                request,
                expectedSelectionRevision))
        {
            return;
        }

        bool IsRequestCurrent() =>
            IsBookmarkNavigationRequestCurrent(
                request,
                expectedSelectionRevision);
        EBookReaderBookmarkViewModel target = request.Target;
        int targetIndex = target.Bookmark.PositionIndex0;
        BookmarkNotice = string.Empty;
        bool targetReady = IsPublishedBookmarkPositionReady(
            targetIndex);
        bool navigated;
        try
        {
            navigated = targetReady
                || await NavigateToPositionAsync(
                    targetIndex,
                    allowRetryCurrent: false,
                    publishGuard: IsRequestCurrent,
                    forceReloadCurrent:
                        PageIndex == targetIndex && !targetReady);
        }
        catch
        {
            navigated = false;
        }
        if (IsLoading || !IsRequestCurrent())
            return;
        if (!navigated
            || !IsPublishedBookmarkPositionReady(targetIndex))
        {
            string failureNotice = _strings.Get(
                UiTextKey.EBookReaderBookmarkUnavailable);
            BookmarkNotice = failureNotice;
            if (CanRetry)
            {
                _pendingBookmarkNavigationRetry =
                    new BookmarkNavigationRetry(
                        request,
                        expectedSelectionRevision,
                        target.Bookmark.Id,
                        target.Bookmark.PositionIndex0,
                        target.Bookmark.PositionCount,
                        target.Bookmark.Selection,
                        ErrorMessage,
                        failureNotice,
                        _bookmarkNoticeVersion,
                        CanRetry);
            }
            return;
        }

        ApplyBookmarkTargetPresentation(target);
    }

    private bool IsBookmarkNavigationRetryCurrent(
        BookmarkNavigationRetry retry) =>
        ReferenceEquals(_pendingBookmarkNavigationRetry, retry)
        && _bookmarkNoticeVersion == retry.FailureNoticeVersion
        && StringComparer.Ordinal.Equals(
            BookmarkNotice,
            retry.FailureNotice)
        && IsBookmarkNavigationRequestCurrent(
            retry.Request,
            retry.ExpectedSelectionRevision)
        && retry.BookmarkId == retry.Request.Target.Bookmark.Id
        && retry.PositionIndex0
            == retry.Request.Target.Bookmark.PositionIndex0
        && retry.PositionCount
            == retry.Request.Target.Bookmark.PositionCount
        && Equals(
            retry.Selection,
            retry.Request.Target.Bookmark.Selection);

    private void CancelBookmarkNavigationRetry(
        BookmarkNavigationRetry? expected = null)
    {
        if (_pendingBookmarkNavigationRetry is not { } retry
            || expected is not null
                && !ReferenceEquals(retry, expected))
        {
            return;
        }
        _pendingBookmarkNavigationRetry = null;
        ClearBookmarkNavigationRetryPresentation(retry);
    }

    private void ClearBookmarkNavigationRetryPresentation(
        BookmarkNavigationRetry retry)
    {
        if (_bookmarkNoticeVersion == retry.FailureNoticeVersion
            && StringComparer.Ordinal.Equals(
                BookmarkNotice,
                retry.FailureNotice))
        {
            BookmarkNotice = string.Empty;
        }
        if (retry.FailureCanRetry
            && CanRetry
            && StringComparer.Ordinal.Equals(
                ErrorMessage,
                retry.FailureErrorMessage))
        {
            ErrorMessage = string.Empty;
            CanRetry = false;
        }
    }

    private void ApplyBookmarkTargetPresentation(
        EBookReaderBookmarkViewModel target)
    {
        if (target.Bookmark.Selection is { } selection)
        {
            if (ActiveFormat != EBookFormat.Epub
                || !EBookReaderBookmarkSelectionRules.Matches(
                    ChapterText,
                    selection))
            {
                if (ActiveFormat == EBookFormat.Epub)
                    ClearChapterSelection();
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkSelectionUnavailable);
                return;
            }

            ChapterSelectionStart = selection.Start0;
            ChapterSelectionLength = selection.Length;
            ChapterSelectionVersion += 1;
            _bookmarkSelectionPresentationVersion =
                ChapterSelectionVersion;
            SetObservedChapterTextSelection(
                selection.Start0,
                selection.Length,
                notify: true);
            BookmarkNotice = _strings.Get(
                UiTextKey.EBookReaderBookmarkSelectionRestored);
            return;
        }

        if (ActiveFormat == EBookFormat.Epub)
            ClearChapterSelection();
    }

    [RelayCommand(CanExecute = nameof(CanJumpToBookmark))]
    private async Task JumpToBookmarkAsync()
    {
        CancelBookmarkNavigationRetry();
        EBookReaderBookmarkViewModel? selected = SelectedBookmark;
        if (selected is null
            || _session is not { } session
            || selected.Identity
                != PositionIdentity(session.Document)
            || selected.Bookmark.PositionIndex0 < 0
            || selected.Bookmark.PositionIndex0 >= PageCount)
        {
            BookmarkNotice = _strings.Get(
                UiTextKey.EBookReaderBookmarkUnavailable);
            return;
        }

        long generation = Volatile.Read(ref _generation);
        BookmarkNotice = string.Empty;
        bool navigated;
        try
        {
            navigated = await NavigateToPositionAsync(
                selected.Bookmark.PositionIndex0,
                allowRetryCurrent: false);
        }
        catch
        {
            navigated = false;
        }
        if (generation != Volatile.Read(ref _generation)
            || !ReferenceEquals(_session, session)
            || ActiveFormat != session.Document.Format)
        {
            return;
        }
        if (!navigated)
        {
            BookmarkNotice = _strings.Get(
                UiTextKey.EBookReaderBookmarkUnavailable);
            return;
        }
        if (selected.Bookmark.Selection is { } selection)
        {
            if (PageIndex != selected.Bookmark.PositionIndex0
                || !EBookReaderBookmarkSelectionRules.Matches(
                    ChapterText,
                    selection))
            {
                ClearChapterSelection();
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkSelectionUnavailable);
                return;
            }

            ChapterSelectionStart = selection.Start0;
            ChapterSelectionLength = selection.Length;
            ChapterSelectionVersion += 1;
            _bookmarkSelectionPresentationVersion =
                ChapterSelectionVersion;
            SetObservedChapterTextSelection(
                selection.Start0,
                selection.Length,
                notify: true);
            BookmarkNotice = _strings.Get(
                UiTextKey.EBookReaderBookmarkSelectionRestored);
            return;
        }

        ClearChapterSelection();
    }

    public void CompleteBookmarkSelectionPresentation(int version)
    {
        if (_bookmarkSelectionPresentationVersion == version)
            _bookmarkSelectionPresentationVersion = -1;
    }

    public void RejectBookmarkSelectionPresentation(int version)
    {
        if (_bookmarkSelectionPresentationVersion != version
            || ChapterSelectionVersion != version)
        {
            return;
        }
        _bookmarkSelectionPresentationVersion = -1;
        ChapterSelectionStart = 0;
        ChapterSelectionLength = 0;
        ChapterSelectionVersion += 1;
        SetObservedChapterTextSelection(0, 0, notify: true);
        BookmarkNotice = _strings.Get(
            UiTextKey.EBookReaderBookmarkSelectionUnavailable);
    }

    [RelayCommand(CanExecute = nameof(CanRenameBookmark))]
    private async Task RenameBookmarkAsync()
    {
        EBookReaderBookmarkViewModel? selected = SelectedBookmark;
        if (selected is null
            || _session is not { } session
            || selected.Identity != PositionIdentity(session.Document))
        {
            return;
        }

        string label = BookmarkRenameLabel.Trim();
        if (label.Length == 0
            || label.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters
            || StringComparer.Ordinal.Equals(
                label,
                selected.Bookmark.Label))
        {
            return;
        }
        CancelBookmarkNavigationRetry();

        long generation = Volatile.Read(ref _generation);
        CancellationToken cancellationToken =
            _operationCancellation?.Token ?? CancellationToken.None;
        bool IsRenameIntentCurrent() =>
            generation == Volatile.Read(ref _generation)
            && ReferenceEquals(_session, session)
            && ActiveFormat == session.Document.Format
            && (SelectedBookmark is { } current
                ? current.Bookmark.Id == selected.Bookmark.Id
                    && StringComparer.Ordinal.Equals(
                        BookmarkRenameLabel.Trim(),
                        label)
                : SelectedBookmark is null
                    && _filteredOutBookmarkId
                        == selected.Bookmark.Id
                    && _bookmarkRenameDrafts.TryGetValue(
                        selected.Bookmark.Id,
                        out string? draft)
                    && StringComparer.Ordinal.Equals(
                        draft.Trim(),
                        label));
        EBookReaderBookmarkRenameResult result;
        try
        {
            result = await _reader.RenameBookmarkAsync(
                session,
                selected.Bookmark,
                label,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            if (IsRenameIntentCurrent())
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkPersistenceFailed);
            }
            return;
        }
        if (generation != Volatile.Read(ref _generation)
            || !ReferenceEquals(_session, session)
            || ActiveFormat != session.Document.Format)
        {
            return;
        }
        if (result.Status
            == EBookReaderBookmarkRenameStatus.Conflict)
        {
            if (IsRenameIntentCurrent())
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkRenameConflict);
            }
            return;
        }
        if (result.Status
            == EBookReaderBookmarkRenameStatus.Unavailable)
        {
            if (IsRenameIntentCurrent())
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkUnavailable);
            }
            return;
        }
        if (result.Status
                != EBookReaderBookmarkRenameStatus.Renamed
            || result.Bookmark is not { } renamed)
        {
            if (IsRenameIntentCurrent())
                BookmarkRenameLabel = selected.Bookmark.Label;
            return;
        }

        bool submittedDraftIsCurrent = IsRenameIntentCurrent();
        if (_bookmarkRenameDrafts.TryGetValue(
                selected.Bookmark.Id,
                out string? submittedDraft)
            && StringComparer.Ordinal.Equals(
                submittedDraft,
                label))
        {
            _bookmarkRenameDrafts.Remove(selected.Bookmark.Id);
        }
        if (submittedDraftIsCurrent)
        {
            _suppressBookmarkDraftCapture = true;
            try
            {
                BookmarkRenameLabel = renamed.Label;
            }
            finally
            {
                _suppressBookmarkDraftCapture = false;
            }
        }
        BookmarkRefreshOutcome refresh =
            await RefreshBookmarksAsync(
                showFailureNotice: false);
        if (cancellationToken.IsCancellationRequested
            || refresh == BookmarkRefreshOutcome.StaleOrCanceled)
        {
            return;
        }
        bool targetSelectionIsCurrent =
            SelectedBookmark?.Bookmark.Id == selected.Bookmark.Id
            || SelectedBookmark is null
                && _filteredOutBookmarkId == selected.Bookmark.Id;
        bool targetHasNewerDraft =
            _bookmarkRenameDrafts.TryGetValue(
                selected.Bookmark.Id,
                out string? newerDraft)
            && !StringComparer.Ordinal.Equals(
                newerDraft,
                renamed.Label);
        if (!submittedDraftIsCurrent
            || generation != Volatile.Read(ref _generation)
            || !ReferenceEquals(_session, session)
            || ActiveFormat != session.Document.Format
            || !targetSelectionIsCurrent
            || targetHasNewerDraft
            || SelectedBookmark is not null
                && !StringComparer.Ordinal.Equals(
                    BookmarkRenameLabel,
                    renamed.Label))
        {
            return;
        }
        BookmarkNotice = _strings.Get(
            refresh == BookmarkRefreshOutcome.Published
                ? UiTextKey.EBookReaderBookmarkRenamed
                : UiTextKey.EBookReaderBookmarkRefreshFailed);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteBookmark))]
    private async Task DeleteBookmarkAsync()
    {
        EBookReaderBookmarkViewModel? selected = SelectedBookmark;
        if (selected is null || _session is not { } session)
            return;

        EBookReaderPositionIdentity identity =
            PositionIdentity(session.Document);
        long generation = Volatile.Read(ref _generation);
        if (selected.Identity != identity)
        {
            BookmarkNotice = _strings.Get(
                UiTextKey.EBookReaderBookmarkUnavailable);
            return;
        }

        EBookReaderBookmark bookmark = selected.Bookmark;
        string positionText = selected.PositionText;
        string bookTitle = Title;
        long selectionRevision = _bookmarkSelectionRevision;
        CancellationToken cancellationToken =
            _operationCancellation?.Token ?? CancellationToken.None;
        bool IsDeleteIntentCurrent() =>
            generation == Volatile.Read(ref _generation)
            && ReferenceEquals(_session, session)
            && ActiveFormat == session.Document.Format
            && selectionRevision == _bookmarkSelectionRevision
            && SelectedBookmark is { } current
            && current.Bookmark.Id == bookmark.Id
            && current.Bookmark.PositionIndex0
                == bookmark.PositionIndex0
            && current.Bookmark.PositionCount
                == bookmark.PositionCount
            && Equals(
                current.Bookmark.Selection,
                bookmark.Selection)
            && StringComparer.Ordinal.Equals(
                current.Bookmark.Label,
                bookmark.Label);

        _isDeletingBookmark = true;
        DeleteBookmarkCommand.NotifyCanExecuteChanged();
        try
        {
            bool confirmed;
            try
            {
                confirmed = await _bookmarkDeleteConfirmation.ConfirmAsync(
                    new EBookReaderBookmarkDeletePrompt(
                        bookTitle,
                        bookmark.Label,
                        positionText),
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                if (IsDeleteIntentCurrent())
                {
                    BookmarkNotice = _strings.Get(
                        UiTextKey.EBookReaderBookmarkPersistenceFailed);
                }
                return;
            }
            if (!confirmed
                || cancellationToken.IsCancellationRequested
                || !IsDeleteIntentCurrent())
            {
                return;
            }
            CancelBookmarkNavigationRetry();

            EBookReaderBookmarkDeleteResult result;
            try
            {
                result = await _reader.DeleteBookmarkAsync(
                    session,
                    bookmark,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                if (IsDeleteIntentCurrent())
                {
                    BookmarkNotice = _strings.Get(
                        UiTextKey.EBookReaderBookmarkPersistenceFailed);
                }
                return;
            }
            if (result.Status
                == EBookReaderBookmarkDeleteStatus.Conflict)
            {
                if (IsDeleteIntentCurrent())
                {
                    BookmarkNotice = _strings.Get(
                        UiTextKey.EBookReaderBookmarkDeleteConflict);
                }
                return;
            }
            if (result.Status
                != EBookReaderBookmarkDeleteStatus.Deleted)
            {
                if (IsDeleteIntentCurrent())
                {
                    BookmarkNotice = _strings.Get(
                        UiTextKey.EBookReaderBookmarkUnavailable);
                }
                return;
            }

            bool submittedStateIsCurrent = IsDeleteIntentCurrent();
            BookmarkRefreshOutcome refresh =
                await RefreshBookmarksAsync(
                    showFailureNotice: false);
            if (generation != Volatile.Read(ref _generation)
                || !ReferenceEquals(_session, session)
                || ActiveFormat != session.Document.Format
                || cancellationToken.IsCancellationRequested
                || refresh == BookmarkRefreshOutcome.StaleOrCanceled)
            {
                return;
            }
            if (!submittedStateIsCurrent)
                return;
            BookmarkNotice = _strings.Get(
                refresh == BookmarkRefreshOutcome.Published
                    ? UiTextKey.EBookReaderBookmarkDeleted
                    : UiTextKey.EBookReaderBookmarkRefreshFailed);
        }
        finally
        {
            _isDeletingBookmark = false;
            DeleteBookmarkCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanNavigateVisibleBookmarksBase() =>
        IsOpen
        && !IsLoading
        && _session is { } session
        && PageCount > 0
        && ActiveFormat == session.Document.Format
        && VisibleBookmarks.Count > 0;

    private bool TryCaptureVisibleBookmarkNavigation(
        bool forward,
        out BookmarkNavigationRequest? request)
    {
        request = null;
        if (!CanNavigateVisibleBookmarksBase()
            || !TryFindAdjacentVisibleBookmark(
                forward,
                out EBookReaderBookmarkViewModel? target)
            || target is null
            || _session is not { } session
            || _operationCancellation is { IsCancellationRequested: true })
        {
            return false;
        }

        request = new BookmarkNavigationRequest(
            session,
            PositionIdentity(session.Document),
            Volatile.Read(ref _generation),
            ActiveFormat,
            PageCount,
            Volatile.Read(ref _operationCancellation),
            Volatile.Read(ref _bookmarkSelectionRevision),
            Volatile.Read(ref _bookmarkProjectionRevision),
            target);
        return true;
    }

    private bool IsBookmarkNavigationRequestCurrent(
        BookmarkNavigationRequest request,
        long expectedSelectionRevision) =>
        IsOpen
        && request.Generation == Volatile.Read(ref _generation)
        && ReferenceEquals(_session, request.Session)
        && ActiveFormat == request.Format
        && PageCount == request.PageCount
        && ReferenceEquals(
            _operationCancellation,
            request.OperationSource)
        && (request.OperationSource is null
            || !request.OperationSource.IsCancellationRequested)
        && request.Identity
            == PositionIdentity(request.Session.Document)
        && request.ProjectionRevision
            == Volatile.Read(ref _bookmarkProjectionRevision)
        && expectedSelectionRevision
            == Volatile.Read(ref _bookmarkSelectionRevision)
        && ReferenceEquals(SelectedBookmark, request.Target)
        && ReferenceEquals(
            SelectedVisibleBookmark,
            request.Target)
        && IsSelectedVisibleBookmark(request.Target)
        && IsBookmarkTargetNavigable(request.Target);

    private bool TryFindAdjacentVisibleBookmark(
        bool forward,
        out EBookReaderBookmarkViewModel? target)
    {
        target = null;
        if (VisibleBookmarks.Count == 0)
        {
            return false;
        }
        if (SelectedBookmark is null)
        {
            target = forward
                ? VisibleBookmarks[0]
                : VisibleBookmarks[^1];
            return IsBookmarkTargetNavigable(target);
        }

        int index = -1;
        for (int position = 0;
            position < VisibleBookmarks.Count;
            position++)
        {
            if (ReferenceEquals(
                    VisibleBookmarks[position],
                    SelectedBookmark))
            {
                index = position;
                break;
            }
        }
        if (index < 0)
            return false;
        int targetIndex = index + (forward ? 1 : -1);
        if (targetIndex < 0
            || targetIndex >= VisibleBookmarks.Count)
        {
            return false;
        }
        target = VisibleBookmarks[targetIndex];
        return IsBookmarkTargetNavigable(target);
    }

    private bool IsSelectedVisibleBookmark(
        EBookReaderBookmarkViewModel bookmark)
    {
        for (int position = 0;
            position < VisibleBookmarks.Count;
            position++)
        {
            if (ReferenceEquals(
                    VisibleBookmarks[position],
                    bookmark))
            {
                return true;
            }
        }
        return false;
    }

    private bool IsBookmarkTargetNavigable(
        EBookReaderBookmarkViewModel bookmark) =>
        _session is { } session
        && PageCount > 0
        && bookmark.Identity
            == PositionIdentity(session.Document)
        && bookmark.Bookmark.PositionCount == PageCount
        && bookmark.Bookmark.PositionIndex0 >= 0
        && bookmark.Bookmark.PositionIndex0 < PageCount;

    private bool IsPublishedBookmarkPositionReady(int positionIndex0)
    {
        if (!IsOpen
            || IsLoading
            || _session is not { } session
            || ActiveFormat != session.Document.Format
            || PageIndex != positionIndex0
            || !_hasDisplayedCurrentPosition
            || ErrorMessage.Length > 0
            || CanRetry)
        {
            return false;
        }
        return ActiveFormat switch
        {
            EBookFormat.Pdf =>
                _document is not null && PageImage is not null,
            EBookFormat.Epub =>
                ChapterText.Length > 0,
            _ => false
        };
    }

    private static EBookReaderBookmarkViewModel[]
        SortBookmarksForDisplay(
            IEnumerable<EBookReaderBookmarkViewModel> bookmarks,
            EBookFormat format)
    {
        if (format == EBookFormat.Pdf)
        {
            return bookmarks
                .OrderBy(item => item.Bookmark.PositionIndex0)
                .ThenBy(item => item.Bookmark.Id)
                .ToArray();
        }
        return bookmarks
            .OrderBy(item => item.Bookmark.PositionIndex0)
            .ThenBy(item => item.Bookmark.Selection is null ? 0 : 1)
            .ThenBy(item =>
                item.Bookmark.Selection?.Start0 ?? -1)
            .ThenBy(item => item.Bookmark.Id)
            .ToArray();
    }

    private void NotifyBookmarkNavigationStateChanged()
    {
        OnPropertyChanged(nameof(SelectedBookmarkPositionText));
        OnPropertyChanged(nameof(SelectedBookmarkPositionVisibility));
        OnPropertyChanged(nameof(BookmarkNavigationVisibility));
        PreviousBookmarkCommand.NotifyCanExecuteChanged();
        NextBookmarkCommand.NotifyCanExecuteChanged();
    }

    private IReadOnlyList<EBookReaderBookmarkViewModel>
        FilterBookmarks(
            IReadOnlyList<EBookReaderBookmarkViewModel> bookmarks)
    {
        string query = BookmarkFilterText.Trim();
        if (IsBookmarkFilterTooLong)
            return Array.Empty<EBookReaderBookmarkViewModel>();
        IEnumerable<EBookReaderBookmarkViewModel> matching =
            query.Length == 0
                ? bookmarks
                : bookmarks.Where(item =>
                    item.Bookmark.Label.Contains(
                        query,
                        StringComparison.OrdinalIgnoreCase));
        return SortBookmarksForDisplay(
            matching,
            ActiveFormat);
    }

    private void CaptureBookmarkRenameDraft(
        EBookReaderBookmarkViewModel selected)
    {
        if (StringComparer.Ordinal.Equals(
                BookmarkRenameLabel,
                selected.Bookmark.Label))
        {
            _bookmarkRenameDrafts.Remove(selected.Bookmark.Id);
        }
        else
        {
            _bookmarkRenameDrafts[selected.Bookmark.Id] =
                BookmarkRenameLabel;
        }
    }

    private void PurgeBookmarkRenameDrafts(
        IReadOnlyList<EBookReaderBookmarkViewModel> items)
    {
        HashSet<Guid> available = items
            .Select(item => item.Bookmark.Id)
            .ToHashSet();
        foreach (Guid bookmarkId in
                 _bookmarkRenameDrafts.Keys.ToArray())
        {
            if (!available.Contains(bookmarkId))
                _bookmarkRenameDrafts.Remove(bookmarkId);
        }
        foreach (EBookReaderBookmarkViewModel item in items)
        {
            if (_bookmarkRenameDrafts.TryGetValue(
                    item.Bookmark.Id,
                    out string? draft)
                && StringComparer.Ordinal.Equals(
                    draft,
                    item.Bookmark.Label))
            {
                _bookmarkRenameDrafts.Remove(item.Bookmark.Id);
            }
        }
    }

    private void RebuildVisibleBookmarks()
    {
        CancelBookmarkNavigationRetry();
        checked
        {
            _bookmarkProjectionRevision += 1;
        }
        EBookReaderBookmarkViewModel? selected = SelectedBookmark;
        if (selected is not null)
            CaptureBookmarkRenameDraft(selected);
        IReadOnlyList<EBookReaderBookmarkViewModel> visible =
            FilterBookmarks(Bookmarks);
        EBookReaderBookmarkViewModel? visibleSelection =
            selected is null
                ? null
                : visible.FirstOrDefault(item =>
                    item.Bookmark.Id == selected.Bookmark.Id);
        bool selectedIsHidden =
            selected is not null && visibleSelection is null;
        if (selectedIsHidden)
        {
            _filteredOutBookmarkId = selected!.Bookmark.Id;
        }
        else if (selected is not null)
        {
            _filteredOutBookmarkId = null;
        }
        else if (_filteredOutBookmarkId is Guid hiddenId
            && (!Bookmarks.Any(item =>
                    item.Bookmark.Id == hiddenId)
                || visible.Any(item =>
                    item.Bookmark.Id == hiddenId)))
        {
            _filteredOutBookmarkId = null;
        }

        _suppressVisibleBookmarkSelectionWriteback = true;
        try
        {
            VisibleBookmarks = visible;
            SelectedVisibleBookmark = visibleSelection;
        }
        finally
        {
            _suppressVisibleBookmarkSelectionWriteback = false;
        }

        if (selectedIsHidden)
        {
            SelectedBookmark = null;
        }
        else if (selected is not null
            && !ReferenceEquals(selected, visibleSelection))
        {
            SelectedBookmark = visibleSelection;
        }
        NotifyBookmarkFilterPresentationChanged();
    }

    private void PublishBookmarkFilterSelection(
        IReadOnlyList<EBookReaderBookmarkViewModel> items,
        Guid? selectionId)
    {
        CancelBookmarkNavigationRetry();
        checked
        {
            _bookmarkProjectionRevision += 1;
        }
        PurgeBookmarkRenameDrafts(items);
        IReadOnlyList<EBookReaderBookmarkViewModel> visible =
            FilterBookmarks(items);
        bool selectionExists = selectionId is Guid id
            && items.Any(item => item.Bookmark.Id == id);
        EBookReaderBookmarkViewModel? visibleSelection =
            selectionId is Guid selectedId
                ? visible.FirstOrDefault(item =>
                    item.Bookmark.Id == selectedId)
                : null;
        bool selectedIsHidden =
            selectionExists && visibleSelection is null;
        if (selectedIsHidden)
        {
            _filteredOutBookmarkId = selectionId;
        }
        else
        {
            _filteredOutBookmarkId = null;
        }

        _suppressVisibleBookmarkSelectionWriteback = true;
        try
        {
            VisibleBookmarks = visible;
            SelectedVisibleBookmark = visibleSelection;
        }
        finally
        {
            _suppressVisibleBookmarkSelectionWriteback = false;
        }

        SelectedBookmark = visibleSelection;
        if (!selectionExists)
        {
            BookmarkRenameLabel = string.Empty;
        }
        NotifyBookmarkFilterPresentationChanged();
    }

    private void SetSelectedVisibleBookmarkCore(
        EBookReaderBookmarkViewModel? value)
    {
        if (ReferenceEquals(_selectedVisibleBookmark, value))
            return;
        _selectedVisibleBookmark = value;
        OnPropertyChanged(nameof(SelectedVisibleBookmark));
    }

    private void SynchronizeSelectedVisibleBookmark(
        EBookReaderBookmarkViewModel? bookmark)
    {
        if (_suppressVisibleBookmarkSelectionWriteback)
            return;
        EBookReaderBookmarkViewModel? visible =
            bookmark is null
                ? null
                : VisibleBookmarks.FirstOrDefault(item =>
                    item.Bookmark.Id == bookmark.Bookmark.Id);
        _suppressVisibleBookmarkSelectionWriteback = true;
        try
        {
            SetSelectedVisibleBookmarkCore(visible);
        }
        finally
        {
            _suppressVisibleBookmarkSelectionWriteback = false;
        }
    }

    private void ResetBookmarkFilterState()
    {
        CancelBookmarkNavigationRetry();
        checked
        {
            _bookmarkProjectionRevision += 1;
        }
        _suppressBookmarkFilterRefresh = true;
        try
        {
            BookmarkFilterText = string.Empty;
        }
        finally
        {
            _suppressBookmarkFilterRefresh = false;
        }
        _filteredOutBookmarkId = null;
        _bookmarkRenameDrafts.Clear();
        _suppressVisibleBookmarkSelectionWriteback = true;
        try
        {
            VisibleBookmarks =
                Array.Empty<EBookReaderBookmarkViewModel>();
            SelectedVisibleBookmark = null;
        }
        finally
        {
            _suppressVisibleBookmarkSelectionWriteback = false;
        }
        NotifyBookmarkFilterPresentationChanged();
    }

    private void NotifyBookmarkFilterPresentationChanged()
    {
        OnPropertyChanged(nameof(HasActiveBookmarkFilter));
        OnPropertyChanged(nameof(IsBookmarkFilterTooLong));
        OnPropertyChanged(nameof(BookmarkMatchCount));
        OnPropertyChanged(nameof(BookmarkTotalCount));
        OnPropertyChanged(nameof(BookmarkMatchSummary));
        OnPropertyChanged(nameof(BookmarkFilterNoMatchesText));
        OnPropertyChanged(nameof(BookmarkFilterClearVisibility));
        OnPropertyChanged(nameof(BookmarkMatchSummaryVisibility));
        OnPropertyChanged(nameof(BookmarkNoMatchesVisibility));
        ClearBookmarkFilterCommand.NotifyCanExecuteChanged();
        NotifyBookmarkNavigationStateChanged();
    }

    private async Task<BookmarkRefreshOutcome> RefreshBookmarksAsync(
        Guid? selectedId = null,
        bool showFailureNotice = true,
        CancellationToken? cancellationTokenOverride = null)
    {
        CancelBookmarkNavigationRetry();
        long selectionRevisionAtStart =
            _bookmarkSelectionRevision;
        if (_session is not { } session || PageCount <= 0)
        {
            Bookmarks = Array.Empty<EBookReaderBookmarkViewModel>();
            PublishBookmarkFilterSelection(
                Bookmarks,
                selectionId: null);
            OnPropertyChanged(nameof(BookmarkEmptyVisibility));
            NotifyBookmarkCommandsChanged();
            return BookmarkRefreshOutcome.Failed;
        }

        EBookReaderPositionIdentity identity =
            PositionIdentity(session.Document);
        long generation = Volatile.Read(ref _generation);
        CancellationToken cancellationToken =
            cancellationTokenOverride
            ?? _operationCancellation?.Token
            ?? CancellationToken.None;
        IReadOnlyList<EBookReaderBookmark> persisted;
        try
        {
            persisted = await _reader.ListBookmarksAsync(
                session,
                cancellationToken);
            if (cancellationToken.IsCancellationRequested
                || generation != Volatile.Read(ref _generation)
                || !ReferenceEquals(_session, session)
                || ActiveFormat != session.Document.Format)
            {
                return BookmarkRefreshOutcome.StaleOrCanceled;
            }
            session.EnsureActive();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return BookmarkRefreshOutcome.StaleOrCanceled;
        }
        catch
        {
            if (showFailureNotice
                && !cancellationToken.IsCancellationRequested
                && generation == Volatile.Read(ref _generation)
                && ReferenceEquals(_session, session)
                && ActiveFormat == session.Document.Format)
            {
                Bookmarks =
                    Array.Empty<EBookReaderBookmarkViewModel>();
                PublishBookmarkFilterSelection(
                    Bookmarks,
                    selectionId: null);
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkPersistenceFailed);
                NotifyBookmarkCommandsChanged();
            }
            return BookmarkRefreshOutcome.Failed;
        }
        if (generation != Volatile.Read(ref _generation)
            || !ReferenceEquals(_session, session)
            || ActiveFormat != session.Document.Format)
        {
            return BookmarkRefreshOutcome.StaleOrCanceled;
        }
        if (cancellationToken.IsCancellationRequested)
            return BookmarkRefreshOutcome.StaleOrCanceled;
        EBookReaderBookmarkViewModel[] items = persisted
            .Where(item => item.PositionCount == PageCount)
            .Select(item =>
            {
                string format = _strings.Get(
                    identity.Format == EBookFormat.Epub
                        ? UiTextKey.EBookReaderChapterPositionFormat
                        : UiTextKey.EBookReaderPagePositionFormat);
                string positionText = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    format,
                    item.PositionIndex0 + 1,
                    item.PositionCount);
                if (item.Selection is not null)
                {
                    positionText = string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey.EBookReaderBookmarkSelectionPositionFormat),
                        positionText);
                }
                string accessibleName = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.EBookReaderBookmarkAccessibleNameFormat),
                    item.Label,
                    positionText);
                return new EBookReaderBookmarkViewModel(
                    item,
                    identity,
                    positionText,
                    accessibleName);
            })
            .ToArray();
        IReadOnlyList<EBookReaderBookmarkViewModel> filteredItems =
            FilterBookmarks(items);
        Guid? liveSelectionId = SelectedBookmark?.Bookmark.Id;
        if (liveSelectionId is null
            && _filteredOutBookmarkId is Guid hiddenId)
        {
            if (filteredItems.Any(item =>
                    item.Bookmark.Id == hiddenId))
            {
                _filteredOutBookmarkId = null;
            }
            else if (items.Any(item =>
                item.Bookmark.Id == hiddenId))
            {
                liveSelectionId = hiddenId;
            }
        }
        Guid? publicationSelectionId =
            selectedId is Guid explicitSelectionId
            && selectionRevisionAtStart
                == _bookmarkSelectionRevision
                ? explicitSelectionId
                : liveSelectionId;
        Bookmarks = items;
        PublishBookmarkFilterSelection(
            items,
            publicationSelectionId);
        OnPropertyChanged(nameof(BookmarkEmptyVisibility));
        NotifyBookmarkCommandsChanged();
        return BookmarkRefreshOutcome.Published;
    }

    private enum BookmarkRefreshOutcome
    {
        Published,
        Failed,
        StaleOrCanceled
    }

    private void NotifyBookmarkCommandsChanged()
    {
        AddBookmarkCommand.NotifyCanExecuteChanged();
        RenameBookmarkCommand.NotifyCanExecuteChanged();
        JumpToBookmarkCommand.NotifyCanExecuteChanged();
        DeleteBookmarkCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(BookmarkEmptyVisibility));
        OnPropertyChanged(nameof(BookmarkNoMatchesVisibility));
        OnPropertyChanged(nameof(BookmarkRenameVisibility));
        NotifyBookmarkNavigationStateChanged();
    }

    public Visibility EpubSearchVisibility =>
        ChapterVisibility == Visibility.Visible
        && ChapterText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility EpubSearchNoticeVisibility =>
        ChapterVisibility == Visibility.Visible
        && EpubSearchNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanSearchEpubChapter =>
        IsOpen
        && !IsLoading
        && ActiveFormat == EBookFormat.Epub
        && _session is not null
        && ChapterText.Length > 0
        && !string.IsNullOrWhiteSpace(EpubSearchQuery)
        && EpubSearchQuery.Length <= MaximumEpubSearchQueryLength;

    public bool CanClearEpubSearch =>
        IsOpen
        && ActiveFormat == EBookFormat.Epub
        && (
            EpubSearchQuery.Length > 0
            || EpubSearchNotice.Length > 0
            || _epubSearchMatchOrdinal >= 0
        );

    [RelayCommand(CanExecute = nameof(CanSearchEpubChapter))]
    private void FindNextEpubChapterMatch() =>
        FindEpubChapterMatch(forward: true);

    [RelayCommand(CanExecute = nameof(CanSearchEpubChapter))]
    private void FindPreviousEpubChapterMatch() =>
        FindEpubChapterMatch(forward: false);

    [RelayCommand(CanExecute = nameof(CanClearEpubSearch))]
    private void ClearEpubChapterSearch()
    {
        ClearEpubSearchState(clearQuery: true);
        NotifyEpubSearchStateChanged();
    }

    private void FindEpubChapterMatch(bool forward)
    {
        if (!CanSearchEpubChapter)
            return;

        EnsureEpubSearchMatches();
        if (_epubSearchMatches.Count == 0)
        {
            if (_epubSearchMatchOrdinal >= 0)
                ClearChapterSelection();
            _epubSearchMatchOrdinal = -1;
            EpubSearchNotice =
                _strings.Get(UiTextKey.EBookReaderChapterSearchNoMatch);
            NotifyEpubSearchStateChanged();
            return;
        }

        int nextOrdinal;
        if (_epubSearchMatchOrdinal < 0)
        {
            nextOrdinal = forward ? 0 : _epubSearchMatches.Count - 1;
        }
        else if (forward)
        {
            nextOrdinal =
                (_epubSearchMatchOrdinal + 1) % _epubSearchMatches.Count;
        }
        else
        {
            nextOrdinal =
                (_epubSearchMatchOrdinal - 1 + _epubSearchMatches.Count)
                % _epubSearchMatches.Count;
        }

        _epubSearchMatchOrdinal = nextOrdinal;
        ChapterSelectionStart = _epubSearchMatches[nextOrdinal];
        ChapterSelectionLength = EpubSearchQuery.Length;
        ChapterSelectionVersion += 1;
        string format = _epubSearchMatchesLimited
            ? UiTextKey.EBookReaderChapterSearchLimitedFormat
            : UiTextKey.EBookReaderChapterSearchMatchFormat;
        EpubSearchNotice = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(format),
            nextOrdinal + 1,
            _epubSearchMatches.Count);
        NotifyEpubSearchStateChanged();
    }

    private void EnsureEpubSearchMatches()
    {
        string query = EpubSearchQuery;
        string text = ChapterText;
        if (StringComparer.Ordinal.Equals(
                _epubSearchQuerySnapshot,
                query)
            && StringComparer.Ordinal.Equals(
                _epubSearchTextSnapshot,
                text))
        {
            return;
        }

        var matches = new List<int>();
        bool limited = false;
        int searchStart = 0;
        while (searchStart <= text.Length - query.Length)
        {
            int found = text.IndexOf(
                query,
                searchStart,
                StringComparison.OrdinalIgnoreCase);
            if (found < 0)
                break;
            matches.Add(found);
            if (matches.Count >= MaximumEpubSearchMatches)
            {
                limited = found + 1 <= text.Length - query.Length
                    && text.IndexOf(
                        query,
                        found + 1,
                        StringComparison.OrdinalIgnoreCase) >= 0;
                break;
            }
            searchStart = found + 1;
        }

        _epubSearchQuerySnapshot = query;
        _epubSearchTextSnapshot = text;
        _epubSearchMatches = matches;
        _epubSearchMatchesLimited = limited;
        _epubSearchMatchOrdinal = -1;
    }

    private void InvalidateEpubSearchResults(bool clearSelection)
    {
        bool hadSearchSelection = _epubSearchMatchOrdinal >= 0;
        _epubSearchMatchOrdinal = -1;
        _epubSearchMatches = Array.Empty<int>();
        _epubSearchQuerySnapshot = string.Empty;
        _epubSearchTextSnapshot = string.Empty;
        _epubSearchMatchesLimited = false;
        EpubSearchNotice = string.Empty;
        if (clearSelection && hadSearchSelection)
            ClearChapterSelection();
    }

    private void ClearEpubSearchState(bool clearQuery)
    {
        InvalidateEpubSearchResults(clearSelection: true);
        if (clearQuery && EpubSearchQuery.Length > 0)
            EpubSearchQuery = string.Empty;
    }

    private void NotifyEpubSearchStateChanged()
    {
        OnPropertyChanged(nameof(EpubSearchVisibility));
        OnPropertyChanged(nameof(EpubSearchNoticeVisibility));
        OnPropertyChanged(nameof(CanSearchEpubChapter));
        OnPropertyChanged(nameof(CanClearEpubSearch));
        FindNextEpubChapterMatchCommand.NotifyCanExecuteChanged();
        FindPreviousEpubChapterMatchCommand.NotifyCanExecuteChanged();
        ClearEpubChapterSearchCommand.NotifyCanExecuteChanged();
    }

    public Visibility EpubBookSearchVisibility =>
        IsOpen
        && ActiveFormat == EBookFormat.Epub
        && _session is not null
        && PageCount > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility EpubBookSearchNoticeVisibility =>
        EpubBookSearchVisibility == Visibility.Visible
        && EpubBookSearchNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility EpubBookSearchResultsVisibility =>
        EpubBookSearchVisibility == Visibility.Visible
        && EpubBookSearchResults.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility EpubSearchReturnVisibility =>
        IsOpen
        && ActiveFormat == EBookFormat.Epub
        && _session is not null
        && _epubSearchReturnPoint is { } returnPoint
        && ReferenceEquals(returnPoint.Session, _session)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility EpubSearchReturnNoticeVisibility =>
        ActiveFormat == EBookFormat.Epub
        && EpubSearchReturnNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanReturnToEpubChapterBeforeSearch =>
        IsOpen
        && !IsLoading
        && !IsEpubBookSearching
        && ActiveFormat == EBookFormat.Epub
        && _session is not null
        && _epubSearchReturnPoint is { } returnPoint
        && ReferenceEquals(returnPoint.Session, _session)
        && returnPoint.DocumentIdentity
            == PositionIdentity(_session.Document)
        && returnPoint.Generation == Volatile.Read(ref _generation)
        && returnPoint.SpineIndex0 >= 0
        && returnPoint.SpineIndex0 < PageCount;

    public string EpubSearchReturnActionText =>
        _epubSearchReturnPoint is { } returnPoint
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.EBookReaderBookSearchReturnActionFormat),
                returnPoint.SpineIndex0 + 1)
            : string.Empty;

    public bool CanSearchEpubBook =>
        IsOpen
        && !IsLoading
        && !IsEpubBookSearching
        && ActiveFormat == EBookFormat.Epub
        && _session is not null
        && !string.IsNullOrWhiteSpace(EpubBookSearchQuery)
        && EpubBookSearchQuery.Length <= MaximumEpubSearchQueryLength;

    public bool CanClearEpubBookSearch =>
        IsOpen
        && ActiveFormat == EBookFormat.Epub
        && (
            IsEpubBookSearching
            || EpubBookSearchQuery.Length > 0
            || EpubBookSearchNotice.Length > 0
            || EpubBookSearchResults.Count > 0
        );

    public bool CanOpenEpubBookSearchHit =>
        IsOpen
        && !IsLoading
        && !IsEpubBookSearching
        && ActiveFormat == EBookFormat.Epub
        && _session is not null
        && _epubBookSearchSession is not null
        && StringComparer.Ordinal.Equals(
            _epubBookSearchQuerySnapshot,
            EpubBookSearchQuery)
        && SelectedEpubBookSearchHit is { } selected
        && EpubBookSearchResults.Any(item =>
            ReferenceEquals(item, selected));

    [RelayCommand(CanExecute = nameof(CanSearchEpubBook))]
    private async Task SearchEpubBookAsync(
        CancellationToken cancellationToken)
    {
        EBookReaderSession? session = _session;
        string query = EpubBookSearchQuery;
        long generation = Volatile.Read(ref _generation);
        if (!CanSearchEpubBook || session is null)
            return;

        long requestVersion = Interlocked.Increment(
            ref _epubBookSearchRequestVersion);
        CancellationToken documentToken =
            _operationCancellation?.Token
            ?? CancellationToken.None;
        CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(
                documentToken,
                cancellationToken);
        CancellationTokenSource? prior = Interlocked.Exchange(
            ref _epubBookSearchCancellation,
            linked);
        if (prior is not null)
        {
            try
            {
                prior.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        _epubBookSearchSession = session;
        _epubBookSearchQuerySnapshot = query;
        EpubBookSearchResults =
            Array.Empty<EBookReaderBookSearchHitViewModel>();
        SelectedEpubBookSearchHit = null;
        EpubBookSearchNotice =
            _strings.Get(UiTextKey.EBookReaderBookSearchSearching);
        IsEpubBookSearching = true;
        NotifyEpubBookSearchStateChanged();

        try
        {
            EBookReaderTextSearchResult result =
                await _reader.SearchEpubTextAsync(
                    session,
                    query,
                    linked.Token);
            if (!IsCurrentEpubBookSearch(
                    session,
                    generation,
                    query,
                    requestVersion,
                    linked.Token))
            {
                return;
            }

            session.EnsureActive();
            if (!IsCurrentEpubBookSearch(
                    session,
                    generation,
                    query,
                    requestVersion,
                    linked.Token))
            {
                return;
            }

            EBookReaderBookSearchHitViewModel[] hits = result.Hits
                .Select(hit => CreateEpubBookSearchHit(
                    hit,
                    query,
                    PageCount))
                .ToArray();
            EpubBookSearchResults = hits;
            SelectedEpubBookSearchHit = hits.Length == 1
                ? hits[0]
                : null;
            string format = hits.Length == 0
                ? UiTextKey.EBookReaderBookSearchNoMatchFormat
                : UiTextKey.EBookReaderBookSearchMatchFormat;
            EpubBookSearchNotice = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(format),
                hits.Length,
                result.ScannedChapterCount,
                result.UnavailableChapterCount);
            if (result.Limited)
            {
                EpubBookSearchNotice += " " + _strings.Get(
                    UiTextKey.EBookReaderBookSearchLimitedSuffix);
            }
            NotifyEpubBookSearchStateChanged();
        }
        catch (OperationCanceledException)
            when (linked.IsCancellationRequested)
        {
        }
        catch
        {
            if (IsCurrentEpubBookSearch(
                    session,
                    generation,
                    query,
                    requestVersion,
                    linked.Token))
            {
                EpubBookSearchResults =
                    Array.Empty<EBookReaderBookSearchHitViewModel>();
                SelectedEpubBookSearchHit = null;
                EpubBookSearchNotice = _strings.Get(
                    UiTextKey.EBookReaderBookSearchFailed);
                NotifyEpubBookSearchStateChanged();
            }
        }
        finally
        {
            Interlocked.CompareExchange(
                ref _epubBookSearchCancellation,
                null,
                linked);
            linked.Dispose();
            if (requestVersion
                    == Volatile.Read(
                        ref _epubBookSearchRequestVersion)
                && ReferenceEquals(_session, session)
                && generation == Volatile.Read(ref _generation))
            {
                IsEpubBookSearching = false;
                NotifyEpubBookSearchStateChanged();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearEpubBookSearch))]
    private void ClearEpubBookSearch()
    {
        ClearEpubBookSearchState(clearQuery: true);
        NotifyEpubBookSearchStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanOpenEpubBookSearchHit))]
    private async Task OpenEpubBookSearchHitAsync(
        EBookReaderBookSearchHitViewModel? hit)
    {
        if (hit is null
            || !CanOpenEpubBookSearchHit
            || _session is not { } session
            || !StringComparer.Ordinal.Equals(
                _epubBookSearchQuerySnapshot,
                EpubBookSearchQuery)
            || !StringComparer.Ordinal.Equals(
                hit.QuerySnapshot,
                EpubBookSearchQuery))
        {
            return;
        }

        long generation = Volatile.Read(ref _generation);
        long requestVersion = Volatile.Read(
            ref _epubBookSearchRequestVersion);
        int sourceSpineIndex0 = PageIndex;
        bool sourceWasDisplayed = _hasDisplayedCurrentPosition;
        EBookReaderBookmarkSelection? sourceSelection = null;
        if (sourceWasDisplayed
            && EBookReaderBookmarkSelectionRules.TryCreate(
                ChapterText,
                _chapterTextSelectionStart,
                _chapterTextSelectionLength,
                out EBookReaderBookmarkSelection? capturedSelection))
        {
            sourceSelection = capturedSelection;
        }
        bool IsCurrentHit() =>
            _epubBookSearchRequestVersion == requestVersion
            && generation == Volatile.Read(ref _generation)
            && ReferenceEquals(_session, session)
            && ActiveFormat == EBookFormat.Epub
            && StringComparer.Ordinal.Equals(
                EpubBookSearchQuery,
                _epubBookSearchQuerySnapshot)
            && ReferenceEquals(SelectedEpubBookSearchHit, hit)
            && EpubBookSearchResults.Any(item =>
                ReferenceEquals(item, hit));
        bool loaded = await NavigateToPositionAsync(
            hit.SpineIndex0,
            allowRetryCurrent: true,
            suppressProgressSave: true,
            recordPublishedPosition: false,
            publishGuard: IsCurrentHit,
            preserveEpubSearchReturnPoint: true);
        if (!loaded
            || !ReferenceEquals(_session, session)
            || generation != Volatile.Read(ref _generation)
            || requestVersion
                != Volatile.Read(ref _epubBookSearchRequestVersion)
            || ActiveFormat != EBookFormat.Epub
            || PageIndex != hit.SpineIndex0
            || hit.Start0 < 0
            || hit.Length <= 0
            || hit.Start0 > ChapterText.Length - hit.Length
            || !StringComparer.Ordinal.Equals(
                ChapterText.Substring(hit.Start0, hit.Length),
                hit.MatchedText))
        {
            if (ReferenceEquals(_session, session)
                && generation == Volatile.Read(ref _generation)
                && requestVersion
                    == Volatile.Read(ref _epubBookSearchRequestVersion))
            {
                EpubBookSearchNotice = _strings.Get(
                    UiTextKey.EBookReaderBookSearchStaleResult);
                NotifyEpubBookSearchStateChanged();
            }
            return;
        }

        ChapterSelectionStart = hit.Start0;
        ChapterSelectionLength = hit.Length;
        ChapterSelectionVersion += 1;
        if (sourceWasDisplayed
            && sourceSpineIndex0 != PageIndex
            && ChapterText.Length > 0)
        {
            SetEpubSearchReturnPoint(
                session,
                generation,
                sourceSpineIndex0,
                sourceSelection);
        }
    }

    [RelayCommand(
        CanExecute = nameof(CanReturnToEpubChapterBeforeSearch))]
    private async Task ReturnToEpubChapterBeforeSearchAsync()
    {
        if (!CanReturnToEpubChapterBeforeSearch
            || _epubSearchReturnPoint is not { } returnPoint
            || _session is not { } session)
        {
            return;
        }

        long generation = Volatile.Read(ref _generation);
        EpubSearchReturnNotice = string.Empty;
        bool loaded = await NavigateToPositionAsync(
            returnPoint.SpineIndex0,
            allowRetryCurrent: true,
            suppressProgressSave: true,
            recordPublishedPosition: false,
            preserveEpubSearchReturnPoint: true,
            forceReloadCurrent:
                PageIndex == returnPoint.SpineIndex0);
        if (loaded
            && ReferenceEquals(_session, session)
            && ReferenceEquals(_epubSearchReturnPoint, returnPoint)
            && returnPoint.DocumentIdentity
                == PositionIdentity(session.Document)
            && generation == Volatile.Read(ref _generation)
            && PageIndex == returnPoint.SpineIndex0
            && _hasDisplayedCurrentPosition
            && ChapterText.Length > 0)
        {
            bool restoredSelection = returnPoint.Selection is null;
            if (returnPoint.Selection is null)
            {
                ClearChapterSelection();
            }
            else if (returnPoint.Selection is { } selection)
            {
                if (EBookReaderBookmarkSelectionRules.Matches(
                        ChapterText,
                        selection))
                {
                    ChapterSelectionStart = selection.Start0;
                    ChapterSelectionLength = selection.Length;
                    ChapterSelectionVersion += 1;
                    _epubSearchReturnSelectionPresentationVersion =
                        ChapterSelectionVersion;
                    SetObservedChapterTextSelection(
                        selection.Start0,
                        selection.Length,
                        notify: true);
                    restoredSelection = true;
                }
                else
                {
                    ClearChapterSelection();
                }
            }
            ClearEpubSearchReturnPoint();
            if (!restoredSelection)
            {
                EpubSearchReturnNotice = _strings.Get(
                    UiTextKey
                        .EBookReaderBookSearchReturnSelectionUnavailable);
                NotifyEpubSearchReturnStateChanged();
            }
            return;
        }

        if (ReferenceEquals(_session, session)
            && ReferenceEquals(_epubSearchReturnPoint, returnPoint)
            && generation == Volatile.Read(ref _generation)
            && ActiveFormat == EBookFormat.Epub)
        {
            EpubSearchReturnNotice = _strings.Get(
                UiTextKey.EBookReaderBookSearchReturnFailed);
            NotifyEpubSearchReturnStateChanged();
        }
    }

    public bool TryCompleteEpubSearchReturnSelectionPresentation(
        int version,
        int requestedStart0,
        int requestedLength,
        string displayedText,
        int displayedStart0,
        int displayedLength,
        string selectedText)
    {
        if (_epubSearchReturnSelectionPresentationVersion != version
            || ChapterSelectionVersion != version
            || requestedStart0 != _chapterTextSelectionStart
            || requestedLength != _chapterTextSelectionLength
            || !EBookTextSelectionMapper.TryMapVerifiedSelection(
                displayedText,
                displayedStart0,
                displayedLength,
                selectedText,
                ChapterText,
                out int publishedStart0,
                out int publishedLength)
            || publishedStart0 != requestedStart0
            || publishedLength != requestedLength)
        {
            return false;
        }
        _epubSearchReturnSelectionPresentationVersion = -1;
        return true;
    }

    public void RejectEpubSearchReturnSelectionPresentation(int version)
    {
        if (_epubSearchReturnSelectionPresentationVersion != version
            || ChapterSelectionVersion != version)
        {
            return;
        }
        _epubSearchReturnSelectionPresentationVersion = -1;
        ChapterSelectionStart = 0;
        ChapterSelectionLength = 0;
        ChapterSelectionVersion += 1;
        SetObservedChapterTextSelection(0, 0, notify: true);
        EpubSearchReturnNotice = _strings.Get(
            UiTextKey.EBookReaderBookSearchReturnSelectionUnavailable);
        NotifyEpubSearchReturnStateChanged();
    }

    private EBookReaderBookSearchHitViewModel CreateEpubBookSearchHit(
        EBookReaderTextSearchHit hit,
        string query,
        int pageCount)
    {
        string position = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderBookSearchHitPositionFormat),
            hit.SpineIndex0 + 1,
            pageCount,
            hit.ChapterLabel);
        string accessibleName = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderBookSearchHitAccessibleFormat),
            position,
            hit.Snippet);
        return new EBookReaderBookSearchHitViewModel(
            hit.SpineIndex0,
            hit.Start0,
            hit.Length,
            hit.MatchedText,
            query,
            position,
            hit.Snippet,
            accessibleName);
    }

    private bool IsCurrentEpubBookSearch(
        EBookReaderSession session,
        long generation,
        string query,
        long requestVersion,
        CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && generation == Volatile.Read(ref _generation)
        && requestVersion
            == Volatile.Read(ref _epubBookSearchRequestVersion)
        && ReferenceEquals(_session, session)
        && ReferenceEquals(_epubBookSearchSession, session)
        && ActiveFormat == EBookFormat.Epub
        && StringComparer.Ordinal.Equals(
            EpubBookSearchQuery,
            query)
        && StringComparer.Ordinal.Equals(
            _epubBookSearchQuerySnapshot,
            query);

    private void ClearEpubBookSearchState(bool clearQuery)
    {
        Interlocked.Increment(ref _epubBookSearchRequestVersion);
        CancellationTokenSource? cancellation = Interlocked.Exchange(
            ref _epubBookSearchCancellation,
            null);
        if (cancellation is not null)
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        _epubBookSearchSession = null;
        _epubBookSearchQuerySnapshot = string.Empty;
        IsEpubBookSearching = false;
        EpubBookSearchResults =
            Array.Empty<EBookReaderBookSearchHitViewModel>();
        SelectedEpubBookSearchHit = null;
        EpubBookSearchNotice = string.Empty;
        if (clearQuery && EpubBookSearchQuery.Length > 0)
            EpubBookSearchQuery = string.Empty;
        NotifyEpubBookSearchStateChanged();
    }

    private void SetEpubSearchReturnPoint(
        EBookReaderSession session,
        long generation,
        int spineIndex0,
        EBookReaderBookmarkSelection? selection)
    {
        _epubSearchReturnPoint = new(
            session,
            PositionIdentity(session.Document),
            generation,
            spineIndex0,
            selection);
        EpubSearchReturnNotice = string.Empty;
        NotifyEpubSearchReturnStateChanged();
    }

    private void ClearEpubSearchReturnPoint()
    {
        if (_epubSearchReturnPoint is null
            && EpubSearchReturnNotice.Length == 0)
        {
            return;
        }
        _epubSearchReturnPoint = null;
        EpubSearchReturnNotice = string.Empty;
        NotifyEpubSearchReturnStateChanged();
    }

    private void NotifyEpubSearchReturnStateChanged()
    {
        OnPropertyChanged(nameof(EpubSearchReturnVisibility));
        OnPropertyChanged(nameof(EpubSearchReturnNoticeVisibility));
        OnPropertyChanged(nameof(CanReturnToEpubChapterBeforeSearch));
        OnPropertyChanged(nameof(EpubSearchReturnActionText));
        ReturnToEpubChapterBeforeSearchCommand
            .NotifyCanExecuteChanged();
    }

    private void NotifyEpubBookSearchStateChanged()
    {
        OnPropertyChanged(nameof(EpubBookSearchVisibility));
        OnPropertyChanged(nameof(EpubBookSearchNoticeVisibility));
        OnPropertyChanged(nameof(EpubBookSearchResultsVisibility));
        OnPropertyChanged(nameof(CanSearchEpubBook));
        OnPropertyChanged(nameof(CanClearEpubBookSearch));
        OnPropertyChanged(nameof(CanOpenEpubBookSearchHit));
        SearchEpubBookCommand.NotifyCanExecuteChanged();
        ClearEpubBookSearchCommand.NotifyCanExecuteChanged();
        OpenEpubBookSearchHitCommand.NotifyCanExecuteChanged();
    }

    partial void OnPageCountChanged(int value)
    {
        _ = value;
        JumpToNavigationPositionCommand.NotifyCanExecuteChanged();
        NotifyBookmarkCommandsChanged();
        NotifyEpubBookSearchStateChanged();
        NotifyEpubSearchReturnStateChanged();
    }

    partial void OnNavigationPositionTextChanged(string value)
    {
        _ = value;
        NavigationPositionNotice = string.Empty;
    }

    partial void OnTableOfContentsChanged(
        IReadOnlyList<EBookReaderTocEntryViewModel> value)
    {
        _ = value;
        NotifyTableOfContentsStateChanged();
    }

    partial void OnTableOfContentsFilterTextChanged(string value)
    {
        _ = value;
        Interlocked.Increment(ref _tableOfContentsFilterRevision);
        SelectedTableOfContentsEntry = null;
        TableOfContentsNotice = string.Empty;
        PublishTableOfContentsFilter();
        NotifyTableOfContentsStateChanged();
    }

    partial void OnTableOfContentsStatusChanged(
        EBookReaderTableOfContentsStatus value)
    {
        _ = value;
        OnPropertyChanged(nameof(TableOfContentsStatusText));
        NotifyTableOfContentsStateChanged();
    }

    partial void OnSelectedTableOfContentsEntryChanged(
        EBookReaderTocEntryViewModel? value)
    {
        _ = value;
        Interlocked.Increment(
            ref _tableOfContentsSelectionRevision);
        TableOfContentsNotice = string.Empty;
        JumpToTableOfContentsCommand.NotifyCanExecuteChanged();
    }

    public Guid? ActiveAssetId =>
        _lastRequest?.AssetId ?? _session?.Document.AssetId;

    public long SessionGeneration =>
        Volatile.Read(ref _generation);

    public Visibility OverlayVisibility =>
        IsOpen ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LoadingVisibility =>
        IsOpen && IsLoading
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility PageVisibility =>
        IsOpen
            && !IsLoading
            && ActiveFormat == EBookFormat.Pdf
            && PageImage is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ChapterVisibility =>
        IsOpen
            && !IsLoading
            && ActiveFormat == EBookFormat.Epub
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ChapterNoticeVisibility =>
        ChapterVisibility == Visibility.Visible
            && ChapterNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility TableOfContentsVisibility =>
        ChapterVisibility == Visibility.Visible
            && _allTableOfContents.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility TableOfContentsUnavailableVisibility =>
        ChapterVisibility == Visibility.Visible
            && _allTableOfContents.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility TableOfContentsFilterVisibility =>
        TableOfContentsVisibility == Visibility.Visible
            && CanFilterTableOfContents
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility TableOfContentsNoMatchesVisibility =>
        TableOfContentsVisibility == Visibility.Visible
            && !IsTableOfContentsFilterTooLong
            && TableOfContentsFilterText.Trim().Length > 0
            && TableOfContents.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility TableOfContentsFilterNoticeVisibility =>
        TableOfContentsFilterVisibility == Visibility.Visible
            && TableOfContentsFilterNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility TableOfContentsNoticeVisibility =>
        TableOfContentsVisibility == Visibility.Visible
            && TableOfContentsNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string TableOfContentsStatusText =>
        TableOfContentsStatus switch
        {
            EBookReaderTableOfContentsStatus.Invalid =>
                _strings.Get(UiTextKey.EBookReaderTocInvalid),
            EBookReaderTableOfContentsStatus.NoSupportedTargets =>
                _strings.Get(UiTextKey.EBookReaderTocNoSupportedTargets),
            _ => _strings.Get(UiTextKey.EBookReaderTocMissing)
        };

    public int TableOfContentsTotalCount =>
        _allTableOfContents.Count;

    public int TableOfContentsMatchCount =>
        TableOfContents.Count;

    public bool IsTableOfContentsFilterTooLong =>
        TableOfContentsFilterText.Length
            > MaximumTableOfContentsFilterLength;

    public string TableOfContentsFilterSummary =>
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderTocFilterCountFormat),
            TableOfContentsMatchCount,
            TableOfContentsTotalCount);

    public bool CanFilterTableOfContents =>
        IsOpen
        && !IsLoading
        && ActiveFormat == EBookFormat.Epub
        && _session is not null
        && _allTableOfContents.Count > 0;

    public bool CanClearTableOfContentsFilter =>
        CanFilterTableOfContents
        && TableOfContentsFilterText.Length > 0;

    public bool CanJumpToTableOfContents =>
        IsOpen
        && !IsLoading
        && ActiveFormat == EBookFormat.Epub
        && _session is not null
        && SelectedTableOfContentsEntry is
            EBookReaderTocEntryViewModel selected
        && TableOfContents.Any(entry =>
            ReferenceEquals(entry, selected));

    public bool CanJumpToNavigationPosition =>
        IsOpen
        && !IsLoading
        && PageCount > 0
        && _session is not null
        && (ActiveFormat == EBookFormat.Pdf
            ? _document is not null
            : ActiveFormat == EBookFormat.Epub);

    public bool CanRotatePdf =>
        IsOpen
        && !IsLoading
        && ActiveFormat == EBookFormat.Pdf
        && _session is not null
        && _document is not null
        && PageImage is not null;

    public bool CanResetPdfRotation =>
        CanRotatePdf
        && PdfRotationDegrees != 0;

    public string PdfRotationText =>
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.EBookReaderPdfRotationAngleFormat),
            PdfRotationDegrees);

    public string PdfRotationAccessibleName =>
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderPdfRotationAccessibleFormat),
            PdfRotationDegrees);

    public string PdfRotationHelpText =>
        _strings.Get(
            UiTextKey.EBookReaderPdfRotationHelpText);

    public string PdfRotationResetHelpText =>
        _strings.Get(
            UiTextKey.EBookReaderPdfRotationResetHelpText);

    public Visibility ErrorVisibility =>
        IsOpen && !IsLoading && ErrorMessage.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility RetryVisibility =>
        CanRetry ? Visibility.Visible : Visibility.Collapsed;

    public bool PreviousEnabled =>
        IsOpen && !IsLoading && PageIndex > 0;

    public bool NextEnabled =>
        IsOpen && !IsLoading && PageIndex + 1 < PageCount;

    public string LoadingMessage =>
        _strings.Get(
            ActiveFormat == EBookFormat.Epub
                ? UiTextKey.EBookReaderEpubOpening
                : UiTextKey.EBookReaderPdfOpening);

    public string PreviousNavigationText =>
        _strings.Get(
            ActiveFormat == EBookFormat.Epub
                ? UiTextKey.EBookReaderPreviousChapter
                : UiTextKey.EBookReaderPreviousPage);

    public string NextNavigationText =>
        _strings.Get(
            ActiveFormat == EBookFormat.Epub
                ? UiTextKey.EBookReaderNextChapter
                : UiTextKey.EBookReaderNextPage);

    public string PreviousNavigationAccessibleName =>
        _strings.Get(
            ActiveFormat == EBookFormat.Epub
                ? UiTextKey.EBookReaderPreviousChapterName
                : UiTextKey.EBookReaderPreviousPageName);

    public string NextNavigationAccessibleName =>
        _strings.Get(
            ActiveFormat == EBookFormat.Epub
                ? UiTextKey.EBookReaderNextChapterName
                : UiTextKey.EBookReaderNextPageName);

    public string PreviousNavigationHelpText =>
        _strings.Get(UiTextKey.EBookReaderPreviousNavigationHelpText);

    public string NextNavigationHelpText =>
        _strings.Get(UiTextKey.EBookReaderNextNavigationHelpText);

    public string NavigationPositionLabel =>
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                ActiveFormat == EBookFormat.Epub
                    ? UiTextKey.EBookReaderNavigationChapterFormat
                    : UiTextKey.EBookReaderNavigationPageFormat),
            PageCount);

    public string NavigationPositionActionText =>
        _strings.Get(
            ActiveFormat == EBookFormat.Epub
                ? UiTextKey.EBookReaderNavigationChapterAction
                : UiTextKey.EBookReaderNavigationPageAction);

    public string NavigationPositionAccessibleName =>
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                ActiveFormat == EBookFormat.Epub
                    ? UiTextKey.EBookReaderNavigationChapterAccessibleFormat
                    : UiTextKey.EBookReaderNavigationPageAccessibleFormat),
            PageCount);

    public Visibility NavigationPositionNoticeVisibility =>
        NavigationPositionNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string PagePositionText =>
        PageCount > 0
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    ActiveFormat == EBookFormat.Epub
                        ? UiTextKey.EBookReaderChapterPositionFormat
                        : UiTextKey.EBookReaderPagePositionFormat),
                PageIndex + 1,
                PageCount)
            : string.Empty;

    private bool CanSaveFailedPosition(FailedProgressSave pending) =>
        IsOpen && !IsLoading && _hasDisplayedCurrentPosition && _openLifecycle.CanOpen
        && ReferenceEquals(_failedProgressSave, pending)
        && _operationCancellation is { IsCancellationRequested: false } operation
        && IsCurrentPublishedSession(pending.Session, pending.Generation, operation.Token)
        && pending.Position.Identity == PositionIdentity(pending.Session.Document)
        && pending.Position.PositionIndex0 == PageIndex
        && pending.Position.PositionCount == PageCount;

    public bool CanRetryProgressSave =>
        _uiWrites is not null && !_retryingProgressSave
        && _failedProgressSave is { } pending && CanSaveFailedPosition(pending);

    public Visibility RetryProgressSaveVisibility =>
        _uiWrites is not null && _failedProgressSave is { } pending && CanSaveFailedPosition(pending)
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void NotifyProgressRetryChanged()
    {
        OnPropertyChanged(nameof(RetryProgressSaveVisibility));
        RetryProgressSaveCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRetryProgressSave))]
    private async Task RetryProgressSaveAsync(CancellationToken cancellationToken)
    {
        if (_uiWrites is null || _failedProgressSave is not { } pending
            || !CanRetryProgressSave || cancellationToken.IsCancellationRequested
            || !await _gate.WaitAsync(0))
        {
            return;
        }

        try
        {
            if (!CanSaveFailedPosition(pending))
                return;

            _retryingProgressSave = true;
            NotifyProgressRetryChanged();
            await using IMediaOperationLease lease = _uiWrites.Begin(cancellationToken);
            lease.CancellationToken.ThrowIfCancellationRequested();
            if (!CanSaveFailedPosition(pending))
                return;

            ProgressNotice = _strings.Get(UiTextKey.EBookReaderProgressSaving);
            lease.CancellationToken.ThrowIfCancellationRequested();
            if (!CanSaveFailedPosition(pending))
                return;

            // As with automatic saves, close drains an admitted write. The result
            // may only be presented in the session that displayed this position.
            await PersistPublishedPositionAsync(pending.Session, pending.Position.PositionIndex0,
                pending.Position.PositionCount, pending.Generation, _operationCancellation!.Token);
        }
        catch
        {
            // A closing write gate may reject the lease before a save starts.
            // A completed save must survive a subsequent lease cleanup error.
            if (CanSaveFailedPosition(pending))
                ProgressNotice = _strings.Get(UiTextKey.EBookReaderProgressSaveFailed);
        }
        finally
        {
            _retryingProgressSave = false;
            _gate.Release();
            NotifyProgressRetryChanged();
        }
    }

    public Visibility ProgressNoticeVisibility =>
        IsOpen && ProgressNotice.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void NotifyTableOfContentsStateChanged()
    {
        OnPropertyChanged(nameof(TableOfContentsVisibility));
        OnPropertyChanged(nameof(TableOfContentsUnavailableVisibility));
        OnPropertyChanged(nameof(TableOfContentsFilterVisibility));
        OnPropertyChanged(nameof(TableOfContentsNoMatchesVisibility));
        OnPropertyChanged(nameof(TableOfContentsFilterNoticeVisibility));
        OnPropertyChanged(nameof(TableOfContentsNoticeVisibility));
        OnPropertyChanged(nameof(TableOfContentsStatusText));
        OnPropertyChanged(nameof(TableOfContentsTotalCount));
        OnPropertyChanged(nameof(TableOfContentsMatchCount));
        OnPropertyChanged(nameof(IsTableOfContentsFilterTooLong));
        OnPropertyChanged(nameof(TableOfContentsFilterSummary));
        OnPropertyChanged(nameof(CanFilterTableOfContents));
        OnPropertyChanged(nameof(CanClearTableOfContentsFilter));
        OnPropertyChanged(nameof(CanJumpToTableOfContents));
        ClearTableOfContentsFilterCommand
            .NotifyCanExecuteChanged();
        JumpToTableOfContentsCommand.NotifyCanExecuteChanged();
    }

    private void PublishTableOfContentsFilter()
    {
        if (TableOfContentsFilterText.Length
            > MaximumTableOfContentsFilterLength)
        {
            TableOfContentsFilterNotice = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.EBookReaderTocFilterTooLongFormat),
                MaximumTableOfContentsFilterLength);
            TableOfContents =
                Array.Empty<EBookReaderTocEntryViewModel>();
            return;
        }

        string normalized = TableOfContentsFilterText.Trim();
        TableOfContentsFilterNotice = string.Empty;
        TableOfContents = normalized.Length == 0
            ? _allTableOfContents
            : _allTableOfContents
                .Where(entry => entry.Label.Contains(
                    normalized,
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
    }

    internal bool TrySetPdfRotationDegrees(int degrees)
    {
        int normalized = PdfReaderRotationPolicy.Normalize(degrees);
        if (!CanRotatePdf
            || normalized % 90 != 0)
        {
            return false;
        }

        PdfRotationDegrees = normalized;
        return true;
    }

    private void NotifyPdfRotationStateChanged()
    {
        OnPropertyChanged(nameof(CanRotatePdf));
        OnPropertyChanged(nameof(CanResetPdfRotation));
        OnPropertyChanged(nameof(PdfRotationText));
        OnPropertyChanged(nameof(PdfRotationAccessibleName));
    }

    public Task<EBookReaderOpenTicket?> OpenAsync(
        Guid assetId,
        long expectedMetadataVersion,
        CancellationToken cancellationToken) =>
        OpenAsync(
            assetId,
            expectedMetadataVersion,
            EBookFormat.Pdf,
            cancellationToken);

    public async Task<EBookReaderOpenTicket?> OpenAsync(
        Guid assetId,
        long expectedMetadataVersion,
        EBookFormat format,
        CancellationToken cancellationToken) =>
        (await OpenCoreAsync(
            assetId,
            expectedMetadataVersion,
            format,
            expectedProgress: null,
            cancellationToken)).Ticket;

    public async Task<EBookReaderProgressOpenResult>
        OpenAtProgressAsync(
        EBookReadingProgressListItem expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        EBookReaderOpenAttempt attempt =
            await OpenCoreAsync(
                expected.AssetId,
                expected.MetadataVersion,
                expected.Format,
                expected,
                cancellationToken);
        if (attempt.Ticket is not null)
        {
            return new(
                EBookReaderProgressOpenStatus.Opened,
                attempt.Ticket);
        }
        return new(
            attempt.TargetChanged
                ? EBookReaderProgressOpenStatus.TargetChanged
                : cancellationToken.IsCancellationRequested
                    ? EBookReaderProgressOpenStatus.Cancelled
                    : EBookReaderProgressOpenStatus.Failed,
            Ticket: null);
    }

    private async Task<EBookReaderOpenAttempt> OpenCoreAsync(
        Guid assetId,
        long expectedMetadataVersion,
        EBookFormat format,
        EBookReadingProgressListItem? expectedProgress,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty
            || expectedMetadataVersion < 0
            || !Enum.IsDefined(format)
            || !_openLifecycle.CanOpen)
            return EBookReaderOpenAttempt.Failed;

        var request = new EBookReaderOpenRequest(
            assetId,
            format,
            expectedMetadataVersion);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_openLifecycle.CanOpen)
                return EBookReaderOpenAttempt.Failed;

            CancelBookmarkNavigationRetry();
            ClearEpubBookSearchState(clearQuery: true);
            ClearEpubSearchReturnPoint();
            long generation = Interlocked.Increment(ref _generation);
            CancellationTokenSource? previousOperation =
                _operationCancellation;
            previousOperation?.Cancel();
            if (!await CloseResourcesCoreAsync(cancellationToken))
                return EBookReaderOpenAttempt.Failed;

            _lastRequest = request;
            previousOperation?.Dispose();
            _operationCancellation = new CancellationTokenSource();
            using CancellationTokenSource openOperation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    _operationCancellation.Token);
            CancellationToken operation = openOperation.Token;

            IsOpen = true;
            IsLoading = true;
            CanRetry = false;
            ErrorMessage = string.Empty;
            PageImage = null;
            PdfRotationDegrees = 0;
            ChapterText = string.Empty;
            ChapterNotice = string.Empty;
            PageIndex = 0;
            PageCount = 0;
            _hasDisplayedCurrentPosition = false;
            _hasPersistedProgress = false;
            _persistedProgressSnapshot = null;
            _failedProgressSave = null;
            BookmarkLabel = string.Empty;
            BookmarkRenameLabel = string.Empty;
            BookmarkNotice = string.Empty;
            ProgressNotice = string.Empty;
            EpubReadingSettingsNotice = string.Empty;
            Bookmarks = Array.Empty<EBookReaderBookmarkViewModel>();
            SelectedBookmark = null;
            ResetBookmarkFilterState();
            NavigationPositionText = string.Empty;
            NavigationPositionNotice = string.Empty;
            ActiveFormat = format;
            Title = _strings.Get(UiTextKey.EBookReaderOpening);
            ResetTableOfContentsState();

            EBookReaderSession session;
            try
            {
                session = await _reader.OpenAsync(request, operation);
            }
            catch (OperationCanceledException)
                when (operation.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                ShowFailure(error, isDocumentLoaded: false);
                return EBookReaderOpenAttempt.Failed;
            }

            _session = session;
            Title = session.Document.DisplayName;
            if (expectedProgress is not null
                && (session.Document.AssetId
                        != expectedProgress.AssetId
                    || session.Document.Format
                        != expectedProgress.Format
                    || session.Document.Length
                        != expectedProgress.SourceLength
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        session.Document.Sha256,
                        expectedProgress.SourceSha256)))
            {
                if (await CloseResourcesCoreAsync(
                        CancellationToken.None))
                {
                    ResetState();
                }
                return EBookReaderOpenAttempt.Changed;
            }
            if (format == EBookFormat.Epub)
            {
                ApplyTableOfContents(session.TableOfContents);
                if (session.SpineItems.Count == 0)
                {
                    await CloseResourcesCoreAsync(CancellationToken.None);
                    ShowFailure(
                        new EBookReaderException(
                            "ebook.reader.invalid_content"),
                        isDocumentLoaded: false);
                    return EBookReaderOpenAttempt.Failed;
                }

                PageCount = session.SpineItems.Count;
                InitialPositionResolution? resolvedChapterIndex0 =
                    await ResolveInitialPositionAsync(
                    session,
                    PageCount,
                    generation,
                    operation,
                    expectedProgress);
                if (resolvedChapterIndex0
                    is not { } initialChapterResolution)
                {
                    await CloseResourcesCoreAsync(CancellationToken.None);
                    return EBookReaderOpenAttempt.Failed;
                }
                if (initialChapterResolution.TargetChanged)
                {
                    if (await CloseResourcesCoreAsync(
                            CancellationToken.None))
                    {
                        ResetState();
                    }
                    return EBookReaderOpenAttempt.Changed;
                }
                await LoadChapterCoreAsync(
                    initialChapterResolution.PositionIndex0,
                    generation,
                    operation,
                    suppressProgressSave:
                        initialChapterResolution.SuppressInitialSave);
                if (generation != Volatile.Read(ref _generation)
                    || operation.IsCancellationRequested
                    || !ReferenceEquals(_session, session))
                {
                    await CloseResourcesCoreAsync(CancellationToken.None);
                    return EBookReaderOpenAttempt.Failed;
                }
                await RefreshBookmarksAsync(
                    cancellationTokenOverride: operation);
                return new EBookReaderOpenAttempt(
                    new EBookReaderOpenTicket(assetId, generation),
                    TargetChanged: false);
            }

            IRenderedPdfDocument? document =
                await OpenPdfDocumentAsync(
                    session,
                    generation,
                    operation);
            if (document is null)
                return EBookReaderOpenAttempt.Failed;
            _document = document;
            PageCount = document.PageCount;
            InitialPositionResolution? resolvedPageIndex =
                await ResolveInitialPositionAsync(
                    session,
                    PageCount,
                    generation,
                    operation,
                    expectedProgress);
            if (resolvedPageIndex is not { } initialPageResolution)
            {
                await CloseResourcesCoreAsync(CancellationToken.None);
                return EBookReaderOpenAttempt.Failed;
            }
            if (initialPageResolution.TargetChanged)
            {
                if (await CloseResourcesCoreAsync(
                        CancellationToken.None))
                {
                    ResetState();
                }
                return EBookReaderOpenAttempt.Changed;
            }
            await RenderPageCoreAsync(
                initialPageResolution.PositionIndex0,
                generation,
                operation,
                suppressProgressSave:
                    initialPageResolution.SuppressInitialSave);
            if (generation == Volatile.Read(ref _generation)
                && ReferenceEquals(_session, session))
            {
                await RefreshBookmarksAsync(
                    cancellationTokenOverride: operation);
            }
            return new EBookReaderOpenAttempt(
                new EBookReaderOpenTicket(assetId, generation),
                TargetChanged: false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (await CloseResourcesCoreAsync(
                    CancellationToken.None))
            {
                ResetState();
            }
            return EBookReaderOpenAttempt.Failed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EBookReaderBookmarkOpenResult>
        OpenAtBookmarkAsync(
            Guid assetId,
            long expectedMetadataVersion,
            EBookFormat format,
            EBookReaderBookmarkSearchHit hit,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hit);
        if (hit.AssetId != assetId || hit.Format != format)
        {
            return EBookReaderBookmarkOpenResult.Failed;
        }

        EBookReaderOpenTicket? ticket = await OpenAsync(
            assetId,
            expectedMetadataVersion,
            format,
            cancellationToken);
        if (ticket is null)
        {
            return EBookReaderBookmarkOpenResult.Failed;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            EBookReaderSession? session = _session;
            if (session is null
                || session.Document.AssetId != hit.AssetId
                || session.Document.Format != hit.Format
                || session.Document.Length != hit.SourceLength
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    session.Document.Sha256,
                    hit.SourceSha256))
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkUnavailable);
                return EBookReaderBookmarkOpenResult.OpenedBook(ticket);
            }

            EBookReaderBookmarkViewModel? target =
                Bookmarks.FirstOrDefault(item =>
                    MatchesExpectedBookmark(item.Bookmark, hit.Bookmark));
            if (target is null)
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkUnavailable);
                return EBookReaderBookmarkOpenResult.OpenedBook(ticket);
            }

            long generation = Volatile.Read(ref _generation);
            SelectedBookmark = target;
            if (!JumpToBookmarkCommand.CanExecute(null))
            {
                BookmarkNotice = _strings.Get(
                    UiTextKey.EBookReaderBookmarkUnavailable);
                return EBookReaderBookmarkOpenResult.OpenedBook(ticket);
            }

            await JumpToBookmarkCommand.ExecuteAsync(null);
            cancellationToken.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _generation)
                || !ReferenceEquals(_session, session)
                || ActiveFormat != session.Document.Format)
            {
                return EBookReaderBookmarkOpenResult.Superseded(ticket);
            }

            bool applied = PageIndex == hit.Bookmark.PositionIndex0
                && (hit.Bookmark.Selection is not { } selection
                    || ChapterSelectionStart == selection.Start0
                    && ChapterSelectionLength == selection.Length);
            return applied
                ? EBookReaderBookmarkOpenResult.OpenedBookmark(ticket)
                : EBookReaderBookmarkOpenResult.OpenedBook(ticket);
        }
        catch
        {
            await CloseIfCurrentAsync(
                ticket,
                CancellationToken.None);
            throw;
        }
    }

    private static bool MatchesExpectedBookmark(
        EBookReaderBookmark current,
        EBookReaderBookmark expected) =>
        current.Id == expected.Id
        && current.PositionIndex0 == expected.PositionIndex0
        && current.PositionCount == expected.PositionCount
        && StringComparer.Ordinal.Equals(current.Label, expected.Label)
        && SelectionEquals(current.Selection, expected.Selection);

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

    private async Task<InitialPositionResolution?>
        ResolveInitialPositionAsync(
        EBookReaderSession session,
        int positionCount,
        long generation,
        CancellationToken cancellationToken,
        EBookReadingProgressListItem? expectedProgress = null)
    {
        EBookReaderPositionIdentity identity =
            PositionIdentity(session.Document);
        bool hasCachedPosition = _positionCache.TryGet(
            identity,
            positionCount,
            out int cachedPositionIndex0);
        EBookReaderProgress? persisted;
        try
        {
            persisted = await _reader.GetProgressAsync(
                session,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            if (!IsCurrentPublishedSession(
                    session,
                    generation,
                    cancellationToken))
            {
                return null;
            }
            if (expectedProgress is not null)
            {
                return new InitialPositionResolution(
                    0,
                    SuppressInitialSave: true,
                    TargetChanged: true);
            }

            ProgressNotice = _strings.Get(
                UiTextKey.EBookReaderProgressRestoreFailed);
            return new InitialPositionResolution(
                hasCachedPosition ? cachedPositionIndex0 : 0,
                SuppressInitialSave: true);
        }

        if (!IsCurrentPublishedSession(
                session,
                generation,
                cancellationToken))
        {
            return null;
        }

        if (expectedProgress is not null)
        {
            if (persisted is not { } expected
                || expected.PositionIndex0
                    != expectedProgress.PositionIndex0
                || expected.PositionCount
                    != expectedProgress.PositionCount
                || expected.PositionCount != positionCount
                || expected.UpdatedAtUtc
                    != expectedProgress.ProgressSavedAtUtc)
            {
                return new InitialPositionResolution(
                    0,
                    SuppressInitialSave: true,
                    TargetChanged: true);
            }

            _hasPersistedProgress = true;
            _persistedProgressSnapshot = new SavedProgressSnapshot(
                identity,
                expected.PositionIndex0,
                expected.PositionCount);
            return new InitialPositionResolution(
                expected.PositionIndex0,
                SuppressInitialSave: false);
        }

        if (persisted is { } progress
            && progress.PositionCount == positionCount
            && progress.PositionIndex0 >= 0
            && progress.PositionIndex0 < positionCount)
        {
            _hasPersistedProgress = true;
            _persistedProgressSnapshot = new SavedProgressSnapshot(
                identity,
                progress.PositionIndex0,
                progress.PositionCount);
            return new InitialPositionResolution(
                hasCachedPosition
                    ? cachedPositionIndex0
                    : progress.PositionIndex0,
                SuppressInitialSave: false);
        }

        if (persisted is not null)
        {
            ProgressNotice = _strings.Get(
                UiTextKey.EBookReaderProgressRestoreInvalid);
            return new InitialPositionResolution(
                hasCachedPosition ? cachedPositionIndex0 : 0,
                SuppressInitialSave: true);
        }

        return new InitialPositionResolution(
            hasCachedPosition ? cachedPositionIndex0 : 0,
            SuppressInitialSave: false);
    }

    private async Task<IRenderedPdfDocument?> OpenPdfDocumentAsync(
        EBookReaderSession session,
        long generation,
        CancellationToken cancellationToken)
    {
        IRenderedPdfDocument document;
        try
        {
            document = await _renderer.OpenAsync(
                session.Content,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            await CloseResourcesCoreAsync(CancellationToken.None);
            ShowFailure(error, isDocumentLoaded: false);
            return null;
        }

        if (generation != Volatile.Read(ref _generation)
            || cancellationToken.IsCancellationRequested)
        {
            await document.DisposeAsync();
            await CloseResourcesCoreAsync(CancellationToken.None);
            return null;
        }
        return document;
    }

    [RelayCommand(CanExecute = nameof(PreviousEnabled))]
    private Task PreviousPageAsync() => MovePageAsync(-1);

    [RelayCommand(CanExecute = nameof(NextEnabled))]
    private Task NextPageAsync() => MovePageAsync(1);

    [RelayCommand(CanExecute = nameof(CanJumpToNavigationPosition))]
    private async Task JumpToNavigationPositionAsync()
    {
        if (!CanJumpToNavigationPosition)
            return;

        if (_session is null
            || PageCount <= 0
            || !TryParseNavigationPosition(
                NavigationPositionText,
                PageCount,
                out int targetIndex0))
        {
            ShowNavigationPositionError();
            return;
        }
        await NavigateToPositionAsync(
            targetIndex0,
            allowRetryCurrent: true);
    }

    private async Task<bool> NavigateToPositionAsync(
        int targetIndex0,
        bool allowRetryCurrent,
        bool suppressProgressSave = false,
        bool recordPublishedPosition = true,
        Func<bool>? publishGuard = null,
        bool preserveEpubSearchReturnPoint = false,
        bool forceReloadCurrent = false)
    {
        long generationAtStart = Volatile.Read(ref _generation);
        EBookReaderSession? sessionAtStart = _session;
        EBookFormat formatAtStart = ActiveFormat;
        int pageCountAtStart = PageCount;
        if (sessionAtStart is null
            || pageCountAtStart <= 0
            || targetIndex0 < 0
            || targetIndex0 >= pageCountAtStart)
        {
            return false;
        }
        CancelBookmarkNavigationRetry();
        if ((PageIndex == targetIndex0
            && (!allowRetryCurrent || !CanRetry))
            && !forceReloadCurrent)
        {
            return true;
        }
        if (!preserveEpubSearchReturnPoint
            && ActiveFormat == EBookFormat.Epub
            && PageIndex != targetIndex0)
        {
            ClearEpubSearchReturnPoint();
        }

        await _gate.WaitAsync();
        try
        {
            if (generationAtStart != Volatile.Read(ref _generation)
                || !ReferenceEquals(_session, sessionAtStart)
                || ActiveFormat != formatAtStart
                || PageCount != pageCountAtStart)
            {
                return false;
            }
            if (targetIndex0 >= PageCount)
                return false;
            if (publishGuard is not null && !publishGuard())
                return false;
            if ((PageIndex == targetIndex0
                && (!allowRetryCurrent || !CanRetry))
                && !forceReloadCurrent)
            {
                return true;
            }

            ErrorMessage = string.Empty;
            CanRetry = false;
            NavigationPositionNotice = string.Empty;
            BookmarkNotice = string.Empty;
            SelectedTableOfContentsEntry = null;
            TableOfContentsNotice = string.Empty;
            CancellationToken operation =
                _operationCancellation?.Token
                ?? CancellationToken.None;
            try
            {
                if (ActiveFormat == EBookFormat.Epub)
                {
                    return await LoadChapterCoreAsync(
                        targetIndex0,
                        generationAtStart,
                        operation,
                        suppressProgressSave:
                            suppressProgressSave,
                        recordPublishedPosition:
                            recordPublishedPosition,
                        publishGuard:
                            publishGuard,
                        preserveCurrentUntilValidated:
                            publishGuard is not null);
                }

                await RenderPageCoreAsync(
                    targetIndex0,
                    generationAtStart,
                    operation,
                    publishGuard: publishGuard,
                    preserveCurrentUntilValidated:
                        publishGuard is not null);
                return generationAtStart == Volatile.Read(ref _generation)
                    && ReferenceEquals(_session, sessionAtStart)
                    && ActiveFormat == formatAtStart
                    && ErrorMessage.Length == 0
                    && !CanRetry;
            }
            catch (OperationCanceledException)
                when (operation.IsCancellationRequested)
            {
                return false;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    [RelayCommand(CanExecute = nameof(CanJumpToTableOfContents))]
    private async Task JumpToTableOfContentsAsync()
    {
        EBookReaderTocEntryViewModel? selected =
            SelectedTableOfContentsEntry;
        EBookReaderSession? sessionAtStart = _session;
        long generationAtStart =
            Volatile.Read(ref _generation);
        long filterRevisionAtStart =
            Volatile.Read(ref _tableOfContentsFilterRevision);
        long selectionRevisionAtStart =
            Volatile.Read(ref _tableOfContentsSelectionRevision);
        CancellationTokenSource? operationSourceAtStart =
            Volatile.Read(ref _operationCancellation);
        if (!IsTableOfContentsJumpIntentCurrent(
                selected,
                sessionAtStart,
                generationAtStart,
                filterRevisionAtStart,
                selectionRevisionAtStart,
                operationSourceAtStart))
        {
            return;
        }

        await _gate.WaitAsync();
        try
        {
            if (!IsTableOfContentsJumpIntentCurrent(
                    selected,
                    sessionAtStart,
                    generationAtStart,
                    filterRevisionAtStart,
                    selectionRevisionAtStart,
                    operationSourceAtStart))
            {
                return;
            }
            if (selected is not { } jumpTarget)
                return;

            CancelBookmarkNavigationRetry();
            ErrorMessage = string.Empty;
            CanRetry = false;
            TableOfContentsNotice = string.Empty;
            if (jumpTarget.SpineIndex0 != PageIndex)
            {
                ClearEpubSearchReturnPoint();
            }
            await LoadChapterCoreAsync(
                jumpTarget.SpineIndex0,
                generationAtStart,
                operationSourceAtStart?.Token
                    ?? CancellationToken.None,
                jumpTarget.Fragment);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsTableOfContentsJumpIntentCurrent(
        EBookReaderTocEntryViewModel? selected,
        EBookReaderSession? sessionAtStart,
        long generationAtStart,
        long filterRevisionAtStart,
        long selectionRevisionAtStart,
        CancellationTokenSource? operationSourceAtStart)
    {
        return selected is not null
            && sessionAtStart is not null
            && IsOpen
            && !IsLoading
            && ActiveFormat == EBookFormat.Epub
            && ReferenceEquals(_session, sessionAtStart)
            && ReferenceEquals(
                _operationCancellation,
                operationSourceAtStart)
            && generationAtStart
                == Volatile.Read(ref _generation)
            && filterRevisionAtStart
                == Volatile.Read(
                    ref _tableOfContentsFilterRevision)
            && selectionRevisionAtStart
                == Volatile.Read(
                    ref _tableOfContentsSelectionRevision)
            && ReferenceEquals(
                SelectedTableOfContentsEntry,
                selected)
            && TableOfContents.Any(entry =>
                ReferenceEquals(entry, selected))
            && selected.SpineIndex0 >= 0
            && selected.SpineIndex0
                < sessionAtStart.SpineItems.Count
            && (operationSourceAtStart is null
                || !operationSourceAtStart.IsCancellationRequested);
    }

    [RelayCommand(
        CanExecute = nameof(CanClearTableOfContentsFilter))]
    private void ClearTableOfContentsFilter()
    {
        TableOfContentsFilterText = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private async Task RetryAsync()
    {
        if (_pendingBookmarkNavigationRetry is { } bookmarkRetry)
        {
            await RetryBookmarkNavigationAsync(bookmarkRetry);
            return;
        }
        if (_lastRequest is not EBookReaderOpenRequest request)
            return;

        if (_document is not null && PageCount > 0)
        {
            await _gate.WaitAsync();
            long generation = Volatile.Read(ref _generation);
            try
            {
                ErrorMessage = string.Empty;
                CanRetry = false;
                await RenderPageCoreAsync(
                    Math.Clamp(PageIndex, 0, PageCount - 1),
                    generation,
                    _operationCancellation?.Token
                        ?? CancellationToken.None);
                await RefreshBookmarksAsync();
            }
            finally
            {
                _gate.Release();
            }
            return;
        }

        if (ActiveFormat == EBookFormat.Epub
            && _session is not null
            && PageCount > 0)
        {
            await _gate.WaitAsync();
            long generation = Volatile.Read(ref _generation);
            try
            {
                ErrorMessage = string.Empty;
                CanRetry = false;
                await LoadChapterCoreAsync(
                    Math.Clamp(
                        _retryChapterIndex0 ?? PageIndex,
                        0,
                        PageCount - 1),
                    generation,
                    _operationCancellation?.Token
                        ?? CancellationToken.None);
                await RefreshBookmarksAsync();
            }
            finally
            {
                _gate.Release();
            }
            return;
        }

        await OpenAsync(
            request.AssetId,
            request.ExpectedMetadataVersion,
            request.Format,
            CancellationToken.None);
    }

    private async Task RetryBookmarkNavigationAsync(
        BookmarkNavigationRetry retry)
    {
        await _gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(
                    _pendingBookmarkNavigationRetry,
                    retry))
            {
                return;
            }
            if (!IsBookmarkNavigationRetryCurrent(retry))
            {
                CancelBookmarkNavigationRetry(retry);
                return;
            }

            BookmarkNavigationRequest request = retry.Request;
            int targetIndex0 = retry.PositionIndex0;
            CancellationToken cancellationToken =
                request.OperationSource?.Token
                ?? CancellationToken.None;
            bool IsRetryCurrent() =>
                IsBookmarkNavigationRetryCurrent(retry);
            ErrorMessage = string.Empty;
            CanRetry = false;
            try
            {
                if (request.Format == EBookFormat.Epub)
                {
                    await LoadChapterCoreAsync(
                        targetIndex0,
                        request.Generation,
                        cancellationToken,
                        publishGuard: IsRetryCurrent,
                        preserveCurrentUntilValidated: true);
                }
                else if (request.Format == EBookFormat.Pdf)
                {
                    await RenderPageCoreAsync(
                        targetIndex0,
                        request.Generation,
                        cancellationToken,
                        publishGuard: IsRetryCurrent,
                        preserveCurrentUntilValidated: true);
                }
                else
                {
                    return;
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                CancelBookmarkNavigationRetry(retry);
                return;
            }

            if (!ReferenceEquals(
                    _pendingBookmarkNavigationRetry,
                    retry))
            {
                return;
            }
            if (!IsRetryCurrent())
            {
                CancelBookmarkNavigationRetry(retry);
                return;
            }
            if (!IsPublishedBookmarkPositionReady(targetIndex0))
                return;

            _pendingBookmarkNavigationRetry = null;
            ClearBookmarkNavigationRetryPresentation(retry);
            ApplyBookmarkTargetPresentation(request.Target);
            await RefreshBookmarksAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    [RelayCommand]
    public async Task CloseAsync(CancellationToken cancellationToken)
    {
        CancelBookmarkNavigationRetry();
        Interlocked.Increment(ref _generation);
        ClearEpubSearchReturnPoint();
        CancellationTokenSource? operation =
            Volatile.Read(ref _operationCancellation);
        try
        {
            operation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        ClearEpubBookSearchState(clearQuery: true);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!await CloseResourcesCoreAsync(CancellationToken.None))
                return;
            ResetState();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CloseIfCurrentAsync(
        EBookReaderOpenTicket ticket,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!ticket.IsCurrent(
                    Volatile.Read(ref _generation),
                    _lastRequest?.AssetId))
            {
                return;
            }

            CancelBookmarkNavigationRetry();
            Interlocked.Increment(ref _generation);
            ClearEpubSearchReturnPoint();
            try
            {
                _operationCancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            ClearEpubBookSearchState(clearQuery: true);

            if (await CloseResourcesCoreAsync(CancellationToken.None))
            {
                ResetState();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        _openLifecycle.SealForShutdown();
        try
        {
            await CloseAsync(cancellationToken);
            return !IsOpen;
        }
        catch
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _disposeCompleted) != 0)
            return;
        _openLifecycle.SealForShutdown();
        if (!await CloseForShutdownAsync(CancellationToken.None))
        {
            throw new EBookReaderException(
                "ebook.reader.close_unknown");
        }
        if (Interlocked.Exchange(ref _disposeCompleted, 1) != 0)
            return;
        _gate.Dispose();
    }

    private async Task MovePageAsync(int delta)
    {
        await _gate.WaitAsync();
        long generation = Volatile.Read(ref _generation);
        try
        {
            int target = PageIndex + delta;
            bool sourceUnavailable = ActiveFormat switch
            {
                EBookFormat.Pdf => _document is null,
                EBookFormat.Epub => _session is null,
                _ => true
            };
            if (sourceUnavailable
                || target < 0
                || target >= PageCount)
            {
                return;
            }
            if (target != PageIndex)
            {
                ClearEpubSearchReturnPoint();
            }
            CancelBookmarkNavigationRetry();
            ErrorMessage = string.Empty;
            CanRetry = false;
            SelectedTableOfContentsEntry = null;
            TableOfContentsNotice = string.Empty;
            CancellationToken operation =
                _operationCancellation?.Token
                ?? CancellationToken.None;
            if (ActiveFormat == EBookFormat.Epub)
            {
                await LoadChapterCoreAsync(
                    target,
                    generation,
                    operation);
            }
            else
            {
                await RenderPageCoreAsync(
                    target,
                    generation,
                    operation);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool TryParseNavigationPosition(
        string text,
        int pageCount,
        out int index0)
    {
        index0 = 0;
        if (!int.TryParse(
                (text ?? string.Empty).Trim(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out int oneBased)
            || oneBased < 1
            || oneBased > pageCount)
        {
            return false;
        }
        index0 = oneBased - 1;
        return true;
    }

    private void ShowNavigationPositionError()
    {
        NavigationPositionNotice = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.EBookReaderNavigationInvalidFormat),
            PageCount);
    }

    private async Task<bool> LoadChapterCoreAsync(
        int spineIndex0,
        long generation,
        CancellationToken cancellationToken,
        string? targetFragment = null,
        bool suppressProgressSave = false,
        bool recordPublishedPosition = true,
        Func<bool>? publishGuard = null,
        bool preserveCurrentUntilValidated = false)
    {
        EBookReaderSession? session = _session;
        if (session is null
            || ActiveFormat != EBookFormat.Epub
            || generation != Volatile.Read(ref _generation)
            || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (!preserveCurrentUntilValidated)
        {
            _retryChapterIndex0 = spineIndex0;
            _hasDisplayedCurrentPosition = false;
            _failedProgressSave = null;
            if (!suppressProgressSave)
                ProgressNotice = string.Empty;
        }
        IsLoading = true;
        NotifyBookmarkCommandsChanged();
        if (!preserveCurrentUntilValidated)
        {
            ChapterText = string.Empty;
            ChapterNotice = string.Empty;
            ClearChapterSelection();
        }
        try
        {
            session.EnsureActive();
            EBookReaderChapterText chapter =
                await _reader.ReadChapterTextAsync(
                    session,
                    spineIndex0,
                    cancellationToken);
            if (generation != Volatile.Read(ref _generation)
                || cancellationToken.IsCancellationRequested
                || !ReferenceEquals(_session, session)
                || ActiveFormat != EBookFormat.Epub)
            {
                return false;
            }
            if (publishGuard is not null && !publishGuard())
                return false;
            session.EnsureActive();
            PageIndex = chapter.SpineIndex0;
            PageCount = chapter.SpineCount;
            ChapterText = chapter.Text;
            ChapterNotice = ChapterNoticeFor(chapter.Status);
            ErrorMessage = string.Empty;
            CanRetry = false;
            _retryChapterIndex0 = null;
            if (generation != Volatile.Read(ref _generation)
                || cancellationToken.IsCancellationRequested
                || !ReferenceEquals(_session, session)
                || ActiveFormat != EBookFormat.Epub)
            {
                return false;
            }
            session.EnsureActive();
            ApplyChapterAnchor(chapter, targetFragment);
            if (!IsCurrentPublishedSession(
                    session,
                    generation,
                    cancellationToken))
            {
                return false;
            }
            session.EnsureActive();
            if (chapter.HasReadableText && recordPublishedPosition)
            {
                _positionCache.Record(
                    PositionIdentity(session.Document),
                    chapter.SpineIndex0,
                    session.SpineItems.Count);
            }
            _hasDisplayedCurrentPosition = chapter.HasReadableText;
            if (chapter.HasReadableText && !suppressProgressSave)
            {
                await PersistPublishedPositionAsync(
                    session,
                    chapter.SpineIndex0,
                    session.SpineItems.Count,
                    generation,
                    cancellationToken);
                if (!IsCurrentPublishedSession(
                        session,
                        generation,
                        cancellationToken))
                {
                    return false;
                }
            }
            NotifyBookmarkCommandsChanged();
            return true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            if (generation == Volatile.Read(ref _generation)
                && ReferenceEquals(_session, session)
                && ActiveFormat == EBookFormat.Epub
                && (publishGuard is null || publishGuard()))
            {
                ShowFailure(error, isDocumentLoaded: true);
            }
            return false;
        }
        finally
        {
            if (generation == Volatile.Read(ref _generation)
                && ReferenceEquals(_session, session)
                && ActiveFormat == EBookFormat.Epub)
            {
                IsLoading = false;
                PreviousPageCommand.NotifyCanExecuteChanged();
                NextPageCommand.NotifyCanExecuteChanged();
                RetryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private string ChapterNoticeFor(EBookReaderChapterStatus status) =>
        status switch
        {
            EBookReaderChapterStatus.Readable => string.Empty,
            EBookReaderChapterStatus.UnsupportedMediaType =>
                _strings.Get(UiTextKey.EBookReaderChapterUnsupported),
            EBookReaderChapterStatus.NoReadableText =>
                _strings.Get(UiTextKey.EBookReaderChapterNoText),
            EBookReaderChapterStatus.InvalidContent =>
                _strings.Get(UiTextKey.EBookReaderChapterInvalid),
            EBookReaderChapterStatus.BudgetExceeded =>
                _strings.Get(UiTextKey.EBookReaderChapterBudget),
            _ => _strings.Get(UiTextKey.EBookReaderChapterInvalid)
        };

    public void ObserveChapterTextSelection(int start0, int length)
    {
        SetObservedChapterTextSelection(start0, length, notify: true);
    }

    private void SetObservedChapterTextSelection(
        int start0,
        int length,
        bool notify)
    {
        bool valid = IsOpen
            && !IsLoading
            && ActiveFormat == EBookFormat.Epub
            && EBookReaderBookmarkSelectionRules.IsValidRange(
                ChapterText,
                start0,
                length);
        int normalizedStart = valid ? start0 : 0;
        int normalizedLength = valid ? length : 0;
        if (_chapterTextSelectionStart == normalizedStart
            && _chapterTextSelectionLength == normalizedLength)
        {
            return;
        }
        _bookmarkAddIntentVersion++;
        _chapterTextSelectionStart = normalizedStart;
        _chapterTextSelectionLength = normalizedLength;
        if (notify)
            OnPropertyChanged(nameof(HasChapterTextSelection));
    }

    private void ClearChapterSelection()
    {
        ChapterSelectionStart = 0;
        ChapterSelectionLength = 0;
        ChapterSelectionVersion += 1;
        SetObservedChapterTextSelection(0, 0, notify: true);
    }

    private void ApplyChapterAnchor(
        EBookReaderChapterText chapter,
        string? targetFragment)
    {
        SetObservedChapterTextSelection(0, 0, notify: true);
        ChapterSelectionStart = 0;
        ChapterSelectionLength = 0;
        if (string.IsNullOrEmpty(targetFragment))
        {
            TableOfContentsNotice = string.Empty;
            ChapterSelectionVersion += 1;
            return;
        }

        EBookReaderChapterTextAnchor[] matches = chapter.Anchors
            .Where(anchor =>
                StringComparer.Ordinal.Equals(
                    anchor.Id,
                    targetFragment)
                && anchor.Start >= 0
                && anchor.Length > 0
                && anchor.Start <= chapter.Text.Length - anchor.Length
                && ContainsNonWhitespace(
                    chapter.Text,
                    anchor.Start,
                    anchor.Length))
            .ToArray();
        if (matches.Length == 1)
        {
            ChapterSelectionStart = matches[0].Start;
            ChapterSelectionLength = matches[0].Length;
            TableOfContentsNotice =
                _strings.Get(UiTextKey.EBookReaderTocFragmentLocated);
        }
        else
        {
            TableOfContentsNotice =
                _strings.Get(UiTextKey.EBookReaderTocFragmentUnavailable);
        }
        ChapterSelectionVersion += 1;
    }

    private static bool ContainsNonWhitespace(
        string text,
        int start,
        int length)
    {
        for (int index = start; index < start + length; index += 1)
        {
            if (!char.IsWhiteSpace(text[index]))
                return true;
        }
        return false;
    }

    private async Task RenderPageCoreAsync(
        int pageIndex,
        long generation,
        CancellationToken cancellationToken,
        bool suppressProgressSave = false,
        Func<bool>? publishGuard = null,
        bool preserveCurrentUntilValidated = false)
    {
        if (_document is not IRenderedPdfDocument document)
            return;

        bool preserveCurrent =
            preserveCurrentUntilValidated
            && publishGuard is not null;
        int committedPageIndex = PageIndex;
        ImageSource? committedPageImage = PageImage;
        bool committedHasDisplayedPosition =
            _hasDisplayedCurrentPosition;
        if (!preserveCurrent)
        {
            _hasDisplayedCurrentPosition = false;
            _failedProgressSave = null;
            if (!suppressProgressSave)
                ProgressNotice = string.Empty;
            PageIndex = pageIndex;
            PageImage = null;
        }
        IsLoading = true;
        NotifyBookmarkCommandsChanged();
        EBookReaderSession? session = _session;
        try
        {
            session?.EnsureActive();
            byte[] png = await document.RenderPagePngAsync(
                pageIndex,
                cancellationToken);
            ImageSource image = await _pageImageFactory.CreateAsync(
                png,
                cancellationToken);
            if (generation != Volatile.Read(ref _generation)
                || cancellationToken.IsCancellationRequested)
            {
                return;
            }
            if (session is null
                || !ReferenceEquals(
                    _document,
                    document)
                || !ReferenceEquals(
                    _session,
                    session))
            {
                return;
            }
            session.EnsureActive();
            if (generation != Volatile.Read(ref _generation)
                || cancellationToken.IsCancellationRequested)
            {
                return;
            }
            if (session is null
                || !ReferenceEquals(_document, document)
                || !ReferenceEquals(_session, session)
                || ActiveFormat != EBookFormat.Pdf)
            {
                return;
            }
            session.EnsureActive();
            if (publishGuard is not null
                && !publishGuard())
            {
                return;
            }

            if (preserveCurrent && PageIndex != pageIndex)
                PageIndex = pageIndex;
            if (publishGuard is not null
                && !publishGuard())
            {
                if (preserveCurrent
                    && PageIndex != committedPageIndex)
                {
                    PageIndex = committedPageIndex;
                }
                return;
            }
            PageImage = image;
            if (generation != Volatile.Read(ref _generation)
                || cancellationToken.IsCancellationRequested
                || session is null
                || !ReferenceEquals(_document, document)
                || !ReferenceEquals(_session, session))
            {
                if (preserveCurrent)
                {
                    PageImage = committedPageImage;
                    if (PageIndex != committedPageIndex)
                        PageIndex = committedPageIndex;
                }
                return;
            }
            session.EnsureActive();
            if (publishGuard is not null
                && !publishGuard())
            {
                if (preserveCurrent)
                {
                    PageImage = committedPageImage;
                    if (PageIndex != committedPageIndex)
                        PageIndex = committedPageIndex;
                }
                return;
            }
            ErrorMessage = string.Empty;
            CanRetry = false;
            _positionCache.Record(
                PositionIdentity(session.Document),
                pageIndex,
                document.PageCount);
            _hasDisplayedCurrentPosition = true;
            if (!suppressProgressSave)
            {
                await PersistPublishedPositionAsync(
                    session,
                    pageIndex,
                    document.PageCount,
                    generation,
                    cancellationToken);
                if (!IsCurrentPublishedSession(
                        session,
                        generation,
                        cancellationToken))
                {
                    return;
                }
            }
            NotifyBookmarkCommandsChanged();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            if (generation == Volatile.Read(ref _generation)
                && ReferenceEquals(_document, document)
                && ReferenceEquals(_session, session)
                && ActiveFormat == EBookFormat.Pdf
                && (publishGuard is null || publishGuard()))
            {
                if (preserveCurrent)
                {
                    PageIndex = committedPageIndex;
                    PageImage = committedPageImage;
                    _hasDisplayedCurrentPosition =
                        committedHasDisplayedPosition;
                }
                ShowFailure(error, isDocumentLoaded: true);
            }
        }
        finally
        {
            if (generation == Volatile.Read(ref _generation)
                && ReferenceEquals(_document, document)
                && ReferenceEquals(_session, session)
                && ActiveFormat == EBookFormat.Pdf)
            {
                IsLoading = false;
                PreviousPageCommand.NotifyCanExecuteChanged();
                NextPageCommand.NotifyCanExecuteChanged();
                RetryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private async Task<bool> CloseResourcesCoreAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_document is not null)
        {
            try
            {
                await _document.DisposeAsync();
                _document = null;
            }
            catch (Exception error)
            {
                ShowFailure(error, isDocumentLoaded: true);
                return false;
            }
        }
        if (_session is not null)
        {
            try
            {
                await _session.DisposeAsync();
                _session = null;
            }
            catch (Exception error)
            {
                ShowFailure(error, isDocumentLoaded: true);
                return false;
            }
        }
        try
        {
            await _reader.RetryRetainedCleanupAsync(
                CancellationToken.None);
        }
        catch (Exception error)
        {
            ShowFailure(error, isDocumentLoaded: false);
            return false;
        }
        return true;
    }

    private bool IsCurrentPublishedSession(
        EBookReaderSession session,
        long generation,
        CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && generation == Volatile.Read(ref _generation)
        && ReferenceEquals(_session, session)
        && ActiveFormat == session.Document.Format
        && (session.Document.Format != EBookFormat.Pdf
            || _document is not null);

    private async Task PersistPublishedPositionAsync(
        EBookReaderSession session,
        int positionIndex0,
        int positionCount,
        long generation,
        CancellationToken cancellationToken)
    {
        var snapshot = new SavedProgressSnapshot(
            PositionIdentity(session.Document),
            positionIndex0,
            positionCount);
        if (_persistedProgressSnapshot == snapshot)
        {
            _failedProgressSave = null;
            ProgressNotice = string.Empty;
            return;
        }

        void SaveFailed()
        {
            _failedProgressSave = new FailedProgressSave(session, generation, snapshot);
            ProgressNotice = _strings.Get(UiTextKey.EBookReaderProgressSaveFailed);
        }

        EBookReaderProgressSaveResult result;
        try
        {
            result = await _reader.SaveProgressAsync(
                session,
                positionIndex0,
                positionCount,
                CancellationToken.None);
        }
        catch
        {
            if (IsCurrentPublishedSession(
                    session,
                    generation,
                    cancellationToken))
            {
                SaveFailed();
            }
            return;
        }

        bool confirmed = result.Status is
                EBookReaderProgressSaveStatus.Saved
                    or EBookReaderProgressSaveStatus.Unchanged
            && result.Progress is { } persisted
            && persisted.PositionIndex0 == positionIndex0
            && persisted.PositionCount == positionCount;
        if (confirmed)
        {
            // An accepted write can finish while CloseAsync drains the reader.
            // Invalidate the host's list without publishing the outgoing session's UI.
            try
            {
                ReadingPositionConfirmed?.Invoke();
            }
            catch
            {
                // A list refresh failure cannot undo the confirmed save.
            }
        }

        if (!IsCurrentPublishedSession(
                session,
                generation,
                cancellationToken))
        {
            return;
        }

        if (confirmed)
        {
            bool firstPersistedPosition = !_hasPersistedProgress;
            _hasPersistedProgress = true;
            _persistedProgressSnapshot = snapshot;
            _failedProgressSave = null;
            ProgressNotice = _retryingProgressSave || result.Status
                == EBookReaderProgressSaveStatus.Saved
                    ? _strings.Get(UiTextKey.EBookReaderProgressSaved)
                    : string.Empty;
            if (firstPersistedPosition)
            {
                try
                {
                    ReadingProgressCommitted?.Invoke();
                }
                catch
                {
                    // Persistence and reading remain successful when a
                    // collection-refresh subscriber fails.
                }
            }
            return;
        }

        SaveFailed();
    }

    private sealed record FailedProgressSave(
        EBookReaderSession Session, long Generation, SavedProgressSnapshot Position);

    private static EBookReaderPositionIdentity PositionIdentity(
        EBookReaderDocument document) =>
        new(
            document.SpaceId,
            document.AssetId,
            document.Format,
            document.Length,
            document.Sha256);

    private readonly record struct SavedProgressSnapshot(
        EBookReaderPositionIdentity Identity,
        int PositionIndex0,
        int PositionCount);

    private readonly record struct BookmarkAddIntentRequest(
        long IntentVersion,
        string BookmarkLabelDraft,
        string Label,
        int PageIndex,
        int PageCount,
        string ChapterTextSnapshot,
        int SelectionStart0,
        int SelectionLength,
        EBookReaderBookmarkSelection? Selection);

    private readonly record struct InitialPositionResolution(
        int PositionIndex0,
        bool SuppressInitialSave,
        bool TargetChanged = false);

    private readonly record struct EBookReaderOpenAttempt(
        EBookReaderOpenTicket? Ticket,
        bool TargetChanged)
    {
        public static EBookReaderOpenAttempt Failed { get; } =
            new(Ticket: null, TargetChanged: false);

        public static EBookReaderOpenAttempt Changed { get; } =
            new(Ticket: null, TargetChanged: true);
    }

    private void ShowFailure(Exception error, bool isDocumentLoaded)
    {
        TableOfContentsNotice = string.Empty;
        SelectedTableOfContentsEntry = null;
        ErrorMessage = error switch
        {
            EBookReaderException
            {
                Code: "ebook.reader.source_missing"
                    or "ebook.reader.source_unavailable"
            } => _strings.Get(UiTextKey.EBookReaderSourceUnavailable),
            EBookReaderException
            {
                Code: "ebook.reader.source_changed"
                    or "ebook.reader.binding_changed"
            } => _strings.Get(UiTextKey.EBookReaderSourceChanged),
            EBookReaderException
            {
                Code: "ebook.reader.invalid_content"
                    or "ebook.reader.invalid_length"
            } => _strings.Get(UiTextKey.EBookReaderInvalidDocument),
            PreviewUnsupportedException
                or PreviewNotRegisteredException =>
                _strings.Get(UiTextKey.EBookReaderUnavailable),
            _ when isDocumentLoaded
                && ActiveFormat == EBookFormat.Epub =>
                _strings.Get(UiTextKey.EBookReaderChapterFailed),
            _ when isDocumentLoaded =>
                _strings.Get(UiTextKey.EBookReaderPageFailed),
            _ => _strings.Get(UiTextKey.EBookReaderOpenFailed)
        };
        CanRetry = true;
        IsLoading = false;
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
    }

    private void ApplyTableOfContents(
        EBookReaderTableOfContents tableOfContents)
    {
        Interlocked.Increment(
            ref _tableOfContentsFilterRevision);
        TableOfContentsStatus = tableOfContents.Status;
        _allTableOfContents = tableOfContents.Items
            .Select(item =>
            {
                string identity = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.EBookReaderTocEntryIdentityFormat),
                    item.Order + 1,
                    item.SpineIndex0 + 1);
                string accessibleName = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.EBookReaderTocEntryAccessibleFormat),
                    item.Label,
                    identity);
                return new EBookReaderTocEntryViewModel(
                    item.Order,
                    item.Depth,
                    item.Label,
                    item.SpineIndex0,
                    item.Fragment,
                    identity,
                    accessibleName);
            })
            .ToArray();
        TableOfContentsFilterText = string.Empty;
        SelectedTableOfContentsEntry = null;
        TableOfContentsNotice = string.Empty;
        TableOfContentsFilterNotice = string.Empty;
        PublishTableOfContentsFilter();
    }

    private void ResetTableOfContentsState()
    {
        Interlocked.Increment(
            ref _tableOfContentsFilterRevision);
        _allTableOfContents =
            Array.Empty<EBookReaderTocEntryViewModel>();
        TableOfContents = Array.Empty<EBookReaderTocEntryViewModel>();
        TableOfContentsStatus =
            EBookReaderTableOfContentsStatus.Missing;
        TableOfContentsFilterText = string.Empty;
        TableOfContentsFilterNotice = string.Empty;
        SelectedTableOfContentsEntry = null;
        TableOfContentsNotice = string.Empty;
        _retryChapterIndex0 = null;
    }

    private void ResetState()
    {
        _pendingBookmarkNavigationRetry = null;
        _lastRequest = null;
        IsOpen = false;
        IsLoading = false;
        CanRetry = false;
        PageImage = null;
        PdfRotationDegrees = 0;
        ChapterText = string.Empty;
        ClearChapterSelection();
        ClearEpubSearchState(clearQuery: true);
        ClearEpubBookSearchState(clearQuery: true);
        ClearEpubSearchReturnPoint();
        _epubSearchReturnSelectionPresentationVersion = -1;
        ChapterNotice = string.Empty;
        ErrorMessage = string.Empty;
        Title = string.Empty;
        PageIndex = 0;
        PageCount = 0;
        _hasDisplayedCurrentPosition = false;
        _hasPersistedProgress = false;
        _persistedProgressSnapshot = null;
        _failedProgressSave = null;
        BookmarkLabel = string.Empty;
        BookmarkRenameLabel = string.Empty;
        BookmarkNotice = string.Empty;
        ProgressNotice = string.Empty;
        SelectedBookmark = null;
        Bookmarks = Array.Empty<EBookReaderBookmarkViewModel>();
        ResetBookmarkFilterState();
        OnPropertyChanged(nameof(BookmarkEmptyVisibility));
        NotifyBookmarkCommandsChanged();
        NavigationPositionText = string.Empty;
        NavigationPositionNotice = string.Empty;
        ActiveFormat = EBookFormat.Pdf;
        ResetTableOfContentsState();
        _operationCancellation?.Dispose();
        _operationCancellation = null;
    }

    private sealed record EpubSearchReturnPoint(
        EBookReaderSession Session,
        EBookReaderPositionIdentity DocumentIdentity,
        long Generation,
        int SpineIndex0,
        EBookReaderBookmarkSelection? Selection);

    private sealed record BookmarkNavigationRequest(
        EBookReaderSession Session,
        EBookReaderPositionIdentity Identity,
        long Generation,
        EBookFormat Format,
        int PageCount,
        CancellationTokenSource? OperationSource,
        long SelectionRevision,
        long ProjectionRevision,
        EBookReaderBookmarkViewModel Target);

    private sealed record BookmarkNavigationRetry(
        BookmarkNavigationRequest Request,
        long ExpectedSelectionRevision,
        Guid BookmarkId,
        int PositionIndex0,
        int PositionCount,
        EBookReaderBookmarkSelection? Selection,
        string FailureErrorMessage,
        string FailureNotice,
        long FailureNoticeVersion,
        bool FailureCanRetry);
}

public enum EBookReaderProgressOpenStatus
{
    Opened,
    TargetChanged,
    Failed,
    Cancelled
}

public sealed record EBookReaderProgressOpenResult(
    EBookReaderProgressOpenStatus Status,
    EBookReaderOpenTicket? Ticket);

public enum EBookReaderBookmarkOpenStatus
{
    Failed = 0,
    OpenedBook = 1,
    OpenedBookmark = 2,
    Superseded = 3
}

public sealed record EBookReaderBookmarkOpenResult(
    EBookReaderOpenTicket? Ticket,
    EBookReaderBookmarkOpenStatus Status,
    bool BookmarkApplied)
{
    public EBookReaderBookmarkOpenResult(
        EBookReaderOpenTicket? ticket,
        bool BookmarkApplied)
        : this(
            ticket,
            ticket is null
                ? EBookReaderBookmarkOpenStatus.Failed
                : BookmarkApplied
                    ? EBookReaderBookmarkOpenStatus.OpenedBookmark
                    : EBookReaderBookmarkOpenStatus.OpenedBook,
            BookmarkApplied)
    {
    }

    public static EBookReaderBookmarkOpenResult Failed { get; } =
        new(
            null,
            EBookReaderBookmarkOpenStatus.Failed,
            BookmarkApplied: false);

    public static EBookReaderBookmarkOpenResult OpenedBook(
        EBookReaderOpenTicket ticket) =>
        new(
            ticket,
            EBookReaderBookmarkOpenStatus.OpenedBook,
            BookmarkApplied: false);

    public static EBookReaderBookmarkOpenResult OpenedBookmark(
        EBookReaderOpenTicket ticket) =>
        new(
            ticket,
            EBookReaderBookmarkOpenStatus.OpenedBookmark,
            BookmarkApplied: true);

    public static EBookReaderBookmarkOpenResult Superseded(
        EBookReaderOpenTicket ticket) =>
        new(
            ticket,
            EBookReaderBookmarkOpenStatus.Superseded,
            BookmarkApplied: false);
}

public sealed record EBookReaderTocEntryViewModel(
    int Order,
    int Depth,
    string Label,
    int SpineIndex0,
    string? Fragment,
    string IdentityText,
    string AccessibleName)
{
    private const int MaximumVisualDepth = 6;
    private const double VisualIndentPerDepth = 12;

    public bool HasFragment => !string.IsNullOrEmpty(Fragment);

    public Thickness IndentMargin => new(
        Math.Clamp(Depth, 0, MaximumVisualDepth)
            * VisualIndentPerDepth,
        0,
        0,
        0);
}

public sealed record EBookReaderBookSearchHitViewModel(
    int SpineIndex0,
    int Start0,
    int Length,
    string MatchedText,
    string QuerySnapshot,
    string PositionText,
    string Snippet,
    string AccessibleName);

public sealed record EBookReaderBookmarkViewModel(
    EBookReaderBookmark Bookmark,
    EBookReaderPositionIdentity Identity,
    string PositionText,
    string AccessibleName)
{
    public Guid Id => Bookmark.Id;

    public string Label => Bookmark.Label;
}
