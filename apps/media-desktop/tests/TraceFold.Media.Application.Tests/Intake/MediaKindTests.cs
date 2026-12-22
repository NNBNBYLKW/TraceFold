using TraceFold.Media.Application.Intake;
using Xunit;

namespace TraceFold.Media.Application.Tests.Intake;

public sealed class MediaKindTests
{
    [Fact]
    public void Ebook_is_appended_without_changing_existing_numeric_values()
    {
        Assert.Equal(0, (int)MediaKind.Image);
        Assert.Equal(1, (int)MediaKind.Video);
        Assert.Equal(2, (int)MediaKind.Comic);
        Assert.Equal(3, (int)MediaKind.Audio);
        Assert.Equal(4, (int)MediaKind.Software);
        Assert.Equal(5, (int)MediaKind.EBook);
        Assert.Equal(
            ["Image", "Video", "Comic", "Audio", "Software", "EBook"],
            Enum.GetNames<MediaKind>());
        Assert.Equal(
            "ebook",
            MediaKind.EBook.ToString().ToLowerInvariant());
    }
}
