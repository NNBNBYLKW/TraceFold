using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Settings;

public sealed class ManagedDirectorySettingsBoundaryTests
{
    [Fact]
    public void Construction_is_inert_and_same_physical_alias_returns_fixed_canonical_roles()
    {
        var fixture = new ManagedSettingsFixture();
        var policy = fixture.Policy();
        Assert.Equal(0, fixture.ProbeCalls);
        string alias = Path.GetFullPath(Path.Combine(fixture.Root, "..", "alias-inbox"));
        fixture.Directories[alias] = fixture.Directories[fixture.Folders.InboxDirectory];

        using (DirectorySettingsBoundaryCheck check = policy.Check(
            fixture.Folders with { InboxDirectory = alias }, TestContext.Current.CancellationToken))
        {
            Assert.True(check.Result.Succeeded);
            Assert.Equal(fixture.Folders, check.Result.Folders);
            Assert.True(fixture.LiveHandles > 0);
        }
        Assert.Equal(0, fixture.LiveHandles);
    }

    [Theory]
    [InlineData("external")]
    [InlineData("alias-outside")]
    [InlineData("fixed-role-reparse")]
    [InlineData("wrong-role")]
    [InlineData("nested-role")]
    [InlineData("unknown")]
    [InlineData("alias-unknown")]
    [InlineData("probe-throws")]
    [InlineData("missing")]
    [InlineData("unverified-ancestry")]
    [InlineData("changed-root")]
    public async Task Unsafe_physical_evidence_fails_before_write_probe_or_inner_save(string scenario)
    {
        var fixture = new ManagedSettingsFixture();
        LibraryFolders folders = fixture.UnsafeFolders(scenario);
        var writeProbe = new CountingDirectoryProbe();
        var inner = new FixtureSettingsStore();
        var policy = fixture.Policy();
        var guarded = new ManagedDirectorySettingsStore(inner, policy);
        var service = new DirectorySettingsService(writeProbe, guarded, policy);

        DirectorySettingsResult result = await service.SaveAsync(folders, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, error => error.Code is
            "directory.managed_scope" or "directory.managed_identity_unknown");
        Assert.Equal(0, writeProbe.Calls);
        Assert.Equal(0, inner.SaveCalls);
        ManagedDirectorySettingsException exception = await Assert.ThrowsAsync<ManagedDirectorySettingsException>(
            () => guarded.SaveAsync(folders, TestContext.Current.CancellationToken));
        Assert.Equal(Assert.Single(result.Errors).Code, exception.Code);
        Assert.Equal(0, inner.SaveCalls);
        Assert.Equal(0, fixture.LiveHandles);
    }

    [Theory]
    [InlineData("external", "directory.managed_scope")]
    [InlineData("alias-outside", "directory.managed_scope")]
    [InlineData("unknown", "directory.managed_identity_unknown")]
    [InlineData("fixed-role-reparse", "directory.managed_scope")]
    public async Task Guarded_load_never_returns_unsafe_folders_to_worker_consumers(string scenario, string code)
    {
        var fixture = new ManagedSettingsFixture();
        var inner = new FixtureSettingsStore { Value = fixture.UnsafeFolders(scenario) };
        var store = new ManagedDirectorySettingsStore(inner, fixture.Policy());

        ManagedDirectorySettingsException exception = await Assert.ThrowsAsync<ManagedDirectorySettingsException>(
            () => store.LoadAsync(TestContext.Current.CancellationToken));

        Assert.Equal(code, exception.Code);
        Assert.Equal(0, inner.SaveCalls);
        Assert.Equal(0, fixture.LiveHandles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Null_or_completely_unconfigured_load_is_null_without_probes(bool empty)
    {
        var fixture = new ManagedSettingsFixture();
        var inner = new FixtureSettingsStore { Value = empty ? new("", " ", "") : null };
        var store = new ManagedDirectorySettingsStore(inner, fixture.Policy());

        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ProbeCalls);
        Assert.Equal(0, inner.SaveCalls);
    }

    [Fact]
    public async Task Guarded_load_and_save_canonicalize_aliases_and_retain_guards_through_inner_save()
    {
        var fixture = new ManagedSettingsFixture();
        string alias = Path.GetFullPath(Path.Combine(fixture.Root, "..", "same-physical-inbox"));
        fixture.Directories[alias] = fixture.Directories[fixture.Folders.InboxDirectory];
        LibraryFolders aliases = fixture.Folders with { InboxDirectory = alias };
        var inner = new FixtureSettingsStore
        {
            Value = aliases,
            BeforeSave = () => Assert.True(fixture.LiveHandles > 0)
        };
        var store = new ManagedDirectorySettingsStore(inner, fixture.Policy());

        Assert.Equal(fixture.Folders, await store.LoadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.LiveHandles);
        await store.SaveAsync(aliases, TestContext.Current.CancellationToken);

        Assert.Equal(fixture.Folders, inner.Value);
        Assert.Equal(1, inner.SaveCalls);
        Assert.Equal(0, fixture.LiveHandles);
    }

    [Fact]
    public async Task Partial_configuration_is_rejected_without_saving_or_creating_defaults()
    {
        var fixture = new ManagedSettingsFixture();
        var inner = new FixtureSettingsStore { Value = fixture.Folders with { WorkDirectory = "" } };
        var store = new ManagedDirectorySettingsStore(inner, fixture.Policy());

        await Assert.ThrowsAsync<ManagedDirectorySettingsException>(() => store.LoadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, inner.SaveCalls);
        Assert.Equal(0, fixture.LiveHandles);
    }

    private sealed class CountingDirectoryProbe : IDirectoryProbe
    {
        public int Calls { get; private set; }
        public ValueTask<bool> ExistsAsync(string path, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(true);
        }
        public ValueTask<bool> CanWriteAsync(string path, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(true);
        }
    }
}

// Supplied identity/lease fixtures only. These never prove native resolution or OS exclusion.
internal sealed class ManagedSettingsFixture : IRootIdentityProbe
{
    public ManagedSettingsFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "tracefold-managed-fixture", Guid.NewGuid().ToString("N"));
        RootIdentity volume = Identity(1);
        var root = new RootIdentitySnapshot(Identity(2), Root, [volume], true);
        Context = new SpaceContext(new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Fixture"), root, new string('A', 64));
        Lease = new FixtureLease(Context);
        Folders = new(Path.Combine(Root, "inbox"), Path.Combine(Root, "library"), Path.Combine(Root, "work"));
        Directories[Root] = root;
        Directories[Folders.InboxDirectory] = new(Identity(3), Folders.InboxDirectory, [root.Identity, volume], true);
        Directories[Folders.LibraryDirectory] = new(Identity(4), Folders.LibraryDirectory, [root.Identity, volume], true);
        Directories[Folders.WorkDirectory] = new(Identity(5), Folders.WorkDirectory, [root.Identity, volume], true);
    }

