using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.LibraryLifecycle;

/// <summary>
/// Unexecuted owned native definitions, separate from the first DEV negative class.
/// Each row uses a new physically guarded workspace-cache GUID, real SID/Win32/
/// private JSON namespace/SQLite. No child process, Host/GUI, ACL or file deletion.
/// All fixture leaves remain; constructors/discovery/InlineData do no I/O.
/// </summary>
[Collection("OwnedRelocationRecoverySerial")]
[Trait("Effects", "OwnedSidWin32JsonSqlite_NoProcess_NoHost_NoDelete")]
public sealed class CurrentHostLibraryLifecycleGrantOwnedTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Real_parent_close_seals_new_grants_but_keeps_its_exact_claim_until_actual_uses_close_then_readmits(bool managed)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using RecoveryOwnedFixture fixture = RecoveryOwnedFixture.Create();
        using OwnedValidationLaunchEnvironment environment = await fixture.OpenScopeAsync(token);
        JsonRootClaimCoordinator coordinator = environment.Coordinator;
        IRootClaimLease? managedParent = null;
        ILegacyStartupSession? legacyParent = null;
        SpaceContext? context = null;
        AppDataPaths paths;
        LibraryFolders folders;
        FixedContexts contexts;
        try
        {
            if (managed)
            {
                var creator = new ManagedSpaceCreationService(coordinator, environment.IdentityProbe);
                ManagedSpaceCreationResult created = await creator.CreateAsync(new("Lifecycle genuine use", fixture.Root, "managed",
                    ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token);
                Assert.True(created.Ready);
                context = await coordinator.ResolveRegisteredReadyAsync(created.SpaceId, token);
                managedParent = await coordinator.AcquireAsync(new(context, RootClaimOperation.OpenExistingSpace,
                    RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
                paths = created.Paths;
                folders = new(Path.Combine(paths.RootDirectory, SpaceDescriptorContract.InboxDirectory),
                    Path.Combine(paths.RootDirectory, SpaceDescriptorContract.LibraryDirectory), paths.DefaultWorkDirectory);
                contexts = new(paths.DatabasePath);
            }
            else
            {
                legacyParent = await coordinator.BeginLegacyStartupAsync(Path.Combine(fixture.Root, "legacy"), token);
                paths = legacyParent.StartupPaths;
                string inbox = Path.Combine(paths.RootDirectory, "inbox"), library = Path.Combine(paths.RootDirectory, "library");
                foreach (string directory in new[] { inbox, library })
                {
                    using RootIdentityProbeResult probe = environment.IdentityProbe.Probe(directory);
                    if (probe.State == RootIdentityProbeState.NotFound)
                    {
                        using ILegacyCreatedRootUse created = await legacyParent.CreateContainedRootAsync(paths.RootDirectory,
                            Path.GetFileName(directory), token);
                        Assert.True(created.Root.AncestryVerified);
                    }
                    else Assert.Equal(RootIdentityProbeState.VerifiedExistingDirectory, probe.State);
                }
                contexts = new(paths.DatabasePath, create: true);
                await using (MediaDesktopDbContext db = await contexts.CreateDbContextAsync(token)) await db.Database.MigrateAsync(token);
                folders = new(inbox, library, paths.DefaultWorkDirectory);
                await new EfDirectorySettingsStore(contexts).SaveAsync(folders, token);
                await ((ICurrentLibraryRootRoleBinder)legacyParent).BindCurrentLibraryRootAsync(library, token);
                contexts = new(paths.DatabasePath);
            }
            var registry = new LibraryLifecycleContentUseRegistry();
            await using var factory = new CurrentHostLibraryLifecycleGrantFactory(contexts, paths, new EfDirectorySettingsStore(contexts),
                coordinator, registry, managedParent, legacyParent);
            string payloadPath = Path.Combine(folders.LibraryDirectory, "held-lifecycle-use.bin");
            RecoveryOwnedFixture.WriteNew(payloadPath, new byte[] { 1, 2, 3, 4 });
            await using var producer = registry.RegisterProducer(LibraryLifecycleContentProducer.Preview, this);
            await using ILibraryLifecycleHostGrant grant = await factory.AcquireAsync(token);
            grant.EnsureActive();
            Assert.Equal(Path.GetFullPath(paths.DatabasePath), Path.GetFullPath(grant.DatabasePath), ignoreCase: true);
            Assert.NotNull(grant.LibraryRoot);
            Assert.Equal(managed ? SpaceIdentityState.Assigned : SpaceIdentityState.LegacyUnassigned, grant.Scope.IdentityState);
            if (managed) Assert.Equal(context!.SpaceId, grant.Scope.SpaceId); else Assert.False(grant.Scope.SpaceId.IsAssigned);
            await using LibraryLifecycleContentUseRegistry.ContentUse content = await producer.AcquireAsync(null, "held-lifecycle-use.bin", token);
            await using var stream = new FileStream(payloadPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            content.EnsureActive();
            Assert.Same(grant.Scope, content.Scope);
            LibraryLifecycleMutationUseResult unwired = await grant.TryAcquireMutationAsync(
                Guid.Parse("11111111-1111-4111-8111-111111111111"), "held-lifecycle-use.bin", token);
            Assert.Equal(LibraryLifecycleStatus.Pending, unwired.Status);
            Assert.Null(unwired.Use); // A fixture registration is not full production coverage or permission.
            string claim = Path.Combine(fixture.Namespace, "claim-" + (managed ? managedParent!.Reference.ClaimId : legacyParent!.Reference.LeaseId).ToString("N") + ".lease");
            Task closing = managed ? managedParent!.DisposeAsync().AsTask() : legacyParent!.CompleteDrainAsync(token).AsTask();
            Assert.False(closing.IsCompleted);
            AssertClaimReallyHeld(claim);
            var denied = await Assert.ThrowsAsync<LibraryLifecycleServiceException>(() => factory.AcquireAsync(token).AsTask());
            Assert.Equal(LibraryLifecycleCode.AccessUnknown, denied.Code);
            grant.EnsureActive(); content.EnsureActive();
            var bytes = new byte[4];
            Assert.Equal(4, await stream.ReadAsync(bytes, token));
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, bytes);
            await stream.DisposeAsync();
            await content.DisposeAsync();
            Assert.False(closing.IsCompleted); // The other genuine DB/root grant still owns its original parent pin.
            AssertClaimReallyHeld(claim);
            await grant.DisposeAsync();
            await closing.WaitAsync(token);
            using (var nowFree = new FileStream(claim, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.True(nowFree.Length > 0);
            await producer.DisposeAsync();
            await factory.DisposeAsync();

            if (managed)
            {
                await using IRootClaimLease reopened = await coordinator.AcquireAsync(new(context!, RootClaimOperation.OpenExistingSpace,
                    RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
                Assert.Equal(context!.DataRoot.Identity, reopened.Reference.RootIdentity);
                Assert.NotEqual(managedParent!.Reference.ClaimId, reopened.Reference.ClaimId);
            }
            else
            {
                await using ILegacyStartupSession reopened = await coordinator.BeginLegacyStartupAsync(paths.RootDirectory, token);
                Assert.NotEqual(legacyParent!.Reference.LeaseId, reopened.Reference.LeaseId);
                await reopened.CompleteDrainAsync(token);
            }
        }
        finally
        {
            if (managedParent is not null) await managedParent.DisposeAsync();
            if (legacyParent is not null) await legacyParent.DisposeAsync();
        }
        Assert.True(Directory.Exists(fixture.Root));
    }

    private static void AssertClaimReallyHeld(string path)
    {
        IOException blocked = Assert.Throws<IOException>(() =>
        { using var conflicting = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
        Assert.Contains(blocked.HResult & 0xffff, new[] { 32, 33 }); // Sharing violation, not a fake counter or missing file.
    }
    private sealed class FixedContexts : IDbContextFactory<MediaDesktopDbContext>
    {
        private readonly DbContextOptions<MediaDesktopDbContext> _options;
        public FixedContexts(string database, bool create = false)
            => _options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(new SqliteConnectionStringBuilder
                { DataSource = database, Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite, Pooling = false }.ToString()).Options;
        public MediaDesktopDbContext CreateDbContext() => new(_options);
        public Task<MediaDesktopDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(CreateDbContext()); }
    }
}
