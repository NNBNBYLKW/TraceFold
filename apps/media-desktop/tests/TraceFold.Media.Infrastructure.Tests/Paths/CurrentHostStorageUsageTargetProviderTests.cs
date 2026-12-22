using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Paths;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.StorageUsage;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Paths;

public sealed class CurrentHostStorageUsageTargetProviderTests
{
    [Fact]
    public async Task Managed_context_supplies_distinct_descriptor_roles()
    {
        string managedRoot = FixtureRoot("managed");
        SpaceContext context = Context(managedRoot);
        var lease = new FixtureLease(context);
        var folders = new LibraryFolders(
            Path.Combine(managedRoot, "inbox"),
            Path.Combine(managedRoot, "library"),
            Path.Combine(managedRoot, "work"));
        var settings = new FixedSettingsStore(folders);
        var provider = new CurrentHostStorageUsageTargetProvider(
            new FixedPathProvider(FixturePaths(FixtureRoot("legacy"))),
            settings,
            lease);

        IReadOnlyList<StorageUsageTarget> targets =
            await provider.LoadCurrentAsync(
                TestContext.Current.CancellationToken);

        AssertNineUniqueRoles(targets);
        Assert.Equal(1, settings.LoadCalls);
        AssertTarget(
            targets,
            StorageUsageRole.Inbox,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.InboxDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Library,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.LibraryDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Work,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.WorkDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Logs,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            Path.Combine(managedRoot, SpaceDescriptorContract.LogsDirectory));
        AssertTarget(
            targets,
            StorageUsageRole.Software,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            Path.Combine(
                managedRoot,
                SpaceDescriptorContract.SoftwareDirectory));
        AssertTarget(
            targets,
            StorageUsageRole.Cache,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            Path.Combine(managedRoot, SpaceDescriptorContract.CacheDirectory));
        string database = Path.Combine(
            managedRoot,
            SpaceDescriptorContract.DatabaseRelativePath.Replace(
                '/',
                Path.DirectorySeparatorChar));
        AssertTarget(
            targets,
            StorageUsageRole.Database,
            StorageUsageTargetKind.File,
            StorageUsageTargetState.Configured,
            database);
        AssertTarget(
            targets,
            StorageUsageRole.DatabaseWal,
            StorageUsageTargetKind.File,
            StorageUsageTargetState.Configured,
            database + "-wal");
        AssertTarget(
            targets,
            StorageUsageRole.DatabaseShm,
            StorageUsageTargetKind.File,
            StorageUsageTargetState.Configured,
            database + "-shm");
    }

    [Fact]
    public async Task Legacy_host_never_invents_software_or_cache_paths()
    {
        AppDataPaths paths = FixturePaths(FixtureRoot("legacy"));
        var folders = new LibraryFolders(
            Path.Combine(paths.RootDirectory, "inbox"),
            Path.Combine(paths.RootDirectory, "library"),
            Path.Combine(paths.RootDirectory, "work"));
        var provider = new CurrentHostStorageUsageTargetProvider(
            new FixedPathProvider(paths),
            new FixedSettingsStore(folders));

        IReadOnlyList<StorageUsageTarget> targets =
            await provider.LoadCurrentAsync(
                TestContext.Current.CancellationToken);

        AssertNineUniqueRoles(targets);
        AssertTarget(
            targets,
            StorageUsageRole.Inbox,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.InboxDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Library,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.LibraryDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Work,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.WorkDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Software,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.NotConfigured,
            null);
        AssertTarget(
            targets,
            StorageUsageRole.Cache,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.NotConfigured,
            null);
        AssertTarget(
            targets,
            StorageUsageRole.Database,
            StorageUsageTargetKind.File,
            StorageUsageTargetState.Configured,
            paths.DatabasePath);
    }

