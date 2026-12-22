using System.Security.Principal;
using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Definitions only until separately authorized. Body-only real SID/identity,
/// owned directories/JSON/file leases; no production factory, Host/DB or process.
/// All successful and failed fixture files are retained.
/// </summary>
[Trait("Effects", "OwnedNativeFilesystemLease")]
public sealed class LegacyWriterAdmissionOwnedTests
{
    [Fact]
    public async Task Missing_control_is_initialized_before_legacy_return_and_disjoint_writers_coexist()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ILegacyWriterSession first = await fixture.Coordinator().BeginLegacyAsync([fixture.A], token);
        SpaceRegistryDocument control = fixture.Read();
        Assert.Equal(WriterCatalogState.NotInitialized, control.CatalogState);
        Assert.Empty(control.Ownerships);
        Assert.Equal(first.Reference, Assert.Single(control.WriterSessions).Reference);
        await using ILegacyWriterSession second = await fixture.Coordinator().BeginLegacyAsync([fixture.B], token);
        Assert.NotEqual(first.Reference.LegacyOwnerInstanceId, second.Reference.LegacyOwnerInstanceId);
        SpaceClaimException conflict = await Assert.ThrowsAsync<SpaceClaimException>(async () =>
        {
            await using ILegacyWriterSession unexpected = await fixture.Coordinator().BeginLegacyAsync([fixture.A], token);
        });
        Assert.Equal("writer.admission_denied:WriteRootConflict", conflict.Code);
        SpaceCatalogSnapshot catalog = await fixture.Coordinator().ReadCatalogAsync(token);
        Assert.Equal(SpaceCatalogNamespaceState.NotInitialized, catalog.NamespaceState);
        await first.CompleteDrainAsync(token);
        await second.CompleteDrainAsync(token);
        Assert.Empty(fixture.Read().WriterSessions);
    }

    [Fact]
    public async Task Reserve_keeps_old_roots_and_drain_waits_for_exact_owned_operation_use()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ILegacyWriterSession session = await fixture.Coordinator().BeginLegacyAsync([fixture.A], token);
        await session.ReserveExistingRootsAsync([fixture.B], token);
        Assert.Equal(2, session.Revision);
        Assert.Collection(session.UsedRootUnion,
            root => Assert.True(root.HasVerifiedAncestry), root => Assert.True(root.HasVerifiedAncestry));
        Assert.NotEqual(session.UsedRootUnion[0].Anchor.Identity, session.UsedRootUnion[1].Anchor.Identity);
        foreach (string root in new[] { fixture.A, fixture.B })
            await Assert.ThrowsAsync<SpaceClaimException>(async () =>
            {
                await using ILegacyWriterSession unexpected = await fixture.Coordinator().BeginLegacyAsync([root], token);
            });
        ILegacyWriterUse use = await session.BeginUseAsync([fixture.A], token);
        await Assert.ThrowsAsync<SpaceClaimException>(async () => await session.CompleteDrainAsync(token));
        use.Dispose();
        await session.CompleteDrainAsync(token);
        Assert.Empty(fixture.Read().WriterSessions);
    }

    [Fact]
    public async Task Dispose_without_explicit_drain_retains_uncertain_roots_but_not_a_global_single_instance_block()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        ILegacyWriterSession abandoned = await fixture.Coordinator().BeginLegacyAsync([fixture.A], token);
        await abandoned.DisposeAsync();
        Assert.Equal(WriterSessionState.CrashedUnconfirmed, Assert.Single(fixture.Read().WriterSessions).State);
        SpaceClaimException conflict = await Assert.ThrowsAsync<SpaceClaimException>(async () =>
        {
            await using ILegacyWriterSession unexpected = await fixture.Coordinator().BeginLegacyAsync([fixture.A], token);
        });
        Assert.Equal("writer.admission_denied:QuiescenceUnconfirmed", conflict.Code);
        await using ILegacyWriterSession disjoint = await fixture.Coordinator().BeginLegacyAsync([fixture.B], token);
        await disjoint.CompleteDrainAsync(token);
        Assert.Equal(abandoned.Reference, Assert.Single(fixture.Read().WriterSessions).Reference);
    }

    [Fact]
    public async Task Fresh_legacy_unicode_tilde_root_and_contained_temp_use_are_owned_without_adopting_existing_targets()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        const string leaf = "新资料\U0001F600~root";
        await using ILegacyWriterSession session = await fixture.Coordinator().BeginLegacyCreatingAsync(fixture.Root, leaf, token);
        WriterSessionRegistration registration = Assert.Single(fixture.Read().WriterSessions);
        Assert.Equal(WriterRegistrationPhase.Registered, registration.Phase);
        Assert.Equal(2, session.Revision);
        Assert.Equal(session.Reference, registration.Reference);
        Assert.False(Assert.Single(registration.Roots).IsProspective);
        Assert.Equal(WriterCatalogState.NotInitialized, fixture.Read().CatalogState);
        RootIdentitySnapshot root = Assert.Single(session.UsedRootUnion).Anchor;
        Assert.False(File.Exists(Path.Combine(root.CanonicalPath, SpaceDescriptorContract.RelativeFileName)));
        LegacyWriterCreationException existing = await Assert.ThrowsAsync<LegacyWriterCreationException>(async () =>
        {
            await using ILegacyWriterSession unexpected = await fixture.Coordinator().BeginLegacyCreatingAsync(fixture.Root, leaf, token);
        });
        Assert.Equal(false, existing.CreatingReservationCommitted);
        Assert.Equal(false, existing.PromotionCommitted);
        using (ILegacyCreatedRootUse temp = await session.CreateContainedRootAsync(root.CanonicalPath, "临时\U0001F600~work", token))
        {
            Assert.Contains(root.Identity, temp.Root.AncestorIdentities);
            Assert.Single(session.UsedRootUnion); // The durable whole-root claim still covers this leaf.
            await Assert.ThrowsAsync<SpaceClaimException>(async () => await session.CompleteDrainAsync(token));
        }
        await session.CompleteDrainAsync(token);
        Assert.Empty(fixture.Read().WriterSessions);
        Assert.True(Directory.Exists(root.CanonicalPath));
    }

    [Fact]
    public async Task Managed_creating_is_durable_while_target_is_missing_then_promotes_to_incomplete_ownership()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        const string leaf = "managed\U0001F600~new";
        string target = Path.Combine(fixture.Root, leaf);
        var observer = new CreatingObserver(target, fixture.RegistryPath);
        JsonRootClaimCoordinator coordinator = fixture.Coordinator(observer);
        var template = new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Creating fixture");
        await using IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(template, fixture.Root, leaf,
            RootWriterBoundary.CooperatingManagedWritersOnly, token);
        Assert.True(observer.SawCreatingWhileTargetMissing);
        Assert.True(observer.SawFirstCreatedDirectory);
        Assert.False(observer.DescriptorBeforeFirstIdentity);
        Assert.NotEqual(template.SpaceId, lease.Context.SpaceId);
        SpaceRegistryDocument registered = fixture.Read();
        Assert.Equal(WriterRegistrationPhase.Initializing, Assert.Single(registered.WriterSessions).Phase);
        Assert.Equal(lease.Context.SpaceId, Assert.Single(registered.Ownerships).SpaceId);
        Assert.Equal(2, Assert.Single(registered.WriterSessions).Revision);
        // No DB/content attestation is made. This fixture deliberately never
        // calls Complete, and checks that disposal cannot turn it ready/free.
        await lease.DisposeAsync();
        SpaceRegistryDocument abandoned = fixture.Read();
        Assert.Equal(WriterSessionState.CrashedUnconfirmed, Assert.Single(abandoned.WriterSessions).State);
        Assert.Equal(WriterRegistrationPhase.Initializing, Assert.Single(abandoned.WriterSessions).Phase);
        Assert.Equal(lease.Context.SpaceId, Assert.Single(abandoned.Ownerships).SpaceId);
    }

    [Fact]
    public async Task Trusted_fixture_complete_is_idempotent_release_preserves_owner_and_ready_space_can_reacquire_with_legacy_peer()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ILegacyWriterSession legacy = await fixture.Coordinator().BeginLegacyAsync([fixture.A], token);
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        await using IRootClaimLease initializer = await coordinator.BootstrapAndCreateManagedAsync(
            new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Ready fixture"), fixture.Root, "ready-managed",
            RootWriterBoundary.CooperatingManagedWritersOnly, token);
        // Trusted empty fixture attests this layer's completion contract only.
        // No SQLite migration/content validation or complete application is claimed.
        await coordinator.CompleteInitializationAsync(initializer, token);
        long generation = fixture.Read().Generation;
        await coordinator.CompleteInitializationAsync(initializer, token);
        Assert.Equal(generation, fixture.Read().Generation);
        Assert.Equal(WriterRegistrationPhase.Registered, fixture.Read().WriterSessions.Single(s =>
            s.Reference.ManagedSpaceId == initializer.Context.SpaceId).Phase);
        await initializer.DisposeAsync();
        Assert.Equal(initializer.Context.SpaceId, Assert.Single(fixture.Read().Ownerships).SpaceId);
        Assert.Equal(legacy.Reference, Assert.Single(fixture.Read().WriterSessions).Reference);
        SpaceContext resolved = await coordinator.ResolveRegisteredReadyAsync(initializer.Context.SpaceId, token);
        Assert.Equal(initializer.Context.DescriptorSha256, resolved.DescriptorSha256);
        SpaceCatalogSnapshot catalog = await coordinator.ReadCatalogAsync(token);
        Assert.Equal(SpaceCatalogNamespaceState.Healthy, catalog.NamespaceState);
        Assert.Equal(SpaceCatalogEntryState.Ready, Assert.Single(catalog.Entries).State);
        await using IRootClaimLease acquired = await coordinator.AcquireAsync(new RootClaimRequest(resolved,
            RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
        await Assert.ThrowsAsync<SpaceInitializationException>(async () =>
            await coordinator.CompleteInitializationAsync(acquired, token));
        SpaceClaimException second = await Assert.ThrowsAsync<SpaceClaimException>(async () =>
        {
            await using IRootClaimLease unexpected = await coordinator.AcquireAsync(new RootClaimRequest(resolved,
                RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
        });
        Assert.Equal("space.claim_denied:ActiveWriterConflict", second.Code);
        await acquired.DisposeAsync();
        await legacy.CompleteDrainAsync(token);
        Assert.Empty(fixture.Read().WriterSessions);
        Assert.Equal(resolved.SpaceId, Assert.Single(fixture.Read().Ownerships).SpaceId);
    }

    [Fact]
    public async Task Failed_initializer_journal_read_cannot_publish_ready_or_release_incomplete_ownership()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        await using IRootClaimLease initializer = await coordinator.BootstrapAndCreateManagedAsync(
            new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Blocked fixture"), fixture.Root, "journal-blocked",
            RootWriterBoundary.CooperatingManagedWritersOnly, token);
        string journal = Path.Combine(initializer.Context.DataRoot.CanonicalPath, "space.initialization");
        byte[] before = File.ReadAllBytes(journal);
        long generation = fixture.Read().Generation;
        using (var blocker = new FileStream(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<SpaceInitializationException>(async () =>
                await coordinator.CompleteInitializationAsync(initializer, token));
        Assert.Equal(before, File.ReadAllBytes(journal));
        Assert.Equal(generation, fixture.Read().Generation);
        Assert.Equal(WriterRegistrationPhase.Initializing, Assert.Single(fixture.Read().WriterSessions).Phase);
        await initializer.DisposeAsync();
        Assert.Equal(WriterSessionState.CrashedUnconfirmed, Assert.Single(fixture.Read().WriterSessions).State);
        Assert.Equal(initializer.Context.SpaceId, Assert.Single(fixture.Read().Ownerships).SpaceId);
    }

    [Fact]
    [Trait("Failure", "OwnedJournalStateSimulation")]
    public async Task Ready_journal_with_initializing_registry_is_not_a_resolved_ready_space()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        await using IRootClaimLease initializer = await coordinator.BootstrapAndCreateManagedAsync(
            new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Half-ready fixture"), fixture.Root, "half-ready",
            RootWriterBoundary.CooperatingManagedWritersOnly, token);
        string journal = Path.Combine(initializer.Context.DataRoot.CanonicalPath, "space.initialization");
        // Simulates the allowed two-publication intermediate state, not an
        // observed File.Replace/OS failure. Only this new owned fixture changes.
        string raw = Encoding.ASCII.GetString(File.ReadAllBytes(journal));
        File.WriteAllBytes(journal, Encoding.ASCII.GetBytes(raw.Replace("\nincomplete\n", "\nready\n", StringComparison.Ordinal)));
        await Assert.ThrowsAsync<SpaceInitializationException>(async () =>
        {
            _ = await coordinator.ResolveRegisteredReadyAsync(initializer.Context.SpaceId, token);
        });
        SpaceCatalogSnapshot catalog = await coordinator.ReadCatalogAsync(token);
        Assert.Equal(SpaceCatalogEntryState.Unavailable, Assert.Single(catalog.Entries).State);
        Assert.Equal("space.initialization_incomplete", Assert.Single(catalog.Entries).ReasonCode);
        await coordinator.CompleteInitializationAsync(initializer, token); // Trusted fixture attestation, no DB claim.
        Assert.Equal(WriterRegistrationPhase.Registered, Assert.Single(fixture.Read().WriterSessions).Phase);
    }

    [Fact]
    [Trait("Failure", "OwnedDescriptorCorruptionSimulation")]
    public async Task Release_failure_retains_exact_reservation_and_does_not_enable_parent_lease_takeover()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        await using IRootClaimLease initializer = await coordinator.BootstrapAndCreateManagedAsync(
            new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Release fixture"), fixture.Root, "release-fault",
            RootWriterBoundary.CooperatingManagedWritersOnly, token);
        await coordinator.CompleteInitializationAsync(initializer, token);
        WriterSessionReference reference = Assert.Single(fixture.Read().WriterSessions).Reference;
        string descriptor = Path.Combine(initializer.Context.DataRoot.CanonicalPath, SpaceDescriptorContract.RelativeFileName);
        byte[] original = File.ReadAllBytes(descriptor);
        File.WriteAllBytes(descriptor, SpaceDescriptorCodec.Serialize(new SpaceDescriptor(initializer.Context.SpaceId, "Changed fixture")));
        SpaceClaimException failure = await Assert.ThrowsAsync<SpaceClaimException>(async () => await initializer.DisposeAsync());
        Assert.Equal("writer.completed_root_changed", failure.Code);
        Assert.Equal(reference, Assert.Single(fixture.Read().WriterSessions).Reference);
        Assert.Equal(initializer.Context.SpaceId, Assert.Single(fixture.Read().Ownerships).SpaceId);
        File.WriteAllBytes(descriptor, original); // Restore this fixture, not an old evidence file or user descriptor.
        await Assert.ThrowsAsync<SpaceClaimException>(async () =>
        {
            await using IRootClaimLease unexpected = await coordinator.AcquireAsync(new RootClaimRequest(initializer.Context,
                RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
        });
        Assert.Equal(reference, Assert.Single(fixture.Read().WriterSessions).Reference);
    }

    [Fact]
    public async Task Injected_pre_mkdir_failure_keeps_creating_fact_and_reservation_without_target_or_silent_takeover()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        string target = Path.Combine(fixture.Root, "fail-before-mkdir");
        var observer = new CreatingObserver(target, fixture.RegistryPath, failWhenCreatingMissing: true);
        JsonRootClaimCoordinator coordinator = fixture.Coordinator(observer);
        ManagedSpaceCreationException first = await Assert.ThrowsAsync<ManagedSpaceCreationException>(async () =>
        {
            await using IRootClaimLease unexpected = await coordinator.BootstrapAndCreateManagedAsync(
                new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Injected failure"), fixture.Root, "fail-before-mkdir",
                RootWriterBoundary.CooperatingManagedWritersOnly, token);
        });
        Assert.Equal(true, first.CreatingReservationCommitted);
        Assert.Equal(false, first.RegistrationCommitted);
        Assert.False(Directory.Exists(target));
        SpaceRegistryDocument failed = fixture.Read();
        Assert.Empty(failed.Ownerships);
        WriterSessionRegistration reservation = Assert.Single(failed.WriterSessions);
        Assert.Equal(WriterRegistrationPhase.Creating, reservation.Phase);
        Assert.Equal(WriterSessionState.CrashedUnconfirmed, reservation.State);
        await Assert.ThrowsAsync<ManagedSpaceCreationException>(async () =>
        {
            await using IRootClaimLease unexpected = await fixture.Coordinator().CreateManagedAsync(
                new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "No takeover"), fixture.Root, "fail-before-mkdir",
                RootWriterBoundary.CooperatingManagedWritersOnly, token);
        });
        Assert.Equal(reservation.Reference, Assert.Single(fixture.Read().WriterSessions).Reference);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task Managed_restore_sibling_is_private_owned_counted_and_stays_reserved_after_operation_end()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        await using IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(
            new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Work-root fixture"), fixture.Root, "work-owner",
            RootWriterBoundary.CooperatingManagedWritersOnly, token);
        IManagedSpaceOperations operations = Assert.IsAssignableFrom<IManagedSpaceOperations>(lease);
        await Assert.ThrowsAsync<SpaceClaimException>(async () =>
        {
            await using IManagedSpaceOperation unexpected = await operations.CreateOwnedWorkRootAsync(ManagedWorkRootPurpose.RestoreStaging, token);
        });
        await coordinator.CompleteInitializationAsync(lease, token); // Trusted fixture; not a SQLite validation.
        await using IManagedSpaceOperation operation = await operations.CreateOwnedWorkRootAsync(ManagedWorkRootPurpose.RestoreStaging, token);
        RootIdentitySnapshot root = operation.Root;
        Assert.Equal(Path.GetDirectoryName(lease.Context.DataRoot.CanonicalPath), Path.GetDirectoryName(root.CanonicalPath));
        Assert.DoesNotContain(lease.Context.DataRoot.Identity, root.AncestorIdentities);
        WriterSessionRegistration registered = Assert.Single(fixture.Read().WriterSessions);
        WriterRootRegistration staged = Assert.Single(registered.Roots, r => r.Purpose == WriterRootPurpose.ManagedRestoreStaging);
        Assert.Equal(operation.OperationId, staged.OperationId);
        Assert.False(staged.IsProspective);
        Assert.Equal(root.Identity, staged.AnchorIdentity);
        string payload = Path.Combine(root.CanonicalPath, "stage-payload");
        Directory.CreateDirectory(payload); // Actual staging is a child; retain all fixture content.
        await operation.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => _ = operation.Root);
        Assert.Contains(fixture.Read().WriterSessions[0].Roots, r => r.OperationId == operation.OperationId);
        await Assert.ThrowsAsync<SpaceClaimException>(async () =>
        {
            await using ILegacyWriterSession unexpected = await fixture.Coordinator().BeginLegacyAsync([root.CanonicalPath], token);
        });
        await lease.DisposeAsync();
        Assert.Empty(fixture.Read().WriterSessions);
        Assert.Equal(lease.Context.SpaceId, Assert.Single(fixture.Read().Ownerships).SpaceId);
        Assert.True(Directory.Exists(payload));
    }

    [Fact]
    public async Task Managed_parent_disposal_with_active_temporary_operation_preserves_uncertain_union()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        await using IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(
            new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Live operation"), fixture.Root, "operation-owner",
            RootWriterBoundary.CooperatingManagedWritersOnly, token);
        await coordinator.CompleteInitializationAsync(lease, token);
        IManagedSpaceOperations operations = Assert.IsAssignableFrom<IManagedSpaceOperations>(lease);
        await using IManagedSpaceOperation operation = await operations.CreateOwnedWorkRootAsync(ManagedWorkRootPurpose.TemporaryWork, token);
        Assert.Contains(lease.Context.DataRoot.Identity, operation.Root.AncestorIdentities);
        await Assert.ThrowsAsync<SpacesFailureAggregateException>(async () => await lease.DisposeAsync());
        WriterSessionRegistration abandoned = Assert.Single(fixture.Read().WriterSessions);
        Assert.Equal(WriterSessionState.CrashedUnconfirmed, abandoned.State);
        Assert.Contains(abandoned.Roots, r => r.OperationId == operation.OperationId);
        await operation.DisposeAsync();
        await Assert.ThrowsAsync<SpaceClaimException>(async () =>
        {
            await using IRootClaimLease unexpected = await coordinator.AcquireAsync(new RootClaimRequest(lease.Context,
                RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []), token);
        });
        Assert.Equal(lease.Context.SpaceId, Assert.Single(fixture.Read().Ownerships).SpaceId);
    }

    [Fact]
    public async Task Legacy_startup_builds_missing_levels_and_returns_one_capability_with_complete_canonical_paths()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        string requested = Path.Combine(fixture.Root, "startup-parent", "data\U0001F600~root");
        await using ILegacyStartupSession startup = await fixture.Coordinator().BeginLegacyStartupAsync(requested, token);
        Assert.Null(startup.Reference.ManagedSpaceId);
        Assert.Equal(WriterOwnerKind.Legacy, startup.Reference.Kind);
        Assert.Equal(WriterCatalogState.NotInitialized, fixture.Read().CatalogState);
        Assert.Empty(fixture.Read().Ownerships);
        Assert.Equal(startup.Reference, Assert.Single(fixture.Read().WriterSessions).Reference);
        Assert.Equal(startup.UsedRootUnion[0].Anchor.CanonicalPath, startup.StartupPaths.RootDirectory);
        Assert.Equal(Path.Combine(startup.StartupPaths.RootDirectory, "media-desktop.db"), startup.StartupPaths.DatabasePath);
        Assert.Equal(startup.StartupPaths.RootDirectory, Path.GetDirectoryName(startup.StartupPaths.LogsDirectory));
        Assert.Equal(startup.StartupPaths.RootDirectory, Path.GetDirectoryName(startup.StartupPaths.DefaultWorkDirectory));
        Assert.True(Directory.Exists(startup.StartupPaths.LogsDirectory));
        Assert.True(Directory.Exists(startup.StartupPaths.DefaultWorkDirectory));
        Assert.False(File.Exists(startup.StartupPaths.DatabasePath)); // No DB/schema/prefs/Host work.
        await using ILegacySpaceOperation restore = await startup.CreateOwnedWorkRootAsync(LegacyWorkRootPurpose.RestoreStaging, token);
        Assert.Equal(Path.GetDirectoryName(startup.StartupPaths.RootDirectory), Path.GetDirectoryName(restore.Root.CanonicalPath));
        await restore.DisposeAsync();
        await using ILegacySpaceOperation temp = await startup.CreateOwnedWorkRootAsync(LegacyWorkRootPurpose.TemporaryWork, token);
        Assert.Equal(startup.StartupPaths.DefaultWorkDirectory, Path.GetDirectoryName(temp.Root.CanonicalPath));
        await temp.DisposeAsync();
        await startup.CompleteDrainAsync(token);
        Assert.Empty(fixture.Read().WriterSessions);
        Assert.True(Directory.Exists(startup.StartupPaths.RootDirectory));
    }

    [Fact]
    public async Task Legacy_startup_does_not_rebuild_an_existing_incomplete_control_plane()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        string registry = Path.GetDirectoryName(fixture.RegistryPath)!;
        Directory.CreateDirectory(registry);
        string sentinel = Path.Combine(registry, "unrecognized-owner.txt");
        File.WriteAllText(sentinel, "retain");
        string target = Path.Combine(fixture.Root, "not-created");
        LegacyStartupException failure = await Assert.ThrowsAsync<LegacyStartupException>(async () =>
        {
            await using ILegacyStartupSession unexpected = await fixture.Coordinator().BeginLegacyStartupAsync(target, token);
        });
        Assert.Null(failure.RegisteredSession);
        Assert.False(Directory.Exists(target));
        Assert.Equal("retain", File.ReadAllText(sentinel));
        Assert.False(File.Exists(fixture.RegistryPath));
    }

    [Fact]
    public async Task Real_legacy_and_managed_caps_create_fresh_external_backup_containers_with_origin_identity()
    {
        using Fixture fixture = NewFixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ILegacyStartupSession legacy = await fixture.Coordinator().BeginLegacyStartupAsync(fixture.A, token);
        await using ILegacySpaceOperation legacyBackup = await legacy.CreateOwnedBackupRootAsync(fixture.B, token);
        Assert.Equal(fixture.B, Path.GetDirectoryName(legacyBackup.Root.CanonicalPath));
        string payload = Path.Combine(legacyBackup.Root.CanonicalPath, "partial-payload");
        Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(payload, "owned.txt"), "fixture");
        string final = Path.Combine(legacyBackup.Root.CanonicalPath, "published-backup");
        Directory.Move(payload, final); // D1's partial->final publish stays inside the owned outer root.
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(final, "owned.txt")));
        WriterRootRegistration legacyRoot = Assert.Single(Assert.Single(fixture.Read().WriterSessions).Roots,
            root => root.Purpose == WriterRootPurpose.LegacyBackupDestination);
        Assert.NotNull(legacyRoot.OriginParentIdentity);
        Assert.Equal(fixture.B, legacyRoot.OriginParentPath);
        await legacyBackup.DisposeAsync();
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        await using IRootClaimLease managed = await coordinator.BootstrapAndCreateManagedAsync(
            new SpaceDescriptor(new SpaceId(Guid.NewGuid()), "Backup fixture"), fixture.Root, "backup-space",
            RootWriterBoundary.CooperatingManagedWritersOnly, token);
        await coordinator.CompleteInitializationAsync(managed, token);
        IManagedSpaceOperations operations = Assert.IsAssignableFrom<IManagedSpaceOperations>(managed);
        await using IManagedSpaceOperation managedBackup = await operations.CreateOwnedBackupRootAsync(fixture.B, token);
        Assert.Equal(fixture.B, Path.GetDirectoryName(managedBackup.Root.CanonicalPath));
        Assert.NotEqual(legacyBackup.OperationId, managedBackup.OperationId);
        Assert.NotEqual(legacyRoot.AnchorIdentity, managedBackup.Root.Identity);
        await managedBackup.DisposeAsync();
        await managed.DisposeAsync();
        await legacy.CompleteDrainAsync(token);
        Assert.Empty(fixture.Read().WriterSessions);
        Assert.True(Directory.Exists(final));
    }

    private static Fixture NewFixture()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("owned.windows_required");
        string requested = Environment.GetEnvironmentVariable("TRACEFOLD_SPACES_FIXTURE_ROOT")
            ?? throw new InvalidOperationException("owned.explicit_fixture_parent_required");
        if (!Path.IsPathFullyQualified(requested)) throw new InvalidOperationException("owned.absolute_parent_required");
        DirectoryInfo? workspace = new(AppContext.BaseDirectory);
        while (workspace is not null && !Directory.Exists(Path.Combine(workspace.FullName, ".git"))
            && !File.Exists(Path.Combine(workspace.FullName, ".git"))) workspace = workspace.Parent;
        if (workspace is null) throw new InvalidOperationException("owned.workspace_required");
        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle workspaceProof = resolver.Resolve(workspace.FullName);
        using IRootIdentityHandle tempProof = resolver.Resolve(Path.Combine(workspace.FullName, ".cache", "tmp"));
        IRootIdentityHandle parent = resolver.Resolve(requested);
        try
        {
            if (!workspaceProof.Snapshot.AncestryVerified || !tempProof.Snapshot.AncestryVerified
                || !parent.Snapshot.AncestryVerified
                || !tempProof.Snapshot.AncestorIdentities.Contains(workspaceProof.Snapshot.Identity)
                || !parent.Snapshot.AncestorIdentities.Contains(tempProof.Snapshot.Identity))
                throw new InvalidOperationException("owned.parent_must_be_below_workspace_cache_tmp");
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            string sid = user.User?.Value ?? throw new InvalidOperationException("owned.sid_required");
            string nonce = Guid.NewGuid().ToString("N");
            string root = Path.Combine(parent.Snapshot.CanonicalPath, "legacy-admission-" + nonce);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("owned.unexpected_existing_nonce");
            Directory.CreateDirectory(root);
            using (var marker = new FileStream(Path.Combine(root, "owner.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(marker, new { schema = "tracefold-owned-legacy-admission", fixtureId = nonce,
                    retention = "retain-success-and-failure", effects = "owned-native-filesystem-lease" });
                marker.Flush(flushToDisk: true);
            }
            string a = Path.Combine(root, "a");
            string b = Path.Combine(root, "b");
            Directory.CreateDirectory(a);
            Directory.CreateDirectory(b);
            return new Fixture(resolver, parent, new SpaceRegistryLocation(Path.Combine(root, "registry"), sid), a, b);
        }
        catch { parent.Dispose(); throw; }
    }

    private sealed class Fixture(Win32RootIdentityResolver resolver, IRootIdentityHandle parent,
        SpaceRegistryLocation location, string a, string b) : IDisposable
    {
        public string A => a;
        public string B => b;
        public string Root => Path.GetDirectoryName(a)!;
        public string RegistryPath => Path.Combine(location.NamespaceDirectory, "spaces-registry.json");
        public JsonRootClaimCoordinator Coordinator(ISpaceRootIdentityResolver? observedResolver = null) =>
            new(location, observedResolver ?? resolver, Guid.NewGuid());
        public SpaceRegistryDocument Read() => SpaceRegistryCodec.Deserialize(
            File.ReadAllBytes(Path.Combine(location.NamespaceDirectory, "spaces-registry.json")));
        public void Dispose() => parent.Dispose(); // No cleanup of fixture contents, even on success.
    }

    private sealed class CreatingObserver(string target, string registryPath, bool failWhenCreatingMissing = false) : ISpaceRootIdentityResolver
    {
        private readonly Win32RootIdentityResolver _native = new();
        public bool SawCreatingWhileTargetMissing { get; private set; }
        public bool SawFirstCreatedDirectory { get; private set; }
        public bool DescriptorBeforeFirstIdentity { get; private set; }
        public IRootIdentityHandle Resolve(string path)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(path, target) && File.Exists(registryPath))
            {
                SpaceRegistryDocument document = SpaceRegistryCodec.Deserialize(File.ReadAllBytes(registryPath));
                if (document.WriterSessions.Any(s => s.Phase == WriterRegistrationPhase.Creating))
                {
                    if (!Directory.Exists(target))
                    {
                        SawCreatingWhileTargetMissing = true;
                        if (failWhenCreatingMissing) throw new IOException("owned.injected_before_mkdir");
                    }
                    else if (!SawFirstCreatedDirectory)
                    {
                        SawFirstCreatedDirectory = true;
                        DescriptorBeforeFirstIdentity = File.Exists(Path.Combine(target, SpaceDescriptorContract.RelativeFileName));
                    }
                }
            }
            return _native.Resolve(path); // One shared native resolver implementation; observer is test-only.
        }
    }
}
