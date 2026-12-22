using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Reading;
using TraceFold.Media.Desktop.Services;
using Windows.Foundation;
using Windows.System;
using Windows.UI.ViewManagement;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class LibraryPage : Page
{
    private const int MaximumEBookPdfZoomRestoreAttempts = 2;
    private const int MaximumEBookPdfRotationSettlementPasses = 2;
    private const int BookmarkSearchDrawerFocusMode = 1;
    private const int SuppressDrawerFocusMode = 2;
    private static readonly string[] EpubTextControlBackgroundResourceKeys =
    [
        "TextControlBackground",
        "TextControlBackgroundPointerOver",
        "TextControlBackgroundFocused",
        "TextControlBackgroundDisabled"
    ];
    private static readonly string[] EpubTextControlForegroundResourceKeys =
    [
        "TextControlForeground",
        "TextControlForegroundPointerOver",
        "TextControlForegroundFocused",
        "TextControlForegroundDisabled"
    ];
    private bool _synchronizingPickers;
    private bool _synchronizingGridSelection;
    private bool _synchronizingSortControls;
    private bool _synchronizingSearchScopeControls;
    private bool _subscribedToAppliedQuery;
    private bool _subscribedToReadingProgressRefresh;
    private bool _subscribedToEBookReaderPresentation;
    private bool _restoreListFocusAfterRefresh;
    private long _userGridSelectionGeneration;
    private readonly ComicEditorWindowCoordinator _comicEditors;
    private readonly ReadingProgressWindowCoordinator? _readingProgress;
    private readonly EBookPdfReaderViewModel _ebookReader;
    private readonly EBookBookmarkSearchViewModel _ebookBookmarkSearch;
    private readonly IUiStringProvider _strings;
    private readonly EBookReaderPaletteBrushState _epubPaletteBrushState;
    private readonly SemaphoreSlim _pageLifecycleGate = new(1, 1);
    private EBookReaderSystemThemeNotifications?
        _ebookSystemThemeNotifications;
    private CancellationTokenSource? _pageOperationCancellation;
    private CancellationTokenSource? _comicEditorOpeningCancellation;
    private long _pageLifetimeGeneration;
    private long _pendingReadingProgressCommitGeneration;
    private int _readingProgressRefreshPending;
    private int _readingProgressRefreshRunning;
    private Task? _readingProgressRefreshTask;
    private int _comicReaderRetryInFlight;
    private int _selectionReplayPending;
    private readonly LibraryProgrammaticSelectionPresentationState
        _programmaticSelection = new();
    private long _programmaticSelectionPresentationGeneration;
    private long _subscribedEBookReaderPresentationGeneration;
    private long _subscribedEBookPaletteThemeGeneration;
    private bool _subscribedToEBookPaletteThemeChanges;
    private readonly PdfReaderZoomSessionState
        _ebookPdfZoomSessionState = new();
    private readonly EBookPdfZoomRetentionState
        _ebookPdfZoomRetention = new();
    private readonly EBookPdfFitCarryState
        _ebookPdfFitCarry = new();
    private EBookPdfZoomRestoreRequest? _ebookPdfZoomRestoreRequest;
    private long _ebookPdfObservedReaderSessionGeneration;
    private bool _ebookPdfPointerGesturePending;
    private double _ebookPdfPointerGestureStartZoom = double.NaN;
    private readonly EBookPdfFitRequestState _ebookPdfFitRequests = new();
    private EBookPdfFitRequest? _ebookPdfFitRequest;
    private readonly PdfReaderRotationRequestState
        _ebookPdfRotationRequestState = new();
    private readonly PdfReaderRotationLayoutRecoveryState
        _ebookPdfRotationLayoutRecovery = new();
    private EBookPdfRotationMeasurement? _ebookPdfRotationMeasurement;
    private EBookPdfRotationRequest? _ebookPdfRotationRequest;
    private int _ebookPdfRotationMutationDepth;
    private int _ebookBookmarkTargetSelectionInFlight;
    private int _pendingInspectorDrawerOpenFocusMode;

    public LibraryPage(
        LibraryViewModel viewModel,
        ITaxonomyService taxonomyService,
        ComicEditorWindowCoordinator comicEditors,
        EBookPdfReaderViewModel ebookReader,
        EBookBookmarkSearchViewModel ebookBookmarkSearch,
        IUiStringProvider strings,
        ReadingProgressWindowCoordinator? readingProgress = null)
    {
        ViewModel = viewModel;
        _comicEditors = comicEditors
            ?? throw new ArgumentNullException(nameof(comicEditors));
        _ebookReader = ebookReader
            ?? throw new ArgumentNullException(nameof(ebookReader));
        _ebookBookmarkSearch = ebookBookmarkSearch
            ?? throw new ArgumentNullException(nameof(ebookBookmarkSearch));
        _ebookBookmarkSearch.SearchStateChanged +=
            OnEBookBookmarkSearchStateChanged;
        ViewModel.PropertyChanged +=
            OnLibraryViewModelPropertyChangedForBookmarkOpen;
        _readingProgress = readingProgress;
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        InitializeComponent();
        AddEBookPdfOemZoomAccelerators();
        AddEBookPdfZoomPointerTracking();
        UpdateEBookPdfZoomValue(PdfReaderZoomPolicy.DefaultZoom);
        _epubPaletteBrushState = new EBookReaderPaletteBrushState(
            EpubTextControlBackgroundResourceKeys
                .Select(key => new SolidColorBrushPaletteColorTarget(
                    (SolidColorBrush)EBookChapterText.Resources[key]))
                .ToArray(),
            EpubTextControlForegroundResourceKeys
                .Select(key => new SolidColorBrushPaletteColorTarget(
                    (SolidColorBrush)EBookChapterText.Resources[key]))
                .ToArray());
        ApplyEpubReadingPalette();
        AuthorPicker.ViewModel = new TaxonomyPickerViewModel(taxonomyService)
        {
            Kind = TaxonomyKind.Author
        };
        SeriesPicker.ViewModel = new TaxonomyPickerViewModel(taxonomyService)
        {
            Kind = TaxonomyKind.Series
        };
        TagPicker.ViewModel = new TaxonomyPickerViewModel(taxonomyService)
        {
            Kind = TaxonomyKind.Tag
        };
        ViewModel.GridItemsReplacing += OnGridItemsReplacing;
        ViewModel.GridItemsReplaced += OnGridItemsReplaced;
        ViewModel.SelectionCleared += OnSelectionCleared;
        ViewModel.ProgrammaticSelectionPublished +=
            OnProgrammaticSelectionPublished;
        ComicReaderControl.OpenEditorRequested +=
            OnComicEditorRequested;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public LibraryViewModel ViewModel { get; }

    public EBookPdfReaderViewModel EBookReader => _ebookReader;

    public EBookBookmarkSearchViewModel EBookBookmarkSearch =>
        _ebookBookmarkSearch;

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        long lifetimeGeneration =
            Interlocked.Increment(ref _pageLifetimeGeneration);
        CancellationTokenSource? previousCancellation =
            Interlocked.Exchange(ref _pageOperationCancellation, null);
        previousCancellation?.Cancel();
        previousCancellation?.Dispose();
        await _pageLifecycleGate.WaitAsync();
        CancellationToken cancellationToken = default;
        try
        {
            if (!IsPageLifetimeCurrent(lifetimeGeneration))
            {
                return;
            }

            SubscribeAppliedQuery();
            SubscribeEBookReaderPresentation(lifetimeGeneration);
            if (_ebookReader.PageVisibility == Visibility.Visible)
                QueueEBookPdfRotationLayoutUpdate();
            SubscribeEBookPaletteThemeChanges(lifetimeGeneration);
            SubscribeEBookSystemThemeNotifications(lifetimeGeneration);
            ApplyEpubReadingPalette();
            ViewModel.SetDetailPreviewShutdown(
                (assetId, expectedLease, shutdownCancellationToken) =>
                    PreviewControl.StopIfOwnedByAsync(
                        assetId,
                        expectedLease,
                        shutdownCancellationToken));
            await ViewModel.StopAutomaticRefreshAsync();
            if (!IsPageLifetimeCurrent(lifetimeGeneration))
            {
                ViewModel.SetDetailPreviewShutdown(null);
                return;
            }

            var pageCancellation = new CancellationTokenSource();
            _pageOperationCancellation = pageCancellation;
            cancellationToken = pageCancellation.Token;
            SubscribeReadingProgressRefresh();
            await ViewModel.LoadAsync(
                cancellationToken,
                isCurrent: () =>
                    IsPageLifetimeCurrent(lifetimeGeneration));
            if (!IsPageLifetimeCurrent(lifetimeGeneration)
                || !ReferenceEquals(
                    _pageOperationCancellation,
                    pageCancellation))
            {
                return;
            }

            bool programmaticSelectionCurrent = false;
            LibraryProgrammaticSelectionRequest activeProgrammatic =
                default;
            if (_programmaticSelection.Pending is { } candidate
                && ViewModel.IsProgrammaticSelectionRequestCurrent(
                    candidate))
            {
                programmaticSelectionCurrent = true;
                activeProgrammatic = candidate;
            }
            bool replayGridSelection =
                LibraryProgrammaticSelection.ShouldReplayGridSelection(
                    programmaticSelectionCurrent,
                    Volatile.Read(ref _selectionReplayPending) != 0);
            if (programmaticSelectionCurrent)
            {
                TryApplyProgrammaticSelection(
                    activeProgrammatic,
                    scrollIntoView: true);
                Interlocked.Exchange(ref _selectionReplayPending, 0);
            }
            else if (replayGridSelection)
            {
                Interlocked.Exchange(
                    ref _selectionReplayPending,
                    0);
                ViewModel.ReplaceSelectionFromGrid(
                    LibraryGrid.SelectedItems.Cast<LibraryCardViewModel>());
                await ApplyCurrentSelectionAsync(
                    cancellationToken,
                    () => IsPageLifetimeCurrent(lifetimeGeneration));
                if (!IsPageLifetimeCurrent(lifetimeGeneration)
                    || !ReferenceEquals(
                        _pageOperationCancellation,
                        pageCancellation))
                {
                    Volatile.Write(ref _selectionReplayPending, 1);
                    return;
                }
            }

            await ViewModel.RestoreSelectedComicReaderAsync(
                cancellationToken,
                () => IsPageLifetimeCurrent(lifetimeGeneration));
            if (!IsPageLifetimeCurrent(lifetimeGeneration)
                || !ReferenceEquals(
                    _pageOperationCancellation,
                    pageCancellation))
            {
                return;
            }

            SynchronizeSortControls();
            SynchronizeSearchScopeControl();
            UpdateInspectorButtonVisibility();
            ViewModel.StartAutomaticRefresh();
            ResumeReadingProgressRefreshIfPending();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Volatile.Write(ref _selectionReplayPending, 1);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "LibraryPageLoadFailed");
        }
        finally
        {
            _pageLifecycleGate.Release();
        }
    }

    private async void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CancelPendingComicEditorOpening();
        Interlocked.Increment(
            ref _programmaticSelectionPresentationGeneration);
        _ebookBookmarkSearch.Reset();
        ClearEBookBookmarkSearchNotice();
        Volatile.Write(ref _ebookBookmarkTargetSelectionInFlight, 0);
        Volatile.Write(ref _pendingInspectorDrawerOpenFocusMode, 0);
        _ = Interlocked.Increment(ref _pageLifetimeGeneration);
        CancelEBookPdfFitRequest(clearStatus: false);
        CancelEBookPdfRotationRequest(clearStatus: false);
        _ebookPdfRotationLayoutRecovery.Cancel();
        _ebookPdfRotationMeasurement = null;
        _ebookPdfZoomRetention.Reset();
        _ebookPdfZoomRestoreRequest = null;
        _ebookPdfFitCarry.Reset();
        ClearEBookPdfPointerGesture();
        CancellationTokenSource? pageCancellation =
            Interlocked.Exchange(ref _pageOperationCancellation, null);
        pageCancellation?.Cancel();
        UnsubscribeAppliedQuery();
        UnsubscribeReadingProgressRefresh();
        UnsubscribeEBookReaderPresentation();
        UnsubscribeEBookPaletteThemeChanges();
        UnsubscribeEBookSystemThemeNotifications();
        Interlocked.Exchange(
            ref _readingProgressRefreshPending,
            0);
        Interlocked.Exchange(
            ref _pendingReadingProgressCommitGeneration,
            0);
        ViewModel.InvalidateFilterIntent();
        try
        {
            ViewModel.RefreshCommand.Cancel();
            ViewModel.RemoveMissingRecordCommand.Cancel();
            ViewModel.CompareMissingRecordCommand.Cancel();
            ViewModel.ConfirmMissingRecordReassociationCommand.Cancel();
            ViewModel.InvalidateMissingRecordComparison();
            ViewModel.ArchiveSelectedCommand.Cancel();
            ViewModel.RemoveSelectedCommand.Cancel();
            ViewModel.RestoreSelectedCommand.Cancel();
            ViewModel.ChooseComicFolderForImportCommand.Cancel();
            ViewModel.ConfirmComicFolderImportCommand.Cancel();
            ViewModel.OpenSoftwareImportCommand.Cancel();
            ViewModel.OpenSoftwareLaunchCommand.Cancel();
            ViewModel.ReviewSelectedSoftwareLaunchEntryCommand.Cancel();
            ViewModel.AppendSelectedAudioToQueueCommand.Cancel();
            ViewModel.PlaySelectedAudioAfterCurrentCommand.Cancel();
            ViewModel.CancelSoftwareLaunchReview();
            ViewModel.SavedViews.RefreshCommand.Cancel();
            ViewModel.SavedViews.SaveCurrentCommand.Cancel();
            ViewModel.SavedViews.ApplySelectedCommand.Cancel();
            ViewModel.SavedViews.UpdateSelectedCommand.Cancel();
            ViewModel.SavedViews.RenameSelectedCommand.Cancel();
            ViewModel.SavedViews.DeleteSelectedCommand.Cancel();
            ViewModel.SavedViews
                .RemoveSelectedInvalidReferenceCommand.Cancel();
            ViewModel.SavedViews
                .RemoveInvalidReferencesCommand.Cancel();
            ViewModel.SavedViews.CancelReferenceInspection();
        }
        catch (Exception exception)
        {
            Log.Error(exception, "LibraryPageUnloadCancelFailed");
        }

        await _pageLifecycleGate.WaitAsync();
        try
        {
            try
            {
                await WaitForReadingProgressRefreshAsync();
            }
            catch (Exception exception)
            {
                Log.Error(
                    exception,
                    "LibraryPageUnloadReadingProgressRefreshJoinFailed");
            }

            try
            {
                await ViewModel.WaitForSoftwareImportAsync();
            }
            catch (Exception exception)
            {
                Log.Error(
                    exception,
                    "LibraryPageUnloadSoftwareImportJoinFailed");
            }

            try
            {
                await ViewModel.SavedViews.WaitForActiveReadAsync();
            }
            catch (Exception exception)
            {
                Log.Error(
                    exception,
                    "LibraryPageUnloadSavedViewsReadJoinFailed");
            }

            try
            {
                await ViewModel.StopAutomaticRefreshAsync();
            }
            catch (Exception exception)
            {
                Log.Error(exception, "LibraryPageUnloadRefreshStopFailed");
            }

            try
            {
                await _ebookReader.CloseAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                Log.Error(
                    exception,
                    "EBookReaderUnloadCloseFailed");
            }

            try
            {
                await PreviewControl.StopAsync();
            }
            catch (Exception exception)
            {
                Log.Error(exception, "LibraryPageUnloadPreviewStopFailed");
            }
            ViewModel.SetDetailPreviewShutdown(null);

            try
            {
                await ViewModel.Inspector.Metadata.FlushAsync(
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                Log.Error(exception, "LibraryPageUnloadMetadataFlushFailed");
            }
            finally
            {
                if (ViewModel.Inspector.ComicReader
                    is ComicReaderViewModel comicReader)
                {
                    try
                    {
                        if (!await comicReader.CloseForShutdownAsync(
                                CancellationToken.None))
                        {
                            Log.Error("ComicReaderUnloadCloseIncomplete");
                        }
                    }
                    catch (Exception exception)
                    {
                        Log.Error(
                            exception,
                            "ComicReaderUnloadCloseFailed");
                    }
                }
            }
        }
        finally
        {
            try
            {
                pageCancellation?.Dispose();
                if (ReferenceEquals(
                    _pageOperationCancellation,
                    pageCancellation))
                {
                    _pageOperationCancellation = null;
                }
            }
            catch (Exception exception)
            {
                Log.Error(
                    exception,
                    "LibraryPageUnloadCancellationDisposeFailed");
            }
            _pageLifecycleGate.Release();
        }
    }

    private bool IsPageLifetimeCurrent(long generation) =>
        generation == Volatile.Read(ref _pageLifetimeGeneration)
        && IsLoaded;

    private bool IsSingleGridSelection(Guid assetId) =>
        LibraryGrid.SelectedItems.Count == 1
        && LibraryGrid.SelectedItems[0]
            is LibraryCardViewModel selected
        && selected.Id == assetId
        && ViewModel.Selection.IsSingleSelection
        && ViewModel.Selection.SingleSelectedItem?.Id == assetId
        && ViewModel.SelectedItem?.Id == assetId;

    private void CancelPendingComicEditorOpening() =>
        TryCancelComicEditorOpening(
            Volatile.Read(ref _comicEditorOpeningCancellation));

    private static void TryCancelComicEditorOpening(
        CancellationTokenSource? cancellation)
    {
        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async void OnMissingRecordsButtonClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        await ViewModel.RefreshCommand.ExecuteAsync(null);
    }

    private async void OnReadingProgressOpenClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CancellationTokenSource? pageCancellation =
            _pageOperationCancellation;
        if (pageCancellation is null
            || pageCancellation.IsCancellationRequested)
        {
            return;
        }

        ReadingProgressOpenError.Text = string.Empty;
        ReadingProgressOpenError.Visibility = Visibility.Collapsed;
        if (_readingProgress is null)
        {
            return;
        }

        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        ReadingProgressWindowOpenResult result =
            await _readingProgress.OpenAsync(pageCancellation.Token);
        if (result is not (
                ReadingProgressWindowOpenResult.Failed
                or ReadingProgressWindowOpenResult.CleanupFailed)
            || !IsPageLifetimeCurrent(lifetimeGeneration)
            || !ReferenceEquals(
                pageCancellation,
                _pageOperationCancellation)
            || pageCancellation.IsCancellationRequested)
        {
            return;
        }

        string message = _strings.Get(
            result == ReadingProgressWindowOpenResult.CleanupFailed
                ? UiTextKey.ReadingProgressWindowOpenCleanupFailed
                : UiTextKey.ReadingProgressWindowOpenFailed);
        ReadingProgressOpenError.Text = message;
        AutomationProperties.SetName(
            ReadingProgressOpenError,
            message);
        ReadingProgressOpenError.Visibility = Visibility.Visible;
    }

    private async void OnComicEditorRequested(
        object? sender,
        EventArgs args)
    {
        _ = sender;
        _ = args;
        await OpenComicWindowAsync(ComicReaderSessionMode.Editor);
    }

    private async void OnSavedViewRemoveInvalidReferenceClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        LibrarySavedViewItemViewModel? item =
            ViewModel.SavedViews.SelectedItem;
        LibrarySavedViewInvalidReferenceViewModel[] references =
            ViewModel.SavedViews.SelectedInvalidReferences.ToArray();
        if (item is null || references.Length == 0)
        {
            return;
        }

        Guid itemId = item.Id;
        long itemVersion = item.Version;
        long repairRevision =
            ViewModel.SavedViews.ReferenceRepairRevision;
        SavedViewReference[] referenceIdentities = references
            .Select(reference => new SavedViewReference(
                reference.Kind,
                reference.ReferenceId))
            .ToArray();
        string referenceLines = string.Join(
            Environment.NewLine,
            references.Select((reference, index) =>
                $"{index + 1}. {reference.DisplayText}"));
        var confirmationText = new TextBlock
        {
            IsTextSelectionEnabled = true,
            Text = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.LibrarySavedViewsReferencesConfirmFormat),
                item.Name,
                references.Length,
                referenceLines),
            TextWrapping = TextWrapping.Wrap
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = _strings.Get(
                UiTextKey.LibrarySavedViewsReferenceRepairConfirmTitle),
            Content = new ScrollViewer
            {
                Content = confirmationText,
                MaxHeight = 420,
                VerticalScrollBarVisibility =
                    ScrollBarVisibility.Auto
            },
            PrimaryButtonText = _strings.Get(
                UiTextKey.LibrarySavedViewsReferenceRepairConfirmPrimary),
            CloseButtonText = _strings.Get(
                UiTextKey.LibrarySavedViewsReferenceRepairConfirmCancel),
            DefaultButton = ContentDialogButton.Close
        };
        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "LibrarySavedViewReferenceRepairDialogFailed");
            return;
        }
        if (result != ContentDialogResult.Primary
            || !ViewModel.SavedViews
                .IsReferenceRepairTargetCurrent(
                    itemId,
                    itemVersion,
                    repairRevision,
                    referenceIdentities))
        {
            return;
        }

        await ViewModel.SavedViews
            .RemoveInvalidReferencesCommand
            .ExecuteAsync(null);
    }

    private void OnSavedViewOnlyInapplicableClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is not ToggleButton toggle)
        {
            return;
        }

        ViewModel.SavedViews.SetOnlyInapplicable(toggle.IsChecked == true);
        toggle.IsChecked = ViewModel.SavedViews.ShowOnlyInapplicable;
    }

    private async void OnComicReaderOpenClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        await OpenComicWindowAsync(ComicReaderSessionMode.Reading);
    }

    private async Task OpenComicWindowAsync(
        ComicReaderSessionMode sessionMode)
    {
        ComicReaderViewModel? reader = ViewModel.Inspector.ComicReader;
        CancellationTokenSource? pageCancellation =
            _pageOperationCancellation;
        bool canOpen = sessionMode == ComicReaderSessionMode.Reading
            ? reader?.CanRequestIndependentReader == true
            : reader?.CanRequestIndependentEditor == true;
        if (ViewModel.Inspector.AssetId is not Guid assetId
            || !IsSingleGridSelection(assetId)
            || reader is null
            || !canOpen
            || pageCancellation is null
            || pageCancellation.IsCancellationRequested)
        {
            return;
        }

        if (reader.Volume is not ComicVolumeState volume
            || reader.Binding is not ComicLibraryBinding binding)
        {
            return;
        }

        if (volume.AssetId != assetId)
        {
            ViewModel.Inspector.SetEditorStatusMessage(
                _strings.Get(
                    sessionMode == ComicReaderSessionMode.Reading
                        ? UiTextKey.ComicReaderWindowSourceChanged
                        : UiTextKey.ComicEditorSourceChanged));
            return;
        }

        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        var openingCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                pageCancellation.Token);
        CancellationTokenSource? previousOpeningCancellation =
            Interlocked.Exchange(
                ref _comicEditorOpeningCancellation,
                openingCancellation);
        TryCancelComicEditorOpening(previousOpeningCancellation);
        bool IsEditorResultCurrent() =>
            IsPageLifetimeCurrent(lifetimeGeneration)
            && ReferenceEquals(
                pageCancellation,
                _pageOperationCancellation)
            && !pageCancellation.IsCancellationRequested
            && !openingCancellation.IsCancellationRequested
            && IsSingleGridSelection(assetId)
            && ViewModel.Inspector.AssetId == assetId
            && ReferenceEquals(
                ViewModel.Inspector.ComicReader,
                reader)
            && ReferenceEquals(reader.Volume, volume)
            && ReferenceEquals(reader.Binding, binding);
        try
        {
            ComicEditorTarget target = ComicEditorTarget.Create(
                binding,
                assetId,
                volume.SourceKind,
                volume.SourceVersionId,
                volume.SourceManifest.SourceSha256);
            ComicEditorOpenResult result =
                sessionMode == ComicReaderSessionMode.Reading
                    ? await _comicEditors.OpenReaderAsync(
                        target,
                        ViewModel.Inspector.DisplayName,
                        openingCancellation.Token)
                    : await _comicEditors.OpenAsync(
                        target,
                        ViewModel.Inspector.DisplayName,
                        openingCancellation.Token);
            if (!IsEditorResultCurrent())
            {
                return;
            }

            ViewModel.Inspector.SetEditorStatusMessage(result switch
            {
                ComicEditorOpenResult.Opened
                    or ComicEditorOpenResult.ActivatedExisting =>
                    string.Empty,
                ComicEditorOpenResult.AnotherEditorOpen =>
                    _strings.Get(
                        sessionMode == ComicReaderSessionMode.Reading
                            ? UiTextKey.ComicReaderAnotherWindowOpen
                            : UiTextKey.ComicEditorAnotherOpen),
                ComicEditorOpenResult.TargetChanged =>
                    _strings.Get(
                        sessionMode == ComicReaderSessionMode.Reading
                            ? UiTextKey.ComicReaderWindowSourceChanged
                            : UiTextKey.ComicEditorSourceChanged),
                ComicEditorOpenResult.Unavailable =>
                    _strings.Get(
                        sessionMode == ComicReaderSessionMode.Reading
                            ? UiTextKey.ComicReaderWindowUnavailable
                            : UiTextKey.ComicReaderServiceUnavailable),
                ComicEditorOpenResult.Failed =>
                    _strings.Get(UiTextKey.ComicReaderOpenFailed),
                ComicEditorOpenResult.CleanupFailed =>
                    _strings.Get(
                        sessionMode == ComicReaderSessionMode.Reading
                            ? UiTextKey.ComicReaderWindowCloseFailed
                            : UiTextKey.ComicEditorCloseFailed),
                _ => string.Empty
            });
        }
        catch (Exception exception)
        {
            Log.Error(exception, "ComicEditorWindowOpenFailed");
            if (IsEditorResultCurrent())
            {
                ViewModel.Inspector.SetEditorStatusMessage(
                    _strings.Get(UiTextKey.ComicReaderOpenFailed));
            }
        }
        finally
        {
            Interlocked.CompareExchange(
                ref _comicEditorOpeningCancellation,
                null,
                openingCancellation);
            openingCancellation.Dispose();
        }
    }

    private async void OnComicReaderRetryClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CancellationTokenSource? pageCancellation =
            _pageOperationCancellation;
        if (pageCancellation is null)
        {
            return;
        }
        if (Interlocked.Exchange(
                ref _comicReaderRetryInFlight,
                1) != 0)
        {
            return;
        }

        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        try
        {
            await ViewModel.RestoreSelectedComicReaderAsync(
                pageCancellation.Token,
                () => IsPageLifetimeCurrent(lifetimeGeneration));
        }
        catch (OperationCanceledException)
            when (pageCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Log.Error(exception, "LibraryComicReaderRetryFailed");
        }
        finally
        {
            Volatile.Write(ref _comicReaderRetryInFlight, 0);
        }
    }

    private async void OnSelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_synchronizingGridSelection)
        {
            return;
        }

        Interlocked.Increment(ref _userGridSelectionGeneration);
        ClearEBookBookmarkSearchNotice();
        UpdateEBookBookmarkSearchLibraryContext(
            allowDuringTargetSelection: true);
        IReadOnlyList<Guid> previousIds =
            ViewModel.Selection.SelectedIds;
        LibraryCardViewModel[] previousSelection =
            ViewModel.Items
                .Where(item => previousIds.Contains(item.Id))
                .ToArray();
        if (_ebookReader.IsOpen)
        {
            try
            {
                await _ebookReader.CloseAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                Log.Error(exception, "LibraryEBookReaderSelectionCloseFailed");
                RestoreGridSelection(previousSelection);
                return;
            }
        }

        if (LibraryGrid.SelectedItems.Count != 1
            || LibraryGrid.SelectedItems[0]
                is not LibraryCardViewModel selected
            || selected.Id != ViewModel.Inspector.AssetId)
        {
            CancelPendingComicEditorOpening();
        }
        ViewModel.ReplaceSelectionFromGrid(
            LibraryGrid.SelectedItems.Cast<LibraryCardViewModel>());
        InvalidateProgrammaticSelectionPresentation();
        CancellationTokenSource? pageCancellation =
            _pageOperationCancellation;
        if (pageCancellation is null)
        {
            Volatile.Write(ref _selectionReplayPending, 1);
            return;
        }

        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        Func<bool> isCurrentPage = () =>
            IsPageLifetimeCurrent(lifetimeGeneration);
        try
        {
            await ApplyCurrentSelectionAsync(
                pageCancellation.Token,
                isCurrentPage);
        }
        catch (OperationCanceledException)
            when (pageCancellation.IsCancellationRequested)
        {
            Volatile.Write(ref _selectionReplayPending, 1);
            return;
        }
        if (!IsPageLifetimeCurrent(lifetimeGeneration))
        {
            Volatile.Write(ref _selectionReplayPending, 1);
            return;
        }
    }

    private void RestoreGridSelection(
        IReadOnlyList<LibraryCardViewModel> selectedItems)
    {
        bool wasSynchronizing = _synchronizingGridSelection;
        _synchronizingGridSelection = true;
        try
        {
            LibraryGrid.SelectedItems.Clear();
            foreach (LibraryCardViewModel item in selectedItems)
            {
                if (LibraryGrid.Items.Contains(item))
                {
                    LibraryGrid.SelectedItems.Add(item);
                }
            }
        }
        finally
        {
            _synchronizingGridSelection = wasSynchronizing;
        }
    }

    private async void OnOpenEBookReaderClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CancellationTokenSource? pageCancellation =
            _pageOperationCancellation;
        if (pageCancellation is null
            || pageCancellation.IsCancellationRequested)
        {
            return;
        }
        _ = await OpenSelectedEBookReaderAsync(
            bookmarkHit: null,
            bookmarkRequest: null,
            cancellationToken: pageCancellation.Token,
            isRequestCurrent: null);
    }

    private async void OnEBookBookmarkSearchQuerySubmitted(
        AutoSuggestBox sender,
        AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _ = sender;
        ClearEBookBookmarkSearchNotice();
        _ebookBookmarkSearch.Query = args.QueryText;
        if (_ebookBookmarkSearch.SearchCommand.CanExecute(null))
        {
            await _ebookBookmarkSearch.SearchCommand.ExecuteAsync(null);
        }
    }

    private async void OnEBookBookmarkSearchHitOpenClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is not Button
            {
                DataContext: EBookBookmarkSearchHitViewModel hit
            })
        {
            return;
        }

        ClearEBookBookmarkSearchNotice();
        CancellationTokenSource? pageCancellation =
            _pageOperationCancellation;
        if (pageCancellation is null
            || pageCancellation.IsCancellationRequested)
        {
            return;
        }

        var gridSurface = new LibraryGridSelectionSurface(
            LibraryGrid,
            RestoreGridSelection);
        if (!LibraryProgrammaticSelection.TryCaptureOpenContext(
                ViewModel,
                gridSurface,
                Volatile.Read(ref _userGridSelectionGeneration),
                out EBookBookmarkSearchLibraryContext startingContext))
        {
            return;
        }

        EBookBookmarkSearchOpenStart start =
            _ebookBookmarkSearch.TryBeginOpen(
                hit,
                startingContext,
                pageCancellation.Token);
        if (!start.Succeeded || start.Request is not { } request)
        {
            if (start.Status
                == EBookBookmarkSearchOpenStartStatus
                    .BatchSelectionUnsupported)
            {
                ShowEBookBookmarkSearchNotice(
                    _strings.Get(
                        UiTextKey
                            .EBookBookmarkSearchBatchSelectionUnsupported));
            }
            else if (start.Status
                == EBookBookmarkSearchOpenStartStatus.HitUnavailable)
            {
                ShowEBookBookmarkSearchNotice(
                    _strings.Get(UiTextKey.EBookBookmarkSearchStale));
            }
            return;
        }

        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        try
        {
            if (!await _ebookBookmarkSearch.RevalidateOpenRequestAsync(
                    request,
                    startingContext,
                    request.SearchToken))
            {
                _ebookBookmarkSearch.TryReportStale(request);
                return;
            }
            if (!IsPageLifetimeCurrent(lifetimeGeneration)
                || pageCancellation.IsCancellationRequested
                || !LibraryProgrammaticSelection.TryCaptureOpenContext(
                    ViewModel,
                    gridSurface,
                    Volatile.Read(ref _userGridSelectionGeneration),
                    out EBookBookmarkSearchLibraryContext validatedContext)
                || !_ebookBookmarkSearch.TryPrepareTargetSelection(
                    request,
                    validatedContext))
            {
                return;
            }

            bool selected;
            Volatile.Write(
                ref _ebookBookmarkTargetSelectionInFlight,
                1);
            try
            {
                selected = await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                            ViewModel,
                            gridSurface,
                            hit.AssetId,
                            startingContext,
                            () => Volatile.Read(
                                ref _userGridSelectionGeneration),
                            () => !request.SearchToken
                                .IsCancellationRequested,
                            targetContext =>
                                _ebookBookmarkSearch
                                    .TryConfirmTargetSelection(
                                        request,
                                        targetContext),
                            request.SearchToken);
            }
            finally
            {
                Volatile.Write(
                    ref _ebookBookmarkTargetSelectionInFlight,
                    0);
            }

            if (!IsPageLifetimeCurrent(lifetimeGeneration))
            {
                return;
            }
            if (!selected
                || !LibraryProgrammaticSelection.TryCaptureOpenContext(
                    ViewModel,
                    gridSurface,
                    Volatile.Read(ref _userGridSelectionGeneration),
                    out EBookBookmarkSearchLibraryContext targetContext)
                || !targetContext.IsSingleSelectionFor(hit.AssetId))
            {
                _ebookBookmarkSearch.TryReportTargetUnavailable(
                    request);
                return;
            }
            if (!_ebookBookmarkSearch.TryBeginReaderOpen(
                    request,
                    targetContext,
                    out CancellationToken readerToken))
            {
                _ebookBookmarkSearch.TryReportTargetUnavailable(
                    request);
                return;
            }

            bool IsRequestCurrent()
            {
                return IsPageLifetimeCurrent(lifetimeGeneration)
                    && !pageCancellation.IsCancellationRequested
                    && LibraryProgrammaticSelection.TryCaptureOpenContext(
                        ViewModel,
                        gridSurface,
                        Volatile.Read(
                            ref _userGridSelectionGeneration),
                        out EBookBookmarkSearchLibraryContext
                            currentContext)
                    && _ebookBookmarkSearch.IsOpenRequestCurrent(
                        request,
                        currentContext);
            }

            _ = await OpenSelectedEBookReaderAsync(
                hit.Source,
                request,
                readerToken,
                IsRequestCurrent);
        }
        catch (OperationCanceledException)
            when (pageCancellation.IsCancellationRequested
                || request.SearchToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _ebookBookmarkSearch.TryReportOpenFailed(request);
            Log.Error(
                exception,
                "LibraryEBookBookmarkSearchOpenFailed");
        }
        finally
        {
            _ebookBookmarkSearch.EndOpen(request);
        }
    }

    private async void OnEBookBookmarkSearchHitPreviewClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is not Button
            {
                DataContext: EBookBookmarkSearchHitViewModel hit
            })
        {
            return;
        }

        CancellationTokenSource? pageCancellation =
            _pageOperationCancellation;
        if (pageCancellation is null
            || pageCancellation.IsCancellationRequested)
        {
            return;
        }

        await _ebookBookmarkSearch.ToggleSelectionPreviewAsync(
            hit,
            pageCancellation.Token);
    }

    private async Task<bool> OpenSelectedEBookReaderAsync(
        EBookReaderBookmarkSearchHit? bookmarkHit,
        EBookBookmarkSearchOpenRequest? bookmarkRequest,
        CancellationToken cancellationToken,
        Func<bool>? isRequestCurrent)
    {
        LibraryCardViewModel? selected = ViewModel.SelectedItem;
        if (cancellationToken.IsCancellationRequested
            || selected is not
            {
                Card.MediaKind: MediaKind.EBook,
                IsActiveLifecycle: true
            }
            || !IsSingleGridSelection(selected.Id)
            || (bookmarkHit is null) != (bookmarkRequest is null)
            || bookmarkHit is not null
                && (bookmarkRequest is null
                    || selected.Id != bookmarkHit.AssetId))
        {
            if (bookmarkRequest is not null
                && isRequestCurrent?.Invoke() != false)
            {
                _ebookBookmarkSearch.TryReportTargetUnavailable(
                    bookmarkRequest);
            }
            return false;
        }

        EBookFormat? format = Path.GetExtension(
                selected.Card.ActualFilename) switch
            {
                var extension when extension.Equals(
                    ".pdf",
                    StringComparison.OrdinalIgnoreCase) =>
                    EBookFormat.Pdf,
                var extension when extension.Equals(
                    ".epub",
                    StringComparison.OrdinalIgnoreCase) =>
                    EBookFormat.Epub,
                _ => null
            };
        if (format is null
            || bookmarkHit is not null
                && bookmarkHit.Format != format.Value)
        {
            if (bookmarkRequest is not null
                && isRequestCurrent?.Invoke() != false)
            {
                _ebookBookmarkSearch.TryReportStale(bookmarkRequest);
            }
            return false;
        }

        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        try
        {
            EBookReaderBookmarkOpenResult opened = bookmarkHit is null
                ? new EBookReaderBookmarkOpenResult(
                    await _ebookReader.OpenAsync(
                        selected.Id,
                        selected.MetadataVersion,
                        format.Value,
                        cancellationToken),
                    BookmarkApplied: false)
                : await _ebookReader.OpenAtBookmarkAsync(
                    selected.Id,
                    selected.MetadataVersion,
                    format.Value,
                    bookmarkHit,
                    cancellationToken);
            bool isTargetCurrent =
                IsPageLifetimeCurrent(lifetimeGeneration)
                && IsSingleGridSelection(selected.Id)
                && isRequestCurrent?.Invoke() != false;
            EBookBookmarkOpenAcceptance acceptance =
                await LibraryProgrammaticSelection.CompleteOpenedResultAsync(
                    opened,
                    isTargetCurrent,
                    opened.Ticket is { } ticket
                        ? () => _ebookReader.CloseIfCurrentAsync(
                            ticket,
                            CancellationToken.None)
                        : null,
                    bookmarkRequest is not null
                        ? bookmarkApplied =>
                        {
                            _ = _ebookBookmarkSearch.TryReportOpened(
                                bookmarkRequest,
                                bookmarkApplied);
                        }
                        : null);
            if (bookmarkRequest is not null
                && !acceptance.Succeeded
                && !acceptance.ShouldClose
                && isRequestCurrent?.Invoke() != false)
            {
                _ebookBookmarkSearch.TryReportOpenFailed(
                    bookmarkRequest);
            }
            return acceptance.Succeeded;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            if (bookmarkRequest is not null
                && isRequestCurrent?.Invoke() != false)
            {
                _ebookBookmarkSearch.TryReportOpenFailed(bookmarkRequest);
            }
            Log.Error(exception, "LibraryEBookReaderOpenFailed");
            return false;
        }
    }

    private void OnEBookBookmarkSearchStateChanged(
        object? sender,
        EventArgs args)
    {
        _ = sender;
        _ = args;
        ClearEBookBookmarkSearchNotice();
    }

    private void OnLibraryViewModelPropertyChangedForBookmarkOpen(
        object? sender,
        PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName != nameof(LibraryViewModel.SelectedItem))
        {
            return;
        }

        _ebookBookmarkSearch.CancelSelectionPreview();
        UpdateEBookBookmarkSearchLibraryContext();
    }

    private void UpdateEBookBookmarkSearchLibraryContext(
        bool allowDuringTargetSelection = false)
    {
        if (!allowDuringTargetSelection
            && Volatile.Read(ref _ebookBookmarkTargetSelectionInFlight) != 0)
        {
            return;
        }

        long userSelectionGeneration =
            Volatile.Read(ref _userGridSelectionGeneration);
        if (LibraryGrid is null)
        {
            _ebookBookmarkSearch.UpdateLibraryContext(
                new(-1, null, userSelectionGeneration));
            return;
        }
        if (!LibraryProgrammaticSelection.TryCaptureOpenContext(
                ViewModel,
                new LibraryGridSelectionSurface(
                    LibraryGrid,
                    RestoreGridSelection),
                userSelectionGeneration,
                out EBookBookmarkSearchLibraryContext context))
        {
            context = new(-1, null, userSelectionGeneration);
        }
        _ebookBookmarkSearch.UpdateLibraryContext(context);
    }

    private void ShowEBookBookmarkSearchNotice(string message)
    {
        EBookBookmarkSearchNotice.Text = message;
        AutomationProperties.SetName(
            EBookBookmarkSearchNotice,
            message);
        EBookBookmarkSearchNotice.Visibility = Visibility.Visible;
    }

    private void ClearEBookBookmarkSearchNotice()
    {
        if (EBookBookmarkSearchNotice is null)
        {
            return;
        }
        EBookBookmarkSearchNotice.Text = string.Empty;
        AutomationProperties.SetName(
            EBookBookmarkSearchNotice,
            string.Empty);
        EBookBookmarkSearchNotice.Visibility = Visibility.Collapsed;
    }

    private void OnEBookBookmarkSearchToggleClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is not ToggleButton toggle)
        {
            return;
        }

        if (toggle.IsChecked == true)
        {
            ExpandEBookBookmarkSearch();
        }
        else
        {
            CollapseEBookBookmarkSearch();
        }
        toggle.IsChecked = _ebookBookmarkSearch.IsExpanded;
    }

    private void OnEBookBookmarkSearchCloseClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CollapseEBookBookmarkSearch();
    }

    private void ExpandEBookBookmarkSearch()
    {
        ClearEBookBookmarkSearchNotice();
        _ebookBookmarkSearch.Expand();
        if (WorkspaceHost.LayoutMode == WorkspaceLayoutMode.Compact
            && !WorkspaceHost.IsDrawerOpen)
        {
            Volatile.Write(
                ref _pendingInspectorDrawerOpenFocusMode,
                BookmarkSearchDrawerFocusMode);
            WorkspaceHost.OpenDrawer();
            if (!WorkspaceHost.IsDrawerOpen)
            {
                Volatile.Write(
                    ref _pendingInspectorDrawerOpenFocusMode,
                    0);
            }
            return;
        }
        ScheduleFocusEBookBookmarkSearch();
    }

    private void CollapseEBookBookmarkSearch()
    {
        _ebookBookmarkSearch.Collapse();
        ClearEBookBookmarkSearchNotice();
        bool isCompact = WorkspaceHost.LayoutMode
            == WorkspaceLayoutMode.Compact;
        bool keepDrawerOpen = isCompact
            && WorkspaceHost.IsDrawerOpen
            && ViewModel.Selection.HasSelection;
        if (isCompact
            && WorkspaceHost.IsDrawerOpen
            && !keepDrawerOpen)
        {
            WorkspaceHost.CloseDrawer();
        }
        if (!IsLoaded)
        {
            return;
        }
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsLoaded)
            {
                return;
            }
            if (keepDrawerOpen)
            {
                if (EBookBookmarkSearchInspectorToggleButton.Visibility
                    == Visibility.Visible)
                {
                    EBookBookmarkSearchInspectorToggleButton.Focus(
                        FocusState.Programmatic);
                }
                else
                {
                    LibraryInspectorHeading.Focus(
                        FocusState.Programmatic);
                }
            }
            else
            {
                EBookBookmarkSearchToggleButton.Focus(
                    FocusState.Programmatic);
            }
        });
    }

    private void ScheduleFocusEBookBookmarkSearch()
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsLoaded || !_ebookBookmarkSearch.IsExpanded)
            {
                return;
            }
            EBookBookmarkSearchPanel.StartBringIntoView();
            EBookBookmarkSearchBox.Focus(FocusState.Programmatic);
        });
    }

    private async void OnEBookReaderNavigationPositionKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter)
            return;

        args.Handled = true;
        if (sender is TextBox input)
            _ebookReader.NavigationPositionText = input.Text;
        if (_ebookReader.JumpToNavigationPositionCommand.CanExecute(null))
        {
            await _ebookReader.JumpToNavigationPositionCommand.ExecuteAsync(null);
        }
    }

    private async void OnEBookReaderBookmarkRenameKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter)
            return;

        args.Handled = true;
        if (sender is TextBox input)
            _ebookReader.BookmarkRenameLabel = input.Text;
        if (_ebookReader.RenameBookmarkCommand.CanExecute(null))
        {
            await _ebookReader.RenameBookmarkCommand.ExecuteAsync(null);
        }
    }

    private void OnEBookChapterTextSelectionChanged(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (!ReferenceEquals(sender, EBookChapterText)
            || !_ebookReader.IsOpen
            || _ebookReader.ActiveFormat != EBookFormat.Epub)
        {
            return;
        }

        int version = _ebookReader.ChapterSelectionVersion;
        if (!EBookTextSelectionMapper.TryMapVerifiedSelection(
                EBookChapterText.Text,
                EBookChapterText.SelectionStart,
                EBookChapterText.SelectionLength,
                EBookChapterText.SelectedText,
                _ebookReader.ChapterText,
                out int publishedStart0,
                out int publishedLength))
        {
            _ebookReader.ObserveChapterTextSelection(0, 0);
            _ebookReader.RejectBookmarkSelectionPresentation(version);
            return;
        }

        _ebookReader.ObserveChapterTextSelection(
            publishedStart0,
            publishedLength);
    }

    private async Task ApplyCurrentSelectionAsync(
        CancellationToken cancellationToken,
        Func<bool> isCurrent)
    {
        if (!isCurrent())
        {
            return;
        }
        if (ViewModel.Selection.IsSingleSelection)
        {
            await ViewModel.SelectAsync(
                ViewModel.Selection.SingleSelectedItem,
                cancellationToken,
                isCurrent);
            if (!isCurrent())
            {
                return;
            }
            SynchronizePickers();
        }
        else
        {
            await ViewModel.SelectAsync(
                null,
                cancellationToken,
                isCurrent);
        }
        if (!isCurrent())
        {
            return;
        }
        if (!ViewModel.Selection.HasSelection)
        {
            WorkspaceHost.CloseDrawer();
        }
    }

    private void OnGridItemsReplacing(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        _synchronizingGridSelection = true;
        _restoreListFocusAfterRefresh = IsFocusWithinLibraryList();
    }

    private void OnGridItemsReplaced(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        try
        {
            HashSet<Guid> selectedIds = ViewModel.Selection.SelectedIds.ToHashSet();
            LibraryGrid.SelectedItems.Clear();
            foreach (LibraryCardViewModel item in ViewModel.Items)
            {
                if (selectedIds.Contains(item.Id))
                {
                    LibraryGrid.SelectedItems.Add(item);
                }
            }
        }
        finally
        {
            _synchronizingGridSelection = false;
        }

        if (LibraryGrid.SelectedItems.Count != 1
            || LibraryGrid.SelectedItems[0]
                is not LibraryCardViewModel selected
            || selected.Id != ViewModel.Inspector.AssetId)
        {
            CancelPendingComicEditorOpening();
        }
        if (_programmaticSelection.Pending is
                { } activeProgrammaticSelection
            && ViewModel.IsProgrammaticSelectionRequestCurrent(
                activeProgrammaticSelection)
            && TryApplyProgrammaticSelection(
                activeProgrammaticSelection,
                scrollIntoView: true))
        {
            Interlocked.Exchange(ref _selectionReplayPending, 0);
        }
        if (_restoreListFocusAfterRefresh)
        {
            _restoreListFocusAfterRefresh = false;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (IsLoaded)
                {
                    FocusSelectedLibraryItem();
                }
            });
        }
    }

    private void OnSelectionCleared(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel.Selection.HasSelection)
        {
            return;
        }

        CancelPendingComicEditorOpening();
        InvalidateProgrammaticSelectionPresentation();
        bool wasSynchronizing = _synchronizingGridSelection;
        _synchronizingGridSelection = true;
        try
        {
            LibraryGrid.SelectedItems.Clear();
        }
        finally
        {
            _synchronizingGridSelection = wasSynchronizing;
        }
        ClearEBookBookmarkSearchNotice();
        UpdateEBookBookmarkSearchLibraryContext();
    }

    private async void OnSelectAllAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        args.Handled = true;
        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        LibraryViewModel.LifecycleSelectAllTicket selectAllTicket =
            ViewModel.CaptureLifecycleSelectAllTicket();
        if (ViewModel.HasMoreLifecycleItems)
        {
            if (!await ViewModel.LoadAllLifecycleItemsAsync(
                    CancellationToken.None))
            {
                return;
            }
        }
        if (!IsPageLifetimeCurrent(lifetimeGeneration)
            || !ViewModel.IsLifecycleSelectAllTicketCurrent(
                selectAllTicket))
        {
            return;
        }
        LibraryGrid.SelectAll();
    }

    private void OnClearSelectionAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        if (WorkspaceHost.IsDrawerOpen)
        {
            WorkspaceHost.CloseDrawer();
        }
        else
        {
            LibraryGrid.SelectedItems.Clear();
        }

        args.Handled = true;
    }

    private void OnLibraryContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        _ = sender;
        if (args.Item is LibraryCardViewModel card && args.ItemContainer is not null)
        {
            AutomationProperties.SetName(args.ItemContainer, card.AccessibleName);
        }
    }

    private void OnInspectorOpenClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        Volatile.Write(ref _pendingInspectorDrawerOpenFocusMode, 0);
        WorkspaceHost.OpenDrawer();
    }

    private void OnInspectorCloseClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        WorkspaceHost.CloseDrawer();
    }

    private void OnInspectorDrawerOpened(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        int focusMode = Interlocked.Exchange(
            ref _pendingInspectorDrawerOpenFocusMode,
            0);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsLoaded || !WorkspaceHost.IsDrawerOpen)
            {
                return;
            }

            WorkspaceHost.UpdateLayout();
            if (focusMode == BookmarkSearchDrawerFocusMode
                && _ebookBookmarkSearch.IsExpanded)
            {
                EBookBookmarkSearchPanel.StartBringIntoView();
                EBookBookmarkSearchBox.Focus(FocusState.Programmatic);
            }
            else if (focusMode != SuppressDrawerFocusMode)
            {
                LibraryInspectorHeading.Focus(FocusState.Programmatic);
            }
        });
    }

    private void OnInspectorDrawerClosed(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        if (_ebookBookmarkSearch.IsExpanded)
        {
            _ebookBookmarkSearch.Collapse();
            ClearEBookBookmarkSearchNotice();
        }
        if (IsLoaded)
        {
            FocusSelectedLibraryItem();
        }
    }

    private void OnWorkspaceLayoutModeChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        UpdateInspectorButtonVisibility();
        if (WorkspaceHost.LayoutMode == WorkspaceLayoutMode.Compact
            && _ebookBookmarkSearch.IsExpanded
            && !WorkspaceHost.IsDrawerOpen)
        {
            Volatile.Write(
                ref _pendingInspectorDrawerOpenFocusMode,
                SuppressDrawerFocusMode);
            WorkspaceHost.OpenDrawer();
            if (!WorkspaceHost.IsDrawerOpen)
            {
                Volatile.Write(
                    ref _pendingInspectorDrawerOpenFocusMode,
                    0);
            }
        }
    }

    /// <summary>
    /// Layout-mode changes only show or hide the compact drawer affordances; they never
    /// reload, refilter or flush anything.
    /// </summary>
    private void UpdateInspectorButtonVisibility()
    {
        Visibility visibility = WorkspaceHost.LayoutMode == WorkspaceLayoutMode.Compact
            ? Visibility.Visible
            : Visibility.Collapsed;
        LibraryInspectorOpenButton.Visibility = visibility;
        LibraryInspectorCloseButton.Visibility = visibility;
    }

    private void OnProgrammaticSelectionPublished(
        LibraryProgrammaticSelectionRequest request)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            AcceptProgrammaticSelection(request);
            return;
        }

        DispatcherQueue.TryEnqueue(
            () => AcceptProgrammaticSelection(request));
    }

    private void AcceptProgrammaticSelection(
        LibraryProgrammaticSelectionRequest request)
    {
        if (!ViewModel.IsProgrammaticSelectionRequestCurrent(request))
            return;

        _programmaticSelection.Publish(request);
        Interlocked.Increment(
            ref _programmaticSelectionPresentationGeneration);
        Interlocked.Exchange(ref _selectionReplayPending, 0);
        if (IsLoaded)
        {
            TryApplyProgrammaticSelection(
                request,
                scrollIntoView: true);
        }
    }

    private bool TryApplyProgrammaticSelection(
        LibraryProgrammaticSelectionRequest request,
        bool scrollIntoView)
    {
        if (!IsLoaded
            || !ViewModel.IsProgrammaticSelectionRequestCurrent(request))
        {
            return false;
        }

        LibraryCardViewModel? target = ViewModel.Items.FirstOrDefault(
            item => item.Id == request.AssetId);
        if (target is null)
            return false;

        var surface = new LibraryGridSelectionSurface(
            LibraryGrid,
            RestoreGridSelection);
        if (!LibraryProgrammaticSelection.SynchronizePublishedSelection(
                ViewModel,
                surface,
                request))
        {
            return false;
        }

        if (!_programmaticSelection.TryConsume(request))
            return false;
        if (scrollIntoView)
            ScheduleProgrammaticSelectionPresentation(request);
        return true;
    }

    private void ScheduleProgrammaticSelectionPresentation(
        LibraryProgrammaticSelectionRequest request)
    {
        long presentationGeneration = Interlocked.Increment(
            ref _programmaticSelectionPresentationGeneration);
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (presentationGeneration
                    != Volatile.Read(
                        ref _programmaticSelectionPresentationGeneration))
            {
                return;
            }

            LibraryCardViewModel? target =
                CurrentProgrammaticSelectionTarget(request);
            if (target is null)
            {
                return;
            }

            LibraryGrid.ScrollIntoView(
                target,
                ScrollIntoViewAlignment.Leading);
            LibraryGrid.UpdateLayout();
            LibraryCardViewModel? layoutTarget =
                CurrentProgrammaticSelectionTarget(request);
            if (presentationGeneration
                    == Volatile.Read(
                        ref _programmaticSelectionPresentationGeneration)
                && layoutTarget is not null
                && ReferenceEquals(layoutTarget, target))
            {
                LibraryGrid.ScrollIntoView(
                    layoutTarget,
                    ScrollIntoViewAlignment.Leading);
            }
        });
    }

    private LibraryCardViewModel? CurrentProgrammaticSelectionTarget(
        LibraryProgrammaticSelectionRequest request)
    {
        if (!IsLoaded
            || !ViewModel.IsProgrammaticSelectionRequestCurrent(request))
        {
            return null;
        }

        LibraryCardViewModel? target = ViewModel.Items.FirstOrDefault(
            item => item.Id == request.AssetId);
        if (target is null
            || LibraryGrid.SelectedItems.Count != 1
            || LibraryGrid.SelectedItems[0]
                is not LibraryCardViewModel selected
            || !ReferenceEquals(selected, target)
            || !ReferenceEquals(ViewModel.SelectedItem, target)
            || !ReferenceEquals(
                ViewModel.Selection.SingleSelectedItem,
                target))
        {
            return null;
        }

        return target;
    }

    private void InvalidateProgrammaticSelectionPresentation()
    {
        Interlocked.Increment(
            ref _programmaticSelectionPresentationGeneration);
        _programmaticSelection.Clear();
    }

    private void FocusSelectedLibraryItem()
    {
        LibraryCardViewModel? item = ViewModel.Selection.SingleSelectedItem;
        if (item is null && ViewModel.Selection.HasSelection)
        {
            Guid firstId = ViewModel.Selection.SelectedIds[0];
            item = ViewModel.Items.FirstOrDefault(card => card.Id == firstId);
        }

        if (item is null)
        {
            LibraryGrid.Focus(FocusState.Programmatic);
            return;
        }

        FocusLibraryItem(item);
    }

    private void FocusLibraryItem(LibraryCardViewModel item)
    {
        LibraryGrid.ScrollIntoView(item);
        LibraryGrid.UpdateLayout();
        if (LibraryGrid.ContainerFromItem(item) is ListViewItem container)
        {
            container.Focus(FocusState.Programmatic);
        }
        else
        {
            // A virtualized row may be realized only after the next layout pass.
            LibraryGrid.Focus(FocusState.Programmatic);
        }
    }

    private bool IsFocusWithinLibraryList()
    {
        if (XamlRoot is null)
        {
            return false;
        }

        DependencyObject? focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (focused is not null)
        {
            if (ReferenceEquals(focused, LibraryGrid))
            {
                return true;
            }

            focused = VisualTreeHelper.GetParent(focused);
        }

        return false;
    }

    private void OnClearSelectionClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        LibraryGrid.SelectedItems.Clear();
    }

    private async void OnBatchEditClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        await ViewModel.BatchEditCommand.ExecuteAsync(null);
        LibraryGrid.Focus(FocusState.Programmatic);
    }

    private async void OnUndoBatchClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        await ViewModel.UndoBatchCommand.ExecuteAsync(null);
        LibraryGrid.Focus(FocusState.Programmatic);
    }

    private async void OnSortSelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_synchronizingSortControls
            || !TryReadSelection(SortFieldSelector, out LibrarySortField field)
            || !TryReadSelection(
                SortDirectionSelector,
                out LibrarySortDirection direction))
        {
            return;
        }

        await ViewModel.ChangeSortAsync(field, direction, CancellationToken.None);
        SynchronizeSortControls();
    }

    private async void OnSearchScopeSelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_synchronizingSearchScopeControls
            || !TryReadSelection(
                SearchScopeSelector,
                out LibrarySearchScope searchScope))
        {
            return;
        }

        try
        {
            await ViewModel.ApplySearchScopeAsync(
                searchScope,
                CancellationToken.None);
        }
        finally
        {
            SynchronizeSearchScopeControl();
        }
    }

    private void OnFilterButtonClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        ViewModel.Filter.BeginEdit();
        SelectTaggedItem(MediaFilterSelector, ViewModel.Filter.Media.ToString());
        SelectTaggedItem(
            DisplayNameFilterSelector,
            ViewModel.Filter.DisplayName.ToString());
        SelectTaggedItem(
            LifecycleStateSelector,
            ViewModel.Filter.LifecycleState.ToString());
        SelectTaggedItem(
            ReadingProgressFilterSelector,
            ViewModel.Filter.ReadingProgress.ToString());
    }

    private void SubscribeAppliedQuery()
    {
        if (_subscribedToAppliedQuery)
        {
            return;
        }

        ViewModel.Filter.AppliedQueryChanged += OnAppliedQueryChanged;
        _subscribedToAppliedQuery = true;
    }

    private void UnsubscribeAppliedQuery()
    {
        if (!_subscribedToAppliedQuery)
        {
            return;
        }

        ViewModel.Filter.AppliedQueryChanged -= OnAppliedQueryChanged;
        _subscribedToAppliedQuery = false;
    }

    private void OnAppliedQueryChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        SynchronizeSortControls();
        SynchronizeSearchScopeControl();
        ResumeReadingProgressRefreshIfPending();
    }

    private void SubscribeReadingProgressRefresh()
    {
        if (_subscribedToReadingProgressRefresh)
        {
            return;
        }

        _comicEditors.ReadingProgressCommitted +=
            OnReadingProgressCommitted;
        _ebookReader.ReadingProgressCommitted +=
            OnEBookReadingProgressCommitted;
        ViewModel.PropertyChanged +=
            OnReadingProgressRefreshStateChanged;
        ViewModel.SavedViews.PropertyChanged +=
            OnReadingProgressRefreshStateChanged;
        ViewModel.Inspector.Metadata.PropertyChanged +=
            OnReadingProgressRefreshStateChanged;
        ViewModel.ReadingProgressRefreshReadinessChanged +=
            OnReadingProgressRefreshReadinessChanged;
        _subscribedToReadingProgressRefresh = true;
    }

    private void SubscribeEBookReaderPresentation(
        long lifetimeGeneration)
    {
        if (_subscribedToEBookReaderPresentation)
        {
            _subscribedEBookReaderPresentationGeneration =
                lifetimeGeneration;
            return;
        }
        _ebookReader.PropertyChanged += OnEBookReaderPropertyChanged;
        _subscribedEBookReaderPresentationGeneration =
            lifetimeGeneration;
        _subscribedToEBookReaderPresentation = true;
    }

    private void UnsubscribeEBookReaderPresentation()
    {
        if (!_subscribedToEBookReaderPresentation)
            return;
        _ebookReader.PropertyChanged -= OnEBookReaderPropertyChanged;
        _subscribedEBookReaderPresentationGeneration = 0;
        _subscribedToEBookReaderPresentation = false;
    }

    private void SubscribeEBookSystemThemeNotifications(
        long lifetimeGeneration)
    {
        if (_ebookSystemThemeNotifications is not null)
        {
            EBookReaderSystemThemeNotifications? previous =
                Interlocked.Exchange(
                    ref _ebookSystemThemeNotifications,
                    null);
            previous?.Dispose();
        }

        _ebookSystemThemeNotifications =
            EBookReaderSystemThemeNotifications.Create(
                CreateWindowThemeSettingsSource,
                static () => new UiSettingsHighContrastColorSource(
                    new UISettings()),
                () => QueueEpubReadingPalette(lifetimeGeneration),
                (eventName, exception) =>
                    Log.Error(exception, eventName));
        _ebookSystemThemeNotifications.Attach();
    }

    private IEBookReaderHighContrastSource
        CreateWindowThemeSettingsSource()
    {
        Microsoft.UI.Xaml.XamlRoot? xamlRoot = XamlRoot;
        Microsoft.UI.Content.ContentIslandEnvironment? environment =
            xamlRoot?.ContentIslandEnvironment;
        if (environment is null)
        {
            throw new InvalidOperationException(
                "library.theme_settings_window_id_unavailable");
        }

        return new WindowThemeSettingsHighContrastSource(
            ThemeSettings.CreateForWindowId(
                environment.AppWindowId));
    }

    private void UnsubscribeEBookSystemThemeNotifications()
    {
        EBookReaderSystemThemeNotifications? notifications =
            Interlocked.Exchange(
                ref _ebookSystemThemeNotifications,
                null);
        notifications?.Dispose();
    }

    private void SubscribeEBookPaletteThemeChanges(
        long lifetimeGeneration)
    {
        if (_subscribedToEBookPaletteThemeChanges)
        {
            _subscribedEBookPaletteThemeGeneration =
                lifetimeGeneration;
            return;
        }
        try
        {
            EBookChapterText.ActualThemeChanged +=
                OnEBookChapterActualThemeChanged;
            _subscribedEBookPaletteThemeGeneration =
                lifetimeGeneration;
            _subscribedToEBookPaletteThemeChanges = true;
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "LibraryEBookReaderLocalThemeSubscribeFailed");
        }
    }

    private void UnsubscribeEBookPaletteThemeChanges()
    {
        if (!_subscribedToEBookPaletteThemeChanges)
            return;
        try
        {
            EBookChapterText.ActualThemeChanged -=
                OnEBookChapterActualThemeChanged;
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "LibraryEBookReaderLocalThemeUnsubscribeFailed");
        }
        finally
        {
            _subscribedEBookPaletteThemeGeneration = 0;
            _subscribedToEBookPaletteThemeChanges = false;
        }
    }

    private void OnEBookChapterActualThemeChanged(
        FrameworkElement sender,
        object args)
    {
        _ = sender;
        _ = args;
        QueueEpubReadingPalette(
            Volatile.Read(
                ref _subscribedEBookPaletteThemeGeneration));
    }

    private void QueueEpubReadingPalette(long lifetimeGeneration)
    {
        if (lifetimeGeneration == 0
            || lifetimeGeneration
                != Volatile.Read(ref _pageLifetimeGeneration))
        {
            return;
        }

        try
        {
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (lifetimeGeneration
                    == Volatile.Read(ref _pageLifetimeGeneration))
                {
                    ApplyEpubReadingPalette();
                }
            });
        }
        catch
        {
            // Page unload owns cancellation of pending UI work.
        }
    }

    private void OnEBookReaderPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName == nameof(EBookPdfReaderViewModel.IsOpen)
            && !_ebookReader.IsOpen)
        {
            EBookReaderBookmarksExpander.IsExpanded = false;
        }
        bool pageImageChanged = args.PropertyName
            == nameof(EBookPdfReaderViewModel.PageImage);
        if (pageImageChanged)
        {
            CancelEBookPdfFitRequest(
                clearStatus: false);
            CancelEBookPdfRotationRequest(
                clearStatus: false);
            _ebookPdfRotationMeasurement = null;
            _ebookPdfFitCarry.Reset();
            ClearEBookPdfPointerGesture();
            QueueEBookPdfRotationLayoutUpdate();
        }
        bool pageBecameVisible = args.PropertyName
            == nameof(EBookPdfReaderViewModel.PageVisibility)
            && _ebookReader.PageVisibility == Visibility.Visible;
        if (pageBecameVisible)
            QueueEBookPdfRotationLayoutUpdate();
        bool pdfViewportChanged = args.PropertyName
            is nameof(EBookPdfReaderViewModel.PageImage)
            or nameof(EBookPdfReaderViewModel.IsOpen)
            or nameof(EBookPdfReaderViewModel.ActiveFormat)
            or nameof(EBookPdfReaderViewModel.PageVisibility);
        if (pdfViewportChanged)
            QueueEBookPdfZoomSessionUpdate();

        bool selectionChanged = args.PropertyName
            == nameof(EBookPdfReaderViewModel.ChapterSelectionVersion);
        bool fontSizeChanged = args.PropertyName
            == nameof(EBookPdfReaderViewModel.EpubFontSize);
        bool paletteChanged = args.PropertyName
            == nameof(EBookPdfReaderViewModel.EpubReadingPalette);
        if (paletteChanged)
        {
            QueueEpubReadingPalette(
                Volatile.Read(
                    ref _subscribedEBookReaderPresentationGeneration));
            return;
        }
        if (!selectionChanged && !fontSizeChanged)
        {
            return;
        }

        int version = _ebookReader.ChapterSelectionVersion;
        Guid? assetId = _ebookReader.ActiveAssetId;
        double fontSize = _ebookReader.EpubFontSize;
        int requestedSelectionStart =
            _ebookReader.ChapterSelectionStart;
        int requestedSelectionLength =
            _ebookReader.ChapterSelectionLength;
        long readerSessionGeneration =
            _ebookReader.SessionGeneration;
        long lifetimeGeneration = Volatile.Read(
            ref _subscribedEBookReaderPresentationGeneration);
        if (lifetimeGeneration == 0
            || !DispatcherQueue.TryEnqueue(() =>
            {
                if (lifetimeGeneration
                        != Volatile.Read(ref _pageLifetimeGeneration)
                    || (selectionChanged
                        && version
                            != _ebookReader.ChapterSelectionVersion)
                    || (fontSizeChanged
                        && Math.Abs(
                            fontSize
                            - _ebookReader.EpubFontSize)
                            > double.Epsilon)
                    || !_ebookReader.IsOpen
                    || _ebookReader.ActiveFormat != EBookFormat.Epub
                    || readerSessionGeneration
                        != _ebookReader.SessionGeneration
                    || assetId != _ebookReader.ActiveAssetId)
                {
                    return;
                }
                if (selectionChanged
                    && (
                        requestedSelectionStart
                            != _ebookReader.ChapterSelectionStart
                        || requestedSelectionLength
                            != _ebookReader.ChapterSelectionLength
                    ))
                {
                    return;
                }
                int start = Math.Clamp(
                    _ebookReader.ChapterSelectionStart,
                    0,
                    _ebookReader.ChapterText.Length);
                int length = Math.Clamp(
                    _ebookReader.ChapterSelectionLength,
                    0,
                    _ebookReader.ChapterText.Length - start);
                int displayedStart = 0;
                int displayedLength = 0;
                if (length > 0
                    && !EBookTextSelectionMapper.TryMapRange(
                        _ebookReader.ChapterText,
                        start,
                        length,
                        EBookChapterText.Text,
                        out displayedStart,
                        out displayedLength))
                {
                    _ebookReader.ObserveChapterTextSelection(0, 0);
                    if (selectionChanged)
                    {
                        _ebookReader
                            .RejectBookmarkSelectionPresentation(version);
                        _ebookReader
                            .RejectEpubSearchReturnSelectionPresentation(
                                version);
                    }
                    return;
                }
                if (selectionChanged && length > 0)
                {
                    EBookChapterText.Focus(FocusState.Programmatic);
                }
                if (length > 0)
                {
                    EBookChapterText.Select(
                        displayedStart,
                        displayedLength);
                    RevealEBookChapterSelection(
                        displayedStart,
                        displayedLength);
                    if (selectionChanged)
                    {
                        _ebookReader
                            .CompleteBookmarkSelectionPresentation(version);
                        bool searchReturnSelectionVerified =
                            _ebookReader
                                .TryCompleteEpubSearchReturnSelectionPresentation(
                                    version,
                                    requestedSelectionStart,
                                    requestedSelectionLength,
                                    EBookChapterText.Text,
                                    EBookChapterText.SelectionStart,
                                    EBookChapterText.SelectionLength,
                                    EBookChapterText.SelectedText);
                        if (!searchReturnSelectionVerified)
                        {
                            _ebookReader
                                .RejectEpubSearchReturnSelectionPresentation(
                                    version);
                        }
                    }
                }
                else
                {
                    EBookChapterText.Select(0, 0);
                }
            }))
        {
            return;
        }
    }

    private void AddEBookPdfOemZoomAccelerators()
    {
        var increase = new KeyboardAccelerator
        {
            Key = (VirtualKey)187,
            Modifiers = VirtualKeyModifiers.Control
        };
        increase.Invoked += OnEBookPdfZoomInAccelerator;
        EBookPdfScrollViewer.KeyboardAccelerators.Add(increase);

        var increaseWithShift = new KeyboardAccelerator
        {
            Key = (VirtualKey)187,
            Modifiers = VirtualKeyModifiers.Control
                | VirtualKeyModifiers.Shift
        };
        increaseWithShift.Invoked += OnEBookPdfZoomInAccelerator;
        EBookPdfScrollViewer.KeyboardAccelerators.Add(increaseWithShift);

        var decrease = new KeyboardAccelerator
        {
            Key = (VirtualKey)189,
            Modifiers = VirtualKeyModifiers.Control
        };
        decrease.Invoked += OnEBookPdfZoomOutAccelerator;
        EBookPdfScrollViewer.KeyboardAccelerators.Add(decrease);
    }

    private void AddEBookPdfZoomPointerTracking()
    {
        EBookPdfScrollViewer.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(OnEBookPdfZoomPointerPressed),
            handledEventsToo: true);
        EBookPdfScrollViewer.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(OnEBookPdfZoomPointerReleased),
            handledEventsToo: true);
        EBookPdfScrollViewer.AddHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(OnEBookPdfZoomPointerWheelChanged),
            handledEventsToo: true);
        EBookPdfScrollViewer.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler(OnEBookPdfScrollKeyDown),
            handledEventsToo: true);
    }

    private void OnEBookPdfZoomPointerPressed(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (CanAdjustEBookPdfZoom())
        {
            CancelEBookPdfFitRequest(
                clearStatus: false);
            CancelEBookPdfRotationForUserGesture();
            BeginEBookPdfPointerGesture();
        }
    }

    private void OnEBookPdfZoomPointerReleased(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (Math.Abs(
                EBookPdfScrollViewer.ZoomFactor
                - _ebookPdfZoomRetention.StableZoom)
            <= EBookPdfZoomRetentionState.ZoomTolerance)
        {
            ClearEBookPdfPointerGesture();
        }
    }

    private void OnEBookPdfZoomPointerWheelChanged(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        if (!CanAdjustEBookPdfZoom())
            return;

        CancelEBookPdfFitRequest(
            clearStatus: false);
        CancelEBookPdfRotationForUserGesture();
        if ((args.KeyModifiers & VirtualKeyModifiers.Control) != 0)
        {
            _ebookPdfFitCarry.CancelForManualZoom();
            BeginEBookPdfPointerGesture();
        }
    }

    private void OnEBookPdfScrollKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        if (!CanAdjustEBookPdfZoom()
            || args.Key is not (
                VirtualKey.Up
                or VirtualKey.Down
                or VirtualKey.Left
                or VirtualKey.Right
                or VirtualKey.PageUp
                or VirtualKey.PageDown
                or VirtualKey.Home
                or VirtualKey.End
                or VirtualKey.Space))
        {
            return;
        }

        CancelEBookPdfFitRequest(
            clearStatus: false);
        CancelEBookPdfRotationForUserGesture();
    }

    private void BeginEBookPdfPointerGesture()
    {
        _ebookPdfPointerGesturePending = true;
        _ebookPdfPointerGestureStartZoom =
            EBookPdfScrollViewer.ZoomFactor;
    }

    private void ClearEBookPdfPointerGesture()
    {
        _ebookPdfPointerGesturePending = false;
        _ebookPdfPointerGestureStartZoom = double.NaN;
    }

    private void OnEBookPdfZoomPresetClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (sender is not FrameworkElement
            {
                Tag: string text
            }
            || !double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double requested))
        {
            return;
        }

        RequestEBookPdfZoom((float)requested);
    }

    private void OnEBookPdfFitWidthClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (!TryCaptureEBookPdfFitPresentation(
                out Guid assetId,
                out long sessionGeneration,
                out int pageIndex,
                out ImageSource pageImage,
                out int rotationDegrees))
        {
            ShowEBookPdfFitWidthUnavailable();
            return;
        }

        CancelEBookPdfRotationRequest(
            clearStatus: false);
        EBookPdfPageBorder.UpdateLayout();
        if (!IsEBookPdfFitPresentationCurrent(
                assetId,
                sessionGeneration,
                pageIndex,
                pageImage,
                rotationDegrees))
        {
            return;
        }
        if (!PdfReaderZoomPolicy.TryFitWidth(
                EBookPdfScrollViewer.ViewportWidth,
                EBookPdfPageBorder.ActualWidth,
                out float target,
                out bool boundaryReached))
        {
            CancelEBookPdfFitRequest();
            ShowEBookPdfFitWidthUnavailable();
            return;
        }

        _ebookPdfZoomRetention.BeginFitZoom(
            target,
            EBookPdfScrollViewer.ZoomFactor);
        long generation = _ebookPdfFitRequests.Begin();
        var request = new EBookPdfFitRequest(
            EBookPdfFitMode.Width,
            generation,
            assetId,
            sessionGeneration,
            pageIndex,
            pageImage,
            rotationDegrees,
            null,
            target,
            boundaryReached);
        _ebookPdfFitRequest = request;

        if (PdfReaderZoomPolicy.IsObservedZoomAtTarget(
                EBookPdfScrollViewer.ZoomFactor,
                target))
        {
            CompleteEBookPdfFit(request);
            return;
        }

        if (!RequestEBookPdfZoom(
                target,
                preserveFitRequest: true,
                disableAnimation: true))
        {
            CancelEBookPdfFitRequestIfCurrent(
                request,
                clearStatus: false);
        }
        else if (IsEBookPdfFitRequestCurrent(request))
        {
            ScheduleEBookPdfFitSettlement(request);
        }
    }

    private void OnEBookPdfFitPageClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (!TryCaptureEBookPdfFitPresentation(
                out Guid assetId,
                out long sessionGeneration,
                out int pageIndex,
                out ImageSource pageImage,
                out int rotationDegrees))
        {
            ShowEBookPdfFitUnavailable(
                UiTextKey.EBookReaderPdfFitPageUnavailable);
            return;
        }

        CancelEBookPdfRotationRequest(
            clearStatus: false);
        EBookPdfPageBorder.UpdateLayout();
        if (!IsEBookPdfFitPresentationCurrent(
                assetId,
                sessionGeneration,
                pageIndex,
                pageImage,
                rotationDegrees))
        {
            return;
        }
        if (!PdfReaderZoomPolicy.TryFitPage(
                EBookPdfScrollViewer.ViewportWidth,
                EBookPdfScrollViewer.ViewportHeight,
                EBookPdfPageBorder.ActualWidth,
                EBookPdfPageBorder.ActualHeight,
                out float target,
                out bool boundaryReached))
        {
            CancelEBookPdfFitRequest();
            ShowEBookPdfFitUnavailable(
                UiTextKey.EBookReaderPdfFitPageUnavailable);
            return;
        }

        _ebookPdfZoomRetention.BeginFitZoom(
            target,
            EBookPdfScrollViewer.ZoomFactor);
        long generation = _ebookPdfFitRequests.Begin();
        var request = new EBookPdfFitRequest(
            EBookPdfFitMode.Page,
            generation,
            assetId,
            sessionGeneration,
            pageIndex,
            pageImage,
            rotationDegrees,
            null,
            target,
            boundaryReached);
        _ebookPdfFitRequest = request;

        bool alreadyComplete =
            PdfReaderZoomPolicy.IsObservedZoomAtTarget(
                EBookPdfScrollViewer.ZoomFactor,
                target)
            && EBookPdfScrollViewer.HorizontalOffset
                <= PdfReaderZoomPolicy.FitPageToleranceDip
            && EBookPdfScrollViewer.VerticalOffset
                <= PdfReaderZoomPolicy.FitPageToleranceDip;
        if (alreadyComplete)
        {
            CompleteEBookPdfFit(request);
            return;
        }

        if (!RequestEBookPdfZoom(
                target,
                preserveFitRequest: true,
                resetScrollToOrigin: true,
                disableAnimation: true))
        {
            CancelEBookPdfFitRequestIfCurrent(
                request,
                clearStatus: false);
        }
        else if (IsEBookPdfFitRequestCurrent(request))
        {
            ScheduleEBookPdfFitSettlement(request);
        }
    }

    private void OnEBookPdfZoomResetClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        RequestEBookPdfZoom(PdfReaderZoomPolicy.DefaultZoom);
    }

    private void OnEBookPdfRotateLeftClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        RotateEBookPdfTo(
            PdfReaderRotationPolicy.RotateLeft(
                _ebookReader.PdfRotationDegrees));
    }

    private void OnEBookPdfRotateRightClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        RotateEBookPdfTo(
            PdfReaderRotationPolicy.RotateRight(
                _ebookReader.PdfRotationDegrees));
    }

    private void OnEBookPdfRotationResetClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        RotateEBookPdfTo(0);
    }

    private void RotateEBookPdfTo(int requestedDegrees)
    {
        if (!CanAdjustEBookPdfZoom()
            || !_ebookReader.CanRotatePdf)
        {
            ShowEBookPdfRotationUnavailable();
            return;
        }

        int normalized =
            PdfReaderRotationPolicy.Normalize(requestedDegrees);
        if (normalized % 90 != 0
            || !TryEnsureEBookPdfRotationMeasurement(
                out EBookPdfRotationMeasurement measurement))
        {
            ShowEBookPdfRotationUnavailable();
            return;
        }

        int previousDegrees = _ebookReader.PdfRotationDegrees;
        if (normalized == previousDegrees)
        {
            ApplyEBookPdfRotationLayout(
                normalized,
                measurement);
            EBookPdfPageBorder.UpdateLayout();
            return;
        }

        EBookPdfFitCarryTicket? fitCarry =
            _ebookPdfFitCarry.CaptureCurrent(
                CaptureEBookPdfZoomPresentationIdentity());
        CancelEBookPdfFitRequest(clearStatus: true);
        CancelEBookPdfRotationRequest(clearStatus: false);
        _ebookPdfZoomRestoreRequest = null;
        float stableZoom =
            _ebookPdfZoomRetention.StableZoom;
        _ebookPdfZoomRetention.AcceptUserZoom(stableZoom);
        ClearEBookPdfPointerGesture();

        long generation =
            _ebookPdfRotationRequestState.Begin();
        var request = new EBookPdfRotationRequest(
            generation,
            measurement,
            previousDegrees,
            normalized,
            stableZoom,
            fitCarry);
        _ebookPdfRotationRequest = request;
        if (!IsEBookPdfRotationMeasurementCurrent(measurement))
        {
            CancelEBookPdfRotationRequest(
                clearStatus: false);
            return;
        }
        if (!_ebookReader.TrySetPdfRotationDegrees(normalized))
        {
            CancelEBookPdfRotationRequest(
                clearStatus: false);
            ShowEBookPdfRotationUnavailable();
            return;
        }
        if (!IsEBookPdfRotationRequestCurrent(request))
        {
            if (ReferenceEquals(
                    _ebookPdfRotationRequest,
                    request))
            {
                CancelEBookPdfRotationRequest(
                    clearStatus: false);
            }
            return;
        }

        ApplyEBookPdfRotationLayoutAndUpdate(
            normalized,
            measurement);
        if (!IsEBookPdfRotationRequestCurrent(request))
            return;
        if (TryCompleteEBookPdfRotation(request))
            return;

        bool changeAccepted =
            TryChangeEBookPdfRotationView(stableZoom);
        if (!IsEBookPdfRotationRequestCurrent(request))
            return;
        PdfReaderRotationCompletionAction action =
            PdfReaderRotationPolicy.DecideAfterViewChange(
                changeAccepted,
                ObserveEBookPdfRotationView(request));
        if (action == PdfReaderRotationCompletionAction.Complete)
        {
            _ = TryCompleteEBookPdfRotation(request);
            return;
        }
        if (action == PdfReaderRotationCompletionAction.Fail)
        {
            FailEBookPdfRotation(request);
            return;
        }

        EBookPdfZoomStatus.Visibility = Visibility.Collapsed;
        UpdateEBookPdfZoomValue(
            EBookPdfScrollViewer.ZoomFactor);
        ScheduleEBookPdfRotationSettlement(request);
    }

    private void ReapplyEBookPdfFitAfterRotation(
        EBookPdfFitCarryTicket carry,
        long completedRotationGeneration,
        int rotationDegrees)
    {
        EBookPdfZoomPresentationIdentity initialIdentity =
            CaptureEBookPdfZoomPresentationIdentity();
        long fitRequestGeneration =
            _ebookPdfFitRequests.Generation;
        if (_ebookPdfFitRequest is not null
            || !_ebookPdfRotationRequestState.IsCompletionCurrent(
                completedRotationGeneration)
            || _ebookReader.PdfRotationDegrees != rotationDegrees
            || !_ebookPdfFitCarry.IsCurrent(
                carry,
                initialIdentity))
        {
            return;
        }

        EBookPdfPageBorder.UpdateLayout();
        EBookPdfZoomPresentationIdentity currentIdentity =
            CaptureEBookPdfZoomPresentationIdentity();
        if (!_ebookPdfFitRequests.IsQuiescentAt(
                fitRequestGeneration)
            || _ebookPdfFitRequest is not null
            || !_ebookPdfRotationRequestState.IsCompletionCurrent(
                completedRotationGeneration)
            || _ebookReader.PdfRotationDegrees != rotationDegrees
            || !_ebookPdfFitCarry.IsCurrent(
                carry,
                currentIdentity)
            || !TryCaptureEBookPdfFitPresentation(
                out Guid assetId,
                out long sessionGeneration,
                out int pageIndex,
                out ImageSource pageImage,
                out int capturedRotationDegrees)
            || capturedRotationDegrees != rotationDegrees)
        {
            return;
        }

        float target;
        bool boundaryReached;
        bool measured = carry.Mode == EBookPdfFitMode.Width
            ? PdfReaderZoomPolicy.TryFitWidth(
                EBookPdfScrollViewer.ViewportWidth,
                EBookPdfPageBorder.ActualWidth,
                out target,
                out boundaryReached)
            : PdfReaderZoomPolicy.TryFitPage(
                EBookPdfScrollViewer.ViewportWidth,
                EBookPdfScrollViewer.ViewportHeight,
                EBookPdfPageBorder.ActualWidth,
                EBookPdfPageBorder.ActualHeight,
                out target,
                out boundaryReached);
        if (!measured)
        {
            CancelEBookPdfFitRequest(
                clearStatus: false);
            ShowEBookPdfFitUnavailable(
                carry.Mode == EBookPdfFitMode.Width
                    ? UiTextKey.EBookReaderPdfFitWidthUnavailable
                    : UiTextKey.EBookReaderPdfFitPageUnavailable);
            return;
        }

        _ebookPdfZoomRetention.BeginFitZoom(
            target,
            EBookPdfScrollViewer.ZoomFactor);
        long generation = _ebookPdfFitRequests.Begin();
        var request = new EBookPdfFitRequest(
            carry.Mode,
            generation,
            assetId,
            sessionGeneration,
            pageIndex,
            pageImage,
            rotationDegrees,
            carry,
            target,
            boundaryReached);
        _ebookPdfFitRequest = request;
        bool alreadyComplete =
            PdfReaderZoomPolicy.IsObservedZoomAtTarget(
                EBookPdfScrollViewer.ZoomFactor,
                target)
            && (carry.Mode == EBookPdfFitMode.Width
                || EBookPdfScrollViewer.HorizontalOffset
                    <= PdfReaderZoomPolicy.FitPageToleranceDip
                    && EBookPdfScrollViewer.VerticalOffset
                        <= PdfReaderZoomPolicy.FitPageToleranceDip);
        if (alreadyComplete)
        {
            CompleteEBookPdfFit(request);
            return;
        }

        if (!RequestEBookPdfZoom(
                target,
                preserveFitRequest: true,
                resetScrollToOrigin:
                    carry.Mode == EBookPdfFitMode.Page,
                disableAnimation: true))
        {
            CancelEBookPdfFitRequestIfCurrent(
                request,
                clearStatus: false);
        }
        else if (IsEBookPdfFitRequestCurrent(request))
        {
            ScheduleEBookPdfFitSettlement(request);
        }
    }

    private bool TryEnsureEBookPdfRotationMeasurement(
        out EBookPdfRotationMeasurement measurement)
    {
        measurement = _ebookPdfRotationMeasurement!;
        Guid? assetId = _ebookReader.ActiveAssetId;
        long sessionGeneration =
            _ebookReader.SessionGeneration;
        int pageIndex = _ebookReader.PageIndex;
        ImageSource? image = _ebookReader.PageImage;
        if (assetId is null
            || image is null
            || !ReferenceEquals(
                EBookPdfPageImage.Source,
                image))
        {
            return false;
        }
        if (_ebookPdfRotationMeasurement is
            {
            } cached
            && cached.AssetId == assetId.Value
            && cached.SessionGeneration == sessionGeneration
            && cached.PageIndex == pageIndex
            && ReferenceEquals(cached.Image, image)
            && double.IsFinite(cached.Width)
            && double.IsFinite(cached.Height)
            && cached.Width > 0
            && cached.Height > 0)
        {
            measurement = cached;
            return true;
        }
        if (!PdfReaderRotationLayoutPolicy.CanMeasure(
                IsLoaded,
                _ebookReader.IsLoading,
                _ebookReader.PageVisibility == Visibility.Visible,
                EBookPdfScrollViewer.Visibility == Visibility.Visible,
                IsEBookPdfRotationMeasurementCurrentCore(
                    assetId.Value,
                    sessionGeneration,
                    pageIndex,
                    image)))
        {
            return false;
        }

        EBookPdfPageImage.RenderTransform = null;
        EBookPdfPageImage.Width = double.NaN;
        EBookPdfPageImage.Height = double.NaN;
        EBookPdfPageLayout.Width = double.NaN;
        EBookPdfPageLayout.Height = double.NaN;
        EBookPdfPageBorder.UpdateLayout();
        if (!IsEBookPdfRotationMeasurementCurrentCore(
                assetId.Value,
                sessionGeneration,
                pageIndex,
                image))
        {
            return false;
        }
        double width = EBookPdfPageImage.ActualWidth;
        double height = EBookPdfPageImage.ActualHeight;
        if (!double.IsFinite(width)
            || !double.IsFinite(height)
            || width <= 0
            || height <= 0)
        {
            return false;
        }

        measurement = new EBookPdfRotationMeasurement(
            assetId.Value,
            sessionGeneration,
            pageIndex,
            image,
            width,
            height);
        _ebookPdfRotationMeasurement = measurement;
        return true;
    }

    private void ApplyEBookPdfRotationLayout(
        int degrees,
        EBookPdfRotationMeasurement measurement)
    {
        if (!PdfReaderRotationPolicy.TryCreateGeometry(
                degrees,
                measurement.Width,
                measurement.Height,
                out PdfReaderRotationGeometry geometry))
        {
            return;
        }

        EBookPdfPageLayout.Width = geometry.Width;
        EBookPdfPageLayout.Height = geometry.Height;
        EBookPdfPageImage.Width = measurement.Width;
        EBookPdfPageImage.Height = measurement.Height;
        EBookPdfPageImage.RenderTransform =
            new CompositeTransform
            {
                CenterX = measurement.Width / 2,
                CenterY = measurement.Height / 2,
                Rotation = geometry.Degrees,
                TranslateX = geometry.TranslateX,
                TranslateY = geometry.TranslateY
            };
    }

    private void ApplyEBookPdfRotationLayoutAndUpdate(
        int degrees,
        EBookPdfRotationMeasurement measurement)
    {
        _ebookPdfRotationMutationDepth++;
        try
        {
            ApplyEBookPdfRotationLayout(
                degrees,
                measurement);
            EBookPdfPageBorder.UpdateLayout();
        }
        finally
        {
            _ebookPdfRotationMutationDepth--;
        }
    }

    private bool TryChangeEBookPdfRotationView(float zoom)
    {
        try
        {
            return EBookPdfScrollViewer.ChangeView(
                0d,
                0d,
                PdfReaderZoomPolicy.Clamp(zoom),
                disableAnimation: true);
        }
        catch (Exception exception)
        {
            Log.Warning(
                exception,
                "LibraryEBookPdfRotationViewFailed");
            return false;
        }
    }

    private bool HandleEBookPdfRotationViewChanged()
    {
        EBookPdfRotationRequest? request =
            _ebookPdfRotationRequest;
        if (request is null)
            return false;
        if (!IsEBookPdfRotationRequestCurrent(request))
        {
            CancelEBookPdfRotationRequest(
                clearStatus: false);
            return true;
        }
        if (_ebookPdfRotationMutationDepth > 0)
            return true;

        if (TryCompleteEBookPdfRotation(request))
            return true;

        ScheduleEBookPdfRotationSettlement(request);
        return true;
    }

    private bool TryCompleteEBookPdfRotation(
        EBookPdfRotationRequest request)
    {
        if (!IsEBookPdfRotationRequestCurrent(request))
            return false;

        double zoom = EBookPdfScrollViewer.ZoomFactor;
        PdfReaderRotationViewStatus status =
            ObserveEBookPdfRotationView(request);
        if (status != PdfReaderRotationViewStatus.AtTarget
            || !IsEBookPdfRotationRequestCurrent(request)
            || !_ebookPdfRotationRequestState.TryComplete(
                request.Generation))
        {
            return false;
        }

        _ebookPdfRotationRequest = null;
        _ebookPdfZoomRetention.ObserveFinalVisibleZoom(
            (float)zoom);
        UpdateEBookPdfZoomValue(zoom);
        EBookPdfZoomStatus.Visibility =
            Visibility.Collapsed;
        if (request.FitCarry is { } fitCarry
            && _ebookPdfFitCarry.IsCurrent(
                fitCarry,
                CaptureEBookPdfZoomPresentationIdentity()))
        {
            ReapplyEBookPdfFitAfterRotation(
                fitCarry,
                request.Generation,
                request.TargetDegrees);
        }
        return true;
    }

    private void ScheduleEBookPdfRotationSettlement(
        EBookPdfRotationRequest request)
    {
        if (!IsEBookPdfRotationRequestCurrent(request)
            || request.SettlementQueued)
        {
            return;
        }

        request.SettlementQueued = true;

        void Settle()
        {
            request.SettlementQueued = false;
            SettleEBookPdfRotation(request);
        }

        try
        {
            if (DispatcherQueue.TryEnqueue(
                    Microsoft.UI.Dispatching
                        .DispatcherQueuePriority.Low,
                    Settle))
            {
                return;
            }
        }
        catch
        {
            // The identity checks below fail closed if the page is gone.
        }

        request.SettlementQueued = false;
        if (DispatcherQueue.HasThreadAccess)
            SettleEBookPdfRotation(request);
    }

    private void SettleEBookPdfRotation(
        EBookPdfRotationRequest request)
    {
        if (!IsEBookPdfRotationRequestCurrent(request))
            return;

        PdfReaderRotationCompletionAction firstAction =
            PdfReaderRotationPolicy.DecideAfterSettledView(
                ObserveEBookPdfRotationView(request),
                request.RetryCount,
                MaximumEBookPdfRotationSettlementPasses);
        if (firstAction == PdfReaderRotationCompletionAction.Complete)
        {
            _ = TryCompleteEBookPdfRotation(request);
            return;
        }
        if (firstAction != PdfReaderRotationCompletionAction.Retry)
        {
            FailEBookPdfRotation(request);
            return;
        }

        request.RetryCount++;
        bool accepted =
            TryChangeEBookPdfRotationView(
                request.TargetZoom);
        if (!IsEBookPdfRotationRequestCurrent(request))
            return;
        PdfReaderRotationCompletionAction changeAction =
            PdfReaderRotationPolicy.DecideAfterViewChange(
                accepted,
                ObserveEBookPdfRotationView(request));
        if (changeAction == PdfReaderRotationCompletionAction.Complete)
        {
            _ = TryCompleteEBookPdfRotation(request);
            return;
        }
        if (changeAction == PdfReaderRotationCompletionAction.Fail)
        {
            FailEBookPdfRotation(request);
            return;
        }

        ScheduleEBookPdfRotationSettlement(request);
    }

    private PdfReaderRotationViewStatus
        ObserveEBookPdfRotationView(
            EBookPdfRotationRequest request) =>
        PdfReaderRotationPolicy.ObserveView(
            EBookPdfScrollViewer.ZoomFactor,
            EBookPdfScrollViewer.HorizontalOffset,
            EBookPdfScrollViewer.VerticalOffset,
            request.TargetZoom);

    private void FailEBookPdfRotation(
        EBookPdfRotationRequest request)
    {
        if (!IsEBookPdfRotationRequestCurrent(request))
            return;

        double actualZoom =
            EBookPdfScrollViewer.ZoomFactor;
        if (!double.IsFinite(actualZoom)
            || actualZoom <= 0)
        {
            actualZoom = request.TargetZoom;
        }
        if (!_ebookPdfRotationRequestState.TryComplete(
                request.Generation))
        {
            return;
        }

        _ebookPdfRotationRequest = null;
        if (_ebookReader.TrySetPdfRotationDegrees(
                request.PreviousDegrees))
        {
            ApplyEBookPdfRotationLayoutAndUpdate(
                request.PreviousDegrees,
                request.Measurement);
        }

        _ebookPdfZoomRetention.AcceptUserZoom(
            (float)actualZoom);
        UpdateEBookPdfZoomValue(actualZoom);
        ShowEBookPdfRotationRestoreFailed(actualZoom);
    }

    private bool IsEBookPdfRotationRequestCurrent(
        EBookPdfRotationRequest request) =>
        ReferenceEquals(
            _ebookPdfRotationRequest,
            request)
        && _ebookPdfRotationRequestState.IsCurrent(
            request.Generation)
        && _ebookReader.IsOpen
        && _ebookReader.ActiveFormat == EBookFormat.Pdf
        && _ebookReader.ActiveAssetId == request.AssetId
        && _ebookReader.SessionGeneration
            == request.SessionGeneration
        && _ebookReader.PageIndex == request.PageIndex
        && ReferenceEquals(
            _ebookReader.PageImage,
            request.Image)
        && _ebookReader.PdfRotationDegrees
            == request.TargetDegrees;

    private bool IsEBookPdfRotationMeasurementCurrent(
        EBookPdfRotationMeasurement measurement) =>
        IsEBookPdfRotationMeasurementCurrentCore(
            measurement.AssetId,
            measurement.SessionGeneration,
            measurement.PageIndex,
            measurement.Image);

    private bool IsEBookPdfRotationMeasurementCurrentCore(
        Guid assetId,
        long sessionGeneration,
        int pageIndex,
        ImageSource image) =>
        _ebookReader.IsOpen
        && _ebookReader.ActiveFormat == EBookFormat.Pdf
        && _ebookReader.ActiveAssetId == assetId
        && _ebookReader.SessionGeneration
            == sessionGeneration
        && _ebookReader.PageIndex == pageIndex
        && ReferenceEquals(
            _ebookReader.PageImage,
            image)
        && ReferenceEquals(
            EBookPdfPageImage.Source,
            image);

    private void CancelEBookPdfRotationForUserGesture()
    {
        CancelEBookPdfRotationRequest(
            clearStatus: false);
    }

    private void CancelEBookPdfRotationRequest(
        bool clearStatus = true)
    {
        _ebookPdfRotationRequestState.Cancel();
        _ebookPdfRotationRequest = null;
        if (clearStatus)
        {
            EBookPdfZoomStatus.Visibility =
                Visibility.Collapsed;
        }
    }

    private void QueueEBookPdfRotationLayoutUpdate()
    {
        long lifetimeGeneration = Volatile.Read(
            ref _subscribedEBookReaderPresentationGeneration);
        if (lifetimeGeneration == 0)
            return;

        long requestGeneration =
            _ebookPdfRotationLayoutRecovery.Begin();
        QueueEBookPdfRotationLayoutAttempt(
            lifetimeGeneration,
            requestGeneration,
            failedPasses: 0);
    }

    private void QueueEBookPdfRotationLayoutAttempt(
        long lifetimeGeneration,
        long requestGeneration,
        int failedPasses)
    {
        try
        {
            _ = DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching
                    .DispatcherQueuePriority.Low,
                () => ApplyEBookPdfRotationLayoutAttempt(
                    lifetimeGeneration,
                    requestGeneration,
                    failedPasses));
        }
        catch
        {
            // Page unload owns cancellation; never re-enter layout synchronously.
        }
    }

    private bool IsEBookPdfRotationLayoutRequestCurrent(
        long lifetimeGeneration,
        long requestGeneration) =>
        lifetimeGeneration != 0
        && lifetimeGeneration
            == Volatile.Read(ref _pageLifetimeGeneration)
        && lifetimeGeneration == Volatile.Read(
            ref _subscribedEBookReaderPresentationGeneration)
        && _ebookPdfRotationLayoutRecovery.IsCurrent(requestGeneration)
        && _ebookReader.IsOpen
        && _ebookReader.ActiveFormat == EBookFormat.Pdf;

    private void ApplyEBookPdfRotationLayoutAttempt(
        long lifetimeGeneration,
        long requestGeneration,
        int failedPasses)
    {
        if (!IsEBookPdfRotationLayoutRequestCurrent(
                lifetimeGeneration,
                requestGeneration)
            || _ebookReader.IsLoading
            || _ebookReader.PageVisibility != Visibility.Visible
            || EBookPdfScrollViewer.Visibility != Visibility.Visible
            || _ebookPdfRotationRequest is not null)
        {
            return;
        }

        if (!TryEnsureEBookPdfRotationMeasurement(
                out EBookPdfRotationMeasurement measurement))
        {
            if (PdfReaderRotationLayoutPolicy.CanRetry(failedPasses))
            {
                QueueEBookPdfRotationLayoutAttempt(
                    lifetimeGeneration,
                    requestGeneration,
                    failedPasses + 1);
            }
            return;
        }
        if (!IsEBookPdfRotationMeasurementCurrent(measurement)
            || !IsEBookPdfRotationLayoutRequestCurrent(
                lifetimeGeneration,
                requestGeneration))
        {
            return;
        }

        ApplyEBookPdfRotationLayout(
            _ebookReader.PdfRotationDegrees,
            measurement);
        EBookPdfPageBorder.UpdateLayout();
        if (!IsEBookPdfRotationLayoutRequestCurrent(
                lifetimeGeneration,
                requestGeneration)
            || !IsEBookPdfRotationMeasurementCurrent(measurement))
        {
            return;
        }
        if (_ebookPdfFitRequest is null)
            QueueEBookPdfZoomSessionUpdate();
    }

    private void OnEBookPdfPageImageOpened(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        QueueEBookPdfRotationLayoutUpdate();
        QueueEBookPdfZoomSessionUpdate();
    }

    private void OnEBookPdfPageImageFailed(
        object sender,
        ExceptionRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CancelEBookPdfFitRequest(
            clearStatus: false);
        CancelEBookPdfRotationRequest(
            clearStatus: false);
        _ebookPdfRotationMeasurement = null;
        _ebookPdfFitCarry.Reset();
        ClearEBookPdfPointerGesture();
    }

    private void ShowEBookPdfRotationUnavailable()
    {
        EBookPdfZoomStatus.Text = _strings.Get(
            UiTextKey.EBookReaderPdfRotationUnavailable);
        EBookPdfZoomStatus.Visibility = Visibility.Visible;
    }

    private void ShowEBookPdfRotationRestoreFailed(double zoom)
    {
        string value = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderPdfZoomPercentFormat),
            PdfReaderZoomPolicy.Percentage((float)zoom));
        EBookPdfZoomStatus.Text = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey
                    .EBookReaderPdfRotationRestoreFailedFormat),
            value);
        EBookPdfZoomStatus.Visibility = Visibility.Visible;
    }

    private void OnEBookPdfZoomInAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        if (!CanAdjustEBookPdfZoom())
        {
            return;
        }

        args.Handled = true;
        RequestEBookPdfZoom(
            PdfReaderZoomPolicy.NextHigher(
                (float)EBookPdfScrollViewer.ZoomFactor));
    }

    private void OnEBookPdfZoomOutAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        if (!CanAdjustEBookPdfZoom())
        {
            return;
        }

        args.Handled = true;
        RequestEBookPdfZoom(
            PdfReaderZoomPolicy.NextLower(
                (float)EBookPdfScrollViewer.ZoomFactor));
    }

    private void OnEBookPdfZoomResetAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        if (!CanAdjustEBookPdfZoom())
        {
            return;
        }

        args.Handled = true;
        RequestEBookPdfZoom(
            PdfReaderZoomPolicy.DefaultZoom);
    }

    private bool TryCaptureEBookPdfFitPresentation(
        out Guid assetId,
        out long sessionGeneration,
        out int pageIndex,
        out ImageSource pageImage,
        out int rotationDegrees)
    {
        assetId = default;
        sessionGeneration = 0;
        pageIndex = 0;
        pageImage = null!;
        rotationDegrees = 0;
        if (!CanAdjustEBookPdfZoom()
            || _ebookReader.ActiveAssetId is not Guid currentAssetId
            || _ebookReader.PageImage is not ImageSource currentPageImage
            || !ReferenceEquals(
                EBookPdfPageImage.Source,
                currentPageImage))
        {
            return false;
        }

        assetId = currentAssetId;
        sessionGeneration = _ebookReader.SessionGeneration;
        pageIndex = _ebookReader.PageIndex;
        pageImage = currentPageImage;
        rotationDegrees = _ebookReader.PdfRotationDegrees;
        return true;
    }

    private bool IsEBookPdfFitPresentationCurrent(
        Guid assetId,
        long sessionGeneration,
        int pageIndex,
        ImageSource pageImage,
        int rotationDegrees) =>
        CanAdjustEBookPdfZoom()
        && _ebookReader.ActiveAssetId == assetId
        && _ebookReader.SessionGeneration == sessionGeneration
        && _ebookReader.PageIndex == pageIndex
        && ReferenceEquals(
            _ebookReader.PageImage,
            pageImage)
        && ReferenceEquals(
            EBookPdfPageImage.Source,
            pageImage)
        && _ebookReader.PdfRotationDegrees == rotationDegrees;

    private bool CanAdjustEBookPdfZoom() =>
        _ebookReader.IsOpen
        && _ebookReader.ActiveFormat == EBookFormat.Pdf
        && _ebookReader.PageVisibility == Visibility.Visible
        && EBookPdfScrollViewer.Visibility == Visibility.Visible;

    private bool RequestEBookPdfZoom(
        float requested,
        bool preserveFitRequest = false,
        bool resetScrollToOrigin = false,
        bool disableAnimation = false,
        long? restoreIntentGeneration = null)
    {
        if (!CanAdjustEBookPdfZoom())
        {
            return false;
        }

        if (restoreIntentGeneration is null
            && !preserveFitRequest)
        {
            _ebookPdfFitCarry.CancelForManualZoom();
        }
        if (restoreIntentGeneration is null)
        {
            CancelEBookPdfRotationRequest(
                clearStatus: false);
        }
        if (!preserveFitRequest)
            CancelEBookPdfFitRequest(clearStatus: false);
        float target = PdfReaderZoomPolicy.Clamp(requested);
        try
        {
            if (!EBookPdfScrollViewer.ChangeView(
                    resetScrollToOrigin ? 0d : null,
                    resetScrollToOrigin ? 0d : null,
                    target,
                    disableAnimation))
            {
                if (restoreIntentGeneration is null)
                {
                    ShowEBookPdfZoomRejected(
                        EBookPdfScrollViewer.ZoomFactor);
                }
                return false;
            }

            if (restoreIntentGeneration is null
                && !preserveFitRequest)
                _ebookPdfZoomRetention.AcceptUserZoom(target);
            EBookPdfZoomStatus.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception exception)
        {
            Log.Warning(
                exception,
                "LibraryEBookPdfZoomFailed");
            if (restoreIntentGeneration is null)
            {
                ShowEBookPdfZoomRejected(
                    EBookPdfScrollViewer.ZoomFactor);
            }
            return false;
        }
    }

    private void OnEBookPdfViewChanged(
        object sender,
        ScrollViewerViewChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, EBookPdfScrollViewer)
            || !CanAdjustEBookPdfZoom())
        {
            return;
        }

        double zoom = EBookPdfScrollViewer.ZoomFactor;
        UpdateEBookPdfZoomValue(zoom);
        if (_ebookPdfPointerGesturePending
            && EBookPdfFitCarryState.IsUserZoomDelta(
                zoom,
                double.IsFinite(
                    _ebookPdfPointerGestureStartZoom)
                    ? _ebookPdfPointerGestureStartZoom
                    : _ebookPdfZoomRetention.StableZoom))
        {
            _ebookPdfFitCarry.CancelForManualZoom();
        }
        if (_ebookPdfPointerGesturePending
            && _ebookPdfRotationRequest is not null)
        {
            CancelEBookPdfRotationRequest(
                clearStatus: false);
        }
        if (!args.IsIntermediate)
        {
            bool rotationHandled =
                HandleEBookPdfRotationViewChanged();
            if (!rotationHandled)
            {
                if (!HandleEBookPdfFitViewChanged())
                    EBookPdfZoomStatus.Visibility = Visibility.Collapsed;
                ObserveEBookPdfFinalStableZoom((float)zoom);
            }
        }
    }

    private void ObserveEBookPdfFinalStableZoom(float zoom)
    {
        if (!CanAdjustEBookPdfZoom())
            return;

        if (_ebookPdfPointerGesturePending)
        {
            ClearEBookPdfPointerGesture();
            if (Math.Abs(
                    zoom
                    - _ebookPdfZoomRetention.StableZoom)
                > EBookPdfZoomRetentionState.ZoomTolerance)
            {
                _ebookPdfZoomRetention.AcceptUserZoom(zoom);
                _ebookPdfZoomRetention.ObserveFinalVisibleZoom(
                    zoom);
                _ebookPdfZoomRestoreRequest = null;
            }
            return;
        }

        if (_ebookPdfZoomRetention.TryGetRestoreMismatch(
                zoom,
                out float restoreZoom))
        {
            if (!_ebookPdfZoomRetention.TryPrepareRestoreRetry(
                    zoom,
                    MaximumEBookPdfZoomRestoreAttempts,
                    out restoreZoom))
            {
                _ebookPdfZoomRestoreRequest = null;
                return;
            }

            EBookPdfZoomRestoreRequest? request =
                _ebookPdfZoomRestoreRequest;
            EBookPdfZoomPresentationIdentity identity =
                CaptureEBookPdfZoomPresentationIdentity();
            if (request is not null
                && _ebookPdfZoomRetention.IsPresentationCurrent(
                    request.Presentation,
                    identity))
            {
                EBookPdfScrollViewer.UpdateLayout();
                _ = RequestEBookPdfZoom(
                    restoreZoom,
                    disableAnimation: true,
                    restoreIntentGeneration:
                        request.Presentation.IntentGeneration);
            }
            return;
        }

        _ebookPdfZoomRetention.ObserveFinalVisibleZoom(zoom);
    }

    private bool HandleEBookPdfFitViewChanged()
    {
        EBookPdfFitRequest? request = _ebookPdfFitRequest;
        if (request is null)
            return false;
        if (!IsEBookPdfFitRequestCurrent(request))
        {
            CancelEBookPdfFitRequestIfCurrent(
                request,
                clearStatus: false);
            return false;
        }

        double zoom = EBookPdfScrollViewer.ZoomFactor;
        ObserveEBookPdfFit(
            request,
            zoom,
            out bool observedZoomValid,
            out bool targetZoomObserved,
            out bool geometryFits,
            out _);
        if (observedZoomValid
            && targetZoomObserved
            && geometryFits)
        {
            CompleteEBookPdfFit(request);
        }
        else
        {
            ScheduleEBookPdfFitSettlement(request);
        }
        return true;
    }

    private void CompleteEBookPdfFit(EBookPdfFitRequest request)
    {
        if (!IsEBookPdfFitRequestCurrent(request))
            return;
        if (!_ebookPdfFitRequests.TryClaimCompletion(
                request.Generation))
        {
            return;
        }
        _ebookPdfFitRequest = null;
        EBookPdfPageBorder.UpdateLayout();
        EBookPdfZoomPresentationIdentity identity =
            CaptureEBookPdfZoomPresentationIdentity();
        if (!_ebookPdfFitRequests.IsCompletionCurrent(
                request.Generation)
            || _ebookPdfFitRequest is not null
            || !IsEBookPdfFitPresentationCurrent(
                request.AssetId,
                request.SessionGeneration,
                request.PageIndex,
                request.PageImage,
                request.RotationDegrees)
            || !identity.PageVisible
            || !identity.ViewerVisible
            || request.Carry is { } carried
                && !_ebookPdfFitCarry.IsCurrent(
                    carried,
                    identity))
        {
            return;
        }

        double zoom = EBookPdfScrollViewer.ZoomFactor;
        ObserveEBookPdfFit(
            request,
            zoom,
            out bool observedZoomValid,
            out bool targetZoomObserved,
            out bool geometryFits,
            out bool pageSizeFits);
        bool fits = observedZoomValid
            && targetZoomObserved
            && geometryFits;
        float observedZoom =
            PdfReaderZoomPolicy.Clamp((float)zoom);
        _ebookPdfZoomRetention.ConfirmFitZoom(observedZoom);
        UpdateEBookPdfZoomValue(observedZoom);
        if (fits)
        {
            if (request.Carry is { } carry)
            {
                _ = _ebookPdfFitCarry.ConfirmCarry(
                    carry,
                    identity);
            }
            else
            {
                _ = _ebookPdfFitCarry.RecordSuccessfulFit(
                    request.Mode,
                    identity,
                    fits: true);
            }
        }
        int percentage = PdfReaderZoomPolicy.Percentage(
            observedZoom);
        string value = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderPdfZoomPercentFormat),
            percentage);
        string statusKey = request.Mode switch
        {
            EBookPdfFitMode.Width when fits =>
                UiTextKey.EBookReaderPdfFitWidthAppliedFormat,
            EBookPdfFitMode.Width
                when targetZoomObserved
                    && request.BoundaryReached =>
                UiTextKey.EBookReaderPdfFitWidthLimitedFormat,
            EBookPdfFitMode.Width =>
                UiTextKey.EBookReaderPdfFitWidthFailedFormat,
            EBookPdfFitMode.Page when fits =>
                UiTextKey.EBookReaderPdfFitPageAppliedFormat,
            EBookPdfFitMode.Page
                when PdfReaderZoomPolicy
                    .ShouldReportFitPageLimited(
                        observedZoom,
                        targetZoomObserved
                            && request.BoundaryReached,
                        pageSizeFits) =>
                UiTextKey.EBookReaderPdfFitPageLimitedFormat,
            _ => UiTextKey.EBookReaderPdfFitPageFailedFormat
        };
        EBookPdfZoomStatus.Text = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(statusKey),
            value);
        EBookPdfZoomStatus.Visibility = Visibility.Visible;
    }

    private void ObserveEBookPdfFit(
        EBookPdfFitRequest request,
        double zoom,
        out bool observedZoomValid,
        out bool targetZoomObserved,
        out bool geometryFits,
        out bool pageSizeFits)
    {
        observedZoomValid =
            double.IsFinite(zoom)
            && zoom > 0;
        targetZoomObserved = observedZoomValid
            && PdfReaderZoomPolicy.IsObservedZoomAtTarget(
                zoom,
                request.TargetZoom);
        pageSizeFits = false;
        geometryFits = false;
        if (!observedZoomValid)
            return;

        if (request.Mode == EBookPdfFitMode.Width)
        {
            geometryFits = PdfReaderZoomPolicy.DoesScaleFitWidth(
                EBookPdfScrollViewer.ViewportWidth,
                EBookPdfPageBorder.ActualWidth,
                (float)zoom);
            return;
        }

        pageSizeFits = PdfReaderZoomPolicy.DoesScaleFitPage(
            EBookPdfScrollViewer.ViewportWidth,
            EBookPdfScrollViewer.ViewportHeight,
            EBookPdfPageBorder.ActualWidth,
            EBookPdfPageBorder.ActualHeight,
            (float)zoom);
        bool offsetsAtOrigin =
            EBookPdfScrollViewer.HorizontalOffset
                <= PdfReaderZoomPolicy.FitPageToleranceDip
            && EBookPdfScrollViewer.VerticalOffset
                <= PdfReaderZoomPolicy.FitPageToleranceDip;
        geometryFits = pageSizeFits
            && offsetsAtOrigin
            && TryGetEBookPdfPageBounds(out Rect pageBounds)
            && PdfReaderZoomPolicy.DoesPageBoundsFitViewport(
                pageBounds.Left,
                pageBounds.Top,
                pageBounds.Width,
                pageBounds.Height,
                EBookPdfScrollViewer.ViewportWidth,
                EBookPdfScrollViewer.ViewportHeight);
    }

    private bool TryGetEBookPdfPageBounds(out Rect bounds)
    {
        try
        {
            bounds = EBookPdfPageBorder
                .TransformToVisual(EBookPdfScrollViewer)
                .TransformBounds(new Rect(
                    0,
                    0,
                    EBookPdfPageBorder.ActualWidth,
                    EBookPdfPageBorder.ActualHeight));
            return true;
        }
        catch (Exception exception)
        {
            bounds = default;
            Log.Warning(
                exception,
                "LibraryEBookPdfFitPageGeometryUnavailable");
            return false;
        }
    }

    private bool IsEBookPdfFitRequestCurrent(
        EBookPdfFitRequest request) =>
        ReferenceEquals(_ebookPdfFitRequest, request)
        && _ebookPdfFitRequests.IsActive(request.Generation)
        && IsEBookPdfFitPresentationCurrent(
            request.AssetId,
            request.SessionGeneration,
            request.PageIndex,
            request.PageImage,
            request.RotationDegrees)
        && (request.Carry is not { } carry
            || _ebookPdfFitCarry.IsCurrent(
                carry,
                CaptureEBookPdfZoomPresentationIdentity()));

    private void ScheduleEBookPdfFitSettlement(
        EBookPdfFitRequest request)
    {
        if (!IsEBookPdfFitRequestCurrent(request)
            || request.SettlementQueued)
        {
            return;
        }

        request.SettlementQueued = true;
        void Settle()
        {
            request.SettlementQueued = false;
            SettleEBookPdfFit(request);
        }

        try
        {
            if (DispatcherQueue.TryEnqueue(
                    Microsoft.UI.Dispatching
                        .DispatcherQueuePriority.Low,
                    Settle))
            {
                return;
            }
        }
        catch
        {
            // Identity checks fail closed if the page is gone.
        }

        request.SettlementQueued = false;
        if (DispatcherQueue.HasThreadAccess)
            SettleEBookPdfFit(request);
    }

    private void SettleEBookPdfFit(
        EBookPdfFitRequest request)
    {
        if (!IsEBookPdfFitRequestCurrent(request))
            return;

        double zoom = EBookPdfScrollViewer.ZoomFactor;
        ObserveEBookPdfFit(
            request,
            zoom,
            out _,
            out bool targetZoomObserved,
            out bool geometryFits,
            out _);
        PdfReaderFitSettlementAction action =
            PdfReaderZoomPolicy.DecideAfterFitObservation(
                targetZoomObserved,
                geometryFits,
                request.ViewRequestsIssued,
                PdfReaderZoomPolicy.MaximumFitViewRequests);
        if (action == PdfReaderFitSettlementAction.Retry)
        {
            request.ViewRequestsIssued += 1;
            if (!IsEBookPdfFitRequestCurrent(request))
                return;
            if (!RequestEBookPdfZoom(
                    request.TargetZoom,
                    preserveFitRequest: true,
                    resetScrollToOrigin:
                        request.Mode == EBookPdfFitMode.Page,
                    disableAnimation: true))
            {
                CompleteEBookPdfFit(request);
                return;
            }
            if (IsEBookPdfFitRequestCurrent(request))
                ScheduleEBookPdfFitSettlement(request);
            return;
        }

        CompleteEBookPdfFit(request);
    }

    private void CancelEBookPdfFitRequest(
        bool clearStatus = true)
    {
        bool hadRequest = _ebookPdfFitRequest is not null;
        _ebookPdfFitRequest = null;
        _ebookPdfFitRequests.Cancel();
        _ = _ebookPdfZoomRetention.CancelPendingFitZoom();
        if (hadRequest && clearStatus)
            EBookPdfZoomStatus.Visibility = Visibility.Collapsed;
    }

    private void CancelEBookPdfFitRequestIfCurrent(
        EBookPdfFitRequest request,
        bool clearStatus = true)
    {
        if (!ReferenceEquals(
                _ebookPdfFitRequest,
                request))
        {
            return;
        }

        _ebookPdfFitRequest = null;
        _ebookPdfFitRequests.Cancel();
        _ = _ebookPdfZoomRetention.CancelPendingFitZoom();
        if (clearStatus)
            EBookPdfZoomStatus.Visibility = Visibility.Collapsed;
    }

    private void ShowEBookPdfFitWidthUnavailable() =>
        ShowEBookPdfFitUnavailable(
            UiTextKey.EBookReaderPdfFitWidthUnavailable);

    private void ShowEBookPdfFitUnavailable(string textKey)
    {
        EBookPdfZoomStatus.Text = _strings.Get(
            textKey);
        EBookPdfZoomStatus.Visibility = Visibility.Visible;
    }

    private void QueueEBookPdfZoomSessionUpdate()
    {
        long lifetimeGeneration = Volatile.Read(
            ref _subscribedEBookReaderPresentationGeneration);
        if (lifetimeGeneration == 0)
        {
            return;
        }

        void CaptureAndApply()
        {
            if (lifetimeGeneration
                != Volatile.Read(ref _pageLifetimeGeneration))
            {
                return;
            }

            CancelEBookPdfFitRequest();
            Guid? assetId = _ebookReader.ActiveAssetId;
            long readerSessionGeneration =
                _ebookReader.SessionGeneration;
            bool validPdfSession =
                _ebookReader.IsOpen
                && _ebookReader.ActiveFormat == EBookFormat.Pdf
                && assetId is not null;
            bool sessionChanged =
                _ebookPdfZoomSessionState.Observe(
                    assetId,
                    _ebookReader.IsOpen,
                    _ebookReader.ActiveFormat);
            if (!validPdfSession
                || sessionChanged
                || readerSessionGeneration
                    != _ebookPdfObservedReaderSessionGeneration)
            {
                CancelEBookPdfRotationRequest(
                    clearStatus: false);
                _ebookPdfRotationMeasurement = null;
                _ebookPdfZoomRetention.Reset();
                _ebookPdfFitCarry.Reset();
                _ebookPdfZoomRestoreRequest = null;
                ClearEBookPdfPointerGesture();
                _ebookPdfObservedReaderSessionGeneration =
                    validPdfSession
                        ? readerSessionGeneration
                        : 0;
            }

            EBookPdfZoomPresentationIdentity identity =
                CaptureEBookPdfZoomPresentationIdentity();
            _ebookPdfFitCarry.ObservePresentation(identity);
            EBookPdfZoomPresentationTicket ticket =
                _ebookPdfZoomRetention.ObservePresentation(identity);
            if (!identity.PageVisible
                || !identity.ViewerVisible)
            {
                ClearEBookPdfPointerGesture();
            }

            ApplyEBookPdfZoomSession(ticket, identity);
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            CaptureAndApply();
        }
        else
        {
            DispatcherQueue.TryEnqueue(CaptureAndApply);
        }
    }

    private EBookPdfZoomPresentationIdentity
        CaptureEBookPdfZoomPresentationIdentity() =>
        new(
            _ebookReader.ActiveAssetId,
            _ebookReader.SessionGeneration,
            _ebookReader.PageIndex,
            _ebookReader.PageImage,
            _ebookReader.PageVisibility == Visibility.Visible,
            EBookPdfScrollViewer.Visibility == Visibility.Visible);

    private void ApplyEBookPdfZoomSession(
        EBookPdfZoomPresentationTicket ticket,
        EBookPdfZoomPresentationIdentity observedIdentity)
    {
        EBookPdfZoomPresentationIdentity currentIdentity =
            CaptureEBookPdfZoomPresentationIdentity();
        if (!_ebookPdfZoomRetention.IsPresentationCurrent(
                ticket,
                currentIdentity)
            || currentIdentity != observedIdentity)
        {
            return;
        }

        if (!_ebookReader.IsOpen
            || _ebookReader.ActiveFormat != EBookFormat.Pdf)
        {
            CancelEBookPdfFitRequest();
            CancelEBookPdfRotationRequest(
                clearStatus: false);
            _ebookPdfRotationMeasurement = null;
            _ebookPdfZoomRetention.Reset();
            _ebookPdfFitCarry.Reset();
            _ebookPdfZoomRestoreRequest = null;
            EBookPdfZoomStatus.Visibility = Visibility.Collapsed;
            return;
        }

        Guid? assetId = _ebookReader.ActiveAssetId;
        if (assetId is null)
        {
            CancelEBookPdfFitRequest();
            CancelEBookPdfRotationRequest(
                clearStatus: false);
            _ebookPdfRotationMeasurement = null;
            _ebookPdfZoomRetention.Reset();
            _ebookPdfFitCarry.Reset();
            _ebookPdfZoomRestoreRequest = null;
            return;
        }

        if (!currentIdentity.PageVisible
            || !currentIdentity.ViewerVisible)
        {
            return;
        }

        if (_ebookPdfZoomRetention.TryBeginRestore(
                ticket,
                currentIdentity,
                out float zoom))
        {
            var restoreRequest =
                new EBookPdfZoomRestoreRequest(
                    ticket,
                    zoom);
            _ebookPdfZoomRestoreRequest =
                restoreRequest;
            EBookPdfScrollViewer.UpdateLayout();
            if (!RequestEBookPdfZoom(
                    zoom,
                    disableAnimation: true,
                    restoreIntentGeneration:
                        ticket.IntentGeneration))
            {
                _ebookPdfZoomRetention.RestoreRejected(
                    ticket.IntentGeneration);
                _ebookPdfZoomRestoreRequest = null;
            }
        }

        UpdateEBookPdfZoomValue(
            EBookPdfScrollViewer.ZoomFactor);
    }

    private void UpdateEBookPdfZoomValue(double zoom)
    {
        int percentage = PdfReaderZoomPolicy.Percentage(
            (float)zoom);
        string value = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderPdfZoomPercentFormat),
            percentage);
        EBookPdfZoomText.Text = value;
        AutomationProperties.SetName(
            EBookPdfZoomText,
            string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.EBookReaderPdfZoomValueAccessibleFormat),
                value));
    }

    private void ShowEBookPdfZoomRejected(double zoom)
    {
        int percentage = PdfReaderZoomPolicy.Percentage(
            (float)zoom);
        string value = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderPdfZoomPercentFormat),
            percentage);
        EBookPdfZoomStatus.Text = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.EBookReaderPdfZoomRejectedFormat),
            value);
        EBookPdfZoomStatus.Visibility = Visibility.Visible;
    }

    private void ApplyEpubReadingPalette()
    {
        bool? highContrast =
            _ebookSystemThemeNotifications?.TryGetHighContrast();
        if (highContrast is null)
        {
            ApplyDefaultEpubPalette();
            return;
        }

        if (highContrast == true)
        {
            if (_ebookSystemThemeNotifications?
                    .TryGetHighContrastColors(
                        out Windows.UI.Color background,
                        out Windows.UI.Color foreground) == true)
            {
                _epubPaletteBrushState.Apply(background, foreground);
                return;
            }

            ApplyDefaultEpubPalette();
            return;
        }

        if (_ebookReader.EpubReadingPalette
            != EBookReaderPalette.ApplicationDefault)
        {
            (string BackgroundKey, string ForegroundKey) resources =
                _ebookReader.EpubReadingPalette switch
                {
                    EBookReaderPalette.White => (
                        "TraceFoldEBookReaderWhiteBackgroundBrush",
                        "TraceFoldEBookReaderWhiteForegroundBrush"),
                    EBookReaderPalette.Paper => (
                        "TraceFoldEBookReaderPaperBackgroundBrush",
                        "TraceFoldEBookReaderPaperForegroundBrush"),
                    EBookReaderPalette.Dark => (
                        "TraceFoldEBookReaderDarkBackgroundBrush",
                        "TraceFoldEBookReaderDarkForegroundBrush"),
                    _ => (string.Empty, string.Empty)
                };
            SolidColorBrush? background = ResolveApplicationBrush(
                resources.BackgroundKey);
            SolidColorBrush? foreground = ResolveApplicationBrush(
                resources.ForegroundKey);
            if (background is null || foreground is null)
            {
                Log.Error(
                    "LibraryEBookReaderPaletteResourceMissing");
                return;
            }
            _epubPaletteBrushState.Apply(
                background.Color,
                foreground.Color);
            return;
        }

        ApplyDefaultEpubPalette();
    }

    private void ApplyDefaultEpubPalette()
    {
        Border[] defaultThemeProbes =
        {
            EBookPaletteDefaultNormalProbe,
            EBookPaletteDefaultPointerOverProbe,
            EBookPaletteDefaultFocusedProbe,
            EBookPaletteDefaultDisabledProbe
        };
        for (int index = 0; index < defaultThemeProbes.Length; index += 1)
        {
            Border probe = defaultThemeProbes[index];
            if (probe.Background is not SolidColorBrush background
                || probe.BorderBrush is not SolidColorBrush foreground)
            {
                Log.Error(
                    "LibraryEBookReaderDefaultPaletteResourceMissing");
                continue;
            }
            _epubPaletteBrushState.ApplyAt(
                index,
                background.Color,
                foreground.Color);
        }
    }

    private static SolidColorBrush? ResolveApplicationBrush(string key)
    {
        Microsoft.UI.Xaml.Application? application =
            Microsoft.UI.Xaml.Application.Current;
        if (string.IsNullOrEmpty(key)
            || application is null
            || !application.Resources.TryGetValue(
                key,
                out object? value))
        {
            return null;
        }
        return value as SolidColorBrush;
    }

    private void RevealEBookChapterSelection(int start, int length)
    {
        if (length <= 0 || EBookChapterText.Text.Length == 0)
            return;

        try
        {
            EBookChapterText.UpdateLayout();
            int characterIndex = Math.Clamp(
                start,
                0,
                EBookChapterText.Text.Length - 1);
            Windows.Foundation.Rect characterRect =
                EBookChapterText.GetRectFromCharacterIndex(
                    characterIndex,
                    trailingEdge: false);
            if (!double.IsFinite(characterRect.X)
                || !double.IsFinite(characterRect.Y)
                || !double.IsFinite(characterRect.Width)
                || !double.IsFinite(characterRect.Height)
                || characterRect.Width <= 0
                || characterRect.Height <= 0)
            {
                return;
            }

            EBookChapterText.StartBringIntoView(
                new BringIntoViewOptions
                {
                    AnimationDesired = true,
                    TargetRect = characterRect,
                    VerticalAlignmentRatio = 0.25,
                    HorizontalAlignmentRatio = 0.5
                });
        }
        catch (Exception error) when (
            error is ArgumentException
                or InvalidOperationException)
        {
            // Selection remains the authoritative result if this platform
            // cannot provide a text character rectangle while layout changes.
        }
    }

    private void UnsubscribeReadingProgressRefresh()
    {
        if (!_subscribedToReadingProgressRefresh)
        {
            return;
        }

        _comicEditors.ReadingProgressCommitted -=
            OnReadingProgressCommitted;
        _ebookReader.ReadingProgressCommitted -=
            OnEBookReadingProgressCommitted;
        ViewModel.PropertyChanged -=
            OnReadingProgressRefreshStateChanged;
        ViewModel.SavedViews.PropertyChanged -=
            OnReadingProgressRefreshStateChanged;
        ViewModel.Inspector.Metadata.PropertyChanged -=
            OnReadingProgressRefreshStateChanged;
        ViewModel.ReadingProgressRefreshReadinessChanged -=
            OnReadingProgressRefreshReadinessChanged;
        _subscribedToReadingProgressRefresh = false;
    }

    private void OnReadingProgressCommitted()
    {
        // Reader owners invoke this synchronously while retaining their own
        // load/close gate. Record the commit and return; collection refresh
        // work stays on the UI queue.
        long commitGeneration =
            ViewModel.NotifyReadingProgressCommitted();
        if (commitGeneration == 0)
        {
            return;
        }

        Interlocked.Exchange(
            ref _pendingReadingProgressCommitGeneration,
            commitGeneration);
        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        try
        {
            _ = DispatcherQueue.TryEnqueue(
                () => RequestReadingProgressRefresh(
                    lifetimeGeneration));
        }
        catch
        {
            // Page unload owns cancellation of pending UI work.
        }
    }

    private void OnEBookReadingProgressCommitted()
    {
        // InProgress is deliberately the legacy comic-only filter. A first
        // E-book position can only change collection membership for the
        // explicit HasSavedPosition filter.
        if (ViewModel.Filter.AppliedQuery.ReadingProgress
            != LibraryReadingProgressFilter.HasSavedPosition)
        {
            return;
        }
        OnReadingProgressCommitted();
    }

    private void OnReadingProgressRefreshStateChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        bool isSafeTransition =
            (sender is LibraryViewModel
                && args.PropertyName is
                    nameof(LibraryViewModel.IsBusy)
                    or nameof(LibraryViewModel.IsRefreshing))
            || (sender is LibrarySavedViewsViewModel
                && args.PropertyName ==
                    nameof(LibrarySavedViewsViewModel.IsBusy))
            || (sender is MetadataEditorViewModel
                && args.PropertyName ==
                    nameof(MetadataEditorViewModel.IsSaving));
        if (!isSafeTransition)
        {
            return;
        }
        ResumeReadingProgressRefreshIfPending();
    }

    private void OnReadingProgressRefreshReadinessChanged(
        object? sender,
        EventArgs args)
    {
        _ = sender;
        _ = args;
        ResumeReadingProgressRefreshIfPending();
    }

    private void RequestReadingProgressRefresh(
        long lifetimeGeneration)
    {
        if (!IsPageLifetimeCurrent(lifetimeGeneration))
        {
            return;
        }
        if (!ViewModel.Filter.AppliedQuery.ReadingProgress.IsResumeFilter())
        {
            Interlocked.Exchange(
                ref _readingProgressRefreshPending,
                0);
            return;
        }

        Interlocked.Exchange(
            ref _readingProgressRefreshPending,
            1);
        StartReadingProgressRefresh(lifetimeGeneration);
    }

    private void ResumeReadingProgressRefreshIfPending()
    {
        if (Volatile.Read(ref _readingProgressRefreshPending) == 0)
        {
            return;
        }

        long lifetimeGeneration =
            Volatile.Read(ref _pageLifetimeGeneration);
        try
        {
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsPageLifetimeCurrent(lifetimeGeneration))
                {
                    return;
                }
                if (!ViewModel.Filter.AppliedQuery.ReadingProgress.IsResumeFilter())
                {
                    Interlocked.Exchange(
                        ref _readingProgressRefreshPending,
                        0);
                    return;
                }
                StartReadingProgressRefresh(lifetimeGeneration);
            });
        }
        catch
        {
            // Page unload owns cancellation of pending UI work.
        }
    }

    private bool CanStartReadingProgressRefresh(
        long lifetimeGeneration,
        out CancellationTokenSource? pageCancellation)
    {
        pageCancellation =
            Volatile.Read(ref _pageOperationCancellation);
        return Volatile.Read(ref _readingProgressRefreshPending) != 0
            && pageCancellation is not null
            && !pageCancellation.IsCancellationRequested
            && IsPageLifetimeCurrent(lifetimeGeneration)
            && ViewModel.Filter.AppliedQuery.ReadingProgress.IsResumeFilter()
            && ViewModel.CanAttemptReadingProgressRefresh;
    }

    private void StartReadingProgressRefresh(
        long lifetimeGeneration)
    {
        if (!CanStartReadingProgressRefresh(
                lifetimeGeneration,
                out CancellationTokenSource? pageCancellation))
        {
            return;
        }
        if (Interlocked.CompareExchange(
                ref _readingProgressRefreshRunning,
                1,
                0) != 0)
        {
            return;
        }

        Task task = RunReadingProgressRefreshAsync(
            lifetimeGeneration,
            pageCancellation!);
        _readingProgressRefreshTask = task;
        _ = ObserveReadingProgressRefreshAsync(
            task,
            lifetimeGeneration);
    }

    private async Task RunReadingProgressRefreshAsync(
        long lifetimeGeneration,
        CancellationTokenSource pageCancellation)
    {
        try
        {
            while (IsPageLifetimeCurrent(lifetimeGeneration)
                && ReferenceEquals(
                    Volatile.Read(ref _pageOperationCancellation),
                    pageCancellation)
                && !pageCancellation.IsCancellationRequested)
            {
                if (!CanStartReadingProgressRefresh(
                        lifetimeGeneration,
                        out _))
                {
                    if (!ViewModel.Filter.AppliedQuery.ReadingProgress.IsResumeFilter())
                    {
                        Interlocked.Exchange(
                            ref _readingProgressRefreshPending,
                            0);
                    }
                    return;
                }
                if (Interlocked.Exchange(
                        ref _readingProgressRefreshPending,
                        0) == 0)
                {
                    return;
                }

                long commitGeneration = Interlocked.Read(
                    ref _pendingReadingProgressCommitGeneration);
                LibraryQuery query = ViewModel.Filter.AppliedQuery;
                LibraryReadingProgressRefreshOutcome outcome =
                    await ViewModel.RefreshAfterReadingProgressCommitAsync(
                        commitGeneration,
                        query,
                        pageCancellation.Token,
                        () => IsPageLifetimeCurrent(
                            lifetimeGeneration));
                if (!IsPageLifetimeCurrent(lifetimeGeneration)
                    || !ReferenceEquals(
                        Volatile.Read(ref _pageOperationCancellation),
                        pageCancellation))
                {
                    return;
                }
                if (outcome
                    == LibraryReadingProgressRefreshOutcome.Deferred)
                {
                    Interlocked.Exchange(
                        ref _readingProgressRefreshPending,
                        1);
                    return;
                }
                if (outcome
                    == LibraryReadingProgressRefreshOutcome.Failed)
                {
                    Interlocked.Exchange(
                        ref _readingProgressRefreshPending,
                        0);
                    Log.Error("LibraryReadingProgressRefreshIncomplete");
                    return;
                }
            }
        }
        catch (OperationCanceledException)
            when (pageCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "LibraryReadingProgressRefreshFailed");
        }
    }

    private async Task ObserveReadingProgressRefreshAsync(
        Task task,
        long lifetimeGeneration)
    {
        try
        {
            await task;
        }
        finally
        {
            Volatile.Write(
                ref _readingProgressRefreshRunning,
                0);
            if (ReferenceEquals(
                    Volatile.Read(ref _readingProgressRefreshTask),
                    task))
            {
                _readingProgressRefreshTask = null;
            }
            if (IsPageLifetimeCurrent(lifetimeGeneration)
                && CanStartReadingProgressRefresh(
                    lifetimeGeneration,
                    out _))
            {
                StartReadingProgressRefresh(
                    lifetimeGeneration);
            }
        }
    }

    private async Task WaitForReadingProgressRefreshAsync()
    {
        Task? task = Volatile.Read(
            ref _readingProgressRefreshTask);
        if (task is not null)
        {
            await task;
        }
    }

    private async void OnFilterApplyClick(object sender, RoutedEventArgs args)
    {
        try
        {
            _ = sender;
            _ = args;
            if (!TryReadSelection(
                    MediaFilterSelector,
                    out LibraryMediaFilter media)
                || !TryReadSelection(
                    DisplayNameFilterSelector,
                    out LibraryDisplayNameFilter displayName)
                || !TryReadSelection(
                    LifecycleStateSelector,
                    out LibraryLifecycleState lifecycleState)
                || !TryReadSelection(
                    ReadingProgressFilterSelector,
                    out LibraryReadingProgressFilter readingProgress))
            {
                return;
            }

            long lifetime = Volatile.Read(ref _pageLifetimeGeneration);
            bool categoryChanged = ViewModel.Filter.AppliedQuery.Media != media;
            ViewModel.Filter.Media = media;
            ViewModel.Filter.DisplayName = displayName;
            ViewModel.Filter.LifecycleState = lifecycleState;
            ViewModel.Filter.ReadingProgress = readingProgress;
            bool applied = await ViewModel.TryApplyFilterCandidateAsync(
                ViewModel.Filter.BuildDraftQuery(),
                CancellationToken.None);
            if (applied && IsPageLifetimeCurrent(lifetime))
            {
                FilterFlyout.Hide();
                if (categoryChanged && ViewModel.Filter.AppliedQuery.Media == media
                    && !ViewModel.Selection.HasSelection && ViewModel.Items.Count > 0)
                {
                    LibraryGrid.ScrollIntoView(
                        ViewModel.Items[0],
                        ScrollIntoViewAlignment.Leading);
                }
            }
        }
        catch
        {
            // The view model reports the stable failure state; keep the
            // flyout and applied filter unchanged.
        }
    }

    private void OnFilterCancelClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        ViewModel.Filter.CancelDraft();
        FilterFlyout.Hide();
    }

    private async void OnAuthorFilterTextChanged(
        AutoSuggestBox sender,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            await ViewModel.Filter.Authors.SearchAsync(
                sender.Text,
                CancellationToken.None);
        }
    }

    private async void OnSeriesFilterTextChanged(
        AutoSuggestBox sender,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            await ViewModel.Filter.Series.SearchAsync(
                sender.Text,
                CancellationToken.None);
        }
    }

    private async void OnTagFilterTextChanged(
        AutoSuggestBox sender,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            await ViewModel.Filter.Tags.SearchAsync(
                sender.Text,
                CancellationToken.None);
        }
    }

    private void OnAuthorFilterSuggestionChosen(
        AutoSuggestBox sender,
        AutoSuggestBoxSuggestionChosenEventArgs args) =>
        SelectSuggestion(sender, args, ViewModel.Filter.Authors);

    private void OnSeriesFilterSuggestionChosen(
        AutoSuggestBox sender,
        AutoSuggestBoxSuggestionChosenEventArgs args) =>
        SelectSuggestion(sender, args, ViewModel.Filter.Series);

    private void OnTagFilterSuggestionChosen(
        AutoSuggestBox sender,
        AutoSuggestBoxSuggestionChosenEventArgs args) =>
        SelectSuggestion(sender, args, ViewModel.Filter.Tags);

    private void OnRemoveAuthorFilterTerm(object sender, RoutedEventArgs args) =>
        RemoveFilterTerm(sender, ViewModel.Filter.Authors);

    private void OnRemoveSeriesFilterTerm(object sender, RoutedEventArgs args) =>
        RemoveFilterTerm(sender, ViewModel.Filter.Series);

    private void OnRemoveTagFilterTerm(object sender, RoutedEventArgs args) =>
        RemoveFilterTerm(sender, ViewModel.Filter.Tags);

    private async void OnRemoveActiveFilterClick(
        object sender,
        RoutedEventArgs args)
    {
        try
        {
            _ = args;
            if (sender is FrameworkElement
                {
                    DataContext: LibraryFilterChipViewModel chip
                })
            {
                await ViewModel.TryApplyFilterCandidateAsync(
                    ViewModel.Filter.BuildQueryWithoutChip(chip.Key),
                    CancellationToken.None);
            }
        }
        catch
        {
            // A failed candidate leaves the existing chip and selection intact.
        }
    }

    private async void OnClearFiltersClick(object sender, RoutedEventArgs args)
    {
        try
        {
            _ = sender;
            _ = args;
            await ViewModel.TryApplyFilterCandidateAsync(
                ViewModel.Filter.BuildClearedQuery(),
                CancellationToken.None);
        }
        catch
        {
            // A failed candidate leaves every applied filter unchanged.
        }
    }

    private void OnAuthorSelectionChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        ApplyPicker(AuthorPicker);
    }

    private void OnSeriesSelectionChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        ApplyPicker(SeriesPicker);
    }

    private void OnTagSelectionChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        ApplyPicker(TagPicker);
    }

    private void ApplyPicker(TaxonomyPickerControl picker)
    {
        TaxonomyPickerViewModel? pickerViewModel = picker.ViewModel;
        if (_synchronizingPickers || pickerViewModel is null)
        {
            return;
        }

        ViewModel.Inspector.Metadata.ApplyTaxonomySelection(
            pickerViewModel.Kind,
            pickerViewModel.SelectedTerms);
    }

    private void SynchronizePickers()
    {
        _synchronizingPickers = true;
        try
        {
            MetadataEditorViewModel metadata = ViewModel.Inspector.Metadata;
            AuthorPicker.ViewModel!.SetSelectedTerms(metadata.Authors);
            SeriesPicker.ViewModel!.SetSelectedTerms(
                metadata.Series is null ? [] : [metadata.Series]);
            TagPicker.ViewModel!.SetSelectedTerms(metadata.Tags);
        }
        finally
        {
            _synchronizingPickers = false;
        }
    }

    private void SynchronizeSortControls()
    {
        _synchronizingSortControls = true;
        try
        {
            SelectTaggedItem(
                SortFieldSelector,
                ViewModel.Filter.AppliedQuery.SortField.ToString());
            SelectTaggedItem(
                SortDirectionSelector,
                ViewModel.Filter.AppliedQuery.SortDirection.ToString());
        }
        finally
        {
            _synchronizingSortControls = false;
        }
    }

    private void SynchronizeSearchScopeControl()
    {
        _synchronizingSearchScopeControls = true;
        try
        {
            SelectTaggedItem(
                SearchScopeSelector,
                ViewModel.Filter.AppliedQuery.SearchScope.ToString());
        }
        finally
        {
            _synchronizingSearchScopeControls = false;
        }
    }

    private static void SelectSuggestion(
        AutoSuggestBox sender,
        AutoSuggestBoxSuggestionChosenEventArgs args,
        ExistingTaxonomyFilterViewModel filter)
    {
        if (args.SelectedItem is TaxonomyTermDto term)
        {
            filter.Select(term);
            sender.Text = string.Empty;
        }
    }

    private static void RemoveFilterTerm(
        object sender,
        ExistingTaxonomyFilterViewModel filter)
    {
        if (sender is FrameworkElement { DataContext: TaxonomyTermDto term })
        {
            filter.Remove(term);
        }
    }

    private static bool TryReadSelection<TEnum>(
        ComboBox selector,
        out TEnum value)
        where TEnum : struct, Enum
    {
        if (selector.SelectedItem is ComboBoxItem { Tag: string raw }
            && Enum.TryParse(raw, ignoreCase: false, out value)
            && Enum.IsDefined(value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static void SelectTaggedItem(ComboBox selector, string value)
    {
        selector.SelectedItem = selector.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Tag, value));
    }

    private sealed record EBookPdfFitRequest(
        EBookPdfFitMode Mode,
        long Generation,
        Guid AssetId,
        long SessionGeneration,
        int PageIndex,
        ImageSource PageImage,
        int RotationDegrees,
        EBookPdfFitCarryTicket? Carry,
        float TargetZoom,
        bool BoundaryReached)
    {
        public bool SettlementQueued { get; set; }

        public int ViewRequestsIssued { get; set; } = 1;
    }

    private sealed record EBookPdfRotationMeasurement(
        Guid AssetId,
        long SessionGeneration,
        int PageIndex,
        ImageSource Image,
        double Width,
        double Height);

    private sealed class EBookPdfRotationRequest(
        long generation,
        EBookPdfRotationMeasurement measurement,
        int previousDegrees,
        int targetDegrees,
        float targetZoom,
        EBookPdfFitCarryTicket? fitCarry)
    {
        public long Generation { get; } = generation;

        public EBookPdfRotationMeasurement Measurement { get; } =
            measurement;

        public Guid AssetId => Measurement.AssetId;

        public long SessionGeneration =>
            Measurement.SessionGeneration;

        public int PageIndex => Measurement.PageIndex;

        public ImageSource Image => Measurement.Image;

        public int PreviousDegrees { get; } = previousDegrees;

        public int TargetDegrees { get; } = targetDegrees;

        public float TargetZoom { get; } = targetZoom;

        public EBookPdfFitCarryTicket? FitCarry { get; } =
            fitCarry;

        public int RetryCount { get; set; }

        public bool SettlementQueued { get; set; }
    }

    private sealed record EBookPdfZoomRestoreRequest(
        EBookPdfZoomPresentationTicket Presentation,
        float TargetZoom);

    private sealed class LibraryGridSelectionSurface(
        ListView grid,
        Action<IReadOnlyList<LibraryCardViewModel>> restoreSelection)
        : ILibraryGridSelectionSurface
    {
        public int SelectedCount => grid.SelectedItems.Count;

        public LibraryCardViewModel? SingleSelectedItem =>
            SelectedCount == 1
                ? grid.SelectedItems[0] as LibraryCardViewModel
                : null;

        public void SelectOnly(
            IReadOnlyList<LibraryCardViewModel> items) =>
            restoreSelection(items);
    }
}

