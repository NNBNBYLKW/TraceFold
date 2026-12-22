using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System.ComponentModel;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Search;

namespace TraceFold.Media.Desktop.Controls;

internal sealed class AudioQueueEntryLibraryNavigationRequestedEventArgs(
    AudioPlayerViewModel viewModel,
    AudioLibraryNavigationRequest request) : EventArgs
{
    public AudioPlayerViewModel ViewModel { get; } = viewModel;
    public AudioLibraryNavigationRequest Request { get; } =
        request;
}

internal enum QueueRowFocusDecision
{
    Complete,
    Retry,
    Failed,
    Abandon
}

public sealed partial class MiniPlayerControl : UserControl
{
    private const int QueueRowFocusAttemptLimit = 4;
    private long? _visibilityChangedToken;
    private long _queueRowFocusRequestVersion;
    private long _queueItemClickSuppressionVersion;
    private Guid? _suppressedQueueItemClickEntryId;
    private long _queueLocateSwitchSuppressionVersion;
    private AudioQueueLocateResult? _suppressedQueueLocateItemClickResult;
    private long _volumeChangeVersion;
    private double _pendingVolumePercent;
    private int _volumeChangePumpRunning;
    private bool _synchronizingVolumeSlider;
    private bool _volumeControlActive;
    private bool _volumeViewModelSubscribed;
    private AudioPlayerViewModel? _volumeViewModel;

    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(
            nameof(ViewModel),
            typeof(AudioPlayerViewModel),
            typeof(MiniPlayerControl),
            new PropertyMetadata(null, OnViewModelChanged));

    public MiniPlayerControl()
    {
        InitializeComponent();
        AddPositionSliderPointerTracking();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public AudioPlayerViewModel? ViewModel
    {
        get => (AudioPlayerViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    internal event EventHandler<
        AudioQueueEntryLibraryNavigationRequestedEventArgs>?
        QueueEntryLibraryNavigationRequested;

    internal static bool ShouldCloseQueueFlyout(Visibility visibility) =>
        visibility == Visibility.Collapsed;

    internal static bool CanPublishQueueLocation(
        bool sameViewModel,
        bool controlLoaded,
        bool flyoutOpen,
        bool sameItemsSource,
        bool sameCurrentEntry,
        bool canLocate,
        bool sameDisplayedRow,
        bool hasContainer,
        bool focusSucceeded) =>
        sameViewModel
        && controlLoaded
        && flyoutOpen
        && sameItemsSource
        && sameCurrentEntry
        && canLocate
        && sameDisplayedRow
        && hasContainer
        && focusSucceeded;

    internal static QueueRowFocusDecision DecideQueueRowFocus(
        bool interactionCurrent,
        bool hasContainer,
        bool focusSucceeded,
        int remainingAttempts)
    {
        if (!interactionCurrent)
            return QueueRowFocusDecision.Abandon;
        if (hasContainer && focusSucceeded)
            return QueueRowFocusDecision.Complete;
        return remainingAttempts > 0
            ? QueueRowFocusDecision.Retry
            : QueueRowFocusDecision.Failed;
    }

    internal static bool ShouldQueueVolumeSliderChange(
        bool programmaticSynchronization,
        double oldValue,
        double newValue,
        double publishedVolumePercent)
    {
        _ = publishedVolumePercent;
        return !programmaticSynchronization
            && Math.Abs(newValue - oldValue) >= 0.5;
    }

    internal static bool ShouldApplyPublishedVolumeToSlider(
        bool userChangePumpRunning,
        double publishedVolumePercent,
        double pendingVolumePercent) =>
        !userChangePumpRunning
        || Math.Abs(
            publishedVolumePercent - pendingVolumePercent) < 0.5;

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_visibilityChangedToken is null)
        {
            _visibilityChangedToken = RegisterPropertyChangedCallback(
                VisibilityProperty,
                OnVisibilityChanged);
        }
        _volumeControlActive = true;
        AttachVolumeViewModel(ViewModel);
        if (ViewModel is AudioPlayerViewModel viewModel)
            SynchronizeVolumeSlider(viewModel.VolumePercent);
        CloseQueueFlyoutIfHidden();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        _volumeControlActive = false;
        Interlocked.Increment(ref _volumeChangeVersion);
        DetachVolumeViewModel();
        if (ViewModel is AudioPlayerViewModel viewModel)
            viewModel.EndPositionScrub();
        Interlocked.Increment(ref _queueRowFocusRequestVersion);
        if (_visibilityChangedToken is long token)
        {
            UnregisterPropertyChangedCallback(VisibilityProperty, token);
            _visibilityChangedToken = null;
        }
        if (QueueFlyout.IsOpen)
        {
            QueueFlyout.Hide();
        }
        if (PlaybackRateFlyout.IsOpen)
        {
            PlaybackRateFlyout.Hide();
        }
    }

    private void OnVisibilityChanged(
        DependencyObject sender,
        DependencyProperty property)
    {
        _ = sender;
        _ = property;
        CloseQueueFlyoutIfHidden();
    }

    private void CloseQueueFlyoutIfHidden()
    {
        if (ShouldCloseQueueFlyout(Visibility) && QueueFlyout.IsOpen)
        {
            QueueFlyout.Hide();
        }
        if (ShouldCloseQueueFlyout(Visibility)
            && PlaybackRateFlyout.IsOpen)
        {
            PlaybackRateFlyout.Hide();
        }
    }

    private async void OnPreviousClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
            await viewModel.PreviousAsync(CancellationToken.None);
    }

