using TraceFold.Media.Application.Settings;
using Xunit;

namespace TraceFold.Media.Application.Tests.Settings;

public sealed class DirectorySettingsBoundaryServiceTests
{
    [Theory]
    [InlineData("directory.managed_scope")]
    [InlineData("directory.managed_identity_unknown")]
    public async Task Boundary_rejection_precedes_all_directory_probes_and_save(string code)
    {
        var probe = new SpyProbe();
        var store = new MemoryStore();
        var boundary = new StubBoundary(new DirectorySettingsResult(
            false, null, [new SettingsError(code, "inbox", code)]));
        var service = new DirectorySettingsService(probe, store, boundary);

        DirectorySettingsResult result = await service.SaveAsync(
            Folders("outside"), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(code, Assert.Single(result.Errors).Code);
        Assert.Empty(probe.Paths);
        Assert.Null(store.Saved);
        Assert.False(boundary.Held);
    }

    [Fact]
    public async Task Canonical_boundary_folders_are_probed_with_guards_held_and_saved()
    {
        LibraryFolders canonical = Folders("canonical");
        var boundary = new StubBoundary(new DirectorySettingsResult(true, canonical, []));
        var probe = new SpyProbe { BeforeProbe = () => Assert.True(boundary.Held) };
        var store = new MemoryStore();
        var service = new DirectorySettingsService(probe, store, boundary);

        DirectorySettingsResult result = await service.SaveAsync(
            Folders("alias"), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(canonical, result.Folders);
        Assert.Equal(canonical, store.Saved);
        Assert.Equal(6, probe.Paths.Count);
        Assert.All(probe.Paths, path => Assert.Contains(path, new[]
        {
            canonical.InboxDirectory, canonical.LibraryDirectory, canonical.WorkDirectory
        }));
        Assert.False(boundary.Held);
    }

    [Fact]
    public async Task Legacy_constructor_still_allows_independent_external_folders()
    {
        var store = new MemoryStore();
        var service = new DirectorySettingsService(new SpyProbe(), store);

        DirectorySettingsResult result = await service.SaveAsync(
            Folders("legacy-external"), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(result.Folders, store.Saved);
    }

    [Fact]
    public async Task Loaded_library_root_is_bound_after_the_settings_store_read()
    {
        var store = new MemoryStore();
        LibraryFolders persisted = Folders("persisted");
        await store.SaveAsync(
            persisted,
            TestContext.Current.CancellationToken);
        var binder = new SpyRoleBinder();
        var service = new DirectorySettingsService(
            new SpyProbe(),
            store,
            currentLibraryRootRoleBinder: binder);

        LibraryFolders? loaded = await service.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(persisted, loaded);
        Assert.Equal(
            persisted.LibraryDirectory,
            Assert.Single(binder.Paths));
    }

    [Fact]
    public async Task Saved_library_root_is_bound_after_the_settings_store_write()
    {
        var store = new MemoryStore();
        var binder = new SpyRoleBinder();
        var service = new DirectorySettingsService(
            new SpyProbe(),
            store,
            currentLibraryRootRoleBinder: binder);

        DirectorySettingsResult result = await service.SaveAsync(
            Folders("saved"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(
            Assert.IsType<LibraryFolders>(store.Saved).LibraryDirectory,
            Assert.Single(binder.Paths));
    }

    private static LibraryFolders Folders(string leaf)
    {
        string root = Path.Combine(Path.GetTempPath(), "tracefold-boundary-fixture", leaf);
        return new(Path.Combine(root, "inbox"), Path.Combine(root, "library"), Path.Combine(root, "work"));
    }

    private sealed class StubBoundary(DirectorySettingsResult result) : IDirectorySettingsBoundary
    {
        public bool Held { get; private set; }
        public DirectorySettingsBoundaryCheck Check(LibraryFolders folders, CancellationToken cancellationToken)
        {
            Held = true;
            return new(result, new Guard(this));
        }
        private sealed class Guard(StubBoundary owner) : IDisposable
        {
            public void Dispose() => owner.Held = false;
        }
    }

    private sealed class SpyProbe : IDirectoryProbe
    {
        public Action? BeforeProbe { get; init; }
        public List<string> Paths { get; } = [];
        public ValueTask<bool> ExistsAsync(string path, CancellationToken cancellationToken) => Observe(path);
        public ValueTask<bool> CanWriteAsync(string path, CancellationToken cancellationToken) => Observe(path);
        private ValueTask<bool> Observe(string path)
        {
            BeforeProbe?.Invoke();
            Paths.Add(path);
            return ValueTask.FromResult(true);
        }
    }

    private sealed class MemoryStore : IDirectorySettingsStore
    {
        public LibraryFolders? Saved { get; private set; }
        public Task<LibraryFolders?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);
        public Task SaveAsync(LibraryFolders folders, CancellationToken cancellationToken)
        {
            Saved = folders;
            return Task.CompletedTask;
        }
    }

    private sealed class SpyRoleBinder : ICurrentLibraryRootRoleBinder
    {
        public List<string> Paths { get; } = [];

        public ValueTask BindCurrentLibraryRootAsync(
            string configuredLibraryDirectory,
            CancellationToken cancellationToken)
        {
            Paths.Add(configuredLibraryDirectory);
            return ValueTask.CompletedTask;
        }
    }
}