public readonly record struct EBookPdfZoomPresentationIdentity(
    Guid? AssetId,
    long SessionGeneration,
    int PageIndex,
    object? Image,
    bool PageVisible,
    bool ViewerVisible);

public readonly record struct EBookPdfZoomPresentationTicket(
    long PresentationGeneration,
    long IntentGeneration,
    EBookPdfZoomPresentationIdentity Identity);

public enum EBookPdfFitMode
{
    Width,
    Page
}

public readonly record struct EBookPdfFitCarryTicket(
    long Generation,
    EBookPdfFitMode Mode,
    EBookPdfZoomPresentationIdentity Identity);

public sealed class EBookPdfFitRequestState
{
    private long _generation;
    private long _activeGeneration;

    public long Generation =>
        Volatile.Read(ref _generation);

    public long Begin()
    {
        long generation = Interlocked.Increment(ref _generation);
        Volatile.Write(ref _activeGeneration, generation);
        return generation;
    }

    public bool IsActive(long generation) =>
        generation != 0
        && Volatile.Read(ref _generation) == generation
        && Volatile.Read(ref _activeGeneration) == generation;

    public bool TryClaimCompletion(long generation)
    {
        if (!IsActive(generation))
            return false;

        return Interlocked.CompareExchange(
                ref _activeGeneration,
                0,
                generation)
            == generation
            && Volatile.Read(ref _generation) == generation;
    }

