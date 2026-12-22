using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Backup;

public sealed class EfUserDataBackupOriginalCandidateStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory)
    : IUserDataBackupOriginalCandidateStore
{
    private const int ResolveBatchSize = 500;

    private readonly IDbContextFactory<MediaDesktopDbContext> _contextFactory =
        contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));

    public async Task<UserDataBackupOriginalCandidatePage> SearchAsync(
        UserDataBackupOriginalCandidateRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePage(request);
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<MediaAssetRow> query = ApplyFilter(
            context.MediaAssets.AsNoTracking(),
            request);
        long total = await query.LongCountAsync(cancellationToken);
        UserDataBackupOriginalCandidate[] items = await query
            .OrderBy(row => EF.Functions.Collate(
                row.DisplayName ?? row.ActualFilename,
                "NOCASE"))
            .ThenBy(row => row.Id)
            .Skip(request.Offset)
            .Take(request.PageSize)
            .Select(row => new UserDataBackupOriginalCandidate(
                row.Id,
                row.ActualFilename,
                row.DisplayName ?? row.ActualFilename,
                row.MediaKind,
                row.Size,
                row.MetadataVersion))
            .ToArrayAsync(cancellationToken);
        int consumed = request.Offset + items.Length;
        return new UserDataBackupOriginalCandidatePage(
            items,
            total,
            consumed < total ? consumed : null);
    }

    public async Task<UserDataBackupOriginalSelectionResolution> ResolveAsync(
        IReadOnlyList<Guid> assetIds,
        CancellationToken cancellationToken)
    {
        Guid[] requested = NormalizeAssetIds(assetIds);
        if (requested.Length == 0)
        {
            return new UserDataBackupOriginalSelectionResolution([], []);
        }

        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        var rows = new Dictionary<Guid, SelectedRow>();
        for (int offset = 0; offset < requested.Length; offset += ResolveBatchSize)
        {
            Guid[] chunk = requested
                .AsSpan(offset, Math.Min(ResolveBatchSize, requested.Length - offset))
                .ToArray();
            SelectedRow[] page = await context.MediaAssets
                .AsNoTracking()
                .Where(row => chunk.Contains(row.Id))
                .Select(row => new SelectedRow(
                    row.Id,
                    row.RelativePath,
                    row.MediaKind,
                    row.StorageRoot,
                    row.Size,
                    row.Sha256,
                    row.MetadataVersion))
                .ToArrayAsync(cancellationToken);
            foreach (SelectedRow row in page)
            {
                rows[row.AssetId] = row;
            }
        }

        var selections = new List<UserDataBackupOriginalSelection>(requested.Length);
        var missing = new List<Guid>();
        foreach (Guid assetId in requested)
        {
            if (!rows.TryGetValue(assetId, out SelectedRow? row))
            {
                missing.Add(assetId);
                continue;
            }

            if (row.ByteLength < 0
                || !UserDataBackupOriginalSelectionPolicy.IsSha256(row.Sha256)
                || !UserDataBackupOwnedPathPolicy.IsSafeRelativePath(
                    row.RelativePath))
            {
                throw new UserDataBackupException(
                    "backup.original_candidate_invalid",
                    "A selected library asset has an invalid stored identity.");
            }
            if (row.MediaKind == MediaKind.Software
                || row.StorageRoot == LibraryStorageRoot.Software)
            {
                throw new UserDataBackupException(
                    "backup.original_software_unsupported",
                    "Software package payloads require a stable directory"
                    + " bundle and are not supported as individual originals.");
            }

            selections.Add(new UserDataBackupOriginalSelection(
                UserDataBackupOriginalRootKey.Library,
                UserDataBackupOriginalSelectionPolicy.NormalizeRelativePath(
                    row.RelativePath),
                row.MetadataVersion.ToString(CultureInfo.InvariantCulture),
                row.ByteLength,
                row.Sha256.ToUpperInvariant()));
        }

        return new UserDataBackupOriginalSelectionResolution(
            selections,
            missing);
    }

    private static IQueryable<MediaAssetRow> ApplyFilter(
        IQueryable<MediaAssetRow> rows,
        UserDataBackupOriginalCandidateRequest request)
    {
        if (request.SearchText is not null)
        {
            string pattern = $"%{EscapeLike(request.SearchText)}%";
            rows = rows.Where(row =>
                EF.Functions.Like(row.ActualFilename, pattern, "\\")
                || row.DisplayName != null
                    && EF.Functions.Like(row.DisplayName, pattern, "\\"));
        }

        return request.Media switch
        {
            LibraryMediaFilter.All => rows.Where(
                row => row.MediaKind != MediaKind.Software
                    && row.StorageRoot != LibraryStorageRoot.Software),
            LibraryMediaFilter.Image => rows.Where(
                row => row.MediaKind == MediaKind.Image),
            LibraryMediaFilter.Video => rows.Where(
                row => row.MediaKind == MediaKind.Video),
            LibraryMediaFilter.Comic => rows.Where(
                row => row.MediaKind == MediaKind.Comic),
            LibraryMediaFilter.EBook => rows.Where(
                row => row.MediaKind == MediaKind.EBook),
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };
    }

    private static Guid[] NormalizeAssetIds(IReadOnlyList<Guid> assetIds)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        if (assetIds.Count > UserDataBackupOriginalCandidateLimits.MaximumSelectedAssets)
        {
            throw new UserDataBackupException(
                "backup.originals_selection_too_large",
                "Too many library assets were selected.");
        }

        var seen = new HashSet<Guid>();
        var result = new Guid[assetIds.Count];
        for (int index = 0; index < assetIds.Count; index++)
        {
            Guid assetId = assetIds[index];
            if (assetId == Guid.Empty)
            {
                throw new UserDataBackupException(
                    "backup.originals_selection_invalid",
                    "A selected asset id is empty.");
            }

            if (!seen.Add(assetId))
            {
                throw new UserDataBackupException(
                    "backup.originals_selection_duplicate",
                    "A selected asset id is duplicated.");
            }

            result[index] = assetId;
        }

        return result;
    }

    private static void ValidatePage(UserDataBackupOriginalCandidateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Offset < 0
            || request.PageSize is < 1
                or > UserDataBackupOriginalCandidateLimits.MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Candidate pagination is outside the supported range.");
        }

        if (!Enum.IsDefined(request.Media)
            || request.SearchText is { Length: >
                UserDataBackupOriginalCandidateLimits.MaximumSearchLength })
        {
            throw new ArgumentException(
                "The original candidate filter is invalid.",
                nameof(request));
        }
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private sealed record SelectedRow(
        Guid AssetId,
        string RelativePath,
        MediaKind MediaKind,
        LibraryStorageRoot StorageRoot,
        long ByteLength,
        string Sha256,
        long MetadataVersion);
}

