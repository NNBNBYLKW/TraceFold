namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// Explicit managed-root creation and initialization boundary. A registered
/// initializer lease is not content/SQLite readiness; the trusted caller performs
/// that work outside the short registry lock, then explicitly completes it.
/// Implementations/fakes supplied by tests are not OS ownership proof or grants.
/// The input descriptor is a supported format/display-name TEMPLATE only. The
/// creator mints a fresh target SpaceId; use the returned lease.Context descriptor
/// and root for all target rebinding. The input ID is never adopted as target ID.
/// </summary>
public interface IManagedSpaceCreator
{
    ValueTask<IRootClaimLease> CreateManagedAsync(
        SpaceDescriptor descriptor,
        string parentDirectory,
        string directoryName,
        RootWriterBoundary writerBoundary,
        CancellationToken cancellationToken);

    ValueTask<IRootClaimLease> BootstrapAndCreateManagedAsync(
        SpaceDescriptor descriptor,
        string parentDirectory,
        string directoryName,
        RootWriterBoundary writerBoundary,
        CancellationToken cancellationToken);

    ValueTask CompleteInitializationAsync(
        IRootClaimLease lease,
        CancellationToken cancellationToken);
}
