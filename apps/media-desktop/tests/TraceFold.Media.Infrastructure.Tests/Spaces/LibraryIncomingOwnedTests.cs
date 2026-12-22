using System.Security.Principal;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// SOURCE DEFINITIONS ONLY, no execution authority inferred. Future body effects:
/// fresh retained comic-fixtures GUID, real SID/Win32/private JSON leases/owned
/// mkdir; the managed case also invokes real SQLite creation/migrations. No
/// production factory/namespace, Host/GUI/process, user roots or cross-volume setup.
/// No constructor/static/discovery I/O; never sweep successful or failed fixtures.
/// </summary>
[Trait("Effects", "OwnedNativePrivateLibraryIncomingWithManagedSqlite")]
public sealed class LibraryIncomingOwnedTests
{
    [Fact]
    public async Task Legacy_unbound_and_wrong_role_reject_then_real_bound_child_promotes_and_drains()
    {
        Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ILegacyWriterSession session = await fixture.Coordinator.BeginLegacyCreatingAsync(fixture.Root, "data", token);
        string data = session.UsedRootUnion[0].Anchor.CanonicalPath;
        string library = await ChildAsync(session, data, "library", token);
        string other = await ChildAsync(session, data, "other", token);
        SpaceClaimException unbound = await Assert.ThrowsAsync<SpaceClaimException>(async () =>
            await session.CreateOwnedLibraryIncomingRootAsync(library, token));
        Assert.Equal("writer.library_role_unbound", unbound.Code);
        Assert.Empty(Directory.GetDirectories(library, ".tracefold-incoming-*"));
        ICurrentLibraryRootRoleBinder binder = Assert.IsAssignableFrom<ICurrentLibraryRootRoleBinder>(session);
        await binder.BindCurrentLibraryRootAsync(library, token);
        LegacyWriterCreationException mismatch = await Assert.ThrowsAsync<LegacyWriterCreationException>(async () =>
            await session.CreateOwnedLibraryIncomingRootAsync(other, token));
        Assert.Equal(false, mismatch.CreatingReservationCommitted);
        Assert.Equal(false, mismatch.PromotionCommitted);
        Assert.Empty(Directory.GetDirectories(other, ".tracefold-incoming-*"));
        ILegacySpaceOperation incoming = await session.CreateOwnedLibraryIncomingRootAsync(library, token);
        string outer;
        await using (incoming)
        {
            Assert.Equal(LegacyWorkRootPurpose.LibraryIncoming, incoming.Purpose);
            RootIdentitySnapshot root = incoming.Root; // Real live getter rechecks the role/epoch/claim.
            outer = root.CanonicalPath;
            RootIdentity libraryId = Identity(fixture, library);
            Assert.Contains(libraryId, root.AncestorIdentities);
            Assert.Equal(library, Path.GetDirectoryName(outer));
            Assert.Equal(".tracefold-incoming-" + incoming.OperationId.ToString("N"), Path.GetFileName(outer));
            WriterSessionRegistration live = Assert.Single(ReadRegistry(fixture).WriterSessions);
            Assert.Equal(session.Reference, live.Reference);
            WriterRootRegistration reference = Assert.Single(live.Roots, candidate => candidate.OperationId == incoming.OperationId);
            Assert.Equal(WriterRootPurpose.LegacyLibraryIncoming, reference.Purpose);
            Assert.False(reference.IsProspective);
            Assert.Equal(root.Identity, reference.AnchorIdentity);
            Assert.Equal(libraryId, reference.OriginParentIdentity);
            SpaceClaimException foreign = await Assert.ThrowsAsync<SpaceClaimException>(async () =>
            {
                await using ILegacyWriterSession unexpected = await fixture.Coordinator.BeginLegacyAsync([outer], token);
            });
            Assert.Equal("writer.admission_denied:WriteRootConflict", foreign.Code);
        }
        Assert.Throws<ObjectDisposedException>(() => incoming.Root);
        await session.CompleteDrainAsync(token);
        Assert.Empty(ReadRegistry(fixture).WriterSessions);
        Assert.True(Directory.Exists(outer));
    }

    [Fact]
    public async Task Legacy_role_change_and_return_to_same_root_do_not_revive_an_old_incoming_epoch()
    {
        Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ILegacyWriterSession session = await fixture.Coordinator.BeginLegacyCreatingAsync(fixture.Root, "data", token);
        string data = session.UsedRootUnion[0].Anchor.CanonicalPath;
        string first = await ChildAsync(session, data, "library-a", token);
        string second = await ChildAsync(session, data, "library-b", token);
        ICurrentLibraryRootRoleBinder binder = Assert.IsAssignableFrom<ICurrentLibraryRootRoleBinder>(session);
        await binder.BindCurrentLibraryRootAsync(first, token);
        await using ILegacySpaceOperation incoming = await session.CreateOwnedLibraryIncomingRootAsync(first, token);
        string retained = incoming.Root.CanonicalPath;
        await binder.BindCurrentLibraryRootAsync(second, token);
        Assert.Equal("writer.library_role_epoch_changed", Assert.Throws<SpaceClaimException>(() => incoming.Root).Code);
        await binder.BindCurrentLibraryRootAsync(first, token);
        Assert.Equal("writer.library_role_epoch_changed", Assert.Throws<SpaceClaimException>(() => incoming.Root).Code);
        SpaceClaimException held = await Assert.ThrowsAsync<SpaceClaimException>(async () => await session.CompleteDrainAsync(token));
        Assert.Equal("writer.outstanding_uses", held.Code);
        await incoming.DisposeAsync();
        await session.CompleteDrainAsync(token);
        Assert.Empty(ReadRegistry(fixture).WriterSessions);
        Assert.True(Directory.Exists(retained));
    }