    [Fact]
    public async Task Missing_folder_settings_do_not_fall_back_to_role_defaults()
    {
        AppDataPaths paths = FixturePaths(FixtureRoot("legacy"));
        var provider = new CurrentHostStorageUsageTargetProvider(
            new FixedPathProvider(paths),
            new FixedSettingsStore(null));

        IReadOnlyList<StorageUsageTarget> targets =
            await provider.LoadCurrentAsync(
                TestContext.Current.CancellationToken);

        AssertNineUniqueRoles(targets);
        foreach (StorageUsageRole role in new[]
        {
            StorageUsageRole.Inbox,
            StorageUsageRole.Library,
            StorageUsageRole.Work
        })
        {
            AssertTarget(
                targets,
                role,
                StorageUsageTargetKind.Directory,
                StorageUsageTargetState.NotConfigured,
                null);
        }
    }

    [Fact]
    public async Task Settings_failure_marks_only_dependent_roles_unknown()
    {
        AppDataPaths paths = FixturePaths(FixtureRoot("legacy"));
        var provider = new CurrentHostStorageUsageTargetProvider(
            new FixedPathProvider(paths),
            new ThrowingSettingsStore());

        IReadOnlyList<StorageUsageTarget> targets =
            await provider.LoadCurrentAsync(
                TestContext.Current.CancellationToken);

        AssertNineUniqueRoles(targets);
        foreach (StorageUsageRole role in new[]
        {
            StorageUsageRole.Inbox,
            StorageUsageRole.Library,
            StorageUsageRole.Work
        })
        {
            AssertTarget(
                targets,
                role,
                StorageUsageTargetKind.Directory,
                StorageUsageTargetState.Unknown,
                null);
        }

        AssertTarget(
            targets,
            StorageUsageRole.Logs,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            paths.LogsDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Database,
            StorageUsageTargetKind.File,
            StorageUsageTargetState.Configured,
            paths.DatabasePath);
    }

    [Fact]
    public void Storage_graph_resolves_without_scanning_or_creating_paths()
    {
        AppDataPaths paths = FixturePaths(FixtureRoot("composition"));
        var services = new ServiceCollection();
        services.AddMediaApplication();
        services.AddMediaInfrastructureWithPaths(paths);
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<CurrentHostStorageUsageTargetProvider>(
            provider.GetRequiredService<IStorageUsageTargetProvider>());
        Assert.IsType<FileSystemStorageUsageProbe>(
            provider.GetRequiredService<IStorageUsageProbe>());
        StorageUsageService concrete =
            provider.GetRequiredService<StorageUsageService>();
        Assert.Same(
            concrete,
            provider.GetRequiredService<IStorageUsageService>());
        Assert.False(Directory.Exists(paths.RootDirectory));
    }

    [Fact]
    public async Task Canceled_target_load_does_not_read_or_bind_settings()
    {
        AppDataPaths paths = FixturePaths(FixtureRoot("canceled"));
        var settings = new FixedSettingsStore(null);
        var provider = new CurrentHostStorageUsageTargetProvider(
            new FixedPathProvider(paths),
            settings);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.LoadCurrentAsync(cancellation.Token));

