using System.ComponentModel;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Controls;

internal readonly record struct ContinuousPageBounds(
    Guid PageId,
    double Top,
    double Height);

public sealed partial class NativeComicReaderControl : UserControl
{
    private const int SM_CXDRAG = 68;
    private const int SM_CYDRAG = 69;
    private const double PageProgressMarkerPreferredWidth = 4d;
    private const double ReadingViewportRestoreTolerance = 0.002;
    private const int ReadingViewportRestoreAttemptLimit = 6;
    private const string PointerCheckSourceSha256 =
        "1B09263173078DACB4EBAC453C6EB1E70EE150112D3DAF797731D98FA02B00FD";

    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(
            nameof(ViewModel),
            typeof(ComicReaderViewModel),
            typeof(NativeComicReaderControl),
            new PropertyMetadata(null, OnViewModelChanged));

    public static readonly DependencyProperty CanExpandProperty =
        DependencyProperty.Register(
            nameof(CanExpand),
            typeof(bool),
            typeof(NativeComicReaderControl),
            new PropertyMetadata(true, OnCanExpandChanged));

    public static readonly DependencyProperty PageViewportHeightProperty =
        DependencyProperty.Register(
            nameof(PageViewportHeight),
            typeof(double),
            typeof(NativeComicReaderControl),
            new PropertyMetadata(420d, OnPageViewportHeightChanged));

    private ComicReaderViewModel? _subscribed;
    private Image _activePageImage;
    private ImageSource? _activeManagedPageImage;
    private PageImagePresentation? _activePagePresentation;
    private Image? _activeCompanionPageImage;
    private ImageSource? _activeManagedCompanionPageImage;
    private bool _usesPerPageImages;
    private bool _syncingPageSelection;
    private bool _applyingPageDragSelection;
    private PageDragState? _pageDrag;
    private bool _pageDragCommitInProgress;
    private CancellationTokenSource? _pageDragCommitCancellation;
    private CancellationTokenSource? _bookmarkDeleteCancellation;
    private int _bookmarkDeleteDialogActive;
    private readonly IComicReaderBookmarkDeleteConfirmationService
        _bookmarkDeleteConfirmation =
            new ComicReaderBookmarkDeleteConfirmationService();
    private bool _pointerCheckHudEnabled;
    private bool _readingPageTextCompositionActive;
    private bool _pageRangeStartTextCompositionActive;
    private bool _pageRangeEndTextCompositionActive;
    private bool _fitWidthReading;
    private bool _changingFitWidthToggle;
    private double _zoomBeforeFitWidth = 1;
    private bool _syncingNativeZoom;
    private double? _pendingFitWidthZoomRestore;
    private ReadingViewportRestore? _pendingReadingViewportRestore;
    private bool _applyingReadingViewportRestore;
    private long _zoomApplyRequestVersion;
    private long _readingViewportIntentVersion;
    private string _pointerCheckHudState = "idle";
    private readonly List<ScrollViewer> _pageDragScrollViewers = [];
    private readonly HashSet<ScrollViewer>
        _pageDragScrollingViewers = [];
    private readonly Dictionary<
        ComicPageItemViewModel,
        CancellationTokenSource> _thumbnailRequests = [];
    private readonly Dictionary<
        ComicPageItemViewModel,
        FrameworkElement> _realizedThumbnailElements = [];
    private readonly Dictionary<Guid, FrameworkElement>
        _continuousPageContainers = [];
    private readonly Dictionary<Guid, Image> _continuousPageImages = [];
    private readonly Dictionary<FrameworkElement, Guid>
        _continuousContainerPageIds = [];
    private readonly Dictionary<Image, Guid>
        _continuousImagePageIds = [];
    private readonly ThumbnailDemandQueue<ComicPageItemViewModel>
        _deferredThumbnailPages = new();
    private ScrollViewer? _continuousScrollViewer;
    private bool _continuousPageUpdateQueued;
    private bool _continuousScrollIsIntermediate;
    private long _observedContinuousScrollRequestVersion;
    private ContinuousNavigationRestore?
        _pendingContinuousNavigationRestore;
    private bool _continuousNavigationRestoreQueued;
    private bool _applyingContinuousNavigationRestore;

