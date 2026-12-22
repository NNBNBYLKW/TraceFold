using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

public sealed class ManagedSpaceCatalogPureTests
{
    [Fact]
    public void Duplicate_display_names_remain_distinct_ids_and_snapshot_copies_entries()
    {
        var first = Entry("11111111-1111-4111-8111-111111111111", @"T:\one");
        var second = Entry("22222222-2222-4222-8222-222222222222", @"T:\two");
        SpaceCatalogEntry[] input = [first, second];
        var snapshot = new SpaceCatalogSnapshot(SpaceCatalogNamespaceState.Healthy, "observed", 0,
            new string('A', 64), input);
        input[0] = second;
        Assert.Equal(first, snapshot.Entries[0]);
        Assert.Equal("Same name", snapshot.Entries[0].VerifiedDisplayName);
        Assert.Equal("Same name", snapshot.Entries[1].VerifiedDisplayName);
        Assert.NotEqual(snapshot.Entries[0].SpaceId, snapshot.Entries[1].SpaceId);
    }

    [Fact]
    public void Missing_unknown_and_changed_cannot_present_ready_entries()
    {
        SpaceCatalogEntry ready = Entry("11111111-1111-4111-8111-111111111111", @"T:\one");
        foreach (SpaceCatalogNamespaceState state in new[] { SpaceCatalogNamespaceState.Missing,
            SpaceCatalogNamespaceState.Unknown, SpaceCatalogNamespaceState.Changed })
        {
            Assert.Throws<ArgumentException>(() => new SpaceCatalogSnapshot(state, "unavailable", null, null, [ready]));
            var empty = new SpaceCatalogSnapshot(state, "unavailable", null, null, []);
            Assert.NotEqual(SpaceCatalogNamespaceState.Healthy, empty.NamespaceState);
        }
    }

    [Fact]
    public void Precancelled_catalog_does_not_read_sid_namespace_or_identity()
    {
        var resolver = new NeverResolve();
        IManagedSpaceCatalog catalog = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(@"T:\explicit-fixture-only", "S-1-5-21-1-2-3-1001"), resolver,
            Guid.Parse("44444444-4444-4444-8444-444444444444"));
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = catalog.ReadCatalogAsync(new CancellationToken(canceled: true));
        });
        Assert.Equal(0, resolver.Calls);
    }

    private static SpaceCatalogEntry Entry(string id, string path) =>
        new(SpaceId.Parse(id), path, "Same name", path, SpaceCatalogEntryState.Ready, "observed");

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        public int Calls { get; private set; }
        public IRootIdentityHandle Resolve(string directoryPath)
        {
            Calls++;
            throw new InvalidOperationException("test.identity_must_not_run");
        }
    }
}
