using System.Text;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>Pure literals/memory/HMAC only. No discovery, environment, filesystem, SID or native calls.</summary>
public sealed class OwnedValidationMarkerCodecTests
{
    [Fact]
    public void Legacy_roundtrip_preserves_signed_scope_and_has_no_space_id()
    {
        OwnedValidationMarker marker = Marker();
        string encoded = OwnedValidationMarkerCodec.EncodeForOwnedFixture(marker, Token(1));
        Assert.Equal(marker, OwnedValidationMarkerCodec.DecodeAndVerify(encoded, Token(1)));
        Assert.Null(OwnedValidationMarkerCodec.DecodeAndVerify(encoded, Token(1)).ManagedSpaceId);
    }

    [Fact]
    public void Managed_roundtrip_preserves_real_id_input_without_minting_a_capability()
    {
        OwnedValidationMarker marker = Marker() with { Mode = OwnedValidationLaunchMode.Managed,
            ManagedSpaceId = new SpaceId(Guid.Parse("22222222-2222-2222-2222-222222222222")) };
        Assert.Equal(marker, OwnedValidationMarkerCodec.DecodeAndVerify(
            OwnedValidationMarkerCodec.EncodeForOwnedFixture(marker, Token(1)), Token(1)));
    }

    [Theory]
    [InlineData("11111111111111111111111111111111", "33333333333333333333333333333333")]
    [InlineData("registry-a", "registry-b")]
    [InlineData("root-a", "root-b")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB")]
    [InlineData("\"volumeSerialNumber\":7", "\"volumeSerialNumber\":8")]
    [InlineData("S-1-5-21-1-2-3-1001", "S-1-5-21-1-2-3-1002")]
    public void Every_scope_path_identity_and_user_field_is_mac_bound(string before, string after)
    {
        string raw = Raw(OwnedValidationMarkerCodec.EncodeForOwnedFixture(Marker(), Token(1)));
        Assert.Contains(before, raw, StringComparison.Ordinal);
        SpaceClaimException failure = Assert.Throws<SpaceClaimException>(() => OwnedValidationMarkerCodec.DecodeAndVerify(
            Encoded(raw.Replace(before, after, StringComparison.Ordinal)), Token(1)));
        Assert.Equal("space.owned_validation_proof_mismatch", failure.Code);
    }

    [Fact]
    public void Different_token_cannot_validate_a_well_formed_marker()
    {
        string encoded = OwnedValidationMarkerCodec.EncodeForOwnedFixture(Marker(), Token(1));
        Assert.Equal("space.owned_validation_proof_mismatch", Assert.Throws<SpaceClaimException>(() =>
            OwnedValidationMarkerCodec.DecodeAndVerify(encoded, Token(2))).Code);
    }

    [Fact]
    public void Mode_and_managed_id_cannot_be_changed_together_without_the_original_secret()
    {
        string raw = Raw(OwnedValidationMarkerCodec.EncodeForOwnedFixture(Marker(), Token(1)))
            .Replace("\"mode\":\"Legacy\"", "\"mode\":\"Managed\"", StringComparison.Ordinal)
            .Replace("\"managedSpaceId\":null", "\"managedSpaceId\":\"22222222-2222-2222-2222-222222222222\"", StringComparison.Ordinal);
        Assert.Equal("space.owned_validation_proof_mismatch", Assert.Throws<SpaceClaimException>(() =>
            OwnedValidationMarkerCodec.DecodeAndVerify(Encoded(raw), Token(1))).Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AQ==")]
    [InlineData("not a token")]
    public void Missing_padded_or_malformed_token_has_a_fixed_code(string? token)
    {
        Assert.Equal("space.owned_validation_invalid_token", Assert.Throws<SpaceClaimException>(() =>
            OwnedValidationMarkerCodec.DecodeAndVerify("not-a-marker", token!)).Code);
    }

    [Theory]
    [InlineData("{\"schema\":1,", "{\"schema\":2,")]
    [InlineData("{\"schema\":1,", "{\"schema\":1,\"extra\":0,")]
    [InlineData("{\"schema\":1,", "{\"schema\":1,\"schema\":1,")]
    [InlineData("{\"schema\":1,", "{ \"schema\":1,")]
    [InlineData("\"mode\":\"Legacy\"", "\"mode\":\"Managed\"")]
    [InlineData("\"managedSpaceId\":null", "\"managedSpaceId\":\"22222222-2222-2222-2222-222222222222\"")]
    public void Unknown_duplicate_noncanonical_or_conflicting_payload_is_rejected(string before, string after)
    {
        string raw = Raw(OwnedValidationMarkerCodec.EncodeForOwnedFixture(Marker(), Token(1)));
        Assert.Equal("space.owned_validation_invalid_marker", Assert.Throws<SpaceClaimException>(() =>
            OwnedValidationMarkerCodec.DecodeAndVerify(Encoded(raw.Replace(before, after, StringComparison.Ordinal)), Token(1))).Code);
    }

    [Theory]
    [InlineData("../foreign")]
    [InlineData("CON")]
    [InlineData("registry/foreign")]
    [InlineData("registry.")]
    public void Namespace_is_a_strict_leaf_not_a_general_path_override(string value)
    {
        Assert.Equal("space.owned_validation_invalid_marker", Assert.Throws<SpaceClaimException>(() =>
            OwnedValidationMarkerCodec.EncodeForOwnedFixture(Marker() with { NamespaceName = value }, Token(1))).Code);
    }

    private static OwnedValidationMarker Marker() => new(Guid.Parse("11111111-1111-1111-1111-111111111111"),
        "registry-a", @"T:\owned\root-a", new RootIdentity(7, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"),
        "S-1-5-21-1-2-3-1001", OwnedValidationLaunchMode.Legacy, null);
    private static string Token(byte value) => Convert.ToBase64String(Enumerable.Repeat(value, 32).ToArray())
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Encoded(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Raw(string encoded) => Encoding.UTF8.GetString(Convert.FromBase64String(
        encoded.Replace('-', '+').Replace('_', '/') + new string('=', (4 - encoded.Length % 4) % 4)));
}
