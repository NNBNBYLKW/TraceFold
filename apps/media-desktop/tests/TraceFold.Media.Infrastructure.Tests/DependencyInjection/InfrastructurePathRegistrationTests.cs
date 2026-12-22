using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.MediaTools;
using TraceFold.Media.Infrastructure.Paths;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.DependencyInjection;

[Collection(InfrastructurePathRegistrationCollection.Name)]
public sealed class InfrastructurePathRegistrationTests
{
    [Fact]
    public void Explicit_paths_and_database_factory_keep_the_complete_managed_record()
    {
        string parent = UncreatedParent();
        AppDataPaths paths = ManagedPaths(parent);
        var services = new ServiceCollection();

        Assert.Same(services, services.AddMediaInfrastructureWithPaths(paths));
        using ServiceProvider provider = services.BuildServiceProvider();
        IAppDataPathProvider pathProvider = provider
            .GetRequiredService<IAppDataPathProvider>();

        Assert.Same(pathProvider, provider.GetRequiredService<IAppDataPathProvider>());
        Assert.Same(paths, pathProvider.GetPaths());
        AssertFactoryDatabase(provider, paths.DatabasePath);
        AssertUncreated(parent, paths);
    }

    [Fact]
    public void Comic_archive_reader_is_registered_as_one_inert_singleton()
    {
        string parent = UncreatedParent();
        AppDataPaths paths = ManagedPaths(parent);
        var services = new ServiceCollection();

        services.AddMediaInfrastructureWithPaths(paths);

        Assert.Single(
            services,
            descriptor =>
                descriptor.ServiceType == typeof(ICbzArchiveReader));
        using ServiceProvider provider = services.BuildServiceProvider();
        var reader = provider.GetRequiredService<ICbzArchiveReader>();
        Assert.IsType<CbzArchiveReader>(reader);
        Assert.Same(
            reader,
            provider.GetRequiredService<ICbzArchiveReader>());
        var factory =
            provider.GetRequiredService<IComicReadingServiceFactory>();
        Assert.IsType<EfComicReadingServiceFactory>(factory);
        Assert.Same(
            factory,
            provider.GetRequiredService<IComicReadingServiceFactory>());
        Assert.NotNull(provider.GetRequiredService<EfIngestStore>());
        AssertUncreated(parent, paths);
    }

    [Fact]
    public void Unmanaged_paths_do_not_register_software_import_capabilities()
    {
        string parent = UncreatedParent();
        AppDataPaths paths = ManagedPaths(parent);
        var services = new ServiceCollection();
        services.AddMediaInfrastructureWithPaths(paths);
        using ServiceProvider provider =
            services.BuildServiceProvider();

        Assert.Null(
            provider.GetService<ISoftwarePackageInspector>());
        Assert.Null(
            provider.GetService<ISoftwarePackageStager>());
        Assert.Null(
            provider.GetService<ISoftwareImportPublisher>());
        Assert.Null(
            provider.GetService<ISoftwarePackageImportService>());
        AssertUncreated(parent, paths);
    }