    public bool IsCompletionCurrent(long generation) =>
        generation != 0
        && Volatile.Read(ref _generation) == generation
        && Volatile.Read(ref _activeGeneration) == 0;

    public bool IsQuiescentAt(long generation) =>
        Volatile.Read(ref _generation) == generation
        && Volatile.Read(ref _activeGeneration) == 0;

    public void Cancel()
    {
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _activeGeneration, 0);
    }
}

public sealed class EBookPdfFitCarryState
{
    private long _generation;
    private EBookPdfFitCarryTicket? _active;

    public EBookPdfFitMode? CurrentMode => _active?.Mode;

    public static bool IsUserZoomDelta(
        double observedZoom,
        double baselineZoom) =>
        double.IsFinite(observedZoom)
        && double.IsFinite(baselineZoom)
        && Math.Abs(observedZoom - baselineZoom)
            > EBookPdfZoomRetentionState.ZoomTolerance;

    public void ObservePresentation(
        EBookPdfZoomPresentationIdentity identity)
    {
        if (!IsUsable(identity)
            || _active is { } active
                && !SamePresentation(
                    active.Identity,
                    identity))
        {
            Clear();
        }
    }

    public EBookPdfFitCarryTicket? CaptureCurrent(
        EBookPdfZoomPresentationIdentity identity) =>
        _active is { } active
            && IsCurrent(active, identity)
                ? active
                : null;

