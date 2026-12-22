using TraceFold.Media.Desktop.Reading;

namespace TraceFold.Media.Desktop.Pages;

internal interface ILibraryGridSelectionSurface
{
    int SelectedCount { get; }

    LibraryCardViewModel? SingleSelectedItem { get; }

    void SelectOnly(IReadOnlyList<LibraryCardViewModel> items);
}

internal readonly record struct EBookBookmarkOpenAcceptance(
    bool ShouldClose,
    bool Succeeded,
    bool ShouldReportOpened);

internal sealed class LibraryProgrammaticSelectionPresentationState
{
    public LibraryProgrammaticSelectionRequest? Pending { get; private set; }

    public void Publish(LibraryProgrammaticSelectionRequest request) =>
        Pending = request;

    public bool TryConsume(LibraryProgrammaticSelectionRequest request)
    {
        if (Pending != request)
            return false;

        Pending = null;
        return true;
    }

    public void Clear() => Pending = null;
}

internal static class LibraryProgrammaticSelection
{
    public static bool ShouldReplayGridSelection(
        bool hasCurrentProgrammaticSelection,
        bool legacyReplayPending) =>
        legacyReplayPending && !hasCurrentProgrammaticSelection;

    public static bool SynchronizePublishedSelection(
        LibraryViewModel viewModel,
        ILibraryGridSelectionSurface grid,
        LibraryProgrammaticSelectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(grid);
        if (!viewModel.IsProgrammaticSelectionRequestCurrent(request))
            return false;

        LibraryCardViewModel? target = viewModel.Items.FirstOrDefault(
            item => item.Id == request.AssetId);
        if (target is null)
            return false;

        grid.SelectOnly([target]);
        return IsCurrentTarget(
            viewModel,
            grid,
            request.AssetId,
            expectedItem: target);
    }

    public static bool TryCaptureOpenContext(
        LibraryViewModel viewModel,
        ILibraryGridSelectionSurface grid,
        long userSelectionGeneration,
        out EBookBookmarkSearchLibraryContext context)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(grid);
        context = default;
        if (userSelectionGeneration < 0)
        {
            return false;
        }

        int gridCount = grid.SelectedCount;
        if (gridCount < 0
            || gridCount != viewModel.Selection.SelectedCount)
        {
            return false;
        }

        if (gridCount == 0)
        {
            if (grid.SingleSelectedItem is not null
                || viewModel.SelectedItem is not null
                || viewModel.Selection.HasSelection
                || viewModel.Inspector.CurrentSelectionAssetId is not null)
            {
                return false;
            }

            context = new(0, null, userSelectionGeneration);
            return context.IsValid;
        }

        if (gridCount == 1)
        {
            LibraryCardViewModel? gridItem = grid.SingleSelectedItem;
            LibraryCardViewModel? modelItem =
                viewModel.Selection.SingleSelectedItem;
            if (gridItem is null
                || modelItem is null
                || gridItem.Id == Guid.Empty
                || !ReferenceEquals(gridItem, modelItem)
                || !ReferenceEquals(modelItem, viewModel.SelectedItem)
                || viewModel.Inspector.CurrentSelectionAssetId != gridItem.Id)
            {
                return false;
            }

            context = new(1, gridItem.Id, userSelectionGeneration);
            return context.IsValid;
        }

        if (viewModel.SelectedItem is not null
            || viewModel.Inspector.CurrentSelectionAssetId is not null)
        {
            return false;
        }

