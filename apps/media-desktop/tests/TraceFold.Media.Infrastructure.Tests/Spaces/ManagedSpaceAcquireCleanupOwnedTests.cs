using System.Security.Principal;
using System.Text;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Unexecuted owned file/OS-scope + FAKE identity/disposal adapters. No real
/// Win32 identity proof or real publication-failure reproduction. Discovery is
/// inert; dedicated existing TRACEFOLD_SPACES_FIXTURE_ROOT and separate scope
/// authorization required. Artifacts retained, no processes/DB/cleanup sweep.
/// </summary>
[Trait("Effects", "OwnedFilesystemFakeIdentityAndOSScope")]
public sealed class ManagedSpaceAcquireCleanupOwnedTests
{
    [Fact]
    public void Successful_publication_then_transient_dispose_failure_closes_unreturned_writer()
    {
        Fixture fixture = NewFixture();
        var resolver = new TrackingResolver(fixture, throwTransientDispose: true);
        var services = new JsonRootClaimCoordinator(fixture.Location, resolver, Epoch());
        Assert.Throws<SpacesFailureAggregateException>(() =>
        {
            _ = services.AcquireAsync(Open(fixture.Context), TestContext.Current.CancellationToken);
        });

        Assert.All(resolver.Handles, h => Assert.Equal(1, h.DisposeAttempts));
        SpaceRegistryDocument catalog = fixture.Catalog();
        Assert.Single(catalog.Ownerships); // Never delete persistent ownership.
        Assert.Single(catalog.LiveClaims); // Published ref is now stale, not an unreported rollback.
        string path = Assert.Single(Directory.GetFiles(fixture.Namespace, "claim-*.lease"));
        using var proofClosed = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(proofClosed.CanRead); // No unreturned live writer left locked.
    }

    [Fact]
    public void Publication_primary_survives_throwing_disposable_and_all_other_guards_are_attempted()
    {
        Fixture fixture = NewFixture();
        SpaceMetadataPublicationException primary = PublicationFault(fixture.Parent);
        var resolver = new TrackingResolver(fixture, throwTransientDispose: true, transientSnapshotFailure: primary);
        var services = new JsonRootClaimCoordinator(fixture.Location, resolver, Epoch());
        SpacesFailureAggregateException failure = Assert.Throws<SpacesFailureAggregateException>(() =>
        {
            _ = services.AcquireAsync(Open(fixture.Context), TestContext.Current.CancellationToken);
        });

        Assert.Same(primary, failure.FailureFacts.PrimaryFailure);
        Assert.NotEmpty(failure.FailureFacts.CleanupFailures);
        Assert.Equal("space.metadata_publication_failed", failure.FailureFacts.PrimaryStableCode);

        Assert.Contains(primary, failure.InnerExceptions);
        Assert.Equal(SpaceMetadataCurrentState.OldCurrent, primary.CurrentState);
        Assert.All(resolver.Handles, h => Assert.Equal(1, h.DisposeAttempts));
        Assert.Empty(fixture.Catalog().LiveClaims);
        Assert.Empty(Directory.GetFiles(fixture.Namespace, "claim-*.lease"));
    }

