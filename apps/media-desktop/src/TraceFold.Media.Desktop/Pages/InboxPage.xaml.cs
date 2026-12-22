using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Desktop.Controls;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class InboxPage : Page
{
    private bool _synchronizingPickers;
    private bool _synchronizingGridSelection;
    private bool _restoreListFocusAfterRefresh;
    private CancellationTokenSource? _pageOperationCancellation;
    private CancellationTokenSource? _completedPageLoadCancellation;
    private InboxPageStartupSequence? _startupSequence;

    public InboxPage(
        InboxViewModel viewModel,
        ITaxonomyService taxonomyService,
        IStartupCoordinator startupCoordinator)
    {
        ViewModel = viewModel;
        _startupCoordinator = startupCoordinator;
        InitializeComponent();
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
        ViewModel.Selection.PropertyChanged += OnInboxSelectionPropertyChanged;
        ViewModel.Inspector.PropertyChanged += OnInboxInspectorPropertyChanged;
        ViewModel.FocusRequested += OnFocusRequested;
        ViewModel.PropertyChanged += OnInboxReviewChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public InboxViewModel ViewModel { get; }

    private readonly IStartupCoordinator _startupCoordinator;

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        await OpenInboxPageAsync();
    }

    private async void OnRetryInboxOpen(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (IsLoaded && _startupSequence is null && InboxOpenRetryButton.Visibility == Visibility.Visible)
            await OpenInboxPageAsync();
    }

    private async Task OpenInboxPageAsync()
    {
        _completedPageLoadCancellation = null;
        InboxPageStartupSequence? previousStartupSequence = _startupSequence;
        CancellationTokenSource? previousCancellation = _pageOperationCancellation;
        _startupSequence = null;
        var pageCancellation = new CancellationTokenSource();
        _pageOperationCancellation = pageCancellation;
        CancellationToken cancellationToken = pageCancellation.Token;
        bool Current() => !cancellationToken.IsCancellationRequested
            && ReferenceEquals(_pageOperationCancellation, pageCancellation);

        InboxPageStartupSequence? startupSequence = null;
        try
        {
            ShowInboxStartup(failed: false);
            previousStartupSequence?.Dispose();
            previousCancellation?.Cancel();
            previousCancellation?.Dispose();
            if (!Current())
                return;

            startupSequence = new InboxPageStartupSequence(
                _startupCoordinator,
                cancellationToken,
                Current,
                _ => ViewModel.StopPageSessionAsync(),
                ViewModel.LoadAsync,
                ViewModel.StartAutomaticRefresh);
            _startupSequence = startupSequence;
            bool completedReadyLoad = await startupSequence.RunAsync();
            if (!Current() || !ReferenceEquals(_startupSequence, startupSequence))
                return;
            if (!completedReadyLoad || _startupCoordinator.Current.State != StartupState.Ready)
            {
                ShowInboxStartup(failed: true);
                return;
            }

            _completedPageLoadCancellation = pageCancellation;
            InboxStartupPanel.Visibility = Visibility.Collapsed;
            WorkspaceHost.Visibility = Visibility.Visible;
            UpdateInspectorButtonVisibility();
            ProjectCurrentInboxSelection();
        }
        catch (Exception error)
        {
            if (Current())
            {
                _completedPageLoadCancellation = null;
                Log.Warning("InboxPageOpenFailed {ErrorType}", error.GetType().Name);
                ShowInboxStartup(failed: true);
            }
        }
        finally
        {
            startupSequence?.Dispose();
            if (ReferenceEquals(_startupSequence, startupSequence))
                _startupSequence = null;
        }
    }

    private void ShowInboxStartup(bool failed)
    {
        WorkspaceHost.Visibility = Visibility.Collapsed;
        InboxOpening.Visibility = failed ? Visibility.Collapsed : Visibility.Visible;
        InboxOpenFailed.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        InboxOpenRetryButton.Visibility = InboxOpenFailed.Visibility;
        InboxStartupPanel.Visibility = Visibility.Visible;
    }

    private async void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        _completedPageLoadCancellation = null;
        CancellationTokenSource? pageCancellation = _pageOperationCancellation;
        pageCancellation?.Cancel();
        InboxPageStartupSequence? startupSequence = _startupSequence;
        if (ReferenceEquals(_startupSequence, startupSequence))
        {
            _startupSequence = null;
        }
        startupSequence?.Dispose();
        ViewModel.RefreshCommand.Cancel();
        try
        {
            Exception? cleanupFailure = await InboxPageCleanup.RunAsync(
                ViewModel.StopPageSessionAsync,
                PreviewControl.StopAsync,
                () => ViewModel.Inspector.Metadata.FlushAsync(
                    CancellationToken.None));
            if (cleanupFailure is not null)
            {
                Log.Error(cleanupFailure, "InboxPageUnloadCleanupFailed");
            }
        }
        finally
        {
            pageCancellation?.Dispose();
            if (ReferenceEquals(_pageOperationCancellation, pageCancellation))
            {
                _pageOperationCancellation = null;
            }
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

        await ViewModel.SelectManySafeAsync(
            InboxGrid.SelectedItems.Cast<InboxCardViewModel>().ToArray(),
            CancellationToken.None);
        ProjectCurrentInboxPickerIfOwned();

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
        _restoreListFocusAfterRefresh = IsFocusWithinInboxList();
    }

    private void OnGridItemsReplaced(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        try
        {
            RestoreGridSelectionFromViewModel();
            ProjectCurrentInboxPickerIfOwned();
        }
        finally
        {
            _synchronizingGridSelection = false;
        }

        if (_restoreListFocusAfterRefresh)
        {
            _restoreListFocusAfterRefresh = false;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (IsLoaded)
                {
                    FocusSelectedInboxItem();
                }
            });
        }
    }

    private void OnInboxSelectionPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName is null
            || string.Equals(
                args.PropertyName,
                nameof(InboxSelectionViewModel.SelectedIds),
                StringComparison.Ordinal))
        {
            ProjectCurrentInboxSelection();
        }
    }

    private void OnInboxInspectorPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        _ = sender;
        if (args.PropertyName is null
            || string.Equals(
                args.PropertyName,
                nameof(InboxInspectorViewModel.InboxItemId),
                StringComparison.Ordinal))
        {
            ProjectCurrentInboxSelection();
        }
    }

    private void ProjectCurrentInboxSelection()
    {
        if (_synchronizingGridSelection
            || !IsInboxSelectionProjectionCurrent())
        {
            return;
        }

        _synchronizingGridSelection = true;
        try
        {
            if (!HasMatchingGridSelection())
            {
                RestoreGridSelectionFromViewModel();
            }

            ProjectCurrentInboxPickerIfOwned();
        }
        finally
        {
            _synchronizingGridSelection = false;
        }
    }

    private bool HasMatchingGridSelection()
    {
        IReadOnlyList<Guid> selectedIds = ViewModel.Selection.SelectedIds;
        if (InboxGrid.SelectedItems.Count != selectedIds.Count)
            return false;

        HashSet<Guid> selectedIdSet = selectedIds.ToHashSet();
        if (selectedIdSet.Count != selectedIds.Count)
            return false;

        var selectedItems = new HashSet<InboxCardViewModel>(
            ReferenceEqualityComparer.Instance);
        foreach (object selected in InboxGrid.SelectedItems)
        {
            if (selected is not InboxCardViewModel item
                || !selectedItems.Add(item))
            {
                return false;
            }
        }

        int matchingItems = 0;
        foreach (InboxCardViewModel item in ViewModel.Items)
        {
            if (selectedIdSet.Contains(item.Id)
                && selectedItems.Contains(item))
            {
                matchingItems++;
            }
        }

        return matchingItems == selectedIds.Count;
    }

    private void RestoreGridSelectionFromViewModel()
    {
        HashSet<Guid> selectedIds = ViewModel.Selection.SelectedIds.ToHashSet();
        InboxGrid.SelectedItems.Clear();
        foreach (InboxCardViewModel item in ViewModel.Items)
        {
            if (selectedIds.Contains(item.Id))
            {
                InboxGrid.SelectedItems.Add(item);
            }
        }
    }

    private void ProjectCurrentInboxPickerIfOwned()
    {
        if (!IsInboxSelectionProjectionCurrent())
            return;

        InboxCardViewModel? single = ViewModel.Selection.SingleSelectedItem;
        MetadataOwner? metadataOwner = ViewModel.Inspector.Metadata.Owner;
        if (single is null
            || ViewModel.SelectedItem?.Id != single.Id
            || ViewModel.Inspector.InboxItemId != single.Id
            || metadataOwner is null
            || metadataOwner.Kind != MetadataOwnerKind.InboxItem
            || metadataOwner.Id != single.Id)
        {
            return;
        }

        SynchronizePickers();
    }

    private bool IsInboxSelectionProjectionCurrent() =>
        IsLoaded
        && _completedPageLoadCancellation is
            {
                IsCancellationRequested: false
            }
        && ReferenceEquals(
            _completedPageLoadCancellation,
            _pageOperationCancellation)
        && _startupCoordinator.Current.State == StartupState.Ready;

    private void OnSelectAllAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        if (ViewModel.IsInboxListCurrent)
            InboxGrid.SelectAll();
        args.Handled = true;
    }

    private void OnInboxReviewChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(InboxViewModel.MissingReviewText)
            || ViewModel.MissingReviewVisibility != Visibility.Visible)
        {
            return;
        }

        var page = _pageOperationCancellation;
        Guid? selectedId = ViewModel.SelectedItem?.Id;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsInboxSelectionProjectionCurrent()
                && ReferenceEquals(page, _pageOperationCancellation)
                && selectedId == ViewModel.SelectedItem?.Id
                && ViewModel.CancelClearMissingCommand.CanExecute(null))
            {
                InboxCancelClearMissingButton.UpdateLayout();
                InboxCancelClearMissingButton.Focus(FocusState.Programmatic);
                InboxCancelClearMissingButton.StartBringIntoView();
            }
        });
    }

    private void OnClearSelectionAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        if (ViewModel.CancelClearMissingCommand.CanExecute(null))
        {
            ViewModel.CancelClearMissingCommand.Execute(null);
            InboxInspectorHeading.Focus(FocusState.Programmatic);
        }
        else if (WorkspaceHost.IsDrawerOpen)
        {
            WorkspaceHost.CloseDrawer();
        }
        else
        {
            InboxGrid.SelectedItems.Clear();
        }

        args.Handled = true;
    }

    private void OnInboxContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        _ = sender;
        if (args.Item is InboxCardViewModel card && args.ItemContainer is not null)
        {
            AutomationProperties.SetName(args.ItemContainer, card.AccessibleName);
        }
    }

    private void OnInspectorOpenClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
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
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded && WorkspaceHost.IsDrawerOpen)
            {
                WorkspaceHost.UpdateLayout();
                InboxInspectorHeading.Focus(FocusState.Programmatic);
            }
        });
    }

    private void OnInspectorDrawerClosed(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel.CancelClearMissingCommand.CanExecute(null))
            ViewModel.CancelClearMissingCommand.Execute(null);
        if (IsLoaded)
        {
            FocusSelectedInboxItem();
        }
    }

    private void OnWorkspaceLayoutModeChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        UpdateInspectorButtonVisibility();
    }

    private void UpdateInspectorButtonVisibility()
    {
        Visibility visibility = WorkspaceHost.LayoutMode == WorkspaceLayoutMode.Compact
            ? Visibility.Visible
            : Visibility.Collapsed;
        InboxInspectorOpenButton.Visibility = visibility;
        InboxInspectorCloseButton.Visibility = visibility;
    }

    private void OnCancelSelectionClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        InboxGrid.SelectedItems.Clear();
    }

    private void OnFocusRequested(object? sender, InboxFocusRequest request)
    {
        _ = sender;
        DispatcherQueue.TryEnqueue(() => ApplyFocusRequest(request));
    }

    private void ApplyFocusRequest(InboxFocusRequest request)
    {
        switch (request.Target)
        {
            case InboxFocusTarget.List:
                InboxGrid.Focus(FocusState.Programmatic);
                break;
            case InboxFocusTarget.Item when request.InboxItemId.HasValue:
                InboxCardViewModel? item = ViewModel.Items.FirstOrDefault(
                    card => card.Id == request.InboxItemId.Value);
                if (item is null)
                {
                    InboxTitle.Focus(FocusState.Programmatic);
                    break;
                }

                FocusInboxItem(item);

                break;
            default:
                InboxTitle.Focus(FocusState.Programmatic);
                break;
        }
    }

    private void FocusSelectedInboxItem()
    {
        InboxCardViewModel? item = ViewModel.Selection.SingleSelectedItem;
        if (item is null && ViewModel.Selection.HasSelection)
        {
            Guid firstId = ViewModel.Selection.SelectedIds[0];
            item = ViewModel.Items.FirstOrDefault(card => card.Id == firstId);
        }

        if (item is null)
        {
            InboxGrid.Focus(FocusState.Programmatic);
            return;
        }

        FocusInboxItem(item);
    }

    private void FocusInboxItem(InboxCardViewModel item)
    {
        InboxGrid.ScrollIntoView(item);
        InboxGrid.UpdateLayout();
        if (InboxGrid.ContainerFromItem(item) is ListViewItem container)
        {
            container.Focus(FocusState.Programmatic);
        }
        else
        {
            // A virtualized row may be realized only after the next layout pass.
            InboxGrid.Focus(FocusState.Programmatic);
        }
    }

    private bool IsFocusWithinInboxList()
    {
        if (XamlRoot is null)
        {
            return false;
        }

        DependencyObject? focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (focused is not null)
        {
            if (ReferenceEquals(focused, InboxGrid))
            {
                return true;
            }

            focused = VisualTreeHelper.GetParent(focused);
        }

        return false;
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
}

