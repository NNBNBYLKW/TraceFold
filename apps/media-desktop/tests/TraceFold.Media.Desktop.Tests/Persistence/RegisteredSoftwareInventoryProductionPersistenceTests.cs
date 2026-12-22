using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class RegisteredSoftwareInventoryProductionPersistenceTests
{
    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Prepared_package_manifest_is_available_through_the_production_reader()
    {
        string? databasePath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_INVENTORY_DB");
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            Assert.Skip(
                "TRACEFOLD_S1_INVENTORY_DB is required for this persistence probe.");
        }
        Assert.True(
            Path.IsPathFullyQualified(databasePath),
            "The inventory database path must be absolute.");
        Assert.True(
            File.Exists(databasePath),
            "The prepared inventory database is missing.");

        var reader = new EfSoftwareLaunchCatalogReader(
            new ContextFactory(databasePath));
        Guid directoryPackage = Guid.Parse(
            "81000000-0000-0000-0000-000000000001");
        Guid zipPackage = Guid.Parse(
            "81000000-0000-0000-0000-000000000002");

        var directory = await reader.ReadAsync(
            directoryPackage,
            directoryPackage,
            TestContext.Current.CancellationToken);
        var zip = await reader.ReadAsync(
            zipPackage,
            zipPackage,
            TestContext.Current.CancellationToken);

        Assert.NotNull(directory);
        Assert.NotNull(zip);
        Assert.True(directory.IsActive);
        Assert.True(zip.IsActive);
        Assert.Equal(
            [
                "assets",
                "assets/data.txt",
                "empty",
                "bin/example.exe"
            ],
            directory.Manifest.Select(item => item.RelativePath));
        Assert.Equal(
            [
                SoftwareEntryKind.Directory,
                SoftwareEntryKind.File,
                SoftwareEntryKind.Directory,
                SoftwareEntryKind.File
            ],
            directory.Manifest.Select(item => item.Kind));
        SoftwareLaunchCatalogEntry launch = Assert.Single(
            directory.LaunchEntries);
        Assert.Equal("bin/example.exe", launch.RelativeFile);
        Assert.Equal("bin", launch.RelativeWorkingDirectory);
        Assert.Empty(launch.Arguments);
        Assert.Empty(zip.LaunchEntries);
    }

    private sealed class ContextFactory(string databasePath) :
        IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(
                new DbContextOptionsBuilder<
                    MediaDesktopDbContext>()
                    .UseSqlite(
                        new SqliteConnectionStringBuilder
                        {
                            DataSource = databasePath,
                            Mode = SqliteOpenMode.ReadOnly,
                            Pooling = false
                        }.ToString())
                    .Options);

        public Task<MediaDesktopDbContext>
            CreateDbContextAsync(
                CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }
}
