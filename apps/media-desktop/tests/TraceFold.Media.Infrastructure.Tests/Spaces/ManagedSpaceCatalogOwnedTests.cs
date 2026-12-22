using System.Security.Principal;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Unexecuted owned-filesystem + real SID-scope + FAKE identity observations.
/// Dedicated existing absolute TRACEFOLD_SPACES_FIXTURE_ROOT required; no real
/// Native identity proof, production factory/catalog, DB, Host or processes.
/// Discovery is inert, artifacts retained, no recursive cleanup.
/// </summary>
[Trait("Effects", "OwnedFilesystemFakeIdentityAndOSScope")]
public sealed class ManagedSpaceCatalogOwnedTests
{
    [Fact]
    public async Task Empty_healthy_is_explicit_and_does_not_create_or_mutate_catalog()
    {
        Fixture fixture = NewFixture();
        fixture.Save();
        byte[] before = File.ReadAllBytes(fixture.CatalogPath);
        string[] files = Directory.GetFiles(fixture.Namespace).Order(StringComparer.Ordinal).ToArray();
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpaceCatalogNamespaceState.Healthy, snapshot.NamespaceState);
        Assert.Empty(snapshot.Entries);
        Assert.Equal(0, snapshot.Generation);
        Assert.Equal(before, File.ReadAllBytes(fixture.CatalogPath));
        Assert.Equal(files, Directory.GetFiles(fixture.Namespace).Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData("missing", SpaceCatalogNamespaceState.Missing)]
    [InlineData("component-missing", SpaceCatalogNamespaceState.Incomplete)]
    [InlineData("corrupt", SpaceCatalogNamespaceState.Corrupt)]
    [InlineData("unsupported", SpaceCatalogNamespaceState.Unsupported)]
    [InlineData("unknown", SpaceCatalogNamespaceState.Unknown)]
    public async Task Unavailable_namespace_is_not_empty_healthy(string failure, SpaceCatalogNamespaceState expected)
    {
        Fixture fixture = NewFixture();
        fixture.Save();
        if (failure is "missing" or "unknown") fixture.Resolver.NamespaceFailure = failure;
        if (failure == "component-missing") File.Move(fixture.CatalogPath, fixture.CatalogPath + ".retained", false);
        if (failure == "corrupt") File.WriteAllText(fixture.CatalogPath, "broken-registry");
        if (failure == "unsupported")
        {
            string text = File.ReadAllText(fixture.CatalogPath).Replace("\"writerProtocolVersion\":1",
                "\"writerProtocolVersion\":99", StringComparison.Ordinal);
            File.WriteAllText(fixture.CatalogPath, text);
        }
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(expected, snapshot.NamespaceState);
        Assert.Empty(snapshot.Entries);
        Assert.NotEqual(SpaceCatalogNamespaceState.Healthy, snapshot.NamespaceState);
    }