internal enum InboxStartupGateOutcome
{
    Ready,
    SetupRequired,
    Failed
}

internal sealed class InboxStartupGate : IDisposable
{
    private readonly IStartupCoordinator _startupCoordinator;
    private readonly CancellationToken _cancellationToken;
    private readonly CancellationTokenRegistration _cancellationRegistration;
    private readonly EventHandler<StartupStatus> _statusChangedHandler;
    private readonly TaskCompletionSource<InboxStartupGateOutcome> _completion = new(
        TaskCreationOptions.RunContinuationsAsynchronously);
    private int _handled;
    private int _disposed;

    internal InboxStartupGate(
        IStartupCoordinator startupCoordinator,
        CancellationToken cancellationToken)
    {
        _startupCoordinator = startupCoordinator
            ?? throw new ArgumentNullException(nameof(startupCoordinator));
        _cancellationToken = cancellationToken;
        _statusChangedHandler = OnStatusChanged;

        // Subscribe before reading Current so a Ready transition cannot fall
        // between the snapshot and the event subscription.
        _startupCoordinator.StatusChanged += _statusChangedHandler;
        _cancellationRegistration = cancellationToken.Register(
            static state => ((InboxStartupGate)state!).Cancel(),
            this);
        Observe(_startupCoordinator.Current);
    }

