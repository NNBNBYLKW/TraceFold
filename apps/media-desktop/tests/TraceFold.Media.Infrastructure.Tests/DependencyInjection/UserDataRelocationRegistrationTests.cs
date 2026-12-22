using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.DependencyInjection;

public sealed class UserDataRelocationRegistrationTests
{
    [Fact]
    public void Relocation_backend_services_are_host_independent_singletons()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-relocation-registration-"
            + Guid.NewGuid().ToString("N"));
        var services = new ServiceCollection();
        services.AddMediaInfrastructureWithPaths(
            new AppDataPaths(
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
                    SpaceDescriptorContract.WorkDirectory)));
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<SqliteUserDataRelocationDatabaseSnapshotter>(
            provider.GetRequiredService<
                IUserDataRelocationDatabaseSnapshotter>());
        Assert.IsType<SqliteUserDataRelocationDatabaseRebinder>(
            provider.GetRequiredService<
                IUserDataRelocationDatabaseRebinder>());
        Assert.IsType<SqliteUserDataRelocationRecoveryDatabaseVerifier>(
            provider.GetRequiredService<
                IUserDataRelocationRecoveryDatabaseVerifier>());
        Assert.IsType<SqliteAudioRelocationTargetBinder>(
            provider.GetRequiredService<
                IAudioRelocationTargetBinder>());
        Assert.Same(
            provider.GetRequiredService<
                IUserDataRelocationDatabaseSnapshotter>(),
            provider.GetRequiredService<
                IUserDataRelocationDatabaseSnapshotter>());
        Assert.False(Directory.Exists(root));
    }
}