        context = new(gridCount, null, userSelectionGeneration);
        return context.IsValid;
    }

    public static async Task<bool> OpenSearchTargetAndSynchronizeAsync(
        LibraryViewModel viewModel,
        ILibraryGridSelectionSurface grid,
        Guid assetId,
        EBookBookmarkSearchLibraryContext expectedStartingContext,
        Func<long> currentUserSelectionGeneration,
        Func<bool>? isRequestCurrent,
        Func<EBookBookmarkSearchLibraryContext, bool>?
            confirmSynchronizedTarget,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(currentUserSelectionGeneration);

        if (assetId == Guid.Empty
            || !expectedStartingContext.IsValid
            || expectedStartingContext.IsBatchSelection)
        {
            return false;
        }

        long expectedUserSelectionGeneration =
            expectedStartingContext.UserSelectionGeneration;
        if (currentUserSelectionGeneration()
                != expectedUserSelectionGeneration
            || isRequestCurrent?.Invoke() == false
            || !TryCaptureOpenContext(
                viewModel,
                grid,
                expectedUserSelectionGeneration,
                out EBookBookmarkSearchLibraryContext actualStartingContext)
            || !actualStartingContext.MatchesExactly(
                expectedStartingContext))
        {
            return false;
        }

        LibraryProgrammaticSelectionRequest? selectionRequest =
            await viewModel.OpenSearchTargetSelectionAsync(
                assetId,
                cancellationToken,
                isRequestCurrent);
        if (selectionRequest is null
            || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        LibraryCardViewModel? target = viewModel.Items.FirstOrDefault(
            item => item.Id == assetId);
        if (target is null
            || currentUserSelectionGeneration()
                != expectedUserSelectionGeneration
            || !viewModel.IsProgrammaticSelectionRequestCurrent(
                selectionRequest.Value)
            || !ReferenceEquals(viewModel.SelectedItem, target)
            || !ReferenceEquals(
                viewModel.Selection.SingleSelectedItem,
                target)
            || isRequestCurrent?.Invoke() == false)
        {
            return false;
        }

        grid.SelectOnly([target]);
        long targetUserSelectionGeneration =
            currentUserSelectionGeneration();
        if (targetUserSelectionGeneration
                != expectedUserSelectionGeneration
            || isRequestCurrent?.Invoke() == false
            || !TryCaptureOpenContext(
                viewModel,
                grid,
                targetUserSelectionGeneration,
                out EBookBookmarkSearchLibraryContext targetContext)
            || !targetContext.IsSingleSelectionFor(assetId)
            || !IsCurrentTarget(
                viewModel,
                grid,
                assetId,
                expectedItem: target))
        {
            return false;
        }

        return confirmSynchronizedTarget is null
            || confirmSynchronizedTarget(targetContext);
    }

    public static EBookBookmarkOpenAcceptance EvaluateOpenedResult(
        EBookReaderBookmarkOpenResult result,
        bool isTargetCurrent)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Ticket is null)
        {
            return new(
                ShouldClose: false,
                Succeeded: false,
                ShouldReportOpened: false);
        }

        return result.Status switch
        {
            EBookReaderBookmarkOpenStatus.OpenedBook
                or EBookReaderBookmarkOpenStatus.OpenedBookmark
                when isTargetCurrent => new(
                ShouldClose: false,
                Succeeded: true,
                    ShouldReportOpened: true),
            EBookReaderBookmarkOpenStatus.OpenedBook
                or EBookReaderBookmarkOpenStatus.OpenedBookmark
                or EBookReaderBookmarkOpenStatus.Superseded => new(
                ShouldClose: true,
                Succeeded: false,
                    ShouldReportOpened: false),
            _ => new(
                ShouldClose: false,
                Succeeded: false,
                ShouldReportOpened: false)
        };
    }

    public static async Task<EBookBookmarkOpenAcceptance> CompleteOpenedResultAsync(
        EBookReaderBookmarkOpenResult result,
        bool isTargetCurrent,
        Func<Task>? closeIfCurrent,
        Action<bool>? reportOpened)
    {
        EBookBookmarkOpenAcceptance acceptance =
            EvaluateOpenedResult(result, isTargetCurrent);
        if (acceptance.ShouldClose && closeIfCurrent is not null)
        {
            await closeIfCurrent();
        }
        if (acceptance.ShouldReportOpened && reportOpened is not null)
        {
            reportOpened(result.BookmarkApplied);
        }
        return acceptance;
    }

    public static bool IsCurrentTarget(
        LibraryViewModel viewModel,
        ILibraryGridSelectionSurface grid,
        Guid assetId,
        LibraryCardViewModel? expectedItem = null) =>
        grid.SelectedCount == 1
        && grid.SingleSelectedItem?.Id == assetId
        && viewModel.Selection.IsSingleSelection
        && viewModel.Selection.SingleSelectedItem?.Id == assetId
        && viewModel.SelectedItem?.Id == assetId
        && viewModel.Inspector.AssetId == assetId
        && (expectedItem is null
            || (ReferenceEquals(grid.SingleSelectedItem, expectedItem)
                && ReferenceEquals(
                    viewModel.Selection.SingleSelectedItem,
                    expectedItem)
                && ReferenceEquals(viewModel.SelectedItem, expectedItem)));
}