    internal Task<InboxStartupGateOutcome> Completion => _completion.Task;

    internal void Cancel()
    {
        if (Interlocked.CompareExchange(ref _handled, 1, 0) != 0)
        {
            return;
        }

        Unsubscribe();
        _completion.TrySetCanceled(_cancellationToken);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Cancel();
        _cancellationRegistration.Dispose();
    }

    private void OnStatusChanged(object? sender, StartupStatus status)
    {
        _ = sender;
        Observe(status);
    }

    private void Observe(StartupStatus status)
    {
        switch (status.State)
        {
            case StartupState.Ready:
                Complete(InboxStartupGateOutcome.Ready);
                break;
            case StartupState.SetupRequired:
                Complete(InboxStartupGateOutcome.SetupRequired);
                break;
            case StartupState.Failed:
                Complete(InboxStartupGateOutcome.Failed);
                break;
            case StartupState.Initializing:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status));
        }
    }

    private void Complete(InboxStartupGateOutcome outcome)
    {
        if (Interlocked.CompareExchange(ref _handled, 1, 0) != 0)
        {
            return;
        }

        Unsubscribe();
        _completion.TrySetResult(outcome);
    }

    private void Unsubscribe() =>
        _startupCoordinator.StatusChanged -= _statusChangedHandler;
}

