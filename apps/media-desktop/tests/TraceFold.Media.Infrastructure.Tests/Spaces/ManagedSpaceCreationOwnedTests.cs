using System.Security.Principal;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// UNEXECUTED owned-filesystem + real Native definitions. Discovery is inert.
/// Runner must separately authorize Native and supply an existing, dedicated
/// owned TRACEFOLD_SPACES_FIXTURE_ROOT. No default TEMP/profile or cleanup sweep;
/// uniquely named fixture artifacts are retained for inspection, including failure.
/// These tests attest journal/lease semantics only, not SQLite/content readiness.
/// </summary>
[Trait("Effects", "OwnedFilesystemAndNative")]
public sealed class ManagedSpaceCreationOwnedTests
{
    [Fact]
    public async Task Registered_incomplete_root_stays_blocked_after_initializer_release()
    {
        Fixture fixture = NewFixture();
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(
            Descriptor(1), fixture.Parent, fixture.SpaceName, RootWriterBoundary.CooperatingManagedWritersOnly,
            TestContext.Current.CancellationToken);
        SpaceContext context = lease.Context;
        try
        {
            SpaceInitializationException active = Assert.Throws<SpaceInitializationException>(() =>
            {
                _ = coordinator.AcquireAsync(Open(context), TestContext.Current.CancellationToken);
            });
            Assert.Equal("space.initialization_incomplete", active.Code);
        }
        finally
        {
            lease.Dispose();
        }

        SpaceRegistryDocument registry = fixture.ReadRegistry();
        Assert.Equal(context.SpaceId, Assert.Single(registry.Ownerships).SpaceId);
        Assert.Empty(registry.LiveClaims);
        SpaceInitializationException released = Assert.Throws<SpaceInitializationException>(() =>
        {
            _ = coordinator.AcquireAsync(Open(context), TestContext.Current.CancellationToken);
        });
        Assert.Equal("space.initialization_incomplete", released.Code);
        Assert.Throws<SpaceInitializationException>(() =>
        {
            _ = coordinator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
        });
    }

    [Fact]
    public async Task Exact_live_initializer_completion_allows_reopen_but_not_second_writer()
    {
        Fixture fixture = NewFixture();
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(
            Descriptor(1), fixture.Parent, fixture.SpaceName, RootWriterBoundary.CooperatingManagedWritersOnly,
            TestContext.Current.CancellationToken);
        SpaceContext context = lease.Context;
        try
        {
            await coordinator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
            await coordinator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken); // Exact-lease retry.
            SpaceClaimException second = Assert.Throws<SpaceClaimException>(() =>
            {
                _ = coordinator.AcquireAsync(Open(context), TestContext.Current.CancellationToken);
            });
            Assert.Equal("space.claim_denied:ActiveWriterConflict", second.Code);
        }
        finally
        {
            lease.Dispose();
        }

