using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

/// <summary>
/// Read-only startup probe. It never acquires a source lease and returns no
/// candidates until both recovery Infra adapters have an actual registration.
/// </summary>
public static class DesktopManagedSpaceMigrationRecoveryDiscovery
{
    public static async Task<
        IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>
        ListAsync(
            AppDataPaths paths,
            JsonRootClaimCoordinator spaceCoordinator,
            IRootIdentityProbe identityProbe,
            SpaceId? requestedSpaceId,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(spaceCoordinator);
        ArgumentNullException.ThrowIfNull(identityProbe);
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        DesktopManagedSpaceMigrationRecoveryServices.Add(
            services,
            paths,
            spaceCoordinator,
            identityProbe,
            includeApplicationServices: false);
        await using ServiceProvider provider =
            services.BuildServiceProvider();
        if (provider.GetService<
                IManagedSpaceRelocationRecoveryCatalog>() is null
            || provider.GetService<
                IManagedSpaceRelocationRecoveryFactory>() is null)
        {
            return [];
        }

        IManagedSpaceRelocationRecoveryCatalog catalog =
            provider.GetRequiredService<
                IManagedSpaceRelocationRecoveryCatalog>();
        IReadOnlyList<ManagedSpaceRelocationRecoverySummary> entries =
            await catalog.ListAsync(cancellationToken);
        ArgumentNullException.ThrowIfNull(entries);
        var ids = new HashSet<Guid>();
        var selected = new List<
            ManagedSpaceRelocationRecoverySummary>();
        foreach (ManagedSpaceRelocationRecoverySummary entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry is null
                || !ids.Add(entry.MigrationId)
                || entry.Blocks is null)
            {
                throw new InvalidOperationException(
                    "space.recovery.discovery_invalid_entry");
            }
            _ = new ManagedSpaceRecoverySelector(
                entry.MigrationId,
                entry.SelectedMaintenanceEpoch,
                entry.RegistryRawSha256);
            if (requestedSpaceId is null
                || entry.SpaceId == requestedSpaceId.Value)
            {
                selected.Add(entry);
            }
        }

        return Array.AsReadOnly(selected
            .OrderBy(entry => entry.MigrationId)
            .ToArray());
    }
}