/// <summary>
/// Owns one loaded-page lifetime. The gate is subscribed before the first
/// await, and every resumed step verifies that this lifetime is still current.
/// </summary>
internal sealed class InboxPageStartupSequence : IDisposable
{
    private readonly IStartupCoordinator _startupCoordinator;
    private int _started;
    private volatile bool _disposed;
    private readonly InboxStartupGate _startupGate;
    private readonly CancellationToken _cancellationToken;
    private readonly Func<bool> _isCurrent;
    private readonly Func<CancellationToken, Task> _stopAsync;
    private readonly Func<CancellationToken, Task> _loadAsync;
    private readonly Action _startAutomaticRefresh;

    internal InboxPageStartupSequence(
        IStartupCoordinator startupCoordinator,
        CancellationToken cancellationToken,
        Func<bool> isCurrent,
        Func<CancellationToken, Task> stopAsync,
        Func<CancellationToken, Task> loadAsync,
        Action startAutomaticRefresh)
    {
        _startupCoordinator = startupCoordinator
            ?? throw new ArgumentNullException(nameof(startupCoordinator));
        _cancellationToken = cancellationToken;
        _isCurrent = isCurrent
            ?? throw new ArgumentNullException(nameof(isCurrent));
        _stopAsync = stopAsync
            ?? throw new ArgumentNullException(nameof(stopAsync));
        _loadAsync = loadAsync
            ?? throw new ArgumentNullException(nameof(loadAsync));
        _startAutomaticRefresh = startAutomaticRefresh
            ?? throw new ArgumentNullException(nameof(startAutomaticRefresh));
        _startupGate = new InboxStartupGate(
            startupCoordinator,
            cancellationToken);
    }

    internal async Task<bool> RunAsync()
    {
        if (IsInactive() || Interlocked.Exchange(ref _started, 1) != 0)
            return false;

        try
        {
            // Keep the caller's UI context. Ready can be revoked during either await.
            await _stopAsync(_cancellationToken);
            if (IsInactive())
                return false;

            InboxStartupGateOutcome outcome = await _startupGate.Completion;
            if (outcome != InboxStartupGateOutcome.Ready || !IsReady())
                return false;

            await _loadAsync(_cancellationToken);
            if (!IsReady())
                return false;

            _startAutomaticRefresh();
            return IsReady();
        }
        catch (Exception error)
        {
            if (!IsInactive())
                Log.Warning("InboxPageStartupFailed {ErrorType}", error.GetType().Name);
            return false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _startupGate.Dispose();
    }

    private bool IsReady() =>
        !IsInactive() && _startupCoordinator.Current.State == StartupState.Ready;

    private bool IsInactive() =>
        _disposed || _cancellationToken.IsCancellationRequested || !_isCurrent();
}