    public bool IsCurrent(
        EBookPdfFitCarryTicket ticket,
        EBookPdfZoomPresentationIdentity identity) =>
        _active is { } active
        && ticket == active
        && ticket.Generation == _generation
        && IsUsable(identity)
        && SamePresentation(ticket.Identity, identity);

    public bool ConfirmCarry(
        EBookPdfFitCarryTicket ticket,
        EBookPdfZoomPresentationIdentity identity) =>
        IsCurrent(ticket, identity);

    public bool RecordSuccessfulFit(
        EBookPdfFitMode mode,
        EBookPdfZoomPresentationIdentity identity,
        bool fits)
    {
        if (!fits || !IsUsable(identity))
            return false;

        _generation += 1;
        _active = new(
            _generation,
            mode,
            identity);
        return true;
    }

    public void CancelForManualZoom() => Clear();

    public void Reset() => Clear();

    private void Clear()
    {
        _active = null;
        _generation += 1;
    }

    private static bool IsUsable(
        EBookPdfZoomPresentationIdentity identity) =>
        identity.AssetId is not null
        && identity.Image is not null
        && identity.PageVisible
        && identity.ViewerVisible;

    private static bool SamePresentation(
        EBookPdfZoomPresentationIdentity left,
        EBookPdfZoomPresentationIdentity right) =>
        left.AssetId == right.AssetId
        && left.SessionGeneration == right.SessionGeneration
        && left.PageIndex == right.PageIndex
        && ReferenceEquals(left.Image, right.Image)
        && left.PageVisible == right.PageVisible
        && left.ViewerVisible == right.ViewerVisible;
}