    public string Root { get; }
    public SpaceContext Context { get; }
    public FixtureLease Lease { get; }
    public LibraryFolders Folders { get; }
    public Dictionary<string, RootIdentitySnapshot> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RootIdentityProbeState> Failures { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ThrowPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int ProbeCalls { get; private set; }
    public int LiveHandles { get; private set; }
    public ManagedSpaceDirectorySettingsBoundary Policy() => new(Lease, this);

    public LibraryFolders UnsafeFolders(string scenario)
    {
        string outside = Path.GetFullPath(Path.Combine(Root, "..", "outside"));
        var external = new RootIdentitySnapshot(Identity(9), Path.GetFullPath(outside), [Identity(1)], true);
        switch (scenario)
        {
            case "external":
                Directories[outside] = external;
                return Folders with { InboxDirectory = outside };
            case "alias-outside":
                string alias = Path.Combine(Root, "alias-outside");
                Directories[alias] = external;
                return Folders with { InboxDirectory = alias };
            case "fixed-role-reparse":
                Directories[Folders.InboxDirectory] = external;
                break;
            case "wrong-role":
                return Folders with { InboxDirectory = Folders.LibraryDirectory };
            case "nested-role":
                string nested = Path.Combine(Folders.InboxDirectory, "nested");
                Directories[nested] = new(Identity(8), nested,
                    [Identity(3), Identity(2), Identity(1)], true);
                return Folders with { InboxDirectory = nested };
            case "unknown":
                Failures[Folders.InboxDirectory] = RootIdentityProbeState.Unknown;
                break;
            case "alias-unknown":
                string unknown = Path.Combine(Root, "alias-unknown");
                Failures[unknown] = RootIdentityProbeState.Unknown;
                return Folders with { InboxDirectory = unknown };
            case "probe-throws":
                ThrowPaths.Add(Folders.InboxDirectory);
                break;
            case "missing":
                Failures[Folders.InboxDirectory] = RootIdentityProbeState.NotFound;
                break;
            case "unverified-ancestry":
                Directories[Folders.InboxDirectory] = new(Identity(3), Folders.InboxDirectory, [], false);
                break;
            case "changed-root":
                Directories[Root] = new(Identity(9), Root, [Identity(1)], true);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
        return Folders;
    }

    public RootIdentityProbeResult Probe(string directoryPath)
    {
        ProbeCalls++;
        if (ThrowPaths.Contains(directoryPath))
        {
            throw new IOException("fixture-only");
        }
        if (Failures.TryGetValue(directoryPath, out RootIdentityProbeState failure))
        {
            return new(failure, new IOException("fixture-only"));
        }
        if (!Directories.TryGetValue(directoryPath, out RootIdentitySnapshot? snapshot))
        {
            return new(RootIdentityProbeState.NotFound, new IOException("fixture-only"));
        }
        LiveHandles++;
        return new(new FixtureHandle(this, snapshot));
    }

    internal static RootIdentity Identity(int value) => new(1, value.ToString("X32"));
    private sealed class FixtureHandle(ManagedSettingsFixture owner, RootIdentitySnapshot snapshot) : IRootIdentityHandle
    {
        private bool _disposed;
        public RootIdentitySnapshot Snapshot => snapshot;
        public void Dispose()
        {
            if (!_disposed) { _disposed = true; owner.LiveHandles--; }
        }
    }
}

internal sealed class FixtureLease(SpaceContext context) : IRootClaimLease
{
    public SpaceContext Context => context;
    public RootClaimLeaseReference Reference { get; init; } = new(Guid.NewGuid(), Guid.NewGuid(), context.SpaceId, context.DataRoot.Identity);
    public void Dispose() { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FixtureSettingsStore : IDirectorySettingsStore
{
    public LibraryFolders? Value { get; set; }
    public int SaveCalls { get; private set; }
    public Action? BeforeSave { get; init; }
    public Task<LibraryFolders?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Value);
    public Task SaveAsync(LibraryFolders folders, CancellationToken cancellationToken)
    {
        BeforeSave?.Invoke();
        SaveCalls++;
        Value = folders;
        return Task.CompletedTask;
    }
}
