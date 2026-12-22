using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Persistence;

internal static class ComicReadingProgressQueryCriteria
{
    internal static IQueryable<MediaAssetRow> WhereInProgressComic(
        this IQueryable<MediaAssetRow> rows,
        MediaDesktopDbContext context)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(context);
        return rows.Where(asset =>
            asset.LifecycleState == LibraryLifecycleState.Active
            && asset.MediaKind == MediaKind.Comic
            && context.ComicVolumes.Any(volume =>
                volume.AssetId == asset.Id
                && volume.VolumeState == "active"
                && volume.ActiveSourceVersionId != null
                && volume.ActiveSourceVersion != null
                && volume.ActiveSourceVersion.ComicAssetId == asset.Id
                && volume.ActiveSourceVersion.RetiredAtUtc == null
                && (volume.ActiveSourceVersion.SourceKind
                        == nameof(ComicSourceKind.CbzArchive)
                    || volume.ActiveSourceVersion.SourceKind
                        == nameof(ComicSourceKind.ImageDirectory))
                && volume.ActiveSourceVersion.Progress != null
                && volume.ActiveSourceVersion.Progress.CurrentPageId != null
                && volume.ActiveSourceVersion.Progress.CurrentPage != null
                && volume.ActiveSourceVersion.Progress.CurrentPage.SourceVersionId
                    == volume.ActiveSourceVersion.Id
                && volume.ActiveSourceVersion.Progress.PageOffset >= 0
                && volume.ActiveSourceVersion.Progress.PageOffset <= 1
                && !volume.ActiveSourceVersion.Progress.IsCompleted));
    }
}
