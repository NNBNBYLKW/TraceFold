using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Software.Launch;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Import;

/// <summary>Pure query/policy substitutes. No path exists or capability is minted.</summary>
public sealed class SoftwareLibraryProjectionTests
{
    [Fact]
    public async Task Mixed_roots_are_probed_separately_and_preserve_original_card_order()
    {
        LibraryAssetDto software = Software();
        LibraryAssetDto image = software with { Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            MediaKind = MediaKind.Image, EntryKind = LibraryAssetEntryKind.File, StorageRoot = LibraryStorageRoot.Library };
        var probe = new Probe();
        var settings = new Settings();
        var service = new LibraryQueryService(new QueryStore([software, image]), settings, probe, new Roots());
        IReadOnlyList<LibraryAssetDto> result = await service.SearchAsync(LibraryQuery.Default, CancellationToken.None);
        Assert.Equal(new[] { software.Id, image.Id }, result.Select(card => card.Id));
        Assert.Equal(new[] { LibraryStorageRoot.Software, LibraryStorageRoot.Library }, probe.Calls.Select(call => call.Root));
        Assert.Equal("T:/software-role-never-opened", probe.Calls[0].Directory);
        Assert.Equal("T:/library-role-never-opened", probe.Calls[1].Directory);
        Assert.All(result, card => Assert.Equal(LibraryAssetAvailability.Available, card.Availability));
    }

    [Fact]
    public async Task Missing_software_role_does_not_fall_back_to_library_or_a_file_probe()
    {
        var settings = new Settings();
        var probe = new Probe();
        var service = new LibraryQueryService(new QueryStore([Software()]), settings, probe);
        LibraryAssetDto card = Assert.Single(await service.SearchAsync(LibraryQuery.Default, CancellationToken.None));
        Assert.Equal(LibraryAssetAvailability.Unknown, card.Availability);
        Assert.Equal(0, settings.Loads);
        Assert.Empty(probe.Calls);
        ILibraryAvailabilityProbe legacy = new LegacyProbe();
        IReadOnlyList<LibraryAssetAvailability> states = await legacy.ProbeStorageRootAsync("T:/software-never-opened",
            LibraryStorageRoot.Software, [new("payload", LibraryAssetEntryKind.SoftwarePackage, LibraryStorageRoot.Software)],
            CancellationToken.None);
        Assert.Equal(LibraryAssetAvailability.Unknown, Assert.Single(states));
    }

    [Fact]
    public async Task Software_with_default_library_root_is_rejected_before_any_settings_or_probe()
    {
        var settings = new Settings();
        var probe = new Probe();
        var service = new LibraryQueryService(new QueryStore([Software() with { StorageRoot = LibraryStorageRoot.Library }]), settings, probe);
        LibraryAssetDto card = Assert.Single(await service.SearchAsync(LibraryQuery.Default, CancellationToken.None));
        Assert.Equal(LibraryAssetAvailability.InvalidPath, card.Availability);
        Assert.Empty(probe.Calls);
        Assert.Equal(0, settings.Loads);
    }

    [Fact]
    public async Task Legacy_missing_record_route_cannot_probe_or_remove_a_software_package()
    {
        var probe = new Probe();
        var removal = new RemovalStore();
        var service = new LibraryMissingRecordService(new QueryStore([Software()]), new Settings(), probe, removal);
        Assert.Empty((await service.SearchAsync(new LibraryMissingRecordQuery(null), CancellationToken.None)).Items);
        LibraryRemoveMissingResult result = await service.RemoveAsync(new(Software().Id, 0, "T:/software-never-opened",
            "payload", 1, LibraryStorageRoot.Software), CancellationToken.None);
        Assert.False(result.Succeeded);
        Assert.Equal(LibraryMissingRemoveErrorCodes.UnsupportedStorage, result.ErrorCode);
        Assert.Equal(0, removal.Calls);
        Assert.Empty(probe.Calls);
    }

