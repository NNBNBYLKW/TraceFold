using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Paths;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

internal static class DesktopManagedSpaceMigrationRecoveryServices
{
    public static IServiceCollection Add(
        IServiceCollection services,
        AppDataPaths paths,
        JsonRootClaimCoordinator spaceCoordinator,
        IRootIdentityProbe identityProbe,
        bool includeApplicationServices)
    {
        services.AddLogging();
        services.AddSingleton(paths);
        services.AddSingleton<IAppDataPathProvider>(
            new ExplicitAppDataPathProvider(paths));
        services.AddSingleton(spaceCoordinator);
        services.AddSingleton(new Lazy<JsonRootClaimCoordinator>(
            () => spaceCoordinator,
            LazyThreadSafetyMode.ExecutionAndPublication));
        services.AddSingleton<IRootClaimCoordinator>(spaceCoordinator);
        services.AddSingleton<IRootIdentityProbe>(identityProbe);
        if (includeApplicationServices)
            services.AddMediaApplication();
        services.AddMediaManagedSpaceRelocationInfrastructure(
            spaceCoordinator);
        return services;
    }
}