    [Fact]
    public async Task Release_session_dispose_failure_does_not_skip_remaining_lease_guards()
    {
        Fixture fixture = NewFixture();
        var resolver = new TrackingResolver(fixture, throwTransientDispose: false, throwReleaseNamespace: true);
        var services = new JsonRootClaimCoordinator(fixture.Location, resolver, Epoch());
        IRootClaimLease lease = await services.AcquireAsync(Open(fixture.Context), TestContext.Current.CancellationToken);
        Assert.Throws<SpacesFailureAggregateException>(() => lease.Dispose());

        Assert.All(resolver.Handles, h => Assert.Equal(1, h.DisposeAttempts));
        Assert.Single(fixture.Catalog().Ownerships);
        Assert.Empty(fixture.Catalog().LiveClaims); // Actual release commit kept, despite later cleanup error.
        string path = Assert.Single(Directory.GetFiles(fixture.Namespace, "claim-*.lease"));
        using var proofClosed = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static RootClaimRequest Open(SpaceContext context) =>
        new(context, RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []);
    private static Guid Epoch() => Guid.Parse("44444444-4444-4444-8444-444444444444");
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
        string ns = Path.Combine(parent, "cleanup-registry-" + nonce);
        string root = Path.Combine(parent, "cleanup-space-" + nonce);
        Directory.CreateDirectory(ns);
        Directory.CreateDirectory(root);
        var paths = new Dictionary<string, RootIdentitySnapshot>(StringComparer.OrdinalIgnoreCase)
        {
            [ns] = new(Identity(2), ns, [Identity(99)], true),
            [root] = new(Identity(1), root, [Identity(99)], true)
        };
        int id = 10;
        foreach (string relative in new[] { "database", "library", "inbox", "work", "software", "cache", "logs" })
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(path);
            paths[path] = new RootIdentitySnapshot(Identity(id++), path, [Identity(99), Identity(1)], true);
        }
        var descriptor = new SpaceDescriptor(SpaceId.Parse("11111111-1111-4111-8111-111111111111"), "Cleanup fixture");
        byte[] bytes = SpaceDescriptorCodec.Serialize(descriptor);
        string hash = SpaceDescriptorCodec.ComputeRawSha256(bytes);
        var context = new SpaceContext(descriptor, paths[root], hash);
        File.WriteAllBytes(Path.Combine(root, "space.json"), bytes);
        File.WriteAllText(Path.Combine(root, "space.initialization"), string.Join('\n',
            "tracefold-space-initialization:1", "ready", context.SpaceId.ToString(), "0000000000000007",
            Identity(1).FileId, hash, "33333333-3333-4333-8333-333333333333", Epoch().ToString("D"), ""));
        File.WriteAllBytes(Path.Combine(ns, "spaces-registry.lock"), Array.Empty<byte>());
        File.WriteAllBytes(Path.Combine(ns, "spaces-registry.json"), SpaceRegistryCodec.Serialize(
            new SpaceRegistryDocument(sid, 0, [new SpaceRootRegistration(context.SpaceId, root, Identity(1), hash)], [])));
        return new Fixture(parent, ns, context, new SpaceRegistryLocation(ns, sid), paths);
    }

    private static SpaceMetadataPublicationException PublicationFault(string root)
    {
        string target = Path.Combine(root, "cleanup-publication-" + Guid.NewGuid().ToString("N") + ".fixture");
        byte[] old = Encoding.UTF8.GetBytes("old");
        File.WriteAllBytes(target, old);
        try
        {
            SpaceMetadataPublication.Publish(target, old, Encoding.UTF8.GetBytes("new"),
                replaceForFixture: (_, _, _) => throw new IOException("fixture.injected_publication_1176", unchecked((int)0x80070498)));
        }
        catch (SpaceMetadataPublicationException exception) { return exception; }
        throw new InvalidOperationException("test.expected_publication_fixture_failure");
    }

    private sealed record Fixture(string Parent, string Namespace, SpaceContext Context,
        SpaceRegistryLocation Location, Dictionary<string, RootIdentitySnapshot> Paths)
    {
        public SpaceRegistryDocument Catalog() => SpaceRegistryCodec.Deserialize(
            File.ReadAllBytes(Path.Combine(Namespace, "spaces-registry.json")));
    }

    private sealed class TrackingResolver(Fixture fixture, bool throwTransientDispose,
        Exception? transientSnapshotFailure = null, bool throwReleaseNamespace = false) : ISpaceRootIdentityResolver
    {
        private int _rootCalls;
        private int _namespaceCalls;
        public List<TrackingHandle> Handles { get; } = [];
        public IRootIdentityHandle Resolve(string path)
        {
            bool transient = path == fixture.Context.DataRoot.CanonicalPath && ++_rootCalls == 2;
            bool releaseNamespace = path == fixture.Namespace && ++_namespaceCalls == 2;
            var handle = new TrackingHandle(fixture.Paths[path],
                (transient && throwTransientDispose) || (releaseNamespace && throwReleaseNamespace),
                transient ? transientSnapshotFailure : null);
            Handles.Add(handle);
            return handle;
        }
    }

    private sealed class TrackingHandle(RootIdentitySnapshot snapshot, bool throwOnDispose,
        Exception? snapshotFailure) : IRootIdentityHandle
    {
        public int DisposeAttempts { get; private set; }
        public RootIdentitySnapshot Snapshot => snapshotFailure is null ? snapshot : throw snapshotFailure;
        public void Dispose()
        {
            DisposeAttempts++;
            if (throwOnDispose) throw new IOException("fixture.throwing_owned_disposable");
        }
    }
}
