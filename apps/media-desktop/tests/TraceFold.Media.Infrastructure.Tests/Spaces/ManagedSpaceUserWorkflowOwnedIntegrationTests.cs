using System.Security.Principal;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// SOURCE DEFINITIONS ONLY: real creation service + coordinator + Win32 identity
/// + existing SQLite migrations. No fake result is OS evidence. Discovery is
/// inert. Requires a separately authorized exact class run on Windows and a new
/// dedicated existing TRACEFOLD_SPACES_FIXTURE_ROOT physically below this source
/// workspace's .cache/tmp. Keeps exact owned marker, namespace, DB and raw files
/// on success/failure; Dispose closes handles only. No production factory,
/// LocalAppData catalog, Host/GUI/AppInstance/process/real user DB or media.
/// </summary>
[Trait("Effects", "OwnedNativeFilesystemSqlite")]
public sealed class ManagedSpaceUserWorkflowOwnedIntegrationTests
{
    [Fact]
    public async Task Blank_space_user_service_closes_writers_before_complete_then_catalog_resolve_acquire_release()
    {
        using Fixture fixture = NewFixture();
        var observedCreator = new ObserveRealInitializer(fixture);
        var service = new ManagedSpaceCreationService(observedCreator, fixture.Resolver);
        ManagedSpaceCreationResult result = await service.CreateAsync(new ManagedSpaceCreationRequest(
            "Workflow", fixture.Parent, fixture.FirstLeaf, ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
            TestContext.Current.CancellationToken);

        AssertReadyFacts(result);
        Assert.Equal(1, observedCreator.Completions);
        Assert.Equal(1, observedCreator.ClosedWritersObserved);
        Assert.Equal(1, observedCreator.IncompleteObserved);
        Assert.Equal(1, observedCreator.UnlockedGlobalGateObserved);
        Assert.NotEqual(observedCreator.LastTemplateId, result.SpaceId);
        Assert.Equal(result.Context.SpaceId, result.SpaceId);
        Assert.Equal(Path.Combine(result.Context.DataRoot.CanonicalPath,
            SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar)), result.Paths.DatabasePath);
        await AssertDatabaseAsync(result.Context, TestContext.Current.CancellationToken);

        SpaceCatalogSnapshot catalog = await fixture.Coordinator.ReadCatalogAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SpaceCatalogNamespaceState.Healthy, catalog.NamespaceState);
        SpaceCatalogEntry entry = Assert.Single(catalog.Entries);
        Assert.Equal(result.SpaceId, entry.SpaceId);
        Assert.Equal("Workflow", entry.VerifiedDisplayName);
        Assert.Equal(result.Context.DataRoot.CanonicalPath, entry.ObservedCanonicalRoot);
        Assert.Equal(SpaceCatalogEntryState.Ready, entry.State);
        SpaceContext selected = await fixture.Coordinator.ResolveRegisteredReadyAsync(result.SpaceId,
            TestContext.Current.CancellationToken);
        Assert.Equal(result.Context.DataRoot.Identity, selected.DataRoot.Identity);
        Assert.Equal(result.Context.DescriptorSha256, selected.DescriptorSha256);

