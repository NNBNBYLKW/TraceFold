using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Spaces;

/// <summary>Literal identities and in-memory snapshots only; no live coordinator.</summary>
public sealed class RootClaimPolicyTests
{
    private const string First = "11111111-1111-4111-8111-111111111111";
    private const string Second = "22222222-2222-4222-8222-222222222222";

    [Fact]
    public void Different_spaces_with_disjoint_roots_can_coexist_in_pure_model()
    {
        SpaceContext first = Context(First, Root(1));
        SpaceContext second = Context(Second, Root(2));
        var registry = Registry([Owner(first)], [Claim(first)]);

        Assert.Equal(RootClaimDecision.AllowedByPureModel, RootClaimPolicy.Evaluate(Request(second), registry));
    }

    [Theory]
    [InlineData("alias")]
    [InlineData("parent")]
    [InlineData("child")]
    public void Different_spaces_cannot_claim_aliases_or_overlapping_physical_roots(string relationship)
    {
        RootIdentitySnapshot firstRoot = relationship == "parent" ? Root(2, 1) : Root(1);
        RootIdentitySnapshot secondRoot = relationship switch
        {
            "alias" => new RootIdentitySnapshot(Identity(1), @"T:\alias", [Identity(99)], true),
            "parent" => Root(1),
            _ => Root(2, 1)
        };
        SpaceContext first = Context(First, firstRoot);
        var registry = Registry([Owner(first)], [Claim(first)]);

        Assert.Equal(RootClaimDecision.PersistentOwnershipConflict, RootClaimPolicy.Evaluate(Request(Context(Second, secondRoot)), registry));
    }

    [Fact]
    public void Same_logical_id_at_another_physical_root_is_a_clone_even_without_live_writer()
    {
        SpaceContext first = Context(First, Root(1));
        SpaceContext clone = Context(First, Root(2));

        Assert.Equal(RootClaimDecision.SameIdClone, RootClaimPolicy.Evaluate(Request(clone), Registry([Owner(first)], [])));
        Assert.Equal(RootClaimDecision.SameIdClone, RootClaimPolicy.Evaluate(Request(clone), Registry([Owner(first)], [Claim(first)])));
    }

    [Fact]
    public void Same_physical_id_under_an_alias_can_reopen_after_release_but_not_add_second_live_writer()
    {
        SpaceContext first = Context(First, Root(1));
        var aliasRoot = new RootIdentitySnapshot(Identity(1), @"T:\alias", [Identity(99)], true);
        RootClaimRequest alias = Request(Context(First, aliasRoot), RootClaimOperation.OpenExistingSpace);

        Assert.Equal(RootClaimDecision.AllowedByPureModel, RootClaimPolicy.Evaluate(alias, Registry([Owner(first)], [])));
        Assert.Equal(RootClaimDecision.ActiveWriterConflict, RootClaimPolicy.Evaluate(alias, Registry([Owner(first)], [Claim(first)])));
    }

    [Fact]
    public void Nested_write_roots_in_one_request_are_not_a_second_live_claim()
    {
        SpaceContext first = Context(First, Root(1));
        var request = new RootClaimRequest(first, RootClaimOperation.CreateManagedSpace,
            RootWriterBoundary.CooperatingManagedWritersOnly, [Root(1), Root(2, 1), Root(3, 1, 2)]);

        Assert.Equal(RootClaimDecision.AllowedByPureModel, RootClaimPolicy.Evaluate(request, Registry([], [])));
        var secondRequest = new RootClaimRequest(first, RootClaimOperation.OpenExistingSpace,
            RootWriterBoundary.CooperatingManagedWritersOnly, request.WriteRoots);
        Assert.Equal(RootClaimDecision.ActiveWriterConflict, RootClaimPolicy.Evaluate(secondRequest, Registry([Owner(first)], [Claim(first)])));
    }

    [Fact]
    public void Releasing_exact_claim_preserves_persistent_ownership_and_prevents_silent_adoption()
    {
        SpaceContext first = Context(First, Root(1));
        RootClaimLeaseReference claim = Claim(first);
        var before = Registry([Owner(first)], [claim]);
        RootClaimRegistrySnapshot after = before.WithoutLiveClaim(claim);

        Assert.Empty(after.LiveClaims);
        Assert.Single(before.LiveClaims);
        Assert.Equal(before.Ownerships[0], Assert.Single(after.Ownerships));
        Assert.Equal(before.Generation + 1, after.Generation);
        Assert.Equal(RootClaimDecision.PersistentOwnershipConflict, RootClaimPolicy.Evaluate(Request(Context(Second, Root(1))), after));
        Assert.Equal(RootClaimDecision.AllowedByPureModel, RootClaimPolicy.Evaluate(Request(first, RootClaimOperation.OpenExistingSpace), after));
    }