    [Fact]
    public async Task Legacy_D1_operation_registration_fails_closed_without_an_admission_bypass()
    {
        string parent = UncreatedParent();
        AppDataPaths paths = ManagedPaths(parent);
        var services = new ServiceCollection();
        services.AddMediaInfrastructureWithPaths(paths);
        using ServiceProvider provider = services.BuildServiceProvider();
        IUserDataProtectionRestoreOperationFactory factory =
            provider.GetRequiredService<
                IUserDataProtectionRestoreOperationFactory>();

        UserDataBackupException exception =
            await Assert.ThrowsAsync<UserDataBackupException>(() =>
                factory.AcquireAsync(
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(
            UserDataProtectionRestoreErrorCode.OperationSessionUnavailable,
            exception.Code);
        AssertUncreated(parent, paths);
    }

    [Fact]
    public void Explicit_paths_ignore_environment_at_registration_and_resolution()
    {
        string parent = UncreatedParent();
        AppDataPaths paths = ManagedPaths(parent);

        WithDataRootEnvironment(Path.Combine(parent, "environment-root"), () =>
        {
            var services = new ServiceCollection();
            services.AddMediaInfrastructureWithPaths(paths);
            Environment.SetEnvironmentVariable(
                LocalAppDataPathProvider.DataRootEnvironmentVariable,
                "relative-environment-root-must-not-be-used");

            using ServiceProvider provider = services.BuildServiceProvider();

            Assert.Same(paths, provider.GetRequiredService<IAppDataPathProvider>()
                .GetPaths());
            AssertFactoryDatabase(provider, paths.DatabasePath);
            AssertUncreated(parent, paths);
        });
    }

    [Fact]
    public void Legacy_override_keeps_normalization_and_root_based_layout()
    {
        string parent = UncreatedParent();
        string root = Path.Combine(parent, "legacy", "..", "legacy")
            + Path.DirectorySeparatorChar;

        WithDataRootEnvironment("relative-environment-root-must-not-be-used", () =>
        {
            var services = new ServiceCollection();
            Assert.Same(services, services.AddMediaInfrastructure(root));
            using ServiceProvider provider = services.BuildServiceProvider();

            AssertLegacyPaths(provider, Path.Combine(parent, "legacy"));
            Assert.False(Directory.Exists(parent));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void Legacy_blank_override_uses_environment(string? rootOverride)
    {
        string parent = UncreatedParent();
        string environmentRoot = Path.Combine(parent, "environment-root");

        WithDataRootEnvironment(environmentRoot, () =>
        {
            var services = new ServiceCollection();
            services.AddMediaInfrastructure(rootOverride);
            using ServiceProvider provider = services.BuildServiceProvider();

            AssertLegacyPaths(provider, environmentRoot);
            Assert.False(Directory.Exists(parent));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void Legacy_default_uses_local_application_data_when_environment_is_blank(
        string? environmentRoot)
    {
        WithDataRootEnvironment(environmentRoot, () =>
        {
            var services = new ServiceCollection();
            services.AddMediaInfrastructure();
            using ServiceProvider provider = services.BuildServiceProvider();

            AssertLegacyPaths(provider, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TraceFold", "MediaDesktop"));
        });
    }

    [Fact]
    public void Legacy_null_literal_remains_an_unambiguous_root_override_call()
    {
        string parent = UncreatedParent();

        WithDataRootEnvironment(parent, () =>
        {
            var services = new ServiceCollection();
            services.AddMediaInfrastructure(null);
            using ServiceProvider provider = services.BuildServiceProvider();

            AssertLegacyPaths(provider, parent);
            Assert.False(Directory.Exists(parent));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Both_entries_preserve_the_media_tool_root_override(bool explicitPaths)
    {
        string parent = UncreatedParent();
        string toolRoot = Path.Combine(parent, "tools");
        var services = new ServiceCollection();

        if (explicitPaths)
        {
            services.AddMediaInfrastructureWithPaths(ManagedPaths(parent), toolRoot);
        }
        else
        {
            services.AddMediaInfrastructure(parent, toolRoot);
        }

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(toolRoot, provider.GetRequiredService<MediaToolOptions>().RootDirectory);
        Assert.False(Directory.Exists(parent));
    }

    [Fact]
    public void Explicit_registration_and_option_resolution_do_not_create_directories_or_database()
    {
        string parent = UncreatedParent();
        AppDataPaths paths = ManagedPaths(parent);
        var services = new ServiceCollection();

        AssertUncreated(parent, paths);
        services.AddMediaInfrastructureWithPaths(paths);
        AssertUncreated(parent, paths);

        using ServiceProvider provider = services.BuildServiceProvider();
        AssertUncreated(parent, paths);
        Assert.Same(paths, provider.GetRequiredService<IAppDataPathProvider>().GetPaths());
        AssertUncreated(parent, paths);

        // Only construct a context and inspect its options; never open or initialize it.
        AssertFactoryDatabase(provider, paths.DatabasePath);
        AssertUncreated(parent, paths);
    }

    [Fact]
    public void Explicit_null_paths_fail_before_any_service_is_registered()
    {
        var services = new ServiceCollection();

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(
            () => services.AddMediaInfrastructureWithPaths(null!));

        Assert.Equal("paths", exception.ParamName);
        Assert.Empty(services);
    }

    private static string UncreatedParent() => Path.Combine(
        Path.GetTempPath(), "tracefold-di-paths", Guid.NewGuid().ToString("N"));

    private static AppDataPaths ManagedPaths(string parent) => new(
        Path.Combine(parent, "managed-root"),
        Path.Combine(parent, "managed-root", "database", "space.db"),
        Path.Combine(parent, "separate-logs"),
        Path.Combine(parent, "separate-work"));

    private static void AssertLegacyPaths(ServiceProvider provider, string expectedRoot)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedRoot));
        var expected = new AppDataPaths(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));

        Assert.Equal(expected, provider.GetRequiredService<IAppDataPathProvider>().GetPaths());
        AssertFactoryDatabase(provider, expected.DatabasePath);
    }

    private static void AssertFactoryDatabase(ServiceProvider provider, string databasePath)
    {
        IDbContextFactory<MediaDesktopDbContext> factory = provider
            .GetRequiredService<IDbContextFactory<MediaDesktopDbContext>>();
        using MediaDesktopDbContext context = factory.CreateDbContext();
        string connectionString = Assert.IsType<string>(context.Database.GetConnectionString());
        var connection = new SqliteConnectionStringBuilder(connectionString);

        Assert.Equal(databasePath, connection.DataSource);
        Assert.Equal(SqliteOpenMode.ReadWriteCreate, connection.Mode);
        Assert.False(connection.Pooling);
    }

    private static void AssertUncreated(string parent, AppDataPaths paths)
    {
        Assert.False(Directory.Exists(parent));
        Assert.False(Directory.Exists(paths.RootDirectory));
        Assert.False(Directory.Exists(Path.GetDirectoryName(paths.DatabasePath)));
        Assert.False(File.Exists(paths.DatabasePath));
        Assert.False(File.Exists(Path.Combine(paths.RootDirectory, "media-desktop.db")));
        Assert.False(Directory.Exists(paths.LogsDirectory));
        Assert.False(Directory.Exists(paths.DefaultWorkDirectory));
    }

    private static void WithDataRootEnvironment(string? value, Action test)
    {
        string? original = Environment.GetEnvironmentVariable(
            LocalAppDataPathProvider.DataRootEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                LocalAppDataPathProvider.DataRootEnvironmentVariable, value);
            test();
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                LocalAppDataPathProvider.DataRootEnvironmentVariable, original);
        }
    }
}

// Environment-variable mutations must not overlap any other test collection.
[CollectionDefinition(InfrastructurePathRegistrationCollection.Name, DisableParallelization = true)]
public sealed class InfrastructurePathRegistrationCollection
{
    public const string Name = "Infrastructure path registration environment";
}