        using (IRootClaimLease reopened = await fixture.Coordinator.AcquireAsync(Open(selected),
            TestContext.Current.CancellationToken))
        {
            Assert.Equal(selected.SpaceId, reopened.Context.SpaceId);
            Assert.Equal(selected.DataRoot.Identity, reopened.Reference.RootIdentity);
        }
        SpaceRegistryDocument released = fixture.ReadRegistry();
        Assert.Single(released.Ownerships);
        Assert.Empty(released.LiveClaims); // Direct known-fixture fact, not a catalog availability guarantee.
    }

    [Fact]
    public async Task Same_name_spaces_have_distinct_ids_and_roots_and_can_hold_two_leases_but_no_second_same_space_writer()
    {
        using Fixture fixture = NewFixture();
        var observedCreator = new ObserveRealInitializer(fixture);
        var service = new ManagedSpaceCreationService(observedCreator, fixture.Resolver);
        ManagedSpaceCreationResult first = await service.CreateAsync(new ManagedSpaceCreationRequest(
            "Same name", fixture.Parent, fixture.FirstLeaf, ManagedSpaceNamespaceIntent.BootstrapNewNamespace),
            TestContext.Current.CancellationToken);
        ManagedSpaceCreationResult second = await service.CreateAsync(new ManagedSpaceCreationRequest(
            "Same name", fixture.Parent, fixture.SecondLeaf, ManagedSpaceNamespaceIntent.ExistingNamespace),
            TestContext.Current.CancellationToken);
        AssertReadyFacts(first);
        AssertReadyFacts(second);
        Assert.NotEqual(first.SpaceId, second.SpaceId);
        Assert.NotEqual(first.Context.DataRoot.Identity, second.Context.DataRoot.Identity);
        Assert.NotEqual(first.Paths.DatabasePath, second.Paths.DatabasePath);
        Assert.Equal(2, observedCreator.Completions);

        SpaceContext firstSelected = await fixture.Coordinator.ResolveRegisteredReadyAsync(first.SpaceId,
            TestContext.Current.CancellationToken);
        SpaceContext secondSelected = await fixture.Coordinator.ResolveRegisteredReadyAsync(second.SpaceId,
            TestContext.Current.CancellationToken);
        using (IRootClaimLease firstWriter = await fixture.Coordinator.AcquireAsync(Open(firstSelected),
            TestContext.Current.CancellationToken))
        using (IRootClaimLease secondWriter = await fixture.Coordinator.AcquireAsync(Open(secondSelected),
            TestContext.Current.CancellationToken))
        {
            SpaceCatalogSnapshot catalog = await fixture.Coordinator.ReadCatalogAsync(TestContext.Current.CancellationToken);
            Assert.Equal(SpaceCatalogNamespaceState.Healthy, catalog.NamespaceState);
            Assert.Equal(2, catalog.Entries.Count);
            Assert.All(catalog.Entries, entry =>
            {
                Assert.Equal("Same name", entry.VerifiedDisplayName);
                Assert.Equal(SpaceCatalogEntryState.Ready, entry.State);
            });
            Assert.NotEqual(catalog.Entries[0].SpaceId, catalog.Entries[1].SpaceId);
            // Ready while two writers exist explicitly demonstrates list != free.
            Assert.Equal(2, fixture.ReadRegistry().LiveClaims.Count);
            SpaceClaimException duplicate = await Assert.ThrowsAsync<SpaceClaimException>(async () =>
            {
                using IRootClaimLease unexpected = await fixture.Coordinator.AcquireAsync(Open(firstSelected),
                    TestContext.Current.CancellationToken);
            });
            Assert.Equal("space.claim_denied:ActiveWriterConflict", duplicate.Code);
            Assert.Equal(2, fixture.ReadRegistry().LiveClaims.Count);
            Assert.Equal(firstSelected.SpaceId, firstWriter.Context.SpaceId);
            Assert.Equal(secondSelected.SpaceId, secondWriter.Context.SpaceId);
        }
        SpaceRegistryDocument final = fixture.ReadRegistry();
        Assert.Equal(2, final.Ownerships.Count);
        Assert.Empty(final.LiveClaims);
    }

    private static RootClaimRequest Open(SpaceContext context) => new(context,
        RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []);

    private static void AssertReadyFacts(ManagedSpaceCreationResult result)
    {
        Assert.True(result.Ready);
        Assert.Equal(ManagedSpaceCreationPhase.Ready, result.Facts.Phase);
        Assert.Equal(ManagedSpaceRegistrationState.Committed, result.Facts.RegistrationState);
        Assert.Equal(ManagedSpaceInitializationState.Ready, result.Facts.InitializationState);
        Assert.True(result.Facts.DatabaseWritersClosed);
        Assert.True(result.Facts.LeaseReleased);
        Assert.Equal(result.Context, result.Facts.Context);
    }

    private static async Task AssertDatabaseAsync(SpaceContext context, CancellationToken cancellationToken)
    {
        string root = context.DataRoot.CanonicalPath;
        string database = Path.Combine(root, SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar));
        // No writer/SQLite pool may remain when the initializer asks for ready.
        using (var exclusive = new FileStream(database, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(exclusive.CanRead);
        }
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var db = new MediaDesktopDbContext(new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection).Options);
        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync(cancellationToken));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(cancellationToken));
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT InboxDirectory, LibraryDirectory, WorkDirectory, AutoScanEnabled, page_refresh_enabled FROM app_settings WHERE Id=1";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        Assert.Equal(Path.Combine(root, SpaceDescriptorContract.InboxDirectory), reader.GetString(0));
        Assert.Equal(Path.Combine(root, SpaceDescriptorContract.LibraryDirectory), reader.GetString(1));
        Assert.Equal(Path.Combine(root, SpaceDescriptorContract.WorkDirectory), reader.GetString(2));
        Assert.Equal(0L, reader.GetInt64(3));
        Assert.Equal(0L, reader.GetInt64(4));
        Assert.False(await reader.ReadAsync(cancellationToken));
    }

    // Observes real work and forwards the SAME real coordinator-minted lease;
    // it never synthesizes a context/identity/result or substitutes completion.
    private sealed class ObserveRealInitializer(Fixture fixture) : IManagedSpaceCreator
    {
        private IRootClaimLease? _issued;
        public SpaceId LastTemplateId { get; private set; }
        public int Completions { get; private set; }
        public int ClosedWritersObserved { get; private set; }
        public int IncompleteObserved { get; private set; }
        public int UnlockedGlobalGateObserved { get; private set; }
        public ValueTask<IRootClaimLease> CreateManagedAsync(SpaceDescriptor descriptor, string parentDirectory,
            string directoryName, RootWriterBoundary boundary, CancellationToken cancellationToken) =>
            Create(descriptor, parentDirectory, directoryName, boundary, cancellationToken, false);
        public ValueTask<IRootClaimLease> BootstrapAndCreateManagedAsync(SpaceDescriptor descriptor, string parentDirectory,
            string directoryName, RootWriterBoundary boundary, CancellationToken cancellationToken) =>
            Create(descriptor, parentDirectory, directoryName, boundary, cancellationToken, true);
        private async ValueTask<IRootClaimLease> Create(SpaceDescriptor template, string parent, string leaf,
            RootWriterBoundary boundary, CancellationToken cancellationToken, bool bootstrap)
        {
            IRootClaimLease lease = bootstrap
                ? await fixture.Coordinator.BootstrapAndCreateManagedAsync(template, parent, leaf, boundary, cancellationToken)
                : await fixture.Coordinator.CreateManagedAsync(template, parent, leaf, boundary, cancellationToken);
            _issued = lease;
            LastTemplateId = template.SpaceId;
            return lease;
        }
        public async ValueTask CompleteInitializationAsync(IRootClaimLease lease, CancellationToken cancellationToken)
        {
            Assert.Same(_issued, lease);
            Assert.NotEqual(LastTemplateId, lease.Context.SpaceId);
            using (var gate = new FileStream(Path.Combine(fixture.Namespace, "spaces-registry.lock"),
                FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                UnlockedGlobalGateObserved++;
            }
            await AssertDatabaseAsync(lease.Context, cancellationToken);
            ClosedWritersObserved++;
            SpaceCatalogSnapshot before = await fixture.Coordinator.ReadCatalogAsync(cancellationToken);
            SpaceCatalogEntry pending = Assert.Single(before.Entries, entry => entry.SpaceId == lease.Context.SpaceId);
            Assert.Equal(SpaceCatalogEntryState.Unavailable, pending.State);
            Assert.Equal("space.initialization_incomplete", pending.ReasonCode);
            IncompleteObserved++;
            await fixture.Coordinator.CompleteInitializationAsync(lease, cancellationToken);
            Completions++;
        }
    }

    private static Fixture NewFixture()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("test.windows_native_scope_required");
        string parent = Environment.GetEnvironmentVariable("TRACEFOLD_SPACES_FIXTURE_ROOT")
            ?? throw new InvalidOperationException("test.explicit_owned_fixture_root_required");
        if (!Path.IsPathFullyQualified(parent) || (File.GetAttributes(parent) & FileAttributes.Directory) == 0)
            throw new InvalidOperationException("test.existing_owned_fixture_root_required");
        string workspace = WorkspaceRoot();
        string temp = Path.Combine(workspace, ".cache", "tmp");
        string relative = Path.GetRelativePath(temp, Path.GetFullPath(parent));
        if (relative is "." or ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathFullyQualified(relative))
            throw new InvalidOperationException("test.fresh_workspace_cache_child_required");

        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle workspaceProof = resolver.Resolve(workspace);
        IRootIdentityHandle tempProof = resolver.Resolve(temp);
        IRootIdentityHandle? parentProof = null;
        try
        {
            if (!tempProof.Snapshot.AncestryVerified
                || !tempProof.Snapshot.AncestorIdentities.Contains(workspaceProof.Snapshot.Identity))
                throw new InvalidOperationException("test.cache_temp_physical_root_outside_workspace");
            parentProof = resolver.Resolve(parent);
            if (!parentProof.Snapshot.AncestryVerified
                || parentProof.Snapshot.Identity == tempProof.Snapshot.Identity
                || !parentProof.Snapshot.AncestorIdentities.Contains(tempProof.Snapshot.Identity))
                throw new InvalidOperationException("test.fixture_physical_root_outside_workspace_cache");
            parent = parentProof.Snapshot.CanonicalPath;
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            string sid = user.User?.Value ?? throw new InvalidOperationException("test.windows_user_scope_required");
            string nonce = Guid.NewGuid().ToString("N");
            string ns = Path.Combine(parent, "workflow-registry-" + nonce);
            string first = "workflow-a-" + nonce;
            string second = "workflow-b-" + nonce;
            string marker = Path.Combine(parent, "workflow-" + nonce + ".owned.json");
            using (var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    schema = "tracefold-owned-spaces-workflow-fixture", schemaVersion = 1,
                    owner = nameof(ManagedSpaceUserWorkflowOwnedIntegrationTests), fixtureId = nonce,
                    effects = "OwnedNativeFilesystemSqlite", retention = "retain-success-and-failure",
                    namespaceDirectory = ns, spaceLeaves = new[] { first, second }
                }));
                stream.Flush(flushToDisk: true);
            }
            return new Fixture(parent, ns, first, second, resolver,
                new JsonRootClaimCoordinator(new SpaceRegistryLocation(ns, sid), resolver, Guid.NewGuid()),
                tempProof, parentProof);
        }
        catch
        {
            try { parentProof?.Dispose(); } finally { tempProof.Dispose(); }
            throw;
        }
    }

    private static string WorkspaceRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        for (int depth = 0; current is not null && depth < 32; depth++, current = current.Parent)
        {
            if ((File.Exists(Path.Combine(current.FullName, ".git")) || Directory.Exists(Path.Combine(current.FullName, ".git")))
                && Directory.Exists(Path.Combine(current.FullName, "apps", "media-desktop", "src")))
                return current.FullName;
        }
        throw new InvalidOperationException("test.source_workspace_required");
    }

    private sealed record Fixture(string Parent, string Namespace, string FirstLeaf, string SecondLeaf,
        Win32RootIdentityResolver Resolver, JsonRootClaimCoordinator Coordinator,
        IRootIdentityHandle TempProof, IRootIdentityHandle ParentProof) : IDisposable
    {
        public SpaceRegistryDocument ReadRegistry() => SpaceRegistryCodec.Deserialize(
            File.ReadAllBytes(Path.Combine(Namespace, "spaces-registry.json")));
        public void Dispose()
        {
            try { ParentProof.Dispose(); } finally { TempProof.Dispose(); }
            // Deliberately retain exact marker/namespace/roots/SQLite/raw failures.
        }
    }
}
