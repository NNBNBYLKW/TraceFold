using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using TraceFold.Media.Desktop.Appearance;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Controls;

public sealed partial class ReadingProgressWindow :
    Window,
    IReadingProgressWindow
{
    private const double InitialWidthDip = 900d;
    private const double InitialHeightDip = 680d;
    private const double MinimumWidthDip = 640d;
    private const double MinimumHeightDip = 480d;

    private readonly Func<Task<bool>> _requestClose;
    private readonly IUiStringProvider _strings;
    private readonly UiPreferencesRuntime _preferences;
    private TaskCompletionSource? _nativeCloseCompletion;
    private TaskCompletionSource<bool>? _activationCompletion;
    private bool _allowClose;
    private bool _nativeClosed;
    private bool _activatedObserved;
    private bool _isActive;
    private bool _closeRequested;
    private bool _closeInProgress;
    private bool _initialized;
    private bool _initialRefreshStarted;
    private bool _appearanceSubscribed;

    public ReadingProgressWindow(
        ReadingProgressListViewModel viewModel,
        IUiStringProvider strings,
        UiPreferencesRuntime preferences,
        Func<Task<bool>> requestClose)
    {
        ViewModel = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _preferences = preferences
            ?? throw new ArgumentNullException(nameof(preferences));
        _requestClose = requestClose
            ?? throw new ArgumentNullException(nameof(requestClose));
        InitializeComponent();
        Title = _strings.Get(UiTextKey.ReadingProgressWindowTitle);
        AutomationProperties.SetName(ReadingProgressRoot, Title);
        Closed += OnClosed;
    }

    public ReadingProgressListViewModel ViewModel { get; }

    public bool IsActive => !_nativeClosed && _isActive;

    public bool IsClosed => _nativeClosed;

    public bool IsCloseRequested => _closeRequested;

    public void InitializePresentation()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        ApplyAppearance(_preferences.Current.Appearance);
        ResizeToInitialSize();
        AppWindow.Closing += OnClosing;
        Activated += OnActivated;
        _preferences.AppearanceChanged += OnAppearanceChanged;
        _appearanceSubscribed = true;
    }

    public new void Activate()
    {
        base.Activate();
    }

    public async Task<bool> WaitForActivatedAsync(
        CancellationToken cancellationToken)
    {
        if (_closeRequested || _nativeClosed)
        {
            return false;
        }
        if (_activatedObserved)
        {
            return true;
        }

        TaskCompletionSource<bool> completion =
            _activationCompletion ??= new(
                TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration =
            cancellationToken.Register(
                () => completion.TrySetCanceled(cancellationToken));
        return await completion.Task;
    }

    public async Task<bool> StopOwnerAsync(
        CancellationToken cancellationToken) =>
        await ViewModel.StopAsync(cancellationToken);

    public async Task CloseAfterOwnerApprovedAsync()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            var dispatchedClose = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            bool accepted = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    await CloseAfterOwnerApprovedAsync();
                    dispatchedClose.TrySetResult();
                }
                catch (Exception exception)
                {
                    dispatchedClose.TrySetException(exception);
                }
            });
            if (!accepted)
            {
                throw new InvalidOperationException(
                    "The reading progress dispatcher is unavailable.");
            }

            await dispatchedClose.Task;
            return;
        }

        if (_nativeClosed)
        {
            return;
        }

        if (_nativeCloseCompletion is { } pendingClose)
        {
            await pendingClose.Task;
            return;
        }

        var closeCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _nativeCloseCompletion = closeCompletion;
        _allowClose = true;
        try
        {
            Close();
        }
        catch (Exception exception)
        {
            _allowClose = false;
            _nativeCloseCompletion = null;
            closeCompletion.TrySetException(exception);
            throw;
        }

        await closeCompletion.Task;
    }

    private void OnClosing(
        AppWindow sender,
        AppWindowClosingEventArgs args)
    {
        _ = sender;
        if (_allowClose)
        {
            return;
        }

        _isActive = false;
        args.Cancel = true;
        try
        {
            ViewModel.StopAccepting();
        }
        catch
        {
            // Close intent must still unblock activation and owner drain.
        }

        _closeRequested = true;
        TaskCompletionSource<bool>? activation = _activationCompletion;
        _activationCompletion = null;
        activation?.TrySetResult(false);
        if (_closeInProgress)
        {
            return;
        }

        CloseErrorText.Visibility = Visibility.Collapsed;
        _closeInProgress = true;
        _ = CompleteCloseRequestAsync();
    }

    private async Task CompleteCloseRequestAsync()
    {
        try
        {
            if (!await _requestClose())
            {
                CloseErrorText.Text =
                    _strings.Get(UiTextKey.ReadingProgressCloseFailed);
                CloseErrorText.Visibility = Visibility.Visible;
            }
        }
        catch
        {
            CloseErrorText.Text =
                _strings.Get(UiTextKey.ReadingProgressCloseFailed);
            CloseErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            _closeInProgress = false;
        }
    }

    private void OnActivated(
        object sender,
        WindowActivatedEventArgs args)
    {
        _ = sender;
        if (args.WindowActivationState
            == WindowActivationState.Deactivated)
        {
            _isActive = false;
            return;
        }

        _isActive = true;
        _activatedObserved = true;
        TaskCompletionSource<bool>? completion = _activationCompletion;
        _activationCompletion = null;
        completion?.TrySetResult(true);
        if (!_initialRefreshStarted)
        {
            _initialRefreshStarted = true;
            _ = ViewModel.RefreshAsync();
        }
        else
        {
            _ = ViewModel.RefreshAfterReadingProgressChangedAsync(
                () => IsActive);
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _ = sender;
        _ = args;
        _isActive = false;
        _nativeClosed = true;
        _allowClose = false;
        Exception? cleanupFailure = null;
        try
        {
            ViewModel.StopAccepting();
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }

        if (_initialized)
        {
            try
            {
                AppWindow.Closing -= OnClosing;
            }
            catch (Exception exception)
            {
                cleanupFailure ??= exception;
            }

            try
            {
                Activated -= OnActivated;
            }
            catch (Exception exception)
            {
                cleanupFailure ??= exception;
            }

            _initialized = false;
        }
        if (_appearanceSubscribed)
        {
            try
            {
                _preferences.AppearanceChanged -= OnAppearanceChanged;
            }
            catch (Exception exception)
            {
                cleanupFailure ??= exception;
            }

            _appearanceSubscribed = false;
        }

        TaskCompletionSource<bool>? activation = _activationCompletion;
        _activationCompletion = null;
        activation?.TrySetResult(false);
        TaskCompletionSource? completion = _nativeCloseCompletion;
        _nativeCloseCompletion = null;
        if (cleanupFailure is null)
        {
            completion?.TrySetResult();
        }
        else
        {
            completion?.TrySetException(
                new InvalidOperationException(
                    "The reading progress window presentation cleanup failed.",
                    cleanupFailure));
        }
    }

    private void OnAppearanceChanged(string appearance)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            ApplyAppearance(appearance);
            return;
        }

        DispatcherQueue.TryEnqueue(() => ApplyAppearance(appearance));
    }

    private void ApplyAppearance(string appearance) =>
        ReadingProgressRoot.RequestedTheme =
            UiThemePolicy.Resolve(appearance);

    private void ResizeToInitialSize()
    {
        double scale = RasterizationScale();
        AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(
            WorkspaceLayoutPolicy.PhysicalPixels(InitialWidthDip, scale),
            WorkspaceLayoutPolicy.PhysicalPixels(InitialHeightDip, scale)));
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        presenter.IsResizable = true;
        presenter.IsMaximizable = true;
        presenter.PreferredMinimumWidth =
            WorkspaceLayoutPolicy.PhysicalPixels(MinimumWidthDip, scale);
        presenter.PreferredMinimumHeight =
            WorkspaceLayoutPolicy.PhysicalPixels(MinimumHeightDip, scale);
    }

    private double RasterizationScale()
    {
        uint dpi = GetDpiForWindow(
            WinRT.Interop.WindowNative.GetWindowHandle(this));
        return dpi == 0 ? 1d : dpi / 96d;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr windowHandle);
}
