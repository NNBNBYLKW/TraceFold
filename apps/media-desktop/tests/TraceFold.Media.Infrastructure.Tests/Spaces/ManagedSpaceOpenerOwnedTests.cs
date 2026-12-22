using System.Security.Principal;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>
/// Unexecuted owned filesystem + real Native definitions. Explicit dedicated
/// TRACEFOLD_SPACES_FIXTURE_ROOT and separate authorization required. No discovery
/// I/O or production factory invocation; unique artifacts deliberately retained.
/// </summary>
[Trait("Effects", "OwnedFilesystemAndNative")]
public sealed class ManagedSpaceOpenerOwnedTests
{
    [Fact]
    public async Task Ready_registered_id_returns_snapshot_without_claim_or_catalog_mutation()
    {
        var fixture = Fixture();
        JsonRootClaimCoordinator services = fixture.Services;
        SpaceContext created;
        using (IRootClaimLease lease = await services.BootstrapAndCreateManagedAsync(Template(), fixture.Parent,
            fixture.Leaf, RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken))
        {
            await services.CompleteInitializationAsync(lease, TestContext.Current.CancellationToken);
            created = lease.Context;
        }

        byte[] before = File.ReadAllBytes(fixture.Catalog);
        string[] paths = Directory.GetFiles(fixture.Namespace).Order(StringComparer.Ordinal).ToArray();
        IManagedSpaceOpener opener = services;
        SpaceContext snapshot = await opener.ResolveRegisteredReadyAsync(created.SpaceId, TestContext.Current.CancellationToken);
        Assert.Equal(created.Descriptor, snapshot.Descriptor);
        Assert.Equal(created.DataRoot.Identity, snapshot.DataRoot.Identity);
        Assert.Equal(created.DescriptorSha256, snapshot.DescriptorSha256);
        Assert.Equal(before, File.ReadAllBytes(fixture.Catalog));
        Assert.Equal(paths, Directory.GetFiles(fixture.Namespace).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(SpaceRegistryCodec.Deserialize(before).LiveClaims);
    }

    [Fact]
    public async Task Incomplete_or_unregistered_id_is_typed_blocked_without_catalog_write()
    {
        var fixture = Fixture();
        using IRootClaimLease initializer = await fixture.Services.BootstrapAndCreateManagedAsync(Template(),
            fixture.Parent, fixture.Leaf, RootWriterBoundary.CooperatingManagedWritersOnly, TestContext.Current.CancellationToken);
        byte[] before = File.ReadAllBytes(fixture.Catalog);
        IManagedSpaceOpener opener = fixture.Services;
        SpaceInitializationException incomplete = Assert.Throws<SpaceInitializationException>(() =>
        {
            _ = opener.ResolveRegisteredReadyAsync(initializer.Context.SpaceId, TestContext.Current.CancellationToken);
        });
        Assert.Equal("space.initialization_incomplete", incomplete.Code);
        ManagedSpaceResolutionException missing = Assert.Throws<ManagedSpaceResolutionException>(() =>
        {
            // Creator guarantees minted target differs from the template ID.
            _ = opener.ResolveRegisteredReadyAsync(Template().SpaceId, TestContext.Current.CancellationToken);
        });
        Assert.Equal("space.registration_missing", missing.Code);
        Assert.Equal(before, File.ReadAllBytes(fixture.Catalog));
    }

    private static SpaceDescriptor Template() =>
        new(SpaceId.Parse("11111111-1111-4111-8111-111111111111"), "Lookup fixture");

    private static (JsonRootClaimCoordinator Services, string Parent, string Leaf, string Namespace, string Catalog) Fixture()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("test.explicit_windows_native_scope_required");
        }
        string parent = Environment.GetEnvironmentVariable("TRACEFOLD_SPACES_FIXTURE_ROOT")
            ?? throw new InvalidOperationException("test.explicit_owned_fixture_root_required");
        if (!Path.IsPathFullyQualified(parent) || (File.GetAttributes(parent) & FileAttributes.Directory) == 0)
        {
            throw new InvalidOperationException("test.existing_owned_fixture_root_required");
        }
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value ?? throw new InvalidOperationException("test.windows_user_scope_required");
        string nonce = Guid.NewGuid().ToString("N");
        string ns = Path.Combine(parent, "lookup-registry-" + nonce);
        var services = new JsonRootClaimCoordinator(new SpaceRegistryLocation(ns, sid),
            new Win32RootIdentityResolver(), Guid.NewGuid());
        return (services, parent, "lookup-space-" + nonce, ns, Path.Combine(ns, "spaces-registry.json"));
    }
}
