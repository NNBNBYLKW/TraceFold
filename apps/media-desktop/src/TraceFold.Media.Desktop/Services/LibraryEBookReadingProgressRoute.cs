using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Reading;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Services;

public enum EBookReadingProgressOpenResult
{
    Opened,
    TargetChanged,
    Unavailable,
    Cancelled,
    Failed
}

public interface IEBookReadingProgressOpenRoute
{
    Task<EBookReadingProgressOpenResult> OpenAsync(
        EBookReadingProgressListItem item,
        CancellationToken cancellationToken);
}

public sealed class LibraryEBookReadingProgressRoute
    : IEBookReadingProgressOpenRoute
{
    private readonly ILibraryAssetNavigationAdapter _navigation;
    private readonly ILibraryQueryService _library;
    private readonly IEBookReadingProgressQuery _progress;
    private readonly EBookPdfReaderViewModel _reader;
    private readonly Func<long, Guid, bool> _isCurrentSelection;

    public LibraryEBookReadingProgressRoute(
        ILibraryAssetNavigationAdapter navigation,
        ILibraryQueryService library,
        IEBookReadingProgressQuery progress,
        ShellViewModel shell,
        LibraryViewModel libraryViewModel,
        EBookPdfReaderViewModel reader)
        : this(
            navigation,
            library,
            progress,
            reader,
            (navigationVersion, assetId) =>
                shell.SelectedPageKey == "library"
                && shell.IsPageNavigationCurrent(navigationVersion)
                && libraryViewModel.SelectedItem is
                {
                    Card.MediaKind: MediaKind.EBook,
                    IsActiveLifecycle: true
                } selected
                && selected.Id == assetId)
    {
    }

    internal LibraryEBookReadingProgressRoute(
        ILibraryAssetNavigationAdapter navigation,
        ILibraryQueryService library,
        IEBookReadingProgressQuery progress,
        EBookPdfReaderViewModel reader,
        Func<long, Guid, bool> isCurrentSelection)
    {
        _navigation = navigation
            ?? throw new ArgumentNullException(nameof(navigation));
        _library = library
            ?? throw new ArgumentNullException(nameof(library));
        _progress = progress
            ?? throw new ArgumentNullException(nameof(progress));
        _reader = reader
            ?? throw new ArgumentNullException(nameof(reader));
        _isCurrentSelection = isCurrentSelection
            ?? throw new ArgumentNullException(
                nameof(isCurrentSelection));
    }

    public async Task<EBookReadingProgressOpenResult> OpenAsync(
        EBookReadingProgressListItem item,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.AssetId == Guid.Empty
            || item.SourceLength <= 0
            || item.SourceSha256 is not { Length: 64 }
            || item.PositionCount <= 0
            || item.PositionIndex0 < 0
            || item.PositionIndex0 >= item.PositionCount
            || !Enum.IsDefined(item.Format))
        {
            return EBookReadingProgressOpenResult.TargetChanged;
        }

        EBookReadingProgressListItem? before =
            await _progress.FindCurrentAsync(
                item.AssetId,
                cancellationToken);
        if (!SameProgress(item, before))
        {
            return EBookReadingProgressOpenResult.TargetChanged;
        }

        SearchNavigationResult navigationResult =
            await _navigation.OpenLibraryAssetAsync(
                item.AssetId,
                cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (navigationResult.Outcome
            != SearchNavigationOutcome.Opened)
        {
            return navigationResult.Outcome
                switch
                {
                    SearchNavigationOutcome.ShuttingDown =>
                        EBookReadingProgressOpenResult.Cancelled,
                    SearchNavigationOutcome.TargetMissing =>
                        EBookReadingProgressOpenResult.TargetChanged,
                    SearchNavigationOutcome.Superseded =>
                        EBookReadingProgressOpenResult.TargetChanged,
                    _ => EBookReadingProgressOpenResult.Failed
                };
        }

        if (!IsNavigationCurrent(
                navigationResult.NavigationVersion,
                item.AssetId))
        {
            return EBookReadingProgressOpenResult.TargetChanged;
        }

        LibraryAssetDetailsDto? details =
            await _library.GetDetailsAsync(
                item.AssetId,
                cancellationToken);
        if (!IsCurrentContent(details, item)
            || !IsNavigationCurrent(
                navigationResult.NavigationVersion,
                item.AssetId))
        {
            return EBookReadingProgressOpenResult.TargetChanged;
        }

        EBookReadingProgressListItem? latest =
            await _progress.FindCurrentAsync(
                item.AssetId,
                cancellationToken);
        if (!SameProgress(item, latest)
            || !IsNavigationCurrent(
                navigationResult.NavigationVersion,
                item.AssetId))
        {
            return EBookReadingProgressOpenResult.TargetChanged;
        }

        EBookReaderProgressOpenResult opening =
            await _reader.OpenAtProgressAsync(
                item,
                cancellationToken);
        if (opening.Status
            == EBookReaderProgressOpenStatus.TargetChanged)
        {
            return EBookReadingProgressOpenResult.TargetChanged;
        }
        if (opening.Status
            == EBookReaderProgressOpenStatus.Cancelled)
        {
            return EBookReadingProgressOpenResult.Cancelled;
        }
        if (opening.Ticket is not { } ticket)
        {
            return EBookReadingProgressOpenResult.Failed;
        }

        bool current =
            IsNavigationCurrent(
                navigationResult.NavigationVersion,
                item.AssetId)
            && _reader.ActiveAssetId == item.AssetId
            && _reader.ActiveFormat == item.Format
            && _reader.PageCount == item.PositionCount
            && _reader.PageIndex == item.PositionIndex0;
        if (current)
        {
            return EBookReadingProgressOpenResult.Opened;
        }

        await _reader.CloseIfCurrentAsync(
            ticket,
            CancellationToken.None);
        return EBookReadingProgressOpenResult.TargetChanged;
    }

    private bool IsNavigationCurrent(
        long navigationVersion,
        Guid assetId) =>
        _isCurrentSelection(navigationVersion, assetId);

    private static bool IsCurrentContent(
        LibraryAssetDetailsDto? details,
        EBookReadingProgressListItem item) =>
        details is
        {
            Card.MediaKind: MediaKind.EBook,
            Card.MetadataVersion: var metadataVersion,
            Card.LifecycleState: null or LibraryLifecycleState.Active
        } detail
        && detail.Card.Id == item.AssetId
        && metadataVersion == item.MetadataVersion
        && detail.Size == item.SourceLength
        && StringComparer.OrdinalIgnoreCase.Equals(
            detail.Sha256,
            item.SourceSha256)
        && Path.GetExtension(detail.Card.ActualFilename).Equals(
            EBookReaderLimits.RequiredExtension(item.Format),
            StringComparison.OrdinalIgnoreCase);

    private static bool SameProgress(
        EBookReadingProgressListItem expected,
        EBookReadingProgressListItem? current) =>
        current is not null
        && expected.AssetId == current.AssetId
        && expected.MetadataVersion == current.MetadataVersion
        && expected.Format == current.Format
        && expected.SourceLength == current.SourceLength
        && StringComparer.OrdinalIgnoreCase.Equals(
            expected.SourceSha256,
            current.SourceSha256)
        && expected.PositionIndex0 == current.PositionIndex0
        && expected.PositionCount == current.PositionCount
        && expected.ProgressSavedAtUtc == current.ProgressSavedAtUtc;
}
