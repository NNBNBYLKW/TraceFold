using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Application.Library;

/// <summary>
/// Validates one current-Host favorite CAS request and delegates it unchanged
/// to the admitted store. Post-commit ambiguity remains a store result; this
/// service never retries or compensates a favorite operation.
/// </summary>
public sealed class LibraryFavoriteService : ILibraryFavoriteService
{
    private readonly ILibraryFavoriteStore _store;

    public LibraryFavoriteService(ILibraryFavoriteStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public async Task<LibraryFavoriteSetResult> SetAsync(
        LibraryFavoriteSetRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        LibraryFavoriteSetResult result = await _store.SetAsync(
            request,
            cancellationToken);
        if (result is null || !Enum.IsDefined(result.Status))
        {
            throw StoreContractFailure();
        }

        ValidateResult(request, result);
        return result;
    }

    private static void ValidateRequest(
        LibraryFavoriteSetRequest request)
    {
        if (request.AssetId == Guid.Empty)
        {
            throw new ArgumentException(
                "A persisted asset id is required.",
                nameof(request));
        }

        if (request.ExpectedFavoriteVersion < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Expected favorite version cannot be negative.");
        }

        if (request.ExpectedLifecycleState
                != LibraryLifecycleState.Active
            || request.ExpectedLifecycleVersion <= 0
            || !Enum.IsDefined(request.ExpectedLifecycleState))
        {
            throw new ArgumentException(
                "An Active positive lifecycle observation is required.",
                nameof(request));
        }
    }

    private static void ValidateResult(
        LibraryFavoriteSetRequest request,
        LibraryFavoriteSetResult result)
    {
        LibraryFavoriteObservation? current = result.CurrentFavorite;
        switch (result.Status)
        {
            case LibraryFavoriteSetStatus.Applied:
                if (current is null
                    || current.IsFavorite != request.DesiredIsFavorite
                    || request.ExpectedFavoriteVersion == 0
                        && !request.DesiredIsFavorite
                    || request.ExpectedFavoriteVersion == long.MaxValue
                    || current.Version
                        != request.ExpectedFavoriteVersion + 1)
                {
                    throw StoreContractFailure();
                }
                break;
            case LibraryFavoriteSetStatus.Unchanged:
                if (current is null
                    || current.IsFavorite != request.DesiredIsFavorite
                    || current.Version != request.ExpectedFavoriteVersion)
                {
                    throw StoreContractFailure();
                }
                break;
            case LibraryFavoriteSetStatus.NotFound:
            case LibraryFavoriteSetStatus.Unavailable:
            case LibraryFavoriteSetStatus.Failed:
            case LibraryFavoriteSetStatus.CommitOutcomeUnknown:
                if (current is not null)
                {
                    throw StoreContractFailure();
                }
                break;
        }
    }

    private static InvalidOperationException StoreContractFailure() =>
        new("library.favorite.store_contract");
}
