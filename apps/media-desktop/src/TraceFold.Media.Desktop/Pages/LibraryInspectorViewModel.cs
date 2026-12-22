using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using MediaKindValue = TraceFold.Media.Application.Intake.MediaKind;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class LibraryInspectorViewModel : ObservableObject
{
    private readonly IMediaPreviewResolver _previewResolver;
    private readonly ISoftwareLaunchCatalogReader? _softwareCatalog;
    private SoftwareLaunchCatalogBinding? _softwareLaunchCatalogBinding;
    private readonly ISoftwareLaunchHistoryReader? _softwareLaunchHistory;
    private readonly ISoftwareLaunchHistoryPagedReader?
        _softwareLaunchHistoryPaged;
    private readonly ISoftwareLaunchHistoryOrdinalPagedReader?
        _softwareLaunchHistoryOrdinalPaged;
    private readonly ISoftwareLaunchHistoryStatusPagedReader?
        _softwareLaunchHistoryStatusPaged;
    private readonly IRecentSoftwareImportLookupService?
        _softwareImportLookup;
    private readonly ILibraryLifecycleHistoryService? _lifecycleHistory;
    private readonly IUiStringProvider? _softwareStrings;
    private readonly Func<CancellationToken, Task>? _resetComicReader;
    private readonly bool _useComicReaderTryReset;
    private long _comicReaderLoadGeneration;
    private long _comicReaderSelectionGeneration;
    private long _softwareCatalogLoadGeneration;
    private long _softwareLaunchHistoryLoadGeneration;
    private long _softwareImportRecordLoadGeneration;
    private long _lifecycleHistoryLoadGeneration;
    private long _storedSha256SelectionGeneration = -1;
    private IReadOnlyList<SoftwareInventoryRowViewModel>
        _softwareInventory = [];
    private IReadOnlyList<SoftwareInventoryRowViewModel>
        _softwareInventoryProjection = [];
    private int _softwareInventoryVisibleCount;
    private int _softwareInventoryFileCount;
    private int _softwareInventoryDirectoryCount;
    private string _appliedSoftwareInventoryQuery = string.Empty;
    private Guid? _softwareImportRecordOperationId;
    private Guid? _softwareImportRecordPackageId;
    private Guid? _softwareImportRecordAssetId;
    private SoftwareLaunchHistoryCursor? _softwareLaunchHistoryNextCursor;
    private int? _softwareLaunchHistoryLaunchOrdinal;
    private SoftwareLaunchLedgerState? _softwareLaunchHistoryStatus;
    private LibraryLifecycleHistoryCursor? _lifecycleHistoryNextCursor;
    private int _lifecycleHistoryInvalidReceiptCount;
    private bool _selectionPresentationGateActive;

    public LibraryInspectorViewModel(
        MetadataEditorViewModel metadata,
        IMediaPreviewResolver previewResolver,
        ComicReaderViewModel? comicReader = null,
        ISoftwareLaunchCatalogReader? softwareCatalog = null,
        IUiStringProvider? strings = null,
        ILibraryLifecycleHistoryService? lifecycleHistory = null,
        ISoftwareLaunchHistoryReader? softwareLaunchHistory = null,
        IRecentSoftwareImportLookupService? softwareImportLookup = null)
        : this(
            metadata,
            previewResolver,
            comicReader,
            softwareCatalog,
            strings,
            lifecycleHistory,
            softwareLaunchHistory,
            softwareImportLookup,
            resetComicReader: null,
            useComicReaderTryReset: true)
    {
    }

    internal LibraryInspectorViewModel(
        MetadataEditorViewModel metadata,
        IMediaPreviewResolver previewResolver,
        ComicReaderViewModel? comicReader,
        Func<CancellationToken, Task>? resetComicReader,
        ISoftwareLaunchCatalogReader? softwareCatalog = null,
        IUiStringProvider? strings = null,
        ILibraryLifecycleHistoryService? lifecycleHistory = null,
        ISoftwareLaunchHistoryReader? softwareLaunchHistory = null,
        IRecentSoftwareImportLookupService? softwareImportLookup = null)
        : this(
            metadata,
            previewResolver,
            comicReader,
            softwareCatalog,
            strings,
            lifecycleHistory,
            softwareLaunchHistory,
            softwareImportLookup,
            resetComicReader,
            useComicReaderTryReset: false)
    {
    }

    private LibraryInspectorViewModel(
        MetadataEditorViewModel metadata,
        IMediaPreviewResolver previewResolver,
        ComicReaderViewModel? comicReader,
        ISoftwareLaunchCatalogReader? softwareCatalog,
        IUiStringProvider? strings,
        ILibraryLifecycleHistoryService? lifecycleHistory,
        ISoftwareLaunchHistoryReader? softwareLaunchHistory,
        IRecentSoftwareImportLookupService? softwareImportLookup,
        Func<CancellationToken, Task>? resetComicReader,
        bool useComicReaderTryReset)
    {
        Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _previewResolver = previewResolver
            ?? throw new ArgumentNullException(nameof(previewResolver));
        _softwareCatalog = softwareCatalog;
        _softwareLaunchHistory = softwareLaunchHistory;
        _softwareLaunchHistoryPaged =
            softwareLaunchHistory as ISoftwareLaunchHistoryPagedReader;
        _softwareLaunchHistoryOrdinalPaged =
            softwareLaunchHistory
                as ISoftwareLaunchHistoryOrdinalPagedReader;
        _softwareLaunchHistoryStatusPaged =
            softwareLaunchHistory
                as ISoftwareLaunchHistoryStatusPagedReader;
        _softwareImportLookup = softwareImportLookup;
        _lifecycleHistory = lifecycleHistory;
        _softwareStrings = strings;
        SoftwareLaunchHistoryStatusOptions =
            BuildSoftwareLaunchHistoryStatusOptions();
        SelectedSoftwareLaunchHistoryStatus =
            SoftwareLaunchHistoryStatusOptions[0];
        ComicReader = comicReader;
        if (ComicReader is not null)
        {
            ComicReader.PropertyChanged += OnComicReaderPropertyChanged;
        }
        _resetComicReader = resetComicReader;
        _useComicReaderTryReset = useComicReaderTryReset;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ComicReaderVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderLoadingVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderRetryVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderSavedPositionVisibility))]
    [NotifyPropertyChangedFor(nameof(EditorStatusVisibility))]
    [NotifyPropertyChangedFor(nameof(StoredSha256DisplayValue))]
    [NotifyPropertyChangedFor(nameof(StoredSha256Visibility))]
    [NotifyPropertyChangedFor(nameof(PdfReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EpubTextReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EBookBookmarkSearchVisibility))]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportRecordVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadSoftwareImportRecordCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreSoftwareLaunchHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSoftwareLaunchHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreLifecycleHistoryCommand))]
    public partial Guid? AssetId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PdfReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EpubTextReaderOpenVisibility))]
    public partial string ActualFilename { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DisplayName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial PreviewDescriptor? Preview { get; private set; }

    [ObservableProperty]
    public partial IPreviewReadLease? PreviewReadLease { get; private set; }

    [ObservableProperty]
    public partial string TechnicalSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StoredSha256DisplayValue))]
    [NotifyPropertyChangedFor(nameof(StoredSha256Visibility))]
    public partial string StoredSha256 { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool StoredSha256Expanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorStatusVisibility))]
    public partial string EditorStatusMessage { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditableMetadataVisibility))]
    [NotifyPropertyChangedFor(nameof(MetadataOnlyVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderSavedPositionVisibility))]
    [NotifyPropertyChangedFor(nameof(PdfReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EpubTextReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EBookBookmarkSearchVisibility))]
    public partial bool IsMetadataOnly { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaPreviewVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderSavedPositionVisibility))]
    [NotifyPropertyChangedFor(nameof(PdfReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EpubTextReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EBookBookmarkSearchVisibility))]
    public partial LibraryLifecycleState? LifecycleState { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaPreviewVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderLoadingVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderRetryVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderSavedPositionVisibility))]
    [NotifyPropertyChangedFor(nameof(PdfReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EpubTextReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EBookBookmarkSearchVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchEmptyVisibility))]
    public partial MediaKind? MediaKind { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ComicReaderVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderLoadingVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderRetryVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderSavedPositionVisibility))]
    public partial bool IsComicReaderLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ComicReaderVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderLoadingVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderRetryVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(ComicReaderSavedPositionVisibility))]
    [NotifyPropertyChangedFor(nameof(EditorStatusVisibility))]
    [NotifyPropertyChangedFor(nameof(StoredSha256DisplayValue))]
    [NotifyPropertyChangedFor(nameof(StoredSha256Visibility))]
    [NotifyPropertyChangedFor(nameof(PdfReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EpubTextReaderOpenVisibility))]
    [NotifyPropertyChangedFor(nameof(EBookBookmarkSearchVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportRecordVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadSoftwareImportRecordCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreSoftwareLaunchHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSoftwareLaunchHistoryCommand))]
    public partial Guid? CurrentSelectionAssetId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogStatusVisibility))]
    public partial bool IsSoftwareCatalogLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchEmptyVisibility))]
    [NotifyCanExecuteChangedFor(nameof(SearchSoftwareInventoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadSoftwareImportRecordCommand))]
    public partial bool HasLoadedSoftwareCatalogSnapshot { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLoadMoreVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreSoftwareInventoryCommand))]
    public partial bool HasMoreSoftwareInventory { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogStatusVisibility))]
    public partial string SoftwareCatalogStatusMessage { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string SoftwareCatalogCountsText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchSoftwareInventoryCommand))]
    public partial string SoftwareInventorySearchQuery { get; set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareCatalogEmptyText))]
    public partial bool IsSoftwareInventorySearchActive { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchReviewVisibility))]
    public partial bool HasSoftwareLaunchEntries { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(FilterSoftwareLaunchHistoryBySelectedEntryCommand))]
    public partial SoftwareLaunchEntryRowViewModel?
        SelectedSoftwareLaunchEntry { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(ApplySoftwareLaunchHistoryStatusFilterCommand))]
    public partial SoftwareLaunchHistoryStatusFilterOption?
        SelectedSoftwareLaunchHistoryStatus { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryLoadMoreVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryTruncatedVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreSoftwareLaunchHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSoftwareLaunchHistoryCommand))]
    public partial bool HasLoadedSoftwareLaunchHistory { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryLoadMoreVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryTruncatedVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreSoftwareLaunchHistoryCommand))]
    public partial bool HasMoreSoftwareLaunchHistory { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryLoadMoreVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryLoadingVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryTruncatedVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreSoftwareLaunchHistoryCommand))]
    public partial bool IsSoftwareLaunchHistoryLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryStatusVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareLaunchHistoryEmptyVisibility))]
    public partial string SoftwareLaunchHistoryStatusMessage { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportRecordStatusVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportRecordDetailsVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportRecordLoadingVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadSoftwareImportRecordCommand))]
    public partial bool IsSoftwareImportRecordLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportRecordStatusVisibility))]
    public partial string SoftwareImportRecordStatusMessage
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportRecordVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportRecordDetailsVisibility))]
    public partial bool HasLoadedSoftwareImportRecord { get; private set; }

    [ObservableProperty]
    public partial string SoftwareImportRecordOperationText
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial string SoftwareImportRecordCommitText
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial string SoftwareImportRecordSourceText
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial string SoftwareImportRecordSourceCleanupText
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial string SoftwareImportRecordCreatedText
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial string SoftwareImportRecordCommittedText
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    public partial string SoftwareImportRecordAccessibleName
    {
        get;
        private set;
    } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryPanelVisibility))]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryButtonText))]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryLoadingVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreLifecycleHistoryCommand))]
    public partial bool IsLifecycleHistoryExpanded { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryLoadingVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreLifecycleHistoryCommand))]
    public partial bool IsLifecycleHistoryLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryEmptyVisibility))]
    public partial bool HasLoadedLifecycleHistory { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryLoadMoreVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreLifecycleHistoryCommand))]
    public partial bool HasMoreLifecycleHistory { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LifecycleHistoryStatusVisibility))]
    public partial string LifecycleHistoryStatusMessage { get; private set; } =
        string.Empty;

    public MetadataEditorViewModel Metadata { get; }

    public ComicReaderViewModel? ComicReader { get; }

    public ObservableCollection<SoftwareInventoryRowViewModel>
        SoftwareInventoryRows { get; } = [];

    public ObservableCollection<SoftwareLaunchEntryRowViewModel>
        SoftwareLaunchEntryRows { get; } = [];

    public ObservableCollection<SoftwareLaunchHistoryRowViewModel>
        SoftwareLaunchHistoryRows { get; } = [];

    public IReadOnlyList<SoftwareLaunchHistoryStatusFilterOption>
        SoftwareLaunchHistoryStatusOptions { get; }

    public ObservableCollection<LibraryLifecycleHistoryRowViewModel>
        LifecycleHistoryRows { get; } = [];

    public Visibility MediaPreviewVisibility =>
        !IsMetadataOnly
            && SupportsMediaPreview(MediaKind)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility PdfReaderOpenVisibility =>
        EBookReaderOpenVisibilityFor(".pdf");

    public Visibility EpubTextReaderOpenVisibility =>
        EBookReaderOpenVisibilityFor(".epub");

    public Visibility EBookBookmarkSearchVisibility =>
        !IsMetadataOnly
            && MediaKind == MediaKindValue.EBook
            && LifecycleState is null or LibraryLifecycleState.Active
            && AssetId is Guid assetId
            && MatchesCurrentSelection(assetId)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareCatalogVisibility =>
        MediaKind == MediaKindValue.Software
        && AssetId is Guid assetId
        && MatchesCurrentSelection(assetId)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareCatalogEmptyVisibility =>
        SoftwareCatalogVisibility == Visibility.Visible
        && !IsSoftwareCatalogLoading
        && HasLoadedSoftwareCatalogSnapshot
        && SoftwareInventoryRows.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLoadMoreVisibility =>
        HasMoreSoftwareInventory
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareCatalogStatusVisibility =>
        !string.IsNullOrWhiteSpace(SoftwareCatalogStatusMessage)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchEmptyVisibility =>
        SoftwareCatalogVisibility == Visibility.Visible
        && !IsSoftwareCatalogLoading
        && HasLoadedSoftwareCatalogSnapshot
        && !HasSoftwareLaunchEntries
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchReviewVisibility =>
        SoftwareCatalogVisibility == Visibility.Visible
        && !IsSoftwareCatalogLoading
        && HasLoadedSoftwareCatalogSnapshot
        && HasSoftwareLaunchEntries
        && _softwareLaunchCatalogBinding is { IsActive: true }
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchHistoryVisibility =>
        SoftwareCatalogVisibility == Visibility.Visible
        && HasLoadedSoftwareCatalogSnapshot
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchHistoryEmptyVisibility =>
        SoftwareLaunchHistoryVisibility == Visibility.Visible
        && HasLoadedSoftwareLaunchHistory
        && SoftwareLaunchHistoryRows.Count == 0
        && string.IsNullOrWhiteSpace(
            SoftwareLaunchHistoryStatusMessage)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchHistoryStatusVisibility =>
        !string.IsNullOrWhiteSpace(
            SoftwareLaunchHistoryStatusMessage)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchHistoryLoadMoreVisibility =>
        HasLoadedSoftwareLaunchHistory
        && HasMoreSoftwareLaunchHistory
        && !IsSoftwareLaunchHistoryLoading
        && SupportsSoftwareLaunchHistoryCurrentScope()
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchHistoryLoadingVisibility =>
        IsSoftwareLaunchHistoryLoading
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchHistoryTruncatedVisibility =>
        HasMoreSoftwareLaunchHistory
        && !IsSoftwareLaunchHistoryLoading
        && !SupportsSoftwareLaunchHistoryCurrentScope()
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanFilterSoftwareLaunchHistoryByEntry =>
        _softwareLaunchHistoryOrdinalPaged is not null
        && HasSoftwareLaunchEntries;

    public Visibility SoftwareLaunchHistoryEntryFilterVisibility =>
        SoftwareLaunchHistoryVisibility == Visibility.Visible
        && CanFilterSoftwareLaunchHistoryByEntry
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchHistoryClearEntryFilterVisibility =>
        SoftwareLaunchHistoryVisibility == Visibility.Visible
        && _softwareLaunchHistoryLaunchOrdinal is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanFilterSoftwareLaunchHistoryByStatus =>
        _softwareLaunchHistoryStatusPaged is not null
        && SoftwareLaunchHistoryVisibility == Visibility.Visible;

    public Visibility SoftwareLaunchHistoryStatusFilterVisibility =>
        CanFilterSoftwareLaunchHistoryByStatus
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareLaunchHistoryClearStatusFilterVisibility =>
        SoftwareLaunchHistoryVisibility == Visibility.Visible
        && _softwareLaunchHistoryStatus is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareImportRecordVisibility =>
        SoftwareCatalogVisibility == Visibility.Visible
        && HasLoadedSoftwareCatalogSnapshot
        && _softwareImportRecordOperationId is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareImportRecordDetailsVisibility =>
        SoftwareImportRecordVisibility == Visibility.Visible
        && HasLoadedSoftwareImportRecord
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareImportRecordLoadingVisibility =>
        SoftwareImportRecordVisibility == Visibility.Visible
        && IsSoftwareImportRecordLoading
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareImportRecordStatusVisibility =>
        SoftwareImportRecordVisibility == Visibility.Visible
        && !string.IsNullOrWhiteSpace(
            SoftwareImportRecordStatusMessage)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility LifecycleHistoryVisibility =>
        AssetId is Guid assetId
        && MatchesCurrentSelection(assetId)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility LifecycleHistoryPanelVisibility =>
        IsLifecycleHistoryExpanded
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility LifecycleHistoryEmptyVisibility =>
        IsLifecycleHistoryExpanded
        && !IsLifecycleHistoryLoading
        && HasLoadedLifecycleHistory
        && LifecycleHistoryRows.Count == 0
        && string.IsNullOrWhiteSpace(LifecycleHistoryStatusMessage)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility LifecycleHistoryLoadingVisibility =>
        IsLifecycleHistoryExpanded && IsLifecycleHistoryLoading
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility LifecycleHistoryLoadMoreVisibility =>
        IsLifecycleHistoryExpanded && HasMoreLifecycleHistory
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility LifecycleHistoryStatusVisibility =>
        !string.IsNullOrWhiteSpace(LifecycleHistoryStatusMessage)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string LifecycleHistoryButtonText =>
        IsLifecycleHistoryExpanded
            ? UiText(
                UiTextKey.LibraryLifecycleHistoryHide,
                "Hide lifecycle operations")
            : UiText(
                UiTextKey.LibraryLifecycleHistoryShow,
                "View lifecycle operations");

    public string LifecycleHistoryHeading =>
        UiText(
            UiTextKey.LibraryLifecycleHistoryHeading,
            "Committed lifecycle operations");

    public string LifecycleHistoryHelp =>
        UiText(
            UiTextKey.LibraryLifecycleHistoryHelp,
            "Committed archive, remove and restore operations for this "
            + "asset, read newest first in bounded pages. Operator "
            + "identity is not recorded.");

    public string LifecycleHistoryEmptyText =>
        UiText(
            UiTextKey.LibraryLifecycleHistoryEmpty,
            "No committed lifecycle operations.");

    public string LifecycleHistoryLoadMoreLabel =>
        UiText(
            UiTextKey.LibraryLifecycleHistoryLoadMore,
            "Load older lifecycle operations");

    public string SoftwareCatalogHeading =>
        SoftwareText(
            UiTextKey.SoftwareCatalogHeading,
            "Registered software inventory");

    public string SoftwareCatalogHelp =>
        SoftwareText(
            UiTextKey.SoftwareCatalogHelp,
            "Read-only entries from the registered package manifest. "
            + "This does not inspect the current disk contents. "
            + "File and directory totals include explicit empty "
            + "directories and implied parent directories; only the "
            + "first page is shown initially. Search is literal, "
            + "uses ordinal case-insensitive matching, and runs over "
            + "this complete loaded "
            + "snapshot.");

    public string SoftwareLaunchEntriesHeading =>
        SoftwareText(
            UiTextKey.SoftwareCatalogLaunchEntriesHeading,
            "Registered launch entries");

    public string SoftwareLoadMoreLabel =>
        SoftwareText(
            UiTextKey.SoftwareCatalogLoadMore,
            "Load more inventory entries");

    public string SoftwareCatalogEmptyText =>
        IsSoftwareInventorySearchActive
            ? SoftwareText(
                UiTextKey.SoftwareCatalogSearchNoMatch,
                "No registered inventory entry matches this search.")
            : SoftwareText(
                UiTextKey.SoftwareCatalogEmpty,
                "No registered inventory entries.");

    public string SoftwareLaunchEmptyText =>
        SoftwareText(
            UiTextKey.SoftwareCatalogLaunchEmpty,
            "No launch entry is registered for this package.");

    public string SoftwareLaunchHistoryHeading =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryHeading,
            "Recent registered launch records");

    public string SoftwareLaunchHistoryHelp =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryHelp,
            "Durable launch attempts for this package, newest first. "
            + "These are historical ledger facts, not a claim that a "
            + "process is currently running. Arguments and paths are "
            + "not shown. Load older records in bounded pages when "
            + "available.");

    public string SoftwareLaunchHistoryRefreshLabel =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryRefresh,
            "Refresh launch records");

    public string SoftwareLaunchHistoryLoadMoreLabel =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryLoadMore,
            "Load older launch records");

    public string SoftwareLaunchHistoryLoadingText =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryLoading,
            "Loading registered launch records...");

    public string SoftwareLaunchHistoryEmptyText =>
        _softwareLaunchHistoryLaunchOrdinal is not null
        || _softwareLaunchHistoryStatus is not null
            ? SoftwareText(
                UiTextKey.SoftwareLaunchHistoryEmptyFiltered,
                "No registered launch record matches the current entry "
                + "and state scope. Clear filters to see other records.")
            : SoftwareText(
                UiTextKey.SoftwareLaunchHistoryEmpty,
                "No launch record is registered for this package.");

    public string SoftwareLaunchHistoryTruncatedText =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryTruncated,
            "Older launch records remain stored, but this host cannot "
            + "page through them.");

    public string SoftwareLaunchHistoryEntryFilterHelp =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryEntryFilterHelp,
            "Select one registered launch entry, then choose View "
            + "selected entry history. The default view contains the "
            + "whole package.");

    public string FilterSoftwareLaunchHistoryByEntryLabel =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryFilterSelectedEntry,
            "View selected entry history");

    public string ShowAllSoftwareLaunchHistoryLabel =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryShowAllEntries,
            "Show whole package");

    public string SoftwareLaunchHistoryStatusLabel =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryStatusLabel,
            "Historical ledger state");

    public string SoftwareLaunchHistoryStatusHelp =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryStatusHelp,
            "Filter by the persisted ledger state. Unknown is not Not "
            + "started, and Running record does not establish current "
            + "liveness. This history condition never inspects processes "
            + "or launches software.");

    public string ApplySoftwareLaunchHistoryStatusLabel =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryApplyStatus,
            "View history for selected state");

    public string ShowAllSoftwareLaunchHistoryStatusesLabel =>
        SoftwareText(
            UiTextKey.SoftwareLaunchHistoryShowAllStatuses,
            "Show all states");

    public string SoftwareLaunchHistoryFilterText =>
        (_softwareLaunchHistoryLaunchOrdinal,
            _softwareLaunchHistoryStatus) switch
        {
            (int ordinal, SoftwareLaunchLedgerState state) =>
                string.Format(
                    CultureInfo.CurrentCulture,
                    SoftwareText(
                        UiTextKey
                            .SoftwareLaunchHistoryEntryAndStatusFilterFormat,
                        "Showing launch entry {0} with historical ledger "
                        + "state “{1}” only."),
                    ordinal + 1,
                    SoftwareLaunchHistoryStateText(state)),
            (int ordinal, null) => string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareLaunchHistoryEntryFilterFormat,
                    "Showing launch entry {0} only."),
                ordinal + 1),
            (null, SoftwareLaunchLedgerState state) => string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey
                        .SoftwareLaunchHistoryWholePackageStatusFilterFormat,
                    "Showing the whole package with historical ledger "
                    + "state “{0}” only."),
                SoftwareLaunchHistoryStateText(state)),
            _ => SoftwareText(
                UiTextKey.SoftwareLaunchHistoryAllEntriesFormat,
                "Showing launch records for the whole package.")
        };

    public string SoftwareImportRecordHeading =>
        SoftwareText(
            UiTextKey.SoftwareImportRecordHeading,
            "Original import record");

    public string SoftwareImportRecordHelp =>
        SoftwareText(
            UiTextKey.SoftwareImportRecordHelp,
            "Read-only facts for this exact registered package. "
            + "This does not launch software, retry an import, or "
            + "clean up the source.");

    public string SoftwareImportRecordActionLabel =>
        SoftwareText(
            UiTextKey.SoftwareImportRecordAction,
            "View import record");

    private Visibility EBookReaderOpenVisibilityFor(string extension) =>
        !IsMetadataOnly
            && MediaKind == MediaKindValue.EBook
            && LifecycleState is null or LibraryLifecycleState.Active
            && AssetId is Guid assetId
            && MatchesCurrentSelection(assetId)
            && Path.GetExtension(ActualFilename).Equals(
                extension,
                StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ComicReaderVisibility =>
        !IsMetadataOnly
            && !IsComicReaderLoading
            && MediaKind == MediaKindValue.Comic
            && ComicReader is not null
            && MatchesCurrentSelection(AssetId)
            && AssetId is Guid assetId
            && ComicReader.HasVerifiedReaderContent(assetId)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ComicReaderLoadingVisibility =>
        !IsMetadataOnly
            && IsComicReaderLoading
            && MediaKind == MediaKindValue.Comic
            && MatchesCurrentSelection(AssetId)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ComicReaderRetryVisibility =>
        !IsMetadataOnly
            && !IsComicReaderLoading
            && MediaKind == MediaKindValue.Comic
            && ComicReader is not null
            && MatchesCurrentSelection(AssetId)
            && AssetId is Guid assetId
            && !ComicReader.HasStickyCleanupFailure
            && !ComicReader.HasVerifiedReaderContent(assetId)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ComicReaderOpenVisibility =>
        !IsMetadataOnly
            && !IsComicReaderLoading
            && MediaKind == MediaKindValue.Comic
            && ComicReader is not null
            && MatchesCurrentSelection(AssetId)
            && AssetId is Guid assetId
            && ComicReader.AssetId == assetId
            && ComicReader.CanRequestIndependentReader
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string ComicReaderOpenLabel =>
        ComicReader?.ReadingActionLabel ?? string.Empty;

    public Visibility ComicReaderSavedPositionVisibility =>
        !IsMetadataOnly
            && !IsComicReaderLoading
            && MediaKind == MediaKindValue.Comic
            && ComicReader is not null
            && MatchesCurrentSelection(AssetId)
            && AssetId is Guid assetId
            && ComicReader.AssetId == assetId
            && ComicReader.HasVerifiedReaderContent(assetId)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string ComicReaderSavedPositionText =>
        ComicReader?.SavedReadingPositionText ?? string.Empty;

    public Visibility EditableMetadataVisibility => !IsMetadataOnly
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility MetadataOnlyVisibility => IsMetadataOnly
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility EditorStatusVisibility =>
        string.IsNullOrWhiteSpace(EditorStatusMessage)
        || !MatchesCurrentSelection(AssetId)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public string StoredSha256DisplayValue =>
        IsStoredSha256Current ? StoredSha256 : string.Empty;

    public Visibility StoredSha256Visibility =>
        IsStoredSha256Current
            ? Visibility.Visible
            : Visibility.Collapsed;

    public void SetEditorStatusMessage(string message) =>
        EditorStatusMessage = message ?? string.Empty;

    public void SetCurrentSelectionAssetId(Guid? assetId)
    {
        if (_selectionPresentationGateActive
            && CurrentSelectionAssetId == assetId)
        {
            return;
        }

        if (AssetId != assetId)
        {
            ClearSoftwareCatalogPresentation();
            ClearLifecycleHistoryPresentation();
            ClearStoredSha256();
        }
        Interlocked.Increment(ref _comicReaderSelectionGeneration);
        _selectionPresentationGateActive = true;
        CurrentSelectionAssetId = assetId;
        EditorStatusMessage = string.Empty;
        OnPropertyChanged(nameof(ComicReaderVisibility));
        OnPropertyChanged(nameof(ComicReaderLoadingVisibility));
        OnPropertyChanged(nameof(ComicReaderRetryVisibility));
        OnPropertyChanged(nameof(ComicReaderOpenVisibility));
        OnPropertyChanged(nameof(ComicReaderSavedPositionVisibility));
        OnPropertyChanged(nameof(EditorStatusVisibility));
        OnPropertyChanged(nameof(StoredSha256DisplayValue));
        OnPropertyChanged(nameof(StoredSha256Visibility));
        OnPropertyChanged(nameof(PdfReaderOpenVisibility));
        OnPropertyChanged(nameof(EpubTextReaderOpenVisibility));
        OnPropertyChanged(nameof(EBookBookmarkSearchVisibility));
        OnPropertyChanged(nameof(LifecycleHistoryVisibility));
    }

    public bool HasActiveComicReaderFor(Guid assetId) =>
        ComicReader?.HasActiveReadingSessionFor(assetId) == true;

    public bool IsCurrentSelectionForAsset(Guid assetId) =>
        CurrentSelectionAssetId == assetId
        && AssetId == assetId
        && MediaKind == MediaKindValue.Comic
        && ComicReader?.AssetId == assetId
        && MatchesCurrentSelection(assetId);

    public long CurrentSelectionGeneration =>
        Volatile.Read(ref _comicReaderSelectionGeneration);

    public void ApplyCompletedReadingProgress(
        ComicEditorTarget target,
        ComicVolumeState readingVolume)
    {
        if (ComicReader is not { } reader
            || MediaKind != MediaKindValue.Comic
            || CurrentSelectionAssetId != target.AssetId
            || AssetId != target.AssetId
            || reader.AssetId != target.AssetId)
        {
            return;
        }

        long generation =
            Volatile.Read(ref _comicReaderSelectionGeneration);
        if (generation != Volatile.Read(
                ref _comicReaderSelectionGeneration))
        {
            return;
        }
        reader.TryApplyCompletedReadingProgress(target, readingVolume);
    }

    public Task LoadAsync(
        LibraryAssetDetailsDto details,
        CancellationToken cancellationToken,
        bool forceMetadataReload = false,
        Func<bool>? isCurrent = null) =>
        TryLoadAsync(
            details,
            cancellationToken,
            forceMetadataReload,
            isCurrent);

    internal async Task<bool> TryLoadAsync(
        LibraryAssetDetailsDto details,
        CancellationToken cancellationToken,
        bool forceMetadataReload = false,
        Func<bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(details);
        bool IsCurrentLoad() =>
            !cancellationToken.IsCancellationRequested
            && (isCurrent?.Invoke() != false);
        if (!IsCurrentLoad())
        {
            return false;
        }
        var owner = new MetadataOwner(MetadataOwnerKind.MediaAsset, details.Card.Id);
        if (forceMetadataReload)
        {
            await Metadata.ReloadAsync(
                owner,
                cancellationToken,
                IsCurrentLoad);
        }
        else
        {
            await Metadata.LoadAsync(
                owner,
                cancellationToken,
                IsCurrentLoad);
        }

        if (!IsCurrentLoad())
        {
            return false;
        }

        if (details.Card.MediaKind == MediaKindValue.Comic)
        {
            if (ComicReader is null)
            {
                PublishDetails(
                    details,
                    previewLease: null,
                    preview: null);
                return true;
            }

            return await TryLoadComicReaderAsync(
                details,
                cancellationToken,
                IsCurrentLoad);
        }

        IPreviewReadLease? resolvedPreviewLease = null;
        PreviewDescriptor? resolvedPreview = null;
        bool resetSucceeded =
            await TryResetComicReaderAsync(cancellationToken);
        if (!resetSucceeded || !IsCurrentLoad())
        {
            return false;
        }

        if (SupportsMediaPreview(details.Card.MediaKind))
        {
            IPreviewReadLease? heldPreview = null;
            PreviewDescriptor preview;
            try
            {
                heldPreview =
                    await _previewResolver.ResolveWithReadUseAsync(
                        owner,
                        cancellationToken);
                preview = heldPreview.Descriptor;
            }
            catch (NotSupportedException exception)
                when (StringComparer.Ordinal.Equals(
                    exception.Message,
                    "preview.held_read_use_not_supported"))
            {
                preview = await _previewResolver.ResolveAsync(
                    owner,
                    cancellationToken);
            }
            if (!IsCurrentLoad())
            {
                if (heldPreview is not null)
                {
                    await heldPreview.DisposeAsync();
                }
                return false;
            }

            if (heldPreview is
                {
                    Descriptor.Exists: false
                })
            {
                await heldPreview.DisposeAsync();
                heldPreview = null;
                if (!IsCurrentLoad())
                {
                    return false;
                }
            }

            resolvedPreviewLease = heldPreview;
            resolvedPreview = preview;
        }

        if (!IsCurrentLoad())
        {
            if (resolvedPreviewLease is not null)
            {
                await resolvedPreviewLease.DisposeAsync();
            }
            return false;
        }

        PublishDetails(
            details,
            resolvedPreviewLease,
            resolvedPreview);
        if (details.Card.MediaKind == MediaKindValue.Software)
        {
            bool catalogLoaded = await TryLoadSoftwareCatalogAsync(
                details.Card.Id,
                details.Card.MetadataVersion,
                details.Card.LifecycleVersion,
                cancellationToken,
                IsCurrentLoad);
            if (!catalogLoaded)
                return false;
        }
        return true;
    }

    internal async Task<bool> TryLoadComicReaderAsync(
        LibraryAssetDetailsDto details,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(details);
        bool IsCallerCurrent() =>
            !cancellationToken.IsCancellationRequested
            && (isCurrent?.Invoke() != false);
        if (!IsCallerCurrent()
            || details.Card.MediaKind != MediaKindValue.Comic
            || ComicReader is null)
        {
            return false;
        }

        long loadGeneration =
            Interlocked.Increment(ref _comicReaderLoadGeneration);
        bool IsCurrentLoad() =>
            IsCallerCurrent()
            && loadGeneration
                == Volatile.Read(ref _comicReaderLoadGeneration);
        IsComicReaderLoading = true;
        EditorStatusMessage = ComicReader.LoadingMessage;
        PublishDetails(
            details,
            previewLease: null,
            preview: null);
        EditorStatusMessage = ComicReader.LoadingMessage;
        try
        {
            bool loaded = await ComicReader.TryLoadAsync(
                details.Card.Id,
                cancellationToken,
                IsCurrentLoad);
            if (!IsCurrentLoad())
            {
                return false;
            }

            EditorStatusMessage = loaded
                && ComicReader.HasActiveReadingSessionFor(
                    details.Card.Id)
                ? string.Empty
                : ComicReader.StatusMessage;
            return loaded;
        }
        finally
        {
            if (loadGeneration
                == Volatile.Read(ref _comicReaderLoadGeneration))
            {
                IsComicReaderLoading = false;
            }
        }
    }

    public Task LoadMetadataOnlyAsync(
        LibraryMetadataOnlyDetailsDto details,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null) =>
        TryLoadMetadataOnlyAsync(
            details,
            cancellationToken,
            isCurrent);

    internal async Task<bool> TryLoadMetadataOnlyAsync(
        LibraryMetadataOnlyDetailsDto details,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(details);
        bool IsCurrentLoad() =>
            !cancellationToken.IsCancellationRequested
            && (isCurrent?.Invoke() != false);
        if (!IsCurrentLoad())
        {
            return false;
        }
        EditorStatusMessage = string.Empty;
        IsComicReaderLoading = false;
        await Metadata.FlushAsync(cancellationToken);
        if (!IsCurrentLoad())
        {
            return false;
        }

        bool resetSucceeded =
            await TryResetComicReaderAsync(cancellationToken);
        if (!resetSucceeded || !IsCurrentLoad())
        {
            return false;
        }

        if (AssetId != details.AssetId
            || MediaKind != details.MediaKind)
        {
            ClearSoftwareCatalogPresentation();
        }
        IsMetadataOnly = true;
        LifecycleState = details.LifecycleState;
        MediaKind = details.MediaKind;
        PreviewReadLease = null;
        Preview = null;
        AssetId = details.AssetId;
        DisplayName = details.DisplayName;
        ActualFilename = details.ActualFilename;
        PublishStoredSha256(details.Size, details.Sha256);
        if (details.MediaKind == MediaKindValue.Software)
        {
            bool catalogLoaded = await TryLoadSoftwareCatalogAsync(
                details.AssetId,
                details.MetadataVersion,
                details.LifecycleVersion,
                cancellationToken,
                IsCurrentLoad);
            if (!catalogLoaded)
                return false;
        }
        return true;
    }

    public Task ResetAsync(
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null) =>
        TryResetAsync(cancellationToken, isCurrent);

    internal async Task<bool> TryResetAsync(
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        bool IsCurrentReset() =>
            !cancellationToken.IsCancellationRequested
            && (isCurrent?.Invoke() != false);
        if (!IsCurrentReset())
        {
            return false;
        }
        IsComicReaderLoading = false;
        await Metadata.FlushAsync(cancellationToken);
        if (!IsCurrentReset())
        {
            return false;
        }

        bool resetSucceeded =
            await TryResetComicReaderAsync(cancellationToken);
        if (!resetSucceeded || !IsCurrentReset())
        {
            return false;
        }

        AssetId = null;
        DisplayName = string.Empty;
        ActualFilename = string.Empty;
        EditorStatusMessage = string.Empty;
        PreviewReadLease = null;
        Preview = null;
        MediaKind = null;
        LifecycleState = null;
        IsMetadataOnly = false;
        TechnicalSummary = string.Empty;
        ClearSoftwareCatalogPresentation();
        ClearLifecycleHistoryPresentation();
        ClearStoredSha256();
        return true;
    }

    internal async Task<LibraryInspectorSelectionClearOutcome>
        TryClearSelectionPresentationWithoutMetadataWriteAsync(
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

        bool IsCurrentClear() =>
            !cancellationToken.IsCancellationRequested
            && (isCurrent?.Invoke() != false)
            && AssetId == expectedAssetId
            && MediaKind == MediaKindValue.Comic
            && CurrentSelectionAssetId is null
            && PreviewReadLease is null;
        if (!IsCurrentClear())
        {
            return LibraryInspectorSelectionClearOutcome.Superseded;
        }

        if (ComicReader is not null)
        {
            if (ComicReader.SessionMode
                != ComicReaderSessionMode.Preview)
            {
                return LibraryInspectorSelectionClearOutcome.Superseded;
            }
            ComicPreviewResetOutcome outcome =
                await ComicReader.TryResetMatchingPreviewAsync(
                    expectedAssetId,
                    cancellationToken,
                    IsCurrentClear);
            if (!IsCurrentClear())
            {
                return LibraryInspectorSelectionClearOutcome.Superseded;
            }
            if (outcome == ComicPreviewResetOutcome.Failed)
            {
                return LibraryInspectorSelectionClearOutcome.Failed;
            }
            if (outcome == ComicPreviewResetOutcome.Superseded)
            {
                return LibraryInspectorSelectionClearOutcome.Superseded;
            }
        }
        if (!IsCurrentClear())
        {
            return LibraryInspectorSelectionClearOutcome.Superseded;
        }

        IsComicReaderLoading = false;
        AssetId = null;
        DisplayName = string.Empty;
        ActualFilename = string.Empty;
        EditorStatusMessage = string.Empty;
        PreviewReadLease = null;
        Preview = null;
        MediaKind = null;
        LifecycleState = null;
        IsMetadataOnly = false;
        TechnicalSummary = string.Empty;
        ClearSoftwareCatalogPresentation();
        ClearLifecycleHistoryPresentation();
        ClearStoredSha256();
        return LibraryInspectorSelectionClearOutcome.Completed;
    }

    public async Task ResetPreviewForLifecycleActionAsync(
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        await Metadata.FlushAsync(cancellationToken);
        if (isCurrent?.Invoke() == false)
            return;

        IPreviewReadLease? previewLease = PreviewReadLease;
        if (previewLease is not null)
            await previewLease.DisposeAsync();

        if (ReferenceEquals(PreviewReadLease, previewLease))
        {
            PreviewReadLease = null;
            Preview = null;
        }
    }

    private async Task<bool> TryResetComicReaderAsync(
        CancellationToken cancellationToken)
    {
        if (_useComicReaderTryReset && ComicReader is not null)
        {
            return await ComicReader.TryResetAsync(cancellationToken);
        }
        if (_resetComicReader is not null)
        {
            await _resetComicReader(cancellationToken);
        }
        return true;
    }

    private void PublishDetails(
        LibraryAssetDetailsDto details,
        IPreviewReadLease? previewLease,
        PreviewDescriptor? preview)
    {
        if (AssetId != details.Card.Id
            || MediaKind != details.Card.MediaKind)
        {
            ClearSoftwareCatalogPresentation();
        }
        PreviewReadLease = previewLease;
        Preview = preview;
        EditorStatusMessage = string.Empty;
        IsMetadataOnly = false;
        LifecycleState = details.Card.LifecycleState;
        MediaKind = details.Card.MediaKind;
        AssetId = details.Card.Id;
        DisplayName = details.Card.DisplayName;
        ActualFilename = details.Card.ActualFilename;
        PublishStoredSha256(details.Size, details.Sha256);
    }

    private async Task<bool> TryLoadSoftwareCatalogAsync(
        Guid assetId,
        long expectedMetadataVersion,
        long? expectedLifecycleVersion,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent)
    {
        long generation = Interlocked.Increment(
            ref _softwareCatalogLoadGeneration);
        bool IsCurrentLoad() =>
            !cancellationToken.IsCancellationRequested
            && generation
                == Volatile.Read(ref _softwareCatalogLoadGeneration)
            && (isCurrent?.Invoke() != false)
            && AssetId == assetId
            && MediaKind == MediaKindValue.Software
            && MatchesCurrentSelection(assetId);
        if (!IsCurrentLoad())
        {
            return false;
        }

        ClearSoftwareImportRecordPresentation();
        _softwareInventory = [];
        _softwareInventoryProjection = [];
        _softwareInventoryVisibleCount = 0;
        _softwareInventoryFileCount = 0;
        _softwareInventoryDirectoryCount = 0;
        _appliedSoftwareInventoryQuery = string.Empty;
        SoftwareInventorySearchQuery = string.Empty;
        IsSoftwareInventorySearchActive = false;
        SoftwareInventoryRows.Clear();
        SoftwareLaunchEntryRows.Clear();
        SelectedSoftwareLaunchEntry = null;
        _softwareLaunchCatalogBinding = null;
        HasSoftwareLaunchEntries = false;
        Interlocked.Increment(ref _softwareLaunchHistoryLoadGeneration);
        ResetSoftwareLaunchHistoryFilters();
        _softwareLaunchHistoryNextCursor = null;
        SoftwareLaunchHistoryRows.Clear();
        HasLoadedSoftwareLaunchHistory = false;
        HasMoreSoftwareLaunchHistory = false;
        IsSoftwareLaunchHistoryLoading = false;
        SoftwareLaunchHistoryStatusMessage = string.Empty;
        HasMoreSoftwareInventory = false;
        HasLoadedSoftwareCatalogSnapshot = false;
        SoftwareCatalogCountsText = string.Empty;
        SoftwareCatalogStatusMessage = SoftwareText(
            UiTextKey.SoftwareCatalogLoading,
            "Reading the registered software inventory...");
        IsSoftwareCatalogLoading = true;
        NotifySoftwareCatalogListsChanged();

        if (_softwareCatalog is null)
        {
            SoftwareCatalogStatusMessage = SoftwareText(
                UiTextKey.SoftwareCatalogUnavailable,
                "Registered software inventory viewing is unavailable "
                + "for this host.");
            IsSoftwareCatalogLoading = false;
            NotifySoftwareCatalogListsChanged();
            return true;
        }

        try
        {
            SoftwareLaunchCatalogSnapshot? snapshot =
                await _softwareCatalog.ReadAsync(
                    assetId,
                    assetId,
                    cancellationToken);
            if (!IsCurrentLoad())
            {
                return false;
            }
            if (snapshot is null
                || snapshot.PackageId != assetId
                || snapshot.MediaAssetId != assetId)
            {
                SoftwareCatalogStatusMessage = SoftwareText(
                    UiTextKey.SoftwareCatalogUnavailable,
                    "Registered software inventory viewing is unavailable "
                    + "for this host.");
                return true;
            }
            if (snapshot.MetadataVersion != expectedMetadataVersion
                || expectedLifecycleVersion is > 0
                    && snapshot.LifecycleVersion
                        != expectedLifecycleVersion.Value)
            {
                SoftwareCatalogStatusMessage = SoftwareText(
                    UiTextKey.SoftwareCatalogSourceChanged,
                    "The software package changed while its inventory "
                    + "was being read. Select it again.");
                return true;
            }

            if (snapshot.IsActive
                && snapshot.ImportOperationId != Guid.Empty)
            {
                _softwareImportRecordOperationId =
                    snapshot.ImportOperationId;
                _softwareImportRecordPackageId = snapshot.PackageId;
                _softwareImportRecordAssetId = snapshot.MediaAssetId;
            }
            _softwareInventory = BuildSoftwareInventoryRows(
                snapshot.Manifest,
                out _softwareInventoryFileCount,
                out _softwareInventoryDirectoryCount);
            RefreshSoftwareInventoryProjection();
            foreach (SoftwareLaunchCatalogEntry entry
                in snapshot.LaunchEntries)
            {
                SoftwareLaunchEntryRows.Add(
                    new SoftwareLaunchEntryRowViewModel(
                        entry.Ordinal,
                        string.Format(
                            CultureInfo.CurrentCulture,
                            SoftwareText(
                                UiTextKey.SoftwareCatalogLaunchEntryFormat,
                                "Launch entry {0} · {1}"),
                            entry.Ordinal + 1,
                            entry.RelativeFile),
                        string.IsNullOrEmpty(
                            entry.RelativeWorkingDirectory)
                            ? SoftwareText(
                                UiTextKey.SoftwareCatalogPackageRoot,
                                "Working directory: package root")
                            : string.Format(
                                CultureInfo.CurrentCulture,
                                SoftwareText(
                                    UiTextKey
                                        .SoftwareCatalogWorkingDirectoryFormat,
                                    "Working directory: {0}"),
                                entry.RelativeWorkingDirectory)));
            }
            HasSoftwareLaunchEntries =
                SoftwareLaunchEntryRows.Count > 0;
            _softwareLaunchCatalogBinding = new(
                assetId,
                snapshot.PackageId,
                snapshot.MediaAssetId,
                snapshot.MetadataVersion,
                snapshot.LifecycleVersion,
                snapshot.IsActive,
                generation);
            HasLoadedSoftwareCatalogSnapshot = true;
            SoftwareCatalogStatusMessage = snapshot.IsActive
                ? string.Empty
                : SoftwareText(
                    UiTextKey.SoftwareCatalogInactive,
                    "The package is no longer active. Entries below come "
                    + "from the registered manifest.");
            NotifySoftwareCatalogListsChanged();
            await LoadSoftwareLaunchHistoryFirstPageAsync(
                assetId,
                cancellationToken,
                IsCurrentLoad);
            if (!IsCurrentLoad())
            {
                return false;
            }
            return true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SoftwareLaunchException error)
        {
            if (!IsCurrentLoad())
            {
                return false;
            }
            SoftwareCatalogStatusMessage = error.Code switch
            {
                SoftwareLaunchErrorCode.BudgetExceeded => SoftwareText(
                    UiTextKey.SoftwareCatalogLimitReached,
                    "The registered software inventory exceeds the "
                    + "display limit."),
                SoftwareLaunchErrorCode.InvalidManifest => SoftwareText(
                    UiTextKey.SoftwareCatalogInvalid,
                    "The registered software inventory is invalid."),
                SoftwareLaunchErrorCode.NotFound
                    or SoftwareLaunchErrorCode.Inactive => SoftwareText(
                        UiTextKey.SoftwareCatalogUnavailable,
                        "Registered software inventory viewing is unavailable "
                        + "for this host."),
                _ => SoftwareText(
                    UiTextKey.SoftwareCatalogFailed,
                    "The registered software inventory could not be read.")
            };
            return true;
        }
        catch (Exception)
        {
            if (!IsCurrentLoad())
            {
                return false;
            }
            SoftwareCatalogStatusMessage = SoftwareText(
                UiTextKey.SoftwareCatalogFailed,
                "The registered software inventory could not be read.");
            return true;
        }
        finally
        {
            if (generation
                == Volatile.Read(ref _softwareCatalogLoadGeneration))
            {
                IsSoftwareCatalogLoading = false;
                NotifySoftwareCatalogListsChanged();
            }
        }
    }

    private async Task LoadSoftwareLaunchHistoryFirstPageAsync(
        Guid assetId,
        CancellationToken cancellationToken,
        Func<bool> isCurrent)
    {
        long generation = Interlocked.Increment(
            ref _softwareLaunchHistoryLoadGeneration);
        int? requestedLaunchOrdinal =
            _softwareLaunchHistoryLaunchOrdinal;
        SoftwareLaunchLedgerState? requestedStatus =
            _softwareLaunchHistoryStatus;
        bool IsCurrentLoad() =>
            generation == Volatile.Read(
                ref _softwareLaunchHistoryLoadGeneration)
            && !cancellationToken.IsCancellationRequested
            && isCurrent()
            && AssetId == assetId
            && MatchesCurrentSelection(assetId)
            && HasLoadedSoftwareCatalogSnapshot
            && requestedLaunchOrdinal
                == _softwareLaunchHistoryLaunchOrdinal
            && requestedStatus == _softwareLaunchHistoryStatus;
        IsSoftwareLaunchHistoryLoading = true;
        SoftwareLaunchHistoryStatusMessage = string.Empty;
        NotifySoftwareCatalogListsChanged();

        if (_softwareLaunchHistory is null)
        {
            _softwareLaunchHistoryNextCursor = null;
            HasMoreSoftwareLaunchHistory = false;
            HasLoadedSoftwareLaunchHistory = true;
            IsSoftwareLaunchHistoryLoading = false;
            SoftwareLaunchHistoryStatusMessage = SoftwareText(
                UiTextKey.SoftwareLaunchHistoryUnavailable,
                "Recent software launch records are unavailable for this "
                + "host.");
            NotifySoftwareCatalogListsChanged();
            return;
        }

        try
        {
            SoftwareLaunchHistoryPage page;
            if (requestedStatus is SoftwareLaunchLedgerState state)
            {
                if (_softwareLaunchHistoryStatusPaged is not
                    { } statusReader)
                {
                    throw new InvalidOperationException(
                        "software_launch_history_status_filter_unavailable");
                }
                page = requestedLaunchOrdinal is int launchOrdinal
                    ? await statusReader.ReadOrdinalStatusPageAsync(
                        assetId,
                        assetId,
                        launchOrdinal,
                        state,
                        maximumRecords: 20,
                        after: null,
                        cancellationToken)
                    : await statusReader.ReadStatusPageAsync(
                        assetId,
                        assetId,
                        state,
                        maximumRecords: 20,
                        after: null,
                        cancellationToken);
                if (!IsValidSoftwareLaunchHistoryPage(
                        page,
                        after: null,
                        requireNextCursor: true,
                        requestedLaunchOrdinal,
                        requestedStatus))
                {
                    throw new InvalidDataException(
                        "software_launch_history_status_page_invalid");
                }
            }
            else if (requestedLaunchOrdinal is int launchOrdinal)
            {
                if (_softwareLaunchHistoryOrdinalPaged is not
                    { } ordinalReader)
                {
                    throw new InvalidOperationException(
                        "software_launch_history_entry_filter_unavailable");
                }
                page = await ordinalReader.ReadOrdinalPageAsync(
                    assetId,
                    assetId,
                    launchOrdinal,
                    maximumRecords: 20,
                    after: null,
                    cancellationToken);
                if (!IsValidSoftwareLaunchHistoryPage(
                        page,
                        after: null,
                        requireNextCursor: true,
                        requestedLaunchOrdinal,
                        requestedStatus))
                {
                    throw new InvalidDataException(
                        "software_launch_history_entry_page_invalid");
                }
            }
            else if (_softwareLaunchHistoryPaged is { } paged)
            {
                page = await paged.ReadPageAsync(
                    assetId,
                    assetId,
                    maximumRecords: 20,
                    after: null,
                    cancellationToken);
                if (!IsValidSoftwareLaunchHistoryPage(
                        page,
                        after: null,
                        requireNextCursor: true,
                        requestedLaunchOrdinal,
                        requestedStatus))
                {
                    throw new InvalidDataException(
                        "software_launch_history_page_invalid");
                }
            }
            else
            {
                SoftwareLaunchHistoryObservation observation =
                    await _softwareLaunchHistory.ReadRecentAsync(
                        assetId,
                        assetId,
                        maximumRecords: 20,
                        cancellationToken);
                page = new SoftwareLaunchHistoryPage(
                    observation.HasMore,
                    observation.Entries,
                    NextCursor: null);
            }
            if (!IsCurrentLoad())
            {
                return;
            }

            SoftwareLaunchHistoryRows.Clear();
            AppendSoftwareLaunchHistoryRows(page.Entries);
            _softwareLaunchHistoryNextCursor = page.NextCursor;
            HasMoreSoftwareLaunchHistory =
                page.HasMore && page.NextCursor is not null;
            HasLoadedSoftwareLaunchHistory = true;
            if (page.HasMore
                && _softwareLaunchHistoryPaged is null)
            {
                HasMoreSoftwareLaunchHistory = true;
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            if (!IsCurrentLoad())
            {
                return;
            }
            HasLoadedSoftwareLaunchHistory = true;
            SoftwareLaunchHistoryStatusMessage = SoftwareText(
                UiTextKey.SoftwareLaunchHistoryFailed,
                "The registered launch records could not be read.");
        }
        finally
        {
            if (generation == Volatile.Read(
                    ref _softwareLaunchHistoryLoadGeneration))
            {
                IsSoftwareLaunchHistoryLoading = false;
                NotifySoftwareCatalogListsChanged();
            }
        }
    }

    private bool CanLoadMoreSoftwareLaunchHistory() =>
        HasLoadedSoftwareLaunchHistory
        && HasMoreSoftwareLaunchHistory
        && !IsSoftwareLaunchHistoryLoading
        && SupportsSoftwareLaunchHistoryCurrentScope()
        && _softwareLaunchHistoryNextCursor is not null
        && SoftwareLaunchHistoryVisibility == Visibility.Visible;

    [RelayCommand(CanExecute = nameof(CanLoadMoreSoftwareLaunchHistory))]
    private async Task LoadMoreSoftwareLaunchHistoryAsync(
        CancellationToken cancellationToken)
    {
        if (_softwareLaunchHistoryNextCursor is not { } after
            || AssetId is not Guid assetId
            || !MatchesCurrentSelection(assetId)
            || !HasLoadedSoftwareCatalogSnapshot)
        {
            return;
        }

        int? requestedLaunchOrdinal =
            _softwareLaunchHistoryLaunchOrdinal;
        SoftwareLaunchLedgerState? requestedStatus =
            _softwareLaunchHistoryStatus;
        long generation = Interlocked.Increment(
            ref _softwareLaunchHistoryLoadGeneration);
        bool IsCurrentLoad() =>
            generation == Volatile.Read(
                ref _softwareLaunchHistoryLoadGeneration)
            && !cancellationToken.IsCancellationRequested
            && AssetId == assetId
            && MatchesCurrentSelection(assetId)
            && HasLoadedSoftwareCatalogSnapshot
            && requestedLaunchOrdinal
                == _softwareLaunchHistoryLaunchOrdinal
            && requestedStatus == _softwareLaunchHistoryStatus
            && SoftwareLaunchHistoryVisibility == Visibility.Visible;
        IsSoftwareLaunchHistoryLoading = true;
        SoftwareLaunchHistoryStatusMessage = string.Empty;
        NotifySoftwareCatalogListsChanged();
        try
        {
            SoftwareLaunchHistoryPage page;
            if (requestedStatus is SoftwareLaunchLedgerState state)
            {
                if (_softwareLaunchHistoryStatusPaged is not
                    { } statusReader)
                {
                    throw new InvalidOperationException(
                        "software_launch_history_status_filter_unavailable");
                }
                page = requestedLaunchOrdinal is int launchOrdinal
                    ? await statusReader.ReadOrdinalStatusPageAsync(
                        assetId,
                        assetId,
                        launchOrdinal,
                        state,
                        maximumRecords: 20,
                        after,
                        cancellationToken)
                    : await statusReader.ReadStatusPageAsync(
                        assetId,
                        assetId,
                        state,
                        maximumRecords: 20,
                        after,
                        cancellationToken);
            }
            else if (requestedLaunchOrdinal is int launchOrdinal)
            {
                if (_softwareLaunchHistoryOrdinalPaged is not
                    { } ordinalReader)
                {
                    throw new InvalidOperationException(
                        "software_launch_history_entry_filter_unavailable");
                }
                page = await ordinalReader.ReadOrdinalPageAsync(
                    assetId,
                    assetId,
                    launchOrdinal,
                    maximumRecords: 20,
                    after,
                    cancellationToken);
            }
            else if (_softwareLaunchHistoryPaged is { } reader)
            {
                page = await reader.ReadPageAsync(
                    assetId,
                    assetId,
                    maximumRecords: 20,
                    after,
                    cancellationToken);
            }
            else
            {
                throw new InvalidOperationException(
                    "software_launch_history_paging_unavailable");
            }
            if (!IsCurrentLoad())
            {
                return;
            }
            if (!IsValidSoftwareLaunchHistoryPage(
                    page,
                    after,
                    requireNextCursor: true,
                    requestedLaunchOrdinal,
                    requestedStatus)
                || page.Entries.Any(entry =>
                    SoftwareLaunchHistoryRows.Any(
                        row => row.LaunchId == entry.LaunchId)))
            {
                throw new InvalidDataException(
                    "software_launch_history_page_invalid");
            }

            AppendSoftwareLaunchHistoryRows(page.Entries);
            _softwareLaunchHistoryNextCursor = page.NextCursor;
            HasMoreSoftwareLaunchHistory = page.HasMore;
            HasLoadedSoftwareLaunchHistory = true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            if (!IsCurrentLoad())
            {
                return;
            }
            SoftwareLaunchHistoryStatusMessage = SoftwareText(
                UiTextKey.SoftwareLaunchHistoryFailed,
                "The registered launch records could not be read.");
        }
        finally
        {
            if (generation == Volatile.Read(
                    ref _softwareLaunchHistoryLoadGeneration))
            {
                IsSoftwareLaunchHistoryLoading = false;
                NotifySoftwareCatalogListsChanged();
            }
        }
    }

    private bool CanRefreshSoftwareLaunchHistory() =>
        HasLoadedSoftwareLaunchHistory
        && _softwareLaunchHistory is not null
        && SoftwareLaunchHistoryVisibility == Visibility.Visible;

    [RelayCommand(CanExecute = nameof(CanRefreshSoftwareLaunchHistory))]
    private async Task RefreshSoftwareLaunchHistoryAsync(
        CancellationToken cancellationToken)
    {
        if (AssetId is not Guid assetId
            || !MatchesCurrentSelection(assetId)
            || !HasLoadedSoftwareCatalogSnapshot)
        {
            return;
        }
        await LoadSoftwareLaunchHistoryFirstPageAsync(
            assetId,
            cancellationToken,
            () => AssetId == assetId
                && MatchesCurrentSelection(assetId)
                && HasLoadedSoftwareCatalogSnapshot
                && SoftwareLaunchHistoryVisibility == Visibility.Visible);
    }

    private bool CanFilterSoftwareLaunchHistoryBySelectedEntry() =>
        _softwareLaunchHistoryOrdinalPaged is not null
        && SelectedSoftwareLaunchEntry is not null
        && HasLoadedSoftwareCatalogSnapshot
        && SoftwareLaunchHistoryVisibility == Visibility.Visible;

    [RelayCommand(
        CanExecute = nameof(
            CanFilterSoftwareLaunchHistoryBySelectedEntry))]
    private async Task FilterSoftwareLaunchHistoryBySelectedEntryAsync(
        CancellationToken cancellationToken)
    {
        if (SelectedSoftwareLaunchEntry is not { } selected
            || AssetId is not Guid assetId
            || !MatchesCurrentSelection(assetId)
            || !HasLoadedSoftwareCatalogSnapshot)
        {
            return;
        }

        SetSoftwareLaunchHistoryEntryFilter(selected.Ordinal);
        await LoadSoftwareLaunchHistoryFirstPageAsync(
            assetId,
            cancellationToken,
            () => AssetId == assetId
                && MatchesCurrentSelection(assetId)
                && HasLoadedSoftwareCatalogSnapshot
                && SoftwareLaunchHistoryVisibility == Visibility.Visible
                && _softwareLaunchHistoryLaunchOrdinal
                    == selected.Ordinal);
    }

    [RelayCommand]
    private async Task ClearSoftwareLaunchHistoryEntryFilterAsync(
        CancellationToken cancellationToken)
    {
        if (AssetId is not Guid assetId
            || !MatchesCurrentSelection(assetId)
            || !HasLoadedSoftwareCatalogSnapshot)
        {
            return;
        }

        SetSoftwareLaunchHistoryEntryFilter(null);
        SelectedSoftwareLaunchEntry = null;
        await LoadSoftwareLaunchHistoryFirstPageAsync(
            assetId,
            cancellationToken,
            () => AssetId == assetId
                && MatchesCurrentSelection(assetId)
                && HasLoadedSoftwareCatalogSnapshot
                && SoftwareLaunchHistoryVisibility == Visibility.Visible
                && _softwareLaunchHistoryLaunchOrdinal is null);
    }

    private bool CanApplySoftwareLaunchHistoryStatusFilter() =>
        _softwareLaunchHistoryStatusPaged is not null
        && SoftwareLaunchHistoryVisibility == Visibility.Visible
        && SelectedSoftwareLaunchHistoryStatus is { } selected
        && (selected.State is not SoftwareLaunchLedgerState state
            || Enum.IsDefined(
                typeof(SoftwareLaunchLedgerState),
                state));

    [RelayCommand(
        CanExecute = nameof(
            CanApplySoftwareLaunchHistoryStatusFilter))]
    private async Task ApplySoftwareLaunchHistoryStatusFilterAsync(
        CancellationToken cancellationToken)
    {
        if (!CanApplySoftwareLaunchHistoryStatusFilter()
            || SelectedSoftwareLaunchHistoryStatus is not { } selected
            || AssetId is not Guid assetId
            || !MatchesCurrentSelection(assetId)
            || !HasLoadedSoftwareCatalogSnapshot)
        {
            return;
        }

        SoftwareLaunchLedgerState? requestedStatus = selected.State;
        SetSoftwareLaunchHistoryStatusFilter(requestedStatus);
        await LoadSoftwareLaunchHistoryFirstPageAsync(
            assetId,
            cancellationToken,
            () => AssetId == assetId
                && MatchesCurrentSelection(assetId)
                && HasLoadedSoftwareCatalogSnapshot
                && SoftwareLaunchHistoryVisibility == Visibility.Visible
                && _softwareLaunchHistoryStatus == requestedStatus);
    }

    private bool CanClearSoftwareLaunchHistoryStatusFilter() =>
        _softwareLaunchHistoryStatusPaged is not null
        && _softwareLaunchHistoryStatus is not null
        && SoftwareLaunchHistoryVisibility == Visibility.Visible;

    [RelayCommand(
        CanExecute = nameof(
            CanClearSoftwareLaunchHistoryStatusFilter))]
    private async Task ClearSoftwareLaunchHistoryStatusFilterAsync(
        CancellationToken cancellationToken)
    {
        if (!CanClearSoftwareLaunchHistoryStatusFilter()
            || AssetId is not Guid assetId
            || !MatchesCurrentSelection(assetId)
            || !HasLoadedSoftwareCatalogSnapshot)
        {
            return;
        }

        SelectedSoftwareLaunchHistoryStatus =
            SoftwareLaunchHistoryStatusOptions[0];
        SetSoftwareLaunchHistoryStatusFilter(null);
        await LoadSoftwareLaunchHistoryFirstPageAsync(
            assetId,
            cancellationToken,
            () => AssetId == assetId
                && MatchesCurrentSelection(assetId)
                && HasLoadedSoftwareCatalogSnapshot
                && SoftwareLaunchHistoryVisibility == Visibility.Visible
                && _softwareLaunchHistoryStatus is null);
    }

    private void ResetSoftwareLaunchHistoryFilters()
    {
        SelectedSoftwareLaunchHistoryStatus =
            SoftwareLaunchHistoryStatusOptions[0];
        SetSoftwareLaunchHistoryEntryFilter(null);
        SetSoftwareLaunchHistoryStatusFilter(null);
    }

    private void SetSoftwareLaunchHistoryEntryFilter(int? launchOrdinal)
    {
        if (_softwareLaunchHistoryLaunchOrdinal == launchOrdinal)
        {
            return;
        }

        _softwareLaunchHistoryLaunchOrdinal = launchOrdinal;
        Interlocked.Increment(ref _softwareLaunchHistoryLoadGeneration);
        _softwareLaunchHistoryNextCursor = null;
        SoftwareLaunchHistoryRows.Clear();
        HasLoadedSoftwareLaunchHistory = false;
        HasMoreSoftwareLaunchHistory = false;
        SoftwareLaunchHistoryStatusMessage = string.Empty;
        OnPropertyChanged(
            nameof(SoftwareLaunchHistoryFilterText));
        OnPropertyChanged(
            nameof(SoftwareLaunchHistoryClearEntryFilterVisibility));
        NotifySoftwareCatalogListsChanged();
        LoadMoreSoftwareLaunchHistoryCommand
            .NotifyCanExecuteChanged();
        FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .NotifyCanExecuteChanged();
    }

    private void SetSoftwareLaunchHistoryStatusFilter(
        SoftwareLaunchLedgerState? state)
    {
        if (_softwareLaunchHistoryStatus == state)
        {
            return;
        }

        _softwareLaunchHistoryStatus = state;
        Interlocked.Increment(ref _softwareLaunchHistoryLoadGeneration);
        _softwareLaunchHistoryNextCursor = null;
        SoftwareLaunchHistoryRows.Clear();
        HasLoadedSoftwareLaunchHistory = false;
        HasMoreSoftwareLaunchHistory = false;
        SoftwareLaunchHistoryStatusMessage = string.Empty;
        OnPropertyChanged(nameof(SoftwareLaunchHistoryFilterText));
        OnPropertyChanged(
            nameof(SoftwareLaunchHistoryClearStatusFilterVisibility));
        NotifySoftwareCatalogListsChanged();
        ApplySoftwareLaunchHistoryStatusFilterCommand
            .NotifyCanExecuteChanged();
        ClearSoftwareLaunchHistoryStatusFilterCommand
            .NotifyCanExecuteChanged();
    }

    private bool SupportsSoftwareLaunchHistoryCurrentScope() =>
        _softwareLaunchHistoryStatus is not null
            ? _softwareLaunchHistoryStatusPaged is not null
                && (_softwareLaunchHistoryLaunchOrdinal is null
                    || _softwareLaunchHistoryOrdinalPaged is not null)
            : _softwareLaunchHistoryLaunchOrdinal is not null
                ? _softwareLaunchHistoryOrdinalPaged is not null
                : _softwareLaunchHistoryPaged is not null;

    private void AppendSoftwareLaunchHistoryRows(
        IReadOnlyList<SoftwareLaunchHistoryEntry> entries)
    {
        var existing = SoftwareLaunchHistoryRows
            .Select(row => row.LaunchId)
            .ToHashSet();
        foreach (SoftwareLaunchHistoryEntry entry in entries)
        {
            if (!existing.Add(entry.LaunchId))
            {
                continue;
            }
            string state = SoftwareLaunchHistoryStateText(entry.State);
            string label = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareLaunchHistoryEntryFormat,
                    "Launch entry {0} · {1}"),
                entry.LaunchOrdinal + 1,
                state);
            string updated = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareLaunchHistoryUpdatedFormat,
                    "Last recorded state time: {0}"),
                entry.UpdatedAtUtc.ToLocalTime().ToString(
                    "g",
                    CultureInfo.CurrentCulture));
            string launchId = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareLaunchHistoryIdFormat,
                    "Launch record ID: {0}"),
                entry.LaunchId.ToString("D"));
            string accessible = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareLaunchHistoryAccessibleFormat,
                    "Persisted launch history. {0}. {1}. {2}"),
                label,
                updated,
                launchId);
            SoftwareLaunchHistoryRows.Add(
                new SoftwareLaunchHistoryRowViewModel(
                    entry.LaunchOrdinal,
                    entry.LaunchId,
                    label,
                    updated,
                    launchId,
                    accessible));
        }
    }

    private static bool IsValidSoftwareLaunchHistoryPage(
        SoftwareLaunchHistoryPage page,
        SoftwareLaunchHistoryCursor? after,
        bool requireNextCursor,
        int? requiredOrdinal = null,
        SoftwareLaunchLedgerState? requiredStatus = null)
    {
        if (page.Entries.Count > 20
            || (page.HasMore && page.NextCursor is null)
            || (!page.HasMore && page.NextCursor is not null)
            || (requireNextCursor
                && page.HasMore
                && page.NextCursor is null))
        {
            return false;
        }
        if (page.HasMore
            && page.NextCursor is not null
            && (page.Entries.Count == 0
                || page.NextCursor.UpdatedAtUtc.UtcTicks
                    != page.Entries[^1].UpdatedAtUtc.UtcTicks
                || page.NextCursor.LaunchId
                    != page.Entries[^1].LaunchId
                || !string.Equals(
                    page.NextCursor.StoredLaunchId
                        ?? page.NextCursor.LaunchId
                            .ToString("D")
                            .ToUpperInvariant(),
                    SoftwareLaunchHistoryStoredId(
                        page.Entries[^1]),
                    StringComparison.Ordinal)))
        {
            return false;
        }
        var ids = new HashSet<Guid>();
        SoftwareLaunchHistoryEntry? previous = null;
        foreach (SoftwareLaunchHistoryEntry entry in page.Entries)
        {
            if (!ids.Add(entry.LaunchId)
                || !Enum.IsDefined(
                    typeof(SoftwareLaunchLedgerState),
                    entry.State)
                || requiredOrdinal is int ordinal
                    && entry.LaunchOrdinal != ordinal
                || requiredStatus is SoftwareLaunchLedgerState state
                    && entry.State != state)
            {
                return false;
            }
            if (previous is { } older
                && !IsStrictlyOlderThan(entry, older))
            {
                return false;
            }
            if (after is not null
                && !IsStrictlyOlderThanCursor(entry, after))
            {
                return false;
            }
            previous = entry;
        }
        return true;
    }

    private static bool IsStrictlyOlderThan(
        SoftwareLaunchHistoryEntry entry,
        SoftwareLaunchHistoryEntry newer)
    {
        long entryTicks = entry.UpdatedAtUtc.UtcTicks;
        long newerTicks = newer.UpdatedAtUtc.UtcTicks;
        return entryTicks < newerTicks
            || (entryTicks == newerTicks
                && string.CompareOrdinal(
                    SoftwareLaunchHistoryStoredId(entry),
                    SoftwareLaunchHistoryStoredId(newer)) < 0);
    }

    private static bool IsStrictlyOlderThanCursor(
        SoftwareLaunchHistoryEntry entry,
        SoftwareLaunchHistoryCursor after)
    {
        long entryTicks = entry.UpdatedAtUtc.UtcTicks;
        long cursorTicks = after.UpdatedAtUtc.UtcTicks;
        return entryTicks < cursorTicks
            || (entryTicks == cursorTicks
                && string.CompareOrdinal(
                    SoftwareLaunchHistoryStoredId(entry),
                    after.StoredLaunchId
                        ?? after.LaunchId
                            .ToString("D")
                            .ToUpperInvariant()) < 0);
    }

    private static string SoftwareLaunchHistoryStoredId(
        SoftwareLaunchHistoryEntry entry) =>
        entry.StoredLaunchId
        ?? entry.LaunchId.ToString("D").ToUpperInvariant();

    private bool CanLoadSoftwareImportRecord() =>
        !IsSoftwareImportRecordLoading
        && HasLoadedSoftwareCatalogSnapshot
        && _softwareImportRecordOperationId is not null
        && SoftwareImportRecordVisibility == Visibility.Visible;

    [RelayCommand(CanExecute = nameof(CanLoadSoftwareImportRecord))]
    private async Task LoadSoftwareImportRecordAsync(
        CancellationToken cancellationToken)
    {
        if (_softwareImportRecordOperationId is not Guid operationId
            || _softwareImportRecordPackageId is not Guid packageId
            || _softwareImportRecordAssetId is not Guid assetId
            || !HasLoadedSoftwareCatalogSnapshot)
        {
            return;
        }

        long catalogGeneration =
            Volatile.Read(ref _softwareCatalogLoadGeneration);
        long generation = Interlocked.Increment(
            ref _softwareImportRecordLoadGeneration);
        bool IsCurrentOwner() =>
            generation == Volatile.Read(
                ref _softwareImportRecordLoadGeneration)
            && catalogGeneration == Volatile.Read(
                ref _softwareCatalogLoadGeneration)
            && AssetId == assetId
            && _softwareImportRecordOperationId == operationId
            && _softwareImportRecordPackageId == packageId
            && _softwareImportRecordAssetId == assetId
            && MatchesCurrentSelection(assetId);
        bool CanPublish() =>
            IsCurrentOwner()
            && !cancellationToken.IsCancellationRequested;

        HasLoadedSoftwareImportRecord = false;
        SoftwareImportRecordOperationText = string.Empty;
        SoftwareImportRecordCommitText = string.Empty;
        SoftwareImportRecordSourceText = string.Empty;
        SoftwareImportRecordSourceCleanupText = string.Empty;
        SoftwareImportRecordCreatedText = string.Empty;
        SoftwareImportRecordCommittedText = string.Empty;
        SoftwareImportRecordAccessibleName = string.Empty;
        SoftwareImportRecordStatusMessage = SoftwareText(
            UiTextKey.SoftwareImportRecordLoading,
            "Reading the original software import record...");
        IsSoftwareImportRecordLoading = true;
        NotifySoftwareCatalogListsChanged();

        if (_softwareImportLookup is null)
        {
            if (!IsCurrentOwner())
            {
                return;
            }
            SoftwareImportRecordStatusMessage = SoftwareText(
                UiTextKey.SoftwareImportRecordUnavailable,
                "The original software import record is unavailable "
                + "for this host.");
            IsSoftwareImportRecordLoading = false;
            NotifySoftwareCatalogListsChanged();
            return;
        }

        try
        {
            RecentSoftwareImportRow? row =
                await _softwareImportLookup.ReadByOperationIdAsync(
                    operationId,
                    cancellationToken);
            if (!IsCurrentOwner())
            {
                return;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (row is null)
            {
                SoftwareImportRecordStatusMessage = SoftwareText(
                    UiTextKey.SoftwareImportRecordNotFound,
                    "No import record exists for this exact operation.");
                return;
            }
            if (!MatchesSoftwareImportSnapshot(
                    row,
                    operationId,
                    packageId,
                    assetId))
            {
                SoftwareImportRecordStatusMessage = SoftwareText(
                    UiTextKey.SoftwareImportRecordIdentityMismatch,
                    "The import record does not match this registered "
                    + "package. No record details are shown.");
                return;
            }

            SoftwareImportRecordOperationText = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareImportRecordOperationFormat,
                    "Import operation ID: {0}"),
                operationId.ToString("D"));
            SoftwareImportRecordCommitText = SoftwareText(
                UiTextKey.ActivitySoftwareImportsStateCommittedConfirmed,
                "Imported and confirmed");
            SoftwareImportRecordSourceText = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareImportRecordSourceFormat,
                    "Source type: {0}"),
                SoftwareImportSourceText(row.SourceKind));
            SoftwareImportRecordSourceCleanupText =
                SoftwareImportSourceCleanupText(row);
            SoftwareImportRecordCreatedText = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.ActivitySoftwareImportsCreatedFormat,
                    "Started: {0}"),
                row.CreatedAtUtc is DateTimeOffset createdAt
                    ? createdAt.ToUniversalTime().ToString(
                        "u",
                        CultureInfo.InvariantCulture)
                    : SoftwareText(
                        UiTextKey.ActivitySoftwareImportsTimeUnknown,
                        "Time unknown"));
            SoftwareImportRecordCommittedText = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.ActivitySoftwareImportsCommittedFormat,
                    "Committed: {0}"),
                row.CommittedAtUtc is DateTimeOffset committedAt
                    ? committedAt.ToUniversalTime().ToString(
                        "u",
                        CultureInfo.InvariantCulture)
                    : SoftwareText(
                        UiTextKey.ActivitySoftwareImportsTimeUnknown,
                        "Time unknown"));
            SoftwareImportRecordAccessibleName = string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareImportRecordAccessibleFormat,
                    "Original import record. {0}. {1}. {2}. {3}. {4}. {5}"),
                SoftwareImportRecordOperationText,
                SoftwareImportRecordCommitText,
                SoftwareImportRecordSourceText,
                SoftwareImportRecordSourceCleanupText,
                SoftwareImportRecordCreatedText,
                SoftwareImportRecordCommittedText);
            SoftwareImportRecordStatusMessage = string.Empty;
            HasLoadedSoftwareImportRecord = true;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (IsCurrentOwner())
            {
                SoftwareImportRecordStatusMessage = SoftwareText(
                    UiTextKey.SoftwareImportRecordCancelled,
                    "Reading the import record was cancelled. "
                    + "You can try again.");
            }
        }
        catch
        {
            if (!CanPublish())
            {
                return;
            }
            SoftwareImportRecordStatusMessage = SoftwareText(
                UiTextKey.SoftwareImportRecordFailed,
                "The original software import record could not be read.");
        }
        finally
        {
            if (IsCurrentOwner())
            {
                IsSoftwareImportRecordLoading = false;
                NotifySoftwareCatalogListsChanged();
            }
        }
    }

    private static bool MatchesSoftwareImportSnapshot(
        RecentSoftwareImportRow row,
        Guid operationId,
        Guid packageId,
        Guid assetId) =>
        row.ImportOperationId == operationId
        && row.PackageId == packageId
        && row.NavigableLibraryAssetId == assetId
        && row.State == SoftwareImportState.Committed
        && row.CommitKnowledge
            == SoftwareImportCommitKnowledge.Confirmed
        && row.ResultState
            == RecentSoftwareImportResultState.CommittedConfirmed
        && row.IssueCodes.Count == 0;

    private string SoftwareImportSourceText(
        SoftwarePackageSourceKind? sourceKind) =>
        sourceKind switch
        {
            SoftwarePackageSourceKind.Directory => SoftwareText(
                UiTextKey.SoftwareImportRecordSourceDirectory,
                "Directory"),
            SoftwarePackageSourceKind.ZipArchive => SoftwareText(
                UiTextKey.SoftwareImportRecordSourceZip,
                "ZIP archive"),
            _ => SoftwareText(
                UiTextKey.SoftwareImportRecordSourceUnknown,
                "Unknown")
        };

    private string SoftwareImportSourceCleanupText(
        RecentSoftwareImportRow row) =>
        row.SourceCleanupState switch
        {
            SoftwareSourceCleanupState.Kept
                when row.SourceKind
                    == SoftwarePackageSourceKind.ZipArchive =>
                SoftwareText(
                    UiTextKey.ActivitySoftwareImportsCleanupZipNotApplicable,
                    "Source handling: cleanup is not applicable to a ZIP "
                    + "package. No cleanup decision was recorded."),
            SoftwareSourceCleanupState.Kept => SoftwareText(
                UiTextKey.ActivitySoftwareImportsCleanupKept,
                "Source handling: no cleanup decision is recorded; the "
                + "source remains kept by default."),
            SoftwareSourceCleanupState.Declined => SoftwareText(
                UiTextKey.ActivitySoftwareImportsCleanupDeclined,
                "Source handling: a persisted decision records that the "
                + "source is kept."),
            SoftwareSourceCleanupState.Completed => SoftwareText(
                UiTextKey.ActivitySoftwareImportsCleanupCompleted,
                "Source handling: cleanup completed."),
            SoftwareSourceCleanupState.Failed => SoftwareText(
                UiTextKey.ActivitySoftwareImportsCleanupFailed,
                "Source handling: cleanup failed."),
            _ => SoftwareText(
                UiTextKey.ActivitySoftwareImportsCleanupUnknown,
                "Source handling: unknown.")
        };

    private IReadOnlyList<SoftwareInventoryRowViewModel>
        BuildSoftwareInventoryRows(
            IReadOnlyList<SoftwareLaunchManifestEntry> manifest,
            out int fileCount,
            out int directoryCount)
    {
        int files = 0;
        int directories = 0;
        var root = new InventoryTreeBuilder(
            string.Empty,
            string.Empty);
        var entryByPath =
            new Dictionary<string, SoftwareLaunchManifestEntry>(
                StringComparer.Ordinal);
        foreach (SoftwareLaunchManifestEntry entry in manifest)
        {
            entryByPath.Add(entry.RelativePath, entry);
            string[] parts = entry.RelativePath.Split('/');
            InventoryTreeBuilder current = root;
            string relative = string.Empty;
            for (int index = 0; index < parts.Length; index++)
            {
                relative = relative.Length == 0
                    ? parts[index]
                    : relative + "/" + parts[index];
                bool last = index == parts.Length - 1;
                bool directory = !last
                    || entry.Kind == SoftwareEntryKind.Directory;
                current = current.GetOrAdd(
                    parts[index],
                    relative,
                    directory);
            }
        }

        var rows = new List<SoftwareInventoryRowViewModel>(
            manifest.Count);
        AddRows(root.BuildChildren(0), depth: 0);
        fileCount = files;
        directoryCount = directories;
        return rows;

        void AddRows(
            IReadOnlyList<SoftwareImportTreeNodeViewModel> nodes,
            int depth)
        {
            foreach (SoftwareImportTreeNodeViewModel node in nodes)
            {
                entryByPath.TryGetValue(
                    node.RelativePath,
                    out SoftwareLaunchManifestEntry? entry);
                rows.Add(new SoftwareInventoryRowViewModel(
                    node.RelativePath,
                    node.DisplayName,
                    node.IsDirectory
                        ? SoftwareText(
                            UiTextKey.SoftwareCatalogDirectory,
                            "Directory")
                        : string.Format(
                            CultureInfo.CurrentCulture,
                            SoftwareText(
                                UiTextKey.SoftwareCatalogFileFormat,
                                "File · {0}"),
                            FormatSize(entry?.Length ?? 0)),
                    node.IsDirectory,
                    new Thickness(checked(depth * 16d), 0, 0, 0),
                    string.Format(
                        CultureInfo.CurrentCulture,
                        SoftwareText(
                            UiTextKey
                                .SoftwareCatalogEntryAccessibleNameFormat,
                            "Registered software inventory entry {0}"),
                        node.RelativePath)));
                if (node.IsDirectory)
                {
                    directories++;
                }
                else
                {
                    files++;
                }
                AddRows(node.Children, checked(depth + 1));
            }
        }
    }

    private void AppendSoftwareInventoryPage()
    {
        const int pageSize = 200;
        int remaining = _softwareInventoryProjection.Count
            - _softwareInventoryVisibleCount;
        int count = Math.Min(pageSize, Math.Max(0, remaining));
        for (int index = 0; index < count; index++)
        {
            SoftwareInventoryRows.Add(
                _softwareInventoryProjection[
                    _softwareInventoryVisibleCount + index]);
        }
        _softwareInventoryVisibleCount += count;
        HasMoreSoftwareInventory =
            _softwareInventoryVisibleCount
                < _softwareInventoryProjection.Count;
        SoftwareCatalogCountsText = IsSoftwareInventorySearchActive
            ? string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareCatalogSearchCountsFormat,
                    "Matches {0} of {1} · Files {2} · Directories {3} "
                    + "· Showing {4}/{5}"),
                _softwareInventoryProjection.Count,
                _softwareInventory.Count,
                _softwareInventoryFileCount,
                _softwareInventoryDirectoryCount,
                _softwareInventoryVisibleCount,
                _softwareInventoryProjection.Count)
            : string.Format(
                CultureInfo.CurrentCulture,
                SoftwareText(
                    UiTextKey.SoftwareCatalogCountsFormat,
                    "Files {0} · Directories {1} · Showing {2}/{3}"),
                _softwareInventoryFileCount,
                _softwareInventoryDirectoryCount,
                _softwareInventoryVisibleCount,
                _softwareInventory.Count);
        NotifySoftwareCatalogListsChanged();
    }

    private bool CanSearchSoftwareInventory() =>
        HasLoadedSoftwareCatalogSnapshot
        && !string.IsNullOrWhiteSpace(SoftwareInventorySearchQuery);

    [RelayCommand(CanExecute = nameof(CanSearchSoftwareInventory))]
    private void SearchSoftwareInventory()
    {
        if (!HasLoadedSoftwareCatalogSnapshot)
        {
            return;
        }
        _appliedSoftwareInventoryQuery =
            SoftwareInventorySearchQuery.Trim();
        IsSoftwareInventorySearchActive =
            _appliedSoftwareInventoryQuery.Length > 0;
        RefreshSoftwareInventoryProjection();
    }

    [RelayCommand]
    private void ClearSoftwareInventorySearch()
    {
        SoftwareInventorySearchQuery = string.Empty;
        _appliedSoftwareInventoryQuery = string.Empty;
        IsSoftwareInventorySearchActive = false;
        RefreshSoftwareInventoryProjection();
    }

    private void RefreshSoftwareInventoryProjection()
    {
        _softwareInventoryProjection =
            _appliedSoftwareInventoryQuery.Length == 0
                ? _softwareInventory
                : Array.AsReadOnly(
                    _softwareInventory
                        .Where(row => row.RelativePath.Contains(
                            _appliedSoftwareInventoryQuery,
                            StringComparison.OrdinalIgnoreCase))
                        .ToArray());
        _softwareInventoryVisibleCount = 0;
        SoftwareInventoryRows.Clear();
        AppendSoftwareInventoryPage();
    }

    [RelayCommand]
    private async Task ToggleLifecycleHistoryAsync()
    {
        if (IsLifecycleHistoryExpanded)
        {
            IsLifecycleHistoryExpanded = false;
            return;
        }

        IsLifecycleHistoryExpanded = true;
        await LoadLifecycleHistoryAsync();
    }

    private async Task LoadLifecycleHistoryAsync()
    {
        Guid? assetId = AssetId;
        long selectionGeneration = CurrentSelectionGeneration;
        long loadGeneration = Interlocked.Increment(
            ref _lifecycleHistoryLoadGeneration);
        bool IsCurrent()
        {
            return loadGeneration
                    == Volatile.Read(ref _lifecycleHistoryLoadGeneration)
                && assetId is Guid expectedAssetId
                && AssetId == expectedAssetId
                && CurrentSelectionGeneration == selectionGeneration
                && MatchesCurrentSelection(expectedAssetId)
                && IsLifecycleHistoryExpanded;
        }

        if (assetId is not Guid currentAssetId)
        {
            return;
        }
        if (!IsCurrent())
        {
            return;
        }

        LifecycleHistoryRows.Clear();
        _lifecycleHistoryNextCursor = null;
        _lifecycleHistoryInvalidReceiptCount = 0;
        HasMoreLifecycleHistory = false;
        OnPropertyChanged(nameof(LifecycleHistoryEmptyVisibility));
        HasLoadedLifecycleHistory = false;
        LifecycleHistoryStatusMessage = string.Empty;
        IsLifecycleHistoryLoading = true;
        if (_lifecycleHistory is null)
        {
            HasLoadedLifecycleHistory = true;
            IsLifecycleHistoryLoading = false;
            LifecycleHistoryStatusMessage = UiText(
                UiTextKey.LibraryLifecycleHistoryUnavailable,
                "Lifecycle history is unavailable for this host.");
            return;
        }

        LifecycleHistoryStatusMessage = UiText(
            UiTextKey.LibraryLifecycleHistoryLoading,
            "Reading committed lifecycle operations...");
        try
        {
            LibraryLifecycleHistoryPage page =
                await _lifecycleHistory.GetHistoryAsync(
                    currentAssetId,
                    limit: 20,
                    CancellationToken.None);
            if (!IsCurrent())
            {
                return;
            }

            AppendLifecycleHistoryRows(page.Entries);
            _lifecycleHistoryNextCursor = page.NextCursor;
            _lifecycleHistoryInvalidReceiptCount =
                page.InvalidReceiptCount;
            HasMoreLifecycleHistory =
                page.HasMore && page.NextCursor is not null;
            HasLoadedLifecycleHistory = true;
            UpdateLifecycleHistoryStatus();
            OnPropertyChanged(nameof(LifecycleHistoryEmptyVisibility));
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent())
            {
                LifecycleHistoryStatusMessage = string.Empty;
            }
        }
        catch
        {
            if (IsCurrent())
            {
                HasLoadedLifecycleHistory = true;
                LifecycleHistoryStatusMessage = UiText(
                    UiTextKey.LibraryLifecycleHistoryFailed,
                    "Committed lifecycle operations could not be read.");
            }
        }
        finally
        {
            if (loadGeneration
                == Volatile.Read(ref _lifecycleHistoryLoadGeneration))
            {
                IsLifecycleHistoryLoading = false;
            }
        }
    }

    private bool CanLoadMoreLifecycleHistory() =>
        !IsLifecycleHistoryLoading
        && IsLifecycleHistoryExpanded
        && HasLoadedLifecycleHistory
        && HasMoreLifecycleHistory
        && _lifecycleHistoryNextCursor is not null
        && _lifecycleHistory is not null
        && AssetId is Guid assetId
        && MatchesCurrentSelection(assetId);

    [RelayCommand(CanExecute = nameof(CanLoadMoreLifecycleHistory))]
    private async Task LoadMoreLifecycleHistoryAsync(
        CancellationToken cancellationToken)
    {
        LibraryLifecycleHistoryCursor? cursor =
            _lifecycleHistoryNextCursor;
        if (_lifecycleHistory is not { } lifecycleHistory
            || AssetId is not Guid assetId
            || cursor is null)
        {
            return;
        }
        LibraryLifecycleHistoryCursor after = cursor;

        long selectionGeneration = CurrentSelectionGeneration;
        long loadGeneration = Interlocked.Increment(
            ref _lifecycleHistoryLoadGeneration);
        bool IsCurrent() =>
            loadGeneration
                == Volatile.Read(ref _lifecycleHistoryLoadGeneration)
            && AssetId == assetId
            && CurrentSelectionGeneration == selectionGeneration
            && MatchesCurrentSelection(assetId)
            && IsLifecycleHistoryExpanded;
        if (!IsCurrent())
        {
            return;
        }

        IsLifecycleHistoryLoading = true;
        LifecycleHistoryStatusMessage = UiText(
            UiTextKey.LibraryLifecycleHistoryLoading,
            "Reading committed lifecycle operations...");
        try
        {
            LibraryLifecycleHistoryPage page =
                await lifecycleHistory.GetHistoryAsync(
                    assetId,
                    limit: 20,
                    after,
                    cancellationToken);
            if (!IsCurrent())
            {
                return;
            }

            AppendLifecycleHistoryRows(page.Entries);
            _lifecycleHistoryNextCursor = page.NextCursor;
            _lifecycleHistoryInvalidReceiptCount = checked(
                _lifecycleHistoryInvalidReceiptCount
                + page.InvalidReceiptCount);
            HasMoreLifecycleHistory =
                page.HasMore && page.NextCursor is not null;
            HasLoadedLifecycleHistory = true;
            UpdateLifecycleHistoryStatus();
            OnPropertyChanged(nameof(LifecycleHistoryEmptyVisibility));
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (IsCurrent())
            {
                LifecycleHistoryStatusMessage = string.Empty;
            }
        }
        catch
        {
            if (IsCurrent())
            {
                LifecycleHistoryStatusMessage = UiText(
                    UiTextKey.LibraryLifecycleHistoryLoadMoreFailed,
                    "Older committed lifecycle operations could not be read.");
            }
        }
        finally
        {
            if (loadGeneration
                == Volatile.Read(ref _lifecycleHistoryLoadGeneration))
            {
                IsLifecycleHistoryLoading = false;
            }
        }
    }

    private void AppendLifecycleHistoryRows(
        IReadOnlyList<LibraryLifecycleHistoryEntry> entries)
    {
        HashSet<Guid> existing = LifecycleHistoryRows
            .Select(row => row.OperationId)
            .ToHashSet();
        foreach (LibraryLifecycleHistoryEntry entry in entries)
        {
            if (existing.Add(entry.OperationId))
            {
                LifecycleHistoryRows.Add(
                    CreateLifecycleHistoryRow(entry));
            }
        }
    }

    private void UpdateLifecycleHistoryStatus()
    {
        var statuses = new List<string>(2);
        if (_lifecycleHistoryInvalidReceiptCount > 0)
        {
            statuses.Add(string.Format(
                CultureInfo.CurrentCulture,
                UiText(
                    UiTextKey.LibraryLifecycleHistoryInvalidFormat,
                    "{0} historical operation receipt(s) could not be "
                    + "decoded."),
                _lifecycleHistoryInvalidReceiptCount));
        }
        if (HasMoreLifecycleHistory)
        {
            statuses.Add(UiText(
                UiTextKey.LibraryLifecycleHistoryHasMore,
                "Older committed lifecycle operations are available."));
        }
        LifecycleHistoryStatusMessage =
            string.Join(Environment.NewLine, statuses);
    }

    private LibraryLifecycleHistoryRowViewModel
        CreateLifecycleHistoryRow(
            LibraryLifecycleHistoryEntry entry)
    {
        string action = entry.Action switch
        {
            LibraryLifecycleAction.Archive => UiText(
                UiTextKey.LibraryArchiveDialogPrimary,
                "Archive"),
            LibraryLifecycleAction.Remove => UiText(
                UiTextKey.LibraryRemoveDialogPrimary,
                "Remove"),
            LibraryLifecycleAction.Restore => UiText(
                UiTextKey.LibraryRestoreDialogPrimary,
                "Restore"),
            _ => entry.Action.ToString()
        };
        string from = LifecycleStateText(entry.FromState);
        string to = LifecycleStateText(entry.TargetState);
        string recordedAt = entry.RecordedAtUtc
            .ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.CurrentCulture);
        string transition = string.Format(
            CultureInfo.CurrentCulture,
            UiText(
                UiTextKey.LibraryLifecycleHistoryTransitionFormat,
                "{0} · {1} → {2} · lifecycle version {3} · {4}"),
            action,
            from,
            to,
            entry.LifecycleVersion,
            recordedAt);
        string operationId = string.Format(
            CultureInfo.CurrentCulture,
            UiText(
                UiTextKey.LibraryLifecycleHistoryOperationIdFormat,
                "Operation ID: {0}"),
            entry.OperationId.ToString("D"));
        return new(
            entry.OperationId,
            transition,
            operationId,
            string.Format(
                CultureInfo.CurrentCulture,
                UiText(
                    UiTextKey.LibraryLifecycleHistoryAccessibleFormat,
                    "Committed library lifecycle operation. {0}. {1}"),
                transition,
                operationId));
    }

    private string LifecycleStateText(LibraryLifecycleState state) =>
        state switch
        {
            LibraryLifecycleState.Active => UiText(
                UiTextKey.LibraryLifecycleActive,
                "Active"),
            LibraryLifecycleState.Archived => UiText(
                UiTextKey.LibraryLifecycleArchived,
                "Archived"),
            LibraryLifecycleState.Removed => UiText(
                UiTextKey.LibraryLifecycleRemoved,
                "Removed"),
            _ => state.ToString()
        };

    private IReadOnlyList<SoftwareLaunchHistoryStatusFilterOption>
        BuildSoftwareLaunchHistoryStatusOptions() =>
    [
        new(
            State: null,
            SoftwareText(
                UiTextKey.SoftwareLaunchHistoryStatusAll,
                "All states")),
        .. Enum.GetValues<SoftwareLaunchLedgerState>()
            .Select(state => new SoftwareLaunchHistoryStatusFilterOption(
                state,
                SoftwareLaunchHistoryStateText(state)))
    ];

    private string SoftwareLaunchHistoryStateText(
        SoftwareLaunchLedgerState state) =>
        state switch
        {
            SoftwareLaunchLedgerState.Starting => SoftwareText(
                UiTextKey.SoftwareLaunchHistoryStateStarting,
                "Starting record"),
            SoftwareLaunchLedgerState.CreatedSuspended => SoftwareText(
                UiTextKey.SoftwareLaunchHistoryStateCreatedSuspended,
                "Created suspended"),
            SoftwareLaunchLedgerState.Running => SoftwareText(
                UiTextKey.SoftwareLaunchHistoryStateRunning,
                "Running record"),
            SoftwareLaunchLedgerState.Unknown => SoftwareText(
                UiTextKey.SoftwareLaunchHistoryStateUnknown,
                "Unknown"),
            SoftwareLaunchLedgerState.Exited => SoftwareText(
                UiTextKey.SoftwareLaunchHistoryStateExited,
                "Exited"),
            SoftwareLaunchLedgerState.NotStarted => SoftwareText(
                UiTextKey.SoftwareLaunchHistoryStateNotStarted,
                "Not started"),
            _ => SoftwareText(
                UiTextKey.SoftwareLaunchHistoryStateUnknown,
                "Unknown")
        };

    [RelayCommand(CanExecute = nameof(HasMoreSoftwareInventory))]
    private void LoadMoreSoftwareInventory() =>
        AppendSoftwareInventoryPage();

    internal bool CanReviewSelectedSoftwareLaunchEntry() =>
        CaptureSoftwareLaunchReviewSelection() is not null;

    internal SoftwareLaunchReviewSelection?
        CaptureSoftwareLaunchReviewSelection()
    {
        if (!HasLoadedSoftwareCatalogSnapshot
            || IsSoftwareCatalogLoading
            || _softwareLaunchCatalogBinding is not { } binding
            || !binding.IsActive
            || AssetId is not Guid assetId
            || MediaKind != MediaKindValue.Software
            || !MatchesCurrentSelection(assetId)
            || binding.AssetId != assetId
            || binding.PackageId != assetId
            || binding.MediaAssetId != assetId
            || SelectedSoftwareLaunchEntry is not { } row
            || !SoftwareLaunchEntryRows.Any(
                item => ReferenceEquals(item, row))
            || row.Ordinal < 0
            || SoftwareLaunchEntryRows.Count(
                item => item.Ordinal == row.Ordinal) != 1)
        {
            return null;
        }
        return new(
            binding.AssetId,
            binding.PackageId,
            binding.MediaAssetId,
            binding.MetadataVersion,
            binding.LifecycleVersion,
            binding.Generation,
            row,
            row.Ordinal);
    }

    internal bool IsSoftwareLaunchReviewSelectionCurrent(
        SoftwareLaunchReviewSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        SoftwareLaunchCatalogBinding? binding =
            _softwareLaunchCatalogBinding;
        return HasLoadedSoftwareCatalogSnapshot
            && !IsSoftwareCatalogLoading
            && binding is { IsActive: true }
            && binding.Generation == selection.CatalogGeneration
            && binding.AssetId == selection.AssetId
            && binding.PackageId == selection.PackageId
            && binding.MediaAssetId == selection.MediaAssetId
            && binding.MetadataVersion == selection.MetadataVersion
            && binding.LifecycleVersion == selection.LifecycleVersion
            && AssetId == selection.AssetId
            && MediaKind == MediaKindValue.Software
            && MatchesCurrentSelection(selection.AssetId)
            && SelectedSoftwareLaunchEntry is { } row
            && ReferenceEquals(row, selection.Row)
            && row.Ordinal == selection.Ordinal
            && SoftwareLaunchEntryRows.Count(
                item => ReferenceEquals(item, selection.Row)) == 1
            && SoftwareLaunchEntryRows.Count(
                item => item.Ordinal == selection.Ordinal) == 1;
    }

    internal bool ClearSelectedSoftwareLaunchEntryIfCurrent(
        SoftwareLaunchReviewSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (SelectedSoftwareLaunchEntry is not { } row
            || !ReferenceEquals(row, selection.Row))
        {
            return false;
        }
        SelectedSoftwareLaunchEntry = null;
        return true;
    }

    internal void ClearSelectedSoftwareLaunchEntry() =>
        SelectedSoftwareLaunchEntry = null;

    private void ClearSoftwareCatalogPresentation()
    {
        Interlocked.Increment(ref _softwareCatalogLoadGeneration);
        _softwareLaunchCatalogBinding = null;
        ClearSoftwareImportRecordPresentation();
        _softwareInventory = [];
        _softwareInventoryProjection = [];
        _softwareInventoryVisibleCount = 0;
        _softwareInventoryFileCount = 0;
        _softwareInventoryDirectoryCount = 0;
        _appliedSoftwareInventoryQuery = string.Empty;
        SoftwareInventorySearchQuery = string.Empty;
        IsSoftwareInventorySearchActive = false;
        SoftwareInventoryRows.Clear();
        SoftwareLaunchEntryRows.Clear();
        SelectedSoftwareLaunchEntry = null;
        HasSoftwareLaunchEntries = false;
        Interlocked.Increment(ref _softwareLaunchHistoryLoadGeneration);
        ResetSoftwareLaunchHistoryFilters();
        _softwareLaunchHistoryNextCursor = null;
        SoftwareLaunchHistoryRows.Clear();
        HasLoadedSoftwareLaunchHistory = false;
        HasMoreSoftwareLaunchHistory = false;
        IsSoftwareLaunchHistoryLoading = false;
        SoftwareLaunchHistoryStatusMessage = string.Empty;
        HasMoreSoftwareInventory = false;
        HasLoadedSoftwareCatalogSnapshot = false;
        IsSoftwareCatalogLoading = false;
        SoftwareCatalogCountsText = string.Empty;
        SoftwareCatalogStatusMessage = string.Empty;
        NotifySoftwareCatalogListsChanged();
    }

    private void ClearSoftwareImportRecordPresentation()
    {
        Interlocked.Increment(
            ref _softwareImportRecordLoadGeneration);
        _softwareImportRecordOperationId = null;
        _softwareImportRecordPackageId = null;
        _softwareImportRecordAssetId = null;
        IsSoftwareImportRecordLoading = false;
        HasLoadedSoftwareImportRecord = false;
        SoftwareImportRecordStatusMessage = string.Empty;
        SoftwareImportRecordOperationText = string.Empty;
        SoftwareImportRecordCommitText = string.Empty;
        SoftwareImportRecordSourceText = string.Empty;
        SoftwareImportRecordSourceCleanupText = string.Empty;
        SoftwareImportRecordCreatedText = string.Empty;
        SoftwareImportRecordCommittedText = string.Empty;
        SoftwareImportRecordAccessibleName = string.Empty;
        LoadSoftwareImportRecordCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SoftwareImportRecordVisibility));
        OnPropertyChanged(nameof(SoftwareImportRecordDetailsVisibility));
        OnPropertyChanged(nameof(SoftwareImportRecordLoadingVisibility));
        OnPropertyChanged(nameof(SoftwareImportRecordStatusVisibility));
    }

    private void ClearLifecycleHistoryPresentation()
    {
        Interlocked.Increment(ref _lifecycleHistoryLoadGeneration);
        LifecycleHistoryRows.Clear();
        IsLifecycleHistoryExpanded = false;
        IsLifecycleHistoryLoading = false;
        HasLoadedLifecycleHistory = false;
        HasMoreLifecycleHistory = false;
        _lifecycleHistoryNextCursor = null;
        _lifecycleHistoryInvalidReceiptCount = 0;
        LifecycleHistoryStatusMessage = string.Empty;
        OnPropertyChanged(nameof(LifecycleHistoryEmptyVisibility));
    }

    partial void OnSelectedSoftwareLaunchEntryChanged(
        SoftwareLaunchEntryRowViewModel? value)
    {
        _ = value;
        FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .NotifyCanExecuteChanged();
    }

    partial void OnSelectedSoftwareLaunchHistoryStatusChanged(
        SoftwareLaunchHistoryStatusFilterOption? value)
    {
        _ = value;
        ApplySoftwareLaunchHistoryStatusFilterCommand
            .NotifyCanExecuteChanged();
    }

    private void NotifySoftwareCatalogListsChanged()
    {
        OnPropertyChanged(nameof(SoftwareCatalogEmptyVisibility));
        OnPropertyChanged(nameof(SoftwareLoadMoreVisibility));
        OnPropertyChanged(nameof(SoftwareCatalogStatusVisibility));
        OnPropertyChanged(nameof(SoftwareLaunchEmptyVisibility));
        OnPropertyChanged(nameof(SoftwareLaunchReviewVisibility));
        OnPropertyChanged(nameof(SoftwareLaunchHistoryVisibility));
        OnPropertyChanged(nameof(SoftwareLaunchHistoryEmptyVisibility));
        OnPropertyChanged(nameof(SoftwareLaunchHistoryEmptyText));
        OnPropertyChanged(nameof(SoftwareLaunchHistoryStatusVisibility));
        OnPropertyChanged(nameof(SoftwareLaunchHistoryLoadMoreVisibility));
        OnPropertyChanged(nameof(SoftwareLaunchHistoryLoadingVisibility));
        OnPropertyChanged(nameof(SoftwareLaunchHistoryTruncatedVisibility));
        OnPropertyChanged(
            nameof(SoftwareLaunchHistoryEntryFilterVisibility));
        OnPropertyChanged(
            nameof(SoftwareLaunchHistoryClearEntryFilterVisibility));
        OnPropertyChanged(
            nameof(SoftwareLaunchHistoryStatusFilterVisibility));
        OnPropertyChanged(
            nameof(SoftwareLaunchHistoryClearStatusFilterVisibility));
        OnPropertyChanged(
            nameof(CanFilterSoftwareLaunchHistoryByEntry));
        OnPropertyChanged(
            nameof(CanFilterSoftwareLaunchHistoryByStatus));
        OnPropertyChanged(nameof(SoftwareLaunchHistoryFilterText));
        OnPropertyChanged(nameof(SoftwareImportRecordVisibility));
        OnPropertyChanged(nameof(SoftwareImportRecordDetailsVisibility));
        OnPropertyChanged(nameof(SoftwareImportRecordLoadingVisibility));
        OnPropertyChanged(nameof(SoftwareImportRecordStatusVisibility));
        LoadMoreSoftwareLaunchHistoryCommand.NotifyCanExecuteChanged();
        RefreshSoftwareLaunchHistoryCommand.NotifyCanExecuteChanged();
        FilterSoftwareLaunchHistoryBySelectedEntryCommand
            .NotifyCanExecuteChanged();
        ApplySoftwareLaunchHistoryStatusFilterCommand
            .NotifyCanExecuteChanged();
        ClearSoftwareLaunchHistoryStatusFilterCommand
            .NotifyCanExecuteChanged();
        LoadSoftwareImportRecordCommand.NotifyCanExecuteChanged();
    }

    private string SoftwareText(string key, string fallback) =>
        UiText(key, fallback);

    private string UiText(string key, string fallback) =>
        _softwareStrings?.Get(key) ?? fallback;

    internal static string NormalizeStoredSha256(string? value) =>
        value is { Length: 64 }
        && value.All(char.IsAsciiHexDigit)
            ? value
            : string.Empty;

    internal static string FormatTechnicalSummary(
        long size,
        string? storedSha256)
    {
        string normalized = NormalizeStoredSha256(storedSha256);
        return normalized.Length == 0
            ? FormatSize(size)
            : $"{FormatSize(size)} · SHA-256 {normalized[..8]}…";
    }

    private void PublishStoredSha256(long size, string? value)
    {
        string normalized = NormalizeStoredSha256(value);
        _storedSha256SelectionGeneration = CurrentSelectionGeneration;
        StoredSha256 = normalized;
        if (normalized.Length == 0)
        {
            StoredSha256Expanded = false;
        }
        TechnicalSummary = FormatTechnicalSummary(size, normalized);
    }

    private bool IsStoredSha256Current =>
        StoredSha256.Length > 0
        && _storedSha256SelectionGeneration
            == CurrentSelectionGeneration
        && AssetId.HasValue
        && MatchesCurrentSelection(AssetId);

    private void ClearStoredSha256()
    {
        _storedSha256SelectionGeneration = -1;
        StoredSha256 = string.Empty;
        StoredSha256Expanded = false;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.##} GB",
        >= 1024 * 1024 => $"{bytes / (1024d * 1024):0.##} MB",
        >= 1024 => $"{bytes / 1024d:0.##} KB",
        _ => $"{bytes} B"
    };

    private static bool SupportsMediaPreview(MediaKind? mediaKind) =>
        mediaKind is MediaKindValue.Image or MediaKindValue.Video;

    private bool MatchesCurrentSelection(Guid? assetId) =>
        !_selectionPresentationGateActive
        || CurrentSelectionAssetId == assetId;

    private void OnComicReaderPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName is not (
            nameof(ComicReaderViewModel.AssetId)
            or nameof(ComicReaderViewModel.Volume)
            or nameof(ComicReaderViewModel.SessionMode)
            or nameof(ComicReaderViewModel.CanRequestIndependentReader)
            or nameof(ComicReaderViewModel.ReadingActionLabel)
            or nameof(ComicReaderViewModel.SavedReadingPositionText)))
        {
            return;
        }

        OnPropertyChanged(nameof(ComicReaderOpenVisibility));
        OnPropertyChanged(nameof(ComicReaderOpenLabel));
        OnPropertyChanged(nameof(ComicReaderSavedPositionVisibility));
        OnPropertyChanged(nameof(ComicReaderSavedPositionText));
    }
}

