using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed class EfEBookReadingProgressQuery(
    IDbContextFactory<MediaDesktopDbContext> contextFactory)
    : IEBookReadingProgressQuery
{
    private readonly IDbContextFactory<MediaDesktopDbContext>
        _contextFactory = contextFactory
        ?? throw new ArgumentNullException(nameof(contextFactory));

    public async Task<EBookReadingProgressListPage> QueryAsync(
        int offset,
        int pageSize,
        string? searchText,
        CancellationToken cancellationToken)
    {
        ValidatePage(offset, pageSize);
        string? normalizedSearch = NormalizeSearch(searchText);
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        EBookReadingProgressListQueryRow[] candidates = await Query(
                context,
                assetId: null,
                normalizedSearch)
            .Skip(offset)
            .Take(pageSize + 1)
            .ToArrayAsync(cancellationToken);
        bool hasMore = candidates.Length > pageSize;
        EBookReadingProgressListItem[] items = candidates
            .Take(pageSize)
            .Select(ToContract)
            .ToArray();
        return new(Array.AsReadOnly(items), hasMore);
    }

    public async Task<EBookReadingProgressListItem?> FindCurrentAsync(
        Guid assetId,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty)
            throw new ArgumentOutOfRangeException(nameof(assetId));
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        EBookReadingProgressListQueryRow? row =
            await Query(context, assetId, searchText: null)
                .Take(1)
                .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : ToContract(row);
    }

    private static IQueryable<EBookReadingProgressListQueryRow> Query(
        MediaDesktopDbContext context,
        Guid? assetId,
        string? searchText)
    {
        IQueryable<EBookReaderProgressRow> progressRows =
            context.EBookReaderProgress.AsNoTracking();
        IQueryable<MediaAssetRow> assets =
            context.MediaAssets.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            string pattern = $"%{EscapeLike(searchText)}%";
            assets = assets.Where(asset =>
                EF.Functions.Like(
                    asset.ActualFilename,
                    pattern,
                    "\\")
                || asset.DisplayName != null
                    && EF.Functions.Like(
                        asset.DisplayName,
                        pattern,
                        "\\"));
        }
        return
            from progress in progressRows
            join asset in assets
                on progress.AssetId equals asset.Id
            where asset.MediaKind == MediaKind.EBook
                && asset.LifecycleState == LibraryLifecycleState.Active
                && (assetId == null || asset.Id == assetId.Value)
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
                            "%.epub"))
            orderby progress.UpdatedAtUtcTicks descending,
                progress.AssetId
            select new EBookReadingProgressListQueryRow(
                asset.Id,
                asset.DisplayName ?? asset.ActualFilename,
                asset.ActualFilename,
                asset.MetadataVersion,
                progress.Format,
                progress.SourceLength,
                progress.SourceSha256,
                progress.PositionIndex0,
                progress.PositionCount,
                progress.UpdatedAtUtc);
    }

    private static string? NormalizeSearch(string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return null;
        }
        string normalized = searchText.Trim();
        if (normalized.Length > 512)
        {
            throw new ArgumentOutOfRangeException(nameof(searchText));
        }
        return normalized;
    }

    private static string EscapeLike(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static EBookReadingProgressListItem ToContract(
        EBookReadingProgressListQueryRow row) =>
        new(
            row.AssetId,
            row.DisplayName,
            row.FileName,
            row.MetadataVersion,
            row.Format,
            row.SourceLength,
            row.SourceSha256,
            row.PositionIndex0,
            row.PositionCount,
            row.UpdatedAtUtc);

    private static void ValidatePage(int offset, int pageSize)
    {
        if (offset < 0
            || pageSize <= 0
            || pageSize > EBookReadingProgressQueryLimits.MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offset),
                "The E-book progress page is outside the supported range.");
        }
    }

    private sealed record EBookReadingProgressListQueryRow(
        Guid AssetId,
        string DisplayName,
        string FileName,
        long MetadataVersion,
        EBookFormat Format,
        long SourceLength,
        string SourceSha256,
        int PositionIndex0,
        int PositionCount,
        DateTimeOffset UpdatedAtUtc);
}
