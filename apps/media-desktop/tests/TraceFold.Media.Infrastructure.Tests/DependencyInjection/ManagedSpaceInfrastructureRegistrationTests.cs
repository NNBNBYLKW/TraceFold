using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Software;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Settings;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.DependencyInjection;

public sealed class ManagedSpaceInfrastructureRegistrationTests
{
    [Fact]
    public void Managed_registration_is_inert_uses_guarded_store_and_readwrite_without_create()
    {
        var fixture = new ManagedSettingsFixture();
        AppDataPaths paths = Paths(fixture.Root);
        var services = new ServiceCollection();
        services.AddSingleton<IRootIdentityProbe>(fixture);

        Assert.Same(services, services.AddMediaManagedSpaceInfrastructure(paths, fixture.Lease));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IDirectorySettingsStore));
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.IsType<ManagedDirectorySettingsStore>(provider.GetRequiredService<IDirectorySettingsStore>());
        Assert.IsType<ManagedSpaceDirectorySettingsBoundary>(provider.GetRequiredService<IDirectorySettingsBoundary>());
        Assert.Same(paths, provider.GetRequiredService<IAppDataPathProvider>().GetPaths());
        using MediaDesktopDbContext context = provider.GetRequiredService<IDbContextFactory<MediaDesktopDbContext>>().CreateDbContext();
        var connection = new SqliteConnectionStringBuilder(Assert.IsType<string>(context.Database.GetConnectionString()));

        Assert.Equal(paths.DatabasePath, connection.DataSource);
        Assert.Equal(SqliteOpenMode.ReadWrite, connection.Mode);
        Assert.False(connection.Pooling);
        Assert.Equal(0, fixture.ProbeCalls);
        Assert.False(Directory.Exists(fixture.Root));
        Assert.False(File.Exists(paths.DatabasePath));
    }

    [Theory]
    [InlineData("root")]
    [InlineData("database")]
    [InlineData("logs")]
    [InlineData("work")]
    public void Mismatched_managed_paths_fail_before_registration_or_probe(string field)
    {
        var fixture = new ManagedSettingsFixture();
        AppDataPaths paths = Paths(fixture.Root);
        string outside = Path.Combine(fixture.Root, "..", "outside");
        paths = field switch
        {
            "root" => paths with { RootDirectory = outside },
            "database" => paths with { DatabasePath = Path.Combine(fixture.Root, "media-desktop.db") },
            "logs" => paths with { LogsDirectory = outside },
            _ => paths with { DefaultWorkDirectory = outside }
        };
        var services = new ServiceCollection();

        ManagedDirectorySettingsException exception = Assert.Throws<ManagedDirectorySettingsException>(
            () => services.AddMediaManagedSpaceInfrastructure(paths, fixture.Lease));

        Assert.Equal("directory.managed_paths_mismatch", exception.Code);
        Assert.Empty(services);
        Assert.Equal(0, fixture.ProbeCalls);
    }

    [Fact]
    public void Null_or_inconsistent_lease_is_rejected_without_registration()
    {
        var fixture = new ManagedSettingsFixture();
        AppDataPaths paths = Paths(fixture.Root);
        var services = new ServiceCollection();
        Assert.Throws<ArgumentNullException>(() => services.AddMediaManagedSpaceInfrastructure(paths, null!));
        var lease = new FixtureLease(fixture.Context)
        {
            Reference = new RootClaimLeaseReference(Guid.NewGuid(), Guid.NewGuid(), fixture.Context.SpaceId,
                ManagedSettingsFixture.Identity(99))
        };

        ManagedDirectorySettingsException exception = Assert.Throws<ManagedDirectorySettingsException>(
            () => services.AddMediaManagedSpaceInfrastructure(paths, lease));

        Assert.Equal("directory.managed_lease_mismatch", exception.Code);
        Assert.Empty(services);
    }

    [Fact]
    public async Task Managed_registration_captures_the_live_owner_without_a_second_registration()
    {
        var fixture = new ManagedSettingsFixture();
        AppDataPaths paths = Paths(fixture.Root);
        var lease = new OperationsLease(fixture.Context);
        var services = new ServiceCollection();
        services.AddSingleton<IRootIdentityProbe>(fixture);
        services.AddMediaManagedSpaceInfrastructure(paths, lease);
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<IManagedSpaceOperations>());
        IUserDataProtectionRestoreOperationFactory factory =
            provider.GetRequiredService<
                IUserDataProtectionRestoreOperationFactory>();
        Assert.IsType<ManagedUserDataProtectionRestoreOperationFactory>(
            factory);

        using IUserDataProtectionRestoreOperation operation =
            await factory.AcquireAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(1, lease.CreateCalls);
        Assert.Equal(
            ManagedWorkRootPurpose.RestoreStaging,
            lease.LastPurpose);
        Assert.Equal(
            Path.Combine(fixture.Root, "contents"),
            operation.StagingDirectory);
        Assert.False(Directory.Exists(fixture.Root));
    }

    [Fact]
    public async Task Managed_operations_scope_registers_inert_software_import_singletons()
    {
        var fixture = new ManagedSettingsFixture();
        AppDataPaths paths = Paths(fixture.Root);
        var lease = new OperationsLease(fixture.Context);
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                @"T:\explicit-software-registry",
                "S-1-5-21-1-2-3-1001"),
            new NeverResolve(),
            Guid.Parse(
                "55555555-5555-4555-8555-555555555555"));
        var services = new ServiceCollection();
        services.AddSingleton<IRootIdentityProbe>(fixture);
        services.AddSingleton(coordinator);

        services.AddMediaManagedSpaceInfrastructure(
            paths,
            lease);

        await using ServiceProvider provider =
            services.BuildServiceProvider();
        Assert.Null(provider.GetService<IRootClaimLease>());
        Assert.Null(provider.GetService<IManagedSpaceOperations>());
        Assert.IsType<SoftwarePackageInspector>(
            provider.GetRequiredService<
                ISoftwarePackageInspector>());
        Assert.IsType<SoftwarePackageStager>(
            provider.GetRequiredService<
                ISoftwarePackageStager>());
        Assert.IsType<SoftwareImportPublisher>(
            provider.GetRequiredService<
                ISoftwareImportPublisher>());
        ISoftwarePackageImportService service =
            provider.GetRequiredService<
                ISoftwarePackageImportService>();
        Assert.IsType<SoftwarePackageImportService>(service);
        Assert.Same(
            service,
            provider.GetRequiredService<
                ISoftwarePackageImportService>());
        Assert.IsType<EfSoftwareLaunchLedgerStore>(
            provider.GetRequiredService<
                ISoftwareLaunchLedgerReader>());
        ISoftwareLaunchAdmissionGate admission =
            provider.GetRequiredService<
                ISoftwareLaunchAdmissionGate>();
        Assert.IsType<SoftwareLaunchAdmissionCoordinator>(admission);
        Assert.Same(
            admission,
            provider.GetRequiredService<
                ISoftwareLaunchAdmissionGate>());
        Assert.False(Directory.Exists(fixture.Root));
        Assert.False(File.Exists(paths.DatabasePath));
    }

    [Fact]
    public void Relocation_recovery_catalog_registration_is_inert()
    {
        var resolver = new NeverResolve();
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(
                @"T:\explicit-fixture-registry",
                "S-1-5-21-1-2-3-1001"),
            resolver,
            Guid.Parse("44444444-4444-4444-8444-444444444444"));
        var services = new ServiceCollection();

        Assert.Same(
            services,
            services.AddMediaManagedSpaceRelocationInfrastructure(
                coordinator));
        Assert.Equal(0, resolver.Calls);
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.IsType<ManagedSpaceRelocationRecoveryCatalog>(
            provider.GetRequiredService<
                IManagedSpaceRelocationRecoveryCatalog>());
        Assert.Same(
            provider.GetRequiredService<
                IManagedSpaceRelocationRecoveryCatalog>(),
            provider.GetRequiredService<
                IManagedSpaceRelocationRecoveryCatalog>());
        Assert.IsType<ManagedSpaceRelocationRecoveryFactory>(
            provider.GetRequiredService<
                IManagedSpaceRelocationRecoveryFactory>());
        Assert.Same(
            provider.GetRequiredService<
                IManagedSpaceRelocationRecoveryFactory>(),
            provider.GetRequiredService<
                IManagedSpaceRelocationRecoveryFactory>());
        Assert.Equal(0, resolver.Calls);
    }

    private static AppDataPaths Paths(string root) => new(root,
        Path.Combine(root, SpaceDescriptorContract.DatabaseDirectory, "space.db"),
        Path.Combine(root, SpaceDescriptorContract.LogsDirectory),
        Path.Combine(root, SpaceDescriptorContract.WorkDirectory));

    private sealed class OperationsLease(SpaceContext context)
        : IRootClaimLease, IManagedSpaceOperations
    {
        public int CreateCalls { get; private set; }

        public ManagedWorkRootPurpose? LastPurpose { get; private set; }

        public SpaceContext Context => context;

        public RootClaimLeaseReference Reference { get; } =
            new(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                context.DataRoot.Identity);

        public ValueTask<IManagedSpaceOperation>
            CreateOwnedWorkRootAsync(
                ManagedWorkRootPurpose purpose,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CreateCalls++;
            LastPurpose = purpose;
            return ValueTask.FromResult<IManagedSpaceOperation>(
                new Operation(context));
        }

        public ValueTask<IManagedSpaceOperation>
            CreateOwnedBackupRootAsync(
                string existingDestinationParent,
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Operation(SpaceContext context)
        : IManagedSpaceOperation
    {
        public Guid OperationId { get; } = Guid.NewGuid();

        public ManagedWorkRootPurpose Purpose =>
            ManagedWorkRootPurpose.RestoreStaging;

        public RootIdentitySnapshot Root => context.DataRoot;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        public int Calls { get; private set; }

        public IRootIdentityHandle Resolve(string directoryPath)
        {
            _ = directoryPath;
            Calls++;
            throw new InvalidOperationException(
                "The registration must remain inert.");
        }
    }
}