        Assert.Equal(0, settings.LoadCalls);
        Assert.False(Directory.Exists(paths.RootDirectory));
    }

    [Fact]
    public async Task Missing_database_is_not_created_by_target_load()
    {
        using TestDirectory root = TestDirectory.Create();
        AppDataPaths paths = FixturePaths(root.Path);
        var services = new ServiceCollection();
        services.AddMediaInfrastructureWithPaths(paths);
        using ServiceProvider provider = services.BuildServiceProvider();
        IStorageUsageTargetProvider targets =
            provider.GetRequiredService<IStorageUsageTargetProvider>();

        IReadOnlyList<StorageUsageTarget> result =
            await targets.LoadCurrentAsync(
                TestContext.Current.CancellationToken);

        Assert.False(File.Exists(paths.DatabasePath));
        AssertTarget(
            result,
            StorageUsageRole.Inbox,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Unknown,
            null);
        AssertTarget(
            result,
            StorageUsageRole.Database,
            StorageUsageTargetKind.File,
            StorageUsageTargetState.Configured,
            paths.DatabasePath);
    }

    [Fact]
    public async Task Settings_snapshot_read_preserves_database_bytes()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        string root = Path.GetDirectoryName(database.DatabasePath)!;
        var folders = new LibraryFolders(
            Path.Combine(root, "inbox"),
            Path.Combine(root, "library"),
            Path.Combine(root, "work"));
        await new EfDirectorySettingsStore(database.CreateContextFactory())
            .SaveAsync(folders, TestContext.Current.CancellationToken);
        byte[] before = await File.ReadAllBytesAsync(
            database.DatabasePath,
            TestContext.Current.CancellationToken);
        AppDataPaths paths = new(
            root,
            database.DatabasePath,
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));
        var services = new ServiceCollection();
        services.AddMediaInfrastructureWithPaths(paths);
        using ServiceProvider provider = services.BuildServiceProvider();

        IReadOnlyList<StorageUsageTarget> targets = await provider
            .GetRequiredService<IStorageUsageTargetProvider>()
            .LoadCurrentAsync(TestContext.Current.CancellationToken);
        byte[] after = await File.ReadAllBytesAsync(
            database.DatabasePath,
            TestContext.Current.CancellationToken);

        Assert.Equal(before, after);
        AssertTarget(
            targets,
            StorageUsageRole.Inbox,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.InboxDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Library,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.LibraryDirectory);
        AssertTarget(
            targets,
            StorageUsageRole.Work,
            StorageUsageTargetKind.Directory,
            StorageUsageTargetState.Configured,
            folders.WorkDirectory);
    }

    private static void AssertNineUniqueRoles(
        IReadOnlyList<StorageUsageTarget> targets)
    {
        Assert.Equal(9, targets.Count);
        Assert.Equal(
            Enum.GetValues<StorageUsageRole>(),
            targets.Select(target => target.Role));
    }

    private static void AssertTarget(
        IReadOnlyList<StorageUsageTarget> targets,
        StorageUsageRole role,
        StorageUsageTargetKind kind,
        StorageUsageTargetState state,
        string? path)
    {
        StorageUsageTarget target = Assert.Single(
            targets,
            item => item.Role == role);
        Assert.Equal(kind, target.Kind);
        Assert.Equal(state, target.State);
        Assert.Equal(
            path is null ? null : Path.GetFullPath(path),
            target.FullPath);
    }

    private static SpaceContext Context(string root)
    {
        var descriptor = new SpaceDescriptor(
            new SpaceId(Guid.NewGuid()),
            "Managed fixture");
        return new SpaceContext(
            descriptor,
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('1', 32)),
                root,
                [],
                ancestryVerified: false),
            new string('A', 64));
    }

    private static AppDataPaths FixturePaths(string root) =>
        new(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));

    private static string FixtureRoot(string name) =>
        Path.Combine(
            Path.GetTempPath(),
            $"tracefold-storage-{name}-{Guid.NewGuid():N}");

    private sealed class FixedPathProvider(AppDataPaths paths)
        : IAppDataPathProvider
    {
        public AppDataPaths GetPaths() => paths;
    }

    private sealed class FixedSettingsStore(LibraryFolders? folders)
        : IDirectorySettingsStore
    {
        public int LoadCalls { get; private set; }

        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadCalls++;
            return Task.FromResult(folders);
        }

        public Task SaveAsync(
            LibraryFolders value,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "The storage target provider must not save settings.");
    }

    private sealed class ThrowingSettingsStore : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromException<LibraryFolders?>(
                new IOException("fixture settings unreadable"));

        public Task SaveAsync(
            LibraryFolders value,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "The storage target provider must not save settings.");
    }

    private sealed class FixtureLease(SpaceContext context)
        : IRootClaimLease
    {
        public SpaceContext Context => context;

        public RootClaimLeaseReference Reference { get; } =
            new(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                context.DataRoot.Identity);

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
