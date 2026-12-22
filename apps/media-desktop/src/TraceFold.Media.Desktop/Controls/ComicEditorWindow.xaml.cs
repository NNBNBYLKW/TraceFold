using System.Globalization;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using TraceFold.Media.Desktop.Appearance;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Controls;

public sealed partial class ComicEditorWindow :
    Window,
    IComicEditorWindow
{
    private const double InitialWidthDip = 1040d;
    private const double InitialHeightDip = 800d;
    private const double MinimumWidthDip = 720d;
    private const double MinimumHeightDip = 600d;
    private const double MinimumPageViewportHeightDip = 260d;
    private const double MaximumPageViewportHeightDip = 560d;
    private const double PageViewportVerticalReserveDip = 180d;

    private readonly Func<Task<bool>> _requestClose;
    private readonly Action? _recordCloseIntent;
    private readonly IUiStringProvider _strings;
    private readonly UiPreferencesRuntime _preferences;
    private readonly ComicReaderSessionMode _sessionMode;
    private TaskCompletionSource? _nativeCloseCompletion;
    private TaskCompletionSource<bool>? _activationCompletion;
    private bool _allowClose;
    private bool _nativeClosed;
    private bool _activatedObserved;
    private bool _closeRequested;
    private bool _closingSubscribed;
    private bool _activatedSubscribed;
    private bool _appearanceSubscribed;
    private bool _readerDetached;
    private bool _closedCleanupConfirmed;
    private bool _closeInProgress;

    public ComicEditorWindow(
        ComicReaderViewModel viewModel,
        string displayName,
        IUiStringProvider strings,
        UiPreferencesRuntime preferences,
        Func<Task<bool>> requestClose,
        bool showPointerCheckHud = false,
        ComicReaderSessionMode sessionMode =
            ComicReaderSessionMode.Editor,
        Action? recordCloseIntent = null)
    {
        InitializeComponent();
        ArgumentNullException.ThrowIfNull(viewModel);
        if (!Enum.IsDefined(sessionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(sessionMode));
        }

        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _preferences = preferences
            ?? throw new ArgumentNullException(nameof(preferences));
        _requestClose = requestClose
            ?? throw new ArgumentNullException(nameof(requestClose));
        _recordCloseIntent = recordCloseIntent;
        _sessionMode = sessionMode;

        string safeName = string.IsNullOrWhiteSpace(displayName)
            ? strings.Get(UiTextKey.ComicEditorFallbackName)
            : displayName;
        Title = string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(
                sessionMode == ComicReaderSessionMode.Reading
                    ? UiTextKey.ComicReaderWindowTitleFormat
                    : UiTextKey.ComicEditorWindowTitleFormat),
            safeName);
        EditorHeading.Text = safeName;
        EditorDescription.Text =
            sessionMode == ComicReaderSessionMode.Reading
                ? strings.Get(UiTextKey.ComicReaderWindowDescription)
                : strings.Get(UiTextKey.ComicEditorWindowDescription);
        AutomationProperties.SetAutomationId(
            EditorRoot,
            sessionMode == ComicReaderSessionMode.Reading
                ? "ComicReaderWindowRoot"
                : "ComicEditorWindowRoot");
        AutomationProperties.SetName(EditorRoot, Title);
        ReaderControl.ViewModel = viewModel;
        ReaderControl.VolumeDisplayName = safeName;
        ReaderControl.UiStrings = strings;
        ReaderControl.ConfigurePointerCheckHud(showPointerCheckHud);
        Closed += OnClosed;
    }

    public bool IsClosed => _nativeClosed;
    public bool IsCloseRequested => _closeRequested;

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

    public void InitializePresentation()
    {
        try
        {
            ApplyAppearance(_preferences.Current.Appearance);
            ResizeToInitialSize();
            AppWindow.Closing += OnClosing;
            _closingSubscribed = true;
            Activated += OnActivated;
            _activatedSubscribed = true;
            _preferences.AppearanceChanged += OnAppearanceChanged;
            _appearanceSubscribed = true;
        }
        catch
        {
            if (_activatedSubscribed)
            {
                Activated -= OnActivated;
                _activatedSubscribed = false;
            }

            _allowClose = true;
            _ = TryCompleteClosedCleanup();
            throw;
        }
    }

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
                    "The comic editor dispatcher is unavailable.");
            }

            await dispatchedClose.Task;
            return;
        }

        if (_nativeClosed)
        {
            CompleteClosedCleanupOrThrow();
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

        args.Cancel = true;
        bool firstCloseIntent = !_closeRequested;
        _closeRequested = true;
        if (firstCloseIntent)
        {
            try
            {
                _recordCloseIntent?.Invoke();
            }
            catch
            {
                // Close intent is already recorded by the window. Cleanup
                // below must still unblock activation and request owner drain.
            }
        }
        TaskCompletionSource<bool>? activation = _activationCompletion;
        _activationCompletion = null;
        activation?.TrySetResult(false);
        if (_closeInProgress)
        {
            return;
        }

        _closeInProgress = true;
        _ = CompleteCloseRequestAsync();
    }

    private async Task CompleteCloseRequestAsync()
    {
        try
        {
            if (await _requestClose())
            {
                return;
            }

            if (!_nativeClosed)
            {
                ShowCloseFailure();
            }
        }
        catch
        {
            if (!_nativeClosed)
            {
                ShowCloseFailure();
            }
        }
        finally
        {
            _closeInProgress = false;
        }
    }

    private void ShowCloseFailure()
    {
        CloseErrorText.Text =
            _strings.Get(UiTextKey.ComicEditorCloseFailed);
        CloseErrorText.Visibility = Visibility.Visible;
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
        EditorRoot.RequestedTheme = UiThemePolicy.Resolve(appearance);

    private void OnActivated(
        object sender,
        WindowActivatedEventArgs args)
    {
        _ = sender;
        if (args.WindowActivationState
            == WindowActivationState.Deactivated)
        {
            ReaderControl.CancelPendingPageDrag();
            return;
        }

        _activatedObserved = true;
        TaskCompletionSource<bool>? completion = _activationCompletion;
        _activationCompletion = null;
        completion?.TrySetResult(true);
    }

    private void OnEditorContentSizeChanged(
        object sender,
        SizeChangedEventArgs args)
    {
        _ = sender;
        if (ReaderControl is null
            || !double.IsFinite(args.NewSize.Height)
            || args.NewSize.Height <= 0)
        {
            return;
        }

        ReaderControl.PageViewportHeight = Math.Clamp(
            args.NewSize.Height - PageViewportVerticalReserveDip,
            MinimumPageViewportHeightDip,
            MaximumPageViewportHeightDip);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _ = sender;
        _ = args;
        _nativeClosed = true;
        _allowClose = false;
        TaskCompletionSource<bool>? activation = _activationCompletion;
        _activationCompletion = null;
        activation?.TrySetResult(false);
        Exception? cleanupFailure = TryCompleteClosedCleanup();
        TaskCompletionSource? closeCompletion = _nativeCloseCompletion;
        _nativeCloseCompletion = null;
        if (cleanupFailure is null)
        {
            closeCompletion?.TrySetResult();
            return;
        }

        closeCompletion?.TrySetException(
            new InvalidOperationException(
                "The comic editor closed natively but presentation cleanup failed.",
                cleanupFailure));
    }

    private void CompleteClosedCleanupOrThrow()
    {
        Exception? cleanupFailure = TryCompleteClosedCleanup();
        if (cleanupFailure is not null)
        {
            throw new InvalidOperationException(
                "The comic editor presentation cleanup is incomplete.",
                cleanupFailure);
        }
    }

    private Exception? TryCompleteClosedCleanup()
    {
        if (_closedCleanupConfirmed)
        {
            return null;
        }

        Exception? failure = null;
        if (_appearanceSubscribed)
        {
            try
            {
                _preferences.AppearanceChanged -= OnAppearanceChanged;
                _appearanceSubscribed = false;
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        if (_closingSubscribed)
        {
            try
            {
                AppWindow.Closing -= OnClosing;
                _closingSubscribed = false;
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        if (_activatedSubscribed)
        {
            try
            {
                Activated -= OnActivated;
                _activatedSubscribed = false;
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        if (!_readerDetached)
        {
            try
            {
                ReaderControl.ViewModel = null;
                _readerDetached = true;
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        _closedCleanupConfirmed = failure is null;
        return failure;
    }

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