public sealed class EBookPdfZoomRetentionState
{
    public const float ZoomTolerance = 0.001f;

    private bool _restorePending = true;
    private long _presentationGeneration;
    private long _intentGeneration;
    private long? _activeRestoreIntent;
    private float? _activeRestoreTarget;
    private float? _pendingUserTarget;
    private float? _pendingFitTarget;
    private float _stableBeforePendingFit =
        PdfReaderZoomPolicy.DefaultZoom;
    private float _lastConfirmedZoom =
        PdfReaderZoomPolicy.DefaultZoom;
    private int _restoreAttempts;

    public float StableZoom { get; private set; } =
        PdfReaderZoomPolicy.DefaultZoom;

    public bool HasPendingFitZoom =>
        _pendingFitTarget is not null;

    public void Reset()
    {
        StableZoom = PdfReaderZoomPolicy.DefaultZoom;
        _lastConfirmedZoom = PdfReaderZoomPolicy.DefaultZoom;
        _stableBeforePendingFit = PdfReaderZoomPolicy.DefaultZoom;
        _pendingFitTarget = null;
        _restorePending = true;
        _activeRestoreIntent = null;
        _activeRestoreTarget = null;
        _pendingUserTarget = null;
        _restoreAttempts = 0;
        _intentGeneration += 1;
        _presentationGeneration += 1;
    }

