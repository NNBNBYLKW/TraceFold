namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Safe, bounded projection of persisted launch-attempt facts. It contains no
/// arguments, filesystem paths, process handle or current-liveness observation.
/// </summary>
public sealed record SoftwareLaunchHistoryEntry(
    Guid LaunchId,
    int LaunchOrdinal,
    SoftwareLaunchLedgerState State,
    long Revision,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? StoredLaunchId = null);

public sealed record SoftwareLaunchHistoryObservation(
    bool HasMore,
    IReadOnlyList<SoftwareLaunchHistoryEntry> Entries);

public sealed record SoftwareLaunchHistoryCursor(
    DateTimeOffset UpdatedAtUtc,
    Guid LaunchId,
    string? StoredLaunchId = null);

public sealed record SoftwareLaunchHistoryPage(
    bool HasMore,
    IReadOnlyList<SoftwareLaunchHistoryEntry> Entries,
    SoftwareLaunchHistoryCursor? NextCursor);

/// <summary>
/// Reads recent durable launch records for exactly one committed Software
/// package in the current Database/Host. Results are newest updated time first,
/// then LaunchId descending for a stable tie-break.
/// </summary>
public interface ISoftwareLaunchHistoryReader
{
    Task<SoftwareLaunchHistoryObservation> ReadRecentAsync(
        Guid packageId,
        Guid mediaAssetId,
        int maximumRecords,
        CancellationToken cancellationToken);
}

/// <summary>
/// Optional cursor-based extension of the bounded recent-history projection.
/// A next cursor is present exactly when a subsequent page can be requested.
/// </summary>
public interface ISoftwareLaunchHistoryPagedReader
    : ISoftwareLaunchHistoryReader
{
    Task<SoftwareLaunchHistoryPage> ReadPageAsync(
        Guid packageId,
        Guid mediaAssetId,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken);
}

/// <summary>
/// Optional extension for reading one registered launch ordinal. Implementers
/// must apply the ordinal before ordering and limiting; callers must not infer
/// support from the legacy package-wide reader.
/// </summary>
public interface ISoftwareLaunchHistoryOrdinalPagedReader
{
    Task<SoftwareLaunchHistoryPage> ReadOrdinalPageAsync(
        Guid packageId,
        Guid mediaAssetId,
        int launchOrdinal,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken);
}

/// <summary>
/// Optional extension for selecting one exact durable ledger state. The
/// implementation must apply state before cursor comparison, ordering and
/// limiting; it must not filter an already truncated page in memory. A null
/// state remains the existing whole-state behavior, and legacy readers are
/// never treated as supporting this capability.
/// </summary>
public interface ISoftwareLaunchHistoryStatusPagedReader
    : ISoftwareLaunchHistoryPagedReader
{
    Task<SoftwareLaunchHistoryPage> ReadStatusPageAsync(
        Guid packageId,
        Guid mediaAssetId,
        SoftwareLaunchLedgerState state,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken);

    Task<SoftwareLaunchHistoryPage> ReadOrdinalStatusPageAsync(
        Guid packageId,
        Guid mediaAssetId,
        int launchOrdinal,
        SoftwareLaunchLedgerState state,
        int maximumRecords,
        SoftwareLaunchHistoryCursor? after,
        CancellationToken cancellationToken);
}
