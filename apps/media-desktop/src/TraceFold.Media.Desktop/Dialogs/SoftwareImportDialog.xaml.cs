using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed partial class SoftwareImportDialog : ContentDialog
{
    private readonly SoftwareImportDialogCloseCoordinator _closeCoordinator;
    private int _closeScheduled;

    public SoftwareImportDialog(
        SoftwareImportViewModel viewModel,
        DesktopSpaceIdentityPresentation spaceIdentity,
        CancellationToken applicationStopping)
    {
        ViewModel = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));
        SpaceIdentity = spaceIdentity
            ?? throw new ArgumentNullException(nameof(spaceIdentity));
        InitializeComponent();
        _closeCoordinator = new(
            applicationStopping,
            Hide,
            () => DispatcherQueue.HasThreadAccess,
            callback => DispatcherQueue.TryEnqueue(() => callback()));
        Loaded += OnLoaded;
        SizeChanged += OnViewportSizeChanged;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    public SoftwareImportViewModel ViewModel { get; }

    public DesktopSpaceIdentityPresentation SpaceIdentity { get; }

    public SoftwareImportDialogResult Result { get; private set; } =
        new(
            Committed: false,
            CleanupPending: false,
            Cancelled: true,
            Receipt: null,
            Failure: null,
            RetainedResource: null,
            ErrorCode: null);

    public async Task<SoftwareImportDialogResult> ShowEditorAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue =
            DispatcherQueue;
        using CancellationTokenRegistration registration =
            cancellationToken.Register(
                () =>
                {
                    if (!_closeCoordinator.IsOpenForUiWork)
                    {
                        return;
                    }

                    dispatcherQueue.TryEnqueue(OnCancellationRequested);
                });
        try
        {
            _ = await ShowAsync();
        }
        finally
        {
            _closeCoordinator.MarkClosed();
        }
        Result = new(
            ViewModel.IsCommitted,
            ViewModel.CleanupPending,
            ViewModel.WasCancelled && !ViewModel.IsCommitted,
            ViewModel.CommittedReceipt,
            ViewModel.ActiveFailure,
            ViewModel.RetainedResource,
            ViewModel.LastErrorCode);
        return Result;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        UpdateViewportBounds();
        ChooseZipButton.Focus(FocusState.Programmatic);
    }

    private void OnViewportSizeChanged(
        object sender,
        SizeChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        UpdateViewportBounds();
    }

    private void UpdateViewportBounds()
    {
        if (XamlRoot is null)
        {
            return;
        }

        double width = Math.Max(320, XamlRoot.Size.Width - 112);
        double height = Math.Max(280, XamlRoot.Size.Height - 96);
        if (DialogRoot.MaxWidth != width)
        {
            DialogRoot.MaxWidth = width;
        }
        if (DialogRoot.MaxHeight != height)
        {
            DialogRoot.MaxHeight = height;
        }
    }

    private void OnCancelClicked(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (ViewModel.IsBusy)
        {
            ViewModel.RequestCancellation();
            _ = CloseAfterActiveWorkAsync();
            return;
        }

        if (!ViewModel.IsCommitted)
        {
            ViewModel.MarkCancelled();
        }
        _closeCoordinator.TryRequestHide();
    }

    private void OnClosing(
        ContentDialog sender,
        ContentDialogClosingEventArgs args)
    {
        _ = sender;
        if (ViewModel.IsBusy)
        {
            args.Cancel = true;
            _closeCoordinator.NotifyHideVetoed();
            ViewModel.RequestCancellation();
            _ = CloseAfterActiveWorkAsync();
            return;
        }

        if (!ViewModel.IsCommitted)
        {
            ViewModel.MarkCancelled();
        }
    }

    private void OnClosed(
        ContentDialog sender,
        ContentDialogClosedEventArgs args)
    {
        _ = sender;
        _ = args;
        _closeCoordinator.MarkClosed();
    }

    private void OnCancellationRequested()
    {
        if (!_closeCoordinator.IsOpenForUiWork)
        {
            return;
        }

        ViewModel.RequestCancellation();
        _ = CloseAfterActiveWorkAsync();
    }

    private async Task CloseAfterActiveWorkAsync()
    {
        if (Interlocked.Exchange(ref _closeScheduled, 1) != 0)
        {
            return;
        }

        try
        {
            await ViewModel.WaitForActiveOperationAsync();
            _closeCoordinator.TryRequestHide();
        }
        finally
        {
            Interlocked.Exchange(ref _closeScheduled, 0);
        }
    }
}

internal sealed class SoftwareImportDialogCloseCoordinator
{
    private readonly CancellationToken _applicationStopping;
    private readonly Action _hide;
    private readonly Func<bool> _hasThreadAccess;
    private readonly Func<Action, bool> _enqueue;
    private int _closed;
    private int _hideInProgress;
    private int _hideRequested;

    public SoftwareImportDialogCloseCoordinator(
        CancellationToken applicationStopping,
        Action hide,
        Func<bool> hasThreadAccess,
        Func<Action, bool> enqueue)
    {
        _applicationStopping = applicationStopping;
        _hide = hide ?? throw new ArgumentNullException(nameof(hide));
        _hasThreadAccess = hasThreadAccess
            ?? throw new ArgumentNullException(nameof(hasThreadAccess));
        _enqueue = enqueue
            ?? throw new ArgumentNullException(nameof(enqueue));
    }

    public bool IsOpenForUiWork =>
        !_applicationStopping.IsCancellationRequested
        && Volatile.Read(ref _closed) == 0;

    public void MarkClosed() => Interlocked.Exchange(ref _closed, 1);

    public void NotifyHideVetoed()
    {
        if (Volatile.Read(ref _hideInProgress) != 0)
        {
            Interlocked.Exchange(ref _hideRequested, 0);
        }
    }

    public bool TryRequestHide()
    {
        if (!IsOpenForUiWork
            || Interlocked.Exchange(ref _hideRequested, 1) != 0)
        {
            return false;
        }

        if (_hasThreadAccess())
        {
            HideIfOpen();
            return true;
        }

        bool queued;
        try
        {
            queued = _enqueue(HideIfOpen);
        }
        catch
        {
            Interlocked.Exchange(ref _hideRequested, 0);
            throw;
        }

        if (!queued)
        {
            Interlocked.Exchange(ref _hideRequested, 0);
        }
        return queued;
    }

    private void HideIfOpen()
    {
        if (!IsOpenForUiWork)
        {
            return;
        }

        Interlocked.Exchange(ref _hideInProgress, 1);
        try
        {
            _hide();
        }
        catch
        {
            Interlocked.Exchange(ref _hideRequested, 0);
            throw;
        }
        finally
        {
            Interlocked.Exchange(ref _hideInProgress, 0);
        }
    }
}
