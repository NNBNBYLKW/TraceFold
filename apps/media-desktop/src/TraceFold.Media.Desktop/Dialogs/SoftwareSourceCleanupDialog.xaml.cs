using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed partial class SoftwareSourceCleanupDialog : ContentDialog
{
    private int _allowClose;

    public SoftwareSourceCleanupDialog(
        SoftwareSourceCleanupDialogViewModel viewModel)
    {
        ViewModel = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;
        ViewModel.CloseRequested += OnCloseRequested;
    }

    public SoftwareSourceCleanupDialogViewModel ViewModel { get; }

    public async Task<SoftwareSourceCleanupDialogResult> ShowEditorAsync(
        SoftwareSourceCleanupTarget target,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!ReferenceEquals(target, ViewModel.Target))
            throw new ArgumentException(
                "The dialog target does not match its view model.",
                nameof(target));
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenRegistration registration =
            cancellationToken.Register(
                () => DispatcherQueue.TryEnqueue(
                    () =>
                    {
                        ViewModel.RequestCancellation();
                        RequestClose();
                    }));

        return await RunSessionAsync(
            ViewModel,
            async () =>
            {
                _ = await ShowAsync();
            },
            cancellationToken,
            ViewModel.RequestCancellation);
    }

    internal static async Task<SoftwareSourceCleanupDialogResult>
        RunSessionAsync(
            SoftwareSourceCleanupDialogViewModel viewModel,
            Func<Task> showAsync,
            CancellationToken cancellationToken,
            Action requestCancellation)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(showAsync);
        ArgumentNullException.ThrowIfNull(requestCancellation);

        Exception? showFailure = null;
        try
        {
            await showAsync();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            try
            {
                requestCancellation();
            }
            catch (Exception error)
            {
                showFailure = error;
                viewModel.RememberDetachedFailure(error);
            }
        }
        catch (Exception error)
        {
            showFailure = error;
            viewModel.RememberDetachedFailure(error);
        }
        finally
        {
            viewModel.MarkClosedWithoutDecision();
        }

        if (showFailure is not null)
        {
            SoftwareSourceCleanupDialogOutcome failureOutcome =
                viewModel switch
                {
                    { WasDeclined: true } =>
                        SoftwareSourceCleanupDialogOutcome.Declined,
                    {
                        WasKeepSubmitted: true,
                        LastFailure: null
                    } => SoftwareSourceCleanupDialogOutcome.Pending,
                    _ => SoftwareSourceCleanupDialogOutcome.Unknown
                };
            return CaptureResult(
                viewModel,
                presented: false,
                failureOutcome,
                showFailure,
                SoftwareSourceCleanupDialogCode.ShowFailed);
        }

        SoftwareSourceCleanupDialogOutcome outcome = viewModel switch
        {
            { WasDeclined: true } =>
                SoftwareSourceCleanupDialogOutcome.Declined,
            { LastFailure: not null } =>
                SoftwareSourceCleanupDialogOutcome.Unknown,
            { WasKeepSubmitted: true } =>
                SoftwareSourceCleanupDialogOutcome.Pending,
            { WasCancelled: true } =>
                SoftwareSourceCleanupDialogOutcome.Cancelled,
            _ => SoftwareSourceCleanupDialogOutcome.Kept
        };
        return CaptureResult(
            viewModel,
            presented: true,
            outcome,
            failure: null,
            errorCode: null);
    }

    internal static SoftwareSourceCleanupDialogResult CaptureResult(
        SoftwareSourceCleanupDialogViewModel viewModel,
        bool presented,
        SoftwareSourceCleanupDialogOutcome outcome,
        Exception? failure,
        string? errorCode) =>
        new(
            presented,
            outcome,
            viewModel.Observation,
            viewModel.WasKeepSubmitted,
            failure ?? viewModel.LastFailure,
            viewModel.FailureHolders,
            viewModel.KeepAttempts,
            errorCode ?? viewModel.LastErrorCode);

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        CloseButton.Focus(FocusState.Programmatic);
    }

    private void OnCloseRequested(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        RequestClose();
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

        ViewModel.MarkClosedWithoutDecision();
        DispatcherQueue.TryEnqueue(Hide);
    }
}
