using TraceFold.Media.Application.Reading;
using TraceFold.Media.Desktop.Reading;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookReaderPositionCacheTests
{
    private static readonly Guid SpaceA =
        Guid.Parse("81111111-1111-4111-8111-111111111111");
    private static readonly Guid SpaceB =
        Guid.Parse("82222222-2222-4222-8222-222222222222");
    private static readonly Guid AssetA =
        Guid.Parse("83333333-3333-4333-8333-333333333333");
    private static readonly Guid AssetB =
        Guid.Parse("84444444-4444-4444-8444-444444444444");

    [Fact]
    public void Format_space_asset_and_content_identity_are_isolated()
    {
        var cache = new EBookReaderPositionCache();
        var pdf = new EBookReaderPositionIdentity(
            SpaceA,
            AssetA,
            EBookFormat.Pdf,
            4096,
            new string('A', 64));

        cache.Record(pdf, 3, 10);

        Assert.True(cache.TryGet(pdf, 10, out int pageIndex));
        Assert.Equal(3, pageIndex);
        Assert.False(cache.TryGet(
            pdf with { Format = EBookFormat.Epub },
            10,
            out _));
        Assert.False(cache.TryGet(
            pdf with { SpaceId = SpaceB },
            10,
            out _));
        Assert.False(cache.TryGet(
            pdf with { AssetId = AssetB },
            10,
            out _));
        Assert.False(cache.TryGet(
            pdf with { Length = 4097 },
            10,
            out _));
        Assert.False(cache.TryGet(
            pdf with { Sha256 = new string('B', 64) },
            10,
            out _));
    }

    [Fact]
    public void Epub_spine_position_above_new_count_is_removed_and_falls_back()
    {
        var cache = new EBookReaderPositionCache();
        var epub = new EBookReaderPositionIdentity(
            SpaceA,
            AssetA,
            EBookFormat.Epub,
            8192,
            new string('C', 64));
        cache.Record(epub, 4, 5);

        Assert.False(cache.TryGet(epub, 4, out int pageIndex));
        Assert.Equal(0, pageIndex);
        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet(epub, 5, out _));
    }
}
