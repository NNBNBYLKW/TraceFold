using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Spaces;

public sealed class SpaceIdentityTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA")]
    [InlineData("{aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa}")]
    [InlineData("T:\\owned\\legacy")]
    public void Noncanonical_empty_or_path_identity_is_never_assigned(string? text)
    {
        Assert.False(SpaceId.TryParse(text, out SpaceId id));
        Assert.False(id.IsAssigned);
    }

    [Fact]
    public void Logical_identity_round_trips_without_path_or_name()
    {
        const string value = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
        SpaceId first = SpaceId.Parse(value);

        Assert.Equal(value, first.ToString());
        Assert.Equal(new SpaceId(Guid.Parse(value)), first);
        Assert.Throws<ArgumentException>(() => new SpaceId(Guid.Empty));
    }

    [Fact]
    public void Physical_identity_normalizes_file_id_without_path_hashing()
    {
        var first = new RootIdentity(7, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var alias = new RootIdentity(7, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");

        Assert.Equal(first, alias);
        Assert.NotEqual(first, new RootIdentity(8, first.FileId));
        Assert.Throws<ArgumentException>(() => new RootIdentity(7, new string('0', 32)));
    }

    [Fact]
    public void Context_copies_physical_ancestry_and_has_no_mutable_current_space()
    {
        var parent = new RootIdentity(7, "00000000000000000000000000000001");
        var root = new RootIdentity(7, "00000000000000000000000000000002");
        RootIdentity[] ancestors = [parent];
        var snapshot = new RootIdentitySnapshot(root, @"T:\owned\space", ancestors, true);
        var descriptor = new SpaceDescriptor(SpaceId.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"), "Work");
        var context = new SpaceContext(descriptor, snapshot, new string('a', 64));
        ancestors[0] = new RootIdentity(7, "00000000000000000000000000000003");

        Assert.Equal(parent, context.DataRoot.AncestorIdentities[0]);
        Assert.Equal(descriptor.SpaceId, context.SpaceId);
        Assert.Equal(new string('A', 64), context.DescriptorSha256);
    }
}
