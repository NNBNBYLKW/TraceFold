using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Application.Library;

public enum LibraryFavoriteSetStatus
{
    Applied,
    Unchanged,
    VersionConflict,
    LifecycleConflict,
    NotFound,
    Unavailable,
    Failed,
    CommitOutcomeUnknown
}

/// <summary>
/// A verified favorite observation. Version 0 is reserved for verified
/// absence/false; a retained false tombstone has a positive version.
/// </summary>
public sealed record LibraryFavoriteObservation
{
    public LibraryFavoriteObservation(
        bool isFavorite,
        long version)
    {
        if (version < 0 || isFavorite && version == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(version),
                "A favorite observation requires version 0 only for absence.");
        }

        IsFavorite = isFavorite;
        Version = version;
    }

    public bool IsFavorite { get; }

    public long Version { get; }
}

/// <summary>
/// One current-Host single-asset favorite CAS request. It carries no Database,
/// root, path or Space capability and does not include metadata revision.
/// </summary>
public sealed record LibraryFavoriteSetRequest(
    Guid AssetId,
    bool DesiredIsFavorite,
    long ExpectedFavoriteVersion,
    LibraryLifecycleState ExpectedLifecycleState,
    long ExpectedLifecycleVersion);

/// <summary>
/// CurrentFavorite is populated only when the operation/store verified the
/// favorite state. CommitOutcomeUnknown must leave it null.
/// </summary>
public sealed record LibraryFavoriteSetResult(
    LibraryFavoriteSetStatus Status,
    LibraryFavoriteObservation? CurrentFavorite);

public interface ILibraryFavoriteStore
{
    Task<LibraryFavoriteSetResult> SetAsync(
        LibraryFavoriteSetRequest request,
        CancellationToken cancellationToken);
}

public interface ILibraryFavoriteService
{
    Task<LibraryFavoriteSetResult> SetAsync(
        LibraryFavoriteSetRequest request,
        CancellationToken cancellationToken);
}