    [Fact]
    public void Wrong_process_epoch_does_not_release_another_claim()
    {
        SpaceContext first = Context(First, Root(1));
        RootClaimLeaseReference claim = Claim(first);
        var otherEpoch = new RootClaimLeaseReference(claim.ClaimId,
            Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"), claim.SpaceId, claim.RootIdentity);
        var registry = Registry([Owner(first)], [claim]);

        Assert.Same(registry, registry.WithoutLiveClaim(otherEpoch));
        Assert.Single(registry.LiveClaims);
    }

    [Theory]
    [InlineData(RootClaimRegistryState.Unknown)]
    [InlineData(RootClaimRegistryState.Missing)]
    [InlineData(RootClaimRegistryState.Corrupt)]
    [InlineData(RootClaimRegistryState.UnsupportedProtocol)]
    [InlineData(RootClaimRegistryState.UnknownIdentity)]
    public void Unavailable_registry_never_falls_back_to_claiming_descriptor_root(RootClaimRegistryState state)
    {
        SpaceContext context = Context(First, Root(1));
        var registry = new RootClaimRegistrySnapshot(state, 1, [], []);

        Assert.Equal(RootClaimDecision.RegistryUnavailable, RootClaimPolicy.Evaluate(Request(context, RootClaimOperation.OpenExistingSpace), registry));
        Assert.Equal(RootClaimDecision.RegistryUnavailable, RootClaimPolicy.Evaluate(Request(context), registry));
    }

    [Fact]
    public void Existing_descriptor_requires_matching_persistent_ownership_and_original_byte_hash()
    {
        SpaceContext context = Context(First, Root(1));
        RootClaimRequest open = Request(context, RootClaimOperation.OpenExistingSpace);
        var changedHash = new SpaceRootOwnership(context.SpaceId, context.DataRoot, new string('B', 64));

        Assert.Equal(RootClaimDecision.OwnershipMissing, RootClaimPolicy.Evaluate(open, Registry([], [])));
        Assert.Equal(RootClaimDecision.DescriptorHashMismatch, RootClaimPolicy.Evaluate(open, Registry([changedHash], [])));
        Assert.Equal(RootClaimDecision.OwnershipAlreadyExists, RootClaimPolicy.Evaluate(Request(context), Registry([Owner(context)], [])));
    }

    [Fact]
    public void External_writable_roots_are_explicitly_unsupported()
    {
        SpaceContext context = Context(First, Root(1));
        var request = new RootClaimRequest(context, RootClaimOperation.CreateManagedSpace,
            RootWriterBoundary.CooperatingManagedWritersOnly, [Root(2)]);

        Assert.Equal(RootClaimDecision.ExternalWriteRootUnsupported, RootClaimPolicy.Evaluate(request, Registry([], [])));
    }

    [Fact]
    public void Unverified_physical_ancestry_anywhere_fails_closed()
    {
        var unknown = new RootIdentitySnapshot(Identity(1), @"T:\owned\unknown", [], false);
        SpaceContext context = Context(First, unknown);

        Assert.Equal(RootClaimDecision.UnknownPhysicalIdentity, RootClaimPolicy.Evaluate(Request(context), Registry([], [])));
        Assert.Equal(RootClaimDecision.UnknownPhysicalIdentity, RootClaimPolicy.Evaluate(Request(Context(Second, Root(2))), Registry([Owner(context)], [])));
    }

    [Theory]
    [InlineData(RootWriterBoundary.Unknown)]
    [InlineData(RootWriterBoundary.UncontrolledLegacyWriter)]
    public void Uncontrolled_old_binary_open_is_not_claimed_safe(RootWriterBoundary boundary)
    {
        SpaceContext context = Context(First, Root(1));
        var request = new RootClaimRequest(context, RootClaimOperation.CreateManagedSpace, boundary, []);

        Assert.Equal(RootClaimDecision.UnsupportedWriterBoundary, RootClaimPolicy.Evaluate(request, Registry([], [])));
    }

    [Fact]
    public void Duplicate_ownership_and_unowned_live_claim_are_inconsistent()
    {
        SpaceContext first = Context(First, Root(1));
        SpaceContext clone = Context(First, Root(2));
        SpaceContext second = Context(Second, Root(3));

        Assert.Equal(RootClaimDecision.RegistryInconsistent, RootClaimPolicy.Evaluate(Request(second), Registry([Owner(first), Owner(clone)], [])));
        Assert.Equal(RootClaimDecision.RegistryInconsistent, RootClaimPolicy.Evaluate(Request(second), Registry([], [Claim(first)])));
    }

    private static RootIdentity Identity(int number) => new(7, number.ToString("X32"));

    private static RootIdentitySnapshot Root(int number, params int[] ancestors) =>
        new(Identity(number), @"T:\owned\root" + number,
            new[] { Identity(99) }.Concat(ancestors.Select(Identity)), true);

    private static SpaceContext Context(string id, RootIdentitySnapshot root) =>
        new(new SpaceDescriptor(SpaceId.Parse(id), "Work"), root, new string('A', 64));

    private static SpaceRootOwnership Owner(SpaceContext context) =>
        new(context.SpaceId, context.DataRoot, context.DescriptorSha256);

    private static RootClaimLeaseReference Claim(SpaceContext context) =>
        new(Guid.Parse("33333333-3333-4333-8333-333333333333"),
            Guid.Parse("44444444-4444-4444-8444-444444444444"), context.SpaceId, context.DataRoot.Identity);

    private static RootClaimRequest Request(SpaceContext context, RootClaimOperation operation = RootClaimOperation.CreateManagedSpace) =>
        new(context, operation, RootWriterBoundary.CooperatingManagedWritersOnly, []);

    private static RootClaimRegistrySnapshot Registry(IEnumerable<SpaceRootOwnership> owners, IEnumerable<RootClaimLeaseReference> claims) =>
        new(RootClaimRegistryState.Ready, 1, owners, claims);
}
