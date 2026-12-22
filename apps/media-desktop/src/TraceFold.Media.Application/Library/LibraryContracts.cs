using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Application.Library;

public enum LibraryMediaFilter
{
    All = 0,
    Image = 1,
    Video = 2,
    Comic = 3,
    Audio = 4,
    Software = 5,
    EBook = 6
}

public enum LibraryDisplayNameFilter
{
    All,
    Customized,
    ActualFilename
}

public enum LibraryReadingProgressFilter
{
    All,
    InProgress,
    HasSavedPosition
}

public static class LibraryReadingProgressFilterFacts
{
    public static bool IsResumeFilter(
        this LibraryReadingProgressFilter filter) =>
        filter is LibraryReadingProgressFilter.InProgress
            or LibraryReadingProgressFilter.HasSavedPosition;
}

public enum LibraryFavoriteFilter
{
    All,
    OnlyFavorites
}

public enum LibrarySearchScope
{
    Names = 0,
    NamesAndMusicTags = 1
}

public enum LibrarySortField
{
    CreatedAt,
    DisplayName,
    ActualFilename,
    MediaKind,
    AlbumTrack
}

public enum LibrarySortDirection
{
    Ascending,
    Descending
}

public enum LibraryAssetEntryKind
{
    File,
    ImageDirectory,
    SoftwarePackage
}

/// <summary>Storage role observation, never a path/grant. Existing rows/callers default to Library.</summary>
public enum LibraryStorageRoot { Library = 0, Software = 1 }

public sealed record LibraryQuery(
    string? SearchText,
    LibraryMediaFilter Media,
    IReadOnlyList<Guid> AuthorIds,
    Guid? SeriesId,
    IReadOnlyList<Guid> TagIds,
    bool MissingAuthors,
    bool MissingSeries,
    bool MissingTags,
    LibraryDisplayNameFilter DisplayName,
    LibrarySortField SortField,
    LibrarySortDirection SortDirection,
    LibraryLifecycleState LifecycleState = LibraryLifecycleState.Active,
    LibraryReadingProgressFilter ReadingProgress =
        LibraryReadingProgressFilter.All,
    LibraryFavoriteFilter FavoriteFilter =
        LibraryFavoriteFilter.All,
    LibrarySearchScope SearchScope = LibrarySearchScope.Names)
{
    public static LibraryQuery Default { get; } = Create(
        null,
        LibraryMediaFilter.All,
        [],
        null,
        [],
        false,
        false,
        false,
        LibraryDisplayNameFilter.All,
        LibrarySortField.CreatedAt,
        LibrarySortDirection.Descending);

    public static LibraryQuery Create(
        string? searchText,
        LibraryMediaFilter media,
        IReadOnlyList<Guid> authorIds,
        Guid? seriesId,
        IReadOnlyList<Guid> tagIds,
        bool missingAuthors,
        bool missingSeries,
        bool missingTags,
        LibraryDisplayNameFilter displayName,
        LibrarySortField sortField,
        LibrarySortDirection sortDirection,
        LibraryLifecycleState lifecycleState = LibraryLifecycleState.Active,
        LibraryReadingProgressFilter readingProgress =
            LibraryReadingProgressFilter.All,
        LibraryFavoriteFilter favoriteFilter =
            LibraryFavoriteFilter.All,
        LibrarySearchScope searchScope = LibrarySearchScope.Names)
    {
        ValidateEnum(media, nameof(media));
        ValidateEnum(displayName, nameof(displayName));
        ValidateEnum(sortField, nameof(sortField));
        ValidateEnum(sortDirection, nameof(sortDirection));
        ValidateEnum(lifecycleState, nameof(lifecycleState));
        ValidateEnum(readingProgress, nameof(readingProgress));
        ValidateEnum(favoriteFilter, nameof(favoriteFilter));
        ValidateEnum(searchScope, nameof(searchScope));

        IReadOnlyList<Guid> authors = CopyValidDistinct(authorIds, nameof(authorIds));
        IReadOnlyList<Guid> tags = CopyValidDistinct(tagIds, nameof(tagIds));

        if ((missingAuthors && authors.Count > 0)
            || (missingTags && tags.Count > 0)
            || (missingSeries && seriesId.HasValue))
        {
            throw new ArgumentException(
                "A missing filter cannot carry selected terms.");
        }

        if (seriesId == Guid.Empty)
        {
            throw new ArgumentException(
                "A persisted series id is required.",
                nameof(seriesId));
        }

        return new LibraryQuery(
            string.IsNullOrWhiteSpace(searchText) ? null : searchText.Trim(),
            media,
            authors,
            seriesId,
            tags,
            missingAuthors,
            missingSeries,
            missingTags,
            displayName,
            sortField,
            sortDirection,
            lifecycleState,
            readingProgress,
            favoriteFilter,
            searchScope);
    }

    private static IReadOnlyList<Guid> CopyValidDistinct(
        IReadOnlyList<Guid> ids,
        string parameterName)
    {
        ArgumentNullException.ThrowIfNull(ids, parameterName);

        var seen = new HashSet<Guid>();
        var result = new List<Guid>(ids.Count);
        foreach (Guid id in ids)
        {
            if (id == Guid.Empty)
            {
                throw new ArgumentException(
                    "A persisted taxonomy id is required.",
                    parameterName);
            }

            if (seen.Add(id))
            {
                result.Add(id);
            }
        }

        return result.AsReadOnly();
    }

    private static void ValidateEnum<TEnum>(TEnum value, string parameterName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(parameterName, value, null);
        }
    }
}

