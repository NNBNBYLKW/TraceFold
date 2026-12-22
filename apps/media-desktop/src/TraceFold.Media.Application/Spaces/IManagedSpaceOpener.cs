namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// Resolve only an explicitly registered logical ID in an existing healthy
/// namespace. A ready snapshot is not a writer lease, physical-ownership grant,
/// database open or bootstrap. The primary must still Acquire and revalidate;
/// a secondary may use a successful resolution only for instance redirection.
/// </summary>
public interface IManagedSpaceOpener
{
    ValueTask<SpaceContext> ResolveRegisteredReadyAsync(
        SpaceId spaceId,
        CancellationToken cancellationToken);
}