    private async void OnPlayPauseClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
            await viewModel.TogglePlayPauseAsync(CancellationToken.None);
    }

    private async void OnNextClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
            await viewModel.NextAsync(CancellationToken.None);
    }

    private async void OnRepeatClick(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
            await viewModel.CycleRepeatAsync(CancellationToken.None);
    }

    private async void OnShuffleClick(object sender, RoutedEventArgs args)
    {
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
        {
            await viewModel.ToggleShuffleAsync(CancellationToken.None);
            if (sender is ToggleButton button)
                button.IsChecked = viewModel.Shuffle;
        }
    }

    private void OnVolumeSliderValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs args)
    {
        if (!_volumeControlActive
            || sender is not Slider slider
            || ViewModel is not AudioPlayerViewModel viewModel
            || !ReferenceEquals(_volumeViewModel, viewModel)
            || !ShouldQueueVolumeSliderChange(
                _synchronizingVolumeSlider,
                args.OldValue,
                args.NewValue,
                viewModel.VolumePercent))
        {
            return;
        }
        _pendingVolumePercent = slider.Value;
        long version = Interlocked.Increment(
            ref _volumeChangeVersion);
        if (Interlocked.CompareExchange(
                ref _volumeChangePumpRunning,
                1,
                0) == 0)
        {
            _ = RunVolumeChangePumpAsync(viewModel, version);
        }
    }

    private async Task RunVolumeChangePumpAsync(
        AudioPlayerViewModel viewModel,
        long observedVersion)
    {
        try
        {
            while (true)
            {
                if (!_volumeControlActive
                    || !ReferenceEquals(ViewModel, viewModel))
                {
                    break;
                }
                observedVersion = Volatile.Read(
                    ref _volumeChangeVersion);
                double value = _pendingVolumePercent;
                bool succeeded = await viewModel.SetVolumePercentAsync(
                    value,
                    CancellationToken.None);
                long currentVersion = Volatile.Read(
                    ref _volumeChangeVersion);
                if (!_volumeControlActive
                    || !ReferenceEquals(ViewModel, viewModel))
                {
                    break;
                }
                if (observedVersion != currentVersion)
                    continue;
                if (!succeeded
                    || Math.Abs(
                        VolumeSlider.Value
                        - viewModel.VolumePercent) >= 0.5)
                {
                    SynchronizeVolumeSlider(viewModel.VolumePercent);
                }
                break;
            }
        }
        finally
        {
            Interlocked.Exchange(
                ref _volumeChangePumpRunning,
                0);
            if (observedVersion != Volatile.Read(
                    ref _volumeChangeVersion)
                && _volumeControlActive
                && ReferenceEquals(ViewModel, viewModel)
                && Interlocked.CompareExchange(
                    ref _volumeChangePumpRunning,
                    1,
                    0) == 0)
            {
                _ = RunVolumeChangePumpAsync(
                    viewModel,
                    Volatile.Read(ref _volumeChangeVersion));
            }
        }
    }

    private static void OnViewModelChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        if (sender is MiniPlayerControl control)
            control.AttachVolumeViewModel(
                args.NewValue as AudioPlayerViewModel);
    }

    private void AttachVolumeViewModel(
        AudioPlayerViewModel? viewModel)
    {
        if (ReferenceEquals(_volumeViewModel, viewModel)
            && (!_volumeControlActive
                || _volumeViewModelSubscribed
                || viewModel is null))
        {
            return;
        }
        DetachVolumeViewModel();
        _volumeViewModel = viewModel;
        if (_volumeControlActive && viewModel is not null)
        {
            viewModel.PropertyChanged +=
                OnVolumeViewModelPropertyChanged;
            _volumeViewModelSubscribed = true;
        }
        if (viewModel is not null)
            SynchronizeVolumeSlider(viewModel.VolumePercent);
    }

    private void DetachVolumeViewModel()
    {
        if (_volumeViewModel is not null
            && _volumeViewModelSubscribed)
        {
            _volumeViewModel.PropertyChanged -=
                OnVolumeViewModelPropertyChanged;
        }
        _volumeViewModelSubscribed = false;
        _volumeViewModel = null;
    }

    private void OnVolumeViewModelPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        if (args.PropertyName
                != nameof(AudioPlayerViewModel.VolumePercent)
            || sender is not AudioPlayerViewModel viewModel
            || !ReferenceEquals(_volumeViewModel, viewModel))
        {
            return;
        }

        void Apply()
        {
            if (_volumeControlActive
                && ReferenceEquals(_volumeViewModel, viewModel)
                && ShouldApplyPublishedVolumeToSlider(
                    Volatile.Read(ref _volumeChangePumpRunning) != 0,
                    viewModel.VolumePercent,
                    _pendingVolumePercent))
            {
                SynchronizeVolumeSlider(viewModel.VolumePercent);
            }
        }

        if (DispatcherQueue.HasThreadAccess)
            Apply();
        else
            _ = DispatcherQueue.TryEnqueue(Apply);
    }

    private void SynchronizeVolumeSlider(double value)
    {
        _synchronizingVolumeSlider = true;
        try
        {
            VolumeSlider.Value = value;
        }
        finally
        {
            _synchronizingVolumeSlider = false;
        }
    }

    private async void OnMuteClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel
            && viewModel.CanAdjustVolume
            && sender is ToggleButton toggle)
        {
            bool succeeded = await viewModel.SetMutedAsync(
                toggle.IsChecked == true,
                CancellationToken.None);
            if (!succeeded)
                toggle.IsChecked = viewModel.IsMuted;
        }
    }

    private async void OnPlaybackRateOptionClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (ViewModel is not AudioPlayerViewModel viewModel
            || !viewModel.CanAdjustPlaybackRate
            || sender is not Button
            {
                Tag: string rateText
            }
            || !double.TryParse(
                rateText,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out double rate))
        {
            return;
        }

        await viewModel.SetPlaybackRateAsync(
            rate,
            CancellationToken.None);
        if (ReferenceEquals(ViewModel, viewModel)
            && PlaybackRateFlyout.IsOpen)
        {
            PlaybackRateFlyout.Hide();
        }
    }

    private async void OnQueueItemClick(
        object sender,
        ItemClickEventArgs args)
    {
        _ = sender;
        if (ViewModel is not AudioPlayerViewModel viewModel
            || args.ClickedItem is not AudioQueueRow row)
            return;
        if (_suppressedQueueItemClickEntryId == row.EntryId)
        {
            _suppressedQueueItemClickEntryId = null;
            return;
        }
        await viewModel.SelectQueueEntryAsync(row, CancellationToken.None);
    }

    private void OnQueueEntryActionTapped(
        object sender,
        TappedRoutedEventArgs args)
    {
        _ = sender;
        args.Handled = true;
    }

    private void OnShowQueueEntryInLibraryClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (ViewModel is not AudioPlayerViewModel expectedViewModel
            || sender is not FrameworkElement
            {
                DataContext: AudioQueueRow row
            })
        {
            return;
        }

        _suppressedQueueItemClickEntryId = row.EntryId;
        long suppressionVersion = Interlocked.Increment(
            ref _queueItemClickSuppressionVersion);
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (suppressionVersion == Volatile.Read(
                    ref _queueItemClickSuppressionVersion))
            {
                _suppressedQueueItemClickEntryId = null;
            }
        });
        QueueFlyout.Hide();
        if (!expectedViewModel.TryBeginQueueEntryLibraryNavigation(
                row,
                out AudioLibraryNavigationRequest? request)
            || request is null)
        {
            expectedViewModel
                .ReportQueueEntryLibraryNavigationUnavailable();
            return;
        }
        EventHandler<AudioQueueEntryLibraryNavigationRequestedEventArgs>?
            handler = QueueEntryLibraryNavigationRequested;
        if (handler is null)
        {
            expectedViewModel.ReportAudioLibraryNavigation(
                request,
                new SearchNavigationResult(
                    SearchNavigationOutcome.Failed,
                    "desktop.audio.library_navigation_unavailable"));
            return;
        }
        handler(
            this,
            new AudioQueueEntryLibraryNavigationRequestedEventArgs(
                expectedViewModel,
                request));
    }

    private void OnQueueLocateQueryKeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        if (args.Key != Windows.System.VirtualKey.Enter
            || ViewModel is not AudioPlayerViewModel viewModel
            || !viewModel.CanSearchQueueLocate)
        {
            return;
        }
        args.Handled = true;
        viewModel.SearchQueueLocateCommand.Execute(null);
    }

    private void OnShowMoreQueueLocateClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is not AudioPlayerViewModel viewModel
            || !viewModel.CanShowMoreQueueLocate)
        {
            return;
        }

        int previousCount = viewModel.QueueLocateResults.Count;
        string query = viewModel.QueueLocateQuery.Trim();
        viewModel.ShowMoreQueueLocateCommand.Execute(null);
        if (viewModel.QueueLocateResults.Count <= previousCount)
        {
            return;
        }
        AudioQueueLocateResult firstNew =
            viewModel.QueueLocateResults[previousCount];
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(ViewModel, viewModel)
                || !ReferenceEquals(
                    QueueLocateResultsList.ItemsSource,
                    viewModel.QueueLocateResults)
                || !StringComparer.Ordinal.Equals(
                    viewModel.QueueLocateQuery.Trim(),
                    query)
                || viewModel.QueueLocateResults.Count <= previousCount
                || !ReferenceEquals(
                    viewModel.QueueLocateResults[previousCount],
                    firstNew))
            {
                return;
            }
            QueueLocateResultsList.ScrollIntoView(
                firstNew,
                ScrollIntoViewAlignment.Leading);
        });
    }

    private void OnQueueLocateResultClick(
        object sender,
        ItemClickEventArgs args)
    {
        _ = sender;
        if (ViewModel is not AudioPlayerViewModel expectedViewModel
            || args.ClickedItem is not AudioQueueLocateResult result)
        {
            return;
        }
        if (ReferenceEquals(
                _suppressedQueueLocateItemClickResult,
                result))
        {
            _suppressedQueueLocateItemClickResult = null;
            return;
        }
        if (!expectedViewModel.TryResolveQueueLocateTarget(
                result,
                out AudioQueueRow expectedRow)
            || !ReferenceEquals(
                QueueLocateResultsList.ItemsSource,
                expectedViewModel.QueueLocateResults))
        {
            return;
        }

        long focusVersion = Interlocked.Increment(
            ref _queueRowFocusRequestVersion);
        bool IsInteractionCurrent() =>
            focusVersion == Volatile.Read(
                ref _queueRowFocusRequestVersion)
            && ReferenceEquals(ViewModel, expectedViewModel)
            && IsLoaded
            && QueueFlyout.IsOpen
            && ReferenceEquals(
                QueueList.ItemsSource,
                expectedViewModel.QueueRows)
            && ReferenceEquals(
                QueueLocateResultsList.ItemsSource,
                expectedViewModel.QueueLocateResults)
            && expectedViewModel.TryResolveQueueLocateTarget(
                result,
                out AudioQueueRow current)
            && ReferenceEquals(current, expectedRow);
        AudioQueueRow? CurrentRow() =>
            expectedViewModel.TryResolveQueueLocateTarget(
                result,
                out AudioQueueRow current)
                ? current
                : null;

        if (!expectedViewModel.ReportQueueLocateResultFocusing(result))
        {
            return;
        }
        FocusQueueRowWithRetries(
            expectedRow,
            IsInteractionCurrent,
            CurrentRow,
            QueueRowFocusAttemptLimit,
            () => expectedViewModel.ReportQueueLocateResultLocated(result),
            () => expectedViewModel
                .ReportQueueLocateResultFocusFailed(result));
    }

    private void FocusQueueRowWithRetries(
        AudioQueueRow expectedRow,
        Func<bool> isInteractionCurrent,
        Func<AudioQueueRow?> currentRow,
        int remainingAttempts,
        Action onFocused,
        Action onFailed)
    {
        if (!isInteractionCurrent())
        {
            return;
        }

        QueueList.ScrollIntoView(
            expectedRow,
            ScrollIntoViewAlignment.Leading);
        QueueList.UpdateLayout();
        if (!isInteractionCurrent())
        {
            return;
        }

        AudioQueueRow? displayed = currentRow();
        if (displayed is null
            || !ReferenceEquals(displayed, expectedRow))
        {
            return;
        }

        Control? container =
            QueueList.ContainerFromItem(displayed) as Control;
        bool focused =
            container?.Focus(FocusState.Programmatic) == true;
        QueueRowFocusDecision decision = DecideQueueRowFocus(
            isInteractionCurrent(),
            container is not null,
            focused,
            remainingAttempts);
        if (decision == QueueRowFocusDecision.Complete)
        {
            AudioQueueRow? afterFocus = currentRow();
            if (isInteractionCurrent()
                && ReferenceEquals(afterFocus, expectedRow))
            {
                onFocused();
            }
            return;
        }
        if (decision == QueueRowFocusDecision.Failed)
        {
            if (isInteractionCurrent())
            {
                onFailed();
            }
            return;
        }
        if (decision == QueueRowFocusDecision.Retry
            && !DispatcherQueue.TryEnqueue(
                () => FocusQueueRowWithRetries(
                    expectedRow,
                    isInteractionCurrent,
                    currentRow,
                    remainingAttempts - 1,
                    onFocused,
                    onFailed))
            && isInteractionCurrent())
        {
            onFailed();
        }
    }

    private void OnLocateCurrentQueueItemClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is not AudioPlayerViewModel
            {
                CanLocateCurrentQueueItem: true
            } expectedViewModel
            || expectedViewModel.CurrentEntryId is not Guid entryId)
        {
            return;
        }
        AudioQueueRow? expectedRow = expectedViewModel.QueueRows.FirstOrDefault(
            item => item.EntryId == entryId && item.IsCurrent);
        if (expectedRow is null)
        {
            return;
        }

        long focusVersion = Interlocked.Increment(
            ref _queueRowFocusRequestVersion);
        QueueList.ScrollIntoView(
            expectedRow,
            ScrollIntoViewAlignment.Leading);
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (focusVersion != Volatile.Read(
                    ref _queueRowFocusRequestVersion)
                || !ReferenceEquals(ViewModel, expectedViewModel)
                || !IsLoaded
                || !QueueFlyout.IsOpen
                || !ReferenceEquals(
                    QueueList.ItemsSource,
                    expectedViewModel.QueueRows)
                || expectedViewModel.CurrentEntryId != entryId
                || !expectedViewModel.CanLocateCurrentQueueItem)
            {
                return;
            }
            AudioQueueRow? current = expectedViewModel.QueueRows.FirstOrDefault(
                item => item.EntryId == entryId && item.IsCurrent);
            if (current is null
                || !ReferenceEquals(current, expectedRow)
                || QueueList.ContainerFromItem(current) is not Control)
            {
                return;
            }
            QueueList.ScrollIntoView(
                current,
                ScrollIntoViewAlignment.Leading);
            QueueList.UpdateLayout();
            if (QueueList.ContainerFromItem(current) is not Control container)
            {
                return;
            }
            bool focused = container.Focus(FocusState.Programmatic);
            AudioQueueRow? displayed = expectedViewModel.QueueRows.FirstOrDefault(
                item => item.EntryId == entryId && item.IsCurrent);
            if (!CanPublishQueueLocation(
                    ReferenceEquals(ViewModel, expectedViewModel),
                    IsLoaded,
                    QueueFlyout.IsOpen,
                    ReferenceEquals(
                        QueueList.ItemsSource,
                        expectedViewModel.QueueRows),
                    expectedViewModel.CurrentEntryId == entryId,
                    expectedViewModel.CanLocateCurrentQueueItem,
                    ReferenceEquals(displayed, expectedRow),
                    hasContainer: true,
                    focusSucceeded: focused))
            {
                return;
            }
            expectedViewModel.ReportCurrentQueueItemLocated();
        });
    }

    private async void OnQueueLocateResultSwitchToTrackClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = args;
        if (ViewModel is not AudioPlayerViewModel expectedViewModel
            || sender is not FrameworkElement
            {
                DataContext: AudioQueueLocateResult result
            }
            || !ReferenceEquals(
                QueueLocateResultsList.ItemsSource,
                expectedViewModel.QueueLocateResults))
        {
            return;
        }

        _suppressedQueueLocateItemClickResult = result;
        long suppressionVersion = Interlocked.Increment(
            ref _queueLocateSwitchSuppressionVersion);
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (suppressionVersion == Volatile.Read(
                    ref _queueLocateSwitchSuppressionVersion))
            {
                _suppressedQueueLocateItemClickResult = null;
            }
        });
        _ = await expectedViewModel.SwitchToQueueLocateResultAsync(
            result,
            CancellationToken.None);
    }

    private void OnShowCurrentTrackInLibraryClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is not AudioPlayerViewModel expectedViewModel
            || !expectedViewModel.TryBeginCurrentTrackLibraryNavigation(
                out AudioLibraryNavigationRequest? request)
            || request is null)
        {
            return;
        }

        EventHandler<AudioQueueEntryLibraryNavigationRequestedEventArgs>?
            handler = QueueEntryLibraryNavigationRequested;
        if (handler is null)
        {
            expectedViewModel.ReportCurrentTrackLibraryNavigation(
                request,
                new SearchNavigationResult(
                    SearchNavigationOutcome.Failed,
                    "desktop.audio.library_navigation_unavailable"));
            return;
        }
        handler(
            this,
            new AudioQueueEntryLibraryNavigationRequestedEventArgs(
                expectedViewModel,
                request));
    }

    private async void OnMoveQueueItemUp(object sender, RoutedEventArgs args)
    {
        if (ViewModel is AudioPlayerViewModel viewModel
            && sender is FrameworkElement { DataContext: AudioQueueRow row })
            await viewModel.MoveQueueEntryAsync(
                row, -1, CancellationToken.None);
    }

    private async void OnMoveQueueItemDown(object sender, RoutedEventArgs args)
    {
        if (ViewModel is AudioPlayerViewModel viewModel
            && sender is FrameworkElement { DataContext: AudioQueueRow row })
            await viewModel.MoveQueueEntryAsync(
                row, 1, CancellationToken.None);
    }

    private async void OnMoveQueueItemToStart(
        object sender,
        RoutedEventArgs args)
    {
        if (ViewModel is AudioPlayerViewModel viewModel
            && sender is FrameworkElement
            {
                DataContext: AudioQueueRow row
            })
        {
            await viewModel.MoveQueueEntryToBoundaryAsync(
                row,
                AudioQueueBoundary.Start,
                CancellationToken.None);
        }
    }

    private async void OnMoveQueueItemToEnd(
        object sender,
        RoutedEventArgs args)
    {
        if (ViewModel is AudioPlayerViewModel viewModel
            && sender is FrameworkElement
            {
                DataContext: AudioQueueRow row
            })
        {
            await viewModel.MoveQueueEntryToBoundaryAsync(
                row,
                AudioQueueBoundary.End,
                CancellationToken.None);
        }
    }

    private async void OnRemoveQueueItem(object sender, RoutedEventArgs args)
    {
        if (ViewModel is AudioPlayerViewModel viewModel
            && sender is FrameworkElement { DataContext: AudioQueueRow row })
            await viewModel.RemoveQueueEntryAsync(row, CancellationToken.None);
    }

    private void OnDurationModeClick(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        ViewModel?.ToggleDurationDisplayMode();
    }

    private async void OnSeekBackward10Click(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
        {
            await viewModel.SeekBackward10Async(
                CancellationToken.None);
        }
    }

    private async void OnSeekForward10Click(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
        {
            await viewModel.SeekForward10Async(
                CancellationToken.None);
        }
    }

    private async void OnPositionSliderPointerReleased(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel { CanSeek: true } viewModel)
            await viewModel.SeekAsync(
                PositionSlider.Value, CancellationToken.None);
    }

    private void OnPositionSliderPointerPressed(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel { CanSeek: true } viewModel)
            viewModel.BeginPositionScrub();
    }

    private void OnPositionSliderPointerCaptureLost(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
            viewModel.EndPositionScrub();
    }

    private void OnPositionSliderTrackedPointerReleased(
        object sender,
        PointerRoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
            viewModel.EndPositionScrub();
    }

    private void OnPositionSliderPointerCanceled(
        object sender,
        PointerRoutedEventArgs args)
    {
        OnPositionSliderPointerCaptureLost(sender, args);
    }

    private void AddPositionSliderPointerTracking()
    {
        PositionSlider.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(OnPositionSliderPointerPressed),
            handledEventsToo: true);
        PositionSlider.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(OnPositionSliderTrackedPointerReleased),
            handledEventsToo: true);
        PositionSlider.AddHandler(
            UIElement.PointerCanceledEvent,
            new PointerEventHandler(OnPositionSliderPointerCanceled),
            handledEventsToo: true);
        PositionSlider.AddHandler(
            UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(OnPositionSliderPointerCaptureLost),
            handledEventsToo: true);
    }

    private void OnPositionSliderLostFocus(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel is AudioPlayerViewModel viewModel)
            viewModel.EndPositionScrub();
    }

    private async void OnPositionSliderKeyUp(
        object sender,
        KeyRoutedEventArgs args)
    {
        _ = sender;
        if (args.Key is Windows.System.VirtualKey.Left
            or Windows.System.VirtualKey.Right
            or Windows.System.VirtualKey.Home
            or Windows.System.VirtualKey.End)
        {
            args.Handled = true;
            if (ViewModel is AudioPlayerViewModel { CanSeek: true } viewModel)
                await viewModel.SeekAsync(
                    PositionSlider.Value, CancellationToken.None);
        }
    }
}
