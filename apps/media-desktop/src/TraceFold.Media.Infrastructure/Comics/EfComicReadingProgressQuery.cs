using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Comics;

public sealed class EfComicReadingProgressQuery(
    IDbContextFactory<MediaDesktopDbContext> contextFactory,
    CbzReadLimits? limits = null) : IComicReadingProgressQuery
{
    private readonly IDbContextFactory<MediaDesktopDbContext> _contextFactory =
        contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly CbzReadLimits _limits = ValidateLimits(limits);

    public async Task<ComicReadingProgressListPage> QueryAsync(
        int offset,
        int pageSize,
        string? searchText,
        CancellationToken cancellationToken)
    {
        string? normalizedSearch = NormalizeSearch(searchText);
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        ComicReadingProgressQueryCandidate[] candidates = await CreatePageQuery(
                context,
                offset,
                pageSize,
                normalizedSearch)
            .ToArrayAsync(cancellationToken);
        bool hasMore = candidates.Length > pageSize;
        ComicReadingProgressQueryCandidate[] visible = candidates
            .Take(pageSize)
            .ToArray();
        ComicReadingProgressListItem[] items = await MaterializeAsync(
            context,
            visible,
            cancellationToken);
        return new(Array.AsReadOnly(items), hasMore);
    }

    public async Task<ComicReadingProgressListItem?> FindCurrentAsync(
        Guid assetId,
        CancellationToken cancellationToken)
    {
        if (assetId == Guid.Empty)
            throw new ArgumentOutOfRangeException(nameof(assetId));

        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        ComicReadingProgressQueryCandidate? candidate =
            await CreateCurrentQuery(context, assetId)
                .SingleOrDefaultAsync(cancellationToken);
        if (candidate is null)
            return null;
        ComicReadingProgressListItem[] items = await MaterializeAsync(
            context,
            [candidate],
            cancellationToken);
        return items.SingleOrDefault();
    }

    internal static IQueryable<ComicReadingProgressQueryCandidate> CreatePageQuery(
        MediaDesktopDbContext context,
        int offset,
        int pageSize,
        string? searchText = null)
    {
        ValidatePage(offset, pageSize);
        IQueryable<MediaAssetRow> eligibleAssets =
            context.MediaAssets
                .AsNoTracking()
                .WhereInProgressComic(context);
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            string pattern = $"%{EscapeLike(searchText)}%";
            eligibleAssets = eligibleAssets.Where(asset =>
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
        IQueryable<Guid> matchingAssetIds =
            eligibleAssets.Select(asset => asset.Id);
        IQueryable<ComicVolumeRow> eligible =
            context.ComicVolumes
                .AsNoTracking()
                .Where(volume =>
                    matchingAssetIds.Contains(volume.AssetId));
        return ProjectCandidate(
            eligible
                .OrderBy(volume => EF.Functions.Collate(
                    volume.Asset.DisplayName
                        ?? volume.Asset.ActualFilename,
                    "NOCASE"))
                .ThenBy(volume => volume.AssetId)
                .Skip(offset)
                .Take(pageSize + 1));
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

    internal static IQueryable<ComicReadingProgressQueryCandidate> CreateCurrentQuery(
        MediaDesktopDbContext context,
        Guid assetId)
    {
        if (assetId == Guid.Empty)
            throw new ArgumentOutOfRangeException(nameof(assetId));
        return ProjectCandidate(
            CreateEligibleVolumeQuery(context)
                .Where(volume => volume.AssetId == assetId)
                .Take(1));
    }

    internal static IQueryable<ComicReadingProgressQueryDetail> CreateDetailQuery(
        MediaDesktopDbContext context,
        IReadOnlyCollection<Guid> sourceVersionIds,
        int maximumEntries = 4096)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sourceVersionIds);
        if (maximumEntries < 1)
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        Guid[] ids = sourceVersionIds.Distinct().ToArray();
        string rawNul = "\0";
        long maximumJsonLength = maximumEntries * 40L + 1024;
        IQueryable<ComicSourceVersionRow> versions = context.ComicSourceVersions
            .AsNoTracking()
            .Where(version =>
                ids.Contains(version.Id)
                && context.MediaAssets
                    .AsNoTracking()
                    .WhereInProgressComic(context)
                    .Any(asset => asset.Id == version.ComicAssetId)
                && version.RetiredAtUtc == null
                && version.ComicVolume.ActiveSourceVersionId == version.Id
                && version.ComicVolume.VolumeState == "active"
                && version.Progress != null);
        IQueryable<ComicOrderSnapshotRow> snapshots =
            context.ComicOrderSnapshots
                .AsNoTracking()
                .Where(snapshot => snapshot.SupersededAtUtc == null);
        return from version in versions
               join snapshot in snapshots
                   on new
                   {
                       Id = version.CurrentOrderSnapshotId,
                       SourceVersionId = version.Id
                   }
                   equals new
                   {
                       Id = (Guid?)snapshot.Id,
                       SourceVersionId = snapshot.SourceVersionId
                   }
                   into matches
               from snapshot in matches.DefaultIfEmpty()
               select new ComicReadingProgressQueryDetail(
                   version.Id,
                   version.ComicAssetId,
                   version.SourceKind,
                   version.SourceSha256,
                   version.SourceLength,
                   version.ComicVolume.Asset.Size,
                   version.ComicVolume.Asset.Sha256,
                   version.ManifestVersion,
                   version.OrderVersion,
                   version.CurrentOrderSnapshotId,
                   version.Progress!.CurrentPageId,
                   version.Progress!.PageOffset,
                   version.Progress!.IsCompleted,
                   version.Progress!.ProgressVersion,
                   version.Pages.Count,
                   snapshot == null
                       ? null
                       : new ComicReadingProgressQuerySnapshot(
                            snapshot.Id,
                            snapshot.SourceVersionId,
                            snapshot.OrderKind,
                            snapshot.SupersededAtUtc,
                            snapshot.DisplayPageIdsJson.Length
                                    > maximumJsonLength
                                || snapshot.DisplayPageIdsJson.Contains(rawNul),
                            snapshot.DisplayPageIdsJson.Length
                                    <= maximumJsonLength
                                && !snapshot.DisplayPageIdsJson.Contains(rawNul)
                                    ? snapshot.DisplayPageIdsJson
                                    : null));
    }

    internal static IQueryable<ComicReadingProgressQueryPageFact>
        CreatePageFactsQuery(
            MediaDesktopDbContext context,
            IReadOnlyCollection<Guid> sourceVersionIds,
            int maximumEntries = 4096)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sourceVersionIds);
        if (maximumEntries < 1)
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        Guid[] ids = sourceVersionIds.Distinct().ToArray();
        int maximumRows = ids.Length == 0
            ? 0
            : checked(ids.Length * (maximumEntries + 1));
        return (
            from page in context.ComicPages.AsNoTracking()
            join version in context.ComicSourceVersions.AsNoTracking()
                on page.SourceVersionId equals version.Id
            where ids.Contains(version.Id)
                && context.MediaAssets
                    .AsNoTracking()
                    .WhereInProgressComic(context)
                    .Any(asset => asset.Id == version.ComicAssetId)
                && version.RetiredAtUtc == null
                && version.ComicVolume.ActiveSourceVersionId == version.Id
                && version.ComicVolume.VolumeState == "active"
                && version.Progress != null
            orderby version.Id, page.SourceOrder
            select new ComicReadingProgressQueryPageFact(
                version.Id,
                version.ComicAssetId,
                version.OrderVersion,
                version.Progress!.ProgressVersion,
                version.Progress!.CurrentPageId,
                version.CurrentOrderSnapshotId,
                page.Id,
                page.SourceOrder,
                page.DisplayOrder))
            .Take(maximumRows);
    }

    private async Task<ComicReadingProgressListItem[]> MaterializeAsync(
        MediaDesktopDbContext context,
        IReadOnlyCollection<ComicReadingProgressQueryCandidate> candidates,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
            return [];
        Guid[] versionIds = candidates
            .Select(candidate => candidate.SourceVersionId)
            .Distinct()
            .ToArray();
        ComicReadingProgressQueryDetail[] details =
            await CreateDetailQuery(
                    context,
                    versionIds,
                    _limits.MaximumEntries)
                .ToArrayAsync(cancellationToken);
        Guid[] pageVersionIds = details
            .Where(detail =>
                detail.PageCount >= 1
                && detail.PageCount <= _limits.MaximumEntries)
            .Select(detail => detail.SourceVersionId)
            .ToArray();
        ComicReadingProgressQueryPageFact[] pageFacts = pageVersionIds.Length == 0
            ? []
            : await CreatePageFactsQuery(
                    context,
                    pageVersionIds,
                    _limits.MaximumEntries)
                .ToArrayAsync(cancellationToken);
        Dictionary<Guid, ComicReadingProgressQueryPageFact[]> pagesByVersion =
            pageFacts
                .GroupBy(page => page.SourceVersionId)
                .ToDictionary(
                    group => group.Key,
                    group => group.ToArray());
        Dictionary<Guid, ComicReadingProgressQueryDetail> byVersion =
            details.ToDictionary(detail => detail.SourceVersionId);
        var items = new List<ComicReadingProgressListItem>(
            candidates.Count);
        foreach (ComicReadingProgressQueryCandidate candidate in candidates)
        {
            if (byVersion.TryGetValue(
                    candidate.SourceVersionId,
                    out ComicReadingProgressQueryDetail? detail)
                && pagesByVersion.TryGetValue(
                    candidate.SourceVersionId,
                    out ComicReadingProgressQueryPageFact[]? pages)
                && TryMap(
                    candidate,
                    detail,
                    pages,
                    out ComicReadingProgressListItem? item))
            {
                items.Add(item);
            }
        }

        return [.. items];
    }

    private bool TryMap(
        ComicReadingProgressQueryCandidate candidate,
        ComicReadingProgressQueryDetail detail,
        ComicReadingProgressQueryPageFact[] pages,
        out ComicReadingProgressListItem item)
    {
        item = null!;
        if (candidate.AssetId != detail.ComicAssetId
            || candidate.SourceVersionId != detail.SourceVersionId
            || candidate.CurrentPageId
                != detail.CurrentPageId
            || candidate.ProgressVersion != detail.ProgressVersion
            || detail.SourceLength != detail.AssetSize
            || !StringComparer.OrdinalIgnoreCase.Equals(
                detail.SourceSha256,
                detail.AssetSha256)
            || detail.ManifestVersion != 1
            || detail.CurrentOrderSnapshotId is not Guid snapshotId
            || detail.CurrentPageId is not Guid currentPageId
            || !double.IsFinite(detail.PageOffset)
            || detail.PageOffset is < 0 or > 1
            || detail.IsCompleted)
        {
            return false;
        }

        ComicSourceKind sourceKind = detail.SourceKind switch
        {
            nameof(ComicSourceKind.CbzArchive) =>
                ComicSourceKind.CbzArchive,
            nameof(ComicSourceKind.ImageDirectory) =>
                ComicSourceKind.ImageDirectory,
            _ => ComicSourceKind.Unknown
        };
        if (sourceKind == ComicSourceKind.Unknown)
            return false;

        string sourceSha256;
        try
        {
            sourceSha256 =
                ComicArchiveManifest.RequireSha256(detail.SourceSha256);
        }
        catch (ComicException)
        {
            return false;
        }

        ComicReadingProgressQuerySnapshot? snapshot = detail.Snapshot;
        if (snapshot is null
            || snapshot.Id != snapshotId
            || snapshot.SourceVersionId != detail.SourceVersionId
            || snapshot.SupersededAtUtc is not null
            || snapshot.OverBudget
            || snapshot.OrderKind is not
                ("natural" or "custom" or "source"))
        {
            return false;
        }

        if (pages.Length == 0
            || pages.Length != detail.PageCount
            || pages.Length > _limits.MaximumEntries)
            return false;
        if (pages.Any(page =>
                page.SourceVersionId != detail.SourceVersionId
                || page.ComicAssetId != detail.ComicAssetId
                || page.OrderVersion != detail.OrderVersion
                || page.ProgressVersion != detail.ProgressVersion
                || page.CurrentPageId != detail.CurrentPageId
                || page.CurrentOrderSnapshotId != detail.CurrentOrderSnapshotId))
        {
            return false;
        }

        ComicReadingProgressQueryPageFact[] sourceOrdered = pages
            .OrderBy(page => page.SourceOrder)
            .ToArray();
        if (sourceOrdered.Where(
                (page, index) => page.SourceOrder != index).Any())
        {
            return false;
        }

        ComicReadingProgressQueryPageFact[] displayOrdered = pages
            .OrderBy(page => page.DisplayOrder)
            .ToArray();
        if (displayOrdered.Where(
                (page, index) => page.DisplayOrder != index).Any())
        {
            return false;
        }

        Guid[]? displayPageIds;
        try
        {
            displayPageIds = JsonSerializer.Deserialize<Guid[]>(
                snapshot.DisplayPageIdsJson
                ?? throw new JsonException());
        }
        catch (JsonException)
        {
            return false;
        }
        Guid[] pageIds = displayOrdered
            .Select(page => page.PageId)
            .ToArray();
        if (displayPageIds is null
            || displayPageIds.Length != pageIds.Length
            || displayPageIds.Any(pageId => pageId == Guid.Empty)
            || displayPageIds.Distinct().Count()
                != displayPageIds.Length
            || !displayPageIds.SequenceEqual(pageIds))
        {
            return false;
        }

        int pageIndex = Array.IndexOf(displayPageIds, currentPageId);
        if (pageIndex < 0)
            return false;
        item = new(
            candidate.AssetId,
            candidate.DisplayName,
            candidate.FileName,
            sourceKind,
            candidate.SourceVersionId,
            sourceSha256,
            currentPageId,
            pageIndex + 1,
            displayPageIds.Length,
            detail.OrderVersion,
            candidate.ProgressVersion,
            candidate.ProgressSavedAtUtc);
        return true;
    }

    private static IQueryable<ComicVolumeRow> CreateEligibleVolumeQuery(
        MediaDesktopDbContext context)
    {
        IQueryable<Guid> eligibleAssets = context.MediaAssets
            .AsNoTracking()
            .WhereInProgressComic(context)
            .Select(asset => asset.Id);
        return context.ComicVolumes
            .AsNoTracking()
            .Where(volume => eligibleAssets.Contains(volume.AssetId));
    }

    private static IQueryable<ComicReadingProgressQueryCandidate>
        ProjectCandidate(IQueryable<ComicVolumeRow> query) =>
        query.Select(volume => new ComicReadingProgressQueryCandidate(
            volume.AssetId,
            volume.Asset.DisplayName
                ?? volume.Asset.ActualFilename,
            volume.Asset.ActualFilename,
            volume.ActiveSourceVersionId!.Value,
            volume.ActiveSourceVersion!.Progress!
                .CurrentPageId!.Value,
            volume.ActiveSourceVersion!.Progress!
                .ProgressVersion,
            volume.ActiveSourceVersion!.Progress!
                .UpdatedAtUtc));

    private static void ValidatePage(int offset, int pageSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (pageSize is < 1
            or > ComicReadingProgressQueryLimits.MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }
    }

    private static CbzReadLimits ValidateLimits(CbzReadLimits? limits)
    {
        CbzReadLimits result = limits ?? new CbzReadLimits();
        result.Validate();
        return result;
    }
}

