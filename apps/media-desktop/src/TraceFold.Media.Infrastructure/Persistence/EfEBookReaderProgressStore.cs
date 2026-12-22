using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed class EfEBookReaderProgressStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory)
    : IEBookReaderProgressStore
{
    private readonly IDbContextFactory<MediaDesktopDbContext>
        _contextFactory = contextFactory
        ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public async Task<EBookReaderProgress?> GetAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        CancellationToken cancellationToken)
    {
        if (!IsValidIdentity(
                assetId,
                sourceLength,
                sourceSha256,
                format))
        {
            return null;
        }

        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        string normalizedSha = sourceSha256.ToUpperInvariant();
        var bound = await (
                from progress in context.EBookReaderProgress.AsNoTracking()
                join asset in context.MediaAssets.AsNoTracking()
                    on progress.AssetId equals asset.Id
                where asset.Id == assetId
                    && asset.MediaKind == MediaKind.EBook
                    && asset.Size == sourceLength
                    && asset.Sha256 == normalizedSha
                    && asset.LifecycleState ==
                        LibraryLifecycleState.Active
                    && progress.SourceLength == sourceLength
                    && progress.SourceSha256 == normalizedSha
                    && progress.Format == format
                select new
                {
                    Progress = progress,
                    asset.ActualFilename
                })
            .SingleOrDefaultAsync(cancellationToken);
        if (bound is null
            || !Path.GetExtension(bound.ActualFilename).Equals(
                EBookReaderLimits.RequiredExtension(format),
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return ToContract(bound.Progress);
    }

    public async Task<EBookReaderProgressSaveResult> SaveAsync(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        int positionIndex0,
        int positionCount,
        CancellationToken cancellationToken)
    {
        if (!IsValidIdentity(
                assetId,
                sourceLength,
                sourceSha256,
                format)
            || positionCount <= 0
            || positionIndex0 < 0
            || positionIndex0 >= positionCount)
        {
            return Unavailable();
        }

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using MediaDesktopDbContext context =
                await _contextFactory.CreateDbContextAsync(
                    cancellationToken);
            await using IDbContextTransaction transaction =
                await context.Database.BeginTransactionAsync(
                    cancellationToken);
            if (!await IsBoundAssetAsync(
                    context,
                    assetId,
                    sourceLength,
                    sourceSha256,
                    format,
                    cancellationToken))
            {
                return Unavailable();
            }

            string normalizedSha = sourceSha256.ToUpperInvariant();
            EBookReaderProgressRow? row =
                await context.EBookReaderProgress.SingleOrDefaultAsync(
                    item =>
                        item.AssetId == assetId
                        && item.SourceLength == sourceLength
                        && item.SourceSha256 == normalizedSha
                        && item.Format == format,
                    cancellationToken);
            if (row is not null
                && row.PositionIndex0 == positionIndex0
                && row.PositionCount == positionCount)
            {
                return new EBookReaderProgressSaveResult(
                    EBookReaderProgressSaveStatus.Unchanged,
                    ToContract(row));
            }

            DateTimeOffset updatedAtUtc = DateTimeOffset.UtcNow;
            if (row is null)
            {
                row = new EBookReaderProgressRow
                {
                    Id = Guid.NewGuid(),
                    AssetId = assetId,
                    SourceLength = sourceLength,
                    SourceSha256 = normalizedSha,
                    Format = format,
                    PositionIndex0 = positionIndex0,
                    PositionCount = positionCount,
                    UpdatedAtUtc = updatedAtUtc,
                    UpdatedAtUtcTicks = updatedAtUtc.UtcTicks
                };
                context.EBookReaderProgress.Add(row);
            }
            else
            {
                row.PositionIndex0 = positionIndex0;
                row.PositionCount = positionCount;
                row.UpdatedAtUtc = updatedAtUtc;
                row.UpdatedAtUtcTicks = updatedAtUtc.UtcTicks;
            }

            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new EBookReaderProgressSaveResult(
                EBookReaderProgressSaveStatus.Saved,
                ToContract(row));
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static async Task<bool> IsBoundAssetAsync(
        MediaDesktopDbContext context,
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format,
        CancellationToken cancellationToken)
    {
        MediaAssetRow? asset = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == assetId,
                cancellationToken);
        return asset is not null
            && asset.MediaKind == MediaKind.EBook
            && asset.Size == sourceLength
            && asset.LifecycleState == LibraryLifecycleState.Active
            && StringComparer.OrdinalIgnoreCase.Equals(
                asset.Sha256,
                sourceSha256)
            && Path.GetExtension(asset.ActualFilename).Equals(
                EBookReaderLimits.RequiredExtension(format),
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidIdentity(
        Guid assetId,
        long sourceLength,
        string sourceSha256,
        EBookFormat format) =>
        assetId != Guid.Empty
        && sourceLength > 0
        && Enum.IsDefined(format)
        && sourceSha256 is { Length: 64 }
        && sourceSha256.All(Uri.IsHexDigit);

    private static EBookReaderProgress ToContract(
        EBookReaderProgressRow row) =>
        new(
            row.PositionIndex0,
            row.PositionCount,
            row.UpdatedAtUtc);

    private static EBookReaderProgressSaveResult Unavailable() =>
        new(EBookReaderProgressSaveStatus.Unavailable, null);
}
