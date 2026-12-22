using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed partial class SoftwareLaunchDialog : ContentDialog
{
    private int _allowClose;

    public SoftwareLaunchDialog(SoftwareLaunchDialogViewModel viewModel)
    {
        ViewModel = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    public SoftwareLaunchDialogViewModel ViewModel { get; }

    public Task<SoftwareLaunchDialogResult> ShowEditorAsync(
        SoftwareLaunchTarget target,
        CancellationToken cancellationToken) =>
        ShowSessionAsync(
            () => ViewModel.LoadAsync(target, cancellationToken),
            cancellationToken);

    public Task<SoftwareLaunchDialogResult> ShowEntryReviewAsync(
        SoftwareLaunchEntryBinding binding,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return ShowSessionAsync(
            () => ViewModel.LoadEntryReviewAsync(
                binding,
                cancellationToken),
            cancellationToken);
    }

    private async Task<SoftwareLaunchDialogResult> ShowSessionAsync(
        Func<Task> beginLoad,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(beginLoad);
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenRegistration registration =
            cancellationToken.Register(
                () => DispatcherQueue.TryEnqueue(
                    () =>
                    {
                        ViewModel.RequestCancellation();
                        Interlocked.Exchange(ref _allowClose, 1);
                        Hide();
                    }));

        Task loadTask = beginLoad();
        return await RunSessionAsync(
            ViewModel,
            loadTask,
            async () =>
            {
                _ = await ShowAsync();
            },
            cancellationToken,
            ViewModel.RequestCancellation);
    }

    internal static async Task<SoftwareLaunchDialogResult> RunSessionAsync(
        SoftwareLaunchDialogViewModel viewModel,
        Task loadTask,
        Func<Task> showAsync,
        CancellationToken cancellationToken,
        Action requestCancellation)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(loadTask);
        ArgumentNullException.ThrowIfNull(showAsync);
        ArgumentNullException.ThrowIfNull(requestCancellation);

        _ = ObserveDetachedLoadAsync(viewModel, loadTask);
        Exception? showFailure = null;
        try
        {
            await showAsync();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // The request may still ignore cancellation. Capture the session
            // result after the finally block instead of orphaning its holder.
        }
        catch (Exception error)
        {
            showFailure = error;
            viewModel.RememberDetachedFailure(error);
        }
        finally
        {
            try
            {
                requestCancellation();
            }
            catch (Exception error)
            {
                showFailure ??= error;
                viewModel.RememberDetachedFailure(error);
            }
        }

        if (showFailure is not null)
        {
            return CaptureResult(
                viewModel,
                showFailure,
                "software.launch.dialog_session_failed");
        }

        return CaptureResult(viewModel);
    }

    private static SoftwareLaunchDialogResult CaptureResult(
        SoftwareLaunchDialogViewModel viewModel,
        Exception? failure = null,
        string? errorCode = null)
    {
        return new SoftwareLaunchDialogResult(
            Started: viewModel.WasStarted,
            Existing: viewModel.WasExisting,
            Cancelled: viewModel.WasCancelled,
            ErrorCode: errorCode ?? viewModel.LastErrorCode,
            Failure: failure ?? viewModel.LastFailure,
            FailureHolders: viewModel.FailureHolders,
            StartAttempts: viewModel.StartAttempts);
    }

    internal static async Task ObserveDetachedLoadAsync(
        SoftwareLaunchDialogViewModel viewModel,
        Task loadTask)
    {
        try
        {
            await loadTask;
        }
        catch (Exception error)
        {
            viewModel.RememberDetachedFailure(error);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        ChoiceBox.Focus(FocusState.Programmatic);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        RequestClose();
    }

    private void OnClosing(
        ContentDialog sender,
        ContentDialogClosingEventArgs args)
    {
        _ = sender;
        if (Volatile.Read(ref _allowClose) != 0)
            return;

        args.Cancel = true;
        RequestClose();
    }

    private void RequestClose()
    {
        if (Interlocked.Exchange(ref _allowClose, 1) != 0)
            return;
        ViewModel.RequestCancellation();
        DispatcherQueue.TryEnqueue(Hide);
    }
}
