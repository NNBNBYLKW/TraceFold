using Microsoft.UI.Windowing;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Services;

public enum ReadingProgressLibraryNavigationOutcome
{
    Opened,
    TargetMissing,
    Superseded,
    ShuttingDown,
    Failed,
    CommittedWithPresentationFailure,
    CommittedButActivationFailed
}

public enum ReadingProgressMainWindowActivationOutcome
{
    Activated,
    Superseded,
    Unavailable
}

public readonly record struct ReadingProgressLibrarySelectionSnapshot(
    long SelectionGeneration,
    long SearchTargetGeneration,
    bool IsSingleSelection,
    Guid? SelectionAssetId,
    Guid? SelectedAssetId,
    Guid? InspectorAssetId);

public readonly record struct ReadingProgressLibraryNavigationTicket(
    long HostBindingGeneration,
    long PageNavigationVersion,
    string SelectedPageKey,
    ReadingProgressLibrarySelectionSnapshot Selection);

public interface IReadingProgressLibraryNavigationRoute
{
    ReadingProgressLibraryNavigationTicket Capture();

    Task<ReadingProgressLibraryNavigationOutcome> OpenAsync(
        Guid assetId,
        ReadingProgressLibraryNavigationTicket ticket,
        Func<bool> isCurrent,
        CancellationToken cancellationToken);
}

public interface IReadingProgressLibrarySelectionInspector
{
    ReadingProgressLibrarySelectionSnapshot Capture();

    bool IsUnchanged(ReadingProgressLibrarySelectionSnapshot snapshot);

    bool IsCommitted(
        Guid assetId,
        long requestGeneration,
        long selectionGeneration);
}

public sealed class ReadingProgressLibrarySelectionInspector(
    LibraryViewModel library) : IReadingProgressLibrarySelectionInspector
{
    public ReadingProgressLibrarySelectionSnapshot Capture() =>
        new(
            library.SelectionGeneration,
            library.SearchTargetGeneration,
            library.Selection.IsSingleSelection,
            library.Selection.SingleSelectedItem?.Id,
            library.SelectedItem?.Id,
            library.Inspector.AssetId);

    public bool IsUnchanged(
        ReadingProgressLibrarySelectionSnapshot snapshot) =>
        snapshot == Capture();

    public bool IsCommitted(
        Guid assetId,
        long requestGeneration,
        long selectionGeneration) =>
        assetId != Guid.Empty
        && requestGeneration > 0
        && selectionGeneration > 0
        && library.IsProgrammaticSelectionRequestCurrent(
            new LibraryProgrammaticSelectionRequest(
                assetId,
                requestGeneration,
                selectionGeneration));
}

public interface IReadingProgressMainWindowActivator
{
    Task<ReadingProgressMainWindowActivationOutcome> ActivateAsync(
        Func<bool> isCurrent,
        CancellationToken cancellationToken);
}

public sealed class ReadingProgressMainWindowActivator(
    IUiDispatcher dispatcher,
    WindowContext windows) : IReadingProgressMainWindowActivator
{
    public async Task<ReadingProgressMainWindowActivationOutcome> ActivateAsync(
        Func<bool> isCurrent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isCurrent);
        ReadingProgressMainWindowActivationOutcome outcome =
            ReadingProgressMainWindowActivationOutcome.Unavailable;
        await dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!isCurrent())
            {
                outcome =
                    ReadingProgressMainWindowActivationOutcome.Superseded;
                return Task.CompletedTask;
            }

            MainWindow? window = windows.MainWindow;
            if (window is null)
            {
                return Task.CompletedTask;
            }

            if (window.AppWindow.Presenter is OverlappedPresenter presenter
                && presenter.State
                    == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }

            if (!isCurrent())
            {
                outcome =
                    ReadingProgressMainWindowActivationOutcome.Superseded;
                return Task.CompletedTask;
            }

            window.Activate();
            outcome =
                ReadingProgressMainWindowActivationOutcome.Activated;
            return Task.CompletedTask;
        });
        return outcome;
    }
}