    public EBookPdfZoomPresentationTicket ObservePresentation(
        EBookPdfZoomPresentationIdentity identity)
    {
        _presentationGeneration += 1;
        if (!identity.PageVisible
            || !identity.ViewerVisible)
        {
            _ = CancelPendingFitZoom();
            _restorePending = true;
            _activeRestoreIntent = null;
            _activeRestoreTarget = null;
            _pendingUserTarget = null;
            _restoreAttempts = 0;
        }

        return new EBookPdfZoomPresentationTicket(
            _presentationGeneration,
            _intentGeneration,
            identity);
    }

    public bool IsPresentationCurrent(
        EBookPdfZoomPresentationTicket ticket,
        EBookPdfZoomPresentationIdentity currentIdentity) =>
        ticket.PresentationGeneration
            == _presentationGeneration
        && ticket.IntentGeneration
            == _intentGeneration
        && ticket.Identity.AssetId
            == currentIdentity.AssetId
        && ticket.Identity.SessionGeneration
            == currentIdentity.SessionGeneration
        && ticket.Identity.PageIndex
            == currentIdentity.PageIndex
        && ReferenceEquals(
            ticket.Identity.Image,
            currentIdentity.Image)
        && ticket.Identity.PageVisible
            == currentIdentity.PageVisible
        && ticket.Identity.ViewerVisible
            == currentIdentity.ViewerVisible;