/// <summary>LifecycleVersion is the actual row observation; null means Unknown and cannot authorize deletion.</summary>
public sealed record LibraryAssetDto(
    Guid Id,
    string ActualFilename,
    string DisplayName,
    MediaKind MediaKind,
    DateTimeOffset CreatedAtUtc,
    long MetadataVersion = 0,
    bool HasCustomDisplayName = false,
    string? RelativePath = null,
    LibraryAssetAvailability? Availability = null,
    LibraryAssetEntryKind EntryKind =
        LibraryAssetEntryKind.File,
    long? LifecycleVersion = null,
    LibraryLifecycleState? LifecycleState = null,
    LibraryStorageRoot StorageRoot = LibraryStorageRoot.Library,
    bool? IsFavorite = null,
    long? FavoriteVersion = null,
    AudioTechnicalMetadata? AudioMetadata = null);

public sealed record LibraryAssetDetailsDto(
    LibraryAssetDto Card,
    MetadataDocument Metadata,
    long Size,
    string Sha256,
    AudioTechnicalMetadata? AudioMetadata = null);

public sealed record LibraryAudioAlbumQuery
{
    public LibraryAudioAlbumQuery(string album, string albumArtist)
    {
        if (string.IsNullOrWhiteSpace(album)
            || string.IsNullOrWhiteSpace(albumArtist))
        {
            throw new ArgumentException(
                "A non-empty album and album artist are required.");
        }
        Album = album.Trim();
        AlbumArtist = albumArtist.Trim();
    }

    public string Album { get; }

    public string AlbumArtist { get; }
}

public static class AudioAlbumIdentity
{
    public static bool Equals(string? left, string? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null
            || right is null
            || left.Length != right.Length)
        {
            return false;
        }
        for (int index = 0; index < left.Length; index += 1)
        {
            char leftCharacter = left[index];
            char rightCharacter = right[index];
            if (leftCharacter == rightCharacter)
                continue;
            if (leftCharacter <= '\u007f'
                && rightCharacter <= '\u007f'
                && ToAsciiLower(leftCharacter)
                    == ToAsciiLower(rightCharacter))
            {
                continue;
            }
            return false;
        }
        return true;
    }

    private static char ToAsciiLower(char value) =>
        value is >= 'A' and <= 'Z'
            ? (char)(value + ('a' - 'A'))
            : value;
}