    public NativeComicReaderControl()
    {
        InitializeComponent();
        _activePageImage = PageImage;
        PageViewport.ViewChanged += OnPageViewportViewChanged;
        PageViewport.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(OnPageViewportUserInput),
            true);
        PageViewport.AddHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(OnPageViewportUserInput),
            true);
        PageViewport.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler(OnPageViewportUserKeyInput),
            true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PageList.Loaded += OnPageListLoaded;
        PageList.Unloaded += OnPageListUnloaded;
        PageList.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(OnPageListPointerPressed),
            true);
        PageList.AddHandler(
            UIElement.PointerMovedEvent,
            new PointerEventHandler(OnPageListPointerMoved),
            true);
        PageList.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(OnPageListPointerReleased),
            true);
        PageList.AddHandler(
            UIElement.PointerCanceledEvent,
            new PointerEventHandler(OnPageListPointerCanceled),
            true);
        PageList.AddHandler(
            UIElement.PointerExitedEvent,
            new PointerEventHandler(OnPageListPointerExited),
            true);
        PageList.AddHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(OnPageListPointerWheelChanged),
            true);
        PageList.AddHandler(
            UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(OnPageListPointerCaptureLost),
            true);
    }

    public ComicReaderViewModel? ViewModel
    {
        get => (ComicReaderViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public bool CanExpand
    {
        get => (bool)GetValue(CanExpandProperty);
        set => SetValue(CanExpandProperty, value);
    }

    public string VolumeDisplayName { get; set; } = string.Empty;

    public IUiStringProvider? UiStrings { get; set; }

    public double PageViewportHeight
    {
        get => (double)GetValue(PageViewportHeightProperty);
        set => SetValue(PageViewportHeightProperty, value);
    }

    public event EventHandler? OpenEditorRequested;

    internal void ConfigurePointerCheckHud(bool enabled)
    {
        _pointerCheckHudEnabled = enabled;
        UpdatePointerCheckHudVisibility();
    }

    private static void OnViewModelChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        var control = (NativeComicReaderControl)sender;
        control.Attach(args.NewValue as ComicReaderViewModel);
    }

    private static void OnCanExpandChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        NativeComicReaderControl control =
            (NativeComicReaderControl)sender;
        if (control.ExpandButton is not null)
        {
            control.ExpandButton.Visibility = args.NewValue is true
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private static void OnPageViewportHeightChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is double height && height > 0)
        {
            ((NativeComicReaderControl)sender).PageViewportHost.Height = height;
        }
    }

    private void Attach(ComicReaderViewModel? viewModel)
    {
        if (ReferenceEquals(_subscribed, viewModel))
        {
            return;
        }

        if (_fitWidthReading)
        {
            DisableFitWidth(restoreZoom: false);
        }
        _pendingFitWidthZoomRestore = null;
        SetFitWidthToggle(false);
        PagedZoomSlider.IsEnabled = true;
        PageViewport.ZoomMode = ZoomMode.Enabled;
        PageViewport.VerticalContentAlignment = VerticalAlignment.Center;
        PageImageFrame.VerticalAlignment = VerticalAlignment.Center;
        CancelPageDrag(restoreSelection: false);
        CancelPageDragCommit();
        CancelBookmarkDeleteDialog();
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribed.ThumbnailCapacityAvailable -=
                OnThumbnailCapacityAvailable;
            _subscribed.ReadingBookmarkNavigationTargetSelected -=
                OnReadingBookmarkNavigationTargetSelected;
            CancelThumbnailRequests();
        }

        _subscribed = viewModel;
        DataContext = viewModel;
        ReadingPageNumberTextBox.Text =
            viewModel?.ReadingPageNumberInput ?? string.Empty;
        _readingPageTextCompositionActive = false;
        _pageRangeStartTextCompositionActive = false;
        _pageRangeEndTextCompositionActive = false;
        _usesPerPageImages =
            viewModel?.SessionMode == ComicReaderSessionMode.Reading;
        SetReadingCanvasFocusable(_usesPerPageImages);
        if (_usesPerPageImages)
        {
            AutomationProperties.SetName(
                PageViewport,
                viewModel?.ReadingCanvasAccessibleName ?? string.Empty);
            AutomationProperties.SetName(
                ContinuousPageViewport,
                viewModel?.ReadingCanvasAccessibleName ?? string.Empty);
        }
        else
        {
            PageViewport.ClearValue(
                AutomationProperties.NameProperty);
            ContinuousPageViewport.ClearValue(
                AutomationProperties.NameProperty);
        }
        PageImage.Visibility = _usesPerPageImages
            ? Visibility.Collapsed
            : Visibility.Visible;
        PerPageImageHost.Visibility =
            _usesPerPageImages
            && viewModel?.IsContinuousPageReading != true
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyCurrentPageImage();
        ApplyReadingLayout();
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged += OnViewModelPropertyChanged;
            _subscribed.ThumbnailCapacityAvailable +=
                OnThumbnailCapacityAvailable;
            _subscribed.ReadingBookmarkNavigationTargetSelected +=
                OnReadingBookmarkNavigationTargetSelected;
        }

        ApplyZoom();
        UpdatePageProgressMarker();
        UpdatePointerCheckHudVisibility();
    }

    private async void OnDeleteBookmarkClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is not { } viewModel)
            return;
        if (viewModel.SessionMode
            != ComicReaderSessionMode.Reading)
        {
            await viewModel.DeleteBookmarkCommand.ExecuteAsync(null);
            return;
        }
        if (Interlocked.CompareExchange(
                ref _bookmarkDeleteDialogActive,
                1,
                0) != 0)
        {
            return;
        }

        ComicReaderBookmarkDeletePrompt? prompt =
            viewModel.BeginSelectedReadingBookmarkDelete(
                VolumeDisplayName);
        if (prompt is null)
        {
            Interlocked.Exchange(
                ref _bookmarkDeleteDialogActive,
                0);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _bookmarkDeleteCancellation = cancellation;
        bool confirmed = false;
        try
        {
            if (XamlRoot is null)
                return;
            confirmed = await _bookmarkDeleteConfirmation.ConfirmAsync(
                    prompt,
                    XamlRoot,
                    UiStrings
                        ?? throw new InvalidOperationException(
                            "Comic reader strings are unavailable."),
                    cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            confirmed = false;
        }
        catch
        {
            confirmed = false;
        }
        finally
        {
            try
            {
                await viewModel
                    .CompleteSelectedReadingBookmarkDeleteAsync(
                        prompt,
                        confirmed,
                        cancellation.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
            finally
            {
                if (ReferenceEquals(
                        _bookmarkDeleteCancellation,
                        cancellation))
                {
                    _bookmarkDeleteCancellation = null;
                }
                cancellation.Dispose();
                Interlocked.Exchange(
                    ref _bookmarkDeleteDialogActive,
                    0);
            }
        }
    }

    private void OnReadingBookmarkNavigationTargetSelected(
        ComicReaderViewModel sender,
        ComicBookmarkItemViewModel target)
    {
        if (!DispatcherQueue.HasThreadAccess
            || !ReferenceEquals(_subscribed, sender)
            || !IsLoaded
            || !ReferenceEquals(sender.SelectedBookmark, target)
            || !sender.VisibleBookmarks.Any(item =>
                ReferenceEquals(item, target)))
        {
            return;
        }

        ComicBookmarkList.ScrollIntoView(target);
    }

    private void CancelBookmarkDeleteDialog()
    {
        CancellationTokenSource? cancellation =
            _bookmarkDeleteCancellation;
        if (cancellation is null)
            return;
        try
        {
            cancellation.Cancel();
        }
        catch
        {
            // The dialog owner still completes and clears its own intent.
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (!CanExpand)
        {
            ExpandButton.Visibility = Visibility.Collapsed;
        }

        Attach(ViewModel);
        ApplyCurrentPageImage();
        SyncPageListSelection();
        ApplyZoom();
        UpdatePointerCheckHudVisibility();
        UpdatePageProgressMarker();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribed.ThumbnailCapacityAvailable -=
                OnThumbnailCapacityAvailable;
            _subscribed.ReadingBookmarkNavigationTargetSelected -=
                OnReadingBookmarkNavigationTargetSelected;
            _subscribed = null;
        }

        _usesPerPageImages = false;
        _readingPageTextCompositionActive = false;
        _pageRangeStartTextCompositionActive = false;
        _pageRangeEndTextCompositionActive = false;
        _fitWidthReading = false;
        _pendingFitWidthZoomRestore = null;
        SetFitWidthToggle(false);
        PagedZoomSlider.IsEnabled = true;
        PageViewport.ZoomMode = ZoomMode.Enabled;
        PageViewport.VerticalContentAlignment = VerticalAlignment.Center;
        PageImageFrame.VerticalAlignment = VerticalAlignment.Center;
        SetReadingCanvasFocusable(false);
        PageViewport.ClearValue(AutomationProperties.NameProperty);
        ContinuousPageViewport.ClearValue(
            AutomationProperties.NameProperty);
        ResetPerPageImages();
        _activePageImage = PageImage;
        _activeManagedPageImage = null;
        PageImage.Visibility = Visibility.Visible;
        PerPageImageHost.Visibility = Visibility.Collapsed;
        DetachContinuousScrollViewer();
        _continuousPageContainers.Clear();
        _continuousPageImages.Clear();
        _observedContinuousScrollRequestVersion = 0;
        CancelPageDrag(restoreSelection: false);
        CancelPageDragCommit();
        CancelBookmarkDeleteDialog();
        UnsubscribePageDragScrollViewers();
        UpdatePageProgressMarker();
        CancelThumbnailRequests();
    }

    private void OnViewModelPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        _ = sender;
        RequestPointerCheckHudVisibilityUpdate();
        if (args.PropertyName == nameof(ComicReaderViewModel.AssetId))
        {
            if (_fitWidthReading)
            {
                DisableFitWidth(restoreZoom: false);
            }
            _pendingFitWidthZoomRestore = null;
        }
        bool layoutChanged = args.PropertyName
            is nameof(ComicReaderViewModel.IsDoublePageReading)
                or nameof(ComicReaderViewModel.IsContinuousPageReading);
        bool pageGroupChanged = args.PropertyName
            is nameof(ComicReaderViewModel.CurrentPageImage)
                or nameof(ComicReaderViewModel.CurrentReadingPresentationGeneration);
        bool companionChanged = args.PropertyName
            is nameof(ComicReaderViewModel.CompanionPageImage);
        bool directionChanged = args.PropertyName
            is nameof(ComicReaderViewModel.ReadingDirection);
        bool pageVisualChanged = args.PropertyName
            is nameof(ComicReaderViewModel.CurrentPageImage)
                or nameof(ComicReaderViewModel.CompanionPageImage)
                or nameof(ComicReaderViewModel.ReadingDirection)
                or nameof(ComicReaderViewModel.CurrentReadingPresentationGeneration);
        if (layoutChanged)
        {
            if (_fitWidthReading)
            {
                DisableFitWidth(restoreZoom: true);
            }
            if (DispatcherQueue.HasThreadAccess)
            {
                ApplyReadingLayout();
            }
            else
            {
                DispatcherQueue.TryEnqueue(ApplyReadingLayout);
            }
        }
        else if (pageGroupChanged)
        {
            if (DispatcherQueue.HasThreadAccess)
            {
                ApplyCurrentPageImage();
            }
            else
            {
                DispatcherQueue.TryEnqueue(ApplyCurrentPageImage);
            }
        }
        else if (_fitWidthReading && companionChanged)
        {
            if (DispatcherQueue.HasThreadAccess)
            {
                ApplyFitWidthCompanionPageImageChange();
            }
            else
            {
                DispatcherQueue.TryEnqueue(
                    ApplyFitWidthCompanionPageImageChange);
            }
        }
        else if (_fitWidthReading && directionChanged)
        {
            if (DispatcherQueue.HasThreadAccess)
            {
                ApplyFitWidthReadingDirectionChange();
            }
            else
            {
                DispatcherQueue.TryEnqueue(
                    ApplyFitWidthReadingDirectionChange);
            }
        }
        else if (pageVisualChanged)
        {
            if (DispatcherQueue.HasThreadAccess)
            {
                ApplyCurrentPageImage();
            }
            else
            {
                DispatcherQueue.TryEnqueue(ApplyCurrentPageImage);
            }
        }
        if (args.PropertyName
            is nameof(ComicReaderViewModel.ContinuousScrollRequestVersion))
        {
            ComicReaderViewModel? viewModel = _subscribed;
            if (viewModel is not null)
            {
                long requestVersion =
                    viewModel.ContinuousScrollRequestVersion;
                Guid? targetPageId =
                    viewModel.ContinuousNavigationTargetPageId;
                double targetPageOffset =
                    viewModel.ContinuousNavigationTargetPageOffset;
                DispatcherQueue.TryEnqueue(
                    () => ScrollContinuousPageIntoView(
                        viewModel,
                        requestVersion,
                        targetPageId,
                        targetPageOffset));
            }
        }
        else if (args.PropertyName
            is nameof(ComicReaderViewModel.CurrentPageId)
                or nameof(ComicReaderViewModel.CurrentPageIndex))
        {
            RequestContinuousVisiblePageUpdate();
        }
        if (args.PropertyName is nameof(ComicReaderViewModel.ZoomFactor)
            && _pendingReadingViewportRestore is not null
            && !_applyingReadingViewportRestore)
        {
            ClearPendingReadingViewportRestore();
        }
        if (args.PropertyName is nameof(ComicReaderViewModel.ZoomFactor)
            && _syncingNativeZoom)
        {
            return;
        }
        if (args.PropertyName is nameof(ComicReaderViewModel.ZoomFactor)
            || pageGroupChanged
            || (pageVisualChanged && !_fitWidthReading))
        {
            ScheduleApplyZoom();
        }
        else if (args.PropertyName
            is nameof(ComicReaderViewModel.PageProgressValue))
        {
            RequestPageProgressMarkerUpdate();
        }
        else if (args.PropertyName
            is nameof(ComicReaderViewModel.SelectedPage))
        {
            DispatcherQueue.TryEnqueue(SyncPageListSelection);
        }
        else if (args.PropertyName
            is nameof(ComicReaderViewModel.SelectionVersion))
        {
            if (_pageDrag is { IsActive: true } activeDrag
                && !_applyingPageDragSelection)
            {
                DispatcherQueue.TryEnqueue(
                    () =>
                    {
                        if (ReferenceEquals(_pageDrag, activeDrag))
                        {
                            CancelPageDrag(restoreSelection: false);
                        }
                    });
            }

            DispatcherQueue.TryEnqueue(SyncPageListSelection);
        }
        else if (_pageDrag is { } activeDrag
            && args.PropertyName
                is nameof(ComicReaderViewModel.AssetId)
                    or nameof(ComicReaderViewModel.Volume))
        {
            DispatcherQueue.TryEnqueue(
                () =>
                {
                    if (ReferenceEquals(_pageDrag, activeDrag))
                    {
                        CancelPageDrag(restoreSelection: false);
                    }
                });
        }
    }

    private void ScheduleApplyZoom()
    {
        if (_subscribed is not ComicReaderViewModel viewModel)
        {
            return;
        }

        var ticket = new ReadingViewportZoomApplyTicket(
            viewModel.CurrentReadingPresentationGeneration,
            Interlocked.Increment(ref _zoomApplyRequestVersion),
            Volatile.Read(ref _readingViewportIntentVersion));
        DispatcherQueue.TryEnqueue(
            () =>
            {
                if (ReferenceEquals(_subscribed, viewModel)
                    && ticket.IsCurrent(
                        viewModel.CurrentReadingPresentationGeneration,
                        Volatile.Read(ref _zoomApplyRequestVersion),
                        Volatile.Read(ref _readingViewportIntentVersion)))
                {
                    ApplyZoom();
                }
            });
    }

    private void ApplyZoom()
    {
        if (_subscribed is null)
        {
            return;
        }

        FitPageToViewport();
        double verticalOffset = 0;
        if (TryGetPendingReadingViewportTarget(out double pageOffset))
        {
            verticalOffset =
                ReadingPageViewportPosition.ToVerticalOffset(
                    pageOffset,
                    PageViewport.ScrollableHeight);
        }
        PageViewport.ChangeView(
            horizontalOffset: 0,
            verticalOffset,
            zoomFactor: _fitWidthReading
                ? 1f
                : (float)Math.Clamp(
                    _subscribed.ZoomFactor,
                    0.5,
                    3),
            disableAnimation: true);
    }

    internal static bool IsFitWidthEligible(
        ComicReaderSessionMode sessionMode,
        bool singlePage,
        bool doublePage) =>
        sessionMode == ComicReaderSessionMode.Reading
        && (singlePage || doublePage);

    internal static double ResolveFitWidthRestoreZoom(
        double nativeZoomFactor,
        double viewModelZoomFactor)
    {
        if (double.IsFinite(nativeZoomFactor) && nativeZoomFactor > 0)
        {
            return Math.Clamp(nativeZoomFactor, 0.5, 3);
        }

        return double.IsFinite(viewModelZoomFactor)
            && viewModelZoomFactor > 0
                ? Math.Clamp(viewModelZoomFactor, 0.5, 3)
                : 1;
    }

    internal static bool TryResolveNativeZoomUpdate(
        double nativeZoomFactor,
        double viewModelZoomFactor,
        bool fitWidthReading,
        bool synchronizingNativeZoom,
        out double zoomFactor)
    {
        zoomFactor = 0;
        if (fitWidthReading
            || synchronizingNativeZoom
            || !double.IsFinite(nativeZoomFactor)
            || nativeZoomFactor <= 0)
        {
            return false;
        }

        double clamped = Math.Clamp(nativeZoomFactor, 0.5, 3);
        if (double.IsFinite(viewModelZoomFactor)
            && Math.Abs(clamped - viewModelZoomFactor) <= 0.001)
        {
            return false;
        }

        zoomFactor = clamped;
        return true;
    }

    internal static bool IsPagedResizeProtected(
        bool fitWidthReading,
        bool pagedReading,
        bool presentationConfirmed,
        bool hasPendingViewportRestore) =>
        fitWidthReading
        || (pagedReading
            && presentationConfirmed
            && !hasPendingViewportRestore);

    private void SynchronizeNativeZoomFactor()
    {
        if (_subscribed is not { } viewModel
            || !TryResolveNativeZoomUpdate(
                PageViewport.ZoomFactor,
                viewModel.ZoomFactor,
                _fitWidthReading,
                _syncingNativeZoom,
                out double zoomFactor))
        {
            return;
        }

        Interlocked.Increment(ref _zoomApplyRequestVersion);
        ClearPendingReadingViewportRestore();
        _syncingNativeZoom = true;
        try
        {
            viewModel.ZoomFactor = zoomFactor;
        }
        finally
        {
            _syncingNativeZoom = false;
        }
    }

    private double CaptureFitWidthRestoreZoom(
        ComicReaderViewModel viewModel) =>
        ResolveFitWidthRestoreZoom(
            PageViewport.ZoomFactor,
            viewModel.ZoomFactor);

    private bool CanUseFitWidth =>
        _subscribed is { } viewModel
        && IsFitWidthEligible(
            viewModel.SessionMode,
            viewModel.IsSinglePageReading,
            viewModel.IsDoublePageReading);

    private void OnFitWidthChecked(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_changingFitWidthToggle)
            return;
        if (_pendingReadingViewportRestore is not null)
        {
            ClearPendingReadingViewportRestore();
        }
        if (_subscribed is not { } viewModel || !CanUseFitWidth)
        {
            SetFitWidthToggle(false);
            SetFitWidthPresentation(enabled: false);
            return;
        }

        Interlocked.Increment(ref _zoomApplyRequestVersion);
        _pendingFitWidthZoomRestore = null;
        _fitWidthReading = true;
        _zoomBeforeFitWidth = CaptureFitWidthRestoreZoom(viewModel);
        PagedZoomSlider.IsEnabled = false;
        SetFitWidthPresentation(enabled: true);
        viewModel.ZoomFactor = 1;
        ApplyZoom();
    }

    private void OnFitWidthUnchecked(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_changingFitWidthToggle)
            return;
        if (_pendingReadingViewportRestore is not null)
        {
            ClearPendingReadingViewportRestore();
        }

        Interlocked.Increment(ref _zoomApplyRequestVersion);
        bool restoreZoom = _fitWidthReading;
        _fitWidthReading = false;
        _pendingFitWidthZoomRestore = null;
        PagedZoomSlider.IsEnabled = true;
        SetFitWidthPresentation(enabled: false);
        if (restoreZoom
            && _subscribed?.SessionMode
                == ComicReaderSessionMode.Reading)
        {
            _subscribed.ZoomFactor = Math.Clamp(
                _zoomBeforeFitWidth,
                0.5,
                3);
        }
        ApplyZoom();
    }

    private void DisableFitWidth(bool restoreZoom)
    {
        if (!_fitWidthReading)
            return;

        Interlocked.Increment(ref _zoomApplyRequestVersion);
        double restore = _zoomBeforeFitWidth;
        _fitWidthReading = false;
        SetFitWidthToggle(false);
        PagedZoomSlider.IsEnabled = true;
        SetFitWidthPresentation(enabled: false);
        if (restoreZoom
            && _subscribed?.SessionMode
                == ComicReaderSessionMode.Reading)
        {
            _pendingFitWidthZoomRestore = Math.Clamp(
                restore,
                0.5,
                3);
            _subscribed.ZoomFactor = Math.Clamp(
                restore,
                0.5,
                3);
        }
        else
        {
            _pendingFitWidthZoomRestore = null;
        }
    }

    private void SetFitWidthPresentation(bool enabled)
    {
        VerticalAlignment alignment = enabled
            ? VerticalAlignment.Top
            : VerticalAlignment.Center;
        PageViewport.VerticalContentAlignment = alignment;
        PageImageFrame.VerticalAlignment = alignment;
        PageViewport.ZoomMode = enabled
            ? ZoomMode.Disabled
            : ZoomMode.Enabled;
        if (_usesPerPageImages)
        {
            _activePageImage.VerticalAlignment = alignment;
        }
        if (_activeCompanionPageImage is { } companion)
        {
            companion.VerticalAlignment = alignment;
        }
    }

    private void SetFitWidthToggle(bool isChecked)
    {
        _changingFitWidthToggle = true;
        try
        {
            FitWidthToggle.IsChecked = isChecked;
        }
        finally
        {
            _changingFitWidthToggle = false;
        }
    }

    private void ApplyReadingLayout()
    {
        bool continuous = _usesPerPageImages
            && _subscribed?.IsContinuousPageReading == true;
        PageViewport.Visibility = continuous
            ? Visibility.Collapsed
            : Visibility.Visible;
        ContinuousPageViewport.Visibility = continuous
            ? Visibility.Visible
            : Visibility.Collapsed;
        PageImage.Visibility = _usesPerPageImages
            ? Visibility.Collapsed
            : Visibility.Visible;
        PerPageImageHost.Visibility =
            _usesPerPageImages && !continuous
                ? Visibility.Visible
                : Visibility.Collapsed;
        if (!continuous)
        {
            DetachContinuousScrollViewer();
            ResetContinuousPageVisualMappings();
        }
        else
        {
            EnsureContinuousScrollViewer();
            ScrollContinuousPageIntoView();
        }

        ResetPerPageImages();
        ApplyCurrentPageImage();
        SetFitWidthPresentation(_fitWidthReading);
        ApplyPendingFitWidthZoomRestore(continuous);
    }

    private void ApplyPendingFitWidthZoomRestore(bool continuous)
    {
        if (_pendingFitWidthZoomRestore is not double restore
            || _subscribed is not { } viewModel)
        {
            return;
        }

        _pendingFitWidthZoomRestore = null;
        double zoom = Math.Clamp(restore, 0.5, 3);
        viewModel.ZoomFactor = zoom;
        Interlocked.Increment(ref _zoomApplyRequestVersion);
        if (!continuous || PageViewport.IsLoaded)
        {
            PageViewport.ChangeView(
                horizontalOffset: 0,
                verticalOffset: 0,
                zoomFactor: (float)zoom,
                disableAnimation: true);
        }
    }

    private void ApplyCurrentPageImage()
    {
        ResetPerPageImages();
        if (_subscribed is null)
        {
            _activePageImage = PageImage;
            _activeManagedPageImage = null;
            PageImage.Source = null;
            return;
        }

        if (_usesPerPageImages
            && _subscribed.IsContinuousPageReading)
        {
            PageImage.Source = null;
            return;
        }

        if (!_usesPerPageImages)
        {
            _activePageImage = PageImage;
            _activeManagedPageImage = _subscribed.CurrentPageImage;
            PageImage.Source = _activeManagedPageImage;
            return;
        }

        PageImage.Source = null;
        if (_subscribed.CurrentPageImage is not { } source)
        {
            return;
        }

        Image image = CreatePrimaryPageImage(
            source,
            _subscribed.CurrentReadingPresentationGeneration);
        PerPageImageHost.Children.Add(image);
        bool hasCompanion =
            _subscribed.IsDoublePageReading
            && _subscribed.CompanionPageImage is not null;

        if (_subscribed.IsDoublePageReading
            && _subscribed.CompanionPageImage is { } companionSource)
        {
            Image companion = CreateCompanionPageImage(companionSource);
            _activeCompanionPageImage = companion;
            _activeManagedCompanionPageImage = companionSource;
            PerPageImageHost.Children.Add(companion);
        }

        ApplyPageColumnLayout(
            hasCompanion,
            equalWidth: _fitWidthReading && hasCompanion);
        image.Source = source;
        _activeCompanionPageImage?.Source =
            _activeManagedCompanionPageImage;
        if (!FitPageToViewport())
        {
            RequestPagePresentationConfirmation();
        }
    }

    private void ApplyFitWidthCompanionPageImageChange()
    {
        if (_subscribed is not
                {
                    IsDoublePageReading: true
                } viewModel
            || !_fitWidthReading
            || _activePagePresentation is not { } presentation
            || !ReferenceEquals(presentation.Image, _activePageImage)
            || !ReferenceEquals(
                presentation.ManagedSource,
                viewModel.CurrentPageImage))
        {
            ApplyCurrentPageImage();
            return;
        }

        ImageSource? companionSource = viewModel.CompanionPageImage;
        if (companionSource is null)
        {
            RemoveCompanionPageImageVisual();
            _ = FitPageToViewport();
            return;
        }

        if (_activeCompanionPageImage is not null
            && ReferenceEquals(
                _activeManagedCompanionPageImage,
                companionSource))
        {
            _ = FitPageToViewport();
            return;
        }

        RemoveCompanionPageImageVisual();
        Image companion = CreateCompanionPageImage(companionSource);
        _activeCompanionPageImage = companion;
        _activeManagedCompanionPageImage = companionSource;
        PerPageImageHost.Children.Add(companion);
        companion.Source = companionSource;
        if (!FitPageToViewport())
        {
            RequestPagePresentationConfirmation();
        }
    }

    private void ApplyFitWidthReadingDirectionChange()
    {
        if (_activePagePresentation is not { } presentation
            || !ReferenceEquals(presentation.Image, _activePageImage)
            || !ReferenceEquals(
                presentation.ManagedSource,
                _subscribed?.CurrentPageImage))
        {
            ApplyCurrentPageImage();
            return;
        }

        _ = FitPageToViewport();
    }

    private void RemoveCompanionPageImageVisual()
    {
        if (_activeCompanionPageImage is not { } companion)
        {
            return;
        }

        UnsubscribeCompanionPageImage(companion);
        PerPageImageHost.Children.Remove(companion);
        _activeCompanionPageImage = null;
        _activeManagedCompanionPageImage = null;
    }

    private void OnContinuousPageViewportLoaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        EnsureContinuousScrollViewer();
        ScrollContinuousPageIntoView();
        RequestContinuousVisiblePageUpdate();
    }

    private void OnContinuousPageViewportUnloaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        _subscribed?.InvalidateContinuousBookmarkViewportOffset();
        _pendingContinuousNavigationRestore = null;
        _continuousNavigationRestoreQueued = false;
        DetachContinuousScrollViewer();
        ResetContinuousPageVisualMappings();
    }

    private void EnsureContinuousScrollViewer()
    {
        if (_continuousScrollViewer is not null)
        {
            return;
        }

        _continuousScrollViewer =
            FindVisualDescendant<ScrollViewer>(
                ContinuousPageViewport);
        if (_continuousScrollViewer is null)
        {
            return;
        }

        _continuousScrollViewer.ViewChanged +=
            OnContinuousScrollViewChanged;
        _continuousScrollViewer.SizeChanged +=
            OnContinuousScrollViewportSizeChanged;
        _continuousScrollViewer.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(
                OnContinuousScrollViewportUserInput),
            true);
        _continuousScrollViewer.AddHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(
                OnContinuousScrollViewportUserInput),
            true);
    }

    private void DetachContinuousScrollViewer()
    {
        if (_continuousScrollViewer is not { } viewer)
        {
            return;
        }

        viewer.ViewChanged -= OnContinuousScrollViewChanged;
        viewer.SizeChanged -= OnContinuousScrollViewportSizeChanged;
        viewer.RemoveHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(
                OnContinuousScrollViewportUserInput));
        viewer.RemoveHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(
                OnContinuousScrollViewportUserInput));
        _continuousScrollViewer = null;
        _continuousScrollIsIntermediate = false;
        _subscribed?.InvalidateContinuousBookmarkViewportOffset();
    }

    private void OnContinuousScrollViewChanged(
        object? sender,
        ScrollViewerViewChangedEventArgs args)
    {
        _ = sender;
        _continuousScrollIsIntermediate = args.IsIntermediate;
        RequestContinuousVisiblePageUpdate();
        QueueContinuousNavigationRestoreApplication();
    }

    private void OnContinuousScrollViewportSizeChanged(
        object sender,
        SizeChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        RequestContinuousVisiblePageUpdate();
        QueueContinuousNavigationRestoreApplication();
    }

    private void OnContinuousPageContainerLoaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is FrameworkElement container
            && container.DataContext
                is ComicPageItemViewModel)
        {
            BindContinuousPageContainer(container);
            EnsureContinuousScrollViewer();
            RequestContinuousVisiblePageUpdate();
            QueueContinuousNavigationRestoreApplication();
        }
    }

    private void OnContinuousPageContainerUnloaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        _subscribed?.InvalidateContinuousBookmarkViewportOffset();
        if (sender is FrameworkElement container)
        {
            UnbindContinuousPageContainer(container);
        }
        RequestContinuousVisiblePageUpdate();
        QueueContinuousNavigationRestoreApplication();
    }

    private void OnContinuousPageContainerDataContextChanged(
        FrameworkElement sender,
        DataContextChangedEventArgs args)
    {
        _ = args;
        if (sender.DataContext is ComicPageItemViewModel)
        {
            BindContinuousPageContainer(sender);
        }
        else
        {
            UnbindContinuousPageContainer(sender);
        }
        RequestContinuousVisiblePageUpdate();
        QueueContinuousNavigationRestoreApplication();
    }

    private void OnContinuousPageContainerEffectiveViewportChanged(
        FrameworkElement sender,
        EffectiveViewportChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        RequestContinuousVisiblePageUpdate();
        QueueContinuousNavigationRestoreApplication();
    }

    private void OnContinuousPageImageLoaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is Image image
            && image.DataContext is ComicPageItemViewModel)
        {
            BindContinuousPageImage(image);
            RequestContinuousVisiblePageUpdate();
            QueueContinuousNavigationRestoreApplication();
        }
    }

    private void OnContinuousPageImageDataContextChanged(
        FrameworkElement sender,
        DataContextChangedEventArgs args)
    {
        _ = args;
        if (sender is not Image image)
        {
            return;
        }

        if (image.DataContext is ComicPageItemViewModel)
        {
            BindContinuousPageImage(image);
        }
        else
        {
            UnbindContinuousPageImage(image);
        }
        RequestContinuousVisiblePageUpdate();
        QueueContinuousNavigationRestoreApplication();
    }

    private void OnContinuousPageImageUnloaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        _subscribed?.InvalidateContinuousBookmarkViewportOffset();
        if (sender is Image image)
        {
            UnbindContinuousPageImage(image);
        }
        RequestContinuousVisiblePageUpdate();
        QueueContinuousNavigationRestoreApplication();
    }

    private void OnContinuousPageImageOpened(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is Image image
            && _subscribed is { } viewModel
            && _continuousImagePageIds.TryGetValue(
                image,
                out Guid pageId)
            && viewModel.Pages.FirstOrDefault(
                page => page.PageId == pageId)
                is { } page
            && ReferenceEquals(page.ReadingImage, image.Source)
            && viewModel.CurrentPageId == pageId)
        {
            _continuousPageImages[pageId] = image;
        }

        RequestContinuousVisiblePageUpdate();
        QueueContinuousNavigationRestoreApplication();
    }

    private void OnContinuousPageImageFailed(
        object sender,
        ExceptionRoutedEventArgs args)
    {
        _ = args;
        if (_subscribed is not ComicReaderViewModel viewModel
            || sender is not Image image
            || !_continuousImagePageIds.TryGetValue(
                image,
                out Guid pageId))
        {
            return;
        }

        viewModel.NotifyContinuousPageImageFailed(
            pageId,
            image.Source);
        viewModel.InvalidateContinuousBookmarkViewportOffset();
        if (_pendingContinuousNavigationRestore is
            { } pending
            && pending.PageId == pageId)
        {
            FailContinuousNavigationRestore(pending);
        }
        RequestContinuousVisiblePageUpdate();
    }

    private void BindContinuousPageContainer(FrameworkElement container)
    {
        Guid? pageId = container.DataContext
            is ComicPageItemViewModel page
                ? page.PageId
                : null;
        BindContinuousPageElement(
            container,
            pageId,
            _continuousContainerPageIds,
            _continuousPageContainers);
    }

    private void UnbindContinuousPageContainer(
        FrameworkElement container)
    {
        UnbindContinuousPageElement(
            container,
            _continuousContainerPageIds,
            _continuousPageContainers);
    }

    private void BindContinuousPageImage(Image image)
    {
        Guid? pageId = image.DataContext
            is ComicPageItemViewModel page
                ? page.PageId
                : null;
        BindContinuousPageElement(
            image,
            pageId,
            _continuousImagePageIds,
            _continuousPageImages);
    }

    private void UnbindContinuousPageImage(Image image)
    {
        UnbindContinuousPageElement(
            image,
            _continuousImagePageIds,
            _continuousPageImages);
    }

    private void ResetContinuousPageVisualMappings()
    {
        foreach (FrameworkElement container in
                 _continuousContainerPageIds.Keys.ToArray())
        {
            UnbindContinuousPageContainer(container);
        }
        foreach (Image image in
                 _continuousImagePageIds.Keys.ToArray())
        {
            UnbindContinuousPageImage(image);
        }
        _continuousPageContainers.Clear();
        _continuousPageImages.Clear();
    }

    internal static void BindContinuousPageElement<T>(
        T element,
        Guid? pageId,
        IDictionary<T, Guid> elementPageIds,
        IDictionary<Guid, T> pageElements)
        where T : class
    {
        UnbindContinuousPageElement(
            element,
            elementPageIds,
            pageElements);
        if (pageId is not Guid currentPageId)
        {
            return;
        }

        if (pageElements.TryGetValue(
                currentPageId,
                out T? previousElement)
            && !ReferenceEquals(previousElement, element))
        {
            elementPageIds.Remove(previousElement);
        }
        elementPageIds[element] = currentPageId;
        pageElements[currentPageId] = element;
    }

    internal static void UnbindContinuousPageElement<T>(
        T element,
        IDictionary<T, Guid> elementPageIds,
        IDictionary<Guid, T> pageElements)
        where T : class
    {
        if (!elementPageIds.Remove(
                element,
                out Guid pageId))
        {
            return;
        }

        if (pageElements.TryGetValue(
                pageId,
                out T? current)
            && ReferenceEquals(current, element))
        {
            pageElements.Remove(pageId);
        }
    }

    private void RequestContinuousVisiblePageUpdate()
    {
        _subscribed?.InvalidateContinuousBookmarkViewportOffset();
        if (_continuousPageUpdateQueued
            || !_usesPerPageImages
            || _subscribed?.IsContinuousPageReading != true)
        {
            return;
        }

        _continuousPageUpdateQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _continuousPageUpdateQueued = false;
            UpdateContinuousVisiblePage();
        });
    }

    private void UpdateContinuousVisiblePage()
    {
        if (_subscribed is not ComicReaderViewModel viewModel
            || !viewModel.IsContinuousPageReading
            || !ContinuousPageViewport.IsLoaded
            || ContinuousPageViewport.ActualHeight <= 0)
        {
            return;
        }

        var candidates = new List<ContinuousPageBounds>(
            _continuousPageContainers.Count);
        foreach (KeyValuePair<Guid, FrameworkElement> pair in
                 _continuousPageContainers)
        {
            FrameworkElement container = pair.Value;
            if (!container.IsLoaded
                || container.ActualHeight <= 0
                || container.DataContext
                    is not ComicPageItemViewModel page
                || page.PageId != pair.Key)
            {
                continue;
            }

            double top;
            try
            {
                top = container
                    .TransformToVisual(ContinuousPageViewport)
                    .TransformPoint(new Point(0, 0))
                    .Y;
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            candidates.Add(new ContinuousPageBounds(
                pair.Key,
                top,
                container.ActualHeight));
        }

        Guid? primary = SelectContinuousPrimaryPage(
            candidates,
            ContinuousPageViewport.ActualHeight);
        if (primary is not Guid pageId)
        {
            return;
        }

        viewModel.SetContinuousVisiblePage(pageId);
        if (_continuousPageImages.TryGetValue(
                pageId,
                out Image? image)
            && IsContinuousPageImagePresentable(image))
        {
            viewModel.NotifyContinuousPageImageOpened(
                pageId,
                image.Source);
            _ = TryPublishContinuousBookmarkViewportOffset(
                viewModel,
                pageId,
                image);
        }
        QueueContinuousNavigationRestoreApplication();
    }

    private bool TryPublishContinuousBookmarkViewportOffset(
        ComicReaderViewModel viewModel,
        Guid pageId,
        Image image)
    {
        if (_continuousScrollIsIntermediate
            || _pendingContinuousNavigationRestore is not null
            || _applyingContinuousNavigationRestore)
        {
            return false;
        }

        EnsureContinuousScrollViewer();
        if (_continuousScrollViewer is not { } viewer
            || !viewer.IsLoaded
            || !TryGetContinuousImageContentBounds(
                image,
                viewer,
                out double contentLeft,
                out double contentTop,
                out double contentWidth,
                out double contentHeight)
            || !ReadingPageViewportPosition
                .TryNormalizeContinuousVisiblePageOffset(
                    contentLeft,
                    contentTop,
                    contentWidth,
                    contentHeight,
                    viewer.ViewportWidth,
                    viewer.ViewportHeight,
                    out double pageOffset))
        {
            return false;
        }

        return viewModel.NotifyContinuousBookmarkViewportOffset(
            viewModel.CurrentReadingPresentationGeneration,
            pageId,
            image.Source,
            pageOffset);
    }

    private bool IsContinuousPageImagePresentable(Image image)
    {
        if (_subscribed is null
            || !image.IsLoaded
            || image.Source is null
            || image.ActualWidth <= 0
            || image.ActualHeight <= 0
            || XamlRoot is not
                {
                    IsHostVisible: true,
                    Content: FrameworkElement root
                }
            || !IsEffectivelyVisible(image))
        {
            return false;
        }

        return HasVisiblePagePresentation(image, root);
    }

    internal static Guid? SelectContinuousPrimaryPage(
        IReadOnlyList<ContinuousPageBounds> pages,
        double viewportHeight)
    {
        if (viewportHeight <= 0 || pages.Count == 0)
        {
            return null;
        }

        double viewportCenter = viewportHeight / 2;
        ContinuousPageBounds? containingCenter = null;
        double containingOverlap = 0;
        ContinuousPageBounds? largestVisible = null;
        double largestOverlap = 0;
        foreach (ContinuousPageBounds page in pages)
        {
            double visibleTop = Math.Max(0, page.Top);
            double visibleBottom = Math.Min(
                viewportHeight,
                page.Top + page.Height);
            double overlap = visibleBottom - visibleTop;
            if (overlap <= 0)
            {
                continue;
            }

            if (overlap > largestOverlap)
            {
                largestOverlap = overlap;
                largestVisible = page;
            }
            if (viewportCenter >= page.Top
                && viewportCenter < page.Top + page.Height
                && overlap > containingOverlap)
            {
                containingOverlap = overlap;
                containingCenter = page;
            }
        }

        return containingCenter?.PageId
            ?? largestVisible?.PageId;
    }

    private void ScrollContinuousPageIntoView()
    {
        if (_subscribed is not ComicReaderViewModel viewModel
            || !viewModel.IsContinuousPageReading)
        {
            return;
        }

        ScrollContinuousPageIntoView(
            viewModel,
            viewModel.ContinuousScrollRequestVersion,
            viewModel.ContinuousNavigationTargetPageId
                ?? viewModel.CurrentPageId,
            viewModel.ContinuousNavigationTargetPageId is null
                ? 0
                : viewModel.ContinuousNavigationTargetPageOffset);
    }

    private void ScrollContinuousPageIntoView(
        ComicReaderViewModel viewModel,
        long requestVersion,
        Guid? targetPageId,
        double targetPageOffset)
    {
        if (!TryResolveQueuedContinuousNavigationRestore(
                _subscribed,
                viewModel,
                targetPageId,
                requestVersion,
                out Guid pageId))
        {
            if (ReferenceEquals(_subscribed, viewModel)
                && _pendingContinuousNavigationRestore is
                { } invalid
                && ReferenceEquals(invalid.ViewModel, viewModel))
            {
                _pendingContinuousNavigationRestore = null;
            }
            return;
        }

        ComicPageItemViewModel? target = viewModel.Pages
            .FirstOrDefault(page => page.PageId == pageId);
        if (target is null)
        {
            _pendingContinuousNavigationRestore = null;
            return;
        }

        double normalizedOffset =
            ReadingPageViewportPosition.ClampNormalized(
                targetPageOffset);
        if (_pendingContinuousNavigationRestore is not
            { } pending
            || !ReferenceEquals(pending.ViewModel, viewModel)
            || pending.RequestVersion != requestVersion
            || pending.PageId != pageId
            || !ReadingPageViewportPosition.PageOffsetReached(
                pending.PageOffset,
                normalizedOffset))
        {
            pending = new ContinuousNavigationRestore(
                viewModel,
                requestVersion,
                pageId,
                normalizedOffset);
            _pendingContinuousNavigationRestore = pending;
        }

        if (!pending.ScrollIntoViewRequested)
        {
            pending.ScrollIntoViewRequested = true;
            _observedContinuousScrollRequestVersion =
                requestVersion;
            ContinuousPageViewport.ScrollIntoView(
                target,
                ScrollIntoViewAlignment.Leading);
        }

        QueueContinuousNavigationRestoreApplication();
        RequestContinuousVisiblePageUpdate();
    }

    private void QueueContinuousNavigationRestoreApplication()
    {
        if (_pendingContinuousNavigationRestore is null
            || _continuousNavigationRestoreQueued
            || _applyingContinuousNavigationRestore)
        {
            return;
        }

        _continuousNavigationRestoreQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _continuousNavigationRestoreQueued = false;
            ApplyContinuousNavigationRestore();
        });
    }

    private void ApplyContinuousNavigationRestore()
    {
        if (_applyingContinuousNavigationRestore
            || _pendingContinuousNavigationRestore is not { } pending)
        {
            return;
        }
        if (!ReferenceEquals(_subscribed, pending.ViewModel)
            || !pending.ViewModel.IsContinuousPageReading
            || !pending.ViewModel.IsContinuousNavigationTargetCurrent(
                pending.PageId,
                pending.RequestVersion))
        {
            _pendingContinuousNavigationRestore = null;
            return;
        }

        ComicPageItemViewModel? target = pending.ViewModel.Pages
            .FirstOrDefault(page => page.PageId == pending.PageId);
        if (target is null)
        {
            FailContinuousNavigationRestore(pending);
            return;
        }

        if (target.ReadingImageUnavailable)
        {
            FailContinuousNavigationRestore(pending);
            return;
        }

        if (!_continuousPageContainers.TryGetValue(
                pending.PageId,
                out FrameworkElement? container)
            || !container.IsLoaded
            || container.DataContext is not ComicPageItemViewModel bound
            || bound.PageId != pending.PageId)
        {
            if (!pending.ScrollIntoViewRequested)
            {
                pending.ScrollIntoViewRequested = true;
                ContinuousPageViewport.ScrollIntoView(
                    target,
                    ScrollIntoViewAlignment.Leading);
            }
            return;
        }

        EnsureContinuousScrollViewer();
        if (_continuousScrollViewer is not { } viewer)
        {
            return;
        }

        if (!_continuousPageImages.TryGetValue(
                pending.PageId,
                out Image? image)
            || !IsContinuousPageImagePresentable(image)
            || image.Source is not BitmapSource bitmap
            || bitmap.PixelWidth <= 0
            || bitmap.PixelHeight <= 0)
        {
            return;
        }

        if (!TryGetContinuousImageContentBounds(
                image,
                viewer,
                out double contentTop,
                out double contentHeight)
            || !ReadingPageViewportPosition
                .TryResolveContinuousPageTarget(
                    contentTop,
                    contentHeight,
                    viewer.ViewportHeight,
                    viewer.VerticalOffset,
                    viewer.ScrollableHeight,
                    pending.PageOffset,
                    out double targetVerticalOffset,
                    out _))
        {
            FailContinuousNavigationRestore(pending);
            return;
        }

        _applyingContinuousNavigationRestore = true;
        try
        {
            _ = viewer.ChangeView(
                horizontalOffset: null,
                verticalOffset: targetVerticalOffset,
                zoomFactor: null,
                disableAnimation: true);
        }
        finally
        {
            _applyingContinuousNavigationRestore = false;
        }

        DispatcherQueue.TryEnqueue(
            () => VerifyContinuousNavigationRestore(pending));
    }

    private void VerifyContinuousNavigationRestore(
        ContinuousNavigationRestore pending)
    {
        if (!ReferenceEquals(
                _pendingContinuousNavigationRestore,
                pending)
            || !ReferenceEquals(_subscribed, pending.ViewModel)
            || !pending.ViewModel.IsContinuousNavigationTargetCurrent(
                pending.PageId,
                pending.RequestVersion)
            || _continuousScrollViewer is not { } viewer
            || !_continuousPageImages.TryGetValue(
                pending.PageId,
                out Image? image)
            || !IsContinuousPageImagePresentable(image)
            || !TryGetContinuousImageContentBounds(
                image,
                viewer,
                out double contentTop,
                out double contentHeight))
        {
            return;
        }

        double actual =
            ReadingPageViewportPosition.NormalizeContinuousPageOffset(
                contentTop,
                contentHeight,
                viewer.ViewportHeight);
        if (!ReadingPageViewportPosition.PageOffsetReached(
                actual,
                pending.PageOffset))
        {
            RetryContinuousNavigationRestore(pending);
            return;
        }

        _pendingContinuousNavigationRestore = null;
        _ = pending.ViewModel.CompleteContinuousNavigationTarget(
            pending.PageId,
            pending.RequestVersion,
            actual);
        RequestContinuousVisiblePageUpdate();
    }

    private void RetryContinuousNavigationRestore(
        ContinuousNavigationRestore pending)
    {
        if (!ReferenceEquals(
                _pendingContinuousNavigationRestore,
                pending))
        {
            return;
        }

        pending.Attempts++;
        if (pending.Attempts >= ReadingViewportRestoreAttemptLimit)
        {
            FailContinuousNavigationRestore(pending);
            return;
        }

        _ = RetryContinuousNavigationRestoreAfterDelayAsync(
            pending);
    }

    private async Task RetryContinuousNavigationRestoreAfterDelayAsync(
        ContinuousNavigationRestore pending)
    {
        await Task.Delay(50);
        if (!ReferenceEquals(
                _pendingContinuousNavigationRestore,
                pending)
            || !ReferenceEquals(_subscribed, pending.ViewModel)
            || !pending.ViewModel.IsContinuousNavigationTargetCurrent(
                pending.PageId,
                pending.RequestVersion))
        {
            return;
        }

        DispatcherQueue.TryEnqueue(
            QueueContinuousNavigationRestoreApplication);
    }

    private void FailContinuousNavigationRestore(
        ContinuousNavigationRestore pending)
    {
        if (!ReferenceEquals(
                _pendingContinuousNavigationRestore,
                pending))
        {
            return;
        }

        _pendingContinuousNavigationRestore = null;
        _ = pending.ViewModel.FailContinuousNavigationTarget(
            pending.PageId,
            pending.RequestVersion);
    }

    private void OnContinuousScrollViewportUserInput(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        _subscribed?.InvalidateContinuousBookmarkViewportOffset();
        CancelContinuousNavigationRestoreFromUser();
    }

    private void CancelContinuousNavigationRestoreFromUser(
        VirtualKey? key = null)
    {
        _subscribed?.InvalidateContinuousBookmarkViewportOffset();
        ContinuousNavigationRestore? pending =
            _pendingContinuousNavigationRestore;
        if (pending is not null
            && ReferenceEquals(_subscribed, pending.ViewModel))
        {
            _pendingContinuousNavigationRestore = null;
        }

        if (_subscribed is not ComicReaderViewModel viewModel
            || !viewModel.IsContinuousPageReading)
        {
            return;
        }

        bool publishedTargetCancelled = key is { } cancellationKey
            ? CancelPublishedContinuousNavigationForKeyboardGesture(
                viewModel,
                cancellationKey)
            : viewModel.CancelLatestContinuousNavigationTarget();
        if (publishedTargetCancelled)
        {
            return;
        }
        if (pending is not null
            && ReferenceEquals(pending.ViewModel, viewModel))
        {
            _ = viewModel.CancelContinuousNavigationTarget(
                pending.PageId,
                pending.RequestVersion);
        }
    }

    private static bool TryGetContinuousImageContentBounds(
        Image image,
        ScrollViewer viewport,
        out double contentTop,
        out double contentHeight) =>
        TryGetContinuousImageContentBounds(
            image,
            viewport,
            out _,
            out contentTop,
            out _,
            out contentHeight);

    private static bool TryGetContinuousImageContentBounds(
        Image image,
        ScrollViewer viewport,
        out double contentLeft,
        out double contentTop,
        out double contentWidth,
        out double contentHeight)
    {
        contentLeft = 0;
        contentTop = 0;
        contentWidth = 0;
        contentHeight = 0;
        if (image.Source is not BitmapSource
            {
                PixelWidth: > 0,
                PixelHeight: > 0
            } bitmap)
        {
            return false;
        }

        Point origin;
        try
        {
            origin = image
                .TransformToVisual(viewport)
                .TransformPoint(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        return ReadingPageViewportPosition
            .TryGetUniformContentBounds(
                origin.X,
                origin.Y,
                image.ActualWidth,
                image.ActualHeight,
                bitmap.PixelWidth,
                bitmap.PixelHeight,
                out contentLeft,
                out contentTop,
                out contentWidth,
                out contentHeight);
    }

    private Image CreatePrimaryPageImage(
        ImageSource source,
        long generation)
    {
        var image = new Image
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stretch = Stretch.Uniform
        };
        AutomationProperties.SetAutomationId(
            image,
            "ComicReaderPageImage");
        AutomationProperties.SetName(
            image,
            AutomationProperties.GetName(PageImage));
        var presentation = new PageImagePresentation(
            image,
            source,
            generation);
        _activePagePresentation = presentation;
        _activePageImage = image;
        _activeManagedPageImage = source;
        CapturePendingReadingViewportTarget(presentation);
        PageViewport.LayoutUpdated += OnPageViewportLayoutUpdated;
        image.ImageOpened += OnPerPageImageOpened;
        image.ImageFailed += OnPerPageImageFailed;
        image.Loaded += OnPerPageImageLoaded;
        image.SizeChanged += OnPerPageImageSizeChanged;
        image.EffectiveViewportChanged +=
            OnPerPageImageEffectiveViewportChanged;
        return image;
    }

    private Image CreateCompanionPageImage(ImageSource source)
    {
        var image = new Image
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stretch = Stretch.Uniform
        };
        AutomationProperties.SetAutomationId(
            image,
            "ComicReaderCompanionPageImage");
        string companionName =
            _subscribed?.CompanionPageAccessibleName ?? string.Empty;
        string primaryName = AutomationProperties.GetName(PageImage);
        AutomationProperties.SetName(
            image,
            string.IsNullOrEmpty(companionName)
                ? string.IsNullOrEmpty(primaryName)
                    ? "Comic companion page"
                    : $"{primaryName} (companion)"
                : companionName);
        image.ImageOpened += OnCompanionPageImageOpened;
        image.ImageFailed += OnCompanionPageImageFailed;
        image.Loaded += OnCompanionPageImageLoaded;
        image.SizeChanged += OnCompanionPageImageSizeChanged;
        _ = source;
        return image;
    }

    private void SetPageImageColumns(
        bool hasCompanion,
        bool equalWidth = false)
    {
        int columnCount = hasCompanion ? 2 : 1;
        GridLength primaryWidth = equalWidth && hasCompanion
            ? new GridLength(1, GridUnitType.Star)
            : GridLength.Auto;
        bool unchanged =
            PerPageImageHost.ColumnDefinitions.Count == columnCount
            && PerPageImageHost.ColumnSpacing
                == (hasCompanion ? ComicPageFitWidthLayout.PairGap : 0)
            && PerPageImageHost.ColumnDefinitions[0].Width.GridUnitType
                == primaryWidth.GridUnitType
            && PerPageImageHost.ColumnDefinitions[0].Width.Value
                == primaryWidth.Value
            && (!hasCompanion
                || (PerPageImageHost.ColumnDefinitions[1].Width.GridUnitType
                        == primaryWidth.GridUnitType
                    && PerPageImageHost.ColumnDefinitions[1].Width.Value
                        == primaryWidth.Value));
        if (unchanged)
        {
            return;
        }

        PerPageImageHost.ColumnDefinitions.Clear();
        PerPageImageHost.ColumnDefinitions.Add(
            new ColumnDefinition
            {
                Width = primaryWidth
            });
        if (hasCompanion)
        {
            PerPageImageHost.ColumnDefinitions.Add(
                new ColumnDefinition
                {
                    Width = primaryWidth
                });
        }

        PerPageImageHost.ColumnSpacing = hasCompanion
            ? ComicPageFitWidthLayout.PairGap
            : 0;
    }

    internal static int ResolvePageColumn(
        ComicReadingDirection direction,
        bool isPrimary,
        bool hasCompanion)
    {
        if (!hasCompanion)
        {
            return 0;
        }

        if (direction == ComicReadingDirection.RightToLeft)
        {
            return isPrimary ? 1 : 0;
        }

        return isPrimary ? 0 : 1;
    }

    private void ResetPerPageImages()
    {
        ClearPendingReadingViewportRestore();
        if (_activePagePresentation is { } presentation)
        {
            UnsubscribePageImagePresentation(presentation);
            _activePagePresentation = null;
        }

        if (_activeCompanionPageImage is { } companion)
        {
            UnsubscribeCompanionPageImage(companion);
        }

        PerPageImageHost.Children.Clear();
        PerPageImageHost.ColumnDefinitions.Clear();
        PerPageImageHost.ColumnSpacing = 0;
        _activePageImage = PageImage;
        _activeManagedPageImage = null;
        _activeCompanionPageImage = null;
        _activeManagedCompanionPageImage = null;
    }

    private bool FitPageToViewport()
    {
        double borderWidth =
            PageImageFrame.BorderThickness.Left
            + PageImageFrame.BorderThickness.Right;
        if (_fitWidthReading
            && _subscribed is { } fitWidthViewModel
            && (fitWidthViewModel.IsSinglePageReading
                || fitWidthViewModel.IsDoublePageReading))
        {
            bool primaryReady = TryGetBitmapPixelSize(
                _activeManagedPageImage,
                out double mainPixelWidth,
                out double mainPixelHeight);
            if (!primaryReady)
            {
                ApplyPageColumnLayout(
                    hasCompanion: false,
                    equalWidth: false);
                return SetPageImageDisplaySize(1, 1);
            }

            bool includeCompanion =
                fitWidthViewModel.IsDoublePageReading
                && _activeCompanionPageImage is not null;
            bool companionReady = TryGetBitmapPixelSize(
                _activeManagedCompanionPageImage,
                out double companionPixelWidth,
                out double companionPixelHeight);
            includeCompanion &= companionReady;

            if (!ComicPageFitWidthLayout.TryCalculate(
                    GetFitWidthViewportWidth(),
                    borderWidth,
                    mainPixelWidth,
                    mainPixelHeight,
                    companionPixelWidth,
                    companionPixelHeight,
                    includeCompanion,
                    out ComicPageFitWidthLayoutResult layout))
            {
                ApplyPageColumnLayout(
                    hasCompanion: false,
                    equalWidth: false);
                return SetPageImageDisplaySize(1, 1);
            }

            ApplyPageColumnLayout(
                layout.HasCompanion,
                equalWidth: layout.HasCompanion);
            SetFitWidthPresentation(enabled: true);
            if (layout.Companion is not { } companion)
            {
                return SetPageImageDisplaySize(
                    layout.Primary.Width,
                    layout.Primary.Height);
            }

            return SetDoublePageDisplaySize(
                layout.Primary.Width,
                layout.Primary.Height,
                companion.Width,
                companion.Height,
                ComicPageFitWidthLayout.PairGap);
        }

        double availableWidth = Math.Max(
            1,
            PageViewport.ActualWidth - borderWidth);
        double availableHeight = Math.Max(
            1,
            PageViewport.ActualHeight - 2);
        SetFitWidthPresentation(enabled: false);
        if (_activeManagedCompanionPageImage is { } companionSource
            && _activeCompanionPageImage is not null)
        {
            (double mainPixelWidth, double mainPixelHeight) =
                BitmapPixelSize(_activeManagedPageImage);
            (double companionPixelWidth, double companionPixelHeight) =
                BitmapPixelSize(companionSource);
            double columnWidth = Math.Max(
                1,
                (availableWidth - ComicPageFitWidthLayout.PairGap) / 2);
            double mainScale = Math.Min(
                columnWidth / mainPixelWidth,
                availableHeight / mainPixelHeight);
            double companionScale = Math.Min(
                columnWidth / companionPixelWidth,
                availableHeight / companionPixelHeight);
            ApplyPageColumnLayout(
                hasCompanion: true,
                equalWidth: false);
            return SetDoublePageDisplaySize(
                Math.Max(1, mainPixelWidth * mainScale),
                Math.Max(1, mainPixelHeight * mainScale),
                Math.Max(1, companionPixelWidth * companionScale),
                Math.Max(1, companionPixelHeight * companionScale),
                ComicPageFitWidthLayout.PairGap);
        }

        ApplyPageColumnLayout(
            hasCompanion: false,
            equalWidth: false);
        if (_activeManagedPageImage is BitmapSource bitmap
            && bitmap.PixelWidth > 0
            && bitmap.PixelHeight > 0)
        {
            double scale = Math.Min(
                availableWidth / bitmap.PixelWidth,
                availableHeight / bitmap.PixelHeight);
            return SetPageImageDisplaySize(
                Math.Max(1, bitmap.PixelWidth * scale),
                Math.Max(1, bitmap.PixelHeight * scale));
        }

        return SetPageImageDisplaySize(1, 1);
    }

    private double GetFitWidthViewportWidth()
    {
        double viewportWidth = PageViewport.ViewportWidth;
        return double.IsFinite(viewportWidth) && viewportWidth > 0
            ? viewportWidth
            : PageViewport.ActualWidth;
    }

    private void ApplyPageColumnLayout(
        bool hasCompanion,
        bool equalWidth)
    {
        SetPageImageColumns(hasCompanion, equalWidth);
        Grid.SetColumn(
            _activePageImage,
            ResolvePageColumn(
                _subscribed?.ReadingDirection
                    ?? ComicReadingDirection.LeftToRight,
                isPrimary: true,
                hasCompanion));
        if (_activeCompanionPageImage is not { } companion)
        {
            return;
        }

        companion.Visibility = hasCompanion
            ? Visibility.Visible
            : Visibility.Collapsed;
        Grid.SetColumn(
            companion,
            ResolvePageColumn(
                _subscribed?.ReadingDirection
                    ?? ComicReadingDirection.LeftToRight,
                isPrimary: false,
                hasCompanion));
    }

    private static (double Width, double Height) BitmapPixelSize(
        ImageSource? source) =>
        source is BitmapSource
        {
            PixelWidth: > 0,
            PixelHeight: > 0
        } bitmap
            ? (bitmap.PixelWidth, bitmap.PixelHeight)
            : (1, 1);

    private static bool TryGetBitmapPixelSize(
        ImageSource? source,
        out double width,
        out double height)
    {
        if (source is BitmapSource
            {
                PixelWidth: > 0,
                PixelHeight: > 0
            } bitmap
            && double.IsFinite(bitmap.PixelWidth)
            && double.IsFinite(bitmap.PixelHeight))
        {
            width = bitmap.PixelWidth;
            height = bitmap.PixelHeight;
            return true;
        }

        width = 0;
        height = 0;
        return false;
    }

    private bool SetPageImageDisplaySize(double width, double height)
    {
        bool changed = PageImageFrame.Width != width + 2
            || PageImageFrame.Height != height + 2
            || _activePageImage.Width != width
            || _activePageImage.Height != height;
        if (changed)
        {
            PageImageFrame.Width = width + 2;
            PageImageFrame.Height = height + 2;
            _activePageImage.Width = width;
            _activePageImage.Height = height;
        }

        return changed;
    }

    private bool SetDoublePageDisplaySize(
        double mainWidth,
        double mainHeight,
        double companionWidth,
        double companionHeight,
        double gap)
    {
        Image? companion = _activeCompanionPageImage;
        if (companion is null)
        {
            return SetPageImageDisplaySize(mainWidth, mainHeight);
        }

        double frameWidth =
            mainWidth + companionWidth + gap + 2;
        double frameHeight =
            Math.Max(mainHeight, companionHeight) + 2;
        bool changed = PageImageFrame.Width != frameWidth
            || PageImageFrame.Height != frameHeight
            || _activePageImage.Width != mainWidth
            || _activePageImage.Height != mainHeight
            || companion.Width != companionWidth
            || companion.Height != companionHeight;
        if (changed)
        {
            PageImageFrame.Width = frameWidth;
            PageImageFrame.Height = frameHeight;
            _activePageImage.Width = mainWidth;
            _activePageImage.Height = mainHeight;
            companion.Width = companionWidth;
            companion.Height = companionHeight;
        }

        return changed;
    }

    private void OnPageViewportSizeChanged(
        object sender,
        SizeChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        bool pagedReading = _usesPerPageImages
            && _subscribed is
            {
                IsSinglePageReading: true
            } or
            {
                IsDoublePageReading: true
            };
        bool presentationConfirmed =
            _activePagePresentation is
            {
                Confirmed: true,
                Failed: false
            };
        if (IsPagedResizeProtected(
                _fitWidthReading,
                pagedReading,
                presentationConfirmed,
                _pendingReadingViewportRestore is not null))
        {
            _ = FitPageToViewport();
        }
        else
        {
            ApplyZoom();
        }
    }

    private void OnPageImageOpened(object sender, RoutedEventArgs args)
    {
        Image image = (Image)sender;
        _ = args;
        if (_usesPerPageImages
            || !ReferenceEquals(image, _activePageImage))
        {
            return;
        }

        FitPageToViewport();
        if (_activeManagedPageImage is { } source)
        {
            _subscribed?.NotifyPageImageOpened(
                _subscribed.CurrentReadingPresentationGeneration,
                source);
        }
    }

    private void OnPerPageImageOpened(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (!_usesPerPageImages
            || sender is not Image image
            || !ReferenceEquals(image, _activePageImage))
        {
            return;
        }

        if (_activePagePresentation is { } presentation
            && ReferenceEquals(presentation.Image, image))
        {
            EnsurePagePresentationXamlRootSubscription(presentation);
        }

        if (!FitPageToViewport())
        {
            RequestPagePresentationConfirmation();
        }
    }

    private void OnPerPageImageLoaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (_usesPerPageImages
            && ReferenceEquals(sender, _activePageImage))
        {
            if (_activePagePresentation is { } presentation
                && ReferenceEquals(presentation.Image, sender))
            {
                EnsurePagePresentationXamlRootSubscription(presentation);
            }

            if (!FitPageToViewport())
            {
                RequestPagePresentationConfirmation();
            }
        }
    }

    private void OnPerPageImageSizeChanged(
        object sender,
        SizeChangedEventArgs args)
    {
        _ = args;
        if (_usesPerPageImages
            && ReferenceEquals(sender, _activePageImage))
        {
            RequestPagePresentationConfirmation();
        }
    }

    private void OnPerPageImageEffectiveViewportChanged(
        FrameworkElement sender,
        EffectiveViewportChangedEventArgs args)
    {
        _ = args;
        if (_activePagePresentation is not { } presentation
            || !ReferenceEquals(sender, presentation.Image)
            || !ReferenceEquals(presentation.Image, _activePageImage))
        {
            return;
        }

        RequestPagePresentationConfirmation();
    }

    private void OnPagePresentationXamlRootChanged(
        XamlRoot sender,
        XamlRootChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_activePagePresentation is
            { Confirmed: false, Failed: false })
        {
            RequestPagePresentationConfirmation();
        }
    }

    private void OnPerPageImageFailed(
        object sender,
        ExceptionRoutedEventArgs args)
    {
        _ = args;
        if (_subscribed is not ComicReaderViewModel viewModel
            || _activePagePresentation is not
                { Confirmed: false, Failed: false } presentation
            || sender is not Image image
            || !ReferenceEquals(image, presentation.Image)
            || !ReferenceEquals(image, _activePageImage)
            || !ReferenceEquals(
                viewModel.CurrentPageImage,
                presentation.ManagedSource)
            || viewModel.CurrentReadingPresentationGeneration
                != presentation.Generation)
        {
            return;
        }

        presentation.Failed = true;
        UnsubscribePageImagePresentation(presentation);
        viewModel.NotifyPagePresentationFailed(
            presentation.Generation,
            presentation.ManagedSource);
    }

    private void OnCompanionPageImageOpened(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (!IsActiveCompanionPageImage(sender))
        {
            return;
        }

        if (!FitPageToViewport())
        {
            RequestPagePresentationConfirmation();
        }
    }

    private void OnCompanionPageImageLoaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (IsActiveCompanionPageImage(sender))
        {
            _ = FitPageToViewport();
        }
    }

    private void OnCompanionPageImageSizeChanged(
        object sender,
        SizeChangedEventArgs args)
    {
        _ = args;
        if (IsActiveCompanionPageImage(sender))
        {
            RequestPagePresentationConfirmation();
        }
    }

    private void OnCompanionPageImageFailed(
        object sender,
        ExceptionRoutedEventArgs args)
    {
        _ = args;
        if (_subscribed is not ComicReaderViewModel viewModel
            || !IsActiveCompanionPageImage(sender)
            || _activeManagedCompanionPageImage is not { } managedSource)
        {
            return;
        }

        RemoveCompanionPageImageVisual();
        viewModel.NotifyCompanionPagePresentationFailed(managedSource);
        if (!FitPageToViewport())
        {
            RequestPagePresentationConfirmation();
        }
    }

    private bool IsActiveCompanionPageImage(object sender) =>
        _usesPerPageImages
        && sender is Image image
        && ReferenceEquals(image, _activeCompanionPageImage)
        && _activeManagedCompanionPageImage is not null;

    private void OnPageViewportLayoutUpdated(
        object? sender,
        object args)
    {
        _ = sender;
        _ = args;
        RequestPagePresentationConfirmation();
    }

    private void RequestPagePresentationConfirmation()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            TryConfirmPagePresentation();
        }
        else
        {
            DispatcherQueue.TryEnqueue(
                TryConfirmPagePresentation);
        }
    }

    private void TryConfirmPagePresentation()
    {
        if (_subscribed is not ComicReaderViewModel viewModel
            || !_usesPerPageImages
            || _activePagePresentation is not
                { Confirmed: false, Failed: false } presentation
            || !ReferenceEquals(presentation.Image, _activePageImage)
            || !ReferenceEquals(
                viewModel.CurrentPageImage,
                presentation.ManagedSource)
            || viewModel.CurrentReadingPresentationGeneration
                != presentation.Generation)
        {
            return;
        }

        EnsurePagePresentationXamlRootSubscription(presentation);
        if (presentation.Image.XamlRoot is not
                { IsHostVisible: true } imageRoot
            || imageRoot.Content is not FrameworkElement root)
        {
            return;
        }

        bool bitmapReady = presentation.ManagedSource is BitmapSource
        {
            PixelWidth: > 0,
            PixelHeight: > 0
        };
        bool imageBoundsReady = presentation.Image.ActualWidth > 0
            && presentation.Image.ActualHeight > 0;
        bool viewportReady = PageViewport.IsLoaded
            && PageViewport.ActualWidth > 0
            && PageViewport.ActualHeight > 0;
        if (!IsPagePresentationDisplayEligible(
                bitmapReady,
                presentation.Image.IsLoaded,
                imageRoot.IsHostVisible,
                IsEffectivelyVisible(presentation.Image),
                PageImageFrame.Visibility == Visibility.Visible,
                viewportReady,
                imageBoundsReady,
                HasVisiblePagePresentation(presentation.Image, root)))
        {
            return;
        }

        presentation.Confirmed = true;
        UnsubscribePageImagePresentation(presentation);
        viewModel.NotifyPageImageOpened(
            presentation.Generation,
            presentation.ManagedSource);
        if (_pendingReadingViewportRestore is { } target
            && target.Matches(
                presentation,
                viewModel.CurrentPageId))
        {
            PageViewport.LayoutUpdated -= OnPendingReadingViewportLayoutUpdated;
            PageViewport.LayoutUpdated += OnPendingReadingViewportLayoutUpdated;
            ApplyPendingReadingViewportRestore(
                presentation,
                target);
        }
        else
        {
            PublishReadingPageViewportOffset(
                presentation,
                settled: true);
        }
    }

    private void CapturePendingReadingViewportTarget(
        PageImagePresentation presentation)
    {
        ClearPendingReadingViewportRestore();
        if (_subscribed is not ComicReaderViewModel viewModel
            || viewModel.CurrentPageId is not Guid pageId
            || !viewModel.TryGetReadingViewportTarget(
                presentation.Generation,
                presentation.ManagedSource,
                out double pageOffset))
        {
            return;
        }

        _pendingReadingViewportRestore = new ReadingViewportRestore(
            pageId,
            presentation.Generation,
            presentation.ManagedSource,
            pageOffset);
    }

    private bool TryGetPendingReadingViewportTarget(
        out double pageOffset)
    {
        pageOffset = 0;
        if (_subscribed is not ComicReaderViewModel viewModel
            || _activePagePresentation is not { } presentation
            || _pendingReadingViewportRestore is not { } target
            || !target.Matches(
                presentation,
                viewModel.CurrentPageId))
        {
            return false;
        }

        pageOffset = target.PageOffset;
        return true;
    }

    private void OnPendingReadingViewportLayoutUpdated(
        object? sender,
        object args)
    {
        _ = sender;
        _ = args;
        if (_activePagePresentation is { } presentation
            && _pendingReadingViewportRestore is { } target)
        {
            ApplyPendingReadingViewportRestore(
                presentation,
                target);
        }
    }

    private void OnPageViewportViewChanged(
        object? sender,
        ScrollViewerViewChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_activePagePresentation is not
            {
                Confirmed: true,
                Failed: false
            } presentation)
        {
            return;
        }

        SynchronizeNativeZoomFactor();
        if (_pendingReadingViewportRestore is not { } target
            || !target.Matches(
                presentation,
                _subscribed?.CurrentPageId))
        {
            PublishReadingPageViewportOffset(
                presentation,
                settled: !args.IsIntermediate);
            return;
        }

        PublishReadingPageViewportOffset(
            presentation,
            settled: false);
        double actual = ReadingPageViewportPosition.Normalize(
            PageViewport.VerticalOffset,
            PageViewport.ScrollableHeight);
        if (Math.Abs(actual - target.PageOffset)
            <= ReadingViewportRestoreTolerance)
        {
            CompletePendingReadingViewportRestore(
                presentation,
                target);
        }
    }

    private void OnPageViewportUserInput(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        Interlocked.Increment(ref _zoomApplyRequestVersion);
        ClearPendingReadingViewportRestore();
    }

    private void OnPageViewportUserKeyInput(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        if (args.Key is
                VirtualKey.Up
                or VirtualKey.Down
                or VirtualKey.PageUp
                or VirtualKey.PageDown
                or VirtualKey.Home
                or VirtualKey.End)
        {
            Interlocked.Increment(ref _zoomApplyRequestVersion);
            ClearPendingReadingViewportRestore();
        }
    }

    private void ApplyPendingReadingViewportRestore(
        PageImagePresentation presentation,
        ReadingViewportRestore target)
    {
        if (_applyingReadingViewportRestore)
        {
            return;
        }

        _applyingReadingViewportRestore = true;
        try
        {
            ApplyPendingReadingViewportRestoreCore(
                presentation,
                target);
        }
        finally
        {
            _applyingReadingViewportRestore = false;
        }
    }

    private void ApplyPendingReadingViewportRestoreCore(
        PageImagePresentation presentation,
        ReadingViewportRestore target)
    {
        if (_subscribed is not ComicReaderViewModel viewModel
            || !presentation.Confirmed
            || presentation.Failed
            || !target.Matches(
                presentation,
                viewModel.CurrentPageId))
        {
            return;
        }

        if (ReadingPageViewportPosition.ShouldEnableFitWidthForRestore(
            target.PageOffset,
            PageViewport.ScrollableHeight,
            _fitWidthReading))
        {
            EnableFitWidthForReadingPositionRestore();
        }

        if (target.PageOffset > ReadingViewportRestoreTolerance
            && !ReadingPageViewportPosition.IsScrollable(
                PageViewport.ScrollableHeight))
        {
            target.Attempts++;
            if (target.Attempts
                >= ReadingViewportRestoreAttemptLimit)
            {
                FailPendingReadingViewportRestore(
                    presentation,
                    target);
            }
            return;
        }

        double targetVerticalOffset =
            ReadingPageViewportPosition.ToVerticalOffset(
                target.PageOffset,
                PageViewport.ScrollableHeight);
        double current = ReadingPageViewportPosition.Normalize(
            PageViewport.VerticalOffset,
            PageViewport.ScrollableHeight);
        if (Math.Abs(current - target.PageOffset)
            <= ReadingViewportRestoreTolerance)
        {
            CompletePendingReadingViewportRestore(
                presentation,
                target);
            return;
        }

        bool accepted = PageViewport.ChangeView(
            horizontalOffset: 0,
            verticalOffset: targetVerticalOffset,
            zoomFactor: null,
            disableAnimation: true);
        PublishReadingPageViewportOffset(
            presentation,
            settled: false);
        current = ReadingPageViewportPosition.Normalize(
            PageViewport.VerticalOffset,
            PageViewport.ScrollableHeight);
        if (accepted
            && Math.Abs(current - target.PageOffset)
                <= ReadingViewportRestoreTolerance)
        {
            CompletePendingReadingViewportRestore(
                presentation,
                target);
            return;
        }

        target.Attempts++;
        if (target.Attempts >= ReadingViewportRestoreAttemptLimit)
        {
            FailPendingReadingViewportRestore(
                presentation,
                target);
        }
        else
        {
            DispatcherQueue.TryEnqueue(
                () =>
                {
                    if (_activePagePresentation is { } active
                        && ReferenceEquals(
                            _pendingReadingViewportRestore,
                            target))
                    {
                        ApplyPendingReadingViewportRestore(
                            active,
                            target);
                    }
                });
        }
    }

    private void EnableFitWidthForReadingPositionRestore()
    {
        if (_fitWidthReading
            || _subscribed?.IsSinglePageReading != true)
        {
            return;
        }

        Interlocked.Increment(ref _zoomApplyRequestVersion);
        _fitWidthReading = true;
        _zoomBeforeFitWidth =
            CaptureFitWidthRestoreZoom(_subscribed);
        PagedZoomSlider.IsEnabled = false;
        SetFitWidthPresentation(enabled: true);
        SetFitWidthToggle(true);
        _subscribed.ZoomFactor = 1;
        ApplyZoom();
    }

    private void PublishReadingPageViewportOffset(
        PageImagePresentation presentation,
        bool settled)
    {
        if (_subscribed is not ComicReaderViewModel viewModel
            || !presentation.Confirmed
            || presentation.Failed
            || !viewModel.IsSinglePageReading
            || !ReferenceEquals(
                viewModel.CurrentPageImage,
                presentation.ManagedSource)
            || viewModel.CurrentReadingPresentationGeneration
                != presentation.Generation)
        {
            return;
        }

        double pageOffset = ReadingPageViewportPosition.Normalize(
            PageViewport.VerticalOffset,
            PageViewport.ScrollableHeight);
        viewModel.NotifyReadingPageViewportOffset(
            presentation.Generation,
            presentation.ManagedSource,
            pageOffset,
            settled);
    }

    private void CompletePendingReadingViewportRestore(
        PageImagePresentation presentation,
        ReadingViewportRestore target)
    {
        if (!ReferenceEquals(_pendingReadingViewportRestore, target))
        {
            return;
        }

        PublishReadingPageViewportOffset(
            presentation,
            settled: true);
        ClearPendingReadingViewportRestore();
    }

    private void FailPendingReadingViewportRestore(
        PageImagePresentation presentation,
        ReadingViewportRestore target)
    {
        if (!ReferenceEquals(_pendingReadingViewportRestore, target))
        {
            return;
        }

        PublishReadingPageViewportOffset(
            presentation,
            settled: false);
        ClearPendingReadingViewportRestore();
        if (_subscribed is ComicReaderViewModel viewModel)
        {
            viewModel.NotifyReadingPageViewportTargetFailed(
                presentation.Generation,
                presentation.ManagedSource);
        }
    }

    private void ClearPendingReadingViewportRestore()
    {
        Interlocked.Increment(ref _readingViewportIntentVersion);
        PageViewport.LayoutUpdated -= OnPendingReadingViewportLayoutUpdated;
        _pendingReadingViewportRestore = null;
    }

    private void UnsubscribePageImagePresentation(
        PageImagePresentation presentation)
    {
        PageViewport.LayoutUpdated -= OnPageViewportLayoutUpdated;
        if (presentation.XamlRoot is { } xamlRoot
            && presentation.XamlRootSubscribed)
        {
            xamlRoot.Changed -= OnPagePresentationXamlRootChanged;
        }

        presentation.XamlRoot = null;
        presentation.XamlRootSubscribed = false;
        presentation.Image.ImageOpened -= OnPerPageImageOpened;
        presentation.Image.ImageFailed -= OnPerPageImageFailed;
        presentation.Image.Loaded -= OnPerPageImageLoaded;
        presentation.Image.SizeChanged -= OnPerPageImageSizeChanged;
        presentation.Image.EffectiveViewportChanged -=
            OnPerPageImageEffectiveViewportChanged;
    }

    private void UnsubscribeCompanionPageImage(Image image)
    {
        image.ImageOpened -= OnCompanionPageImageOpened;
        image.ImageFailed -= OnCompanionPageImageFailed;
        image.Loaded -= OnCompanionPageImageLoaded;
        image.SizeChanged -= OnCompanionPageImageSizeChanged;
    }

    private void EnsurePagePresentationXamlRootSubscription(
        PageImagePresentation presentation)
    {
        if (presentation.XamlRootSubscribed
            || presentation.Image.XamlRoot is not { } xamlRoot)
        {
            return;
        }

        presentation.XamlRoot = xamlRoot;
        presentation.XamlRootSubscribed = true;
        xamlRoot.Changed += OnPagePresentationXamlRootChanged;
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is FrameworkElement frameworkElement
                && (!frameworkElement.IsLoaded
                    || frameworkElement.Visibility
                        != Visibility.Visible
                    || frameworkElement.Opacity <= 0))
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    internal static bool IsPagePresentationDisplayEligible(
        bool bitmapHasPositiveSize,
        bool imageIsLoaded,
        bool hostIsVisible,
        bool effectivelyVisible,
        bool pageFrameIsVisible,
        bool viewportIsLoadedWithPositiveSize,
        bool imageHasPositiveBounds,
        bool hasPositiveViewportIntersection) =>
        bitmapHasPositiveSize
        && imageIsLoaded
        && hostIsVisible
        && effectivelyVisible
        && pageFrameIsVisible
        && viewportIsLoadedWithPositiveSize
        && imageHasPositiveBounds
        && hasPositiveViewportIntersection;

    private bool HasVisiblePagePresentation(
        Image image,
        FrameworkElement root)
    {
        if (image.ActualWidth <= 0
            || image.ActualHeight <= 0
            || root.ActualWidth <= 0
            || root.ActualHeight <= 0
            || !IsSameOrVisualDescendant(image, this)
            || !IsSameOrVisualDescendant(image, root))
        {
            return false;
        }

        Rect visible;
        try
        {
            visible = TransformedBoundsInRoot(image, root);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        visible = IntersectRects(
            visible,
            new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        if (visible.Width <= 0 || visible.Height <= 0)
        {
            return false;
        }

        bool hasScrollContentPresenter = false;
        for (DependencyObject? current =
                 VisualTreeHelper.GetParent(image);
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is not ScrollContentPresenter presenter)
            {
                continue;
            }

            hasScrollContentPresenter = true;
            if (!presenter.IsLoaded
                || !IsEffectivelyVisible(presenter, root))
            {
                return false;
            }

            Rect presenterBounds;
            try
            {
                presenterBounds = TransformedBoundsInRoot(
                    presenter,
                    root);
            }
            catch (InvalidOperationException)
            {
                return false;
            }

            visible = IntersectRects(visible, presenterBounds);
            if (visible.Width <= 0 || visible.Height <= 0)
            {
                return false;
            }
        }

        return hasScrollContentPresenter;
    }

    private static Rect TransformedBoundsInRoot(
        FrameworkElement element,
        UIElement root) =>
        element
            .TransformToVisual(root)
            .TransformBounds(new Rect(
                0,
                0,
                element.ActualWidth,
                element.ActualHeight));

    private void OnPageSelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_subscribed is null)
        {
            return;
        }

        if (_syncingPageSelection)
        {
            return;
        }

        if (_pageDrag is { IsActive: true } activeDrag)
        {
            ComicPageItemViewModel[] dragPages = activeDrag.DragPages;
            ComicPageItemViewModel anchor = activeDrag.PressedPage;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(_pageDrag, activeDrag)
                    && activeDrag.IsActive
                    && IsPageDragContextCurrent(activeDrag))
                {
                    ApplyPageSelection(dragPages, anchor);
                }
            });
            return;
        }

        ComicPageItemViewModel[] selected = PageList.SelectedItems
            .OfType<ComicPageItemViewModel>()
            .ToArray();
        _subscribed.SetSelectedPages(
            selected,
            PageList.SelectedItem as ComicPageItemViewModel);
        ResumeSelectedThumbnailRequests();
    }

    private void SyncPageListSelection()
    {
        if (_subscribed is null
            || _syncingPageSelection)
        {
            return;
        }

        _syncingPageSelection = true;
        try
        {
            HashSet<ComicPageItemViewModel> selected =
                _subscribed.SelectedPages.ToHashSet();
            ComicPageItemViewModel[] selectedPages = _subscribed.Pages
                .Where(selected.Contains)
                .ToArray();
            ComicPageItemViewModel? primary =
                _subscribed.SelectedPage is { } selectedPrimary
                && selected.Contains(selectedPrimary)
                    ? selectedPrimary
                    : selectedPages.FirstOrDefault();
            ApplyPageListSelectionProjection(selectedPages, primary);
        }
        finally
        {
            _syncingPageSelection = false;
        }
    }

    private void ApplyPageListSelectionProjection(
        IReadOnlyList<ComicPageItemViewModel> selectedPages,
        ComicPageItemViewModel? primary)
    {
        ComicPageItemViewModel[] pageListOrder =
            PageListSelectionOrder(selectedPages, primary);

        // Selector publishes the first item in its SelectedItems selection
        // order as SelectedItem. Put the VM primary first so assigning
        // SelectedItem cannot collapse the rest of an Extended selection.
        if (!ReferenceEquals(PageList.SelectedItem, primary))
        {
            PageList.SelectedItem = primary;
        }

        if (!PageSelectionsEqual(PageList.SelectedItems, pageListOrder))
        {
            PageSelectionProjection.Apply(
                PageList.SelectedItems,
                pageListOrder);
        }
    }

    private static ComicPageItemViewModel[] PageListSelectionOrder(
        IReadOnlyList<ComicPageItemViewModel> selectedPages,
        ComicPageItemViewModel? primary)
    {
        if (selectedPages.Count == 0
            || primary is null
            || !selectedPages.Any(page => ReferenceEquals(page, primary)))
        {
            return selectedPages.ToArray();
        }

        var ordered = new ComicPageItemViewModel[selectedPages.Count];
        ordered[0] = primary;
        int targetIndex = 1;
        foreach (ComicPageItemViewModel page in selectedPages)
        {
            if (!ReferenceEquals(page, primary))
            {
                ordered[targetIndex++] = page;
            }
        }

        return ordered;
    }

    private void OnPageListPointerPressed(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        PointerPoint currentPoint = args.GetCurrentPoint(PageList);
        if (_subscribed?.AssetId is not Guid assetId
            || _subscribed.Volume is not { } volume)
        {
            SetPointerCheckHudState("press-context");
            return;
        }

        if (_pageDragCommitInProgress
            || _pageDragCommitCancellation is not null)
        {
            SetPointerCheckHudState("press-busy");
            return;
        }

        if (args.Pointer.PointerDeviceType
            != Microsoft.UI.Input.PointerDeviceType.Mouse)
        {
            SetPointerCheckHudState("press-non-mouse");
            return;
        }

        if (currentPoint.Properties.PointerUpdateKind
                != PointerUpdateKind.LeftButtonPressed
            || !currentPoint.Properties.IsLeftButtonPressed)
        {
            SetPointerCheckHudState("press-other-button");
            return;
        }

        ListViewItem? container =
            FindPageContainer(args.OriginalSource as DependencyObject);
        if (container is null
            || PageList.ItemFromContainer(container)
                is not ComicPageItemViewModel page
            || !_subscribed.Pages.Contains(page)
            || !ReferenceEquals(PageList.ContainerFromItem(page), container))
        {
            SetPointerCheckHudState("press-source");
            return;
        }

        if (IsKeyDown(VirtualKey.Control)
            || IsKeyDown(VirtualKey.Shift))
        {
            SetPointerCheckHudState("press-modifier");
            return;
        }

        CancelPageDrag(restoreSelection:
            _pageDrag?.IsActive == true);
        Point start = currentPoint.Position;
        ComicPageItemViewModel[] snapshot = PageList.SelectedItems
            .OfType<ComicPageItemViewModel>()
            .Where(_subscribed.Pages.Contains)
            .ToArray();
        ComicPageItemViewModel? anchor =
            PageList.SelectedItem as ComicPageItemViewModel
            ?? _subscribed.SelectedPage;
        _pageDrag = new PageDragState(
            args.Pointer.PointerId,
            page,
            container,
            start,
            snapshot,
            anchor,
            _subscribed,
            assetId,
            volume.SourceVersionId,
            volume.OrderVersion);
        SetPointerCheckHudState("pressed-pending");
    }

    private void OnPageListPointerMoved(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        PageDragState? state = _pageDrag;
        if (state is null
            || state.PointerId != args.Pointer.PointerId)
        {
            return;
        }

        PointerPoint currentPoint = args.GetCurrentPoint(PageList);
        Point point = currentPoint.Position;
        Point hostPoint = args.GetCurrentPoint(null).Position;
        if (!state.CaptureAcquired
            && state.BorrowedCaptureLostDeferred
            && !currentPoint.Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (!currentPoint.Properties.IsLeftButtonPressed
            || !IsPageDragContextCurrent(state))
        {
            bool active = state.IsActive;
            CancelPageDrag(restoreSelection: active);
            SetPointerCheckHudState("canceled");
            if (active)
            {
                args.Handled = true;
            }

            return;
        }

        if (!IsInsidePageList(point))
        {
            bool active = state.IsActive;
            CancelPageDrag(restoreSelection: active);
            SetPointerCheckHudState("canceled-outside");
            if (active)
            {
                args.Handled = true;
            }

            return;
        }

        state.LastHostPoint = hostPoint;
        state.PointerInsideList = true;
        if (!state.IsActive)
        {
            double xThreshold = DragThresholdDip(
                SM_CXDRAG,
                XamlRoot?.RasterizationScale ?? 1d);
            double yThreshold = DragThresholdDip(
                SM_CYDRAG,
                XamlRoot?.RasterizationScale ?? 1d);
            if (Math.Abs(point.X - state.StartPoint.X) < xThreshold
                && Math.Abs(point.Y - state.StartPoint.Y) < yThreshold)
            {
                return;
            }

            if (!TryActivatePageDrag(state, args.Pointer))
            {
                return;
            }
        }

        if (_pageDragScrollingViewers.Count == 0)
        {
            UpdatePageDropIndicator(state, hostPoint);
        }
        else
        {
            PageDropIndicator.Visibility = Visibility.Collapsed;
        }

        args.Handled = true;
    }

    private async void OnPageListPointerReleased(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        PageDragState? state = _pageDrag;
        if (state is null
            || state.PointerId != args.Pointer.PointerId)
        {
            return;
        }

        PointerPoint releasePoint = args.GetCurrentPoint(PageList);
        if (releasePoint.Properties.PointerUpdateKind
            != PointerUpdateKind.LeftButtonReleased)
        {
            if (!releasePoint.Properties.IsLeftButtonPressed)
            {
                CancelPageDrag(restoreSelection: state.IsActive);
                SetPointerCheckHudState("canceled");
            }

            return;
        }

        if (!state.IsActive)
        {
            _pageDrag = null;
            SetPointerCheckHudState("released-no-drag");
            return;
        }

        Point hostPoint = args.GetCurrentPoint(null).Position;
        ComicPageItemViewModel? target = null;
        bool insertAfter = false;
        PageDropTargetKind targetKind = ResolvePageDropTarget(
            state,
            hostPoint,
            out target,
            out insertAfter);
        bool scrolling = _pageDragScrollingViewers.Count != 0;
        bool contextCurrent = IsPageDragContextCurrent(state);
        bool canDrop = !scrolling
            && contextCurrent
            && targetKind is PageDropTargetKind.Before
                or PageDropTargetKind.After;
        _pageDragScrollingViewers.Clear();
        _pageDrag = null;
        PageDropIndicator.Visibility = Visibility.Collapsed;
        // Native pointer-up releases our capture after this routed event.
        state.CaptureOwner = null;
        state.CapturedPointer = null;
        state.CaptureAcquired = false;
        args.Handled = true;

        if (!canDrop || target is null)
        {
            string failure = scrolling
                ? "released-scroll"
                : !contextCurrent
                    ? "released-context"
                    : targetKind == PageDropTargetKind.InsideDragGroup
                        ? "released-drag-group"
                        : "released-no-target";
            SetPointerCheckHudState(failure);
            RestorePageSelection(state);
            DisposePageDragCancellation(state);
            return;
        }

        ApplyPageSelection(state.DragPages, state.PressedPage);
        Guid[] pageIds = state.DragPages
            .Select(page => page.PageId)
            .ToArray();
        Guid[] currentOrder = state.ViewModel.Volume!
            .DisplayPageIds
            .ToArray();
        if (!WouldChangePageOrder(
                currentOrder,
                pageIds.ToHashSet(),
                target.PageId,
                insertAfter))
        {
            SetPointerCheckHudState("released-no-op");
            DisposePageDragCancellation(state);
            return;
        }

        SetPointerCheckHudState("save-called");
        await CommitPageDragAsync(
            state,
            pageIds,
            target.PageId,
            insertAfter);
    }

    private void OnPageListPointerCanceled(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        if (_pageDrag is { } state
            && state.PointerId == args.Pointer.PointerId)
        {
            bool active = state.IsActive;
            CancelPageDrag(restoreSelection: active);
            SetPointerCheckHudState("canceled-pointer");
            args.Handled = active;
        }
    }

    private void OnPageListPointerCaptureLost(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        PageDragState? state = _pageDrag;
        if (state is null
            || state.PointerId != args.Pointer.PointerId
            || args.OriginalSource is not DependencyObject source
            || state.CaptureOwner is null
            || !ReferenceEquals(source, state.CaptureOwner))
        {
            return;
        }

        if (!state.CaptureAcquired)
        {
            bool leftStillPressed = args
                .GetCurrentPoint(PageList)
                .Properties
                .IsLeftButtonPressed;
            if (leftStillPressed)
            {
                bool activeBorrowed = state.IsActive;
                CancelPageDrag(restoreSelection: activeBorrowed);
                SetPointerCheckHudState("canceled-capture-lost");
                return;
            }

            if (state.BorrowedCaptureLostDeferred)
            {
                return;
            }

            // A borrowed native capture can be released ahead of the same
            // click's PointerReleased. Defer only cancellation so that Up,
            // not Lost, remains the sole successful write path.
            state.BorrowedCaptureLostDeferred = true;
            SetPointerCheckHudState("borrowed-capture-lost-await-up");
            bool queued = DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(_pageDrag, state))
                {
                    return;
                }

                bool activeDeferred = state.IsActive;
                CancelPageDrag(restoreSelection: activeDeferred);
                SetPointerCheckHudState("canceled-capture-lost");
            });
            if (!queued)
            {
                bool activeUnqueued = state.IsActive;
                CancelPageDrag(restoreSelection: activeUnqueued);
                SetPointerCheckHudState("canceled-capture-lost");
            }

            return;
        }

        bool active = state.IsActive;
        _pageDrag = null;
        _pageDragScrollingViewers.Clear();
        PageDropIndicator.Visibility = Visibility.Collapsed;
        state.CaptureOwner = null;
        state.CapturedPointer = null;
        state.CaptureAcquired = false;
        if (active)
        {
            RestorePageSelection(state);
        }

        DisposePageDragCancellation(state);
        SetPointerCheckHudState("canceled-capture-lost");
    }

    private void OnPageListPointerExited(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        if (_pageDrag is { } state
            && state.PointerId == args.Pointer.PointerId)
        {
            if (!state.CaptureAcquired
                && state.BorrowedCaptureLostDeferred)
            {
                return;
            }

            Point point = args.GetCurrentPoint(PageList).Position;
            if (IsInsidePageList(point))
            {
                return;
            }

            bool active = state.IsActive;
            CancelPageDrag(restoreSelection: active);
            SetPointerCheckHudState("canceled-outside");
            args.Handled = active;
        }
    }

    private void OnPageListPointerWheelChanged(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        if (_pageDrag is not { } state
            || state.PointerId != args.Pointer.PointerId)
        {
            return;
        }

        if (!state.IsActive)
        {
            _pageDrag = null;
            SetPointerCheckHudState("wheel-before-drag");
            return;
        }

        state.LastHostPoint = args.GetCurrentPoint(null).Position;
    }

    private void OnPagesExpanderCollapsed(
        object sender,
        ExpanderCollapsedEventArgs args)
    {
        _ = sender;
        _ = args;
        CancelPageDrag(restoreSelection:
            _pageDrag?.IsActive == true);
    }

    private void OnPageListLoaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        SubscribePageDragScrollViewers();
    }

    private void OnPageListUnloaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CancelPageDrag(restoreSelection: false);
        UnsubscribePageDragScrollViewers();
    }

    private void OnPageDragScrollViewChanged(
        object? sender,
        ScrollViewerViewChangedEventArgs args)
    {
        _ = sender;
        PageDragState? state = _pageDrag;
        if (state is not { IsActive: true })
        {
            return;
        }

        if (sender is not ScrollViewer viewer)
        {
            return;
        }

        if (args.IsIntermediate)
        {
            _pageDragScrollingViewers.Add(viewer);
            SetPointerCheckHudState("active-scroll");
        }
        else
        {
            _pageDragScrollingViewers.Remove(viewer);
        }

        PageDropIndicator.Visibility = Visibility.Collapsed;
        if (_pageDragScrollingViewers.Count == 0
            && state.PointerInsideList
            && IsPageDragContextCurrent(state))
        {
            UpdatePageDropIndicator(state, state.LastHostPoint);
        }
        else if (_pageDragScrollingViewers.Count > 0)
        {
            SetPointerCheckHudState("active-scroll");
        }
    }

    private void OnPageDragScrollViewChanging(
        object? sender,
        ScrollViewerViewChangingEventArgs args)
    {
        _ = args;
        if (_pageDrag is { IsActive: true }
            && sender is ScrollViewer viewer)
        {
            _pageDragScrollingViewers.Add(viewer);
            PageDropIndicator.Visibility = Visibility.Collapsed;
            SetPointerCheckHudState("active-scroll");
        }
    }

    private bool TryActivatePageDrag(
        PageDragState state,
        Pointer pointer)
    {
        if (_subscribed is null)
        {
            CancelPageDrag(restoreSelection: false);
            SetPointerCheckHudState("capture-failed");
            return false;
        }

        HashSet<ComicPageItemViewModel> snapshot =
            state.SelectionSnapshot.ToHashSet();
        ComicPageItemViewModel[] dragPages = snapshot.Contains(state.PressedPage)
            ? _subscribed.Pages
                .Where(snapshot.Contains)
                .ToArray()
            : [state.PressedPage];
        if (dragPages.Length == 0)
        {
            CancelPageDrag(restoreSelection: false);
            SetPointerCheckHudState("no-drag-pages");
            return false;
        }

        if (PageList.ContainerFromItem(state.PressedPage)
                is not ListViewItem currentContainer
            || !ReferenceEquals(currentContainer, state.PressedContainer))
        {
            CancelPageDrag(restoreSelection: false);
            SetPointerCheckHudState("capture-stale-row");
            return false;
        }

        UIElement? innerViewer = FindPageDragCaptureOwner();
        if (innerViewer is null)
        {
            CancelPageDrag(restoreSelection: false);
            SetPointerCheckHudState("capture-failed");
            return false;
        }

        if (HasForeignPagePointerCapture(
            XamlRoot?.Content as UIElement ?? PageList,
            state.PointerId,
            state.PressedContainer,
            PageList,
            innerViewer))
        {
            CancelPageDrag(restoreSelection: false);
            SetPointerCheckHudState("capture-other-owner");
            return false;
        }

        bool rowOwns = HasPointerCapture(
            state.PressedContainer,
            state.PointerId);
        bool listOwns = HasPointerCapture(PageList, state.PointerId);
        bool viewerOwns = HasPointerCapture(innerViewer, state.PointerId);
        UIElement captureOwner;
        bool alreadyOwned;
        string activeCaptureState;
        if (rowOwns)
        {
            captureOwner = state.PressedContainer;
            alreadyOwned = true;
            activeCaptureState = "active-row-borrowed";
        }
        else if (listOwns)
        {
            captureOwner = PageList;
            alreadyOwned = true;
            activeCaptureState = "active-list-borrowed";
        }
        else if (viewerOwns)
        {
            captureOwner = innerViewer;
            alreadyOwned = true;
            activeCaptureState = "active-viewport-borrowed";
        }
        else
        {
            captureOwner = innerViewer;
            alreadyOwned = false;
            activeCaptureState = "active-captured";
        }

        state.CaptureOwner = captureOwner;
        state.CapturedPointer = pointer;
        state.CaptureAcquired = !alreadyOwned;
        if (!alreadyOwned && !captureOwner.CapturePointer(pointer))
        {
            CancelPageDrag(restoreSelection: false);
            SetPointerCheckHudState("capture-failed");
            return false;
        }

        if (!ReferenceEquals(_pageDrag, state))
        {
            return false;
        }

        if (!IsPageDragCaptureOwned(state))
        {
            CancelPageDrag(restoreSelection: false);
            SetPointerCheckHudState("capture-failed");
            return false;
        }

        state.DragPages = dragPages;
        state.RequiresPressedContainerForValidity = rowOwns;
        state.IsActive = true;
        state.Cancellation = new CancellationTokenSource();
        ApplyPageSelection(state.DragPages, state.PressedPage);
        SetPointerCheckHudState(activeCaptureState);
        return true;
    }

    private void CancelPageDrag(bool restoreSelection)
    {
        PageDragState? state = _pageDrag;
        _pageDrag = null;
        _pageDragScrollingViewers.Clear();
        PageDropIndicator.Visibility = Visibility.Collapsed;
        if (state is null)
        {
            return;
        }

        bool captureReleased = ReleasePageDragCapture(state);
        if (restoreSelection && state.IsActive)
        {
            RestorePageSelection(state);
        }

        DisposePageDragCancellation(state);
        SetPointerCheckHudState(
            captureReleased ? "canceled" : "capture-release-failed");
    }

    private void CancelPageDragCommit()
    {
        CancellationTokenSource? cancellation =
            _pageDragCommitCancellation;
        if (cancellation is null)
        {
            return;
        }

        cancellation.Cancel();
    }

    private static void DisposePageDragCancellation(
        PageDragState state)
    {
        state.Cancellation?.Dispose();
        state.Cancellation = null;
    }

    private async Task CommitPageDragAsync(
        PageDragState state,
        Guid[] pageIds,
        Guid targetPageId,
        bool insertAfter)
    {
        CancellationTokenSource cancellation =
            state.Cancellation
            ?? throw new InvalidOperationException(
                "Comic page drag cancellation is unavailable.");
        state.Cancellation = null;
        _pageDragCommitInProgress = true;
        _pageDragCommitCancellation = cancellation;
        try
        {
            await state.ViewModel.MovePagesBeforeOrAfterAsync(
                pageIds,
                targetPageId,
                insertAfter,
                cancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(
                _pageDragCommitCancellation,
                cancellation))
            {
                _pageDragCommitCancellation = null;
            }

            _pageDragCommitInProgress = false;
            cancellation.Dispose();
        }
    }

    private async void OnPageListKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        bool control = IsKeyDown(VirtualKey.Control);
        bool shift = IsKeyDown(VirtualKey.Shift);
        bool menu = IsKeyDown(VirtualKey.Menu);
        bool windows =
            IsKeyDown(VirtualKey.LeftWindows)
            || IsKeyDown(VirtualKey.RightWindows);
        if (_subscribed is null)
        {
            return;
        }

        if (control && !shift && args.Key == VirtualKey.A)
        {
            PageList.SelectAll();
            args.Handled = true;
        }
        else
        {
            ComicPageListUndoRedoShortcut undoRedoShortcut =
                args.Key is VirtualKey.Z or VirtualKey.Y
                    ? ResolvePageListUndoRedoShortcut(
                _subscribed.SessionMode,
                args.Key,
                control,
                shift,
                menu,
                windows,
                args.KeyStatus.WasKeyDown,
                _subscribed.UndoCommand.CanExecute(null),
                _subscribed.RedoCommand.CanExecute(null))
                    : ComicPageListUndoRedoShortcut.None;
            if (undoRedoShortcut is ComicPageListUndoRedoShortcut.Undo)
            {
                args.Handled = true;
                await _subscribed.UndoCommand.ExecuteAsync(null);
            }
            else if (undoRedoShortcut is ComicPageListUndoRedoShortcut.Redo)
            {
                args.Handled = true;
                await _subscribed.RedoCommand.ExecuteAsync(null);
            }
            else if (menu && args.Key == VirtualKey.Up
                && _subscribed.MovePageUpCommand.CanExecute(null))
            {
                args.Handled = true;
                await _subscribed.MovePageUpCommand.ExecuteAsync(null);
            }
            else if (menu && args.Key == VirtualKey.Down
                && _subscribed.MovePageDownCommand.CanExecute(null))
            {
                args.Handled = true;
                await _subscribed.MovePageDownCommand.ExecuteAsync(null);
            }
            else if (control && shift && args.Key == VirtualKey.R
                && _subscribed.ReverseSelectedPagesCommand.CanExecute(null))
            {
                args.Handled = true;
                await _subscribed.ReverseSelectedPagesCommand.ExecuteAsync(null);
            }
            else if (args.Key == VirtualKey.Enter
                && _subscribed.GoToSelectedPageCommand.CanExecute(null))
            {
                args.Handled = true;
                await _subscribed.GoToSelectedPageCommand.ExecuteAsync(null);
            }
        }
    }

    private void OnReaderPreviewKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        if (args.Key != VirtualKey.Escape || _pageDrag is null)
        {
            return;
        }

        bool active = _pageDrag.IsActive;
        CancelPageDrag(restoreSelection: active);
        args.Handled = true;
    }

    private async void OnReadingCanvasPreviewKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        if (_subscribed is not ComicReaderViewModel viewModel
            || XamlRoot is not { } root
            || FocusManager.GetFocusedElement(root)
                is not UIElement focused
            || (!ReferenceEquals(focused, PageViewport)
                && !ReferenceEquals(
                    focused,
                    ContinuousPageViewport)
                && !(viewModel.IsContinuousPageReading
                    && IsSameOrVisualDescendant(
                        focused,
                        ContinuousPageViewport))))
        {
            return;
        }

        if (viewModel.IsContinuousPageReading
            && IsContinuousNavigationCancellationKey(args.Key))
        {
            CancelContinuousNavigationRestoreFromUser(args.Key);
        }

        bool hasModifier = HasKeyboardNavigationModifier();
        ComicReadingCanvasNavigation navigation =
            ResolveReadingCanvasNavigation(
                canvasHasFocus: true,
                viewModel.SessionMode,
                args.OriginalKey,
                hasModifier,
                viewModel.IsRightToLeftReading);
        if (navigation == ComicReadingCanvasNavigation.None)
        {
            return;
        }

        IAsyncRelayCommand command =
            navigation == ComicReadingCanvasNavigation.PreviousPage
                ? viewModel.PreviousPageCommand
                : viewModel.NextPageCommand;
        args.Handled = true;
        if (!command.CanExecute(null))
        {
            return;
        }

        try
        {
            await command.ExecuteAsync(null);
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal static bool IsPageRangeApplyBlockedByDrag(
        bool hasPageDrag,
        bool dragCommitInProgress,
        bool dragCommitCancellationPending) =>
        hasPageDrag
        || dragCommitInProgress
        || dragCommitCancellationPending;

    private void OnPageRangeApplyClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        _ = TryApplyPageRangeSelectionFromInputs();
    }

    private void OnPageRangeInputKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        if (sender is not TextBox textBox
            || (!ReferenceEquals(textBox, PageRangeStartTextBox)
                && !ReferenceEquals(textBox, PageRangeEndTextBox))
            || args.Handled
            || args.OriginalKey != VirtualKey.Enter
            || HasKeyboardNavigationModifier()
            || XamlRoot is not { } root
            || FocusManager.GetFocusedElement(root)
                is not TextBox focused
            || !ReferenceEquals(focused, textBox)
            || _subscribed is not ComicReaderViewModel)
        {
            return;
        }

        bool compositionActive = ReferenceEquals(
            textBox,
            PageRangeStartTextBox)
                ? _pageRangeStartTextCompositionActive
                : _pageRangeEndTextCompositionActive;
        if (compositionActive)
        {
            return;
        }

        args.Handled = true;
        _ = TryApplyPageRangeSelectionFromInputs();
    }

    private bool TryApplyPageRangeSelectionFromInputs()
    {
        if (IsPageRangeApplyBlockedByDrag(
                hasPageDrag: _pageDrag is not null,
                dragCommitInProgress: _pageDragCommitInProgress,
                dragCommitCancellationPending:
                    _pageDragCommitCancellation is not null))
        {
            return false;
        }

        if (_subscribed is not ComicReaderViewModel viewModel)
        {
            return false;
        }

        viewModel.PageRangeStartInput = PageRangeStartTextBox.Text;
        viewModel.PageRangeEndInput = PageRangeEndTextBox.Text;
        if (!viewModel.TryApplyPageRangeSelection())
        {
            return false;
        }

        SyncPageListSelection();
        return true;
    }

    private void OnPageRangeTextCompositionStarted(
        object sender,
        TextCompositionStartedEventArgs args)
    {
        _ = args;
        if (ReferenceEquals(sender, PageRangeStartTextBox))
        {
            _pageRangeStartTextCompositionActive = true;
        }
        else if (ReferenceEquals(sender, PageRangeEndTextBox))
        {
            _pageRangeEndTextCompositionActive = true;
        }
    }

    private void OnPageRangeTextCompositionEnded(
        object sender,
        TextCompositionEndedEventArgs args)
    {
        _ = args;
        if (ReferenceEquals(sender, PageRangeStartTextBox))
        {
            _pageRangeStartTextCompositionActive = false;
        }
        else if (ReferenceEquals(sender, PageRangeEndTextBox))
        {
            _pageRangeEndTextCompositionActive = false;
        }
    }

    private async void OnReadingPageNumberKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        if (_readingPageTextCompositionActive
            || args.Handled
            || args.OriginalKey != VirtualKey.Enter
            || HasKeyboardNavigationModifier()
            || XamlRoot is not { } root
            || FocusManager.GetFocusedElement(root)
                is not TextBox focused
            || !ReferenceEquals(focused, ReadingPageNumberTextBox)
            || _subscribed is not ComicReaderViewModel viewModel)
        {
            return;
        }

        viewModel.ReadingPageNumberInput =
            ReadingPageNumberTextBox.Text;
        if (!viewModel.GoToReadingPageCommand.CanExecute(null))
        {
            return;
        }

        args.Handled = true;
        try
        {
            await viewModel.GoToReadingPageCommand.ExecuteAsync(null);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnReadingPageNumberTextChanged(
        object sender,
        TextChangedEventArgs args)
    {
        _ = args;
        if (sender is TextBox textBox
            && _subscribed is ComicReaderViewModel viewModel)
        {
            viewModel.ReadingPageNumberInput = textBox.Text;
        }
    }

    private void OnReadingPageNumberTextCompositionStarted(
        object sender,
        TextCompositionStartedEventArgs args)
    {
        _ = sender;
        _ = args;
        _readingPageTextCompositionActive = true;
    }

    private void OnReadingPageNumberTextCompositionEnded(
        object sender,
        TextCompositionEndedEventArgs args)
    {
        _ = sender;
        _ = args;
        _readingPageTextCompositionActive = false;
    }

    internal static bool ShouldHandleReadingCanvasNavigationKey(
        bool canvasHasFocus,
        ComicReaderSessionMode sessionMode,
        VirtualKey key,
        bool hasModifier) =>
        canvasHasFocus
        && sessionMode == ComicReaderSessionMode.Reading
        && !hasModifier
        && key is VirtualKey.Left or VirtualKey.Right;

    internal static ComicReadingCanvasNavigation
        ResolveReadingCanvasNavigation(
            bool canvasHasFocus,
            ComicReaderSessionMode sessionMode,
            VirtualKey key,
            bool hasModifier,
            bool rightToLeftReading)
    {
        if (!ShouldHandleReadingCanvasNavigationKey(
                canvasHasFocus,
                sessionMode,
                key,
                hasModifier))
        {
            return ComicReadingCanvasNavigation.None;
        }

        if (key == VirtualKey.Left)
        {
            return rightToLeftReading
                ? ComicReadingCanvasNavigation.NextPage
                : ComicReadingCanvasNavigation.PreviousPage;
        }

        return rightToLeftReading
            ? ComicReadingCanvasNavigation.PreviousPage
            : ComicReadingCanvasNavigation.NextPage;
    }

    internal static bool IsContinuousNavigationCancellationKey(
        VirtualKey key) =>
        key is
            VirtualKey.Up
            or VirtualKey.Down
            or VirtualKey.PageUp
            or VirtualKey.PageDown
            or VirtualKey.Home
            or VirtualKey.End
            or VirtualKey.Left
            or VirtualKey.Right;

    internal static bool
        CancelPublishedContinuousNavigationForKeyboardGesture(
            ComicReaderViewModel viewModel,
            VirtualKey key)
    {
        if (!viewModel.IsContinuousPageReading
            || !IsContinuousNavigationCancellationKey(key))
        {
            return false;
        }

        return viewModel.CancelLatestContinuousNavigationTarget();
    }

    internal static bool TryResolveQueuedContinuousNavigationRestore(
        ComicReaderViewModel? subscribed,
        ComicReaderViewModel callbackViewModel,
        Guid? targetPageId,
        long requestVersion,
        out Guid resolvedPageId)
    {
        resolvedPageId = default;
        if (!ReferenceEquals(subscribed, callbackViewModel)
            || !callbackViewModel.IsContinuousPageReading
            || targetPageId is not Guid pageId
            || !callbackViewModel.IsContinuousNavigationTargetCurrent(
                pageId,
                requestVersion))
        {
            return false;
        }

        resolvedPageId = pageId;
        return true;
    }

    internal static ComicPageListUndoRedoShortcut
        ResolvePageListUndoRedoShortcut(
            ComicReaderSessionMode sessionMode,
            VirtualKey key,
            bool control,
            bool shift,
            bool menu,
            bool windows,
            bool isRepeat,
            bool canUndo,
            bool canRedo)
    {
        if (sessionMode != ComicReaderSessionMode.Editor
            || !control
            || shift
            || menu
            || windows
            || isRepeat)
        {
            return ComicPageListUndoRedoShortcut.None;
        }
        if (key == VirtualKey.Z && canUndo)
        {
            return ComicPageListUndoRedoShortcut.Undo;
        }
        if (key == VirtualKey.Y && canRedo)
        {
            return ComicPageListUndoRedoShortcut.Redo;
        }
        return ComicPageListUndoRedoShortcut.None;
    }

    private void SetReadingCanvasFocusable(bool focusable)
    {
        if (focusable)
        {
            PageViewport.IsTabStop = true;
            PageViewport.UseSystemFocusVisuals = true;
            AutomationProperties.SetAutomationId(
                PageViewport,
                "ComicReaderReadingCanvas");
            ContinuousPageViewport.IsTabStop = true;
            ContinuousPageViewport.UseSystemFocusVisuals = true;
            AutomationProperties.SetAutomationId(
                ContinuousPageViewport,
                "ComicReaderContinuousReadingCanvas");
        }
        else
        {
            PageViewport.ClearValue(UIElement.IsTabStopProperty);
            PageViewport.ClearValue(
                UIElement.UseSystemFocusVisualsProperty);
            PageViewport.ClearValue(
                AutomationProperties.AutomationIdProperty);
            ContinuousPageViewport.ClearValue(
                UIElement.IsTabStopProperty);
            ContinuousPageViewport.ClearValue(
                UIElement.UseSystemFocusVisualsProperty);
            ContinuousPageViewport.ClearValue(
                AutomationProperties.AutomationIdProperty);
        }
    }

    private static bool HasKeyboardNavigationModifier() =>
        IsKeyDown(VirtualKey.Control)
        || IsKeyDown(VirtualKey.Shift)
        || IsKeyDown(VirtualKey.Menu)
        || IsKeyDown(VirtualKey.LeftWindows)
        || IsKeyDown(VirtualKey.RightWindows);

    internal void CancelPendingPageDrag()
    {
        bool active = _pageDrag?.IsActive == true;
        CancelPageDrag(restoreSelection: active);
    }

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key)
            & CoreVirtualKeyStates.Down) != 0;

    private void ApplyPageSelection(
        IReadOnlyCollection<ComicPageItemViewModel> pages,
        ComicPageItemViewModel? anchor)
    {
        if (_subscribed is null)
        {
            return;
        }

        ComicPageItemViewModel[] ordered = _subscribed.Pages
            .Where(pages.Contains)
            .ToArray();
        ComicPageItemViewModel? primary =
            anchor is not null && ordered.Contains(anchor)
                ? anchor
                : ordered.FirstOrDefault();
        _applyingPageDragSelection = true;
        try
        {
            _syncingPageSelection = true;
            try
            {
                ApplyPageListSelectionProjection(ordered, primary);
            }
            finally
            {
                _syncingPageSelection = false;
            }

            if (!PageSelectionsEqual(_subscribed.SelectedPages, ordered)
                || !ReferenceEquals(_subscribed.SelectedPage, primary))
            {
                _subscribed.SetSelectedPages(ordered, primary);
            }
        }
        finally
        {
            _applyingPageDragSelection = false;
        }

        ResumeSelectedThumbnailRequests();
    }

    private static bool PageSelectionsEqual(
        System.Collections.IEnumerable current,
        IEnumerable<ComicPageItemViewModel> desired)
    {
        object[] currentItems = current.Cast<object>().ToArray();
        ComicPageItemViewModel[] desiredItems = desired.ToArray();
        return currentItems.Length == desiredItems.Length
            && currentItems
                .Select((item, index) =>
                    ReferenceEquals(item, desiredItems[index]))
                .All(matches => matches);
    }

    private bool IsPageDragContextCurrent(PageDragState state)
    {
        if (_subscribed is null
            || !ReferenceEquals(_subscribed, state.ViewModel)
            || _subscribed.IsBusy
            || _subscribed.AssetId != state.AssetId
            || _subscribed.Volume is not { } volume
            || volume.Status != ComicVolumeStatus.Active
            || volume.SourceVersionId != state.SourceVersionId
            || volume.OrderVersion != state.OrderVersion
            || !_subscribed.Pages.Contains(state.PressedPage))
        {
            return false;
        }

        bool requirePressedContainer = !state.IsActive
            || state.RequiresPressedContainerForValidity;
        if (requirePressedContainer
            && (PageList.ContainerFromItem(state.PressedPage)
                    is not ListViewItem currentContainer
                || !ReferenceEquals(
                    currentContainer,
                    state.PressedContainer)))
        {
            return false;
        }

        return !state.IsActive
            || state.DragPages.All(_subscribed.Pages.Contains);
    }

    private static double DragThresholdDip(
        int metric,
        double rasterizationScale)
    {
        double scale = double.IsFinite(rasterizationScale)
            && rasterizationScale > 0
            ? rasterizationScale
            : 1d;
        uint dpi = (uint)Math.Clamp(
            Math.Round(scale * 96d),
            96d,
            768d);
        int pixels = GetSystemMetricsForDpi(metric, dpi);
        if (pixels <= 0)
        {
            pixels = GetSystemMetrics(metric);
        }

        return Math.Max(1d, pixels * 96d / dpi);
    }

    private bool IsInsidePageList(Point point) =>
        point.X >= 0
        && point.X < PageList.ActualWidth
        && point.Y >= 0
        && point.Y < PageList.ActualHeight;

    private UIElement? FindPageDragCaptureOwner()
    {
        if (FindVisualDescendant<ScrollViewer>(PageList) is { } inner)
        {
            return inner;
        }

        return _pageDragScrollViewers.FirstOrDefault(viewer =>
            IsSameOrVisualDescendant(viewer, PageList));
    }

    private bool ReleasePageDragCapture(PageDragState state)
    {
        UIElement? owner = state.CaptureOwner;
        Pointer? pointer = state.CapturedPointer;
        if (owner is null || pointer is null)
        {
            state.CaptureOwner = null;
            state.CapturedPointer = null;
            state.CaptureAcquired = false;
            return true;
        }

        if (!state.CaptureAcquired)
        {
            state.CaptureOwner = null;
            state.CapturedPointer = null;
            return true;
        }

        try
        {
            if (IsPageDragCaptureOwned(state))
            {
                owner.ReleasePointerCapture(pointer);
            }

            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        finally
        {
            state.CaptureOwner = null;
            state.CapturedPointer = null;
            state.CaptureAcquired = false;
        }
    }

    private static bool IsPageDragCaptureOwned(PageDragState state) =>
        HasPointerCapture(state.CaptureOwner, state.PointerId);

    private static bool HasPointerCapture(
        UIElement? owner,
        uint pointerId) =>
        owner?.PointerCaptures?.Any(captured =>
            captured.PointerId == pointerId) == true;

    private static bool HasForeignPagePointerCapture(
        DependencyObject root,
        uint pointerId,
        UIElement pressedContainer,
        UIElement pageList,
        UIElement innerViewer)
    {
        if (root is UIElement owner
            && HasPointerCapture(owner, pointerId)
            && !ReferenceEquals(owner, pressedContainer)
            && !ReferenceEquals(owner, pageList)
            && !ReferenceEquals(owner, innerViewer))
        {
            return true;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            if (HasForeignPagePointerCapture(
                VisualTreeHelper.GetChild(root, index),
                pointerId,
                pressedContainer,
                pageList,
                innerViewer))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSameOrVisualDescendant(
        DependencyObject element,
        DependencyObject ancestor)
    {
        for (DependencyObject? current = element;
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private void UpdatePointerCheckHudVisibility()
    {
        bool visible = _pointerCheckHudEnabled
            && _subscribed?.Volume is { } volume
            && StringComparer.Ordinal.Equals(
                volume.SourceManifest.SourceSha256,
                PointerCheckSourceSha256);
        ComicPointerCheckHud.Text = "pointer-check: "
            + _pointerCheckHudState;
        ComicPointerCheckHud.Visibility = visible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RequestPointerCheckHudVisibilityUpdate()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            UpdatePointerCheckHudVisibility();
            return;
        }

        DispatcherQueue.TryEnqueue(UpdatePointerCheckHudVisibility);
    }

    private void SetPointerCheckHudState(string state)
    {
        _pointerCheckHudState = state;
        UpdatePointerCheckHudVisibility();
    }

    private PageDropTargetKind ResolvePageDropTarget(
        PageDragState state,
        Point hostPoint,
        out ComicPageItemViewModel? target,
        out bool insertAfter)
    {
        target = null;
        insertAfter = false;
        ComicReaderViewModel? subscribed = _subscribed;
        if (subscribed is null
            || XamlRoot?.Content is not UIElement root)
        {
            return PageDropTargetKind.NoTarget;
        }

        if (!IsWithinPageDragViewports(hostPoint, root))
        {
            return PageDropTargetKind.NoTarget;
        }

        foreach (ListViewItem container in
            FindVisualDescendants<ListViewItem>(PageList))
        {
            if (!container.IsLoaded
                || PageList.ItemFromContainer(container)
                    is not ComicPageItemViewModel page
                || !subscribed.Pages.Contains(page)
                || !ReferenceEquals(
                    PageList.ContainerFromItem(page),
                    container))
            {
                continue;
            }

            double width = container.ActualWidth;
            double height = container.ActualHeight;
            if (width <= 0 || height <= 0)
            {
                continue;
            }

            Point hostOrigin = container
                .TransformToVisual(root)
                .TransformPoint(new Point(0, 0));
            double pointerX = hostPoint.X - hostOrigin.X;
            double pointerY = hostPoint.Y - hostOrigin.Y;
            if (pointerX < 0
                || pointerX >= width
                || pointerY < 0
                || pointerY >= height)
            {
                continue;
            }

            if (state.DragPages.Contains(page))
            {
                return PageDropTargetKind.InsideDragGroup;
            }

            insertAfter = pointerY > height / 2d;
            target = page;
            return insertAfter
                ? PageDropTargetKind.After
                : PageDropTargetKind.Before;
        }

        return PageDropTargetKind.NoTarget;
    }

    private bool IsWithinPageDragViewports(
        Point hostPoint,
        UIElement root) =>
        TryGetPageDragViewportBounds(root, out Rect visible)
        && hostPoint.X >= visible.X
        && hostPoint.X < visible.X + visible.Width
        && hostPoint.Y >= visible.Y
        && hostPoint.Y < visible.Y + visible.Height;

    private bool TryGetPageDragViewportBounds(
        UIElement root,
        out Rect visible)
    {
        visible = default;
        bool hasBounds = false;
        foreach (ScrollViewer viewer in _pageDragScrollViewers)
        {
            if (!viewer.IsLoaded || !IsEffectivelyVisible(viewer, root))
            {
                return false;
            }

            if (FindVisualDescendantByName<ScrollContentPresenter>(
                    viewer,
                    "ScrollContentPresenter")
                    is not { IsLoaded: true } presenter
                || !IsEffectivelyVisible(presenter, root))
            {
                return false;
            }

            Rect bounds = BoundsInRoot(presenter, root);
            if (FindViewerScrollBar(
                    viewer,
                    presenter,
                    "VerticalScrollBar")
                    is { } vertical
                && IsVisibleScrollBar(vertical, viewer))
            {
                bounds = ExcludeScrollBar(
                    bounds,
                    Orientation.Vertical,
                    BoundsInRoot(vertical, root));
                if (bounds.Width <= 0 || bounds.Height <= 0)
                {
                    return false;
                }
            }

            if (FindViewerScrollBar(
                    viewer,
                    presenter,
                    "HorizontalScrollBar")
                    is { } horizontal
                && IsVisibleScrollBar(horizontal, viewer))
            {
                bounds = ExcludeScrollBar(
                    bounds,
                    Orientation.Horizontal,
                    BoundsInRoot(horizontal, root));
                if (bounds.Width <= 0 || bounds.Height <= 0)
                {
                    return false;
                }
            }

            visible = hasBounds
                ? IntersectRects(visible, bounds)
                : bounds;
            if (visible.Width <= 0 || visible.Height <= 0)
            {
                return false;
            }

            hasBounds = true;
        }

        return hasBounds;
    }

    private static ScrollBar? FindViewerScrollBar(
        ScrollViewer viewer,
        ScrollContentPresenter presenter,
        string name) =>
        FindVisualDescendants<ScrollBar>(viewer)
            .FirstOrDefault(scrollBar =>
                StringComparer.Ordinal.Equals(scrollBar.Name, name)
                && !IsSameOrVisualDescendant(scrollBar, presenter));

    private static Rect BoundsInRoot(
        FrameworkElement element,
        UIElement root)
    {
        Point origin = element
            .TransformToVisual(root)
            .TransformPoint(new Point(0, 0));
        return new Rect(
            origin.X,
            origin.Y,
            element.ActualWidth,
            element.ActualHeight);
    }

    private static bool IsVisibleScrollBar(
        ScrollBar scrollBar,
        ScrollViewer viewer) =>
        scrollBar.IsLoaded
        && scrollBar.Visibility == Visibility.Visible
        && scrollBar.Opacity > 0
        && scrollBar.ActualWidth > 0
        && scrollBar.ActualHeight > 0
        && IsEffectivelyVisible(scrollBar, viewer);

    private static bool IsEffectivelyVisible(
        UIElement element,
        DependencyObject stopAt)
    {
        for (DependencyObject? current = element;
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement candidate
                && (candidate.Visibility != Visibility.Visible
                    || candidate.Opacity <= 0))
            {
                return false;
            }

            if (ReferenceEquals(current, stopAt))
            {
                break;
            }
        }

        return true;
    }

    private static Rect ExcludeScrollBar(
        Rect bounds,
        Orientation orientation,
        Rect scrollBar)
    {
        double boundsRight = bounds.X + bounds.Width;
        double boundsBottom = bounds.Y + bounds.Height;
        if (orientation == Orientation.Vertical)
        {
            double barCenter = scrollBar.X + scrollBar.Width / 2d;
            if (barCenter >= bounds.X + bounds.Width / 2d)
            {
                bounds.Width = Math.Clamp(
                    scrollBar.X - bounds.X,
                    0,
                    bounds.Width);
            }
            else
            {
                double left = Math.Max(
                    bounds.X,
                    scrollBar.X + scrollBar.Width);
                bounds.X = left;
                bounds.Width = Math.Max(0, boundsRight - left);
            }
        }
        else
        {
            double barCenter = scrollBar.Y + scrollBar.Height / 2d;
            if (barCenter >= bounds.Y + bounds.Height / 2d)
            {
                bounds.Height = Math.Clamp(
                    scrollBar.Y - bounds.Y,
                    0,
                    bounds.Height);
            }
            else
            {
                double top = Math.Max(
                    bounds.Y,
                    scrollBar.Y + scrollBar.Height);
                bounds.Y = top;
                bounds.Height = Math.Max(0, boundsBottom - top);
            }
        }

        return bounds;
    }

    private static Rect IntersectRects(Rect first, Rect second)
    {
        double left = Math.Max(first.X, second.X);
        double top = Math.Max(first.Y, second.Y);
        double right = Math.Min(
            first.X + first.Width,
            second.X + second.Width);
        double bottom = Math.Min(
            first.Y + first.Height,
            second.Y + second.Height);
        return new Rect(
            left,
            top,
            Math.Max(0, right - left),
            Math.Max(0, bottom - top));
    }

    private void UpdatePageDropIndicator(
        PageDragState state,
        Point hostPoint)
    {
        PageDropTargetKind kind = ResolvePageDropTarget(
            state,
            hostPoint,
            out ComicPageItemViewModel? target,
            out bool insertAfter);
        if (kind == PageDropTargetKind.InsideDragGroup)
        {
            PageDropIndicator.Visibility = Visibility.Collapsed;
            SetPointerCheckHudState("active-drag-group");
            return;
        }

        if (kind is not PageDropTargetKind.Before
                and not PageDropTargetKind.After
            || target is null
            || PageList.ContainerFromItem(target) is not ListViewItem container)
        {
            PageDropIndicator.Visibility = Visibility.Collapsed;
            SetPointerCheckHudState("active-no-target");
            return;
        }

        Point origin = container
            .TransformToVisual(PageList)
            .TransformPoint(new Point(0, 0));
        double lineY = origin.Y
            + (insertAfter ? container.ActualHeight : 0);
        if (XamlRoot?.Content is not UIElement root
            || !TryGetPageDragViewportBounds(root, out Rect visible))
        {
            PageDropIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        Point visibleTopLeft = root
            .TransformToVisual(PageList)
            .TransformPoint(new Point(visible.X, visible.Y));
        Point visibleBottomRight = root
            .TransformToVisual(PageList)
            .TransformPoint(new Point(
                visible.X + visible.Width,
                visible.Y + visible.Height));
        double visibleTop = Math.Clamp(
            Math.Min(visibleTopLeft.Y, visibleBottomRight.Y),
            0,
            PageList.ActualHeight);
        double visibleBottom = Math.Clamp(
            Math.Max(visibleTopLeft.Y, visibleBottomRight.Y),
            0,
            PageList.ActualHeight);
        double visibleLeft = Math.Clamp(
            Math.Min(visibleTopLeft.X, visibleBottomRight.X),
            0,
            PageList.ActualWidth);
        double visibleRight = Math.Clamp(
            Math.Max(visibleTopLeft.X, visibleBottomRight.X),
            0,
            PageList.ActualWidth);
        if (visibleBottom <= visibleTop
            || visibleRight <= visibleLeft)
        {
            PageDropIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        double indicatorHeight = PageDropIndicator.Height;
        double top = Math.Clamp(
            lineY - indicatorHeight / 2d,
            visibleTop,
            Math.Max(visibleTop, visibleBottom - indicatorHeight));
        double leftMargin = visibleLeft;
        double rightMargin = Math.Max(
            0,
            PageList.ActualWidth - visibleRight);
        if (leftMargin + rightMargin >= PageList.ActualWidth)
        {
            PageDropIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        PageDropIndicator.Margin = new Thickness(
            leftMargin,
            top,
            rightMargin,
            0);
        PageDropIndicator.Visibility = Visibility.Visible;
        SetPointerCheckHudState(
            insertAfter
                ? "active-target-after"
                : "active-target-before");
    }

    private void RestorePageSelection(PageDragState state)
    {
        if (!IsPageDragContextCurrent(state))
        {
            return;
        }

        ComicPageItemViewModel[] original = state.SelectionSnapshot
            .Where(state.ViewModel.Pages.Contains)
            .ToArray();
        ComicPageItemViewModel? anchor =
            state.SelectionAnchor is not null
                && original.Contains(state.SelectionAnchor)
                ? state.SelectionAnchor
                : original.FirstOrDefault();
        ApplyPageSelection(original, anchor);
    }

    private static bool WouldChangePageOrder(
        IReadOnlyList<Guid> current,
        IReadOnlyCollection<Guid> movingPageIds,
        Guid targetPageId,
        bool insertAfter)
    {
        HashSet<Guid> moving = movingPageIds.ToHashSet();
        if (moving.Count == 0
            || moving.Contains(targetPageId)
            || moving.Any(id => !current.Contains(id)))
        {
            return false;
        }

        Guid[] remaining = current
            .Where(id => !moving.Contains(id))
            .ToArray();
        int targetIndex = Array.IndexOf(remaining, targetPageId);
        if (targetIndex < 0)
        {
            return false;
        }

        Guid[] movingInCurrentOrder = current
            .Where(moving.Contains)
            .ToArray();
        var reordered = new List<Guid>(current.Count);
        int insertion = insertAfter ? targetIndex + 1 : targetIndex;
        reordered.AddRange(remaining.Take(insertion));
        reordered.AddRange(movingInCurrentOrder);
        reordered.AddRange(remaining.Skip(insertion));
        return !reordered.SequenceEqual(current);
    }

    private void SubscribePageDragScrollViewers()
    {
        UnsubscribePageDragScrollViewers();
        if (FindVisualDescendant<ScrollViewer>(PageList) is { } inner)
        {
            _pageDragScrollViewers.Add(inner);
        }

        for (DependencyObject? current =
                 VisualTreeHelper.GetParent(PageList);
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is ScrollViewer viewer
                && !_pageDragScrollViewers.Contains(viewer))
            {
                _pageDragScrollViewers.Add(viewer);
            }
        }

        foreach (ScrollViewer viewer in _pageDragScrollViewers)
        {
            viewer.ViewChanging += OnPageDragScrollViewChanging;
            viewer.ViewChanged += OnPageDragScrollViewChanged;
        }
    }

    private void UnsubscribePageDragScrollViewers()
    {
        foreach (ScrollViewer viewer in _pageDragScrollViewers)
        {
            viewer.ViewChanging -= OnPageDragScrollViewChanging;
            viewer.ViewChanged -= OnPageDragScrollViewChanged;
        }

        _pageDragScrollViewers.Clear();
        _pageDragScrollingViewers.Clear();
    }

    private static T? FindVisualDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child =
                VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }

            if (FindVisualDescendant<T>(child) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private static IEnumerable<T> FindVisualDescendants<T>(
        DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child =
                VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static T? FindVisualDescendantByName<T>(
        DependencyObject root,
        string name)
        where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child =
                VisualTreeHelper.GetChild(root, index);
            if (child is T match
                && StringComparer.Ordinal.Equals(match.Name, name))
            {
                return match;
            }

            if (FindVisualDescendantByName<T>(child, name)
                is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private void OnPageProgressTrackLoaded(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        UpdatePageProgressMarker();
    }

    private void OnPageProgressTrackSizeChanged(
        object sender,
        SizeChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        UpdatePageProgressMarker();
    }

    private void RequestPageProgressMarkerUpdate()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            UpdatePageProgressMarker();
            return;
        }

        DispatcherQueue.TryEnqueue(UpdatePageProgressMarker);
    }

    private void UpdatePageProgressMarker()
    {
        if (_subscribed is null
            || PageProgressTrack.ActualWidth <= 0
            || PageProgressTrack.ActualHeight <= 0)
        {
            PageProgressFill.Width = 0;
            PageProgressFill.Visibility = Visibility.Collapsed;
            PageProgressMarker.Visibility = Visibility.Collapsed;
            return;
        }

        double value = Math.Clamp(_subscribed.PageProgressValue, 0, 1);
        double totalWidth = PageProgressTrack.ActualWidth;
        double markerWidth = Math.Min(
            PageProgressMarkerPreferredWidth,
            totalWidth);
        double markerHeight = PageProgressMarker.Height;
        double advance = ProgressTrackAdvance(
            value,
            markerWidth,
            totalWidth);
        PageProgressMarker.Width = markerWidth;
        Canvas.SetLeft(PageProgressFill, markerWidth / 2d);
        Canvas.SetTop(
            PageProgressFill,
            Math.Max(
                0,
                (PageProgressTrack.ActualHeight
                    - PageProgressFill.Height) / 2d));
        PageProgressFill.Width = advance;
        PageProgressFill.Visibility = Visibility.Visible;
        Canvas.SetLeft(
            PageProgressMarker,
            advance);
        Canvas.SetTop(
            PageProgressMarker,
            Math.Max(
                0,
                (PageProgressTrack.ActualHeight - markerHeight) / 2d));
        PageProgressMarker.Visibility = Visibility.Visible;
    }

    private static double ProgressTrackAdvance(
        double value,
        double markerWidth,
        double totalWidth)
    {
        if (!double.IsFinite(value)
            || !double.IsFinite(markerWidth)
            || !double.IsFinite(totalWidth)
            || markerWidth <= 0
            || totalWidth <= 0)
        {
            return 0;
        }

        return Math.Clamp(value, 0, 1)
            * Math.Max(0, totalWidth - markerWidth);
    }

    private enum PageDropTargetKind
    {
        NoTarget,
        InsideDragGroup,
        Before,
        After
    }

    private sealed class PageDragState(
        uint pointerId,
        ComicPageItemViewModel pressedPage,
        ListViewItem pressedContainer,
        Point startPoint,
        ComicPageItemViewModel[] selectionSnapshot,
        ComicPageItemViewModel? selectionAnchor,
        ComicReaderViewModel viewModel,
        Guid assetId,
        Guid sourceVersionId,
        long orderVersion)
    {
        public uint PointerId { get; } = pointerId;
        public ComicPageItemViewModel PressedPage { get; } = pressedPage;
        public ListViewItem PressedContainer { get; } = pressedContainer;
        public Point StartPoint { get; } = startPoint;
        public ComicPageItemViewModel[] SelectionSnapshot { get; } =
            selectionSnapshot;
        public ComicPageItemViewModel? SelectionAnchor { get; } =
            selectionAnchor;
        public ComicReaderViewModel ViewModel { get; } = viewModel;
        public Guid AssetId { get; } = assetId;
        public Guid SourceVersionId { get; } = sourceVersionId;
        public long OrderVersion { get; } = orderVersion;
        public ComicPageItemViewModel[] DragPages { get; set; } = [];
        public bool IsActive { get; set; }
        public bool PointerInsideList { get; set; } = true;
        public Point LastHostPoint { get; set; } = startPoint;
        public UIElement? CaptureOwner { get; set; }
        public Pointer? CapturedPointer { get; set; }
        public bool CaptureAcquired { get; set; }
        public bool BorrowedCaptureLostDeferred { get; set; }
        public bool RequiresPressedContainerForValidity { get; set; }
        public CancellationTokenSource? Cancellation { get; set; }
    }

    private void OnPageThumbnailLoaded(object sender, RoutedEventArgs args)
    {
        _ = args;
        if (_subscribed is null
            || sender is not FrameworkElement)
        {
            return;
        }

        var element = (FrameworkElement)sender;
        if (element.DataContext is not ComicPageItemViewModel)
        {
            return;
        }

        var page = (ComicPageItemViewModel)element.DataContext;
        _realizedThumbnailElements[page] = element;
        element.Tag ??= page;
        EnsureThumbnailRequest(page, element);
    }

    private void OnPageThumbnailUnloaded(object sender, RoutedEventArgs args)
    {
        _ = args;
        if (sender is not FrameworkElement)
        {
            return;
        }

        var element = (FrameworkElement)sender;
        ThumbnailRequestHandle? request =
            element.Tag as ThumbnailRequestHandle;
        ComicPageItemViewModel? page =
            request?.Page
            ?? element.Tag as ComicPageItemViewModel
            ?? element.DataContext as ComicPageItemViewModel;
        element.Tag = null;
        if (page is null)
        {
            return;
        }

        if (_realizedThumbnailElements.TryGetValue(
                page,
                out FrameworkElement? realized)
            && ReferenceEquals(realized, element))
        {
            _realizedThumbnailElements.Remove(page);
            _deferredThumbnailPages.Served(page);
        }

        if (request is null
            || !ThumbnailRequestOwnership.TryRemoveOwned(
            _thumbnailRequests,
            page,
            request.Cancellation))
        {
            return;
        }

        request.Cancellation.Cancel();
        request.Cancellation.Dispose();
    }

    private void EnsureThumbnailRequest(
        ComicPageItemViewModel page,
        FrameworkElement element)
    {
        if (_subscribed is null
            || !_subscribed.Pages.Contains(page)
            || !_realizedThumbnailElements.TryGetValue(
                page,
                out FrameworkElement? realized)
            || !ReferenceEquals(realized, element)
            || _thumbnailRequests.ContainsKey(page)
            || page.ThumbnailUnavailable)
        {
            return;
        }

        if (page.Thumbnail is not null)
        {
            _deferredThumbnailPages.Served(page);
            _subscribed.TouchThumbnail(page);
            return;
        }

        var cancellation = new CancellationTokenSource();
        var request = new ThumbnailRequestHandle(page, cancellation);
        _thumbnailRequests[page] = cancellation;
        element.Tag = request;
        _ = LoadThumbnailAsync(request);
    }

    private async Task LoadThumbnailAsync(
        ThumbnailRequestHandle request)
    {
        try
        {
            if (_subscribed is not null)
            {
                ComicThumbnailLoadOutcome outcome =
                    await _subscribed.LoadThumbnailAsync(
                    request.Page,
                    request.Cancellation.Token);
                if (_realizedThumbnailElements.ContainsKey(request.Page))
                {
                    if (outcome == ComicThumbnailLoadOutcome.Deferred)
                    {
                        _deferredThumbnailPages.Defer(request.Page);
                    }
                    else
                    {
                        _deferredThumbnailPages.Served(request.Page);
                    }
                }
            }
        }
        finally
        {
            if (ThumbnailRequestOwnership.TryRemoveOwned(
                _thumbnailRequests,
                request.Page,
                request.Cancellation))
            {
                if (_realizedThumbnailElements.TryGetValue(
                        request.Page,
                        out FrameworkElement? element)
                    && element.Tag is ThumbnailRequestHandle current
                    && ReferenceEquals(current, request))
                {
                    element.Tag = request.Page;
                }

                request.Cancellation.Dispose();
            }
        }
    }

    private void OnThumbnailCapacityAvailable(
        object? sender,
        EventArgs args)
    {
        _ = sender;
        _ = args;
        DispatcherQueue.TryEnqueue(ResumeDeferredThumbnailRequests);
    }

    private void ResumeDeferredThumbnailRequests()
    {
        if (_subscribed is null)
        {
            return;
        }

        ComicPageItemViewModel[] deferred =
            _deferredThumbnailPages.Snapshot(
                page =>
                    _subscribed.Pages.Contains(page)
                    && _realizedThumbnailElements.ContainsKey(page));
        foreach (ComicPageItemViewModel page in deferred)
        {
            if (_realizedThumbnailElements.TryGetValue(
                page,
                out FrameworkElement? element))
            {
                EnsureThumbnailRequest(page, element);
            }
        }
    }

    private void ResumeSelectedThumbnailRequests()
    {
        if (_subscribed is null)
        {
            return;
        }

        foreach (ComicPageItemViewModel page in _subscribed.SelectedPages)
        {
            if (_realizedThumbnailElements.TryGetValue(
                page,
                out FrameworkElement? element))
            {
                EnsureThumbnailRequest(page, element);
            }
        }
    }

    private void CancelThumbnailRequests()
    {
        foreach ((ComicPageItemViewModel page, FrameworkElement element)
            in _realizedThumbnailElements)
        {
            element.Tag = null;
            _deferredThumbnailPages.Served(page);
        }

        _realizedThumbnailElements.Clear();
        _deferredThumbnailPages.Clear();
        foreach (CancellationTokenSource request in _thumbnailRequests.Values)
        {
            request.Cancel();
            request.Dispose();
        }

        _thumbnailRequests.Clear();
    }

    private static ListViewItem? FindPageContainer(
        DependencyObject? element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is ListViewItem item)
            {
                return item;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private sealed record ThumbnailRequestHandle(
        ComicPageItemViewModel Page,
        CancellationTokenSource Cancellation);

    private sealed class ReadingViewportRestore(
        Guid pageId,
        long presentationGeneration,
        ImageSource image,
        double pageOffset)
    {
        public Guid PageId { get; } = pageId;
        public long PresentationGeneration { get; } =
            presentationGeneration;
        public ImageSource Image { get; } = image;
        public double PageOffset { get; } =
            ReadingPageViewportPosition.ClampNormalized(pageOffset);
        public int Attempts { get; set; }

        public bool Matches(
            PageImagePresentation presentation,
            Guid? currentPageId) =>
            currentPageId == PageId
            && presentation.Generation == PresentationGeneration
            && ReferenceEquals(
                presentation.ManagedSource,
                Image);
    }

    private sealed class ContinuousNavigationRestore(
        ComicReaderViewModel viewModel,
        long requestVersion,
        Guid pageId,
        double pageOffset)
    {
        public ComicReaderViewModel ViewModel { get; } = viewModel;
        public long RequestVersion { get; } = requestVersion;
        public Guid PageId { get; } = pageId;
        public double PageOffset { get; } =
            ReadingPageViewportPosition.ClampNormalized(pageOffset);
        public bool ScrollIntoViewRequested { get; set; }
        public int Attempts { get; set; }
    }

    private sealed class PageImagePresentation(
        Image image,
        ImageSource managedSource,
        long generation)
    {
        public Image Image { get; } = image;
        public ImageSource ManagedSource { get; } = managedSource;
        public long Generation { get; } = generation;
        public XamlRoot? XamlRoot { get; set; }
        public bool XamlRootSubscribed { get; set; }
        public bool Confirmed { get; set; }
        public bool Failed { get; set; }
    }

    private void OnOpenEditorClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (!CanExpand || _subscribed is null)
        {
            return;
        }

        OpenEditorRequested?.Invoke(this, EventArgs.Empty);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(
        int index,
        uint dpi);
}

internal enum ComicPageListUndoRedoShortcut
{
    None,
    Undo,
    Redo
}

internal enum ComicReadingCanvasNavigation
{
    None,
    PreviousPage,
    NextPage
}