    [Fact]
    public async Task Legacy_parent_dispose_revokes_incoming_getter_and_retains_uncertain_footprint()
    {
        Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ILegacyWriterSession session = await fixture.Coordinator.BeginLegacyCreatingAsync(fixture.Root, "data", token);
        string library = await ChildAsync(session, session.UsedRootUnion[0].Anchor.CanonicalPath, "library", token);
        await Assert.IsAssignableFrom<ICurrentLibraryRootRoleBinder>(session).BindCurrentLibraryRootAsync(library, token);
        await using ILegacySpaceOperation incoming = await session.CreateOwnedLibraryIncomingRootAsync(library, token);
        string retained = incoming.Root.CanonicalPath;
        await session.DisposeAsync(); // Explicitly not a successful CompleteDrain.
        Assert.Throws<ObjectDisposedException>(() => incoming.Root);
        await incoming.DisposeAsync();
        WriterSessionRegistration uncertain = Assert.Single(ReadRegistry(fixture).WriterSessions);
        Assert.Equal(WriterSessionState.CrashedUnconfirmed, uncertain.State);
        Assert.Contains(uncertain.Roots, root => root.OperationId == incoming.OperationId
            && root.Purpose == WriterRootPurpose.LegacyLibraryIncoming);
        Assert.True(Directory.Exists(retained));
    }

    [Fact]
    public async Task Managed_only_fixed_library_can_mint_an_incoming_and_normal_release_keeps_ownership()
    {
        Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        ManagedSpaceCreationResult created = await new ManagedSpaceCreationService(fixture.Coordinator, fixture.Resolver)
            .CreateAsync(new ManagedSpaceCreationRequest("Incoming", fixture.Root, "managed",
                ManagedSpaceNamespaceIntent.BootstrapNewNamespace), token);
        SpaceContext selected = await fixture.Coordinator.ResolveRegisteredReadyAsync(created.SpaceId, token);
        IRootClaimLease lease = await fixture.Coordinator.AcquireAsync(new RootClaimRequest(selected,
            RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
        string retained;
        await using (lease)
        {
            IManagedSpaceOperations operations = Assert.IsAssignableFrom<IManagedSpaceOperations>(lease);
            ManagedWorkRootCreationException wrong = await Assert.ThrowsAsync<ManagedWorkRootCreationException>(async () =>
                await operations.CreateOwnedLibraryIncomingRootAsync(created.Paths.DefaultWorkDirectory, token));
            Assert.Equal(false, wrong.ReservationCommitted);
            Assert.Equal(false, wrong.PromotionCommitted);
            string library = Path.Combine(selected.DataRoot.CanonicalPath, SpaceDescriptorContract.LibraryDirectory);
            await using IManagedSpaceOperation incoming = await operations.CreateOwnedLibraryIncomingRootAsync(library, token);
            Assert.Equal(ManagedWorkRootPurpose.LibraryIncoming, incoming.Purpose);
            RootIdentitySnapshot root = incoming.Root;
            retained = root.CanonicalPath;
            Assert.Equal(library, Path.GetDirectoryName(retained));
            Assert.Contains(Identity(fixture, library), root.AncestorIdentities);
            Assert.Equal(".tracefold-incoming-" + incoming.OperationId.ToString("N"), Path.GetFileName(retained));
            Assert.Equal(lease.Reference.ClaimId, Assert.Single(ReadRegistry(fixture).WriterSessions).Reference.LeaseId);
        }
        Assert.Equal(created.SpaceId, Assert.Single(ReadRegistry(fixture).Ownerships).SpaceId);
        Assert.Empty(ReadRegistry(fixture).WriterSessions);
        Assert.True(Directory.Exists(retained));
    }

    private static async Task<string> ChildAsync(ILegacyWriterSession session, string parent, string leaf, CancellationToken token)
    {
        using ILegacyCreatedRootUse created = await session.CreateContainedRootAsync(parent, leaf, token);
        return created.Root.CanonicalPath;
    }

    private static Fixture NewFixture()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("fixture.windows_required");
        string root = ComicFixtures.DirectoryPath();
        var resolver = new Win32RootIdentityResolver();
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("fixture.current_sid_required");
        return new Fixture(root, resolver, new JsonRootClaimCoordinator(new SpaceRegistryLocation(Path.Combine(root, "control"), sid),
            resolver, Guid.NewGuid()));
    }

    private static RootIdentity Identity(Fixture fixture, string path)
    {
        using IRootIdentityHandle handle = fixture.Resolver.Resolve(path);
        return handle.Snapshot.Identity;
    }
    private static SpaceRegistryDocument ReadRegistry(Fixture fixture) =>
        SpaceRegistryCodec.Deserialize(File.ReadAllBytes(Path.Combine(fixture.Root, "control", "spaces-registry.json")));
    private sealed record Fixture(string Root, Win32RootIdentityResolver Resolver, JsonRootClaimCoordinator Coordinator);
}