/// <summary>Explicit non-Active metadata read. This selector is not content/preview authority.</summary>
public sealed record LibraryMetadataOnlyDetailsRequest(Guid AssetId, LibraryLifecycleState ExpectedLifecycleState,
    long ExpectedLifecycleVersion);

/// <summary>No physical/relative path, preview descriptor, source lease or autoplay reference is returned.</summary>
public sealed record LibraryMetadataOnlyDetailsDto(Guid AssetId, string ActualFilename, string DisplayName,
    MediaKind MediaKind, DateTimeOffset CreatedAtUtc, long MetadataVersion,
    LibraryLifecycleState LifecycleState, long LifecycleVersion, MetadataDocument Metadata, long Size, string Sha256);

/// <summary>
/// Bounded queue-label projection. It carries no path, preview descriptor,
/// source lease or playback authority.
/// </summary>
public static class LibraryAudioQueueMetadataLimits
{
    public const int MaximumEntries = 512;
    public const int MaximumTextCharacters = 512;
}

public sealed record LibraryAudioQueueMetadataDto(
    Guid AssetId,
    long MetadataVersion,
    string DisplayName,
    string? Artist,
    string? Album,
    bool IsAvailable,
    string? SongTitle = null,
    TimeSpan? Duration = null);

public interface ILibraryQueryStore
{
    Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
        LibraryQuery query,
        CancellationToken cancellationToken);

    Task<LibraryAssetDetailsDto?> GetDetailsAsync(
        Guid assetId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<LibraryAssetDto>> GetAudioAlbumTracksAsync(
        LibraryAudioAlbumQuery query,
        CancellationToken cancellationToken) =>
        Task.FromException<IReadOnlyList<LibraryAssetDto>>(
            new NotSupportedException(
                "library.audio_album_tracks_not_supported"));

    Task<LibraryMetadataOnlyDetailsDto?> GetMetadataOnlyDetailsAsync(LibraryMetadataOnlyDetailsRequest request,
        CancellationToken cancellationToken) => Task.FromException<LibraryMetadataOnlyDetailsDto?>(
            new NotSupportedException("library.metadata_only_details_not_supported"));

    Task<IReadOnlyList<LibraryAudioQueueMetadataDto>>
        GetAudioQueueMetadataAsync(
            IReadOnlyCollection<Guid> assetIds,
            CancellationToken cancellationToken) =>
            Task.FromException<IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                new NotSupportedException(
                    "library.audio_queue_metadata_not_supported"));
}

public interface ILibraryQueryService
{
    Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
        LibraryQuery query,
        CancellationToken cancellationToken);

    Task<LibraryAssetDetailsDto?> GetDetailsAsync(
        Guid assetId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<LibraryAssetDto>> GetAudioAlbumTracksAsync(
        LibraryAudioAlbumQuery query,
        CancellationToken cancellationToken) =>
        Task.FromException<IReadOnlyList<LibraryAssetDto>>(
            new NotSupportedException(
                "library.audio_album_tracks_not_supported"));

    Task<LibraryMetadataOnlyDetailsDto?> GetMetadataOnlyDetailsAsync(LibraryMetadataOnlyDetailsRequest request,
        CancellationToken cancellationToken) => Task.FromException<LibraryMetadataOnlyDetailsDto?>(
            new NotSupportedException("library.metadata_only_details_not_supported"));

    Task<IReadOnlyList<LibraryAudioQueueMetadataDto>>
        GetAudioQueueMetadataAsync(
            IReadOnlyCollection<Guid> assetIds,
            CancellationToken cancellationToken) =>
            Task.FromException<IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                new NotSupportedException(
                    "library.audio_queue_metadata_not_supported"));
}
