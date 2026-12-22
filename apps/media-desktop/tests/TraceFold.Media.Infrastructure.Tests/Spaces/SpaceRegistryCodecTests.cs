using System.Text;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

public sealed class SpaceRegistryCodecTests
{
    private const string Scope = "S-1-5-21-1-2-3-1001";
    private const string EmptyWire = "{\"schemaVersion\":1,\"writerProtocolVersion\":1,\"userScope\":\"S-1-5-21-1-2-3-1001\",\"generation\":0,\"ownerships\":[],\"liveClaims\":[]}";

    [Fact]
    public void Metadata_round_trip_does_not_copy_descriptor_name_or_layout()
    {
        SpaceRootRegistration owner = Owner();
        RootClaimLeaseReference claim = Claim(owner);
        var registry = new SpaceRegistryDocument(Scope, 9, [owner], [claim]);
        byte[] bytes = SpaceRegistryCodec.Serialize(registry);
        SpaceRegistryDocument restored = SpaceRegistryCodec.Deserialize(bytes);
        string wire = Encoding.UTF8.GetString(bytes);

        Assert.Equal(Scope, restored.UserScope);
        Assert.Equal(9, restored.Generation);
        Assert.Equal(owner, Assert.Single(restored.Ownerships));
        Assert.Equal(claim, Assert.Single(restored.LiveClaims));
        Assert.DoesNotContain("displayName", wire);
        Assert.DoesNotContain("layoutKind", wire);
        Assert.Equal((byte)'\n', bytes[^1]);
    }

    [Theory]
    [InlineData("schemaVersion", "1", "2")]
    [InlineData("writerProtocolVersion", "1", "2")]
    [InlineData("generation", "0", "-1")]
    [InlineData("generation", "0", "\"0\"")]
    [InlineData("ownerships", "[]", "null")]
    [InlineData("liveClaims", "[]", "{}")]
    public void Unsupported_versions_types_and_negative_generation_fail_closed(string property, string original, string replacement)
    {
        string changed = EmptyWire.Replace("\"" + property + "\":" + original,
            "\"" + property + "\":" + replacement, StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(Encoding.UTF8.GetBytes(changed)));
    }

    [Theory]
    [InlineData("\"generation\":0,")]
    [InlineData("\"Generation\":0,")]
    [InlineData("\"descriptor\":{},")]
    public void Duplicate_unknown_case_variant_or_shadow_descriptor_fields_are_rejected(string prefix)
    {
        string changed = "{" + prefix + EmptyWire[1..];

        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(Encoding.UTF8.GetBytes(changed)));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{ /* comment */ }")]
    public void Missing_or_malformed_registry_is_never_defaulted_to_empty(string wire)
    {
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(Encoding.UTF8.GetBytes(wire)));
    }

    [Fact]
    public void Oversize_and_trailing_comma_are_rejected()
    {
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(new byte[SpaceRegistryCodec.MaximumByteLength + 1]));
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(Encoding.UTF8.GetBytes(EmptyWire[..^1] + ",}")));
    }

    [Fact]
    public void Live_claim_release_increments_generation_without_changing_ownership()
    {
        SpaceRootRegistration owner = Owner();
        RootClaimLeaseReference claim = Claim(owner);
        var before = new SpaceRegistryDocument(Scope, 9, [owner], [claim]);
        SpaceRegistryDocument after = before.WithLiveClaims([]);

        Assert.Equal(10, after.Generation);
        Assert.Equal(owner, Assert.Single(after.Ownerships));
        Assert.Empty(after.LiveClaims);
        Assert.Single(before.LiveClaims);
    }

    [Fact]
    public void Duplicate_ids_clone_registration_or_unowned_claim_cannot_be_serialized_as_valid_registry()
    {
        SpaceRootRegistration first = Owner();
        var clone = new SpaceRootRegistration(first.SpaceId, @"T:\owned\clone",
            new RootIdentity(7, "00000000000000000000000000000002"), first.DescriptorSha256);

        Assert.Throws<ArgumentException>(() => new SpaceRegistryDocument(Scope, 1, [first, clone], []));
        Assert.Throws<ArgumentException>(() => new SpaceRegistryDocument(Scope, 1, [], [Claim(first)]));
    }

    [Fact]
    public void Immutable_document_copies_input_collections()
    {
        SpaceRootRegistration owner = Owner();
        SpaceRootRegistration[] input = [owner];
        var document = new SpaceRegistryDocument(Scope, 0, input, []);
        input[0] = new SpaceRootRegistration(SpaceId.Parse("22222222-2222-4222-8222-222222222222"),
            @"T:\owned\other", new RootIdentity(7, "00000000000000000000000000000002"), new string('B', 64));

        Assert.Equal(owner, Assert.Single(document.Ownerships));
    }

    private static SpaceRootRegistration Owner() =>
        new(SpaceId.Parse("11111111-1111-4111-8111-111111111111"), @"T:\owned\space",
            new RootIdentity(7, "00000000000000000000000000000001"), new string('A', 64));

    private static RootClaimLeaseReference Claim(SpaceRootRegistration owner) =>
        new(Guid.Parse("33333333-3333-4333-8333-333333333333"),
            Guid.Parse("44444444-4444-4444-8444-444444444444"), owner.SpaceId, owner.Identity);
}
