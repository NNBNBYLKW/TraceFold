using System.Collections.ObjectModel;

namespace TraceFold.Media.Application.Spaces;

public enum SpaceCatalogNamespaceState
{
    Unknown,
    Healthy,
    Missing,
    Incomplete,
    Corrupt,
    Unsupported,
    Changed,
    NotInitialized
}

public enum SpaceCatalogEntryState
{
    Unknown,
    Ready,
    Unavailable
}

/// <summary>
/// Names are verified observations, never identities; duplicates are legal.
/// Ready is not a live/free/running writer claim. RegisteredRoot can be stale;
/// ObservedCanonicalRoot is supplied only after matching physical identity.
/// </summary>
public sealed record PendingManagedSpaceRename(
    Guid OperationId,
    SpaceId InitiatingSpaceId,
    string OldDisplayName,
    string NewDisplayName,
    string NewDescriptorSha256,
    string StateCode);

public sealed record SpaceCatalogEntry
{
    public SpaceCatalogEntry(SpaceId spaceId, string registeredRoot,
        string? verifiedDisplayName, string? observedCanonicalRoot,
        SpaceCatalogEntryState state, string reasonCode,
        PendingManagedSpaceRename? pendingRename = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registeredRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        if (!spaceId.IsAssigned || (state == SpaceCatalogEntryState.Ready
            && (string.IsNullOrWhiteSpace(verifiedDisplayName)
                || string.IsNullOrWhiteSpace(observedCanonicalRoot)
                || pendingRename is not null)))
        {
            throw new ArgumentException("space.catalog_entry_shape");
        }
        SpaceId = spaceId;
        RegisteredRoot = registeredRoot;
        VerifiedDisplayName = verifiedDisplayName;
        ObservedCanonicalRoot = observedCanonicalRoot;
        State = state;
        ReasonCode = reasonCode;
        PendingRename = pendingRename;
    }

    public SpaceId SpaceId { get; }
    public string RegisteredRoot { get; }
    public string? VerifiedDisplayName { get; }
    public string? ObservedCanonicalRoot { get; }
    public SpaceCatalogEntryState State { get; }
    public string ReasonCode { get; }

    public PendingManagedSpaceRename? PendingRename { get; }
}

/// <summary>
/// Bounded observations of a consistent registered snapshot. Missing never means
/// never-initialized. Changed/Unknown cannot become an empty Healthy result.
/// No ownership, instance routing, database open or bootstrap permission here.
/// </summary>
public sealed class SpaceCatalogSnapshot
{
    public SpaceCatalogSnapshot(SpaceCatalogNamespaceState namespaceState, string reasonCode,
        long? generation, string? registrySnapshotSha256, IEnumerable<SpaceCatalogEntry> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        ArgumentNullException.ThrowIfNull(entries);
        SpaceCatalogEntry[] copy = entries.ToArray();
        if (copy.Any(e => e is null) || generation < 0
            || copy.Select(e => e.SpaceId).Distinct().Count() != copy.Length
            || (namespaceState != SpaceCatalogNamespaceState.Healthy
                && copy.Any(e => e.State == SpaceCatalogEntryState.Ready)))
        {
            throw new ArgumentException("space.catalog_snapshot_shape");
        }
        NamespaceState = namespaceState;
        ReasonCode = reasonCode;
        Generation = generation;
        RegistrySnapshotSha256 = registrySnapshotSha256;
        Entries = Array.AsReadOnly(copy);
    }

    public SpaceCatalogNamespaceState NamespaceState { get; }
    public string ReasonCode { get; }
    public long? Generation { get; }
    public string? RegistrySnapshotSha256 { get; }
    public ReadOnlyCollection<SpaceCatalogEntry> Entries { get; }
}

/// <summary>
/// Registered snapshot with bounded per-entry observations, not a namespace
/// bootstrap or instance/writer availability query. Selection still requires
/// ResolveRegisteredReadyAsync followed by primary Acquire/revalidation.
/// </summary>
public interface IManagedSpaceCatalog
{
    ValueTask<SpaceCatalogSnapshot> ReadCatalogAsync(CancellationToken cancellationToken);
}
