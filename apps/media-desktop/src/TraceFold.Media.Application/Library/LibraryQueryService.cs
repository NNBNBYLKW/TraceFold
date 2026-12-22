using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;

namespace TraceFold.Media.Application.Library;

public sealed class LibraryQueryService(
    ILibraryQueryStore store,
    IDirectorySettingsStore settingsStore,
    ILibraryAvailabilityProbe availabilityProbe,
    ILibraryStorageRootProvider? storageRoots = null) : ILibraryQueryService
{
    public async Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
        LibraryQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!Enum.IsDefined(query.LifecycleState)) throw new ArgumentOutOfRangeException(nameof(query));
        if (!Enum.IsDefined(query.FavoriteFilter))
            throw new ArgumentOutOfRangeException(nameof(query));
        IReadOnlyList<LibraryAssetDto> cards = await store.SearchAsync(
            query,
            cancellationToken);
        LibraryFavoriteQueryValidation.Validate(
            cards,
            query.FavoriteFilter);
        if (query.LifecycleState != LibraryLifecycleState.Active)
        {
            if (cards.Any(card => card.LifecycleState != query.LifecycleState || card.LifecycleVersion is null or <= 0))
                throw new InvalidOperationException("library.lifecycle_query_binding_mismatch");
            // Non-Active browsing is metadata only: do not read settings or
            // probe paths, and never turn an old availability into Available.
            return cards.Select(card => card with { Availability = null }).ToArray();
        }
        cards = cards.Where(card => card.LifecycleState is null or LibraryLifecycleState.Active).ToArray();
        IReadOnlyList<LibraryAssetDto> annotated =
            await LibraryAvailabilityProjection.AnnotateAsync(
                cards,
                settingsStore,
                availabilityProbe,
                storageRoots,
                cancellationToken);
        return annotated
            .Where(card =>
                card.Availability != LibraryAssetAvailability.ConfirmedMissing)
            .ToArray();
    }

    public async Task<LibraryAssetDetailsDto?> GetDetailsAsync(
        Guid assetId,
        CancellationToken cancellationToken)
    {
        LibraryAssetDetailsDto? details = await store.GetDetailsAsync(
            assetId,
            cancellationToken);
        if (details is null || details.Card.LifecycleState is LibraryLifecycleState.Archived or LibraryLifecycleState.Removed)
        {
            return null;
        }
        if (!LibraryFavoriteQueryValidation.IsValidObservation(details.Card))
        {
            throw new InvalidOperationException(
                "library.favorite_details_binding_mismatch");
        }

        LibraryAssetDto card = AssertSingle(
            await LibraryAvailabilityProjection.AnnotateAsync(
                [details.Card],
                settingsStore,
                availabilityProbe,
                storageRoots,
                cancellationToken));
        return card.Availability == LibraryAssetAvailability.ConfirmedMissing
            ? null
            : details with { Card = card };
    }

    public async Task<IReadOnlyList<LibraryAssetDto>>
        GetAudioAlbumTracksAsync(
            LibraryAudioAlbumQuery query,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        IReadOnlyList<LibraryAssetDto> cards =
            await store.GetAudioAlbumTracksAsync(
                query,
                cancellationToken);
        IReadOnlyList<LibraryAssetDto> annotated =
            await LibraryAvailabilityProjection.AnnotateAsync(
                cards,
                settingsStore,
                availabilityProbe,
                storageRoots,
                cancellationToken);
        return annotated
            .Where(card =>
                card.Availability
                    != LibraryAssetAvailability.ConfirmedMissing)
            .ToArray();
    }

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

        IReadOnlyList<LibraryAudioQueueMetadataDto> rows =
            await store.GetAudioQueueMetadataAsync(
                Array.AsReadOnly(requested),
                cancellationToken);
        var seen = new HashSet<Guid>();
        foreach (LibraryAudioQueueMetadataDto row in rows)
        {
            if (row is null
                || !requested.Contains(row.AssetId)
                || !seen.Add(row.AssetId)
                || row.MetadataVersion < 0
                || string.IsNullOrWhiteSpace(row.DisplayName)
                || row.DisplayName.Length
                    > LibraryAudioQueueMetadataLimits
                        .MaximumTextCharacters
                || row.Artist is
                    { Length: > LibraryAudioQueueMetadataLimits.MaximumTextCharacters }
                || row.Album is
                    { Length: > LibraryAudioQueueMetadataLimits.MaximumTextCharacters }
                || row.SongTitle is { } title
                    && !AudioTagMetadata.IsValidTitleValue(title))
            {
                throw new InvalidOperationException(
                    "library.audio_queue_metadata_binding_mismatch");
            }
        }
        return rows
            .OrderBy(row => row.AssetId)
            .ToArray();
    }

    public async Task<LibraryMetadataOnlyDetailsDto?> GetMetadataOnlyDetailsAsync(LibraryMetadataOnlyDetailsRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.AssetId == Guid.Empty || request.ExpectedLifecycleVersion <= 0
            || request.ExpectedLifecycleState is not (LibraryLifecycleState.Archived or LibraryLifecycleState.Removed))
            throw new ArgumentException("library.invalid_metadata_only_details_request", nameof(request));
        LibraryMetadataOnlyDetailsDto? result = await store.GetMetadataOnlyDetailsAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is not null && (result.AssetId != request.AssetId || result.LifecycleState != request.ExpectedLifecycleState
            || result.LifecycleVersion != request.ExpectedLifecycleVersion || result.MetadataVersion < 0))
            throw new InvalidOperationException("library.metadata_only_details_binding_mismatch");
        return result;
    }

    private static LibraryAssetDto AssertSingle(
        IReadOnlyList<LibraryAssetDto> cards) =>
        cards.Count == 1
            ? cards[0]
            : throw new InvalidOperationException(
                "The availability projection returned an invalid count.");
}