public sealed class ReadingProgressLibraryNavigationRoute(
    ILibraryAssetNavigationAdapter navigation,
    IReadingProgressLibrarySelectionInspector selections,
    IReadingProgressMainWindowActivator windows,
    ShellViewModel shell) : IReadingProgressLibraryNavigationRoute
{
    public ReadingProgressLibraryNavigationTicket Capture() =>
        new(
            shell.HostBindingGeneration,
            shell.CurrentPageNavigationVersion,
            shell.SelectedPageKey,
            selections.Capture());

    public async Task<ReadingProgressLibraryNavigationOutcome> OpenAsync(
        Guid assetId,
        ReadingProgressLibraryNavigationTicket ticket,
        Func<bool> isCurrent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isCurrent);
        if (assetId == Guid.Empty)
        {
            return ReadingProgressLibraryNavigationOutcome.TargetMissing;
        }

        if (!IsTicketCurrent(ticket)
            || !IsCurrentSelection(isCurrent))
        {
            return ReadingProgressLibraryNavigationOutcome.Superseded;
        }

        SearchNavigationResult navigationResult;
        try
        {
            navigationResult = await navigation.OpenLibraryAssetAsync(
                assetId,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return ReadingProgressLibraryNavigationOutcome.Failed;
        }

        if (ticket.HostBindingGeneration
            != shell.HostBindingGeneration)
        {
            return ReadingProgressLibraryNavigationOutcome.Superseded;
        }

        switch (navigationResult.Outcome)
        {
            case SearchNavigationOutcome.TargetMissing:
                return ReadingProgressLibraryNavigationOutcome.TargetMissing;
            case SearchNavigationOutcome.Superseded:
                return ReadingProgressLibraryNavigationOutcome.Superseded;
            case SearchNavigationOutcome.ShuttingDown:
                return ReadingProgressLibraryNavigationOutcome.ShuttingDown;
            case SearchNavigationOutcome.Failed
                when StringComparer.Ordinal.Equals(
                    navigationResult.ErrorCode,
                    "desktop.search.selection_presentation_failed"):
                return ReadingProgressLibraryNavigationOutcome
                    .CommittedWithPresentationFailure;
            case SearchNavigationOutcome.Failed:
                return ReadingProgressLibraryNavigationOutcome.Failed;
            case SearchNavigationOutcome.Opened:
                break;
            default:
                return ReadingProgressLibraryNavigationOutcome.Failed;
        }

        bool IsActivationCurrent() =>
            ticket.HostBindingGeneration
                == shell.HostBindingGeneration
            && IsCurrentNavigation(navigationResult.NavigationVersion)
            && selections.IsCommitted(
                assetId,
                navigationResult.LibrarySelectionRequestGeneration,
                navigationResult.LibrarySelectionGeneration)
            && IsCurrentSelection(isCurrent);
        if (!IsActivationCurrent())
        {
            return ReadingProgressLibraryNavigationOutcome.Superseded;
        }

        ReadingProgressMainWindowActivationOutcome activation;
        try
        {
            activation = await windows.ActivateAsync(
                IsActivationCurrent,
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return ReadingProgressLibraryNavigationOutcome
                .CommittedButActivationFailed;
        }

        if (activation
            == ReadingProgressMainWindowActivationOutcome.Superseded)
        {
            return ReadingProgressLibraryNavigationOutcome.Superseded;
        }
        if (activation
            != ReadingProgressMainWindowActivationOutcome.Activated)
        {
            return ReadingProgressLibraryNavigationOutcome
                .CommittedButActivationFailed;
        }

        if (!IsActivationCurrent())
        {
            return ReadingProgressLibraryNavigationOutcome.Superseded;
        }

        return ReadingProgressLibraryNavigationOutcome.Opened;
    }

    private bool IsTicketCurrent(
        ReadingProgressLibraryNavigationTicket ticket) =>
        ticket.HostBindingGeneration == shell.HostBindingGeneration
        && ticket.PageNavigationVersion
            == shell.CurrentPageNavigationVersion
        && StringComparer.Ordinal.Equals(
            ticket.SelectedPageKey,
            shell.SelectedPageKey)
        && selections.IsUnchanged(ticket.Selection);

    private bool IsCurrentNavigation(long navigationVersion) =>
        navigationVersion > 0
        && shell.IsPageNavigationCurrent(navigationVersion);

    private static bool IsCurrentSelection(Func<bool> isCurrent)
    {
        try
        {
            return isCurrent();
        }
        catch
        {
            return false;
        }
    }
}