        using IRootClaimLease reopened = await coordinator.AcquireAsync(Open(context), TestContext.Current.CancellationToken);
        Assert.Equal(context.SpaceId, reopened.Context.SpaceId);
        Assert.Equal(context.DataRoot.Identity, reopened.Context.DataRoot.Identity);
    }

    [Fact]
    public async Task Existing_namespace_target_and_nested_parent_are_not_adopted()
    {
        Fixture fixture = NewFixture();
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        SpaceContext context;
        using (IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(
            Descriptor(1), fixture.Parent, fixture.SpaceName, RootWriterBoundary.CooperatingManagedWritersOnly,
            TestContext.Current.CancellationToken))
        {
            await coordinator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
            context = lease.Context;
        }

        byte[] original = File.ReadAllBytes(fixture.RegistryPath);
        ManagedSpaceCreationException namespaceExists = Assert.Throws<ManagedSpaceCreationException>(() =>
        {
            _ = coordinator.BootstrapAndCreateManagedAsync(Descriptor(2), fixture.Parent, "other-" + fixture.SpaceName,
                RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        });
        Assert.False(namespaceExists.RegistrationCommitted);
        Assert.Empty(namespaceExists.KnownOwnedPaths);

        ManagedSpaceCreationException nested = Assert.Throws<ManagedSpaceCreationException>(() =>
        {
            _ = coordinator.CreateManagedAsync(Descriptor(2), context.DataRoot.CanonicalPath, "nested",
                RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        });
        Assert.False(nested.RegistrationCommitted);
        Assert.Empty(nested.KnownOwnedPaths);

        ManagedSpaceCreationException target = Assert.Throws<ManagedSpaceCreationException>(() =>
        {
            _ = coordinator.CreateManagedAsync(Descriptor(2), fixture.Parent, fixture.SpaceName,
                RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        });
        Assert.False(target.RegistrationCommitted);
        Assert.Empty(target.KnownOwnedPaths);
        Assert.Equal(original, File.ReadAllBytes(fixture.RegistryPath));
    }

    [Fact]
    public async Task Repeated_template_mints_fresh_ids_but_clone_context_cannot_open_another_root()
    {
        Fixture fixture = NewFixture();
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        SpaceContext first;
        using (IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(
            Descriptor(1), fixture.Parent, fixture.SpaceName, RootWriterBoundary.CooperatingManagedWritersOnly,
            TestContext.Current.CancellationToken))
        {
            first = lease.Context;
            Assert.NotEqual(Descriptor(1).SpaceId, first.SpaceId);
            await coordinator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
        }

        SpaceContext second;
        using (IRootClaimLease lease = await coordinator.CreateManagedAsync(Descriptor(1), fixture.Parent,
            "other-" + fixture.SpaceName, RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken))
        {
            second = lease.Context;
            Assert.NotEqual(first.SpaceId, second.SpaceId);
            Assert.NotEqual(Descriptor(1).SpaceId, second.SpaceId);
            Assert.NotEqual(first.DataRoot.Identity, second.DataRoot.Identity);
            await coordinator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
        }

        var cloneContext = new SpaceContext(first.Descriptor, second.DataRoot, first.DescriptorSha256);
        Assert.Throws<SpaceClaimException>(() =>
        {
            _ = coordinator.AcquireAsync(Open(cloneContext), TestContext.Current.CancellationToken);
        });
    }

    [Fact]
    public async Task Creator_interface_handoff_keeps_one_target_proof_and_global_lock_is_not_held_during_init()
    {
        Fixture fixture = NewFixture();
        IManagedSpaceCreator creator = fixture.Coordinator();
        using IRootClaimLease lease = await creator.BootstrapAndCreateManagedAsync(
            Descriptor(1), fixture.Parent, fixture.SpaceName, RootWriterBoundary.CooperatingManagedWritersOnly,
            TestContext.Current.CancellationToken);
        RootIdentity physical = lease.Context.DataRoot.Identity;
        RootClaimLeaseReference reference = lease.Reference;

        // Simulated caller initialization, not SQLite validation. The returned
        // lease retains physical proof, while the short GLOBAL lock is released.
        using (var gate = new FileStream(Path.Combine(fixture.Location.NamespaceDirectory, "spaces-registry.lock"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(gate.CanRead);
        }
        File.WriteAllText(Path.Combine(lease.Context.DataRoot.CanonicalPath,
            SpaceDescriptorContract.WorkDirectory, "handoff.fixture"), "source-provenance-fixture");
        await creator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
        Assert.Equal(physical, lease.Context.DataRoot.Identity);
        Assert.Equal(reference, lease.Reference);
    }

    [Fact]
    public void Failure_after_owned_mkdir_retains_exact_paths_without_registration_success()
    {
        Fixture fixture = NewFixture();
        var resolver = new FailAtCreatedRoot(fixture.SpaceName);
        JsonRootClaimCoordinator coordinator = fixture.Coordinator(resolver);
        ManagedSpaceCreationException failure = Assert.Throws<ManagedSpaceCreationException>(() =>
        {
            _ = coordinator.BootstrapAndCreateManagedAsync(Descriptor(1), fixture.Parent, fixture.SpaceName,
                RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        });
        Assert.False(failure.RegistrationCommitted);
        Assert.Contains(failure.KnownOwnedPaths, p => p.EndsWith("\\" + fixture.SpaceName, StringComparison.Ordinal));
        SpaceRegistryDocument registry = fixture.ReadRegistry();
        Assert.Empty(registry.Ownerships);
        Assert.Empty(registry.LiveClaims);
    }

    [Fact]
    public async Task Corrupt_registry_and_corrupt_journal_fail_closed()
    {
        Fixture fixture = NewFixture();
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        SpaceContext context;
        using (IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(
            Descriptor(1), fixture.Parent, fixture.SpaceName, RootWriterBoundary.CooperatingManagedWritersOnly,
            TestContext.Current.CancellationToken))
        {
            await coordinator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
            context = lease.Context;
        }

        // Exact owned fixture file intentionally corrupted, not swept/deleted.
        File.WriteAllText(Path.Combine(context.DataRoot.CanonicalPath, "space.initialization"), "broken");
        Assert.Throws<SpaceInitializationException>(() =>
        {
            _ = coordinator.AcquireAsync(Open(context), TestContext.Current.CancellationToken);
        });
        File.WriteAllText(fixture.RegistryPath, "broken-registry");
        ManagedSpaceCreationException failed = Assert.Throws<ManagedSpaceCreationException>(() =>
        {
            _ = coordinator.CreateManagedAsync(Descriptor(2), fixture.Parent, "blocked-" + fixture.SpaceName,
                RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        });
        Assert.False(failed.RegistrationCommitted);
        Assert.Empty(failed.KnownOwnedPaths);
    }

    [Fact]
    public async Task Missing_journal_does_not_implicitly_upgrade_an_existing_registration_to_ready()
    {
        Fixture fixture = NewFixture();
        JsonRootClaimCoordinator coordinator = fixture.Coordinator();
        SpaceContext context;
        using (IRootClaimLease lease = await coordinator.BootstrapAndCreateManagedAsync(
            Descriptor(1), fixture.Parent, fixture.SpaceName, RootWriterBoundary.CooperatingManagedWritersOnly,
            TestContext.Current.CancellationToken))
        {
            await coordinator.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
            context = lease.Context;
        }

        string journal = Path.Combine(context.DataRoot.CanonicalPath, "space.initialization");
        File.Move(journal, journal + ".retained", overwrite: false); // Exact owned fixture bytes retained.
        SpaceInitializationException missing = Assert.Throws<SpaceInitializationException>(() =>
        {
            _ = coordinator.AcquireAsync(Open(context), TestContext.Current.CancellationToken);
        });
        Assert.Equal("space.initialization_unknown", missing.Code);
        Assert.Single(fixture.ReadRegistry().Ownerships);
    }

    [Fact]
    public void Ordinary_registration_does_not_bootstrap_a_missing_namespace()
    {
        Fixture fixture = NewFixture();
        ManagedSpaceCreationException missing = Assert.Throws<ManagedSpaceCreationException>(() =>
        {
            _ = fixture.Coordinator().CreateManagedAsync(Descriptor(1), fixture.Parent, fixture.SpaceName,
                RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        });
        Assert.False(missing.RegistrationCommitted);
        Assert.Empty(missing.KnownOwnedPaths);
        Assert.DoesNotContain(Path.GetFileName(fixture.Location.NamespaceDirectory),
            Directory.GetDirectories(fixture.Parent).Select(Path.GetFileName));
    }

    private static RootClaimRequest Open(SpaceContext context) =>
        new(context, RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []);

    private static SpaceDescriptor Descriptor(int id) =>
        new(SpaceId.Parse(id == 1 ? "11111111-1111-4111-8111-111111111111"
            : "22222222-2222-4222-8222-222222222222"), "Owned fixture");

    private static Fixture NewFixture()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("test.explicit_windows_native_scope_required");
        }

        string parent = Environment.GetEnvironmentVariable("TRACEFOLD_SPACES_FIXTURE_ROOT")
            ?? throw new InvalidOperationException("test.explicit_owned_fixture_root_required");
        if (!Path.IsPathFullyQualified(parent)
            || (File.GetAttributes(parent) & FileAttributes.Directory) == 0)
        {
            throw new InvalidOperationException("test.existing_owned_fixture_root_required");
        }

        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value ?? throw new InvalidOperationException("test.windows_user_scope_required");
        string nonce = Guid.NewGuid().ToString("N");
        return new Fixture(parent, "space-" + nonce,
            new SpaceRegistryLocation(Path.Combine(parent, "registry-" + nonce), sid));
    }

    private sealed record Fixture(string Parent, string SpaceName, SpaceRegistryLocation Location)
    {
        public string RegistryPath => Path.Combine(Location.NamespaceDirectory, "spaces-registry.json");
        public SpaceRegistryDocument ReadRegistry() => SpaceRegistryCodec.Deserialize(File.ReadAllBytes(RegistryPath));
        public JsonRootClaimCoordinator Coordinator(ISpaceRootIdentityResolver? resolver = null) =>
            new(Location, resolver ?? new Win32RootIdentityResolver(), Guid.NewGuid());
    }

    private sealed class FailAtCreatedRoot(string leaf) : ISpaceRootIdentityResolver
    {
        public IRootIdentityHandle Resolve(string directoryPath)
        {
            if (directoryPath.EndsWith("\\" + leaf, StringComparison.Ordinal))
            {
                throw new IOException("test.injected_new_root_resolution_failure");
            }

            return new Win32RootIdentityResolver().Resolve(directoryPath);
        }
    }
}