    [Fact]
    public async Task Mixed_unavailable_entry_does_not_drop_healthy_duplicate_names()
    {
        Fixture fixture = NewFixture();
        fixture.Add(1, "Same name");
        fixture.Add(2, "Same name");
        SpaceRootRegistration bad = fixture.Add(3, "Bad");
        fixture.Resolver.UnavailableRoots.Add(bad.CanonicalPath);
        fixture.Save();
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpaceCatalogNamespaceState.Healthy, snapshot.NamespaceState);
        Assert.Equal(3, snapshot.Entries.Count);
        Assert.Collection(snapshot.Entries,
            e => { Assert.Equal(SpaceCatalogEntryState.Ready, e.State); Assert.Equal("Same name", e.VerifiedDisplayName); },
            e => { Assert.Equal(SpaceCatalogEntryState.Ready, e.State); Assert.Equal("Same name", e.VerifiedDisplayName); },
            e => { Assert.Equal(SpaceCatalogEntryState.Unknown, e.State); Assert.Null(e.VerifiedDisplayName); });
        Assert.NotEqual(snapshot.Entries[0].SpaceId, snapshot.Entries[1].SpaceId);
    }

    [Theory]
    [InlineData("physical")]
    [InlineData("descriptor-hash")]
    public async Task Changed_identity_or_descriptor_never_exposes_an_openable_name(string change)
    {
        Fixture fixture = NewFixture();
        SpaceRootRegistration registration = fixture.Add(1, "Original");
        fixture.Save();
        if (change == "physical")
            fixture.Resolver.Paths[registration.CanonicalPath] = new RootIdentitySnapshot(Identity(777),
                registration.CanonicalPath, [Identity(9999)], true);
        else
            File.WriteAllBytes(Path.Combine(registration.CanonicalPath, "space.json"),
                SpaceDescriptorCodec.Serialize(new SpaceDescriptor(registration.SpaceId, "Changed")));
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        SpaceCatalogEntry entry = Assert.Single(snapshot.Entries);
        Assert.Equal(SpaceCatalogEntryState.Unavailable, entry.State);
        Assert.Null(entry.VerifiedDisplayName);
    }

    [Fact]
    public async Task Initialization_incomplete_retains_verified_name_but_is_unavailable()
    {
        Fixture fixture = NewFixture();
        fixture.Add(1, "Preparing", "incomplete");
        fixture.Save();
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        SpaceCatalogEntry entry = Assert.Single(snapshot.Entries);
        Assert.Equal("Preparing", entry.VerifiedDisplayName);
        Assert.Equal(SpaceCatalogEntryState.Unavailable, entry.State);
        Assert.Equal("space.initialization_incomplete", entry.ReasonCode);
    }

    [Fact]
    public async Task Mid_observation_generation_change_keeps_rows_but_downgrades_ready_to_unknown()
    {
        Fixture fixture = NewFixture();
        fixture.Add(1, "Observed");
        fixture.Save();
        fixture.Resolver.OnceOnRoot = () => fixture.Save(1); // Labelled fixture mutation, not service write.
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpaceCatalogNamespaceState.Changed, snapshot.NamespaceState);
        Assert.Equal(SpaceCatalogEntryState.Unknown, Assert.Single(snapshot.Entries).State);
    }

    [Fact]
    public async Task Catalog_observation_does_not_write_generation_claims_descriptors_or_journals()
    {
        Fixture fixture = NewFixture();
        SpaceRootRegistration registration = fixture.Add(1, "Read only");
        fixture.Save();
        string[] paths = Directory.GetFiles(fixture.Namespace).Concat(Directory.GetFiles(registration.CanonicalPath))
            .Order(StringComparer.Ordinal).ToArray();
        var before = paths.ToDictionary(p => p, File.ReadAllBytes, StringComparer.Ordinal);
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpaceCatalogEntryState.Ready, Assert.Single(snapshot.Entries).State);
        Assert.Equal(paths, Directory.GetFiles(fixture.Namespace).Concat(Directory.GetFiles(registration.CanonicalPath))
            .Order(StringComparer.Ordinal).ToArray());
        foreach (string path in paths) Assert.Equal(before[path], File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Catalog_corruption_during_observation_retains_rows_but_not_ready_state()
    {
        Fixture fixture = NewFixture();
        fixture.Add(1, "Observed");
        fixture.Save();
        fixture.Resolver.OnceOnRoot = () => File.WriteAllText(fixture.CatalogPath, "fixture.corrupt-during-read");
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpaceCatalogNamespaceState.Corrupt, snapshot.NamespaceState);
        Assert.Equal(SpaceCatalogEntryState.Unknown, Assert.Single(snapshot.Entries).State);
    }

    [Fact]
    public async Task Raw_registry_bytes_change_without_generation_change_is_still_detected()
    {
        Fixture fixture = NewFixture();
        fixture.Add(1, "Observed");
        fixture.Save();
        fixture.Resolver.OnceOnRoot = () => File.AppendAllText(fixture.CatalogPath, " "); // Valid JSON, different raw hash.
        SpaceCatalogSnapshot snapshot = await fixture.Services.ReadCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpaceCatalogNamespaceState.Changed, snapshot.NamespaceState);
        Assert.Equal(SpaceCatalogEntryState.Unknown, Assert.Single(snapshot.Entries).State);
    }

    private static RootIdentity Identity(int id) => new(7, id.ToString("X32"));

    private static Fixture NewFixture()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("test.windows_scope_required");
        string parent = Environment.GetEnvironmentVariable("TRACEFOLD_SPACES_FIXTURE_ROOT")
            ?? throw new InvalidOperationException("test.explicit_owned_fixture_root_required");
        if (!Path.IsPathFullyQualified(parent) || (File.GetAttributes(parent) & FileAttributes.Directory) == 0)
            throw new InvalidOperationException("test.existing_owned_fixture_root_required");
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value ?? throw new InvalidOperationException("test.windows_scope_required");
        string nonce = Guid.NewGuid().ToString("N");
        string ns = Path.Combine(parent, "catalog-registry-" + nonce);
        Directory.CreateDirectory(ns);
        File.WriteAllBytes(Path.Combine(ns, "spaces-registry.lock"), Array.Empty<byte>());
        var resolver = new FakeResolver(ns);
        resolver.Paths[ns] = new RootIdentitySnapshot(Identity(1000), ns, [Identity(9999)], true);
        var services = new JsonRootClaimCoordinator(new SpaceRegistryLocation(ns, sid), resolver,
            Guid.Parse("44444444-4444-4444-8444-444444444444"));
        return new Fixture(parent, ns, sid, nonce, resolver, services);
    }

    private sealed record Fixture(string Parent, string Namespace, string Sid, string Nonce,
        FakeResolver Resolver, JsonRootClaimCoordinator Services)
    {
        public List<SpaceRootRegistration> Registrations { get; } = [];
        public string CatalogPath => Path.Combine(Namespace, "spaces-registry.json");
        public void Save(long generation = 0) => File.WriteAllBytes(CatalogPath,
            SpaceRegistryCodec.Serialize(new SpaceRegistryDocument(Sid, generation, Registrations, [])));
        public SpaceRootRegistration Add(int id, string name, string state = "ready")
        {
            var spaceId = SpaceId.Parse("11111111-1111-4111-8111-" + id.ToString("D12"));
            string root = Path.Combine(Parent, "catalog-space-" + Nonce + "-" + id);
            Directory.CreateDirectory(root);
            byte[] bytes = SpaceDescriptorCodec.Serialize(new SpaceDescriptor(spaceId, name));
            string hash = SpaceDescriptorCodec.ComputeRawSha256(bytes);
            File.WriteAllBytes(Path.Combine(root, "space.json"), bytes);
            File.WriteAllText(Path.Combine(root, "space.initialization"), string.Join('\n',
                "tracefold-space-initialization:1", state, spaceId.ToString(), "0000000000000007", Identity(id).FileId,
                hash, "33333333-3333-4333-8333-333333333333", "44444444-4444-4444-8444-444444444444", ""));
            Resolver.Paths[root] = new RootIdentitySnapshot(Identity(id), root, [Identity(9999)], true);
            var registration = new SpaceRootRegistration(spaceId, root, Identity(id), hash);
            Registrations.Add(registration);
            return registration;
        }
    }

    private sealed class FakeResolver(string ns) : ISpaceRootIdentityResolver
    {
        public Dictionary<string, RootIdentitySnapshot> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> UnavailableRoots { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? NamespaceFailure { get; set; }
        public Action? OnceOnRoot { get; set; }
        public IRootIdentityHandle Resolve(string path)
        {
            if (path == ns && NamespaceFailure == "missing")
                throw new SpaceClaimException("space.requested_directory_not_found");
            if ((path == ns && NamespaceFailure == "unknown") || UnavailableRoots.Contains(path))
                throw new UnauthorizedAccessException("fixture.unavailable");
            if (path != ns && OnceOnRoot is { } callback)
            {
                OnceOnRoot = null;
                callback();
            }
            return new Handle(Paths[path]);
        }
        private sealed class Handle(RootIdentitySnapshot snapshot) : IRootIdentityHandle
        {
            public RootIdentitySnapshot Snapshot { get; } = snapshot;
            public void Dispose() { }
        }
    }
}
