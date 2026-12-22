using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed partial class EfLibraryQueryStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory) : ILibraryQueryStore
{
    public async Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
        LibraryQuery query,
        CancellationToken cancellationToken) =>
        await SearchAsync(
            query,
            query.LifecycleState,
            cancellationToken);

    private async Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
        LibraryQuery query,
        LibraryLifecycleState lifecycleState,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!Enum.IsDefined(lifecycleState))
        {
            throw new ArgumentOutOfRangeException(
                nameof(lifecycleState));
        }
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
        IQueryable<MediaAssetRow> rows =
            BuildRows(context, query, lifecycleState);
        IQueryable<MediaAssetRow> ordered =
            ApplyLibrarySort(rows, query);
        return await ProjectCardsAsync(
            context,
            ordered,
            cancellationToken);
    }

    public async Task<LibraryAssetDetailsDto?> GetDetailsAsync(
        Guid assetId,
        CancellationToken cancellationToken) =>
        await GetDetailsAsync(
            assetId,
            LibraryLifecycleState.Active,
            cancellationToken);

    public async Task<IReadOnlyList<LibraryAudioQueueMetadataDto>>
        GetAudioQueueMetadataAsync(
            IReadOnlyCollection<Guid> assetIds,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        Guid[] requested = assetIds
            .Distinct()
            .ToArray();
        if (requested.Length == 0
            || requested.Length
                > LibraryAudioQueueMetadataLimits.MaximumEntries
            || requested.Any(id => id == Guid.Empty))
        {
            throw new ArgumentException(
                "library.invalid_audio_queue_metadata_request",
                nameof(assetIds));
        }

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);
        var rows = await context.MediaAssets
            .AsNoTracking()
            .Where(row =>
                row.MediaKind == MediaKind.Audio
                && requested.Contains(row.Id))
            .Select(row => new
            {
                row.Id,
                row.MetadataVersion,
                DisplayName =
                    row.DisplayName ?? row.ActualFilename,
                Artist = row.AudioMetadata == null
                    ? null
                    : row.AudioMetadata.ArtistOrigin
                        == AudioMetadataOrigin.Unknown
                        ? null
                        : row.AudioMetadata.Artist,
                Album = row.AudioMetadata == null
                    ? null
                    : row.AudioMetadata.AlbumOrigin
                        == AudioMetadataOrigin.Unknown
                        ? null
                        : row.AudioMetadata.Album,
                SongTitle = row.AudioMetadata == null
                    ? null
                    : row.AudioMetadata.Title,
                SongTitleOrigin = row.AudioMetadata == null
                    ? AudioMetadataOrigin.Unknown
                    : row.AudioMetadata.TitleOrigin,
                SongTitleHasNul = row.AudioMetadata != null
                    && row.AudioMetadata.Title != null
                    && SqliteTextFunctions.Instr(
                        row.AudioMetadata.Title,
                        SqliteTextFunctions.Char(0)) > 0,
                DurationTicks = row.AudioMetadata == null
                    ? null
                    : row.AudioMetadata.DurationTicks,
                IsAvailable =
                    row.LifecycleState
                        == LibraryLifecycleState.Active
            })
            .ToListAsync(cancellationToken);
        return rows
            .Select(row => new LibraryAudioQueueMetadataDto(
                row.Id,
                row.MetadataVersion,
                row.DisplayName,
                row.Artist,
                row.Album,
                row.IsAvailable,
                row.SongTitleHasNul
                    ? null
                    : AudioTagMetadata.CreateTitle(
                        row.SongTitle,
                        row.SongTitleOrigin)?.Value,
                Duration: row.DurationTicks is long ticks
                    && ticks > 0
                        ? TimeSpan.FromTicks(ticks)
                        : null))
            .OrderBy(row => row.AssetId)
            .ToArray();
    }

    public async Task<IReadOnlyList<LibraryAssetDto>>
        GetAudioAlbumTracksAsync(
            LibraryAudioAlbumQuery query,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        await PrepareAlbumTrackSortFunctionAsync(
            context,
            cancellationToken);
        IQueryable<MediaAssetRow> rows = context.MediaAssets
            .AsNoTracking()
            .Where(row =>
                row.MediaKind == MediaKind.Audio
                && row.LifecycleState == LibraryLifecycleState.Active
                && row.AudioMetadata != null
                && row.AudioMetadata.Album != null
                && row.AudioMetadata.AlbumOrigin
                    != AudioMetadataOrigin.Unknown
                && row.AudioMetadata.AlbumArtist != null
                && row.AudioMetadata.AlbumArtistOrigin
                    != AudioMetadataOrigin.Unknown
                && EF.Functions.Collate(
                    row.AudioMetadata.Album,
                    "NOCASE")
                    == EF.Functions.Collate(
                        query.Album,
                        "NOCASE")
                && EF.Functions.Collate(
                    row.AudioMetadata.AlbumArtist,
                    "NOCASE")
                    == EF.Functions.Collate(
                        query.AlbumArtist,
                        "NOCASE"));
        IQueryable<MediaAssetRow> ordered =
            ApplyAlbumTrackSort(
                rows,
                LibrarySortDirection.Ascending);
        return await ProjectCardsAsync(
            context,
            ordered,
            cancellationToken);
    }

    private async Task<LibraryAssetDetailsDto?> GetDetailsAsync(
        Guid assetId,
        LibraryLifecycleState lifecycleState,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        MediaAssetRow? row = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                asset => asset.Id == assetId
                    && asset.LifecycleState == lifecycleState,
                cancellationToken);
        if (row is null)
        {
            return null;
        }

        var metadataStore = new EfMetadataStore(contextFactory);
        MetadataDocument? metadata = await metadataStore.LoadAsync(
            new MetadataOwner(MetadataOwnerKind.MediaAsset, assetId),
            cancellationToken);
        if (metadata is null)
        {
            return null;
        }

        AudioMetadataRow? audioRow = await context.AudioMetadata
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.MediaAssetId == assetId,
                cancellationToken);
        LibraryAssetEntryKind entryKind =
            row.MediaKind == MediaKind.Software
                ? LibraryAssetEntryKind.SoftwarePackage
                : await context.ComicVolumes
                    .AsNoTracking()
                    .AnyAsync(
                        volume => volume.AssetId == row.Id
                            && volume.ActiveSourceVersion != null
                            && volume.ActiveSourceVersion.SourceKind
                                == nameof(ComicSourceKind.ImageDirectory),
                        cancellationToken)
                        ? LibraryAssetEntryKind.ImageDirectory
                        : LibraryAssetEntryKind.File;
        LibraryFavoriteRow? favorite = await context.LibraryFavorites
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.AssetId == row.Id,
                cancellationToken);
        var card = new LibraryAssetDto(
            row.Id,
            row.ActualFilename,
            row.DisplayName ?? row.ActualFilename,
            row.MediaKind,
            row.CreatedAtUtc,
            row.MetadataVersion,
            row.DisplayName is not null,
            row.RelativePath,
            null,
            entryKind,
            row.LifecycleVersion,
            row.LifecycleState,
            row.StorageRoot,
            favorite?.IsFavorite ?? false,
            favorite?.FavoriteVersion ?? 0,
            audioRow is null ? null : ToAudioMetadata(audioRow));
        return new LibraryAssetDetailsDto(
            card,
            metadata,
            row.Size,
            row.Sha256,
            audioRow is null ? null : ToAudioMetadata(audioRow));
    }

    public async Task<LibraryMetadataOnlyDetailsDto?>
        GetMetadataOnlyDetailsAsync(
            LibraryMetadataOnlyDetailsRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.AssetId == Guid.Empty
            || request.ExpectedLifecycleVersion <= 0
            || request.ExpectedLifecycleState
                is not (LibraryLifecycleState.Archived
                    or LibraryLifecycleState.Removed))
        {
            throw new ArgumentException(
                "library.invalid_metadata_only_details_request",
                nameof(request));
        }

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);
        MediaAssetRow? row = await context.MediaAssets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                asset => asset.Id == request.AssetId
                    && asset.LifecycleState
                        == request.ExpectedLifecycleState
                    && asset.LifecycleVersion
                        == request.ExpectedLifecycleVersion,
                cancellationToken);
        if (row is null)
        {
            return null;
        }

        var metadataStore = new EfMetadataStore(contextFactory);
        MetadataDocument? metadata = await metadataStore.LoadAsync(
            new MetadataOwner(
                MetadataOwnerKind.MediaAsset,
                row.Id),
            cancellationToken);
        if (metadata is null)
        {
            return null;
        }
        if (metadata.Version != row.MetadataVersion)
        {
            return null;
        }
        if (!await context.MediaAssets
                .AsNoTracking()
                .AnyAsync(
                    asset => asset.Id == request.AssetId
                        && asset.LifecycleState
                            == request.ExpectedLifecycleState
                        && asset.LifecycleVersion
                            == request.ExpectedLifecycleVersion,
                    cancellationToken))
        {
            return null;
        }

        return new(
            row.Id,
            row.ActualFilename,
            row.DisplayName ?? row.ActualFilename,
            row.MediaKind,
            row.CreatedAtUtc,
            row.MetadataVersion,
            row.LifecycleState,
            row.LifecycleVersion,
            metadata,
            row.Size,
            row.Sha256);
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static AudioTechnicalMetadata ToAudioMetadata(AudioMetadataRow row) =>
        new(
            ToTag(row.Album, row.AlbumOrigin),
            ToTag(row.AlbumArtist, row.AlbumArtistOrigin),
            ToTag(row.Artist, row.ArtistOrigin),
            ToTag(row.Track, row.TrackOrigin),
            ToTag(row.Disc, row.DiscOrigin),
            ToTag(row.Year, row.YearOrigin),
            row.DurationTicks is long durationTicks
                ? TimeSpan.FromTicks(durationTicks)
                : null,
            row.Bitrate,
            row.CodecName,
            row.SampleRate,
            row.Channels,
            ToTitleTag(row.Title, row.TitleOrigin));

    private static AudioTagMetadata? ToTag(
        string? value,
        AudioMetadataOrigin origin) =>
        string.IsNullOrWhiteSpace(value)
            || origin == AudioMetadataOrigin.Unknown
                ? null
                : new AudioTagMetadata(value, origin);

    private static AudioTagMetadata? ToTitleTag(
        string? value,
        AudioMetadataOrigin origin) =>
        AudioTagMetadata.CreateTitle(value, origin);

    private static IQueryable<MediaAssetRow> ApplyLibrarySort(
        IQueryable<MediaAssetRow> rows,
        LibraryQuery query)
    {
        if (query.SortField == LibrarySortField.AlbumTrack)
        {
            return ApplyAlbumTrackSort(
                rows,
                query.SortDirection);
        }

        IOrderedQueryable<MediaAssetRow> ordered =
            (query.SortField, query.SortDirection) switch
        {
            (LibrarySortField.CreatedAt, LibrarySortDirection.Ascending) =>
                rows.OrderBy(row => row.CreatedAtUtc.ToString()),
            (LibrarySortField.CreatedAt, LibrarySortDirection.Descending) =>
                rows.OrderByDescending(row => row.CreatedAtUtc.ToString()),
            (LibrarySortField.DisplayName, LibrarySortDirection.Ascending) =>
                rows.OrderBy(row => EF.Functions.Collate(
                    row.DisplayName ?? row.ActualFilename,
                    "NOCASE")),
            (LibrarySortField.DisplayName, LibrarySortDirection.Descending) =>
                rows.OrderByDescending(row => EF.Functions.Collate(
                    row.DisplayName ?? row.ActualFilename,
                    "NOCASE")),
            (LibrarySortField.ActualFilename, LibrarySortDirection.Ascending) =>
                rows.OrderBy(row => EF.Functions.Collate(
                    row.ActualFilename,
                    "NOCASE")),
            (LibrarySortField.ActualFilename, LibrarySortDirection.Descending) =>
                rows.OrderByDescending(row => EF.Functions.Collate(
                    row.ActualFilename,
                    "NOCASE")),
            (LibrarySortField.MediaKind, LibrarySortDirection.Ascending) =>
                rows.OrderBy(row => row.MediaKind),
            (LibrarySortField.MediaKind, LibrarySortDirection.Descending) =>
                rows.OrderByDescending(row => row.MediaKind),
            _ => throw new ArgumentOutOfRangeException(nameof(query))
        };
        return ordered
            .ThenBy(row => EF.Functions.Collate(
                row.ActualFilename,
                "NOCASE"))
            .ThenBy(row => row.Id);
    }

    private static IQueryable<MediaAssetRow> ApplyAlbumTrackSort(
        IQueryable<MediaAssetRow> rows,
        LibrarySortDirection direction)
    {
        var enriched = rows.Select(row => new
        {
            Row = row,
            row.AudioMetadata,
            HasKnownAlbum =
                row.MediaKind == MediaKind.Audio
                && row.AudioMetadata != null
                && row.AudioMetadata.Album != null
                && row.AudioMetadata.AlbumOrigin
                    != AudioMetadataOrigin.Unknown
                && row.AudioMetadata.AlbumArtist != null
                && row.AudioMetadata.AlbumArtistOrigin
                    != AudioMetadataOrigin.Unknown,
            DiscOrdinal =
                row.MediaKind == MediaKind.Audio
                && row.AudioMetadata != null
                && row.AudioMetadata.Disc != null
                && row.AudioMetadata.DiscOrigin
                    != AudioMetadataOrigin.Unknown
                    ? AlbumTrackSortSqlite.ParseOrdinal(
                        row.AudioMetadata.Disc)
                    : null,
            TrackOrdinal =
                row.MediaKind == MediaKind.Audio
                && row.AudioMetadata != null
                && row.AudioMetadata.Track != null
                && row.AudioMetadata.TrackOrigin
                    != AudioMetadataOrigin.Unknown
                    ? AlbumTrackSortSqlite.ParseOrdinal(
                        row.AudioMetadata.Track)
                    : null
        });

        if (direction == LibrarySortDirection.Ascending)
        {
            return enriched
                .OrderBy(row => row.HasKnownAlbum ? 0 : 1)
                .ThenBy(row => row.HasKnownAlbum
                    ? EF.Functions.Collate(
                        row.AudioMetadata!.AlbumArtist,
                        "NOCASE")
                    : row.Row.Id.ToString())
                .ThenBy(row => row.HasKnownAlbum
                    ? EF.Functions.Collate(
                        row.AudioMetadata!.Album,
                        "NOCASE")
                    : row.Row.Id.ToString())
                .ThenBy(row => row.DiscOrdinal.HasValue ? 0 : 1)
                .ThenBy(row => row.DiscOrdinal)
                .ThenBy(row => row.TrackOrdinal.HasValue ? 0 : 1)
                .ThenBy(row => row.TrackOrdinal)
                .ThenBy(row => EF.Functions.Collate(
                    row.Row.ActualFilename,
                    "NOCASE"))
                .ThenBy(row => row.Row.Id)
                .Select(row => row.Row);
        }

        if (direction == LibrarySortDirection.Descending)
        {
            return enriched
                .OrderBy(row => row.HasKnownAlbum ? 0 : 1)
                .ThenByDescending(row => row.HasKnownAlbum
                    ? EF.Functions.Collate(
                        row.AudioMetadata!.AlbumArtist,
                        "NOCASE")
                    : row.Row.Id.ToString())
                .ThenByDescending(row => row.HasKnownAlbum
                    ? EF.Functions.Collate(
                        row.AudioMetadata!.Album,
                        "NOCASE")
                    : row.Row.Id.ToString())
                .ThenBy(row => row.DiscOrdinal.HasValue ? 0 : 1)
                .ThenByDescending(row => row.DiscOrdinal)
                .ThenBy(row => row.TrackOrdinal.HasValue ? 0 : 1)
                .ThenByDescending(row => row.TrackOrdinal)
                .ThenBy(row => EF.Functions.Collate(
                    row.Row.ActualFilename,
                    "NOCASE"))
                .ThenBy(row => row.Row.Id)
                .Select(row => row.Row);
        }

        throw new ArgumentOutOfRangeException(nameof(direction));
    }

    private static async Task PrepareSortFunctionsAsync(
        MediaDesktopDbContext context,
        LibraryQuery query,
        CancellationToken cancellationToken)
    {
        if (query.SortField != LibrarySortField.AlbumTrack)
        {
            return;
        }

        await PrepareAlbumTrackSortFunctionAsync(
            context,
            cancellationToken);
    }

    private static async Task
        PrepareAlbumTrackSortFunctionAsync(
        MediaDesktopDbContext context,
        CancellationToken cancellationToken)
    {
        await context.Database.OpenConnectionAsync(
            cancellationToken);
        if (context.Database.GetDbConnection()
            is not SqliteConnection connection)
        {
            throw new InvalidOperationException(
                "library.album_track_sort_requires_sqlite");
        }

        connection.CreateFunction<string?, long?>(
            AlbumTrackSortSqlite.FunctionName,
            AlbumTrackSortSqlite.ParseOrdinal,
            isDeterministic: true);
    }

    private static async Task PrepareTitleSearchFunctionAsync(
        MediaDesktopDbContext context,
        LibraryQuery query,
        CancellationToken cancellationToken)
    {
        if (query.SearchText is null
            || query.SearchScope
                != LibrarySearchScope.NamesAndMusicTags)
        {
            return;
        }

        await context.Database.OpenConnectionAsync(
            cancellationToken);
        if (context.Database.GetDbConnection()
            is not SqliteConnection connection)
        {
            throw new InvalidOperationException(
                "library.audio_title_search_requires_sqlite");
        }

        connection.CreateFunction<string?, long?>(
            AudioTitleSearchSqlite.FunctionName,
            AudioTitleSearchSqlite.IsSearchable,
            isDeterministic: true);
    }
}
