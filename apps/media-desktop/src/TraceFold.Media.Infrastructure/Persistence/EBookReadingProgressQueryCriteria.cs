using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Infrastructure.Persistence;

internal static class EBookReadingProgressQueryCriteria
{
    internal static IQueryable<MediaAssetRow> WhereInProgressEBook(
        this IQueryable<MediaAssetRow> rows,
        MediaDesktopDbContext context)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(context);
        return rows.Where(asset =>
            asset.LifecycleState == LibraryLifecycleState.Active
            && asset.MediaKind == MediaKind.EBook
            && asset.Size > 0
            && context.EBookReaderProgress.Any(progress =>
                progress.AssetId == asset.Id
                && progress.SourceLength == asset.Size
                && progress.SourceSha256 == asset.Sha256
                && progress.PositionCount > 0
                && progress.PositionIndex0 >= 0
                && progress.PositionIndex0 < progress.PositionCount
                && (progress.Format == EBookFormat.Pdf
                        && EF.Functions.Like(
                            asset.ActualFilename,
                            "%.pdf")
                    || progress.Format == EBookFormat.Epub
                        && EF.Functions.Like(
                            asset.ActualFilename,
                            "%.epub"))));
    }
}
