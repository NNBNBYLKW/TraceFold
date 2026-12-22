using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using Xunit;

namespace TraceFold.Media.Application.Tests.Preview;

public sealed class MediaPreviewResolverTests
{
    [Theory]
    [InlineData(MediaKind.Image, true)]
    [InlineData(MediaKind.Video, true)]
    [InlineData(MediaKind.Comic, true)]
    [InlineData(MediaKind.Audio, true)]
    [InlineData(MediaKind.Software, false)]
    [InlineData(MediaKind.EBook, false)]
    public void Preview_policy_preserves_other_media_and_rejects_only_unsupported_kinds(
        MediaKind mediaKind,
        bool expected)
    {
        Assert.Equal(expected, MediaPreviewPolicy.IsSupported(mediaKind));
    }

    [Fact]
    public async Task Ebook_is_rejected_without_exposing_a_preview_path()
    {
        var resolver = new MediaPreviewResolver(
            new FixedPathStore(
                new PreviewPathRecord(
                    MediaKind.EBook,
                    @"T:\library\book.epub",
                    Guid.Parse("12121212-1212-1212-1212-121212121212"),
                    "book.epub")));

        PreviewUnsupportedException exception =
            await Assert.ThrowsAsync<PreviewUnsupportedException>(() =>
                resolver.ResolveAsync(
                    new MetadataOwner(
                        MetadataOwnerKind.MediaAsset,
                        Guid.Parse("34343434-3434-3434-3434-343434343434")),
                    TestContext.Current.CancellationToken));

        Assert.Equal("preview.ebook_unsupported", exception.Code);
    }

    [Fact]
    public async Task Image_still_resolves_through_the_same_store()
    {
        var resolver = new MediaPreviewResolver(
            new FixedPathStore(
                new PreviewPathRecord(
                    MediaKind.Image,
                    @"T:\library\image.png",
                    Guid.Parse("56565656-5656-5656-5656-565656565656"),
                    "image.png")));

        PreviewDescriptor descriptor = await resolver.ResolveAsync(
            new MetadataOwner(
                MetadataOwnerKind.MediaAsset,
                Guid.Parse("78787878-7878-7878-7878-787878787878")),
            TestContext.Current.CancellationToken);

        Assert.Equal(MediaKind.Image, descriptor.MediaKind);
        Assert.Equal("image.png", descriptor.NormalizedRelativePath);
    }

    private sealed class FixedPathStore(PreviewPathRecord record)
        : IPreviewPathStore
    {
        public Task<PreviewPathRecord?> FindAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<PreviewPathRecord?>(record);
        }
    }
}
