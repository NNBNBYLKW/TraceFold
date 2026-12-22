using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;

namespace TraceFold.Media.Application.Library;

/// <summary>
/// Bounded DB batches followed by the existing lifecycle/availability
/// projection. This is separate from full SearchAsync and does not turn the
/// ViewModel's full missing-record scan into a page.
/// </summary>
public sealed class LibraryPagedQueryService(
    ILibraryPagedQueryStore store,
    IDirectorySettingsStore settingsStore,
    ILibraryAvailabilityProbe availabilityProbe,
    ILibraryStorageRootProvider? storageRoots = null) : ILibraryPagedQueryService
{
    private const int MinimumRawBatchSize = 64;
    private const int MaximumRawBatchSize = 512;
    private readonly ILibraryPagedQueryStore _store = store
        ?? throw new ArgumentNullException(nameof(store));
    private readonly IDirectorySettingsStore _settingsStore = settingsStore
        ?? throw new ArgumentNullException(nameof(settingsStore));
    private readonly ILibraryAvailabilityProbe _availabilityProbe =
        availabilityProbe
        ?? throw new ArgumentNullException(nameof(availabilityProbe));
    private readonly ILibraryStorageRootProvider? _storageRoots =
        storageRoots;

    /// <summary>
    /// Opaque binding for one consumer that owns this service instance and its
    /// store/settings/probe graph. It is not a Space id or an authorization.
    /// </summary>
    public string ReadScopeId { get; } = Guid.NewGuid().ToString("N");

    public async Task<LibraryPageResult> SearchAsync(
        LibraryPageRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Query);
        if (request.PageSize is < 1 or > 200)
            throw new ArgumentOutOfRangeException(nameof(request));
        if (!Enum.IsDefined(request.Query.LifecycleState)
            || !Enum.IsDefined(request.Query.FavoriteFilter))
            throw new ArgumentOutOfRangeException(nameof(request));

        string digest = LibraryQueryFingerprint.Create(request.Query);
        if (request.Cursor is { } supplied
            && (supplied.Offset < 0
                || !StringComparer.Ordinal.Equals(
                    supplied.ReadScopeId,
                    ReadScopeId)
                || !StringComparer.Ordinal.Equals(
                    supplied.QueryDigest,
                    digest)))
        {
            return supplied.Offset < 0
                ? throw new ArgumentOutOfRangeException(nameof(request))
                : LibraryPageResult.Stale();
        }

        int offset = request.Cursor?.Offset ?? 0;
        var items = new List<LibraryAssetDto>(request.PageSize);
        var ids = new HashSet<Guid>();
        var rawIds = new HashSet<Guid>();
        bool hasMore = false;
        int nextOffset = offset;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int remaining = request.PageSize - items.Count;
            int rawLimit = Math.Min(
                MaximumRawBatchSize,
                Math.Max(
                    MinimumRawBatchSize,
                    Math.Max(1, remaining)));
            int batchStart = offset;
            LibraryQueryBatch batch = await _store.SearchBatchAsync(
                request.Query,
                offset,
                rawLimit,
                cancellationToken);
            ValidateRawBatch(batchStart, rawLimit, batch);
            LibraryFavoriteQueryValidation.Validate(
                batch.Items,
                request.Query.FavoriteFilter);
            IReadOnlyList<ProjectedLibraryItem> projected =
                await ProjectAvailabilityAsync(
                    request.Query,
                    batch.Items,
                    cancellationToken);
            if (projected.Count != batch.Items.Count)
            {
                throw new InvalidOperationException(
                    "library.lifecycle_query_binding_mismatch");
            }

            for (int index = 0; index < projected.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProjectedLibraryItem observed = projected[index];
                if (observed.Item.Id == Guid.Empty
                    || !rawIds.Add(observed.Item.Id))
                {
                    throw new InvalidOperationException(
                        "library.page_duplicate_asset");
                }
                if (!observed.IsVisible)
                {
                    continue;
                }

                int rawPosition = checked(batchStart + index);
                if (items.Count == request.PageSize)
                {
                    hasMore = true;
                    nextOffset = rawPosition;
                    break;
                }
                if (!ids.Add(observed.Item.Id))
                {
                    throw new InvalidOperationException(
                        "library.page_duplicate_asset");
                }
                items.Add(observed.Item);
                if (items.Count == request.PageSize)
                {
                    nextOffset = checked(rawPosition + 1);
                }
            }

            if (hasMore)
            {
                break;
            }
            offset = batch.NextOffset;
            if (items.Count < request.PageSize)
            {
                nextOffset = offset;
            }
            if (!batch.HasMore)
            {
                hasMore = false;
                break;
            }
        }

        LibraryPageCursor? next = hasMore
            ? new LibraryPageCursor(nextOffset, digest, ReadScopeId)
            : null;
        return new(
            LibraryPageResultStatus.Success,
            items.ToArray(),
            hasMore,
            next,
            null);
    }

    private static void ValidateRawBatch(
        int batchStart,
        int requestedLimit,
        LibraryQueryBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Items is null)
        {
            throw new InvalidOperationException(
                "library.page_batch_shape_invalid");
        }
        if (batch.Items.Count > requestedLimit)
        {
            throw new InvalidOperationException(
                "library.page_batch_shape_invalid");
        }
        if (batch.Items.Any(card => card is null))
        {
            throw new InvalidOperationException(
                "library.page_batch_shape_invalid");
        }
        int expectedNext = checked(batchStart + batch.Items.Count);
        if (batch.NextOffset != expectedNext)
        {
            throw new InvalidOperationException(
                "library.page_offset_not_advanced");
        }
        if (batch.HasMore && batch.Items.Count == 0)
        {
            throw new InvalidOperationException(
                "library.page_empty_nonterminal_batch");
        }
    }

    private async Task<IReadOnlyList<ProjectedLibraryItem>>
        ProjectAvailabilityAsync(
        LibraryQuery query,
        IReadOnlyList<LibraryAssetDto> cards,
        CancellationToken cancellationToken)
    {
        if (query.LifecycleState != LibraryLifecycleState.Active)
        {
            if (cards.Any(card =>
                    card.LifecycleState != query.LifecycleState
                    || card.LifecycleVersion is null or <= 0))
            {
                throw new InvalidOperationException(
                    "library.lifecycle_query_binding_mismatch");
            }
            return cards
                .Select(card => new ProjectedLibraryItem(
                    card with { Availability = null },
                    true))
                .ToArray();
        }

        (LibraryAssetDto Card, int Index)[] active = cards
            .Select((card, index) => (Card: card, Index: index))
            .Where(item =>
                item.Card.LifecycleState
                    is null or LibraryLifecycleState.Active)
            .ToArray();
        IReadOnlyList<LibraryAssetDto> annotated =
            await LibraryAvailabilityProjection.AnnotateAsync(
                active.Select(item => item.Card).ToArray(),
                _settingsStore,
                _availabilityProbe,
                _storageRoots,
                cancellationToken);
        if (annotated.Count != active.Length)
        {
            throw new InvalidOperationException(
                "library.availability_projection_shape_invalid");
        }

        var projected = new ProjectedLibraryItem[cards.Count];
        for (int index = 0; index < cards.Count; index++)
        {
            projected[index] = new ProjectedLibraryItem(cards[index], false);
        }
        for (int index = 0; index < active.Length; index++)
        {
            LibraryAssetDto card = annotated[index];
            projected[active[index].Index] = new ProjectedLibraryItem(
                card,
                card.Availability
                    != LibraryAssetAvailability.ConfirmedMissing);
        }
        return projected;
    }

    private sealed record ProjectedLibraryItem(
        LibraryAssetDto Item,
        bool IsVisible);
}