    [Theory]
    [InlineData(false, LibraryLifecycleStatus.Blocked)]
    [InlineData(true, LibraryLifecycleStatus.Ready)]
    public async Task Software_lifecycle_requires_explicit_package_support_and_paths_are_root_qualified(bool supported,
        LibraryLifecycleStatus expected)
    {
        var store = new LifecycleStore(supported);
        var service = new LibraryLifecycleService(store, new ClearLedger());
        LibraryLifecycleResult result = await service.PreviewAsync(new(store.Scope,
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), Software().Id, LibraryLifecycleAction.Archive, 0, 1), CancellationToken.None);
        Assert.Equal(expected, result.Status);
        if (!supported) Assert.Equal(LibraryLifecycleCode.UnsupportedStorage, Assert.Single(result.Issues).Code);
        Assert.Equal(0, store.Commits);
    }

    private static LibraryAssetDto Software() => new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Package", "Package",
        MediaKind.Software, new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero), RelativePath: "payload",
        EntryKind: LibraryAssetEntryKind.SoftwarePackage, LifecycleVersion: 1,
        LifecycleState: LibraryLifecycleState.Active, StorageRoot: LibraryStorageRoot.Software);

    private sealed class QueryStore(IReadOnlyList<LibraryAssetDto> cards) : ILibraryQueryStore
    {
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(LibraryQuery query, CancellationToken ct) => Task.FromResult(cards);
        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(Guid id, CancellationToken ct) => Task.FromResult<LibraryAssetDetailsDto?>(null);
    }
    private sealed class Settings : IDirectorySettingsStore
    {
        public int Loads { get; private set; }
        public Task<LibraryFolders?> LoadAsync(CancellationToken ct)
        { Loads++; return Task.FromResult<LibraryFolders?>(new("T:/inbox-never-opened", "T:/library-role-never-opened", "T:/work-never-opened")); }
        public Task SaveAsync(LibraryFolders folders, CancellationToken ct) => throw new InvalidOperationException("read only");
    }
    private sealed class Roots : ILibraryStorageRootProvider
    {
        public ValueTask<string?> GetRootDirectoryAsync(LibraryStorageRoot root, CancellationToken ct) =>
            ValueTask.FromResult<string?>(root == LibraryStorageRoot.Software ? "T:/software-role-never-opened" : null);
    }
    private sealed class Probe : ILibraryAvailabilityProbe
    {
        public List<(LibraryStorageRoot Root, string Directory)> Calls { get; } = [];
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(string root, IReadOnlyList<string> paths, CancellationToken ct) =>
            throw new InvalidOperationException("must preserve kind/root");
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeStorageRootAsync(string directory, LibraryStorageRoot root,
            IReadOnlyList<LibraryAvailabilityEntry> entries, CancellationToken ct)
        {
            Assert.All(entries, item => Assert.Equal(root, item.StorageRoot));
            Calls.Add((root, directory));
            return ValueTask.FromResult<IReadOnlyList<LibraryAssetAvailability>>(entries.Select(_ => LibraryAssetAvailability.Available).ToArray());
        }
    }
    private sealed class LegacyProbe : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(string root, IReadOnlyList<string> paths, CancellationToken ct) =>
            throw new InvalidOperationException("must not treat software as a file");
    }
    private sealed class RemovalStore : ILibraryMissingRecordStore
    {
        public int Calls { get; private set; }
        public Task<LibraryRemoveMissingResult> RemoveAsync(LibraryRemoveMissingRequest request, CancellationToken ct)
        { Calls++; return Task.FromResult(new LibraryRemoveMissingResult(true, null)); }
    }
    private sealed class LifecycleStore(bool supported) : ILibraryLifecycleStore
    {
        public LibraryLifecycleHostScope Scope { get; } = new(SpaceIdentityState.LegacyUnassigned, default,
            Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"));
        public int Commits { get; private set; }
        public Task<LibraryLifecycleHostScope> GetScopeAsync(CancellationToken ct) => Task.FromResult(Scope);
        public Task<LibraryLifecycleRecordedOperation?> FindOperationAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<LibraryLifecycleRecordedOperation?>(null);
        public Task<LibraryLifecycleSnapshot?> InspectAsync(Guid id, CancellationToken ct) => Task.FromResult<LibraryLifecycleSnapshot?>(
            new(new(Scope, id, 0, 1, new(MediaKind.Software, LibraryAssetEntryKind.SoftwarePackage, new string('A', 64), 3),
                    "PAYLOAD", LibraryStorageRoot.Software), LibraryLifecycleState.Active, LibraryLifecycleAccess.Permitted,
                LibraryLifecycleContentState.Matches, LibraryLifecyclePathState.ReservedForAsset, id, true,
                [new(LibraryLifecycleBlockerKind.ReaderUse, Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
                    Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd"), "PAYLOAD", LibraryStorageRoot.Library)], supported));
        public Task<LibraryLifecycleStoreResult> TryCommitAsync(LibraryLifecyclePreview preview, CancellationToken ct)
        { Commits++; throw new InvalidOperationException("preview only"); }
    }
    private sealed class ClearLedger : ISoftwareLaunchLedgerReader
    {
        public Task<SoftwareLaunchLedgerRecord?> FindAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<SoftwareLaunchLedgerRecord?>(null);
        public Task<SoftwareLaunchLedgerActivityObservation> ReadNonterminalAsync(SoftwareLaunchLedgerActivityQuery query,
            CancellationToken ct) => Task.FromResult(new SoftwareLaunchLedgerActivityObservation(true, []));
    }
}