    public bool TryBeginRestore(
        EBookPdfZoomPresentationTicket ticket,
        EBookPdfZoomPresentationIdentity currentIdentity,
        out float zoom)
    {
        zoom = StableZoom;
        if (_pendingFitTarget is not null
            || !_restorePending
            || !IsPresentationCurrent(
                ticket,
                currentIdentity)
            || !currentIdentity.PageVisible
            || !currentIdentity.ViewerVisible)
        {
            return false;
        }

        _restorePending = false;
        _activeRestoreIntent = ticket.IntentGeneration;
        _activeRestoreTarget = StableZoom;
        _restoreAttempts = 1;
        return true;
    }

    public void RestoreRejected(long intentGeneration)
    {
        if (intentGeneration != _intentGeneration)
            return;

        _restorePending = true;
        _activeRestoreIntent = null;
        _activeRestoreTarget = null;
        _restoreAttempts = 0;
    }

    public long AcceptUserZoom(float zoom)
    {
        if (_pendingFitTarget is not null)
            _ = CancelPendingFitZoom();
        StableZoom = PdfReaderZoomPolicy.Clamp(zoom);
        _restorePending = false;
        _activeRestoreIntent = null;
        _activeRestoreTarget = null;
        _pendingUserTarget = StableZoom;
        _restoreAttempts = 0;
        _intentGeneration += 1;
        return _intentGeneration;
    }

