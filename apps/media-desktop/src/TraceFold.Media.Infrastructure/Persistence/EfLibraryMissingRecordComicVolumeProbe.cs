using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.Comics;

namespace TraceFold.Media.Infrastructure.Persistence;

/// <summary>
/// Reads the persisted comic volume graph for comparison proposals. The
/// reassociation store calls the same validation inside its commit transaction.
/// </summary>
public sealed class EfLibraryMissingRecordComicVolumeProbe(
    IDbContextFactory<MediaDesktopDbContext> contextFactory)
    : ILibraryMissingRecordComicVolumeProbe
{
    private const int MaximumBookmarks = 1024;
    private static readonly CbzReadLimits ReadLimits = new();

    public async Task<bool> IsReassociationEligibleAsync(
        Guid assetId,
        MediaKind mediaKind,
        string actualFilename,
        long size,
        string sha256,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        MediaAssetRow? asset = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.Id == assetId,
                cancellationToken);
        return asset is not null
            && await IsEligibleAsync(
                context,
                asset,
                mediaKind,
                actualFilename,
                size,
                sha256,
                cancellationToken);
    }

    internal static async Task<bool> IsEligibleAsync(
        MediaDesktopDbContext context,
        MediaAssetRow asset,
        MediaKind mediaKind,
        string actualFilename,
        long size,
        string sha256,
        CancellationToken cancellationToken)
    {
        if (asset.MediaKind != mediaKind
            || asset.StorageRoot != LibraryStorageRoot.Library
            || asset.Size != size
            || !StringComparer.OrdinalIgnoreCase.Equals(
                asset.Sha256,
                sha256)
            || !StringComparer.Ordinal.Equals(
                asset.ActualFilename,
                actualFilename)
            || !StringComparer.Ordinal.Equals(
                asset.RelativePath,
                actualFilename)
            || !IsSingleChildName(asset.RelativePath))
        {
            return false;
        }

        ComicVolumeRow? volume = await context.ComicVolumes
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.AssetId == asset.Id,
                cancellationToken);
        if (mediaKind != MediaKind.Comic)
        {
            // The existing non-comic guard remains: a stray volume row still
            // blocks reassociation instead of being silently ignored.
            return volume is null;
        }
        if (volume is null
            || !LibraryMissingRecordReassociationPolicy.SupportsRecord(
                MediaKind.Comic,
                actualFilename))
        {
            return false;
        }

        bool hasUnresolvedReconciliation = await context
            .ComicReconciliations
            .AsNoTracking()
            .AnyAsync(
                row => row.ComicAssetId == asset.Id
                    && (row.State == "needsreconcile"
                        || row.ResolvedAtUtc == null
                        || (row.State != "accepted"
                            && row.State != "dismissed")),
                cancellationToken);
        if (hasUnresolvedReconciliation)
        {
            return false;
        }

        if (!StringComparer.Ordinal.Equals(volume.VolumeState, "active")
            || volume.ActiveSourceVersionId is not Guid versionId
            || versionId == Guid.Empty)
        {
            return false;
        }

        if (await context.ComicSourceFiles
                .AsNoTracking()
                .AnyAsync(
                    row => row.SourceVersionId == versionId,
                    cancellationToken)
            || await context.ComicSourceDirectories
                .AsNoTracking()
                .AnyAsync(
                    row => row.SourceVersionId == versionId,
                    cancellationToken))
        {
            return false;
        }

        int pageCount = await context.ComicPages
            .AsNoTracking()
            .CountAsync(
                row => row.SourceVersionId == versionId,
                cancellationToken);
        if (pageCount is < 1 || pageCount > ReadLimits.MaximumEntries)
        {
            return false;
        }
        int bookmarkCount = await context.ComicBookmarks
            .AsNoTracking()
            .CountAsync(
                row => row.SourceVersionId == versionId,
                cancellationToken);
        if (bookmarkCount > MaximumBookmarks)
        {
            return false;
        }

        ComicSourceVersionRow? version = await context.ComicSourceVersions
            .AsNoTracking()
            .AsSplitQuery()
            .Include(row => row.Progress)
            .Include(row => row.Pages)
            .Include(row => row.Bookmarks)
            .SingleOrDefaultAsync(
                row => row.Id == versionId
                    && row.ComicAssetId == asset.Id,
                cancellationToken);
        if (version is null
            || version.RetiredAtUtc is not null
            || version.ManifestVersion != 1
            || !StringComparer.Ordinal.Equals(
                version.SourceKind,
                nameof(ComicSourceKind.CbzArchive))
            || version.SourceLength != asset.Size
            || !StringComparer.OrdinalIgnoreCase.Equals(
                version.SourceSha256,
                asset.Sha256)
            || !HasConsistentCbzPageShape(version.Pages))
        {
            return false;
        }

        if (version.CurrentOrderSnapshotId is not Guid snapshotId
            || snapshotId == Guid.Empty)
        {
            return false;
        }
        ComicOrderSnapshotRow? snapshot = await context.ComicOrderSnapshots
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.Id == snapshotId
                    && row.SourceVersionId == version.Id
                    && row.SupersededAtUtc == null,
                cancellationToken);
        if (snapshot is null)
        {
            return false;
        }
        long maximumSnapshotJsonLength =
            ReadLimits.MaximumEntries * 40L + 1024;
        if (snapshot.DisplayPageIdsJson.Length > maximumSnapshotJsonLength
            || snapshot.DisplayPageIdsJson.Contains('\0'))
        {
            return false;
        }

        ComicSourceVersionState state;
        try
        {
            state = ComicReadingStateMapper.MapVersion(version, snapshot);
        }
        catch (Exception error) when (error is ComicException or OverflowException)
        {
            return false;
        }
        if (state.SourceManifest is null
            || state.SourceKind != ComicSourceKind.CbzArchive
            || state.Progress is null
            || state.Issues.Count != 0)
        {
            return false;
        }

        try
        {
            _ = new ComicVolumeState(
                asset.Id,
                asset.RelativePath,
                state.SourceManifest,
                state.OrderKind,
                state.DisplayPageIds,
                state.OrderVersion,
                state.Progress,
                version.Id,
                state.HistoryVersion,
                ComicVolumeStatus.Active,
                state.Bookmarks,
                snapshot.Id);
        }
        catch (ComicException)
        {
            return false;
        }

        return true;
    }

    private static bool HasConsistentCbzPageShape(
        IEnumerable<ComicPageRow> pages)
    {
        bool? archiveShape = null;
        foreach (ComicPageRow page in pages)
        {
            if (page.ContentSha256 is not null)
            {
                return false;
            }
            bool hasEntry = page.ArchiveEntryIndex is not null;
            bool hasCompressed = page.ArchiveCompressedLength is not null;
            bool hasCrc = page.ArchiveCrc32 is not null;
            if ((hasEntry != hasCompressed) || (hasEntry != hasCrc))
            {
                return false;
            }
            if (archiveShape is null)
            {
                archiveShape = hasEntry;
            }
            else if (archiveShape != hasEntry)
            {
                return false;
            }
        }
        return archiveShape is not null;
    }

    private static bool IsSingleChildName(string relativePath) =>
        !string.IsNullOrWhiteSpace(relativePath)
        && !Path.IsPathRooted(relativePath)
        && relativePath.IndexOfAny(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) < 0
        && !relativePath.Contains(':')
        && relativePath is not "." and not ".."
        && !relativePath.Any(char.IsControl);
}
