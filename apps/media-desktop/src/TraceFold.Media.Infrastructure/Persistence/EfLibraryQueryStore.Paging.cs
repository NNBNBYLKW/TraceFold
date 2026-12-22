using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed partial class EfLibraryQueryStore : ILibraryPagedQueryStore
{
    public async Task<LibraryQueryBatch> SearchBatchAsync(
        LibraryQuery query,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (limit is < 1 or > 512)
            throw new ArgumentOutOfRangeException(nameof(limit));

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await PrepareSortFunctionsAsync(
            context,
            query,
            cancellationToken);
        await PrepareTitleSearchFunctionAsync(
            context,
            query,
            cancellationToken);
        IQueryable<MediaAssetRow> rows = BuildRows(
            context,
            query,
            query.LifecycleState);
        IQueryable<MediaAssetRow> ordered =
            ApplyLibrarySort(rows, query);
        LibraryAssetDto[] projected = await ProjectCardsAsync(
            context,
            ordered.Skip(offset).Take(checked(limit + 1)),
            cancellationToken);
        bool hasMore = projected.Length > limit;
        LibraryAssetDto[] page = hasMore
            ? projected[..limit]
            : projected;
        return new(
            page,
            hasMore,
            checked(offset + page.Length));
    }

    private static IQueryable<MediaAssetRow> BuildRows(
        MediaDesktopDbContext context,
        LibraryQuery query,
        LibraryLifecycleState lifecycleState)
    {
        IQueryable<MediaAssetRow> rows = context.MediaAssets
            .AsNoTracking()
            .Where(row => row.LifecycleState == lifecycleState);
        if (query.SearchText is not null)
        {
            string pattern = $"%{EscapeLike(query.SearchText)}%";
            bool includeMusicTags =
                query.SearchScope == LibrarySearchScope.NamesAndMusicTags;
            rows = rows.Where(row =>
                EF.Functions.Like(
                    row.ActualFilename,
                    pattern,
                    "\\")
                || row.DisplayName != null
                    && EF.Functions.Like(
                        row.DisplayName,
                        pattern,
                        "\\")
                || includeMusicTags
                    && row.MediaKind == MediaKind.Audio
                    && context.AudioMetadata.Any(metadata =>
                        metadata.MediaAssetId == row.Id
                        && (metadata.Artist != null
                                && metadata.ArtistOrigin
                                    != AudioMetadataOrigin.Unknown
                                && EF.Functions.Like(
                                    metadata.Artist,
                                    pattern,
                                    "\\")
                            || metadata.Album != null
                                && metadata.AlbumOrigin
                                    != AudioMetadataOrigin.Unknown
                                && EF.Functions.Like(
                                    metadata.Album,
                                    pattern,
                                    "\\")
                            || metadata.AlbumArtist != null
                                && metadata.AlbumArtistOrigin
                                    != AudioMetadataOrigin.Unknown
                                && EF.Functions.Like(
                                    metadata.AlbumArtist,
                                    pattern,
                                    "\\")
                            || metadata.Title != null
                                && (metadata.TitleOrigin
                                        == AudioMetadataOrigin.FfprobeStreamTags
                                    || metadata.TitleOrigin
                                        == AudioMetadataOrigin.FfprobeFormatTags)
                                && AudioTitleSearchSqlite.IsSearchable(
                                    metadata.Title) == 1
                                && SqliteTextFunctions.Instr(
                                    metadata.Title,
                                    SqliteTextFunctions.Char(0)) == 0
                                && EF.Functions.Like(
                                    metadata.Title,
                                    pattern,
                                    "\\"))));
        }

        rows = query.Media switch
        {
            LibraryMediaFilter.All => rows,
            LibraryMediaFilter.Image => rows.Where(
                row => row.MediaKind == MediaKind.Image),
            LibraryMediaFilter.Video => rows.Where(
                row => row.MediaKind == MediaKind.Video),
            LibraryMediaFilter.Comic => rows.Where(
                row => row.MediaKind == MediaKind.Comic),
            LibraryMediaFilter.Audio => rows.Where(
                row => row.MediaKind == MediaKind.Audio),
            LibraryMediaFilter.Software => rows.Where(
                row => row.MediaKind == MediaKind.Software
                    && row.StorageRoot == LibraryStorageRoot.Software),
            LibraryMediaFilter.EBook => rows.Where(
                row => row.MediaKind == MediaKind.EBook),
            _ => throw new ArgumentOutOfRangeException(nameof(query))
        };
        rows = query.FavoriteFilter switch
        {
            LibraryFavoriteFilter.All => rows,
            LibraryFavoriteFilter.OnlyFavorites => rows.Where(
                asset => context.LibraryFavorites.Any(favorite =>
                    favorite.AssetId == asset.Id
                    && favorite.IsFavorite)),
            _ => throw new ArgumentOutOfRangeException(nameof(query))
        };
        foreach (Guid authorId in query.AuthorIds)
        {
            Guid captured = authorId;
            rows = rows.Where(asset =>
                asset.Authors.Any(link =>
                    link.AuthorId == captured));
        }
        foreach (Guid tagId in query.TagIds)
        {
            Guid captured = tagId;
            rows = rows.Where(asset =>
                asset.Tags.Any(link => link.TagId == captured));
        }
        if (query.SeriesId.HasValue)
        {
            Guid seriesId = query.SeriesId.Value;
            rows = rows.Where(asset => asset.SeriesId == seriesId);
        }
        if (query.MissingAuthors)
            rows = rows.Where(asset => !asset.Authors.Any());
        if (query.MissingSeries)
            rows = rows.Where(asset => asset.SeriesId == null);
        if (query.MissingTags)
            rows = rows.Where(asset => !asset.Tags.Any());
        rows = query.ReadingProgress switch
        {
            LibraryReadingProgressFilter.All => rows,
            LibraryReadingProgressFilter.InProgress =>
                rows.WhereInProgressComic(context),
            LibraryReadingProgressFilter.HasSavedPosition =>
                rows.WhereInProgressComic(context)
                    .Concat(rows.WhereInProgressEBook(context)),
            _ => throw new ArgumentOutOfRangeException(nameof(query))
        };
        return query.DisplayName switch
        {
            LibraryDisplayNameFilter.All => rows,
            LibraryDisplayNameFilter.Customized => rows.Where(
                asset => asset.DisplayName != null),
            LibraryDisplayNameFilter.ActualFilename => rows.Where(
                asset => asset.DisplayName == null),
            _ => throw new ArgumentOutOfRangeException(nameof(query))
        };
    }

    private static async Task<LibraryAssetDto[]> ProjectCardsAsync(
        MediaDesktopDbContext context,
        IQueryable<MediaAssetRow> ordered,
        CancellationToken cancellationToken)
    {
        LibraryAssetDto[] cards = await ordered
            .Select(row => new LibraryAssetDto(
                row.Id,
                row.ActualFilename,
                row.DisplayName ?? row.ActualFilename,
                row.MediaKind,
                row.CreatedAtUtc,
                row.MetadataVersion,
                row.DisplayName != null,
                row.RelativePath,
                null,
                row.MediaKind == MediaKind.Software
                    ? LibraryAssetEntryKind.SoftwarePackage
                    : LibraryAssetEntryKind.File,
                row.LifecycleVersion,
                row.LifecycleState,
                row.StorageRoot,
                context.LibraryFavorites
                    .Where(favorite => favorite.AssetId == row.Id)
                    .Select(favorite => (bool?)favorite.IsFavorite)
                    .FirstOrDefault() ?? false,
                context.LibraryFavorites
                    .Where(favorite => favorite.AssetId == row.Id)
                    .Select(favorite => (long?)favorite.FavoriteVersion)
                    .FirstOrDefault() ?? 0))
            .ToArrayAsync(cancellationToken);
        Guid[] comicIds = cards
            .Where(card => card.MediaKind == MediaKind.Comic)
            .Select(card => card.Id)
            .ToArray();
        HashSet<Guid> directoryAssets = comicIds.Length == 0
            ? new HashSet<Guid>()
            : (await context.ComicVolumes
                .AsNoTracking()
                .Where(volume =>
                    comicIds.Contains(volume.AssetId)
                    && volume.ActiveSourceVersion != null
                    && volume.ActiveSourceVersion.SourceKind
                        == nameof(ComicSourceKind.ImageDirectory))
                .Select(volume => volume.AssetId)
                .ToArrayAsync(cancellationToken))
                .ToHashSet();
        cards = cards
            .Select(card => directoryAssets.Contains(card.Id)
                ? card with
                {
                    EntryKind = LibraryAssetEntryKind.ImageDirectory
                }
                : card)
            .ToArray();
        Guid[] audioIds = cards
            .Where(card => card.MediaKind == MediaKind.Audio)
            .Select(card => card.Id)
            .ToArray();
        if (audioIds.Length == 0)
            return cards;

        Dictionary<Guid, AudioMetadataRow> audioRows =
            await context.AudioMetadata
                .AsNoTracking()
                .Where(row => audioIds.Contains(row.MediaAssetId))
                .ToDictionaryAsync(
                    row => row.MediaAssetId,
                    cancellationToken);
        return cards
            .Select(card => audioRows.TryGetValue(
                    card.Id,
                    out AudioMetadataRow? metadata)
                ? card with
                {
                    AudioMetadata = ToAudioMetadata(metadata)
                }
                : card)
            .ToArray();
    }
}