public sealed record SoftwareInventoryRowViewModel(
    string RelativePath,
    string DisplayName,
    string KindText,
    bool IsDirectory,
    Thickness IndentPadding,
    string AccessibleName);

public sealed record SoftwareLaunchEntryRowViewModel(
    int Ordinal,
    string Label,
    string WorkingDirectoryText);

internal sealed record SoftwareLaunchReviewSelection(
    Guid AssetId,
    Guid PackageId,
    Guid MediaAssetId,
    long MetadataVersion,
    long LifecycleVersion,
    long CatalogGeneration,
    SoftwareLaunchEntryRowViewModel Row,
    int Ordinal);

public sealed record SoftwareLaunchHistoryStatusFilterOption(
    SoftwareLaunchLedgerState? State,
    string Label);

public sealed record SoftwareLaunchHistoryRowViewModel(
    int Ordinal,
    Guid LaunchId,
    string Label,
    string UpdatedText,
    string LaunchIdText,
    string AccessibleName);

public sealed record LibraryLifecycleHistoryRowViewModel(
    Guid OperationId,
    string SummaryText,
    string OperationIdText,
    string AccessibleName);

internal enum LibraryInspectorSelectionClearOutcome
{
    Completed,
    Superseded,
    Failed
}

internal sealed record SoftwareLaunchCatalogBinding(
    Guid AssetId,
    Guid PackageId,
    Guid MediaAssetId,
    long MetadataVersion,
    long LifecycleVersion,
    bool IsActive,
    long Generation);