    public void BeginFitZoom(
        float targetZoom,
        float observedZoom)
    {
        float target = PdfReaderZoomPolicy.Clamp(targetZoom);
        if (_pendingFitTarget is not null)
        {
            _pendingFitTarget = target;
            return;
        }

        if (_pendingUserTarget is float pendingUserTarget)
        {
            float observed = PdfReaderZoomPolicy.Clamp(observedZoom);
            StableZoom =
                Math.Abs(observed - pendingUserTarget)
                    <= ZoomTolerance
                    ? observed
                    : _lastConfirmedZoom;
            _lastConfirmedZoom = StableZoom;
            _pendingUserTarget = null;
        }

        _stableBeforePendingFit = StableZoom;
        _pendingFitTarget = target;
        _restorePending = false;
        _activeRestoreIntent = null;
        _activeRestoreTarget = null;
        _pendingUserTarget = null;
        _restoreAttempts = 0;
        _intentGeneration += 1;
    }

    public bool CancelPendingFitZoom()
    {
        if (_pendingFitTarget is null)
            return false;

        _pendingFitTarget = null;
        StableZoom = _stableBeforePendingFit;
        _lastConfirmedZoom = StableZoom;
        _pendingUserTarget = null;
        _activeRestoreIntent = null;
        _activeRestoreTarget = null;
        _restorePending = true;
        _restoreAttempts = 0;
        _intentGeneration += 1;
        return true;
    }

    public void ConfirmFitZoom(float observedZoom)
    {
        float zoom = PdfReaderZoomPolicy.Clamp(observedZoom);
        _pendingFitTarget = null;
        _stableBeforePendingFit = zoom;
        _lastConfirmedZoom = zoom;
        StableZoom = zoom;
        _pendingUserTarget = null;
        _activeRestoreIntent = null;
        _activeRestoreTarget = null;
        _restorePending = false;
        _restoreAttempts = 0;
        _intentGeneration += 1;
    }

    public bool TryGetRestoreMismatch(
        float actualZoom,
        out float targetZoom)
    {
        targetZoom = _activeRestoreTarget ?? StableZoom;
        return _activeRestoreIntent == _intentGeneration
            && _activeRestoreTarget is not null
            && Math.Abs(actualZoom - targetZoom)
                > ZoomTolerance;
    }

    public bool TryPrepareRestoreRetry(
        float actualZoom,
        int maximumAttempts,
        out float targetZoom)
    {
        targetZoom = _activeRestoreTarget ?? StableZoom;
        if (!TryGetRestoreMismatch(
                actualZoom,
                out targetZoom))
        {
            return false;
        }

        if (_restoreAttempts >= maximumAttempts)
        {
            AbandonRestore(actualZoom);
            return false;
        }

        _restoreAttempts += 1;
        return true;
    }

    public bool ObserveFinalVisibleZoom(float actualZoom)
    {
        float zoom = PdfReaderZoomPolicy.Clamp(actualZoom);
        if (_pendingFitTarget is not null)
            return false;

        if (_pendingUserTarget is float userTarget)
        {
            if (Math.Abs(zoom - userTarget) > ZoomTolerance)
                return false;

            StableZoom = zoom;
            _lastConfirmedZoom = zoom;
            _pendingUserTarget = null;
            _restorePending = false;
            _restoreAttempts = 0;
            return true;
        }

        if (_activeRestoreIntent == _intentGeneration
            && _activeRestoreTarget is float restoreTarget)
        {
            if (Math.Abs(zoom - restoreTarget) > ZoomTolerance)
                return false;

            StableZoom = zoom;
            _lastConfirmedZoom = zoom;
            _restorePending = false;
            return true;
        }

        StableZoom = zoom;
        _lastConfirmedZoom = zoom;
        _restorePending = false;
        _restoreAttempts = 0;
        return true;
    }

    private void AbandonRestore(float actualZoom)
    {
        StableZoom = PdfReaderZoomPolicy.Clamp(actualZoom);
        _lastConfirmedZoom = StableZoom;
        _restorePending = false;
        _activeRestoreIntent = null;
        _activeRestoreTarget = null;
        _pendingUserTarget = null;
        _restoreAttempts = 0;
    }
}
