using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.SavedViews;

public sealed class SavedViewRegistrationTests
{
    [Fact]
    public void Production_service_uses_the_existing_store_without_creating_a_host()
    {
        using TestDirectory directory = TestDirectory.Create();
        var root = Path.Combine(
            directory.Path,
            "not-created-by-registration");
        var paths = new AppDataPaths(
            root,
            Path.Combine(
                root,
                SpaceDescriptorContract.DatabaseDirectory,
                "space.db"),
            Path.Combine(
                root,
                SpaceDescriptorContract.LogsDirectory),
            Path.Combine(
                root,
                SpaceDescriptorContract.WorkDirectory));
        var services = new ServiceCollection();
        services.AddMediaApplication();
        services.AddMediaInfrastructureWithPaths(paths);
        using ServiceProvider provider =
            services.BuildServiceProvider();

        SavedViewService service = Assert.IsType<SavedViewService>(
            provider.GetRequiredService<ISavedViewService>());

        Assert.Same(
            service,
            provider.GetRequiredService<ISavedViewService>());
        Assert.False(Directory.Exists(root));
    }
}
