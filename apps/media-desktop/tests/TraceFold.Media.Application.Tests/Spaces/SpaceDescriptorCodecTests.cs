using System.Text;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Spaces;

public sealed class SpaceDescriptorCodecTests
{
    private const string Id = "11111111-1111-4111-8111-111111111111";
    private const string Wire = "{\"schemaVersion\":1,\"writerProtocolVersion\":1,\"spaceId\":\"11111111-1111-4111-8111-111111111111\",\"displayName\":\"Work\",\"layoutKind\":\"managed-v1\"}";

    [Fact]
    public void Descriptor_has_exact_v1_wire_shape_and_round_trips()
    {
        var descriptor = new SpaceDescriptor(SpaceId.Parse(Id), "Work");
        byte[] bytes = SpaceDescriptorCodec.Serialize(descriptor);

        Assert.Equal(Wire + "\n", Encoding.UTF8.GetString(bytes));
        Assert.Equal(descriptor, SpaceDescriptorCodec.Deserialize(bytes));
        Assert.Equal("space.json", SpaceDescriptorContract.RelativeFileName);
        Assert.Equal("database/space.db", SpaceDescriptorContract.DatabaseRelativePath);
    }

    [Theory]
    [InlineData("schemaVersion", "1", "2")]
    [InlineData("schemaVersion", "1", "\"1\"")]
    [InlineData("writerProtocolVersion", "1", "2")]
    [InlineData("writerProtocolVersion", "1", "null")]
    [InlineData("layoutKind", "\"managed-v1\"", "\"legacy\"")]
    [InlineData("displayName", "\"Work\"", "null")]
    [InlineData("displayName", "\"Work\"", "\" \"")]
    [InlineData("displayName", "\"Work\"", "\"\\uD800\"")]
    [InlineData("spaceId", "\"11111111-1111-4111-8111-111111111111\"", "\"00000000-0000-0000-0000-000000000000\"")]
    public void Wrong_types_versions_layout_or_values_are_rejected(string property, string value, string replacement)
    {
        string json = Wire.Replace("\"" + property + "\":" + value, "\"" + property + "\":" + replacement, StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() => SpaceDescriptorCodec.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [Theory]
    [InlineData("\"schemaVersion\":1,")]
    [InlineData("\"other\":true,")]
    [InlineData("\"SchemaVersion\":1,")]
    public void Duplicate_unknown_and_case_variant_properties_are_rejected(string prefix)
    {
        string json = "{" + prefix + Wire[1..];

        Assert.Throws<InvalidDataException>(() => SpaceDescriptorCodec.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Missing_id_is_not_accepted_as_a_managed_descriptor()
    {
        string json = Wire.Replace("\"spaceId\":\"" + Id + "\",", "", StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() => SpaceDescriptorCodec.Deserialize(Encoding.UTF8.GetBytes(json)));
        Assert.False(default(SpaceId).IsAssigned);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{ /* comment */ }")]
    public void Invalid_shapes_are_rejected(string json)
    {
        Assert.Throws<InvalidDataException>(() => SpaceDescriptorCodec.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Trailing_comma_and_oversized_input_are_rejected()
    {
        string trailingComma = Wire[..^1] + ",}";
        Assert.Throws<InvalidDataException>(() => SpaceDescriptorCodec.Deserialize(Encoding.UTF8.GetBytes(trailingComma)));
        Assert.Throws<InvalidDataException>(() => SpaceDescriptorCodec.Deserialize(new byte[SpaceDescriptorContract.MaximumByteLength + 1]));
    }

    [Fact]
    public void Raw_hash_binds_original_whitespace_not_a_reserialized_descriptor()
    {
        byte[] original = Encoding.UTF8.GetBytes(" \n" + Wire + "\r\n");
        SpaceDescriptor descriptor = SpaceDescriptorCodec.Deserialize(original);

        Assert.NotEqual(SpaceDescriptorCodec.ComputeRawSha256(original), SpaceDescriptorCodec.ComputeRawSha256(SpaceDescriptorCodec.Serialize(descriptor)));
        Assert.Equal(64, SpaceDescriptorCodec.ComputeRawSha256(original).Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" Work")]
    [InlineData("Work\n")]
    public void Invalid_names_cannot_enter_immutable_descriptor(string name)
    {
        Assert.Throws<ArgumentException>(() => new SpaceDescriptor(SpaceId.Parse(Id), name));
    }

    [Fact]
    public void Invalid_unicode_is_not_silently_replaced_during_serialization()
    {
        Assert.Throws<EncoderFallbackException>(() => new SpaceDescriptor(SpaceId.Parse(Id), "\uD800"));
    }
}
