using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Comics;

public sealed partial class EfComicReadingStore
{
    private async Task<ComicWriteStatus> AppendOrderAsync(MediaDesktopDbContext context, ComicVolumeState current,
        ComicOrderKind kind, IReadOnlyList<Guid> ids, CancellationToken token)
    {
        if (current.OrderVersion == long.MaxValue || current.HistoryVersion == long.MaxValue)
            return ComicWriteStatus.VersionConflict;
        IQueryable<ComicOrderSnapshotRow> history = context.ComicOrderSnapshots
            .Where(snapshot => snapshot.SourceVersionId == current.SourceVersionId);
        if (await history.CountAsync(token) >= HistoryLimit) return ComicWriteStatus.HistoryLimit;
        ComicOrderSnapshotRow selected = await history.AsNoTracking().SingleAsync(
            snapshot => snapshot.Id == current.CurrentOrderSnapshotId && snapshot.SupersededAtUtc == null, token);
        long last = await history.MaxAsync(snapshot => snapshot.Sequence, token);
        if (last == long.MaxValue) return ComicWriteStatus.HistoryLimit;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await history.Where(snapshot => snapshot.Sequence > selected.Sequence && snapshot.SupersededAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(snapshot => snapshot.SupersededAtUtc, (DateTimeOffset?)now), token);
        var next = new ComicOrderSnapshotRow
        {
            Id = Guid.NewGuid(), SourceVersionId = current.SourceVersionId, Sequence = last + 1,
            DisplayPageIdsJson = JsonSerializer.Serialize(ids), OrderKind = kind.ToString().ToLowerInvariant(), CreatedAtUtc = now
        };
        context.ComicOrderSnapshots.Add(next);
        await SetDisplayRowsAsync(context, current, ids, token);
        // Insert the source-scoped snapshot before publishing its pointer.
        await context.SaveChangesAsync(token);
        return await PublishCursorAsync(context, current, next.Id, token);
    }

    private static async Task SetDisplayRowsAsync(MediaDesktopDbContext context, ComicVolumeState current,
        IReadOnlyList<Guid> ids, CancellationToken token)
    {
        ComicPageRow[] rows = await context.ComicPages.AsTracking()
            .Where(page => page.SourceVersionId == current.SourceVersionId).ToArrayAsync(token);
        if (rows.Length != current.SourceManifest.Pages.Count) throw new ComicException(ComicErrorCode.ManifestInvalid);
        Dictionary<Guid, ComicPageRow> pages = rows.ToDictionary(page => page.Id);
        for (int index = 0; index < ids.Count; index++)
        {
            if (!pages.TryGetValue(ids[index], out ComicPageRow? page)) throw new ComicException(ComicErrorCode.OrderInvalid);
            page.DisplayOrder = index;
        }
    }

    private static async Task<ComicWriteStatus> PublishCursorAsync(MediaDesktopDbContext context,
        ComicVolumeState current, Guid snapshotId, CancellationToken token)
    {
        int count = await context.ComicSourceVersions.Where(version => version.Id == current.SourceVersionId
                && version.ComicAssetId == current.AssetId && version.SourceSha256 == current.SourceManifest.SourceSha256
                && version.OrderVersion == current.OrderVersion && version.HistoryVersion == current.HistoryVersion)
            .ExecuteUpdateAsync(setters => setters.SetProperty(version => version.CurrentOrderSnapshotId, (Guid?)snapshotId)
                .SetProperty(version => version.OrderVersion, current.OrderVersion + 1)
                .SetProperty(version => version.HistoryVersion, current.HistoryVersion + 1), token);
        return count == 1 ? ComicWriteStatus.Applied : ComicWriteStatus.VersionConflict;
    }