internal sealed record ComicReadingProgressQueryCandidate(
    Guid AssetId,
    string DisplayName,
    string FileName,
    Guid SourceVersionId,
    Guid CurrentPageId,
    long ProgressVersion,
    DateTimeOffset ProgressSavedAtUtc);

internal sealed record ComicReadingProgressQueryPageFact(
    Guid SourceVersionId,
    Guid ComicAssetId,
    long OrderVersion,
    long ProgressVersion,
    Guid? CurrentPageId,
    Guid? CurrentOrderSnapshotId,
    Guid PageId,
    int SourceOrder,
    int DisplayOrder);

internal sealed record ComicReadingProgressQuerySnapshot(
    Guid Id,
    Guid SourceVersionId,
    string OrderKind,
    DateTimeOffset? SupersededAtUtc,
    bool OverBudget,
    string? DisplayPageIdsJson);

internal sealed record ComicReadingProgressQueryDetail(
    Guid SourceVersionId,
    Guid ComicAssetId,
    string SourceKind,
    string SourceSha256,
    long SourceLength,
    long AssetSize,
    string AssetSha256,
    int ManifestVersion,
    long OrderVersion,
    Guid? CurrentOrderSnapshotId,
    Guid? CurrentPageId,
    double PageOffset,
    bool IsCompleted,
    long ProgressVersion,
    int PageCount,
    ComicReadingProgressQuerySnapshot? Snapshot);