    public async Task<ComicWriteResult> MoveHistoryAsync(Guid assetId, Guid expectedSourceVersionId,
        string expectedSourceSha256, long expectedOrderVersion, long expectedHistoryVersion, bool redo,
        CancellationToken cancellationToken)
    {
        string sha = ComicArchiveManifest.RequireSha256(expectedSourceSha256);
        await using MediaDesktopDbContext context = await ContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await VerifyLibraryAsync(context, cancellationToken);
        ComicVolumeRow? volume = await context.ComicVolumes.AsNoTracking().Include(row => row.Asset)
            .SingleOrDefaultAsync(row => row.AssetId == assetId, cancellationToken);
        if (volume is null) return new(ComicWriteStatus.NotFound, null);
        ComicVolumeState state = await StateAsync(context, volume, cancellationToken);
        ComicWriteResult? denied = MutationGate(state, expectedSourceVersionId, sha);
        if (denied is not null) return denied;
        if (state.OrderVersion != expectedOrderVersion || state.HistoryVersion != expectedHistoryVersion
            || expectedOrderVersion == long.MaxValue || expectedHistoryVersion == long.MaxValue)
            return new(ComicWriteStatus.VersionConflict, state);
        ComicOrderSnapshotRow current = await context.ComicOrderSnapshots.AsNoTracking().SingleAsync(
            row => row.SourceVersionId == state.SourceVersionId && row.Id == state.CurrentOrderSnapshotId, cancellationToken);
        IQueryable<ComicOrderSnapshotRow> candidates = context.ComicOrderSnapshots.AsNoTracking()
            .Where(row => row.SourceVersionId == state.SourceVersionId && row.SupersededAtUtc == null);
        ComicOrderSnapshotRow? target = redo
            ? await candidates.Where(row => row.Sequence > current.Sequence).OrderBy(row => row.Sequence).FirstOrDefaultAsync(cancellationToken)
            : await candidates.Where(row => row.Sequence < current.Sequence).OrderByDescending(row => row.Sequence).FirstOrDefaultAsync(cancellationToken);
        if (target is null) return new(ComicWriteStatus.InvalidOrder, state);
        Guid[] ids = ParseOrder(target);
        if (!ComicVolumeState.IsPermutation(state.SourceManifest, ids)) throw new ComicException(ComicErrorCode.ManifestInvalid);
        await SetDisplayRowsAsync(context, state, ids, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        ComicWriteStatus status = await PublishCursorAsync(context, state, target.Id, cancellationToken);
        if (status != ComicWriteStatus.Applied) return new(status, state);
        ComicVolumeState result = await StateAsync(context, volume, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(ComicWriteStatus.Applied, result);
    }

    public async Task<IReadOnlyList<ComicOrderSnapshot>> LoadHistoryAsync(Guid assetId, Guid sourceVersionId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context = await ContextAsync(cancellationToken);
        if (!await context.ComicSourceVersions.AnyAsync(row => row.Id == sourceVersionId
            && row.ComicAssetId == assetId, cancellationToken)) throw new ComicException(ComicErrorCode.NotFound);
        ComicOrderSnapshotRow[] rows = await context.ComicOrderSnapshots.AsNoTracking()
            .Where(row => row.SourceVersionId == sourceVersionId).OrderBy(row => row.Sequence)
            .Take(HistoryLimit + 1).ToArrayAsync(cancellationToken);
        if (rows.Length > HistoryLimit) throw new ComicException(ComicErrorCode.ArchiveLimit);
        return Array.AsReadOnly(rows.Select(row => new ComicOrderSnapshot(row.Id, row.Sequence, OrderKind(row.OrderKind),
            Array.AsReadOnly(ParseOrder(row)), row.SupersededAtUtc is not null)).ToArray());
    }

    public async Task<ComicWriteResult> SaveBookmarkAsync(Guid assetId, Guid expectedSourceVersionId,
        string expectedSourceSha256, long expectedHistoryVersion, ComicBookmark bookmark, CancellationToken cancellationToken) =>
        await BookmarkAsync(assetId, expectedSourceVersionId, expectedSourceSha256, expectedHistoryVersion,
            bookmark, false, cancellationToken);

    public async Task<ComicWriteResult> RenameBookmarkAsync(Guid assetId, Guid expectedSourceVersionId,
        string expectedSourceSha256, long expectedHistoryVersion, ComicBookmark expectedBookmark,
        string label, CancellationToken cancellationToken)
    {
        string normalizedLabel = label?.Trim() ?? string.Empty;
        if (expectedBookmark.Id == Guid.Empty
            || expectedBookmark.PageId == Guid.Empty
            || !double.IsFinite(expectedBookmark.PageOffset)
            || expectedBookmark.PageOffset is < 0 or > 1
            || expectedBookmark.Label is { Length: > 256 }
            || normalizedLabel.Length == 0
            || normalizedLabel.Length > 256)
            return new(ComicWriteStatus.InvalidProgress, null);

        string sha = ComicArchiveManifest.RequireSha256(expectedSourceSha256);
        await using MediaDesktopDbContext context = await ContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await VerifyLibraryAsync(context, cancellationToken);
        ComicVolumeRow? volume = await context.ComicVolumes.AsNoTracking().Include(row => row.Asset)
            .SingleOrDefaultAsync(row => row.AssetId == assetId, cancellationToken);
        if (volume is null) return new(ComicWriteStatus.NotFound, null);
        ComicVolumeState current = await StateAsync(context, volume, cancellationToken);
        ComicWriteResult? denied = MutationGate(current, expectedSourceVersionId, sha);
        if (denied is not null) return denied;
        if (current.HistoryVersion != expectedHistoryVersion || expectedHistoryVersion == long.MaxValue)
            return new(ComicWriteStatus.VersionConflict, current);

        ComicBookmarkRow? row = await context.ComicBookmarks.AsNoTracking().SingleOrDefaultAsync(mark =>
            mark.Id == expectedBookmark.Id && mark.SourceVersionId == expectedSourceVersionId,
            cancellationToken);
        if (row is null) return new(ComicWriteStatus.NotFound, current);
        if (row.PageId != expectedBookmark.PageId
            || row.PageOffset != expectedBookmark.PageOffset
            || !StringComparer.Ordinal.Equals(row.Label, expectedBookmark.Label))
            return new(ComicWriteStatus.VersionConflict, current);

        int changed = await context.ComicSourceVersions.Where(version => version.Id == expectedSourceVersionId
                && version.ComicAssetId == assetId && version.SourceSha256 == sha
                && version.HistoryVersion == expectedHistoryVersion)
            .ExecuteUpdateAsync(setters => setters.SetProperty(version => version.HistoryVersion, expectedHistoryVersion + 1),
                cancellationToken);
        if (changed != 1) return new(ComicWriteStatus.VersionConflict, current);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        int renamed = await context.ComicBookmarks.Where(mark =>
                mark.Id == expectedBookmark.Id
                && mark.SourceVersionId == expectedSourceVersionId
                && mark.PageId == expectedBookmark.PageId
                && mark.PageOffset == expectedBookmark.PageOffset
                && mark.Label == expectedBookmark.Label)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(mark => mark.Label, normalizedLabel)
                .SetProperty(mark => mark.UpdatedAtUtc, now), cancellationToken);
        if (renamed != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(ComicWriteStatus.VersionConflict, current);
        }

        context.ChangeTracker.Clear();
        ComicVolumeState result = await StateAsync(context, volume, cancellationToken);
        if (result.HistoryVersion != expectedHistoryVersion + 1
            || result.Progress != current.Progress
            || result.OrderVersion != current.OrderVersion
            || !result.DisplayPageIds.SequenceEqual(current.DisplayPageIds))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(ComicWriteStatus.VersionConflict, current);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(ComicWriteStatus.Applied, result);
    }

    public async Task<ComicWriteResult> DeleteBookmarkAsync(Guid assetId, Guid expectedSourceVersionId,
        string expectedSourceSha256, long expectedHistoryVersion, Guid bookmarkId, CancellationToken cancellationToken) =>
        await BookmarkAsync(assetId, expectedSourceVersionId, expectedSourceSha256, expectedHistoryVersion,
            new(bookmarkId, Guid.Empty, 0, null), true, cancellationToken);

    private async Task<ComicWriteResult> BookmarkAsync(Guid assetId, Guid sourceVersionId, string expectedSha,
        long historyVersion, ComicBookmark bookmark, bool delete, CancellationToken token)
    {
        string sha = ComicArchiveManifest.RequireSha256(expectedSha);
        await using MediaDesktopDbContext context = await ContextAsync(token);
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        await VerifyLibraryAsync(context, token);
        ComicVolumeRow? volume = await context.ComicVolumes.AsNoTracking().Include(row => row.Asset)
            .SingleOrDefaultAsync(row => row.AssetId == assetId, token);
        if (volume is null) return new(ComicWriteStatus.NotFound, null);
        ComicVolumeState current = await StateAsync(context, volume, token);
        ComicWriteResult? denied = MutationGate(current, sourceVersionId, sha);
        if (denied is not null) return denied;
        if (current.HistoryVersion != historyVersion || historyVersion == long.MaxValue)
            return new(ComicWriteStatus.VersionConflict, current);
        ComicBookmarkRow? row = await context.ComicBookmarks.SingleOrDefaultAsync(mark => mark.Id == bookmark.Id, token);
        if (row is not null && row.SourceVersionId != sourceVersionId) return new(ComicWriteStatus.InvalidDecision, current);
        if (delete && row is null) return new(ComicWriteStatus.NotFound, current);
        if (!delete && (!current.DisplayPageIds.Contains(bookmark.PageId) || !double.IsFinite(bookmark.PageOffset)
            || bookmark.PageOffset is < 0 or > 1 || bookmark.Label?.Length > 256))
            return new(ComicWriteStatus.InvalidProgress, current);
        if (!delete && row is null && current.Bookmarks.Count >= BookmarkLimit) return new(ComicWriteStatus.HistoryLimit, current);
        int changed = await context.ComicSourceVersions.Where(version => version.Id == sourceVersionId
                && version.ComicAssetId == assetId && version.SourceSha256 == sha && version.HistoryVersion == historyVersion)
            .ExecuteUpdateAsync(setters => setters.SetProperty(version => version.HistoryVersion, historyVersion + 1), token);
        if (changed != 1) return new(ComicWriteStatus.VersionConflict, current);
        if (delete) context.ComicBookmarks.Remove(row!);
        else
        {
            if (row is null)
            {
                row = new ComicBookmarkRow { Id = bookmark.Id == Guid.Empty ? Guid.NewGuid() : bookmark.Id,
                    SourceVersionId = sourceVersionId, PageId = bookmark.PageId, CreatedAtUtc = DateTimeOffset.UtcNow };
                context.ComicBookmarks.Add(row);
            }
            row.PageId = bookmark.PageId; row.PageOffset = bookmark.PageOffset; row.Label = bookmark.Label;
            row.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }
        await context.SaveChangesAsync(token);
        ComicVolumeState result = await StateAsync(context, volume, token);
        await transaction.CommitAsync(token);
        return new(ComicWriteStatus.Applied, result);
    }
}
